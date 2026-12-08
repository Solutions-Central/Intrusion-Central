using System;
using System.Collections.Generic;
using System.Linq;
using VideoOS.Platform;
using VideoOS.Platform.Login;
using VideoOS.Platform.Util;
using XpIntrusion.Ui.Video;

namespace XpIntrusion.Plugin.Client
{
    /// <summary>What the Smart Client's Settings dialog needs from XProtect: the cameras the user can see, and whether the user is an administrator.</summary>
    internal static class ClientSettings
    {
        /// <summary>Every camera the signed-in user can see, by name. Cameras the user may not see are not in their configuration.</summary>
        public static IReadOnlyList<CameraChoice> Cameras()
        {
            var cameras = new List<CameraChoice>();
            try
            {
                void Walk(IEnumerable<Item> items, int depth)
                {
                    if (depth > 12) return;
                    foreach (Item item in items)
                    {
                        if (item.FQID.Kind == Kind.Camera && item.FQID.FolderType == FolderType.No)
                        {
                            if (cameras.TrueForAll(c => c.Id != item.FQID.ObjectId)) cameras.Add(new CameraChoice(item.FQID.ObjectId, item.Name));
                            continue;
                        }

                        Walk(item.GetChildren() ?? new List<Item>(), depth + 1);
                    }
                }

                Walk(Configuration.Instance.GetItemsByKind(Kind.Camera) ?? new List<Item>(), 0);
            }
            catch (Exception ex)
            {
                PluginLog.Error(nameof(ClientSettings) + "." + nameof(Cameras), ex);
            }

            return cameras.OrderBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        }

        /// <summary>
        /// Whether the signed-in user is in XProtect's Administrators role. Only then is Settings offered:
        /// settings are for everyone. The Event Server checks again before it keeps a change.
        /// </summary>
        public static bool IsAdministrator()
        {
            try
            {
                ServerId server = EnvironmentManager.Instance.MasterSite.ServerId;
                LoginSettings? login = LoginSettingsCache.GetLoginSettings(server);
                var user = login?.UserInformation;
                if (user == null) return false;

                string administrators = SecurityAccess.AdministratorRoleId.ToString();
                if ((user.MemberOf ?? Array.Empty<string>()).Any(g => string.Equals(g, administrators, StringComparison.OrdinalIgnoreCase))) return true;
                return !string.IsNullOrWhiteSpace(user.Sid) && SecurityAccess.IsMember(server, user.Sid, administrators);
            }
            catch (Exception ex)
            {
                PluginLog.Info(nameof(ClientSettings), "Could not tell whether the signed-in user is an administrator (" + ex.GetType().Name + "). Settings are not offered.");
                return false;
            }
        }
    }
}
