using System.Xml;
using XpIntrusion.Setup;

namespace XpIntrusion.Core.Tests;

/// <summary>
/// The installer on the Management Server's computer (its download pages) and removing it from every part of an
/// XProtect system: the panels, the alarm definitions and rules, and Alarm Tools, each only when asked.
/// </summary>
public sealed partial class SetupTests
{
    private static MachineState Server(Version? installed, bool running = true, Version? alarmTools = null, bool downloadPages = false, bool onPages = false) =>
        new(new[] { Part(XProtectPart.EventServer, running: running), Part(XProtectPart.ManagementClient) }, installed, installed != null, installed != null, true,
            true, true, @"C:\P\XpIntrusion", @"C:\D\XpIntrusion", alarmTools, downloadPages, onPages);

    // ---- The download pages ----

    [Fact]
    public void On_the_management_servers_computer_the_installer_goes_on_its_download_pages()
    {
        SetupPlan plan = Plan(Server(null, downloadPages: true), new SetupOptions { RestartEventServer = true });

        Assert.True(plan.DownloadPages);
        Assert.Contains(plan.Steps, s => s.StartsWith("Put this installer on the Management Server's download pages"));
        Assert.Contains(plan.Afterwards, a => a.Contains("/installation/admin/"));
        Assert.False(Plan(Server(null), new SetupOptions { RestartEventServer = true }).DownloadPages);
    }

    [Fact]
    public void A_computer_with_only_the_management_server_is_enough_to_offer_the_installer()
    {
        MachineState only = new(new[] { new PartState(XProtectPart.SmartClient, false, null, false) }, null, false, false, false, true, true, "p", "d",
            null, downloadPages: true);
        SetupPlan plan = Plan(only);

        Assert.True(plan.CanGoOn);
        Assert.True(plan.DownloadPages);
        Assert.Contains(Plan(new MachineState(only.Parts, null, false, false, false, true, true, "p", "d")).Refusals, r => r.Code == SetupExitCode.XProtectNotFound);
    }

    [Fact]
    public void The_download_manager_configuration_gets_one_group_per_page_and_loses_them_again()
    {
        var doc = new XmlDocument { PreserveWhitespace = true };
        doc.LoadXml(SampleDownloadPages.Config);

        DownloadPageText.UpdateConfig(doc, DownloadPageText.Entries("1.0.0"));
        DownloadPageText.UpdateConfig(doc, DownloadPageText.Entries("1.0.1"));

        Assert.True(DownloadPageText.IsRegistered(doc));
        Assert.Equal("Intrusion Central for XProtect (Solutions Central)",
            doc.SelectNodes("/sscm/systems/system/pages/page[@name='Default']/groups/group")!.Cast<XmlElement>().Last().GetAttribute("name"));
        Assert.Equal("Intrusion Central for XProtect Installer (Solutions Central)",
            doc.SelectNodes("/sscm/systems/system/pages/page[@name='Admin']/groups/group")!.Cast<XmlElement>().Last().GetAttribute("name"));
        Assert.Equal(2, doc.SelectNodes("/sscm/groups/group[contains(@name, 'Intrusion Central')]")!.Count);
        Assert.Equal(4, doc.SelectNodes("/sscm/systems/system/visibility/languages/language/groups/group[contains(@name, 'Intrusion Central')]")!.Count);
        XmlElement element = (XmlElement)doc.SelectSingleNode("/sscm/groups/group[@name='Intrusion Central for XProtect Installer (Solutions Central)']/versions/version/elements/element")!;
        Assert.Equal("IntrusionCentral-Setup-1.0.1.exe", element.GetAttribute("installerpath"));
        Assert.Equal("1.0.1", ((XmlElement)element.ParentNode!.ParentNode!).GetAttribute("name"));

        DownloadPageText.UpdateConfig(doc, Array.Empty<DownloadEntry>());
        Assert.False(DownloadPageText.IsRegistered(doc));
        Assert.Equal(SampleDownloadPages.Config, doc.OuterXml);
    }

