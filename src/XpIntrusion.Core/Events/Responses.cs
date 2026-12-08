using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using XpIntrusion.Core.Config;

namespace XpIntrusion.Core.Events
{
    /// <summary>How important an alarm the Event Server raises is, as XProtect ranks alarms (1 is highest).</summary>
    public enum AlarmPriority
    {
        None = 0,
        High = 1,
        Medium = 2,
        Low = 3,
    }

    /// <summary>What happens in XProtect when one kind of event happens: an alarm, recording, both or neither.</summary>
    /// <param name="Alarm">The priority of the XProtect alarm to raise, or None for no alarm.</param>
    /// <param name="RecordSeconds">How long the event's cameras record after it, or 0 for not at all.</param>
    public sealed record Response(AlarmPriority Alarm, int RecordSeconds)
    {
        public static Response Nothing { get; } = new Response(AlarmPriority.None, 0);
    }

    /// <summary>
    /// What the Event Server does in XProtect for each kind of event, so a site works as soon as its
    /// panels are added: alarms for alarms and troubles, and the linked cameras recording whenever a
    /// point, area, door or output changes. Kept in %ProgramData%\XpIntrusion\responses.txt, one
    /// "EventKind = alarm high, record 120" a line, written with the defaults the first time so an
    /// administrator can change them. A kind left out of the file keeps its default.
    /// </summary>
    public sealed class Responses
    {
        private readonly Dictionary<PanelEventKind, Response> _byKind;

        private Responses(Dictionary<PanelEventKind, Response> byKind)
        {
            _byKind = byKind;
        }

        public const int AlarmRecordSeconds = 120;
        public const int ChangeRecordSeconds = 30;

        public static Responses Defaults { get; } = new Responses(DefaultTable());

        private static Dictionary<PanelEventKind, Response> DefaultTable()
        {
            var table = new Dictionary<PanelEventKind, Response>();
            foreach (EventCatalog.Entry entry in EventCatalog.All) table[entry.Kind] = new Response(AlarmPriority.None, ChangeRecordSeconds);

            table[PanelEventKind.PointAlarm] = new Response(AlarmPriority.High, AlarmRecordSeconds);
            foreach (PanelEventKind trouble in new[] { PanelEventKind.PointTrouble, PanelEventKind.DoorTrouble, PanelEventKind.DeviceTrouble, PanelEventKind.PanelTrouble, PanelEventKind.PanelOffline })
            {
                table[trouble] = new Response(AlarmPriority.Medium, ChangeRecordSeconds);
            }

            // Coming back is not news worth video of its own: what went wrong was already recorded.
            foreach (PanelEventKind back in new[] { PanelEventKind.PanelOnline, PanelEventKind.PanelTroubleCleared, PanelEventKind.DeviceRestored })
            {
                table[back] = Response.Nothing;
            }

            return table;
        }

        public Response For(PanelEventKind kind) => _byKind.TryGetValue(kind, out Response? r) ? r : Response.Nothing;

        /// <summary>The file's text for these responses, every kind on its own line, with a short explanation first.</summary>
        public string ToText()
        {
            var lines = new List<string>
            {
                "# What the Intrusion Event Server does in XProtect for each kind of event.",
                "# One line a kind: Kind = alarm high|medium|low|none, record <seconds> (0 for no recording).",
                "# Recording uses the cameras chosen with Settings... in the Workspace: the point's own, else its",
                "# area's, else the panel's. A kind left out keeps its default. Read again whenever this file changes.",
            };
            foreach (EventCatalog.Entry entry in EventCatalog.All)
            {
                Response r = For(entry.Kind);
                lines.Add(entry.Kind + " = alarm " + r.Alarm.ToString().ToLowerInvariant() + ", record " + r.RecordSeconds.ToString(CultureInfo.InvariantCulture));
            }

            return string.Join("\r\n", lines) + "\r\n";
        }

        /// <summary>Reads the file's text over the defaults. Lines that cannot be read are listed in <paramref name="problems"/> and left at their default.</summary>
        public static Responses Parse(string? text, out IReadOnlyList<string> problems)
        {
            var table = new Dictionary<PanelEventKind, Response>(Defaults._byKind);
            var found = new List<string>();
            foreach (string raw in (text ?? string.Empty).Split('\n'))
            {
                string line = raw.Trim();
                if (line.Length == 0 || line.StartsWith("#", StringComparison.Ordinal)) continue;

                int eq = line.IndexOf('=');
                if (eq <= 0 || !Enum.TryParse(line.Substring(0, eq).Trim(), true, out PanelEventKind kind) || !Enum.IsDefined(typeof(PanelEventKind), kind))
                {
                    found.Add("Not an event kind: " + line);
                    continue;
                }

                AlarmPriority alarm = table[kind].Alarm;
                int seconds = table[kind].RecordSeconds;
                bool ok = true;
                foreach (string part in line.Substring(eq + 1).Split(','))
                {
                    string[] words = part.Trim().Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
                    if (words.Length != 2) { ok = false; break; }
                    if (words[0].Equals("alarm", StringComparison.OrdinalIgnoreCase) && Enum.TryParse(words[1], true, out AlarmPriority a) && Enum.IsDefined(typeof(AlarmPriority), a)) alarm = a;
                    else if (words[0].Equals("record", StringComparison.OrdinalIgnoreCase) && int.TryParse(words[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int s) && s >= 0 && s <= 3600) seconds = s;
                    else { ok = false; break; }
                }

                if (!ok)
                {
                    found.Add("Not understood: " + line);
                    continue;
                }

                table[kind] = new Response(alarm, seconds);
            }

            problems = found;
            return new Responses(table);
        }

        /// <summary>
        /// The cameras an event's recording and alarm go with: the point's own, else its area's, else the
        /// panel's; a door's, output's or keypad's own, else the panel's; the panel's for the panel itself.
        /// </summary>
        public static IReadOnlyList<Guid> CamerasFor(ThingSettings settings, PanelEvent e)
        {
            if (settings is null) throw new ArgumentNullException(nameof(settings));
            if (e is null) throw new ArgumentNullException(nameof(e));

            ThingKind kind = e.IsAboutDoor ? ThingKind.Door
                : e.IsAboutOutput ? ThingKind.Output
                : e.IsAboutDevice ? ThingKind.Device
                : e.PointNumber > 0 ? ThingKind.Point
                : e.AreaNumber > 0 ? ThingKind.Area
                : ThingKind.Panel;
            return settings.CamerasFor(e.PanelId, kind, e.AreaNumber, e.PointNumber);
        }
    }
}
