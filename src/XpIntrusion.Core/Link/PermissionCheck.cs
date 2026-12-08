using System;
using System.Collections.Generic;
using XpIntrusion.Core.Feed;

namespace XpIntrusion.Core.Link
{
    /// <summary>
    /// The role permissions an administrator grants for Intrusion, and which of them a request needs.
    /// The Smart Client checks them before it sends, and the Event Server checks them again before it
    /// carries anything out: both ask here, so the two can never disagree about what is needed.
    ///
    /// They are the plugin's own permissions (XProtect's "overall" security for a plugin: Roles in the
    /// Management Client, under the plugin's name), not a panel item's, so they hold for every panel and
    /// do not depend on any item existing.
    /// </summary>
    public static class PanelPermissions
    {
        public const string Arm = "ARM_DISARM";
        public const string Bypass = "BYPASS_POINTS";
        public const string Outputs = "CONTROL_OUTPUTS";
        public const string Doors = "CONTROL_DOORS";

        /// <summary>Changing Intrusion's own settings: the cameras and device type of a panel's parts.</summary>
        public const string Configure = "CONFIGURE";

        /// <summary>
        /// Every permission, as XProtect registers them, in this order. XProtect's server refuses a change
        /// to the order of a permission list it already holds ("Modifying order of MIP SecurityAction list
        /// is not supported", seen 2026-11-20), so this list may only ever grow AT THE END. The last three
        /// are the ones XProtect adds by itself when a plugin does not name them, in the place and with the
        /// names it gives them: naming them here keeps the list exactly as XProtect would make it, and lets
        /// anything new go after them.
        /// </summary>
        public static IReadOnlyList<KeyValuePair<string, string>> Declared { get; } = new[]
        {
            new KeyValuePair<string, string>(Arm, "Arm and Disarm"),
            new KeyValuePair<string, string>(Bypass, "Bypass Points"),
            new KeyValuePair<string, string>(Outputs, "Control Outputs"),
            new KeyValuePair<string, string>(Doors, "Control Doors"),
            new KeyValuePair<string, string>(Configure, "Configure"),
            new KeyValuePair<string, string>("GENERIC_READ", "Read"),
            new KeyValuePair<string, string>("GENERIC_WRITE", "Edit"),
            new KeyValuePair<string, string>("ADMIN_SECURITY", "Manage security"),
        };

        /// <summary>
        /// Every permission the request needs. Silencing bells and resetting sensors go with arming
        /// and disarming. Arming over open points bypasses them, so it takes both.
        /// </summary>
        public static IReadOnlyList<string> Needed(PanelRequest request)
        {
            if (request is null) throw new ArgumentNullException(nameof(request));
            if (request.IsAboutPoints) return new[] { Bypass };
            if (request.IsAboutOutputs) return new[] { Outputs };
            if (request.IsAboutDoors) return new[] { Doors };
            if (request.BypassOpen && request.IsArming) return new[] { Arm, Bypass };
            return new[] { Arm };
        }

        /// <summary>The permission as the Management Client lists it under Roles.</summary>
        public static string Name(string permission)
        {
            switch (permission)
            {
                case Arm: return "Arm and Disarm";
                case Bypass: return "Bypass Points";
                case Outputs: return "Control Outputs";
                case Doors: return "Control Doors";
                case Configure: return "Configure";
                default: return permission;
            }
        }

        /// <summary>What to tell an operator whose role lacks a permission the request needs.</summary>
        public static string Refusal(PanelRequest request, string missing)
        {
            if (request is null) throw new ArgumentNullException(nameof(request));
            return request.BypassOpen && request.IsArming && missing == Bypass
                ? "Your XProtect role allows arming but not bypassing points. An administrator can allow it under Roles in the Management Client, under Intrusion. Nothing was sent."
                : "Your XProtect role does not allow " + Name(missing) + ". An administrator can allow it under Roles in the Management Client, under Intrusion. Nothing was sent.";
        }

        /// <summary>What to tell someone whose role does not allow changing Intrusion's settings.</summary>
        public const string ConfigureRefusal =
            "Your XProtect role does not allow changing Intrusion's settings. An administrator can allow it under Roles in the Management Client, under Intrusion (Configure). Nothing was changed.";
    }

    public enum CommandVerdictKind
    {
        Allowed,
        Denied,

        /// <summary>It could not be found out: who sent the message, or what their role allows.</summary>
        Unknown,
    }

