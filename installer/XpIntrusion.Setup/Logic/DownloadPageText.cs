using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Text.RegularExpressions;
using System.Xml;

namespace XpIntrusion.Setup
{
    /// <summary>The installer as one of the Management Server's download pages offers it.</summary>
    public sealed class DownloadEntry
    {
        public DownloadEntry(string page, string group, string description, string version, string fileName)
        {
            Page = page;
            Group = group;
            Description = description;
            Version = version;
            FileName = fileName;
        }

        /// <summary>The Download Manager's name for the page: "Default" (the Smart Client page) or "Admin".</summary>
        public string Page { get; }

        /// <summary>The Download Manager's group, which is also the folder the installer is kept in beside the page.</summary>
        public string Group { get; }

        public string Description { get; }

        public string Version { get; }

        public string FileName { get; }

        /// <summary>Where the page links to, from the page's own folder; the Download Manager lays its groups out the same way.</summary>
        public string Href => Group + "/" + Version + "/All Languages/en-US/" + FileName;
    }

    /// <summary>
    /// Puts the installer on the XProtect Management Server's download pages and takes it off again: the Smart Client page
    /// (http://server/installation/) and the administrator page (/installation/admin/). The pages are built by XProtect's
    /// Download Manager from its configuration (IIS\Httpdocs\sscm.config.xml); the installer is registered there as a
    /// group of its own, last on each page, so it stays when the Download Manager builds the pages again. The pages in
    /// every language get its block straight away: a Solutions Central banner rather than XProtect's blue bar, because it
    /// is not a Milestone product. The same way EdgeRec for XProtect does it (installer/DownloadPage.ps1 there), tried on
    /// a 2026 R1 Management Server.
    /// </summary>
    public static class DownloadPageText
    {
        public const string SmartClientPage = "Default";
        public const string AdminPage = "Admin";
        public const string Title = "Intrusion Central for XProtect Installer";

        private const string StartMark = "<!-- Intrusion Central for XProtect (Solutions Central) -->";
        private const string EndMark = "<!-- /Intrusion Central for XProtect -->";
        private const string Crlf = "\r\n";

        /// <summary>The Solutions Central mark: an open ring around a dot.</summary>
        private const string Mark = "<svg width=\"15\" height=\"15\" viewBox=\"0 0 108 108\" style=\"display:block\"><path d=\"M85.21 25.9 A42 42 0 1 0 85.21 82.1\" fill=\"none\" stroke=\"#ffffff\" stroke-width=\"16\" stroke-linecap=\"round\"/><circle cx=\"54\" cy=\"54\" r=\"15\" fill=\"#3987e5\"/></svg>";

        /// <summary>
        /// The banner marks the pages had before the product was renamed Intrusion Central for XProtect (1.0.0-beta.1 and
        /// earlier). Blocks between them are taken out too, so an upgrade leaves one block on each page.
        /// </summary>
        private static readonly string[][] Marks =
        {
            new[] { StartMark, EndMark },
            new[] { "<!-- Intrusion Central (Solutions Central) -->", "<!-- /Intrusion Central -->" },
        };

        /// <summary>The installer's groups under its name now and under its former name, which are all taken out before it is put back.</summary>
        private static readonly string[] OurGroups =
            new[] { SmartClientPage, AdminPage }.SelectMany(page => new[] { GroupFor(page) }.Concat(FormerGroupsFor(page))).ToArray();

        public static string FileName(string version) => "IntrusionCentral-Setup-" + version + ".exe";

        /// <summary>The installer's entry on each of the two pages.</summary>
        public static IReadOnlyList<DownloadEntry> Entries(string version)
        {
            // A version with a part after it ("1.0.0-beta.1") is a pre-release, and the page says so.
            string beta = version.IndexOf('-') > 0 ? "This is a beta release. " : string.Empty;
            return new[]
            {
                new DownloadEntry(SmartClientPage, GroupFor(SmartClientPage),
                    "Intrusion Central for XProtect brings intrusion panels into the Smart Client: the Intrusion tab, its view items and the panels on the Smart Map. "
                    + "Run this installer on each Smart Client computer; it also installs Alarm Tools for XProtect. "
                    + beta + "Third-party software from Solutions Central, not a Milestone product.", version, FileName(version)),
                new DownloadEntry(AdminPage, GroupFor(AdminPage),
                    "Intrusion Central for XProtect connects intrusion panels to XProtect. Run this single installer on the Event Server computer and on each "
                    + "Management Client computer; it installs what that computer needs, with Alarm Tools for XProtect. "
                    + beta + "Third-party software from Solutions Central, not a Milestone product.", version, FileName(version)),
            };
        }

        public static string GroupFor(string page) =>
            page == AdminPage ? "Intrusion Central for XProtect Installer (Solutions Central)" : "Intrusion Central for XProtect (Solutions Central)";

