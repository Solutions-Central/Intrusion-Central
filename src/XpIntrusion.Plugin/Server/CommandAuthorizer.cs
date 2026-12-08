using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Principal;
using System.Threading;
using VideoOS.Platform;
using VideoOS.Platform.Login;
using VideoOS.Platform.Messaging;
using VideoOS.Platform.Util;
using VideoOS.Platform.Util.ImageServer;
using XpIntrusion.Core.Feed;
using XpIntrusion.Core.Link;

namespace XpIntrusion.Plugin.Server
{
    /// <summary>
    /// Who is at the other end of each connection to XProtect's message bus. Every program that
    /// connects says who is signed in to it, and the bus passes that on; this keeps the list, so the
    /// sender of a message can be put to a name.
    ///
    /// What it holds is what each program said about itself when it connected. XProtect checked that
    /// program's sign-in before it let it on the bus, but the name itself comes from the program.
    /// </summary>
    internal sealed class SenderDirectory : IDisposable
    {
        private static readonly TimeSpan AskAtMostEvery = TimeSpan.FromSeconds(2);

        private readonly object _gate = new object();
        private readonly Dictionary<Guid, string> _names = new Dictionary<Guid, string>();
        private readonly List<object> _filters = new List<object>();
        private readonly ManualResetEventSlim _answered = new ManualResetEventSlim(false);
        private MessageCommunication? _messages;
        private DateTime _asked = DateTime.MinValue;

        /// <summary>Starts listening. The link's own channel must have connected to the bus first.</summary>
        public void Start()
        {
            MessageCommunication messages = MessageCommunicationManager.Get(EnvironmentManager.Instance.MasterSite.ServerId)
                ?? throw new InvalidOperationException("The XProtect message bus is not available.");
            lock (_gate)
            {
                _messages = messages;
                _filters.Add(messages.RegisterCommunicationFilter(OnList, new CommunicationIdFilter(MessageCommunication.WhoAreOnlineResponse)));
                _filters.Add(messages.RegisterCommunicationFilter(OnArrived, new CommunicationIdFilter(MessageCommunication.NewEndPointIndication)));
                _filters.Add(messages.RegisterCommunicationFilter(OnLeft, new CommunicationIdFilter(MessageCommunication.EndPointCloseIndication)));
            }

            Ask();
        }

        /// <summary>The name at once, from what is already known. Null when the sender is not in the list.</summary>
        public string? TryNameOf(FQID? endPoint)
        {
            if (endPoint == null) return null;
            lock (_gate) return _names.TryGetValue(endPoint.ObjectId, out string? name) ? name : null;
        }

        /// <summary>
        /// The name, asking the bus for its list again and waiting a moment when the sender is not in
        /// it. Never call this on the thread that receives messages: the answer arrives on that thread.
        /// </summary>
        public string? NameOf(FQID? endPoint, TimeSpan wait)
        {
            string? name = TryNameOf(endPoint);
            if (name != null || endPoint == null) return name;

            _answered.Reset();
            if (!Ask()) return null;
            _answered.Wait(wait);
            return TryNameOf(endPoint);
        }

        public void Dispose()
        {
            lock (_gate)
            {
                MessageCommunication? messages = _messages;
                _messages = null;
                if (messages == null) return;
                foreach (object filter in _filters)
                {
                    try
                    {
                        messages.UnRegisterCommunicationFilter(filter);
                    }
                    catch (Exception)
                    {
                        // Expected when XProtect has already closed the connection.
                    }
                }

                _filters.Clear();
            }
        }

        /// <summary>Asks the bus who is connected. Returns false when it was not asked.</summary>
        private bool Ask()
        {
            MessageCommunication? messages;
            lock (_gate)
            {
                messages = _messages;
                if (messages == null) return false;

                // Several requests arriving together share one question.
                if (DateTime.UtcNow - _asked < AskAtMostEvery) return true;
                _asked = DateTime.UtcNow;
            }

            try
            {
                messages.TransmitMessage(new Message(MessageCommunication.WhoAreOnlineRequest), null, null, null);
                return true;
            }
            catch (Exception ex)
            {
                PluginLog.Error(nameof(SenderDirectory), ex);
                return false;
            }
        }

