using System;
using System.Globalization;
using System.IO;

namespace XpIntrusion.Setup
{
    /// <summary>
    /// The installer's own log: every line it says, with the time. Beside the plugin's logs when that
    /// folder can be written to, otherwise in the temporary folder. Nothing secret is ever written.
    /// </summary>
    internal sealed class SetupLog
    {
        private readonly object _gate = new object();

        public SetupLog(string? asked, string usual)
        {
            // The first place that can be written to wins.
            foreach (string? file in new[] { asked, usual, System.IO.Path.Combine(System.IO.Path.GetTempPath(), "Intrusion-Setup.log") })
            {
                if (string.IsNullOrWhiteSpace(file)) continue;
                try
                {
                    string full = System.IO.Path.GetFullPath(file!);
                    Directory.CreateDirectory(System.IO.Path.GetDirectoryName(full)!);
                    File.AppendAllText(full, string.Empty);
                    Path = full;
                    return;
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException || ex is NotSupportedException)
                {
                    // Try the next place.
                }
            }

            Path = string.Empty;
        }

        /// <summary>Where the log is written. Empty when nowhere could be written to.</summary>
        public string Path { get; private set; }

        public void Write(string line)
        {
            if (Path.Length == 0) return;
            lock (_gate)
            {
                try
                {
                    File.AppendAllText(Path, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) + "  " + line + Environment.NewLine);
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
                {
                    // A log that cannot be written must not stop the work.
                }
            }
        }

        /// <summary>
        /// Carries the log on in the temporary folder, taking what was written so far along. Used just
        /// before the folder the log is in is removed with the rest of the plugin's data.
        /// </summary>
        public void MoveToTemp()
        {
            lock (_gate)
            {
                try
                {
                    string to = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "Intrusion-Setup.log");
                    if (Path.Length > 0 && File.Exists(Path) && !string.Equals(Path, to, StringComparison.OrdinalIgnoreCase)) File.Copy(Path, to, true);
                    Path = to;
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
                {
                    Path = string.Empty;
                }
            }
        }
    }
}