    [Fact]
    public void A_page_gets_the_solutions_central_block_last_and_is_left_as_it_was_without_it()
    {
        string page = SampleDownloadPages.Page("AXIS Optimizer", "AXIS Optimizer/x/All Languages/en-US/index.htm");
        DownloadEntry entry = DownloadPageText.Entries("1.0.0")[0];

        string with = DownloadPageText.UpdatePage(page, entry)!;
        string again = DownloadPageText.UpdatePage(with, entry)!;

        Assert.Equal(with, again);
        Assert.True(with.IndexOf("AXIS Optimizer", StringComparison.Ordinal) < with.IndexOf("Intrusion Central for XProtect Installer", StringComparison.Ordinal));
        Assert.Contains("href=\"Intrusion Central for XProtect (Solutions Central)/1.0.0/All Languages/en-US/IntrusionCentral-Setup-1.0.0.exe\"", with);
        Assert.Contains("Not a Milestone Product", with);
        Assert.Contains("id=\"version1\"", with);
        Assert.Equal(page, DownloadPageText.UpdatePage(with, null));

        // A plain bar of its group, as the Download Manager writes when it builds the page again, goes too, under the
        // product's name now and its former name.
        foreach (string group in new[] { "Intrusion Central for XProtect (Solutions Central)", "Intrusion Central (Solutions Central)" })
        {
            string rebuilt = page.Replace("</div>\r\n\r\n</td></tr></table>", "</div>\r\n\r\n<div class=\"c_blue_t\"><h2>" + group + "</h2></div>\r\n\r\n</td></tr></table>");
            Assert.NotEqual(page, rebuilt);
            Assert.Equal(page, DownloadPageText.UpdatePage(rebuilt, null));
        }

        Assert.Null(DownloadPageText.UpdatePage("<html>not a download page</html>", entry));
    }

    [Fact]
    public void A_trial_install_on_the_main_server_puts_the_installer_on_both_pages_and_removing_takes_it_all_off()
    {
        var (machine, said) = Trial("eventserver=26.1 running; managementserver", Staged());
        string originalAdmin = File.ReadAllText(Path.Combine(machine.Httpdocs, "Admin", "default-en-US.htm"));

        SetupResult result = new SetupRunner(machine, said.Add).Run(new SetupOptions { Quiet = true, RestartEventServer = true });

        Assert.Equal(SetupExitCode.Done, result.Code);
        Assert.Contains("Put on the Management Server's download pages.", said);
        Assert.True(machine.Read().OnDownloadPages);
        foreach (DownloadEntry entry in DownloadPageText.Entries("0.2.0"))
        {
            Assert.True(File.Exists(DownloadPages.InstallerPath(machine.Httpdocs, entry)));
            Assert.Contains("Intrusion Central for XProtect Installer 0.2.0", File.ReadAllText(Path.Combine(DownloadPages.PageFolder(machine.Httpdocs, entry.Page), "default-da-DK.htm")));
        }

        Assert.True(File.Exists(Path.Combine(machine.Httpdocs, DownloadPages.BackupName)));

        var removing = new List<string>();
        result = new SetupRunner(machine, removing.Add).Run(new SetupOptions { Mode = SetupMode.Uninstall, Quiet = true, RestartEventServer = true });

        Assert.Equal(SetupExitCode.Done, result.Code);
        Assert.Contains("Taken off the Management Server's download pages.", removing);
        Assert.False(machine.Read().OnDownloadPages);
        Assert.Equal(originalAdmin, File.ReadAllText(Path.Combine(machine.Httpdocs, "Admin", "default-en-US.htm")));
        Assert.Equal(SampleDownloadPages.Config, File.ReadAllText(Path.Combine(machine.Httpdocs, DownloadPages.ConfigName)).TrimStart('\uFEFF'));
        Assert.False(Directory.Exists(Path.Combine(machine.Httpdocs, "Admin", DownloadPageText.GroupFor(DownloadPageText.AdminPage))));
        Assert.False(Directory.Exists(Path.Combine(machine.Httpdocs, DownloadPageText.GroupFor(DownloadPageText.SmartClientPage))));
        Assert.False(File.Exists(Path.Combine(machine.Httpdocs, DownloadPages.BackupName)));
    }