        private object? OnList(Message message, FQID destination, FQID sender)
        {
            try
            {
                // The whole list, as the bus has it now.
                if (message.Data is IEnumerable list && !(message.Data is string))
                {
                    lock (_gate)
                    {
                        foreach (object entry in list) Take(entry as EndPointIdentityData);
                    }
                }
                else
                {
                    lock (_gate) Take(message.Data as EndPointIdentityData);
                }

                _answered.Set();
            }
            catch (Exception ex)
            {
                PluginLog.Error(nameof(SenderDirectory), ex);
            }

            return null;
        }

        private object? OnArrived(Message message, FQID destination, FQID sender)
        {
            try
            {
                lock (_gate) Take(message.Data as EndPointIdentityData);
                _answered.Set();
            }
            catch (Exception ex)
            {
                PluginLog.Error(nameof(SenderDirectory), ex);
            }

            return null;
        }

        private object? OnLeft(Message message, FQID destination, FQID sender)
        {
            try
            {
                if (message.Data is EndPointIdentityData gone && gone.EndPointFQID != null)
                {
                    lock (_gate) _names.Remove(gone.EndPointFQID.ObjectId);
                }
            }
            catch (Exception ex)
            {
                PluginLog.Error(nameof(SenderDirectory), ex);
            }

            return null;
        }

        /// <summary>Call while holding the lock.</summary>
        private void Take(EndPointIdentityData? entry)
        {
            if (entry?.EndPointFQID == null || string.IsNullOrWhiteSpace(entry.IdentityName)) return;
            _names[entry.EndPointFQID.ObjectId] = entry.IdentityName.Trim();
        }
    }

    /// <summary>
    /// The Event Server's own answer to "may whoever sent this do it?". It puts the sender of a
    /// message to a name, asks XProtect's security service which account that is, and asks it whether
    /// that account's roles hold Intrusion's permission, the same permission the Smart Client checks
    /// before it sends. Whatever it cannot find out it says it does not know; it never guesses and never
    /// lets an error out.
    /// </summary>
    internal sealed class MipCommandAuthorizer : ICommandAuthorizer, IConfigureAuthorizer
    {
        private static readonly TimeSpan WaitForSender = TimeSpan.FromMilliseconds(1500);
        private static readonly TimeSpan KeepAccount = TimeSpan.FromMinutes(5);
        private static readonly TimeSpan KeepUnknownAccount = TimeSpan.FromSeconds(30);
        private static readonly TimeSpan KeepAnswer = TimeSpan.FromSeconds(30);

        /// <summary>What a program signed in through an external identity provider calls its user. XProtect does not pass on who it is.</summary>
        private const string ExternalSignIn = "Unknown OAuth user";

        private const string BasicPrefix = "[BASIC]\\";

        private readonly SenderDirectory _senders;
        private readonly object _gate = new object();
        private readonly Dictionary<string, Kept<Account?>> _accounts = new Dictionary<string, Kept<Account?>>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, Kept<bool>> _answers = new Dictionary<string, Kept<bool>>(StringComparer.Ordinal);

        public MipCommandAuthorizer(SenderDirectory senders)
        {
            _senders = senders ?? throw new ArgumentNullException(nameof(senders));
        }

        public string Identify(LinkMessage message)
        {
            string? name = _senders.TryNameOf(message?.From as FQID);
            return name == null || name == ExternalSignIn ? string.Empty : name;
        }

        public CommandVerdict Check(LinkMessage message, PanelRequest request)
        {
            if (request is null) throw new ArgumentNullException(nameof(request));
            return Decide(message, PanelPermissions.Needed(request), permission => PanelPermissions.Refusal(request, permission));
        }

        /// <summary>
        /// Whether the sender of a message may change Intrusion's settings (the cameras and device type of
        /// a panel's parts): Intrusion's Configure permission, or an administrator. Allowed, Denied (with
        /// the words to show) or Unknown (why it could not be found out), like <see cref="Check"/>.
        /// </summary>
        public CommandVerdict MayConfigure(LinkMessage message) =>
            Decide(message, new[] { PanelPermissions.Configure }, _ => PanelPermissions.ConfigureRefusal);

