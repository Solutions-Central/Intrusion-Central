using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace XpIntrusion.Core.Recording
{
    /// <summary>What a clip of a recording is saved as.</summary>
    public enum ClipFormat
    {
        /// <summary>A video file that common players open. One file for each camera.</summary>
        Video = 0,

        /// <summary>XProtect's own format, as a folder. It opens in the Smart Client.</summary>
        XProtect = 1,

        /// <summary>Not saved from here at all: put on the Smart Client's own export list, to be finished on its Exports tab.</summary>
        ExportList = 2,
    }

    /// <summary>How much of the recording a clip takes in: this long before the moment and this long after it.</summary>
    public sealed record ClipLength(string Name, TimeSpan EachSide);

    /// <summary>Where a clip goes: a file for each camera, or one folder for all of them.</summary>
    /// <param name="Files">For a video, the file for each camera, in the cameras' order. For XProtect's format, the one folder.</param>
    public sealed record ClipPlan(ClipFormat Format, IReadOnlyList<string> Files)
    {
        /// <summary>What the operator is told it was saved as: the file, the first of the files, or the folder.</summary>
        public string Shown => Files.Count == 0 ? string.Empty : Files[0];
    }

    /// <summary>One clip to save: which cameras, from when to when, and where to.</summary>
    public sealed record ClipRequest(IReadOnlyList<Guid> Cameras, DateTimeOffset From, DateTimeOffset To, ClipPlan Plan);

    /// <summary>The choices offered for a clip, and what each comes to.</summary>
    public static class ClipChoices
    {
        public static IReadOnlyList<ClipLength> Lengths { get; } = new[]
        {
            new ClipLength("30 Seconds Each Side", TimeSpan.FromSeconds(30)),
            new ClipLength("2 Minutes Each Side", TimeSpan.FromMinutes(2)),
            new ClipLength("10 Minutes Each Side", TimeSpan.FromMinutes(10)),
        };

        public static IReadOnlyList<string> FormatNames { get; } = new[] { "Video File (MKV)", "XProtect Format", "XProtect's Export List" };

        /// <summary>One sentence on what a format gives, shown under the choice.</summary>
        public static string FormatHelp(ClipFormat format)
        {
            switch (format)
            {
                case ClipFormat.XProtect: return "A folder in XProtect's own format, with every camera in it. It opens in the Smart Client.";
                case ClipFormat.ExportList: return "Puts the clip on the Smart Client's own export list. Name it, choose its format and save it on the Exports tab.";
                default: return "A video file that common players open. Two cameras give two files.";
            }
        }

        /// <summary>What the button that goes ahead says.</summary>
        public static string GoLabel(ClipFormat format) => format == ClipFormat.ExportList ? "Add to Export List" : "Save As";

        /// <summary>
        /// The stretch of recording a clip takes in. It never runs past now: what has not happened yet
        /// has not been recorded.
        /// </summary>
        public static KeyValuePair<DateTimeOffset, DateTimeOffset> Window(DateTimeOffset at, ClipLength length, DateTimeOffset now)
        {
            if (length is null) throw new ArgumentNullException(nameof(length));
            DateTimeOffset from = at - length.EachSide, to = at + length.EachSide;
            if (to > now && now > from) to = now;
            return new KeyValuePair<DateTimeOffset, DateTimeOffset>(from, to);
        }

        /// <summary>"2:13:37 PM to 2:14:37 PM", with the day in front when it is not today.</summary>
        public static string WindowText(DateTimeOffset from, DateTimeOffset to, DateTimeOffset now)
        {
            DateTimeOffset start = from.ToOffset(now.Offset), end = to.ToOffset(now.Offset);
            string Time(DateTimeOffset t) => t.ToString("h:mm:ss tt", CultureInfo.InvariantCulture);
            string Day(DateTimeOffset t) => t.ToString("MMM d", CultureInfo.InvariantCulture);

            if (start.Date != end.Date) return Day(start) + " · " + Time(start) + " to " + Day(end) + " · " + Time(end);
            return (start.Date == now.Date ? string.Empty : Day(start) + " · ") + Time(start) + " to " + Time(end);
        }

        /// <summary>"Dock Camera", "Dock Camera and Yard Overview".</summary>
        public static string CamerasText(IReadOnlyList<string> names)
        {
            if (names is null || names.Count == 0) return string.Empty;
            return names.Count == 1 ? names[0] : string.Join(", ", names.Take(names.Count - 1)) + " and " + names[names.Count - 1];
        }
    }

    /// <summary>The names clips are saved under.</summary>
    public static class ClipNaming
    {
        private const int LongestName = 80;

        private static readonly string[] Reserved =
        {
            "CON", "PRN", "AUX", "NUL", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
            "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
        };

        /// <summary>The name offered in the save dialog: what it is about and when. "Loading Dock Door 2026-11-13 02-14-07".</summary>
        public static string Suggest(string subject, DateTimeOffset at)
        {
            string what = Clean(subject);
            return (what.Length == 0 ? "Recording" : what) + " " + at.ToString("yyyy-MM-dd HH-mm-ss", CultureInfo.InvariantCulture);
        }

        /// <summary>The ending a format's file has. A folder has none.</summary>
        public static string Extension(ClipFormat format) => format == ClipFormat.Video ? ".mkv" : string.Empty;

        /// <summary>
        /// Text made safe to be a file name: nothing Windows refuses in a name, no run of spaces, no
        /// dot or space at the end, not one of the names Windows keeps for devices, and not overlong.
        /// </summary>
        public static string Clean(string? text)
        {
            var kept = new StringBuilder();
            foreach (char c in text ?? string.Empty)
            {
                bool refused = c < ' ' || c == '\\' || c == '/' || c == ':' || c == '*' || c == '?' || c == '"' || c == '<' || c == '>' || c == '|';
                char next = refused ? ' ' : c;
                if (next == ' ' && (kept.Length == 0 || kept[kept.Length - 1] == ' ')) continue;
                kept.Append(next);
            }

            string name = kept.ToString();
            if (name.Length > LongestName) name = name.Substring(0, LongestName);
            name = name.TrimEnd(' ', '.');
            return Reserved.Contains(name, StringComparer.OrdinalIgnoreCase) ? name + " Clip" : name;
        }

        /// <summary>
        /// Where each part of a clip goes, from the place and name the operator chose. A video of one
        /// camera is the file chosen. A video of several is one file for each, named after the choice
        /// and the camera. XProtect's format is one folder of the chosen name. Nothing that is already
        /// there is written over, except the one file the operator chose, which the save dialog has
        /// asked about.
        /// </summary>
        /// <param name="exists">Whether a file or folder is already there.</param>
        public static ClipPlan Plan(ClipFormat format, string chosen, IReadOnlyList<string> cameraNames, Func<string, bool> exists)
        {
            if (string.IsNullOrWhiteSpace(chosen)) throw new ArgumentException("A place to save to is required.", nameof(chosen));
            if (cameraNames is null) throw new ArgumentNullException(nameof(cameraNames));
            if (exists is null) throw new ArgumentNullException(nameof(exists));
            if (format == ClipFormat.ExportList) throw new ArgumentException("The export list saves nothing from here.", nameof(format));

            string folder = Path.GetDirectoryName(chosen) ?? string.Empty;
            string name = Path.GetFileName(chosen);

            if (format == ClipFormat.XProtect)
            {
                // The name is a folder's, so a file ending the dialog may have put on it is taken off.
                if (name.EndsWith(".mkv", StringComparison.OrdinalIgnoreCase)) name = name.Substring(0, name.Length - 4);
                return new ClipPlan(format, new[] { Free(folder, name.TrimEnd(' ', '.'), string.Empty, exists, new HashSet<string>(StringComparer.OrdinalIgnoreCase)) });
            }

            const string ending = ".mkv";
            if (name.EndsWith(ending, StringComparison.OrdinalIgnoreCase)) name = name.Substring(0, name.Length - ending.Length);
            if (cameraNames.Count <= 1) return new ClipPlan(format, new[] { Path.Combine(folder, name + ending) });

            var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var files = new List<string>();
            for (int i = 0; i < cameraNames.Count; i++)
            {
                string camera = Clean(cameraNames[i]);
                if (camera.Length == 0) camera = "Camera " + (i + 1).ToString(CultureInfo.InvariantCulture);
                files.Add(Free(folder, name + " - " + camera, ending, exists, taken));
            }

            return new ClipPlan(format, files);
        }

        /// <summary>The name as it is when nothing has it yet, else the first of "name (2)", "name (3)" that nothing has.</summary>
        private static string Free(string folder, string name, string ending, Func<string, bool> exists, HashSet<string> taken)
        {
            for (int n = 1; n < 1000; n++)
            {
                string path = Path.Combine(folder, name + (n == 1 ? string.Empty : " (" + n.ToString(CultureInfo.InvariantCulture) + ")") + ending);
                if (!exists(path) && taken.Add(path)) return path;
            }

            throw new IOException("No free name was found beside " + name + ".");
        }
    }

    /// <summary>Where saving a clip stands.</summary>
    public enum ClipExportState
    {
        /// <summary>Nothing is going on. Only the buttons show.</summary>
        Idle = 0,

        /// <summary>The operator is choosing the length and the format.</summary>
        Choosing,

        Exporting,

        /// <summary>The operator asked to stop, and what was partly written is being taken away.</summary>
        Stopping,

        Done,
        Failed,
        Cancelled,

        /// <summary>Put on the Smart Client's export list. Nothing was saved from here.</summary>
        Added,
    }

    /// <summary>
    /// Keeps track of one clip being saved, from the operator asking to the outcome, and puts each
    /// step into the words the page shows. It knows nothing of XProtect: whoever saves the clip tells
    /// it how far that has come.
    /// </summary>
    public sealed class ClipExportFlow
    {
        /// <summary>An export that has not moved for this long is given up on, so the page is never left waiting for good.</summary>
        public static readonly TimeSpan GivesUpAfter = TimeSpan.FromMinutes(2);

        private DateTimeOffset _movedAt;

        public ClipExportState State { get; private set; }

        /// <summary>How far the export has come, 0 to 100.</summary>
        public int Percent { get; private set; }

        /// <summary>What the clip is of, for the words on the page.</summary>
        public string Subject { get; private set; } = string.Empty;

        /// <summary>Where the clip is being saved, or was: its file, the first of its files, or its folder.</summary>
        public string Path { get; private set; } = string.Empty;

        /// <summary>How many files it is saved as: one for each camera, for a video of several.</summary>
        public int Files { get; private set; } = 1;

        /// <summary>Why it was not saved. Empty unless it failed.</summary>
        public string Problem { get; private set; } = string.Empty;

        public bool IsBusy => State == ClipExportState.Exporting || State == ClipExportState.Stopping;

        public bool IsOver => State == ClipExportState.Done || State == ClipExportState.Failed || State == ClipExportState.Cancelled || State == ClipExportState.Added;

        /// <summary>The line the page shows for where things stand. Empty while nothing is going on.</summary>
        public string StatusText
        {
            get
            {
                switch (State)
                {
                    case ClipExportState.Exporting:
                        return "Saving " + (Subject.Length > 0 ? Subject : "the Clip") + " · " + Percent.ToString(CultureInfo.InvariantCulture) + "%";
                    case ClipExportState.Stopping: return "Stopping";
                    case ClipExportState.Done:
                        return Files > 1 ? "Saved " + Files.ToString(CultureInfo.InvariantCulture) + " files to " + (System.IO.Path.GetDirectoryName(Path) ?? Path) : "Saved to " + Path;
                    case ClipExportState.Failed: return "The clip was not saved. " + Problem;
                    case ClipExportState.Cancelled: return "Cancelled. Nothing was saved.";
                    case ClipExportState.Added: return "Added to XProtect's export list. Finish it on the Exports tab.";
                    default: return string.Empty;
                }
            }
        }

        /// <summary>The operator pressed Export Clip. Pressing it again puts the choices away. It does nothing while a clip is being saved.</summary>
        public void Choose()
        {
            if (IsBusy) return;
            State = State == ClipExportState.Choosing ? ClipExportState.Idle : ClipExportState.Choosing;
        }

        /// <summary>The operator backed out of choosing, or closed the outcome.</summary>
        public void Close()
        {
            if (!IsBusy) State = ClipExportState.Idle;
        }

        /// <summary>Saving has begun.</summary>
        /// <param name="files">How many files it is saved as.</param>
        public void Started(string subject, string path, DateTimeOffset now, int files = 1)
        {
            Subject = (subject ?? string.Empty).Trim();
            Path = path ?? string.Empty;
            Files = Math.Max(1, files);
            Problem = string.Empty;
            Percent = 0;
            _movedAt = now;
            State = ClipExportState.Exporting;
        }

        /// <summary>The clip was put on the Smart Client's own export list instead of being saved from here.</summary>
        public void Added()
        {
            if (!IsBusy) State = ClipExportState.Added;
        }

        /// <summary>Saving could not begin, or went wrong.</summary>
        public void Failed(string why)
        {
            Problem = Sentence(why);
            State = ClipExportState.Failed;
        }

        /// <summary>
        /// Takes how far the export has come. Returns true when it has stood still too long and is
        /// given up on: whoever is saving the clip should then stop and take away what was written.
        /// </summary>
        /// <param name="problem">Why the export failed, or empty while it is going well.</param>
        public bool Progressed(int percent, string? problem, DateTimeOffset now)
        {
            if (State != ClipExportState.Exporting) return false;

            if (!string.IsNullOrWhiteSpace(problem))
            {
                Failed(problem!);
                return false;
            }

            int clamped = Math.Max(0, Math.Min(100, percent));
            if (clamped != Percent)
            {
                Percent = clamped;
                _movedAt = now;
            }

            if (Percent >= 100)
            {
                State = ClipExportState.Done;
                return false;
            }

            if (now - _movedAt <= GivesUpAfter) return false;
            Failed("XProtect stopped sending the recording.");
            return true;
        }

        /// <summary>The export finished, and this is where it really put the clip.</summary>
        public void SavedTo(string path)
        {
            if (State == ClipExportState.Done && !string.IsNullOrWhiteSpace(path)) Path = path;
        }

        /// <summary>The operator asked to stop.</summary>
        public void CancelAsked()
        {
            if (State == ClipExportState.Exporting) State = ClipExportState.Stopping;
        }

        /// <summary>The export has stopped and what it had written is gone.</summary>
        public void Stopped()
        {
            if (State == ClipExportState.Stopping) State = ClipExportState.Cancelled;
        }

        /// <summary>One line, ending in a full stop, whatever the reason came as.</summary>
        private static string Sentence(string? why)
        {
            string text = string.Join(" ", (why ?? string.Empty).Split(new[] { ' ', '\r', '\n', '\t' }, StringSplitOptions.RemoveEmptyEntries));
            if (text.Length == 0) return "XProtect did not say why.";
            char last = text[text.Length - 1];
            return last == '.' || last == '!' || last == '?' ? text : text + ".";
        }
    }
}