        /// <summary>The page's group under the product's former name, Intrusion Central (1.0.0-beta.1 and earlier); also the folder its installer was kept in.</summary>
        public static IReadOnlyList<string> FormerGroupsFor(string page) =>
            new[] { page == AdminPage ? "Intrusion Central Installer (Solutions Central)" : "Intrusion Central (Solutions Central)" };

        /// <summary>Whether the Download Manager's configuration has the installer on a page.</summary>
        public static bool IsRegistered(XmlDocument config)
        {
            if (config is null) throw new ArgumentNullException(nameof(config));
            return OurGroups.Any(g => config.SelectSingleNode("/sscm/groups/group[@name=" + Literal(g) + "]") != null);
        }

        /// <summary>
        /// Takes the installer's groups out of the Download Manager's configuration, and puts these entries in, each last on
        /// its page. With no entries it is only taken out. Everything else in the file is left exactly as it was.
        /// </summary>
        /// <exception cref="InvalidOperationException">The file is not laid out the way the Download Manager writes it.</exception>
        public static void UpdateConfig(XmlDocument config, IReadOnlyList<DownloadEntry> entries)
        {
            if (config is null) throw new ArgumentNullException(nameof(config));
            entries ??= Array.Empty<DownloadEntry>();

            XmlNode? definitions = config.SelectSingleNode("/sscm/groups");
            var pages = new Dictionary<string, XmlNode>();
            foreach (string name in new[] { SmartClientPage, AdminPage })
            {
                XmlNode? groups = config.SelectSingleNode("/sscm/systems/system/pages/page[@name='" + name + "']/groups");
                if (groups != null) pages[name] = groups;
            }

            if (definitions == null || pages.Count == 0) throw new InvalidOperationException("The Download Manager's configuration is not laid out as expected.");
            List<XmlElement> languages = config.SelectNodes("/sscm/systems/system/visibility/languages/language")!.Cast<XmlElement>().ToList();

            foreach (XmlNode groups in pages.Values) RemoveOurs(groups);
            foreach (XmlElement language in languages)
            {
                if (language.SelectSingleNode("groups") is XmlNode groups) RemoveOurs(groups);
            }

            RemoveOurs(definitions);

            foreach (DownloadEntry entry in entries)
            {
                if (!pages.TryGetValue(entry.Page, out XmlNode? page)) continue;
                AddLast(config, page, "<group name=\"" + Attr(entry.Group) + "\" />");
                foreach (XmlElement language in languages)
                {
                    if (!(language.SelectSingleNode("groups") is XmlNode groups)) continue;
                    AddLast(config, groups, "<group name=\"" + Attr(entry.Group) + "\" visible=\"True\">" + Crlf
                        + "  <versions>" + Crlf
                        + "    <version name=\"" + Attr(entry.Version) + "\" visible=\"True\">" + Crlf
                        + "      <elements>" + Crlf
                        + "        <element name=\"All Languages\" visible=\"True\" />" + Crlf
                        + "      </elements>" + Crlf
                        + "    </version>" + Crlf
                        + "  </versions>" + Crlf
                        + "</group>");
                }

                string names = string.Join(Crlf, languages.Select(l => "    <localizedstring language=\"" + Attr(l.GetAttribute("name")) + "\">" + Cdata(entry.Group) + "</localizedstring>"));
                string descriptions = string.Join(Crlf, languages.Select(l => "    <localizedstring language=\"" + Attr(l.GetAttribute("name")) + "\">" + Cdata(entry.Description) + "</localizedstring>"));
                AddLast(config, definitions, "<group name=\"" + Attr(entry.Group) + "\">" + Crlf
                    + "  <localizednames>" + Crlf + names + Crlf + "  </localizednames>" + Crlf
                    + "  <localizeddescriptions>" + Crlf + descriptions + Crlf + "  </localizeddescriptions>" + Crlf
                    + "  <versions>" + Crlf
                    + "    <version name=\"" + Attr(entry.Version) + "\">" + Crlf
                    + "      <localizednames />" + Crlf
                    + "      <elements>" + Crlf
                    + "        <element name=\"All Languages\" installerpath=\"" + Attr(entry.FileName) + "\" language=\"en-US\" uninstallcommand=\"\">" + Crlf
                    + "          <localizednames>" + Crlf
                    + "            <localizedstring language=\"en-US\">" + Cdata("All Languages") + "</localizedstring>" + Crlf
                    + "          </localizednames>" + Crlf
                    + "        </element>" + Crlf
                    + "      </elements>" + Crlf
                    + "    </version>" + Crlf
                    + "  </versions>" + Crlf
                    + "</group>");
            }
        }