        /// <summary>Who sent it, and whether their roles hold every one of the permissions.</summary>
        private CommandVerdict Decide(LinkMessage message, IReadOnlyList<string> permissions, Func<string, string> refusal)
        {
            try
            {
                if (!(message?.From is FQID from)) return CommandVerdict.Unknown("The message does not say which program sent it.");

                string? name = _senders.NameOf(from, WaitForSender);
                if (name == null) return CommandVerdict.Unknown("The sender is not in XProtect's list of who is connected.");
                if (name == ExternalSignIn) return CommandVerdict.Unknown("The sender signed in through an external identity provider, and XProtect does not pass on who that is.");

                Account? account = AccountOf(name);
                if (account == null) return CommandVerdict.Unknown("XProtect's security service does not know an account by the sender's name.", name);

                // An administrator may do everything. Asked first, so that an administrator is never
                // turned away over how a single permission is looked up.
                if (account.IsAdministrator) return CommandVerdict.Allowed(name);

                // Intrusion's own permissions, the same for every panel: no panel item is needed.
                foreach (string permission in permissions)
                {
                    if (!Holds(account, permission)) return CommandVerdict.Denied(refusal(permission), name);
                }

                return CommandVerdict.Allowed(name);
            }
            catch (Exception ex)
            {
                // The kind of failure only: what it says could hold an account name.
                return CommandVerdict.Unknown("XProtect's permission lookup failed (" + Innermost(ex).GetType().Name + ").");
            }
        }

        private sealed class Account
        {
            public Account(string sid, List<string> groups, bool isAdministrator)
            {
                Sid = sid;
                Groups = groups;
                IsAdministrator = isAdministrator;
            }

            public string Sid { get; }

            public List<string> Groups { get; }

            public bool IsAdministrator { get; }
        }

        private readonly struct Kept<T>
        {
            public Kept(T value, DateTime until)
            {
                Value = value;
                Until = until;
            }

            public T Value { get; }

            public DateTime Until { get; }
        }

        /// <summary>
        /// The account XProtect's security service has under a name, with the roles and groups it is
        /// in. Kept for a few minutes: roles change rarely, and an action should not wait on a lookup
        /// that was made a moment ago.
        /// </summary>
        private Account? AccountOf(string name)
        {
            lock (_gate)
            {
                if (_accounts.TryGetValue(name, out Kept<Account?> kept) && kept.Until > DateTime.UtcNow) return kept.Value;
            }

            Account? account = FindAccount(name);
            lock (_gate)
            {
                _accounts[name] = new Kept<Account?>(account, DateTime.UtcNow + (account == null ? KeepUnknownAccount : KeepAccount));
            }

            return account;
        }

        private static Account? FindAccount(string name)
        {
            // A basic user may be announced with or without the marker XProtect writes in front of it.
            // Nothing else is tried: a shortened name could be somebody else's account.
            UserIdentification? user = ViaName(name);
            if (user == null && name.StartsWith(BasicPrefix, StringComparison.OrdinalIgnoreCase)) user = ViaName(name.Substring(BasicPrefix.Length));

            string? sid = string.IsNullOrWhiteSpace(user?.Sid) ? null : user!.Sid;
            var groups = new List<string>(user?.MemberOf ?? Array.Empty<string>());

            // A Windows account XProtect has no entry of its own for (it is in a role through a group)
            // still has a security identifier, which Windows knows.
            if (sid == null && name.IndexOf('\\') > 0 && !name.StartsWith(BasicPrefix, StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    sid = ((SecurityIdentifier)new NTAccount(name).Translate(typeof(SecurityIdentifier))).Value;
                }
                catch (Exception)
                {
                    // Not an account this server can look up.
                }
            }

            if (sid == null) return null;

            string administrators = SecurityAccess.AdministratorRoleId.ToString();
            bool administrator = groups.Any(g => string.Equals(g, administrators, StringComparison.OrdinalIgnoreCase));
            if (!administrator)
            {
                try
                {
                    administrator = SecurityAccess.IsMember(EnvironmentManager.Instance.MasterSite.ServerId, sid, administrators);
                }
                catch (Exception)
                {
                    // Then it is decided permission by permission.
                }
            }

            return new Account(sid, groups, administrator);
        }

