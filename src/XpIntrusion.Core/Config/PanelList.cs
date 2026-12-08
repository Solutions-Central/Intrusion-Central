using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace XpIntrusion.Core.Config
{
    /// <summary>One panel's entry in a Panels list: its name, address and port.</summary>
    public sealed record PanelListEntry(string Name, string Host, int Port);

    /// <summary>
    /// Many panels in one XProtect Access integration, for sites with hundreds: one "Name=address[:port]"
    /// an entry, separated by ";" or new lines. A name may be left out ("192.168.1.5"), and so may the port (7700).
    /// </summary>
    public static class PanelList
    {
        public const int DefaultPort = 7700;

        /// <summary>The entries, or null and the reason when one cannot be understood. Nothing written is an empty list.</summary>
        public static (List<PanelListEntry>? Entries, string Problem) Parse(string? text)
        {
            var entries = new List<PanelListEntry>();
            foreach (string raw in (text ?? string.Empty).Split(new[] { ';', '\n', '\r' }, StringSplitOptions.RemoveEmptyEntries))
            {
                string line = raw.Trim();
                if (line.Length == 0) continue;
                int eq = line.IndexOf('=');
                string name = eq > 0 ? line.Substring(0, eq).Trim() : string.Empty;
                string target = (eq > 0 ? line.Substring(eq + 1) : line).Trim();
                int port = DefaultPort;

                // One colon is a port. More than one is an IPv6 address without a port.
                int colon = target.LastIndexOf(':');
                if (colon > 0 && target.IndexOf(':') == colon)
                {
                    if (!int.TryParse(target.Substring(colon + 1), NumberStyles.Integer, CultureInfo.InvariantCulture, out port) || port < 1 || port > 65535)
                    {
                        return (null, "The port in \"" + line + "\" must be a number from 1 to 65535.");
                    }

                    target = target.Substring(0, colon).Trim();
                }

                if (target.Length == 0) return (null, "\"" + line + "\" has no address.");
                entries.Add(new PanelListEntry(name.Length > 0 ? name : target, target, port));
            }

            if (entries.GroupBy(e => e.Host.ToLowerInvariant() + ":" + e.Port).Any(g => g.Count() > 1)) return (null, "The same address and port is listed twice.");
            return (entries, string.Empty);
        }
    }
}
