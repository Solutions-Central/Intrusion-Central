using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace XpIntrusion.Core.Model
{
    /// <summary>The kinds of device on a panel's bus that are listed. The numbers are part of each device's id and must never change.</summary>
    public enum PanelDeviceKind
    {
        InputModule = 1,
        WirelessReceiver = 2,
        PowerSupply = 3,
        OutputModule = 4,
        NetworkModule = 5,
        Keypad = 7,
        DoorController = 8,
    }

    /// <summary>A keypad or module on the panel's bus.</summary>
    /// <param name="Address">Its position among devices of its kind: keypad 1, keypad 2.</param>
    /// <param name="Firmware">Its firmware version, or empty when it did not say.</param>
    /// <param name="Answering">False when the panel has lost it: it was there and is not answering now.</param>
    /// <param name="Millivolts">The voltage at the device, when it reports one.</param>
    /// <param name="LastChange">When its status last changed, or null when that is not known.</param>
    public sealed record PanelDevice(PanelDeviceKind Kind, int Address, string Firmware, bool Answering, bool Tampered, bool Trouble, int? Millivolts,
        DateTimeOffset? LastChange = null)
    {
        /// <summary>One number for the device among all of a panel's devices.</summary>
        public int Number => (int)Kind * 1000 + Address;

        public string Name => KindName(Kind) + " " + Address.ToString(CultureInfo.InvariantCulture);

        public string StatusText => !Answering ? "Not Answering" : Tampered ? "Tampered" : Trouble ? "Trouble" : "Normal";

        /// <summary>True while anything is wrong with it.</summary>
        public bool HasProblem => !Answering || Tampered || Trouble;

        /// <summary>Whether another reading of the device says the same about how it is doing.</summary>
        public bool SameStatus(PanelDevice other) =>
            other != null && other.Answering == Answering && other.Tampered == Tampered && other.Trouble == Trouble;

        /// <summary>The kind and address back from <see cref="Number"/>, or null for a number no device has.</summary>
        public static (PanelDeviceKind Kind, int Address)? FromNumber(int number)
        {
            int kind = number / 1000, address = number % 1000;
            if (address <= 0 || !Enum.IsDefined(typeof(PanelDeviceKind), kind)) return null;
            return ((PanelDeviceKind)kind, address);
        }

        public static string KindName(PanelDeviceKind kind)
        {
            switch (kind)
            {
                case PanelDeviceKind.Keypad: return "Keypad";
                case PanelDeviceKind.DoorController: return "Door Controller";
                case PanelDeviceKind.InputModule: return "Input Module";
                case PanelDeviceKind.OutputModule: return "Output Module";
                case PanelDeviceKind.PowerSupply: return "Power Supply";
                case PanelDeviceKind.NetworkModule: return "Network Module";
                default: return "Wireless Receiver";
            }
        }
    }

    /// <param name="Number">The group's number on the panel. Group 0 stands for users that are in no group.</param>
    public sealed record PanelUserGroup(int Number, string Name);

    /// <summary>One of the panel's users. Never the passcode: it is not kept anywhere.</summary>
    /// <param name="Group">The user's group, or 0 for none.</param>
    /// <param name="Authority">The user's authority level in each area where the user has any, by area number.</param>
    public sealed record PanelUser(int Number, string Name, int Group, IReadOnlyList<KeyValuePair<int, int>> Authority);

    /// <param name="Allows">What a user at this level may do, in plain words, most important first.</param>
    public sealed record PanelAuthorityLevel(int Number, string Name, IReadOnlyList<string> Allows);

    /// <summary>When one of the panel's schedules runs. What it does when it runs is set in the panel's programming and is not told.</summary>
    /// <param name="Days">Sunday first. All false for a schedule that runs on one date.</param>
    /// <param name="Month">The month of a schedule that runs on one date each year, or 0.</param>
    public sealed record PanelSchedule(int Number, bool Enabled, IReadOnlyList<bool> Days, int Month, int Day, int Hour, int Minute, bool SkipsHolidays, bool EditableAtKeypad)
    {
        private static readonly string[] DayNames = { "Sun", "Mon", "Tue", "Wed", "Thu", "Fri", "Sat" };

        /// <summary>"10:30 PM"</summary>
        public string TimeText => new DateTime(2000, 1, 1, Math.Min(23, Math.Max(0, Hour)), Math.Min(59, Math.Max(0, Minute)), 0).ToString("h:mm tt", CultureInfo.InvariantCulture);

        /// <summary>"Every Day", "Mon to Fri", "Sat, Sun", or "March 15" for a schedule that runs on one date.</summary>
        public string DaysText
        {
            get
            {
                if (Month >= 1 && Month <= 12 && Day >= 1)
                {
                    return CultureInfo.InvariantCulture.DateTimeFormat.GetMonthName(Month) + " " + Day.ToString(CultureInfo.InvariantCulture);
                }

                List<int> on = Enumerable.Range(0, 7).Where(i => i < Days.Count && Days[i]).ToList();
                if (on.Count == 0) return "No Days";
                if (on.Count == 7) return "Every Day";

                // A run of three or more days in a row reads better as a range.
                bool run = on.Count >= 3 && on[on.Count - 1] - on[0] == on.Count - 1;
                if (run) return DayNames[on[0]] + " to " + DayNames[on[on.Count - 1]];

                // The weekend is Saturday and Sunday in that order, though Sunday is the first day.
                if (on.Count == 2 && on[0] == 0 && on[1] == 6) return "Sat, Sun";
                return string.Join(", ", on.Select(i => DayNames[i]));
            }
        }

        /// <summary>"Mon to Fri · 10:30 PM", with "Off" in front when it is not enabled.</summary>
        public string Summary => (Enabled ? string.Empty : "Off · ") + DaysText + " · " + TimeText;
    }

    /// <summary>
    /// How a panel is set up, beyond its areas and points. Each list is null until it has been read
    /// from the panel: empty means the panel has none, null means nobody knows.
    /// </summary>
    /// <param name="Firmware">The panel's own firmware version, or empty when it did not say.</param>
    public sealed record PanelProgramming(
        IReadOnlyList<PanelDevice>? Devices,
        IReadOnlyList<PanelUserGroup>? UserGroups,
        IReadOnlyList<PanelUser>? Users,
        IReadOnlyList<PanelAuthorityLevel>? AuthorityLevels,
        IReadOnlyList<PanelSchedule>? Schedules,
        string Firmware = "")
    {
        public static PanelProgramming Unknown { get; } = new PanelProgramming(null, null, null, null, null);

        /// <summary>The name of a user group: its own, or its number when it has none.</summary>
        public static string GroupName(PanelUserGroup group) =>
            group.Number == 0 ? "No User Group"
            : string.IsNullOrWhiteSpace(group.Name) ? "User Group " + group.Number.ToString(CultureInfo.InvariantCulture)
            : "User Group " + group.Number.ToString(CultureInfo.InvariantCulture) + " · " + group.Name.Trim();

        /// <summary>
        /// The groups to list: every group that has a name or a user in it, and "No User Group" when
        /// there are users in none. A panel has dozens of groups and most stand empty.
        /// </summary>
        public IReadOnlyList<PanelUserGroup> ListedGroups()
        {
            if (UserGroups == null || Users == null) return Array.Empty<PanelUserGroup>();

            var used = new HashSet<int>(Users.Select(u => u.Group));
            var listed = UserGroups.Where(g => g.Number > 0 && (!string.IsNullOrWhiteSpace(g.Name) || used.Contains(g.Number))).ToList();

            // A user may name a group the panel did not list. It is shown all the same, so no user goes missing.
            foreach (int number in used.Where(n => n > 0 && listed.All(g => g.Number != n)).OrderBy(n => n)) listed.Add(new PanelUserGroup(number, string.Empty));
            listed = listed.OrderBy(g => g.Number).ToList();
            if (used.Contains(0)) listed.Add(new PanelUserGroup(0, string.Empty));
            return listed;
        }
    }
}