        /// <summary>
        /// Asks XProtect's security service for an account by name. XProtect has this lookup but does
        /// not offer it to plugins by name, only by identifier, so it is reached the long way round.
        /// Null when it is not there in this version of XProtect, or the name is not known.
        /// </summary>
        private static UserIdentification? ViaName(string name)
        {
            MethodInfo? lookup = typeof(SecurityAccess).GetMethod("GetUserIdentificationViaName", BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Static);
            if (lookup == null) return null;

            LoginSettings? login = LoginSettingsCache.GetLoginSettings(EnvironmentManager.Instance.MasterSite.ServerId);
            if (login == null) return null;

            try
            {
                return lookup.Invoke(null, new object[] { name, login }) as UserIdentification;
            }
            catch (TargetInvocationException ex) when (ex.InnerException != null)
            {
                throw ex.InnerException;
            }
        }

        /// <summary>Whether the account's roles hold one of Intrusion's permissions. Kept for half a minute.</summary>
        private bool Holds(Account account, string permission)
        {
            string key = account.Sid + "|" + permission;
            lock (_gate)
            {
                if (_answers.TryGetValue(key, out Kept<bool> kept) && kept.Until > DateTime.UtcNow) return kept.Value;
            }

            bool holds = IntrusionPermissions.Holds(account.Sid, permission);
            lock (_gate)
            {
                if (_answers.Count > 2000) _answers.Clear();
                _answers[key] = new Kept<bool>(holds, DateTime.UtcNow + KeepAnswer);
            }

            return holds;
        }

        private static Exception Innermost(Exception ex)
        {
            while (ex.InnerException != null) ex = ex.InnerException;
            return ex;
        }
    }

    /// <summary>Sets the Event Server's permission check up, and reads the one word that says how much it may decide.</summary>
    internal static class PermissionCheck
    {
        private const string FileName = "permission-check.txt";

        /// <summary>%ProgramData%\XpIntrusion\permission-check.txt: one word, off, observe, enforce or strict.</summary>
        public static string SettingsFile => Path.Combine(DataFolder.Path, FileName);

        /// <summary>The mode as the file says it now. Observing when there is no file, or it cannot be read.</summary>
        public static PermissionCheckMode Mode()
        {
            try
            {
                string file = SettingsFile;
                return File.Exists(file) ? PermissionGate.ParseMode(File.ReadAllText(file)) : PermissionCheckMode.Observe;
            }
            catch (Exception)
            {
                return PermissionCheckMode.Observe;
            }
        }

        /// <summary>
        /// Makes the gate the link asks before it carries an action out. Null when the check cannot
        /// be set up at all, in which case actions are carried out as they were before there was one.
        /// </summary>
        public static PermissionGate? Start(Action<string, Exception?> log, out SenderDirectory? senders)
        {
            senders = null;
            try
            {
                var directory = new SenderDirectory();
                directory.Start();
                senders = directory;

                PermissionCheckMode mode = Mode();
                PluginLog.Info(nameof(PermissionCheck), "Permission check: " + mode.ToString().ToLowerInvariant() + ". " + Explain(mode)
                    + " To change it, put one word (off, observe, enforce or strict) in " + SettingsFile + "; it is read again for every action.");
                return new PermissionGate(new MipCommandAuthorizer(directory), Mode, log);
            }
            catch (Exception ex)
            {
                PluginLog.Error(nameof(PermissionCheck), ex);
                PluginLog.Info(nameof(PermissionCheck), "The permission check could not be set up. Actions are carried out on the client's own check, as before.");
                return null;
            }
        }

        private static string Explain(PermissionCheckMode mode)
        {
            switch (mode)
            {
                case PermissionCheckMode.Off: return "The Event Server does not check who sends an action; the client's own check is all there is.";
                case PermissionCheckMode.Enforce: return "An action from a user whose role does not allow it is refused. One the check cannot decide is carried out and logged.";
                case PermissionCheckMode.Strict: return "An action is refused unless the check finds that the user's role allows it.";
                default: return "Every action is carried out as before, and what the check would have decided is logged.";
            }
        }
    }
}