    [Fact]
    public void An_upgrade_from_the_former_name_leaves_one_entry_on_each_page_under_the_new_name()
    {
        // The configuration and a page as 1.0.0-beta.1 left them, when the product was called Intrusion Central.
        var doc = new XmlDocument { PreserveWhitespace = true };
        doc.LoadXml(SampleDownloadPages.Config);
        DownloadEntry[] former = DownloadPageText.Entries("1.0.0-beta.1")
            .Select(e => new DownloadEntry(e.Page, DownloadPageText.FormerGroupsFor(e.Page)[0], "Intrusion Central connects intrusion panels.", e.Version, e.FileName))
            .ToArray();
        DownloadPageText.UpdateConfig(doc, former);
        Assert.True(DownloadPageText.IsRegistered(doc));

        DownloadPageText.UpdateConfig(doc, DownloadPageText.Entries("1.0.0-beta.2"));
        Assert.Empty(doc.SelectNodes("//group[@name='Intrusion Central (Solutions Central)' or @name='Intrusion Central Installer (Solutions Central)']")!.Cast<XmlNode>());
        Assert.Equal(2, doc.SelectNodes("/sscm/groups/group[contains(@name, 'Intrusion Central for XProtect')]")!.Count);
        DownloadPageText.UpdateConfig(doc, Array.Empty<DownloadEntry>());
        Assert.Equal(SampleDownloadPages.Config, doc.OuterXml);

        string page = SampleDownloadPages.Page("AXIS Optimizer", "AXIS Optimizer/x/All Languages/en-US/index.htm");
        DownloadEntry entry = DownloadPageText.Entries("1.0.0-beta.2")[0];
        string formerPage = DownloadPageText.UpdatePage(page, entry)!
            .Replace("<!-- Intrusion Central for XProtect (Solutions Central) -->", "<!-- Intrusion Central (Solutions Central) -->")
            .Replace("<!-- /Intrusion Central for XProtect -->", "<!-- /Intrusion Central -->")
            .Replace("Intrusion Central for XProtect", "Intrusion Central");
        Assert.DoesNotContain("Intrusion Central for XProtect", formerPage);

        Assert.Equal(DownloadPageText.UpdatePage(page, entry), DownloadPageText.UpdatePage(formerPage, entry));
        Assert.Equal(page, DownloadPageText.UpdatePage(formerPage, null));
    }

    [Fact]
    public void The_installer_folders_kept_under_the_former_name_go_on_upgrade_and_on_removal()
    {
        var (machine, said) = Trial("eventserver=26.1 running; managementserver", Staged());
        string[] formerFolders = new[] { DownloadPageText.SmartClientPage, DownloadPageText.AdminPage }
            .Select(page => Path.Combine(DownloadPages.PageFolder(machine.Httpdocs, page), DownloadPageText.FormerGroupsFor(page)[0], "1.0.0-beta.1", "All Languages", "en-US"))
            .ToArray();
        foreach (string folder in formerFolders)
        {
            Directory.CreateDirectory(folder);
            File.WriteAllText(Path.Combine(folder, "IntrusionCentral-Setup-1.0.0-beta.1.exe"), "former");
        }

        Assert.Equal(SetupExitCode.Done, new SetupRunner(machine, said.Add).Run(new SetupOptions { Quiet = true, RestartEventServer = true }).Code);
        Assert.All(formerFolders, f => Assert.False(Directory.Exists(Path.GetDirectoryName(Path.GetDirectoryName(Path.GetDirectoryName(f))))));

        foreach (string folder in formerFolders) Directory.CreateDirectory(folder);
        Assert.Equal(SetupExitCode.Done, new SetupRunner(machine, said.Add).Run(new SetupOptions { Mode = SetupMode.Uninstall, Quiet = true, RestartEventServer = true }).Code);
        Assert.All(formerFolders, f => Assert.False(Directory.Exists(Path.GetDirectoryName(Path.GetDirectoryName(Path.GetDirectoryName(f))))));
    }

