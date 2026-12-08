using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using XpIntrusion.Core.Model;

namespace XpIntrusion.Core.Config
{
    /// <summary>
    /// What a panel has besides its areas and points, each of which gets an XProtect item under the
    /// panel. In the order they are made: a user group before the users in it.
    /// </summary>
    public enum PanelItemKind
    {
        Device = 1,
        Door,
        Output,
        UserGroup,
        User,
        AuthorityLevel,
        Schedule,
    }

    /// <summary>An item as it should be, from what the panel reports.</summary>
    /// <param name="ParentId">The panel's id, or for a user the id of the user's group.</param>
    /// <param name="Facts">What the item's page shows about it, by the name each is kept under, in the order shown.</param>
    public sealed record WantedItem(PanelItemKind Kind, Guid Id, Guid ParentId, int Number, string Name, IReadOnlyList<KeyValuePair<string, string>> Facts);

    /// <summary>An item as XProtect's configuration has it now.</summary>
    public sealed record StoredItem(PanelItemKind Kind, Guid Id, Guid ParentId, int Number, string Name, IReadOnlyDictionary<string, string> Facts);

    public enum PanelItemChangeKind
    {
        Create,

        /// <summary>The name, or something its page shows, is no longer what the panel says.</summary>
        Update,

        /// <summary>A user was put in another group. The item keeps its id.</summary>
        Move,

        /// <summary>The panel no longer has it. Only for what holds nothing an administrator set.</summary>
        Remove,
    }

    /// <summary>One thing to do to bring the items in step with the panel.</summary>
    /// <param name="Facts">For Create, Update and Move: every fact the item should carry afterwards.</param>
    public sealed record PanelItemChange(PanelItemChangeKind Change, PanelItemKind Kind, Guid Id, Guid ParentId, int Number, string Name, IReadOnlyList<KeyValuePair<string, string>> Facts);

    /// <summary>What a panel's items should be, and which kinds that is known for.</summary>
    public sealed class PanelItemList
    {
        public PanelItemList(IReadOnlyList<WantedItem> items, IReadOnlyCollection<PanelItemKind> known)
        {
            Items = items;
            Known = known;
        }

        public IReadOnlyList<WantedItem> Items { get; }

        /// <summary>
        /// The kinds the panel has been read for. A kind that is not here is left exactly as it is:
        /// nobody knows what the panel has of it, which is not the same as the panel having none.
        /// </summary>
        public IReadOnlyCollection<PanelItemKind> Known { get; }
    }

    /// <summary>
    /// Works out the XProtect items for a panel's doors, outputs, devices, user groups, users,
    /// authority levels and schedules, and what to change so the items match the panel.
    ///
    /// Doors, outputs and devices are never removed: an administrator chooses cameras on them and
    /// rules can name them, exactly as with areas and points. Users, groups, authority levels and
    /// schedules only mirror the panel and hold nothing of their own, so one the panel no longer
    /// has is removed.
    /// </summary>
    public static class PanelItems
    {
        public const string Status = "Status";
        public const string Firmware = "Firmware";
        public const string Group = "UserGroup";
        public const string Authority = "Authority";
        public const string Allows = "Allows";
        public const string Runs = "Runs";
        public const string Enabled = "Enabled";
        public const string Holidays = "Holidays";
        public const string KeypadEdit = "KeypadEdit";

        private const string NotAnswering = "Not Answering";

        /// <summary>The words a fact is shown under on an item's page.</summary>
        public static string Label(string fact)
        {
            switch (fact)
            {
                case Group: return "User Group";
                case Authority: return "Authority";
                case Allows: return "Allows";
                case Runs: return "Runs";
                case Enabled: return "Enabled";
                case Holidays: return "On Holidays";
                case KeypadEdit: return "Time Can Be Changed at a Keypad";
                default: return fact;
            }
        }

