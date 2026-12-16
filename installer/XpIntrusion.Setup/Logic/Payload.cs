using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace XpIntrusion.Setup
{
    /// <summary>One file of the plugin as the installer carries it.</summary>
    public sealed class PayloadFile
    {
        public PayloadFile(string path, long length, string sha256)
        {
            Path = path;
            Length = length;
            Sha256 = sha256 ?? string.Empty;
        }

        /// <summary>Where it goes under the plugin's folder, with forward slashes: "licenses/Outfit-OFL.txt".</summary>
        public string Path { get; }

        public long Length { get; }

        /// <summary>What the file must hash to once it is in place, in hexadecimal. Empty when that is not known.</summary>
        public string Sha256 { get; }
    }

    /// <summary>
    /// The list that travels with the plugin's files inside the installer: which version they are,
    /// the oldest XProtect they load in, and each file with its size and hash. build.ps1 writes it.
    /// </summary>
    public sealed class PayloadManifest
    {
        /// <summary>The name of the list inside the installer. It is never copied to the plugin's folder.</summary>
        public const string FileName = "setup-manifest.txt";

        public PayloadManifest(Version version, Version needsXProtect, IReadOnlyList<PayloadFile> files, Version? alarmTools = null, string? label = null)
        {
            Label = string.IsNullOrWhiteSpace(label) ? null : label!.Trim();
            Version = version;
            NeedsXProtect = needsXProtect;
            Files = files;
            AlarmTools = alarmTools;
        }

        public Version Version { get; }

        /// <summary>The release as people see it, such as "1.0.0-beta.1"; null when it is the version itself.</summary>
        public string? Label { get; }

        public Version NeedsXProtect { get; }

        public IReadOnlyList<PayloadFile> Files { get; }

        /// <summary>The version of the Alarm Tools for XProtect MSI the installer carries beside the files; null when it carries none.</summary>
        public Version? AlarmTools { get; }

        /// <summary>Reads the list. Null when it does not say which version it is or lists no files: such a list cannot be installed from.</summary>
        public static PayloadManifest? Parse(string text)
        {
            if (text is null) throw new ArgumentNullException(nameof(text));

            Version? version = null, needs = null, alarmTools = null;
            string? label = null;
            var files = new List<PayloadFile>();
            foreach (string raw in text.Split('\n'))
            {
                string line = raw.Trim();
                int at = line.IndexOf('=');
                if (at <= 0) continue;
                string name = line.Substring(0, at).Trim(), value = line.Substring(at + 1).Trim();
                if (name == "version") Version.TryParse(value, out version);
                else if (name == "needs-xprotect") Version.TryParse(value, out needs);
                else if (name == "alarm-tools") Version.TryParse(value, out alarmTools);
                else if (name == "label") label = value;
                else if (name == "file")
                {
                    string[] parts = value.Split('|');
                    string? path = PluginFiles.Normalize(parts[0]);
                    if (path == null) return null;
                    long length = parts.Length > 1 && long.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out long n) ? n : -1;
                    files.Add(new PayloadFile(path, length, parts.Length > 2 ? parts[2].Trim().ToLowerInvariant() : string.Empty));
                }
            }

            return version == null || files.Count == 0 ? null : new PayloadManifest(version, needs ?? new Version(0, 0), files, alarmTools, label);
        }

        public string Write()
        {
            var text = new StringBuilder();
            text.Append("version=").Append(Version.ToString(3)).Append("\r\n");
            if (Label != null) text.Append("label=").Append(Label).Append("\r\n");
            text.Append("needs-xprotect=").Append(NeedsXProtect.ToString(2)).Append("\r\n");
            if (AlarmTools != null) text.Append("alarm-tools=").Append(AlarmTools.ToString(3)).Append("\r\n");
            foreach (PayloadFile file in Files)
            {
                text.Append("file=").Append(file.Path).Append('|').Append(file.Length.ToString(CultureInfo.InvariantCulture)).Append('|').Append(file.Sha256).Append("\r\n");
            }

            return text.ToString();
        }
    }

    /// <summary>The plugin's files, wherever the installer has them from.</summary>
    public interface IPayload : IDisposable
    {
        PayloadInfo Info { get; }

        /// <summary>The files that are installed. The demo marker is never among them.</summary>
        IReadOnlyList<PayloadFile> Files { get; }

        Stream Open(PayloadFile file);
    }

    /// <summary>An installer that was built without the plugin in it.</summary>
    public sealed class NoPayload : IPayload
    {
        public PayloadInfo Info => PayloadInfo.None;

        public IReadOnlyList<PayloadFile> Files { get; } = new List<PayloadFile>();

        public Stream Open(PayloadFile file) => throw new SetupException("This installer has no plugin in it.", SetupExitCode.NoPlugin);

        public void Dispose()
        {
        }
    }

    /// <summary>The plugin's files as the zip inside the installer, with the list that says what they are.</summary>
    public sealed class ZipPayload : IPayload
    {
        private readonly ZipArchive _zip;
        private readonly Dictionary<string, ZipArchiveEntry> _entries = new Dictionary<string, ZipArchiveEntry>(StringComparer.OrdinalIgnoreCase);

        /// <exception cref="SetupException">The zip has no usable list in it, or a file the list names is not there.</exception>
        public ZipPayload(Stream zip)
        {
            _zip = new ZipArchive(zip ?? throw new ArgumentNullException(nameof(zip)), ZipArchiveMode.Read);
            foreach (ZipArchiveEntry entry in _zip.Entries)
            {
                string? path = PluginFiles.Normalize(entry.FullName);
                if (path != null) _entries[path] = entry;
            }

            PayloadManifest? manifest = null;
            if (_entries.TryGetValue(PayloadManifest.FileName, out ZipArchiveEntry? list))
            {
                using (var reader = new StreamReader(list.Open(), Encoding.UTF8)) manifest = PayloadManifest.Parse(reader.ReadToEnd());
            }

            if (manifest == null) throw new SetupException("The plugin inside this installer has no list of its files. The installer was not built properly.", SetupExitCode.NoPlugin);

            // Only what the list names is installed, and everything it names has to be there.
            Files = manifest.Files.Where(f => !PluginFiles.IsNeverInstalled(f.Path)).ToList();
            foreach (PayloadFile file in Files)
            {
                if (!_entries.ContainsKey(file.Path)) throw new SetupException("The plugin inside this installer is missing " + file.Path + ". The installer was not built properly.", SetupExitCode.NoPlugin);
            }

            Info = new PayloadInfo(true, manifest.Version, manifest.NeedsXProtect, Files.Count, manifest.AlarmTools, manifest.Label);
        }

        public PayloadInfo Info { get; }

        public IReadOnlyList<PayloadFile> Files { get; }

        public Stream Open(PayloadFile file) => _entries[file.Path].Open();

        public void Dispose() => _zip.Dispose();
    }

    /// <summary>The plugin's files in a folder, as build.ps1 stages them. For trying the installer out without building the plugin into it.</summary>
    public sealed class FolderPayload : IPayload
    {
        private readonly string _folder;

        /// <param name="alarmTools">The Alarm Tools for XProtect version this payload stands for carrying; null for none.</param>
        public FolderPayload(string folder, Version version, Version needsXProtect, Version? alarmTools = null)
        {
            _folder = Path.GetFullPath(folder ?? throw new ArgumentNullException(nameof(folder)));
            var files = new List<PayloadFile>();
            if (Directory.Exists(_folder))
            {
                foreach (string file in Directory.GetFiles(_folder, "*", SearchOption.AllDirectories).OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
                {
                    string? path = PluginFiles.Normalize(file.Substring(_folder.Length));
                    if (path == null || PluginFiles.IsNeverInstalled(path) || path.Equals(PayloadManifest.FileName, StringComparison.OrdinalIgnoreCase)) continue;
                    files.Add(new PayloadFile(path, new FileInfo(file).Length, PluginFiles.Hash(file)));
                }
            }

            Files = files;
            Info = new PayloadInfo(files.Count > 0, version, needsXProtect, files.Count, alarmTools);
        }

        public PayloadInfo Info { get; }

        public IReadOnlyList<PayloadFile> Files { get; }

        public Stream Open(PayloadFile file) => File.OpenRead(Path.Combine(_folder, file.Path.Replace('/', Path.DirectorySeparatorChar)));

        /// <summary>The list for these files, as it goes into the installer.</summary>
        public PayloadManifest Manifest() => new PayloadManifest(Info.Version, Info.NeedsXProtect, Files, Info.AlarmTools);

        public void Dispose()
        {
        }
    }

    /// <summary>What was done to the plugin's folder.</summary>
    public sealed class InstallOutcome
    {
        public InstallOutcome(int copied, IReadOnlyList<string> removed)
        {
            Copied = copied;
            Removed = removed;
        }

        public int Copied { get; }

        /// <summary>Files that were in the folder and are not part of the plugin any more, which were taken out.</summary>
        public IReadOnlyList<string> Removed { get; }
    }

    /// <summary>
    /// Puts the plugin's files into its folder and takes them out again. All or nothing: the new files
    /// are unpacked and checked somewhere else first, the old ones are set aside, and if anything goes
    /// wrong while they are being replaced the old ones are put back.
    /// </summary>
    public static class PluginFiles
    {
        /// <summary>
        /// The file that makes the Smart Client show made-up data. It is for developers looking at the
        /// screens; an installer never puts it down, and takes it out where it finds it.
        /// </summary>
        public const string DemoMarker = "demo-data.txt";

        public static bool IsNeverInstalled(string path) => string.Equals(path, DemoMarker, StringComparison.OrdinalIgnoreCase);

        /// <summary>
        /// A path inside the plugin's folder with forward slashes, or null for one that is not safe to
        /// use: empty, rooted, or stepping out of the folder with "..".
        /// </summary>
        public static string? Normalize(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return null;
            string[] parts = path.Trim().Replace('\\', '/').Trim('/').Split('/');
            if (parts.Length == 0) return null;
            foreach (string part in parts)
            {
                if (part.Length == 0 || part == "." || part == ".." || part.IndexOf(':') >= 0 || part.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) return null;
            }

            return string.Join("/", parts);
        }

        /// <summary>The name of a file in the folder that something else has open, so it cannot be replaced or removed now. Null when none is.</summary>
        public static string? InUse(string folder)
        {
            if (!Directory.Exists(folder)) return null;
            foreach (string file in Directory.GetFiles(folder, "*", SearchOption.AllDirectories))
            {
                try
                {
                    using (File.Open(file, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                    {
                    }
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
                {
                    return Path.GetFileName(file);
                }
            }

            return null;
        }

        /// <summary>The plugin's files that are in the folder now, as paths with forward slashes.</summary>
        public static IReadOnlyList<string> Present(string folder)
        {
            if (!Directory.Exists(folder)) return new List<string>();
            string root = Path.GetFullPath(folder).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            return Directory.GetFiles(root, "*", SearchOption.AllDirectories).Select(f => f.Substring(root.Length).Replace('\\', '/')).OrderBy(f => f, StringComparer.OrdinalIgnoreCase).ToList();
        }

        /// <param name="workFolder">An empty place of the installer's own for unpacking and for setting the old files aside. It is removed again.</param>
        /// <exception cref="SetupException">Nothing was changed, or what was changed was put back; the message says which.</exception>
        public static InstallOutcome Install(IPayload payload, string target, string workFolder)
        {
            if (payload is null) throw new ArgumentNullException(nameof(payload));
            if (payload.Files.Count == 0) throw new SetupException("This installer has no plugin in it.", SetupExitCode.NoPlugin);

            string fresh = Path.Combine(workFolder, "new"), aside = Path.Combine(workFolder, "old");
            try
            {
                // Unpack and check everything before the folder is touched.
                foreach (PayloadFile file in payload.Files)
                {
                    string to = Inside(fresh, file.Path);
                    Directory.CreateDirectory(Path.GetDirectoryName(to)!);
                    using (Stream from = payload.Open(file))
                    using (FileStream written = File.Create(to))
                    {
                        from.CopyTo(written);
                    }

                    if (file.Sha256.Length > 0 && !string.Equals(Hash(to), file.Sha256, StringComparison.OrdinalIgnoreCase))
                    {
                        throw new SetupException("The installer is damaged: " + file.Path + " inside it is not what it should be. Nothing was changed. Get the installer again.");
                    }
                }

                IReadOnlyList<string> before = Present(target);
                foreach (string path in before)
                {
                    string to = Inside(aside, path);
                    Directory.CreateDirectory(Path.GetDirectoryName(to)!);
                    File.Copy(Inside(target, path), to, true);
                }

                var wanted = new HashSet<string>(payload.Files.Select(f => f.Path), StringComparer.OrdinalIgnoreCase);
                List<string> stale = before.Where(p => !wanted.Contains(p)).ToList();
                try
                {
                    Directory.CreateDirectory(target);

                    // What is no longer part of the plugin has to go, or it keeps having an effect: the demo marker, for one.
                    foreach (string path in stale) File.Delete(Inside(target, path));
                    foreach (PayloadFile file in payload.Files)
                    {
                        string to = Inside(target, file.Path);
                        Directory.CreateDirectory(Path.GetDirectoryName(to)!);
                        File.Copy(Inside(fresh, file.Path), to, true);
                    }

                    foreach (PayloadFile file in payload.Files)
                    {
                        if (file.Sha256.Length > 0 && !string.Equals(Hash(Inside(target, file.Path)), file.Sha256, StringComparison.OrdinalIgnoreCase))
                        {
                            throw new IOException(file.Path + " did not arrive whole.");
                        }
                    }

                    RemoveEmptyFolders(target);
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
                {
                    bool restored = PutBack(aside, before, target, wanted);
                    throw new SetupException(
                        "The plugin's files could not be replaced: " + ex.Message + (restored
                            ? " What was there before was put back, so nothing has changed."
                            : " What was there before could not all be put back. Run the installer again to repair it."),
                        ex is UnauthorizedAccessException || IsSharing(ex) ? SetupExitCode.FilesInUse : SetupExitCode.Failed, ex);
                }

                return new InstallOutcome(payload.Files.Count, stale);
            }
            finally
            {
                TryDelete(workFolder);
            }
        }

        /// <summary>Takes the plugin's folder away, files and all.</summary>
        public static void Remove(string folder)
        {
            if (!Directory.Exists(folder)) return;
            try
            {
                Directory.Delete(folder, true);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                throw new SetupException("The plugin's files could not all be removed: " + ex.Message + " Close what has them open and run this again.", SetupExitCode.FilesInUse, ex);
            }
        }

        public static string Hash(string file)
        {
            using (SHA256 sha = SHA256.Create())
            using (FileStream stream = File.OpenRead(file))
            {
                return string.Concat(sha.ComputeHash(stream).Select(b => b.ToString("x2", CultureInfo.InvariantCulture)));
            }
        }

        private static bool PutBack(string aside, IReadOnlyList<string> before, string target, HashSet<string> wanted)
        {
            try
            {
                // Take out what was newly put down and was not there before, then put every old file back.
                var had = new HashSet<string>(before, StringComparer.OrdinalIgnoreCase);
                foreach (string path in wanted.Where(p => !had.Contains(p)))
                {
                    string added = Inside(target, path);
                    if (File.Exists(added)) File.Delete(added);
                }

                foreach (string path in before) File.Copy(Inside(aside, path), Inside(target, path), true);
                RemoveEmptyFolders(target);
                return true;
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                return false;
            }
        }

        private static string Inside(string folder, string path) => Path.Combine(folder, path.Replace('/', Path.DirectorySeparatorChar));

        private static bool IsSharing(Exception ex) => (ex.HResult & 0xFFFF) == 32 || (ex.HResult & 0xFFFF) == 33;

        private static void RemoveEmptyFolders(string folder)
        {
            if (!Directory.Exists(folder)) return;
            foreach (string sub in Directory.GetDirectories(folder))
            {
                RemoveEmptyFolders(sub);
                if (Directory.GetFileSystemEntries(sub).Length == 0) Directory.Delete(sub);
            }
        }

        private static void TryDelete(string folder)
        {
            try
            {
                if (Directory.Exists(folder)) Directory.Delete(folder, true);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                // A leftover in the temporary folder harms nothing.
            }
        }
    }
}
