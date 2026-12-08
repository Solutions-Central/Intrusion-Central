using System.Collections.Generic;
using XpIntrusion.Core.Model;

namespace XpIntrusion.Core.Feed
{
    /// <summary>Made-up programming for the demo's first panel, so the pages that list it can be built and looked at without a panel.</summary>
    public static class DemoProgramming
    {
        public static PanelProgramming Headquarters()
        {
            KeyValuePair<int, int> In(int area, int level) => new KeyValuePair<int, int>(area, level);
            IReadOnlyList<bool> Days(string days)
            {
                // "SMTWTFS", a dot for a day it does not run on.
                var list = new List<bool>();
                foreach (char c in days) list.Add(c != '.');
                return list;
            }

            return new PanelProgramming(
                new List<PanelDevice>
                {
                    new PanelDevice(PanelDeviceKind.Keypad, 1, "1.1.22", true, false, false, 13650),
                    new PanelDevice(PanelDeviceKind.Keypad, 2, "1.1.22", true, false, false, 13410),
                    new PanelDevice(PanelDeviceKind.Keypad, 3, "1.0.9", false, false, false, null),
                    new PanelDevice(PanelDeviceKind.DoorController, 1, "1.6.3", true, false, false, 13690),
                    new PanelDevice(PanelDeviceKind.InputModule, 1, "2.0.4", true, true, false, 13580),
                    new PanelDevice(PanelDeviceKind.WirelessReceiver, 1, "3.1.0", true, false, false, 13770),
                },
                new List<PanelUserGroup>
                {
                    new PanelUserGroup(1, "Day Shift"),
                    new PanelUserGroup(2, "Night Shift"),
                    new PanelUserGroup(3, "Cleaning Crew"),
                },
                new List<PanelUser>
                {
                    new PanelUser(1, "Operator 1", 0, new[] { In(1, 1), In(2, 1), In(3, 1), In(4, 1), In(5, 1), In(6, 1) }),
                    new PanelUser(2, "Operator 2", 1, new[] { In(1, 2), In(2, 2), In(4, 2) }),
                    new PanelUser(3, "Operator 3", 1, new[] { In(1, 2), In(2, 2) }),
                    new PanelUser(4, "Operator 4", 2, new[] { In(2, 3), In(5, 3) }),
                    new PanelUser(12, "Cleaner 1", 3, new[] { In(1, 4), In(4, 4) }),
                    new PanelUser(13, "Cleaner 2", 3, new KeyValuePair<int, int>[0]),
                },
                new List<PanelAuthorityLevel>
                {
                    new PanelAuthorityLevel(1, "Manager", new[] { "Arm", "Disarm", "Arm Over Open Points", "Bypass Points", "Silence Bells and Reset Sensors", "Control Outputs", "Control Doors", "Change Users", "Change Schedules", "Run Tests", "View Status and History" }),
                    new PanelAuthorityLevel(2, "Supervisor", new[] { "Arm", "Disarm", "Bypass Points", "Silence Bells and Reset Sensors", "Control Doors", "View Status and History" }),
                    new PanelAuthorityLevel(3, "Staff", new[] { "Arm", "Disarm", "View Status and History" }),
                    new PanelAuthorityLevel(4, "Arm Only", new[] { "Arm" }),
                },
                new List<PanelSchedule>
                {
                    new PanelSchedule(1, true, Days(".MTWTF."), 0, 0, 22, 30, true, false),
                    new PanelSchedule(2, true, Days(".MTWTF."), 0, 0, 6, 0, true, true),
                    new PanelSchedule(3, false, Days("S.....S"), 0, 0, 18, 0, false, false),
                    new PanelSchedule(4, true, Days("......."), 12, 31, 16, 0, false, false),
                },
                "3.15.24");
        }
    }
}