        /// <summary>The facts an item of each kind carries, in the order its page shows them.</summary>
        public static IReadOnlyList<string> FactsOf(PanelItemKind kind)
        {
            switch (kind)
            {
                case PanelItemKind.Device: return new[] { Status, Firmware };
                case PanelItemKind.User: return new[] { Group, Authority };
                case PanelItemKind.AuthorityLevel: return new[] { Allows };
                case PanelItemKind.Schedule: return new[] { Runs, Enabled, Holidays, KeypadEdit };
                default: return Array.Empty<string>();
            }
        }

        /// <summary>Whether items of a kind are removed when the panel no longer has them.</summary>
        public static bool MirrorsPanel(PanelItemKind kind) =>
            kind == PanelItemKind.UserGroup || kind == PanelItemKind.User || kind == PanelItemKind.AuthorityLevel || kind == PanelItemKind.Schedule;

        public static Guid IdOf(Guid panelId, PanelItemKind kind, int number)
        {
            switch (kind)
            {
                case PanelItemKind.Device: return ItemIds.Device(panelId, number);
                case PanelItemKind.Door: return ItemIds.Door(panelId, number);
                case PanelItemKind.Output: return ItemIds.Output(panelId, number);
                case PanelItemKind.UserGroup: return ItemIds.UserGroup(panelId, number);
                case PanelItemKind.User: return ItemIds.User(panelId, number);
                case PanelItemKind.AuthorityLevel: return ItemIds.AuthorityLevel(panelId, number);
                default: return ItemIds.Schedule(panelId, number);
            }
        }

        /// <summary>The items a panel's doors, outputs and programming call for. Nothing is known of a panel that is not online.</summary>
        public static PanelItemList Wanted(PanelState panel)
        {
            if (panel is null) throw new ArgumentNullException(nameof(panel));

            var items = new List<WantedItem>();
            var known = new HashSet<PanelItemKind>();
            if (panel.Connection != ConnectionState.Online) return new PanelItemList(items, known);

            WantedItem Make(PanelItemKind kind, int number, string name, Guid? parent = null, params KeyValuePair<string, string>[] facts) =>
                new WantedItem(kind, IdOf(panel.Id, kind, number), parent ?? panel.Id, number, name, facts);
            KeyValuePair<string, string> Fact(string name, string value) => new KeyValuePair<string, string>(name, value);

            if (panel.Doors != null)
            {
                known.Add(PanelItemKind.Door);
                foreach (DoorState door in panel.Doors.Where(d => d.Number > 0)) items.Add(Make(PanelItemKind.Door, door.Number, Named("Door", door.Number, door.Name)));
            }

            if (panel.Outputs != null)
            {
                known.Add(PanelItemKind.Output);
                foreach (OutputState output in panel.Outputs.Where(o => o.Number > 0)) items.Add(Make(PanelItemKind.Output, output.Number, Named("Output", output.Number, output.Name)));
            }

            // The devices as they are now, which also keeps one that stopped answering; else as the set-up read them.
            IReadOnlyList<PanelDevice>? devices = panel.Devices ?? panel.Programming?.Devices;
            if (devices != null)
            {
                known.Add(PanelItemKind.Device);
                foreach (PanelDevice device in devices.OrderBy(d => KindOrder(d.Kind)).ThenBy(d => d.Address))
                {
                    items.Add(Make(PanelItemKind.Device, device.Number, device.Name, null, Fact(Status, device.StatusText), Fact(Firmware, device.Firmware)));
                }
            }

            PanelProgramming? programming = panel.Programming;
            if (programming == null) return new PanelItemList(items, known);

            // Users hang under their groups, so the two are only known together.
            if (programming.UserGroups != null && programming.Users != null)
            {
                known.Add(PanelItemKind.UserGroup);
                known.Add(PanelItemKind.User);

                IReadOnlyList<PanelUserGroup> groups = programming.ListedGroups();
                foreach (PanelUserGroup group in groups) items.Add(Make(PanelItemKind.UserGroup, group.Number, PanelProgramming.GroupName(group)));

                Dictionary<int, string> levelNames = (programming.AuthorityLevels ?? Array.Empty<PanelAuthorityLevel>()).ToDictionary(l => l.Number, l => l.Name);
                foreach (PanelUser user in programming.Users.Where(u => u.Number >= 0).OrderBy(u => u.Number))
                {
                    PanelUserGroup group = groups.FirstOrDefault(g => g.Number == user.Group) ?? new PanelUserGroup(0, string.Empty);
                    items.Add(Make(PanelItemKind.User, user.Number, Named("User", user.Number, user.Name), IdOf(panel.Id, PanelItemKind.UserGroup, group.Number),
                        Fact(Group, group.Number == 0 ? "None" : PanelProgramming.GroupName(group)),
                        Fact(Authority, AuthorityText(user, levelNames))));
                }
            }

            if (programming.AuthorityLevels != null)
            {
                known.Add(PanelItemKind.AuthorityLevel);
                foreach (PanelAuthorityLevel level in programming.AuthorityLevels.OrderBy(l => l.Number))
                {
                    items.Add(Make(PanelItemKind.AuthorityLevel, level.Number, Named("Authority Level", level.Number, level.Name), null,
                        Fact(Allows, level.Allows.Count == 0 ? "Nothing" : string.Join(", ", level.Allows))));
                }
            }

            if (programming.Schedules != null)
            {
                known.Add(PanelItemKind.Schedule);
                foreach (PanelSchedule schedule in programming.Schedules.OrderBy(s => s.Number))
                {
                    items.Add(Make(PanelItemKind.Schedule, schedule.Number, "Schedule " + schedule.Number.ToString(CultureInfo.InvariantCulture) + " · " + schedule.Summary, null,
                        Fact(Runs, schedule.DaysText + " at " + schedule.TimeText),
                        Fact(Enabled, schedule.Enabled ? "Yes" : "No"),
                        Fact(Holidays, schedule.SkipsHolidays ? "Does Not Run" : "Runs as on Any Day"),
                        Fact(KeypadEdit, schedule.EditableAtKeypad ? "Yes" : "No")));
                }
            }

            return new PanelItemList(items, known);
        }

