using System.IO;
using System.Text;

namespace XpIntrusion.Setup
{
    /// <summary>
    /// A small copy of a Management Server's download pages, laid out the way XProtect's Download Manager writes them
    /// (as found on a 2026 R1 Management Server): two languages, one group on each page. For trials and the tests.
    /// </summary>
    public static class SampleDownloadPages
    {
        public const string Config =
            "<?xml version=\"1.0\" encoding=\"utf-8\"?>\r\n" +
            "<sscm>\r\n" +
            "  <systems>\r\n" +
            "    <system name=\"XProtect\">\r\n" +
            "      <pages>\r\n" +
            "        <page name=\"Default\" localizedname=\"Default\" filename=\"default-{0}.htm\" path=\"httpdocs\">\r\n" +
            "          <groups>\r\n" +
            "            <group name=\"AXIS Optimizer\" />\r\n" +
            "          </groups>\r\n" +
            "        </page>\r\n" +
            "        <page name=\"Admin\" localizedname=\"Admin\" filename=\"default-{0}.htm\" path=\"httpdocs\\Admin\">\r\n" +
            "          <groups>\r\n" +
            "            <group name=\"Recording Server Installer\" />\r\n" +
            "          </groups>\r\n" +
            "        </page>\r\n" +
            "      </pages>\r\n" +
            "      <visibility>\r\n" +
            "        <languages>\r\n" +
            "          <language name=\"en-US\">\r\n" +
            "            <groups>\r\n" +
            "              <group name=\"AXIS Optimizer\" visible=\"True\" />\r\n" +
            "              <group name=\"Recording Server Installer\" visible=\"True\" />\r\n" +
            "            </groups>\r\n" +
            "          </language>\r\n" +
            "          <language name=\"da-DK\">\r\n" +
            "            <groups>\r\n" +
            "              <group name=\"AXIS Optimizer\" visible=\"True\" />\r\n" +
            "              <group name=\"Recording Server Installer\" visible=\"True\" />\r\n" +
            "            </groups>\r\n" +
            "          </language>\r\n" +
            "        </languages>\r\n" +
            "      </visibility>\r\n" +
            "    </system>\r\n" +
            "  </systems>\r\n" +
            "  <groups>\r\n" +
            "    <group name=\"AXIS Optimizer\">\r\n" +
            "      <localizednames />\r\n" +
            "    </group>\r\n" +
            "    <group name=\"Recording Server Installer\">\r\n" +
            "      <localizednames />\r\n" +
            "    </group>\r\n" +
            "  </groups>\r\n" +
            "</sscm>";

        public static string Page(string group, string href) =>
            "<html>\r\n\t<body>\r\n\t\t<table><tr><td>\r\n" +
            "<div class=\"c_blue_t\"><div class=\"c_blue_bl\"><div id=\"White\">\r\n" +
            "\t\t<table border=\"0\" cellspacing=0 cellpadding=0><tr><td width=\"100%\"><h2>" + group + "</h2></td></tr></table>\r\n" +
            "\t\t</div></div></div>\r\n" +
            "\t\t<div id=\"version0\" style=\"padding:0px;\"></div>\r\n" +
            "\t\t<div style=\"position:relative; visibility:visible\" id=\"0_0\">\r\n" +
            "\t\t\t<h3>" + group + " (published version)</h3>\r\n" +
            "\t\t\t<a href=\"" + href + "\">All Languages</a><br>\r\n\r\n" +
            "\t\t\t<br>\r\n" +
            "\t\t</div>\r\n\r\n" +
            "</td></tr></table>\r\n" +
            "\t\t<p>Copyright</p>\r\n" +
            "\t</body>\r\n</html>\r\n";

        /// <summary>Writes the sample under this folder, which then stands for IIS\Httpdocs.</summary>
        public static void Write(string httpdocs)
        {
            var utf8 = new UTF8Encoding(true);
            Directory.CreateDirectory(Path.Combine(httpdocs, "Admin"));
            File.WriteAllText(Path.Combine(httpdocs, DownloadPages.ConfigName), Config, utf8);
            foreach (string language in new[] { "en-US", "da-DK" })
            {
                File.WriteAllText(Path.Combine(httpdocs, "default-" + language + ".htm"), Page("AXIS Optimizer", "AXIS Optimizer/(published version)/All Languages/en-US/index.htm"), new UTF8Encoding(false));
                File.WriteAllText(Path.Combine(httpdocs, "Admin", "default-" + language + ".htm"), Page("Recording Server Installer", "Recording Server Installer/26.1/All Languages/en-US/Setup.exe"), new UTF8Encoding(false));
            }
        }
    }
}
