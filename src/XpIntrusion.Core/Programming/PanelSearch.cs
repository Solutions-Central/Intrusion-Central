using System;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Text;

namespace XpIntrusion.Core.Programming
{
    /// <summary>The range of addresses Find Panels asks, and the line a found panel is added to Access Control with.</summary>
    public static class PanelSearch
    {
        /// <summary>The most addresses one search asks: one /24.</summary>
        public const int MostAddresses = 254;

        /// <summary>
        /// Checks a range: two IPv4 addresses in the same /24, the first not after the second. Returns the
        /// problem in plain words, or null when the range can be searched.
        /// </summary>
        public static string? Problem(string? from, string? to, string? port, out int count)
        {
            count = 0;
            if (!TryAddress(from, out byte[] a)) return "The first address is not an IPv4 address like 192.168.1.1.";
            if (!TryAddress(to, out byte[] b)) return "The last address is not an IPv4 address like 192.168.1.254.";
            if (a[0] != b[0] || a[1] != b[1] || a[2] != b[2]) return "Both addresses must be in the same range (the first three numbers the same).";
            if (a[3] > b[3]) return "The first address comes after the last.";
            if (!int.TryParse(port, NumberStyles.Integer, CultureInfo.InvariantCulture, out int p) || p < 1 || p > 65535) return "The port must be a number from 1 to 65535.";
            count = b[3] - a[3] + 1;
            return count > MostAddresses ? "At most " + MostAddresses + " addresses can be searched at once." : null;
        }

        private static bool TryAddress(string? text, out byte[] bytes)
        {
            bytes = Array.Empty<byte>();
            string t = (text ?? string.Empty).Trim();
            if (t.Split('.').Length != 4 || !IPAddress.TryParse(t, out IPAddress? ip) || ip.AddressFamily != System.Net.Sockets.AddressFamily.InterNetwork) return false;
            bytes = ip.GetAddressBytes();
            return true;
        }

        /// <summary>
        /// A found panel as one entry of an Intrusion Panels integration's Panels list ("Name=address:port").
        /// Characters the list uses to separate entries are left out of the name.
        /// </summary>
        public static string AccessControlLine(string? name, string address, int port)
        {
            var clean = new StringBuilder();
            foreach (char c in (name ?? string.Empty).Trim())
            {
                if (c == '=' || c == ';' || c == '\r' || c == '\n') continue;
                clean.Append(c);
            }

            string n = clean.ToString().Trim();
            if (n.Length == 0) n = "Panel " + address;
            return n + "=" + address.Trim() + (port == Config.PanelList.DefaultPort ? string.Empty : ":" + port.ToString(CultureInfo.InvariantCulture));
        }

        /// <summary>What a found panel's row says about its automation connection and whether XProtect has it.</summary>
        public static string State(DiscoveredPanel panel, string? knownName)
        {
            if (panel.KnownPanelId != null) return "In XProtect" + (string.IsNullOrEmpty(knownName) ? string.Empty : " as " + knownName);
            return panel.AutomationReady ? "New · Ready to Add" : "New · Turn On Automation at the Panel First";
        }

        /// <summary>The checklist for a panel straight from the box, before XProtect can take it over.</summary>
        public static readonly string[] PrepareSteps =
        {
            "Give the panel a fixed network address (at its keypad's installer menu or in RPS), so it never moves.",
            "Turn on its automation connection (Mode 2) and set an automation passcode of 6 to 24 characters.",
            "Search again here: the panel shows as New · Ready to Add. Copy its line into the Panels list of an Intrusion Panels integration in the Management Client (Access Control), with the automation passcode.",
            "XProtect reads its programming. From then on users, schedules, names and the rest are programmed from the Workspace.",
        };

        /// <summary>Whether a found panel's address is already one XProtect has (by address and port).</summary>
        public static bool SameTarget(DiscoveredPanel a, string host, int port) =>
            string.Equals(a.Address.Trim(), host.Trim(), StringComparison.OrdinalIgnoreCase) && a.Port == port;

        /// <summary>The found panels in address order (numerically, not as text).</summary>
        public static System.Collections.Generic.IReadOnlyList<DiscoveredPanel> InOrder(System.Collections.Generic.IEnumerable<DiscoveredPanel> panels) =>
            panels.OrderBy(p => IPAddress.TryParse(p.Address, out IPAddress? ip) ? BitConverter.ToUInt32(ip.GetAddressBytes().Reverse().ToArray(), 0) : uint.MaxValue).ThenBy(p => p.Port).ToList();
    }
}
