using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using VideoOS.Platform;
using VideoOS.Platform.Login;
using VideoOS.Platform.Util;
using VideoOS.Platform.Util.ImageServer;
using XpIntrusion.Core.Config;
using XpIntrusion.Core.Link;
using XpIntrusion.Core.Model;

namespace XpIntrusion.Plugin.Server
{
    /// <summary>
    /// Each thing's settings on the Event Server: the cameras that go with a panel, area, point, door,
    /// output or keypad, and a point's device type. Kept in %ProgramData%\XpIntrusion\settings.json and
    /// changed from the Smart Client's Workspace. They used to be kept on the Intrusion Panels items in
    /// the Management Client; the first time this runs they are brought over from there, once.
    /// </summary>
    internal static class ThingSettingsHost
    {
        /// <summary>Loads the settings (bringing the items' settings over the first time), and starts answering clients.</summary>
        public static SettingsLinkServer Start(IMessageChannel channel, SenderDirectory? senders, Action<string, Exception?> log)
        {
            var store = new SettingsStore(DataFolder.Path);
            ThingSettings current = ThingSettings.Empty;
            try
            {
                // No file yet: nothing is set (no cameras, guessed device types). Settings are no longer brought
                // over from the old Intrusion Panels items; those are removed by OldItemsCleanup.
                if (store.Exists) current = store.Load();
            }
            catch (Exception ex)
            {
                // Without them every thing shows its guessed device type and no cameras; nothing else stops.
                PluginLog.Error(nameof(ThingSettingsHost), ex);
            }

            // The version starts from the clock, so a client never takes a restarted server's set for one it already has.
            current = current.AtVersion(Math.Max(current.Version, DateTime.UtcNow.Ticks));

            // Allowed to whoever's role holds Intrusion's Configure permission (administrators always), as
            // XProtect's own message bus identifies the sender, never by the name a client gives.
            MipCommandAuthorizer? authorizer = senders == null ? null : new MipCommandAuthorizer(senders);
            Func<LinkMessage, string, bool> mayConfigure = authorizer == null
                ? (message, user) => true
                : (message, user) =>
                {
                    CommandVerdict verdict = authorizer.MayConfigure(message);
                    if (verdict.Kind != CommandVerdictKind.Allowed) log("Settings change refused: " + verdict.Reason, null);
                    return verdict.Kind == CommandVerdictKind.Allowed;
                };
            if (senders == null) PluginLog.Info(nameof(ThingSettingsHost), "Who changes settings cannot be checked here (the permission check did not start), so every change is kept and logged.");

            var server = new SettingsLinkServer(store, current, channel, mayConfigure, log);
            server.Start();
            return server;
        }

        /// <summary>
        /// Whether the sender of a message is an XProtect administrator. Settings are for everyone, so only
        /// an administrator changes them. Who sent it is what XProtect's message bus says, not what the
        /// client wrote in the message.
        /// </summary>
        private static bool IsAdministrator(SenderDirectory senders, LinkMessage message)
        {
            try
            {
                string? name = senders.NameOf(message.From as FQID, TimeSpan.FromMilliseconds(1500));
                if (string.IsNullOrEmpty(name)) return false;

                UserIdentification? user = ViaName(name!);
                if (user == null && name!.StartsWith("[BASIC]\\", StringComparison.OrdinalIgnoreCase)) user = ViaName(name.Substring("[BASIC]\\".Length));
                if (user == null || string.IsNullOrWhiteSpace(user.Sid)) return false;

                string administrators = SecurityAccess.AdministratorRoleId.ToString();
                if ((user.MemberOf ?? Array.Empty<string>()).Any(g => string.Equals(g, administrators, StringComparison.OrdinalIgnoreCase))) return true;
                return SecurityAccess.IsMember(EnvironmentManager.Instance.MasterSite.ServerId, user.Sid, administrators);
            }
            catch (Exception ex)
            {
                PluginLog.Info(nameof(ThingSettingsHost), "Could not tell whether the sender of a settings change is an administrator (" + ex.GetType().Name + ").");
                return false;
            }
        }

        /// <summary>XProtect has this lookup but offers it to plugins only by identifier, so it is reached the long way round.</summary>
        private static UserIdentification? ViaName(string name)
        {
            MethodInfo? lookup = typeof(SecurityAccess).GetMethod("GetUserIdentificationViaName", BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Static);
            LoginSettings? login = LoginSettingsCache.GetLoginSettings(EnvironmentManager.Instance.MasterSite.ServerId);
            if (lookup == null || login == null) return null;
            try
            {
                return lookup.Invoke(null, new object[] { name, login }) as UserIdentification;
            }
            catch (TargetInvocationException)
            {
                return null;
            }
        }
    }
}
