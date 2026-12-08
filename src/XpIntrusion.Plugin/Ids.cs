using System;

namespace XpIntrusion.Plugin
{
    /// <summary>Fixed ids. Never change one after release: XProtect stores them in its configuration and rules.</summary>
    internal static class Ids
    {
        public static readonly Guid Plugin = new Guid("6f2b6c1e-3a7d-4c55-9b0e-2f4d8a1c7e10");

        /// <summary>
        /// The panels under "Intrusion Events" in the Management Client (Rules and Events). Items of this kind are
        /// never kept in XProtect's configuration: each stands for a panel the Event Server reports.
        /// </summary>
        public static readonly Guid EventsKind = new Guid("a0dd228c-830c-4f23-a588-ce65265d6698");

        /// <summary>The kind of item an intrusion panel is in XProtect's configuration.</summary>
        public static readonly Guid PanelKind = new Guid("ab84e39d-0c4c-41b3-9684-1626ead0571b");

        /// <summary>A panel's areas, as items under the panel, and its points, as items under their area. Made from what the panel reports.</summary>
        public static readonly Guid AreaKind = new Guid("ba167f39-abba-4196-ab0a-d2466217b2b2");
        public static readonly Guid PointKind = new Guid("abaa339a-9fe7-429b-8f4d-ec56232f789f");

        /// <summary>
        /// "Intrusion Panels" under Devices: a heading with the makes of panel under it. It has no items
        /// of its own. The Bosch panels under it are the <see cref="PanelKind"/> items, exactly as before.
        /// </summary>
        public static readonly Guid RootKind = new Guid("23fd5c6a-ba0c-4cc6-9c82-d1c61d2efc77");

        /// <summary>
        /// A panel's sections in the Management Client's tree: Areas, Doors, Outputs and the rest. They
        /// are not kept in XProtect's configuration; they are worked out from the panel they hang under.
        /// </summary>
        public static readonly Guid SectionKind = new Guid("d47d82e5-98cb-4da4-9d71-b64107330582");

        /// <summary>
        /// What else a panel has, each as items made from what the panel reports. Doors, outputs,
        /// devices, user groups, authority levels and schedules are kept under the panel; users are
        /// kept under their user group.
        /// </summary>
        public static readonly Guid DoorKind = new Guid("61ecbe42-a06a-47ea-a512-2359fa6161bd");
        public static readonly Guid OutputKind = new Guid("10178fa5-c87e-45f8-a917-295dbb7c4322");
        public static readonly Guid DeviceKind = new Guid("960bedb4-0bd6-40e1-b1ee-9c2ffc2ad114");
        public static readonly Guid UserGroupKind = new Guid("f5dd0a5f-2d99-4db5-91a0-fc24139f5873");
        public static readonly Guid UserKind = new Guid("d5751c05-2ac1-457e-9fe9-823d3a884c20");
        public static readonly Guid AuthorityKind = new Guid("0f0c06c8-da7f-4a86-be2e-5fe9f1aef6a9");
        public static readonly Guid ScheduleKind = new Guid("e32940e0-d2c7-4bba-82a2-bc8e49f84efa");

        /// <summary>The XProtect kind of each of those, and back.</summary>
        public static Guid KindOf(XpIntrusion.Core.Config.PanelItemKind kind)
        {
            switch (kind)
            {
                case XpIntrusion.Core.Config.PanelItemKind.Device: return DeviceKind;
                case XpIntrusion.Core.Config.PanelItemKind.Door: return DoorKind;
                case XpIntrusion.Core.Config.PanelItemKind.Output: return OutputKind;
                case XpIntrusion.Core.Config.PanelItemKind.UserGroup: return UserGroupKind;
                case XpIntrusion.Core.Config.PanelItemKind.User: return UserKind;
                case XpIntrusion.Core.Config.PanelItemKind.AuthorityLevel: return AuthorityKind;
                default: return ScheduleKind;
            }
        }

        /// <summary>DMP panels, beside Bosch under Intrusion Panels. Nothing can be added there yet.</summary>
        public static readonly Guid DmpKind = new Guid("b1854c82-d8e4-403c-8ffb-3721cb5f5cd6");

        /// <summary>Properties kept on panel, area and point items.</summary>
        public const string NumberProperty = "Number";
        public const string Camera1Property = "Camera1";
        public const string Camera2Property = "Camera2";

        /// <summary>Kept on a point item: the kind of device an administrator chose for it, by its name in the code. Not there when none was chosen.</summary>
        public const string DeviceTypeProperty = "DeviceType";

        public static readonly Guid EventServerPlugin = new Guid("b34305d2-05e7-4780-918f-c7f10fdf3196");

        /// <summary>Where the Event Server publishes the public key the Management Client encrypts passcodes with.</summary>
        public static readonly Guid KeyOptions = new Guid("9a5c7802-6859-4061-942a-bf1a095385f8");

        /// <summary>The group the plugin's events appear under in rules and alarm definitions. The events' own ids are in the core's catalog.</summary>
        public static readonly Guid EventGroup = new Guid("fd69a670-2da1-4e76-a472-6de64501d509");

        /// <summary>Role permissions administrators grant in the Management Client.</summary>
        public const string ActionRead = "GENERIC_READ";
        public const string ActionWrite = "GENERIC_WRITE";
        public const string ActionArm = XpIntrusion.Core.Link.PanelPermissions.Arm;
        public const string ActionBypass = XpIntrusion.Core.Link.PanelPermissions.Bypass;
        public const string ActionOutputs = XpIntrusion.Core.Link.PanelPermissions.Outputs;
        public const string ActionDoors = XpIntrusion.Core.Link.PanelPermissions.Doors;

        /// <summary>The Management Client asking the Event Server for its public key, and the answer.</summary>
        public const string KeyRequest = "XpIntrusion.KeyRequest";
        public const string KeyReply = "XpIntrusion.KeyReply";

        /// <summary>
        /// A file with this name beside the plugin makes the Smart Client show made-up data instead of
        /// asking the Event Server. For development only; the installer never puts it there.
        /// </summary>
        public const string DemoMarkerFile = "demo-data.txt";

        /// <summary>
        /// A file with this name beside the plugin turns on programming shared across panels (People, Schedules,
        /// Permission Levels, Panel Groups): the Event Server keeps and applies it, the Smart Client shows its
        /// pages. Without it, the default since 2026-12-08, the pages are hidden and the Event Server writes
        /// nothing to any panel from it, whatever was saved before. The installer never puts it there.
        /// </summary>
        public const string SharedPagesMarkerFile = "shared-pages.txt";

        /// <summary>True when <paramref name="file"/> is beside the plugin's own assembly.</summary>
        public static bool MarkerPresent(string file)
        {
            try
            {
                string? folder = System.IO.Path.GetDirectoryName(typeof(Ids).Assembly.Location);
                return folder != null && System.IO.File.Exists(System.IO.Path.Combine(folder, file));
            }
            catch (System.Exception)
            {
                return false;
            }
        }
    }
}
