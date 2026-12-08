using System;
using VideoOS.Platform;
using VideoOS.Platform.Util;

namespace XpIntrusion.Plugin
{
    /// <summary>
    /// Asks XProtect whether a role allows one of Intrusion's permissions. They are the plugin's own
    /// (<see cref="IntrusionPluginDefinition.SecurityActions"/>): XProtect keeps them in a security
    /// namespace with the plugin's id, on one object with that same id
    /// (SecurityAccess.CheckPermission(Guid pluginDefinitionId, …), 2026 R1), so no item is needed.
    ///
    /// XProtect's security server works out a user's groups by itself from the identifier it is given
    /// (SecurityClientXPCOWrapper.QueryAccessControlList → HasPermissionByActionList(namespace, identity,
    /// actions, object)); the groups SecurityAccess takes in some overloads are not used.
    /// </summary>
    internal static class IntrusionPermissions
    {
        /// <summary>Whether the signed-in user's roles allow it. Anything that goes wrong counts as no.</summary>
        public static bool SignedInUser(string action)
        {
            try
            {
                // Throws when the roles do not allow it.
                SecurityAccess.CheckPermission(Ids.Plugin, action);
                return true;
            }
            catch (Exception)
            {
                return false;
            }
        }

        /// <summary>
        /// Whether another user's roles allow it, by the user's security identifier. True or false when
        /// XProtect said; an error other than XProtect's "not permitted" is left to the caller, which
        /// reports it as not known.
        /// </summary>
        public static bool Holds(string sid, string action)
        {
            if (string.IsNullOrWhiteSpace(sid)) throw new ArgumentException("No security identifier.", nameof(sid));
            try
            {
                SecurityAccess.CheckPermission(Ids.Plugin, action, sid);
                return true;
            }
            catch (NotAuthorizedMIPException)
            {
                return false;
            }
        }
    }
}
