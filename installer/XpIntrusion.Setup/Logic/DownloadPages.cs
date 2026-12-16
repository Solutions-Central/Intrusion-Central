using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Xml;

namespace XpIntrusion.Setup
{
    /// <summary>
    /// The XProtect Management Server's download pages on disk (its Download Manager's IIS\Httpdocs): the configuration,
    /// the pages in every language, and the folders the installers are kept in beside them. See <see cref="DownloadPageText"/>
    /// for what is changed in them. Used by the real computer and by trials alike.
    /// </summary>
    public static class DownloadPages
    {
        public const string ConfigName = "sscm.config.xml";

        /// <summary>The configuration as it was before the installer first changed it, kept once.</summary>
        public const string BackupName = ConfigName + ".intrusion-bak";

        public static bool Present(string? httpdocs) => httpdocs != null && File.Exists(Path.Combine(httpdocs, ConfigName));

        /// <summary>Whether the installer is on the pages now. False when that cannot be read.</summary>
        public static bool Registered(string? httpdocs)
        {
            if (!Present(httpdocs)) return false;
            try
            {
                return DownloadPageText.IsRegistered(Load(Path.Combine(httpdocs!, ConfigName)));
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is XmlException)
            {
                return false;
            }
        }

        /// <summary>The folder a page's files are in: the Smart Client page at the top, the administrator page in Admin.</summary>
        public static string PageFolder(string httpdocs, string page) => page == DownloadPageText.AdminPage ? Path.Combine(httpdocs, "Admin") : httpdocs;

        /// <summary>The installer file as a page offers it.</summary>
        public static string InstallerPath(string httpdocs, DownloadEntry entry) =>
            Path.Combine(PageFolder(httpdocs, entry.Page), entry.Group, entry.Version, "All Languages", "en-US", entry.FileName);

        /// <summary>Puts this installer on both pages, in place of any version there before. Null when that worked; otherwise why not.</summary>
        public static string? Publish(string httpdocs, string installer, string version, Action<string>? log = null)
        {
            log ??= _ => { };
            try
            {
                string config = Path.Combine(httpdocs, ConfigName);
                string backup = Path.Combine(httpdocs, BackupName);
                if (!File.Exists(backup)) File.Copy(config, backup);

                List<DownloadEntry> entries = DownloadPageText.Entries(version).Where(e => Directory.Exists(PageFolder(httpdocs, e.Page))).ToList();
                foreach (DownloadEntry entry in entries)
                {
                    string target = InstallerPath(httpdocs, entry);
                    Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                    if (!string.Equals(Path.GetFullPath(installer), Path.GetFullPath(target), StringComparison.OrdinalIgnoreCase)) File.Copy(installer, target, true);
                    log("Download page: the installer is in " + target);

                    // Only the version just put there stays.
                    foreach (string old in Directory.GetDirectories(Path.Combine(PageFolder(httpdocs, entry.Page), entry.Group))
                        .Where(d => !string.Equals(Path.GetFileName(d), entry.Version, StringComparison.OrdinalIgnoreCase)))
                    {
                        Directory.Delete(old, true);
                    }

                    // And the folder it was kept in under the product's former name.
                    foreach (string former in DownloadPageText.FormerGroupsFor(entry.Page))
                    {
                        string folder = Path.Combine(PageFolder(httpdocs, entry.Page), former);
                        if (Directory.Exists(folder)) Directory.Delete(folder, true);
                    }
                }

                XmlDocument doc = Load(config);
                DownloadPageText.UpdateConfig(doc, entries);
                Save(doc, config);
                foreach (DownloadEntry entry in entries) UpdatePages(PageFolder(httpdocs, entry.Page), entry, log);
                return null;
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is XmlException || ex is InvalidOperationException)
            {
                log("Download page: " + ex);
                return "The installer could not be put on the Management Server's download pages: " + ex.Message;
            }
        }

        /// <summary>Takes this installer off both pages. Null when that worked; otherwise why not.</summary>
        public static string? Remove(string httpdocs, Action<string>? log = null)
        {
            log ??= _ => { };
            try
            {
                string config = Path.Combine(httpdocs, ConfigName);
                XmlDocument doc = Load(config);
                DownloadPageText.UpdateConfig(doc, Array.Empty<DownloadEntry>());
                Save(doc, config);
                foreach (string page in new[] { DownloadPageText.SmartClientPage, DownloadPageText.AdminPage })
                {
                    string folder = PageFolder(httpdocs, page);
                    if (!Directory.Exists(folder)) continue;
                    UpdatePages(folder, null, log);
                    foreach (string name in new[] { DownloadPageText.GroupFor(page) }.Concat(DownloadPageText.FormerGroupsFor(page)))
                    {
                        string group = Path.Combine(folder, name);
                        if (Directory.Exists(group)) Directory.Delete(group, true);
                    }
                }

                // The copy kept from before the first change goes once the configuration is back to it.
                string backup = Path.Combine(httpdocs, BackupName);
                if (File.Exists(backup) && File.ReadAllBytes(backup).SequenceEqual(File.ReadAllBytes(config))) File.Delete(backup);
                return null;
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is XmlException || ex is InvalidOperationException)
            {
                log("Download page: " + ex);
                return "The installer could not be taken off the Management Server's download pages: " + ex.Message;
            }
        }

        private static void UpdatePages(string folder, DownloadEntry? entry, Action<string> log)
        {
            foreach (string file in Directory.GetFiles(folder, "default-*.htm"))
            {
                byte[] bytes = File.ReadAllBytes(file);
                bool bom = bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF;
                string html = new UTF8Encoding(false).GetString(bytes, bom ? 3 : 0, bytes.Length - (bom ? 3 : 0));
                string? updated = DownloadPageText.UpdatePage(html, entry);
                if (updated == null)
                {
                    log("Download page: " + Path.GetFileName(file) + " is not laid out as expected, so it was left as it is.");
                    continue;
                }

                if (updated != html) File.WriteAllText(file, updated, new UTF8Encoding(bom));
            }
        }

        private static XmlDocument Load(string path)
        {
            var doc = new XmlDocument { PreserveWhitespace = true, XmlResolver = null };
            using (XmlReader reader = XmlReader.Create(path, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null }))
            {
                doc.Load(reader);
            }

            return doc;
        }

        /// <summary>Written back the way it was read: with or without its byte order mark, nothing re-indented.</summary>
        private static void Save(XmlDocument doc, string path)
        {
            byte[] start = new byte[3];
            int read;
            using (FileStream stream = File.OpenRead(path)) read = stream.Read(start, 0, 3);
            bool bom = read == 3 && start[0] == 0xEF && start[1] == 0xBB && start[2] == 0xBF;

            string temp = path + ".new";
            using (XmlWriter writer = XmlWriter.Create(temp, new XmlWriterSettings { Encoding = new UTF8Encoding(bom) }))
            {
                doc.Save(writer);
            }

            File.Copy(temp, path, true);
            File.Delete(temp);
        }
    }
}