    /// <summary>What the Event Server found when it checked for itself whether the sender of an action may do it.</summary>
    public sealed class CommandVerdict
    {
        private CommandVerdict(CommandVerdictKind kind, string reason, string user)
        {
            Kind = kind;
            Reason = reason ?? string.Empty;
            User = (user ?? string.Empty).Trim();
        }

        public CommandVerdictKind Kind { get; }

        /// <summary>
        /// For a denial: why, in words the operator can act on. For unknown: what could not be found
        /// out, for the log. Never a name.
        /// </summary>
        public string Reason { get; }

        /// <summary>The sender's name as XProtect itself knows it. Empty when that is not known.</summary>
        public string User { get; }

        public static CommandVerdict Allowed(string user = "") => new CommandVerdict(CommandVerdictKind.Allowed, string.Empty, user);

        public static CommandVerdict Denied(string reason, string user = "") => new CommandVerdict(CommandVerdictKind.Denied, reason, user);

        public static CommandVerdict Unknown(string why, string user = "") => new CommandVerdict(CommandVerdictKind.Unknown, why, user);
    }

    /// <summary>
    /// Finds out who sent a message and whether their XProtect role allows what it asks. The plugin
    /// implements this over XProtect; tests use one that answers from a list.
    /// </summary>
    public interface ICommandAuthorizer
    {
        /// <summary>
        /// Whether the sender of the message may do what the request asks. May take a moment, because it
        /// asks XProtect, so it is never called on the thread that receives messages.
        /// </summary>
        CommandVerdict Check(LinkMessage message, PanelRequest request);

        /// <summary>
        /// The sender's name as XProtect itself knows it, or empty. Must answer at once from what is
        /// already known: it is called on the thread that receives messages.
        /// </summary>
        string Identify(LinkMessage message);
    }

    /// <summary>
    /// Finds out whether the sender of a message may change Intrusion's settings (Configure). Apart from
    /// <see cref="ICommandAuthorizer"/> so that an authorizer that only checks panel actions still works.
    /// </summary>
    public interface IConfigureAuthorizer
    {
        /// <summary>Allowed, Denied (with the words to show) or Unknown (why). May take a moment: never called on the thread that receives messages.</summary>
        CommandVerdict MayConfigure(LinkMessage message);
    }

    /// <summary>How much the Event Server's own permission check is allowed to decide.</summary>
    public enum PermissionCheckMode
    {
        /// <summary>No check. The client's own check is all there is.</summary>
        Off,

        /// <summary>Everything is carried out as without the check, and what the check found is written to the log.</summary>
        Observe,

        /// <summary>What the check denies is refused. What it cannot decide is carried out, and logged.</summary>
        Enforce,

        /// <summary>What the check denies is refused, and so is what it cannot decide.</summary>
        Strict,
    }

    /// <summary>What becomes of one request after the check.</summary>
    public sealed class CommandDecision
    {
        private CommandDecision(bool carryOut, string refusal, string user)
        {
            CarryOut = carryOut;
            Refusal = refusal;
            User = user;
        }

        public bool CarryOut { get; }

        /// <summary>Why not, in words for the operator. Empty when it is carried out.</summary>
        public string Refusal { get; }

        /// <summary>The name to keep with the request: who asked, for the log, the history and the incidents.</summary>
        public string User { get; }

        public static CommandDecision Go(string user) => new CommandDecision(true, string.Empty, user ?? string.Empty);

        public static CommandDecision Refuse(string why, string user) => new CommandDecision(false, why ?? string.Empty, user ?? string.Empty);
    }

    /// <summary>
    /// Puts the check and its mode together: asks the authorizer, writes one line to the log for each
    /// request, and says whether the request is carried out and under whose name.
    ///
    /// While only observing, nothing changes: every request is carried out and keeps the name the
    /// client gave. Once enforcing, the name XProtect knows the sender by is used when it is known,
    /// because a name a client sends is only what that client says.
    /// </summary>
    public sealed class PermissionGate
    {
        private readonly ICommandAuthorizer _authorizer;
        private readonly Func<PermissionCheckMode> _mode;
        private readonly Action<string, Exception?> _log;
        private readonly TimeSpan _limit;

        /// <param name="mode">Asked for each request, so the mode can be changed while the server runs.</param>
        /// <param name="log">Called with a line for the Event Server's log. The lines never hold a name.</param>
        /// <param name="limit">
        /// How long the check may take. One that takes longer counts as not knowing: an operator's
        /// action must not be carried out long after the operator has given up waiting for it.
        /// </param>
        public PermissionGate(ICommandAuthorizer authorizer, Func<PermissionCheckMode> mode, Action<string, Exception?>? log = null, TimeSpan? limit = null)
        {
            _authorizer = authorizer ?? throw new ArgumentNullException(nameof(authorizer));
            _mode = mode ?? throw new ArgumentNullException(nameof(mode));
            _log = log ?? ((text, ex) => { });
            _limit = limit ?? TimeSpan.FromSeconds(8);
        }

