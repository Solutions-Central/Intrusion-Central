using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace XpIntrusion.Core.Config
{
    /// <summary>
    /// Keeps an operator's own arrangement of the pages (column widths and the like) between sessions,
    /// in a small text file for that Windows user: one line per page, "Name: arrangement". It is a
    /// convenience and nothing depends on it, so a file that cannot be read or written is passed over:
    /// the pages then open the way they are designed, and a change lasts until the client is closed.
    /// </summary>
    public sealed class LayoutFile
    {
        private readonly string _path;
        private readonly Action<string>? _log;

        public LayoutFile(string path, Action<string>? log = null)
        {
            if (string.IsNullOrWhiteSpace(path)) throw new ArgumentException("A file is needed.", nameof(path));
            _path = path;
            _log = log;
        }

        /// <summary>The saved arrangement for a page, or null when there is none.</summary>
        public string? Read(string name)
        {
            try
            {
                return Load().TryGetValue(name, out string? value) ? value : null;
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                _log?.Invoke("The saved page arrangement could not be read: " + ex.Message);
                return null;
            }
        }

        /// <summary>Saves a page's arrangement, leaving the other pages' lines as they are.</summary>
        public void Write(string name, string value)
        {
            if (string.IsNullOrWhiteSpace(name) || name.IndexOf(':') >= 0) throw new ArgumentException("A page name without a colon is needed.", nameof(name));
            try
            {
                Dictionary<string, string> all = Load();
                all[name] = (value ?? string.Empty).Replace("\r", " ").Replace("\n", " ");

                string? folder = Path.GetDirectoryName(_path);
                if (!string.IsNullOrEmpty(folder)) Directory.CreateDirectory(folder);

                // Written beside the file and then put in its place, so a client closed halfway
                // never leaves half a file.
                string beside = _path + ".new";
                File.WriteAllLines(beside, all.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => p.Key + ": " + p.Value));
                if (File.Exists(_path)) File.Delete(_path);
                File.Move(beside, _path);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                _log?.Invoke("The page arrangement could not be saved: " + ex.Message);
            }
        }

        private Dictionary<string, string> Load()
        {
            var all = new Dictionary<string, string>(StringComparer.Ordinal);
            if (!File.Exists(_path)) return all;
            foreach (string line in File.ReadAllLines(_path))
            {
                int colon = line.IndexOf(':');
                if (colon <= 0) continue;
                all[line.Substring(0, colon).Trim()] = line.Substring(colon + 1).Trim();
            }

            return all;
        }
    }
}
