using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using XpIntrusion.Core.Events;

namespace XpIntrusion.Core.Model
{
    /// <summary>
    /// What a panel's parts are called, the same everywhere: in XProtect (its tree, the Smart Map, the Access
    /// Control tab, alarms) and in the Intrusion tab. A panel by its name ("Home"); an area "A2 - Warehouse"; a
    /// point "P14 - Loading Dock Door"; a door "D1 - Front Door"; an output "O2 - Siren". One without a
    /// name of its own, or with only the panel's default text ("Point 11"), is its letter and number alone: "P11".
    /// </summary>
    public static class UnitNames
    {
        public static string Area(int number, string? name) => Make("A", "Area", number, name);

        public static string Point(int number, string? name) => Make("P", "Point", number, name);

        public static string Door(int number, string? name) => Make("D", "Door", number, name);

        public static string Output(int number, string? name) => Make("O", "Output", number, name);

        /// <summary>The letter and number alone: "A1", "P11", "D1", "O2".</summary>
        public static string AreaNumber(int number) => "A" + N(number);

        public static string PointNumber(int number) => "P" + N(number);

        public static string DoorNumber(int number) => "D" + N(number);

        public static string OutputNumber(int number) => "O" + N(number);

        /// <summary>The name of what an event happened to, as that part is called: "P14 - Loading Dock Door", "A2 - Warehouse", "Home".</summary>
        public static string Of(PanelEvent e)
        {
            if (e is null) throw new ArgumentNullException(nameof(e));
            if (e.IsAboutDevice) return string.IsNullOrWhiteSpace(e.PointName) ? "Keypad or Module" : e.PointName.Trim();
            if (e.IsAboutDoor && e.PointNumber > 0) return Door(e.PointNumber, e.PointName);
            if (e.IsAboutOutput && e.PointNumber > 0) return Output(e.PointNumber, e.PointName);
            if (e.PointNumber > 0) return Point(e.PointNumber, e.PointName);
            if (e.AreaNumber > 0) return Area(e.AreaNumber, e.AreaName);
            return Panel(e.PanelName);
        }

        /// <summary>The area of an event, when it has one: "A2 - Warehouse". Empty otherwise.</summary>
        public static string AreaOf(PanelEvent e) =>
            e is null ? throw new ArgumentNullException(nameof(e)) : e.AreaNumber > 0 && !e.IsAboutDoor && !e.IsAboutOutput && !e.IsAboutDevice ? Area(e.AreaNumber, e.AreaName) : string.Empty;

        /// <summary>
        /// Where an event happened, from the panel down: "Home · A2 - Warehouse · P14 - Loading Dock Door".
        /// A door, output or keypad belongs to the panel: "Home · D1 - Front Door".
        /// </summary>
        public static string Where(PanelEvent e)
        {
            if (e is null) throw new ArgumentNullException(nameof(e));
            var parts = new List<string> { Panel(e.PanelName) };
            string area = AreaOf(e);
            if (area.Length > 0) parts.Add(area);
            if (e.PointNumber > 0 || e.IsAboutDevice) parts.Add(Of(e));
            return string.Join(" · ", parts);
        }

        /// <summary>
        /// A name without the code in front of it, for a list that shows the number in a column of its own:
        /// "P11 - Garage Door" becomes "Garage Door". A name with no code ("Garage Door"), and one that is only
        /// a code ("P11"), are left as they are.
        /// </summary>
        public static string WithoutCode(string? name)
        {
            string text = (name ?? string.Empty).Trim();
            int i = 0;
            while (i < text.Length && i < 2 && char.IsLetter(text[i])) i++;
            if (i == 0) return text;
            int digits = i;
            while (digits < text.Length && char.IsDigit(text[digits])) digits++;
            if (digits == i) return text;
            int at = digits;
            while (at < text.Length && text[at] == ' ') at++;
            if (at >= text.Length || (text[at] != '-' && text[at] != '–' && text[at] != ':')) return text;
            string rest = text.Substring(at + 1).Trim();
            return rest.Length == 0 ? text : rest;
        }

        /// <summary>A panel's name, or "Intrusion Panel" when it has none.</summary>
        public static string Panel(string? name) => string.IsNullOrWhiteSpace(name) ? "Intrusion Panel" : name!.Trim();

        private static string Make(string letter, string word, int number, string? name)
        {
            string code = letter + N(number);
            string text = (name ?? string.Empty).Trim();

            // A name that already starts with this very code ("P11 - Garage Door") does not get it twice.
            string bare = WithoutCode(text);
            if (bare.Length < text.Length && text.Length > code.Length && string.Equals(text.Substring(0, code.Length), code, StringComparison.OrdinalIgnoreCase)
                && (text.Length == code.Length || !char.IsDigit(text[code.Length]))) text = bare;
            return text.Length == 0 || IsDefault(text, letter, word, number) ? code : code + " - " + text;
        }

        /// <summary>The panel's own text for a part with no name given it: "Point 11", "POINT 11", "Point11", "P11".</summary>
        private static bool IsDefault(string text, string letter, string word, int number)
        {
            string squeezed = new string(text.Where(c => !char.IsWhiteSpace(c)).ToArray());
            return string.Equals(squeezed, word + N(number), StringComparison.OrdinalIgnoreCase)
                || string.Equals(squeezed, letter + N(number), StringComparison.OrdinalIgnoreCase);
        }

        private static string N(int number) => number.ToString(CultureInfo.InvariantCulture);
    }
}