        /// <summary>The mode right now. If it cannot be read, observing: the mode that cannot get in anything's way.</summary>
        public PermissionCheckMode Mode
        {
            get
            {
                try
                {
                    return _mode();
                }
                catch (Exception)
                {
                    return PermissionCheckMode.Observe;
                }
            }
        }

        /// <summary>
        /// One word, as it stands in the settings file. Anything else, or nothing, is observing.
        /// </summary>
        public static PermissionCheckMode ParseMode(string? text)
        {
            string[] words = (text ?? string.Empty).Split(new[] { ' ', '\t', '\r', '\n', '﻿' }, StringSplitOptions.RemoveEmptyEntries);
            string word = words.Length > 0 ? words[0].ToLowerInvariant() : string.Empty;
            switch (word)
            {
                case "off": return PermissionCheckMode.Off;
                case "enforce": return PermissionCheckMode.Enforce;
                case "strict": return PermissionCheckMode.Strict;
                default: return PermissionCheckMode.Observe;
            }
        }

        /// <summary>Whether a request is carried out, and under whose name.</summary>
        /// <param name="claimedUser">The name the client sent with the request.</param>
        /// <param name="under">The mode to judge it under, when the caller has already read it. Left out, the mode as it is now.</param>
        public CommandDecision Decide(LinkMessage message, PanelRequest request, string claimedUser, PermissionCheckMode? under = null)
        {
            if (message is null) throw new ArgumentNullException(nameof(message));
            if (request is null) throw new ArgumentNullException(nameof(request));
            claimedUser ??= string.Empty;

            PermissionCheckMode mode = under ?? Mode;
            if (mode == PermissionCheckMode.Off) return CommandDecision.Go(claimedUser);

            CommandVerdict verdict;
            try
            {
                // On a thread of its own, so that a check that hangs can be given up on. Whatever it
                // answers after that is no longer wanted.
                System.Threading.Tasks.Task<CommandVerdict?> asking = System.Threading.Tasks.Task.Run(() => (CommandVerdict?)_authorizer.Check(message, request));
                if (asking.Wait(_limit))
                {
                    verdict = asking.Result ?? CommandVerdict.Unknown("The check gave no answer.");
                }
                else
                {
                    _ = asking.ContinueWith(t => _ = t.Exception, System.Threading.Tasks.TaskContinuationOptions.OnlyOnFaulted);
                    verdict = CommandVerdict.Unknown("The check took longer than " + (int)Math.Ceiling(_limit.TotalSeconds) + " seconds.");
                }
            }
            catch (Exception ex)
            {
                // The type of the failure only: what it says could hold a name.
                Exception cause = ex is AggregateException many && many.InnerException != null ? many.InnerException : ex;
                verdict = CommandVerdict.Unknown("The check itself failed (" + cause.GetType().Name + ").");
            }

            bool enforcing = mode == PermissionCheckMode.Enforce || mode == PermissionCheckMode.Strict;
            string user = enforcing && verdict.User.Length > 0 ? verdict.User : claimedUser;
            string what = "Permission check (" + mode.ToString().ToLowerInvariant() + "): " + request.Action + " on panel " + request.PanelId.ToString("D") + ": ";
            string needs = "Needs " + string.Join(" and ", Names(request)) + ".";

            switch (verdict.Kind)
            {
                case CommandVerdictKind.Allowed:
                    _log(what + "allowed." + SameName(verdict, claimedUser), null);
                    return CommandDecision.Go(user);

                case CommandVerdictKind.Denied:
                    if (enforcing)
                    {
                        _log(what + "denied, and refused. " + needs + SameName(verdict, claimedUser), null);
                        return CommandDecision.Refuse(verdict.Reason.Length > 0 ? verdict.Reason : PanelPermissions.Refusal(request, string.Empty), user);
                    }

                    _log(what + "denied. Carried out all the same, because the check is only observing. " + needs + SameName(verdict, claimedUser), null);
                    return CommandDecision.Go(user);

                default:
                    if (mode == PermissionCheckMode.Strict)
                    {
                        _log(what + "unknown, and refused. " + verdict.Reason, null);
                        return CommandDecision.Refuse(
                            ("The Event Server could not check that your XProtect role allows this, so nothing was sent. " + verdict.Reason).Trim(), user);
                    }

                    _log(what + "unknown. Carried out. " + verdict.Reason, null);
                    return CommandDecision.Go(user);
            }
        }