        /// <summary>
        /// One language of a page with the installer's block taken out and, when an entry is given, put back last. Also takes
        /// out a plain XProtect bar of the installer's groups, which the Download Manager writes when it builds the page again.
        /// Null when the page is not laid out the way the Download Manager writes it; it is then left as it is.
        /// </summary>
        public static string? UpdatePage(string html, DownloadEntry? entry)
        {
            if (html is null) throw new ArgumentNullException(nameof(html));

            foreach (string[] mark in Marks)
            {
                html = Regex.Replace(html, "(?s)\t\t" + Regex.Escape(mark[0]) + ".*?" + Regex.Escape(mark[1]) + "\r?\n", string.Empty);
            }

            Match end = Regex.Match(html, "(?m)^</td></tr></table>");
            if (!end.Success) return null;

            const string marker = "<div class=\"c_blue_t\">";
            int start = html.IndexOf(marker, StringComparison.Ordinal);
            if (start < 0 || start > end.Index) start = end.Index;

            string section = html.Substring(start, end.Index - start);
            List<string> blocks = section.Split(new[] { marker }, StringSplitOptions.None)
                .Select((b, i) => i == 0 ? b : marker + b)
                .Where(b => b.Length > 0)
                .ToList();
            string names = string.Join("|", OurGroups.Select(Regex.Escape));
            List<string> kept = blocks.Where(b => !Regex.IsMatch(b, "<h2>(?:" + names + ")</h2>")).ToList();

            string updated = string.Concat(kept);
            if (entry != null) updated += Block(entry, kept.Count(b => b.StartsWith(marker, StringComparison.Ordinal)));
            return html.Substring(0, start) + updated + html.Substring(end.Index);
        }

        /// <summary>The installer's own banner, then the same version block the Download Manager writes.</summary>
        private static string Block(DownloadEntry entry, int index)
        {
            string text = WebUtility.HtmlEncode(entry.Description);
            string href = entry.Href.Replace("&", "&amp;").Replace("\"", "&quot;");
            return "\t\t" + StartMark + Crlf
                + "\t\t<div style=\"background-color:#0f1a30; border-radius:4px; padding:3px 8px 3px 6px;\">" + Crlf
                + "\t\t<table border=\"0\" cellspacing=0 cellpadding=0 width=\"100%\"><tr>"
                + "<td width=\"15\" style=\"padding-right:6px;\">" + Mark + "</td>"
                + "<td><h2 style=\"color:#ffffff;\">" + Title + "</h2></td>"
                + "<td align=\"right\" style=\"color:#a9c8f2; font-size:10px; white-space:nowrap;\">Solutions Central &middot; Not a Milestone Product</td>"
                + "</tr></table>" + Crlf
                + "\t\t</div>" + Crlf
                + "\t\t<div id=\"version" + index + "\" style=\"padding:0px;\"></div>" + Crlf
                + "<div style=\"position:relative;\">" + text + "<br /><br /></div>" + Crlf
                + "\t\t<div style=\"position:relative; visibility:visible\" id=\"" + index + "_0\">" + Crlf
                + "\t\t\t<h3>" + Title + " " + WebUtility.HtmlEncode(entry.Version) + "</h3>" + Crlf
                + "\t\t\t<a href=\"" + href + "\">All Languages</a><br>" + Crlf + Crlf
                + "\t\t\t<br>" + Crlf
                + "\t\t</div>" + Crlf
                + "\t\t" + EndMark + Crlf;
        }

        private static void RemoveOurs(XmlNode parent)
        {
            foreach (string name in OurGroups)
            {
                foreach (XmlNode node in parent.SelectNodes("group[@name=" + Literal(name) + "]")!.Cast<XmlNode>().ToList())
                {
                    if (node.PreviousSibling is XmlNode before && before.NodeType == XmlNodeType.Whitespace) parent.RemoveChild(before);
                    parent.RemoveChild(node);
                }
            }
        }

        /// <summary>Appends the element after the parent's last element, indented like its siblings.</summary>
        private static void AddLast(XmlDocument doc, XmlNode parent, string xml)
        {
            XmlNode? last = parent.ChildNodes.Cast<XmlNode>().LastOrDefault(n => n.NodeType == XmlNodeType.Element);
            string indent = last?.PreviousSibling is XmlNode before && before.NodeType == XmlNodeType.Whitespace ? before.Value ?? Crlf : Crlf + "  ";
            XmlDocumentFragment fragment = doc.CreateDocumentFragment();
            fragment.InnerXml = xml.Replace("\n", "\n" + indent.TrimStart('\r', '\n')).Replace("\r\r", "\r");
            XmlWhitespace space = doc.CreateWhitespace(indent);
            if (last != null)
            {
                XmlNode? after = last.NextSibling;
                parent.InsertBefore(space, after);
                parent.InsertBefore(fragment, after);
            }
            else
            {
                parent.AppendChild(space);
                parent.AppendChild(fragment);
            }
        }

        private static string Cdata(string text) => "<![CDATA[" + text.Replace("]]>", "]]]]><![CDATA[>") + "]]>";

        private static string Attr(string text) => WebUtility.HtmlEncode(text);

        /// <summary>A string for an XPath expression, in whichever quotes it does not contain.</summary>
        private static string Literal(string text) => text.IndexOf('\'') < 0 ? "'" + text + "'" : "\"" + text + "\"";
    }
}
