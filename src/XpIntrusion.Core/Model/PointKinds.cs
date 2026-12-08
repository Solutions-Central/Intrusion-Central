using System;
using System.Collections.Generic;
using System.Linq;

namespace XpIntrusion.Core.Model
{
    /// <summary>Which small picture goes beside something in a list: a kind of sensor, a door the panel controls, or an output.</summary>
    public enum ItemIcon
    {
        None = 0,

        /// <summary>A point whose kind of device is not known.</summary>
        Sensor,
        DoorContact,
        OverheadDoor,
        Motion,
        GlassBreak,
        Panic,
        Smoke,
        Water,
        Temperature,

        /// <summary>A door the panel controls: locked, unlocked, secured.</summary>
        Door,
        Output,

        /// <summary>A keypad on the panel's bus.</summary>
        Keypad,

        /// <summary>Any other module on the panel's bus: a door controller, an input or output module, a power supply.</summary>
        Module,

        /// <summary>A window contact.</summary>
        Window,
    }

    /// <summary>
    /// The kinds of device a point can be: what each is called, which picture it gets, and a careful
    /// guess from a point's name for when nobody has chosen. A panel does not say what is wired to a
    /// point, so the kind is an administrator's choice, made on the point's page.
    /// </summary>
    public static class PointKinds
    {
        /// <summary>In the order they are offered.</summary>
        public static IReadOnlyList<PointKind> All { get; } = new[]
        {
            PointKind.Other, PointKind.DoorContact, PointKind.Window, PointKind.OverheadDoor, PointKind.Motion, PointKind.GlassBreak,
            PointKind.Panic, PointKind.Smoke, PointKind.Water, PointKind.Temperature,
        };

        public static string Name(PointKind kind)
        {
            switch (kind)
            {
                case PointKind.DoorContact: return "Door Contact";
                case PointKind.Window: return "Window";
                case PointKind.OverheadDoor: return "Overhead Door";
                case PointKind.Motion: return "Motion";
                case PointKind.GlassBreak: return "Glass Break";
                case PointKind.Panic: return "Panic";
                case PointKind.Smoke: return "Smoke";
                case PointKind.Water: return "Water";
                case PointKind.Temperature: return "Temperature";
                default: return "Other";
            }
        }

        public static ItemIcon Icon(PointKind kind)
        {
            switch (kind)
            {
                case PointKind.DoorContact: return ItemIcon.DoorContact;
                case PointKind.Window: return ItemIcon.Window;
                case PointKind.OverheadDoor: return ItemIcon.OverheadDoor;
                case PointKind.Motion: return ItemIcon.Motion;
                case PointKind.GlassBreak: return ItemIcon.GlassBreak;
                case PointKind.Panic: return ItemIcon.Panic;
                case PointKind.Smoke: return ItemIcon.Smoke;
                case PointKind.Water: return ItemIcon.Water;
                case PointKind.Temperature: return ItemIcon.Temperature;
                default: return ItemIcon.Sensor;
            }
        }

        /// <summary>Reads a kind as it is kept: its name in the code, spelled exactly. A number is not a name, and neither is nothing.</summary>
        public static bool TryParse(string? text, out PointKind kind)
        {
            kind = PointKind.Other;
            return text != null && Array.IndexOf(Enum.GetNames(typeof(PointKind)), text) >= 0 && Enum.TryParse(text, out kind);
        }

        /// <summary>
        /// A careful guess at what a point is, from its name. Only whole words count, and only the
        /// plainest ones. A name has its main word last ("Front Door Motion" is a motion detector,
        /// "Glass Door" is a door), so of the words that say something the last one decides. A door that
        /// rolls up or hangs overhead is the exception: there the two words belong together. Anything
        /// else is Other, which is always a safe answer.
        /// </summary>
        /// <summary>Whether a point's name says it is a camera's own detection wired in as a point ("Person Driveway (IP Camera)").</summary>
        public static bool LooksLikeCamera(string? name)
        {
            if (string.IsNullOrWhiteSpace(name)) return false;
            string[] words = new string(name!.ToLowerInvariant().Select(c => char.IsLetterOrDigit(c) ? c : ' ').ToArray())
                .Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            return words.Contains("camera") || words.Contains("cam") || words.Contains("ipcam") || words.Contains("person");
        }

        public static PointKind Guess(string? name)
        {
            if (string.IsNullOrWhiteSpace(name)) return PointKind.Other;

            // Words, each without the number some installers run into it ("PIR2", "Motion1").
            string[] words = new string(name!.ToLowerInvariant().Select(c => char.IsLetterOrDigit(c) ? c : ' ').ToArray())
                .Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(w => w.TrimEnd('0', '1', '2', '3', '4', '5', '6', '7', '8', '9'))
                .Where(w => w.Length > 0)
                .ToArray();

            // A camera's own detection wired in as a point ("Person Driveway (IP Camera)") is not a motion detector
            // unless its name says so outright.
            bool camera = words.Contains("camera") || words.Contains("cam") || words.Contains("ipcam") || words.Contains("person");

            // "Roll-Up Door", "Overhead Door", "Garage Door".
            bool rolls = words.Contains("overhead") || words.Contains("rollup") || words.Contains("garage")
                || Enumerable.Range(0, Math.Max(0, words.Length - 1)).Any(i => words[i] == "roll" && words[i + 1] == "up");
            if (rolls) return PointKind.OverheadDoor;

            PointKind found = PointKind.Other;
            foreach (string word in words)
            {
                switch (word)
                {
                    case "door":
                    case "doors":
                        found = PointKind.DoorContact;
                        break;
                    case "window":
                    case "windows":
                        found = PointKind.Window;
                        break;
                    case "motion":
                    case "pir":
                    case "pirs":
                    case "md":
                    case "occupancy":
                    case "presence":
                    case "movement":
                    case "dualtech":
                    case "quad":
                        found = PointKind.Motion;
                        break;
                    case "glassbreak":
                        found = PointKind.GlassBreak;
                        break;
                    case "panic":
                    case "duress":
                    case "holdup":
                        found = PointKind.Panic;
                        break;
                    case "smoke":
                        found = PointKind.Smoke;
                        break;
                    case "water":
                    case "leak":
                    case "flood":
                        found = PointKind.Water;
                        break;
                    case "temperature":
                    case "temp":
                    case "freeze":
                        found = PointKind.Temperature;
                        break;
                }
            }

            // "Glass Break" is two words; glass alone is more often a glass door. "Dual Tech" is two words too.
            for (int i = 0; i + 1 < words.Length; i++)
            {
                if (words[i] == "glass" && (words[i + 1] == "break" || words[i + 1] == "breakage")) found = PointKind.GlassBreak;
                if (words[i] == "dual" && (words[i + 1] == "tech" || words[i + 1] == "technology")) found = PointKind.Motion;
            }

            // Words that only say "something that detects": a motion detector when nothing else is said
            // ("Hallway Detector"), never over a word that does ("Smoke Detector"), and never for a camera's point.
            if (found == PointKind.Other && !camera && words.Any(w => w == "detector" || w == "ir" || w == "pi")) found = PointKind.Motion;
            if (camera && found == PointKind.Motion && !words.Any(w => w == "motion" || w == "pir")) found = PointKind.Other;

            return found;
        }
    }
}