        /// <summary>
        /// Whether a change to Intrusion's settings (cameras, device types) is made, and under whose name.
        /// Stricter than for panel actions: whatever the mode (except Off, where the client's own check is
        /// all there is), a change is only made when the check says the sender's role allows Configure.
        /// Denied or not known, it is refused: settings change how the system is set up, and a panel
        /// action's "carried out all the same while observing" is not right for that.
        /// </summary>
        /// <param name="what">A few words for the log line, with no names in them ("cameras of point 14").</param>
        public CommandDecision DecideConfigure(LinkMessage message, string claimedUser, string what)
        {
            if (message is null) throw new ArgumentNullException(nameof(message));
            claimedUser ??= string.Empty;

            PermissionCheckMode mode = Mode;
            if (mode == PermissionCheckMode.Off) return CommandDecision.Go(claimedUser);

            CommandVerdict verdict;
            if (!(_authorizer is IConfigureAuthorizer configure))
            {
                verdict = CommandVerdict.Unknown("This Event Server cannot check the Configure permission.");
            }
            else
            {
                try
                {
                    System.Threading.Tasks.Task<CommandVerdict?> asking = System.Threading.Tasks.Task.Run(() => (CommandVerdict?)configure.MayConfigure(message));
                    if (asking.Wait(_limit))
                    {
                        verdict = asking.Result ?? CommandVerdict.Unknown("The check gave no answer.");
                    }
                    else
                    {
                        _ = asking.ContinueWith(t => _ = t.Exception, System.Threading.Tasks.TaskContinuationOptions.OnlyOnFaulted);
                        verdict = CommandVerdict.Unknown("The check took longer than " + (int)Math.Ceiling(_limit.TotalSeconds) + " seconds.");
                    }
                }
                catch (Exception ex)
                {
                    Exception cause = ex is AggregateException many && many.InnerException != null ? many.InnerException : ex;
                    verdict = CommandVerdict.Unknown("The check itself failed (" + cause.GetType().Name + ").");
                }
            }

            // The name XProtect knows the sender by, when it is known: the change is kept under it.
            string user = verdict.User.Length > 0 ? verdict.User : claimedUser;
            string line = "Settings check (" + mode.ToString().ToLowerInvariant() + "): " + (what ?? string.Empty) + ": ";
            switch (verdict.Kind)
            {
                case CommandVerdictKind.Allowed:
                    _log(line + "allowed.", null);
                    return CommandDecision.Go(user);
                case CommandVerdictKind.Denied:
                    _log(line + "denied, and refused. Needs Configure.", null);
                    return CommandDecision.Refuse(verdict.Reason.Length > 0 ? verdict.Reason : PanelPermissions.ConfigureRefusal, user);
                default:
                    _log(line + "unknown, and refused. " + verdict.Reason, null);
                    return CommandDecision.Refuse(("The Event Server could not check that your XProtect role allows changing Intrusion's settings, so nothing was changed. " + verdict.Reason).Trim(), user);
            }
        }

        /// <summary>
        /// The name to keep with something an operator did that needs no permission of its own, such as
        /// a note in an incident. The one XProtect knows the sender by, once enforcing and when it is
        /// known at once; the one the client gave otherwise.
        /// </summary>
        public string NameFor(LinkMessage message, string claimedUser)
        {
            claimedUser ??= string.Empty;
            PermissionCheckMode mode = Mode;
            if (mode != PermissionCheckMode.Enforce && mode != PermissionCheckMode.Strict) return claimedUser;

            try
            {
                string known = (_authorizer.Identify(message) ?? string.Empty).Trim();
                return known.Length > 0 ? known : claimedUser;
            }
            catch (Exception)
            {
                return claimedUser;
            }
        }

        private static IEnumerable<string> Names(PanelRequest request)
        {
            foreach (string permission in PanelPermissions.Needed(request)) yield return PanelPermissions.Name(permission);
        }

        /// <summary>
        /// Whether the name the client sent is the one XProtect knows the sender by. Said in the log
        /// without either name, so that it can be seen before enforcing whether names would change.
        /// </summary>
        private static string SameName(CommandVerdict verdict, string claimedUser)
        {
            if (verdict.User.Length == 0) return " The sender's own name is not known.";
            return string.Equals(verdict.User, claimedUser.Trim(), StringComparison.OrdinalIgnoreCase)
                ? " The name the client gave is the sender's own."
                : " The name the client gave is not the sender's own.";
        }
    }
}