        /// <summary>
        /// What to change. In order: what to make or correct, a group before its users; then what to
        /// remove, users before their group.
        /// </summary>
        public static IReadOnlyList<PanelItemChange> Plan(PanelItemList wanted, IReadOnlyList<StoredItem> stored)
        {
            if (wanted is null) throw new ArgumentNullException(nameof(wanted));
            if (stored is null) throw new ArgumentNullException(nameof(stored));

            Dictionary<Guid, StoredItem> byId = stored.GroupBy(s => s.Id).ToDictionary(g => g.Key, g => g.First());
            var wantedIds = new HashSet<Guid>(wanted.Items.Select(i => i.Id));
            var changes = new List<PanelItemChange>();

            foreach (WantedItem item in wanted.Items.Where(i => wanted.Known.Contains(i.Kind)).OrderBy(i => (int)i.Kind))
            {
                if (!byId.TryGetValue(item.Id, out StoredItem? existing))
                {
                    changes.Add(new PanelItemChange(PanelItemChangeKind.Create, item.Kind, item.Id, item.ParentId, item.Number, item.Name, item.Facts));
                }
                else if (existing.ParentId != item.ParentId)
                {
                    changes.Add(new PanelItemChange(PanelItemChangeKind.Move, item.Kind, item.Id, item.ParentId, item.Number, item.Name, item.Facts));
                }
                else if (existing.Name != item.Name || !Same(item.Facts, existing.Facts))
                {
                    changes.Add(new PanelItemChange(PanelItemChangeKind.Update, item.Kind, item.Id, item.ParentId, item.Number, item.Name, item.Facts));
                }
            }

            foreach (StoredItem gone in stored.Where(s => wanted.Known.Contains(s.Kind) && !wantedIds.Contains(s.Id)).OrderByDescending(s => (int)s.Kind))
            {
                if (MirrorsPanel(gone.Kind))
                {
                    changes.Add(new PanelItemChange(PanelItemChangeKind.Remove, gone.Kind, gone.Id, gone.ParentId, gone.Number, gone.Name, Array.Empty<KeyValuePair<string, string>>()));
                }
                else if (gone.Kind == PanelItemKind.Device && (!gone.Facts.TryGetValue(Status, out string? status) || status != NotAnswering))
                {
                    // A device that was there and no longer answers is kept and says so. That is how a keypad
                    // that has gone quiet is told from a position that never had one.
                    var facts = new List<KeyValuePair<string, string>> { new KeyValuePair<string, string>(Status, NotAnswering) };
                    if (gone.Facts.TryGetValue(Firmware, out string? firmware)) facts.Add(new KeyValuePair<string, string>(Firmware, firmware));
                    changes.Add(new PanelItemChange(PanelItemChangeKind.Update, gone.Kind, gone.Id, gone.ParentId, gone.Number, gone.Name, facts));
                }
            }

            return changes;
        }