    // ---- A beta ----

    [Fact]
    public void A_beta_release_label_travels_in_the_list_and_is_shown_as_the_release()
    {
        PayloadManifest manifest = PayloadManifest.Parse("version=1.0.0\r\nlabel=1.0.0-beta.1\r\nneeds-xprotect=26.1\r\nfile=plugin.def|3|abc\r\n")!;
        Assert.Equal("1.0.0-beta.1", manifest.Label);
        Assert.Contains("label=1.0.0-beta.1", manifest.Write());
        Assert.Null(PayloadManifest.Parse("version=1.0.0\r\nfile=plugin.def|3|abc\r\n")!.Label);

        var beta = new PayloadInfo(true, new Version(1, 0, 0), R1, 5, null, "1.0.0-beta.1");
        Assert.True(beta.IsPreRelease);
        Assert.Equal("1.0.0-beta.1", SetupText.Release(beta));
        Assert.Equal("1.0.0", SetupText.Release(new PayloadInfo(true, new Version(1, 0, 0), R1, 5)));
        Assert.Contains(Plan(Machine(new Version(0, 9, 0), false, Part(XProtectPart.SmartClient)), null, beta).Steps, s => s.EndsWith("0.9.0 becomes 1.0.0-beta.1."));

        Assert.All(DownloadPageText.Entries("1.0.0-beta.1"), e => Assert.Contains("This is a beta release.", e.Description));
        Assert.All(DownloadPageText.Entries("1.0.0"), e => Assert.DoesNotContain("beta", e.Description));
        Assert.Equal("IntrusionCentral-Setup-1.0.0-beta.1.exe", DownloadPageText.Entries("1.0.0-beta.1")[0].FileName);
    }

    // ---- Removing it from XProtect ----

    [Fact]
    public void What_it_added_to_xprotect_stays_unless_asked_and_goes_through_the_running_event_server()
    {
        SetupPlan kept = Plan(Server(new Version(0, 2, 0)), new SetupOptions { Mode = SetupMode.Uninstall, RestartEventServer = true });
        Assert.False(kept.RemovePanels || kept.RemoveSettings || kept.RemoveAlarmTools);
        Assert.Contains(kept.Afterwards, a => a.StartsWith("The panels that were added"));
        Assert.Contains(kept.Afterwards, a => a.StartsWith("The alarm definitions and recording rules"));

        SetupPlan all = Plan(Server(new Version(0, 2, 0)), new SetupOptions { Mode = SetupMode.Uninstall, RestartEventServer = true, RemovePanels = true, RemoveSettings = true });
        Assert.True(all.RemovePanels && all.RemoveSettings);
        int panels = all.Steps.ToList().FindIndex(s => s.StartsWith("Remove the panels"));
        int stop = all.Steps.ToList().FindIndex(s => s.StartsWith("Stop the Event Server"));
        int start = all.Steps.ToList().FindIndex(s => s.StartsWith("Start the Event Server"));
        int settings = all.Steps.ToList().FindIndex(s => s.StartsWith("Remove the alarm definitions"));
        Assert.True(panels >= 0 && panels < stop && stop < start && start < settings);

        // Through the Event Server here, and only while it runs.
        SetupPlan stopped = Plan(Server(new Version(0, 2, 0), running: false), new SetupOptions { Mode = SetupMode.Uninstall, RemovePanels = true, RemoveSettings = true });
        Assert.False(stopped.RemovePanels || stopped.RemoveSettings);
        Assert.Contains(stopped.Afterwards, a => a.StartsWith("The Event Server is not running"));
        SetupPlan client = Plan(Machine(new Version(0, 2, 0), false, Part(XProtectPart.SmartClient)), new SetupOptions { Mode = SetupMode.Uninstall, RemovePanels = true });
        Assert.False(client.RemovePanels);
        Assert.Contains(client.Afterwards, a => a.Contains("removed on the computer that runs the Event Server"));
    }