        /// <summary>"Level 1 · Master in Areas 1 to 4", or one such part per level, or that the user has none.</summary>
        public static string AuthorityText(PanelUser user, IReadOnlyDictionary<int, string> levelNames)
        {
            if (user is null) throw new ArgumentNullException(nameof(user));
            if (user.Authority.Count == 0) return "None in Any Area";

            var parts = new List<string>();
            foreach (IGrouping<int, KeyValuePair<int, int>> level in user.Authority.GroupBy(a => a.Value).OrderBy(g => g.Key))
            {
                string name = levelNames != null && levelNames.TryGetValue(level.Key, out string? text) && !string.IsNullOrWhiteSpace(text) ? " · " + text.Trim() : string.Empty;
                List<int> areas = level.Select(a => a.Key).OrderBy(a => a).ToList();
                parts.Add("Level " + level.Key.ToString(CultureInfo.InvariantCulture) + name + " in " + Areas(areas));
            }

            return string.Join("; ", parts);
        }

        /// <summary>"Area 2", "Areas 1 and 3", "Areas 1 to 4", "Areas 1, 2 and 5".</summary>
        private static string Areas(List<int> areas)
        {
            string N(int n) => n.ToString(CultureInfo.InvariantCulture);
            if (areas.Count == 1) return "Area " + N(areas[0]);
            if (areas.Count >= 3 && areas[areas.Count - 1] - areas[0] == areas.Count - 1) return "Areas " + N(areas[0]) + " to " + N(areas[areas.Count - 1]);
            return "Areas " + string.Join(", ", areas.Take(areas.Count - 1).Select(N)) + " and " + N(areas[areas.Count - 1]);
        }

        private static bool Same(IReadOnlyList<KeyValuePair<string, string>> wanted, IReadOnlyDictionary<string, string> stored) =>
            wanted.All(f => stored.TryGetValue(f.Key, out string? value) && value == f.Value);

        /// <summary>Keypads first, then what people touch less: door controllers, modules, power, network, wireless.</summary>
        private static int KindOrder(PanelDeviceKind kind)
        {
            switch (kind)
            {
                case PanelDeviceKind.Keypad: return 0;
                case PanelDeviceKind.DoorController: return 1;
                case PanelDeviceKind.InputModule: return 2;
                case PanelDeviceKind.OutputModule: return 3;
                case PanelDeviceKind.PowerSupply: return 4;
                case PanelDeviceKind.NetworkModule: return 5;
                default: return 6;
            }
        }

        private static string Named(string what, int number, string text)
        {
            string trimmed = (text ?? string.Empty).Trim();
            string numbered = what + " " + number.ToString(CultureInfo.InvariantCulture);

            // A name the panel made up from the number adds nothing: "Door 1 · Door 1".
            return trimmed.Length == 0 || string.Equals(trimmed, numbered, StringComparison.OrdinalIgnoreCase) ? numbered : numbered + " · " + trimmed;
        }
    }
}