    [Fact]
    public void Alarm_tools_is_removed_only_when_asked_and_its_clients_have_to_be_closed_first()
    {
        MachineState pc = new(new[] { Part(XProtectPart.SmartClient, running: true) }, null, false, false, false, true, true, "p", "d", new Version(1, 2, 0));
        Assert.Equal(SetupAction.Nothing, Plan(pc, new SetupOptions { Mode = SetupMode.Uninstall }).Action);

        SetupPlan plan = Plan(pc, new SetupOptions { Mode = SetupMode.Uninstall, RemoveAlarmTools = true });
        Assert.Equal(SetupAction.Uninstall, plan.Action);
        Assert.True(plan.RemoveAlarmTools);
        Assert.Equal(new[] { XProtectPart.SmartClient }, plan.ClientsToClose);
        Assert.Contains(plan.Steps, s => s.StartsWith("Remove Alarm Tools for XProtect 1.2.0"));
        Assert.DoesNotContain(plan.Afterwards, a => a.StartsWith("Alarm Tools for XProtect stays installed"));
    }

    [Fact]
    public void A_trial_removal_takes_the_panels_before_stopping_the_server_and_the_rules_after_starting_it()
    {
        var payload = new FolderPayload(Staged(), new Version(0, 2, 0), R1, SetupPlanner.AlarmToolsSafeOnEventServer);
        var machine = new TrialMachine(Path.Combine(_root, "computer"), TrialSpec.Parse("eventserver=26.1 running; managementclient=26.1", out _)!, payload, _ => { });
        new SetupRunner(machine).Run(new SetupOptions { Quiet = true, RestartEventServer = true });
        Assert.NotNull(machine.Read().AlarmToolsInstalled);
        var said = new List<string>();

        SetupResult result = new SetupRunner(machine, said.Add).Run(new SetupOptions
        {
            Mode = SetupMode.Uninstall, Quiet = true, RestartEventServer = true, RemovePanels = true, RemoveSettings = true, RemoveAlarmTools = true,
        });

        Assert.Equal(SetupExitCode.Done, result.Code);
        Assert.True(said.IndexOf("Removing the panels from XProtect.") < said.IndexOf("Stopping the Event Server."));
        Assert.True(said.IndexOf("Starting the Event Server.") < said.IndexOf("Removing the plugin's alarm definitions and recording rules from XProtect."));
        Assert.Equal(new[] { "panels", "settings" }, File.ReadAllLines(machine.XProtectRemovals));
        Assert.Null(machine.Read().AlarmToolsInstalled);
        Assert.Empty(PluginFiles.Present(machine.PluginFolder));
        Assert.True(machine.EventServerRunning);
    }

    [Theory]
    [InlineData("/remove-settings")]
    [InlineData("/remove-panels")]
    [InlineData("/remove-alarm-tools")]
    [InlineData("/uninstall /management-server ms.example")]
    public void Removing_from_xprotect_and_alarm_tools_only_go_with_uninstall(string line)
    {
        Assert.Null(SetupCommandLine.Parse(line.Split(' '), out string problem));
        Assert.Contains("only goes with", problem);
    }

    [Fact]
    public void The_removal_switches_are_read_and_written_back_alike()
    {
        SetupOptions options = SetupCommandLine.Parse(
            new[] { "/uninstall", "/quiet", "/restart-event-server", "/remove-settings", "/remove-panels", "/remove-alarm-tools", "/management-server", "ms.example" }, out _)!;
        Assert.True(options.RemoveSettings && options.RemovePanels && options.RemoveAlarmTools);
        Assert.Equal("ms.example", options.ManagementServer);

        SetupOptions back = SetupCommandLine.Parse(SplitLikeWindows(SetupCommandLine.Write(options)), out _)!;
        Assert.Equal(SetupCommandLine.Write(options), SetupCommandLine.Write(back));
    }
}
