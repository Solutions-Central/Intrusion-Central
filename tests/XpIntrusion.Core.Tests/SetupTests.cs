using System.IO.Compression;
using System.Text;
using XpIntrusion.Setup;

namespace XpIntrusion.Core.Tests;

/// <summary>The installer's deciding: what it does on a given computer, its command line, and a whole run against a made-up computer.</summary>
public sealed partial class SetupTests : IDisposable
{
    private static readonly Version R1 = new(26, 1);
    private static readonly PayloadInfo Mine = new(true, new Version(0, 2, 0), R1, 5);
    private readonly string _root = Path.Combine(Path.GetTempPath(), "xpintrusion-setup-tests-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_root)) Directory.Delete(_root, true);
        }
        catch (IOException)
        {
        }
    }

    private static PartState Part(XProtectPart part, Version? version = null, bool running = false) => new(part, true, version ?? R1, running);

    private static MachineState Machine(Version? installed = null, bool data = false, params PartState[] parts) =>
        new(parts, installed, installed != null, installed != null, data, true, true, @"C:\P\XpIntrusion", @"C:\D\XpIntrusion");

    private static SetupPlan Plan(MachineState state, SetupOptions? options = null, PayloadInfo? payload = null) =>
        SetupPlanner.Plan(state, payload ?? Mine, options ?? new SetupOptions());

    // ---- What it decides to do ----

    [Fact]
    public void A_first_install_on_a_smart_client_pc_copies_the_files_and_needs_nothing_else()
    {
        SetupPlan plan = Plan(Machine(null, false, Part(XProtectPart.SmartClient, running: true)));

        Assert.Equal(SetupAction.Install, plan.Action);
        Assert.True(plan.CanGoOn);
        Assert.Empty(plan.ClientsToClose);
        Assert.False(plan.RestartRequired);
        Assert.StartsWith("Copy the plugin's 5 files to", plan.Steps[0]);
        Assert.Contains(plan.Afterwards, a => a.Contains("Close and reopen the Smart Client"));
        Assert.Contains(plan.Afterwards, a => a.Contains("computer that runs the XProtect Event Server"));
    }

    [Theory]
    [InlineData("0.1.0", SetupAction.Upgrade)]
    [InlineData("0.2.0", SetupAction.Repair)]
    [InlineData("0.2.0.7", SetupAction.Repair)]
    [InlineData("0.3.0", SetupAction.InstallOlder)]
    public void The_version_installed_decides_between_upgrade_repair_and_older(string installed, SetupAction expected)
    {
        Assert.Equal(expected, Plan(Machine(Version.Parse(installed), false, Part(XProtectPart.SmartClient))).Action);
    }

    [Fact]
    public void A_newer_version_is_only_replaced_by_an_older_one_when_asked()
    {
        MachineState state = Machine(new Version(0, 3, 0), false, Part(XProtectPart.SmartClient));

        Assert.Equal(SetupExitCode.NewerInstalled, Assert.Single(Plan(state).Refusals).Code);
        Assert.True(Plan(state, new SetupOptions { AllowOlder = true }).CanGoOn);
    }

    [Fact]
    public void Files_without_a_readable_version_are_repaired()
    {
        var state = new MachineState(new[] { Part(XProtectPart.SmartClient) }, null, true, false, false, true, true, "p", "d");
        Assert.Equal(SetupAction.Repair, Plan(state).Action);
    }

    [Fact]
    public void It_refuses_without_xprotect_with_an_old_xprotect_or_without_a_plugin_inside()
    {
        Assert.Equal(SetupExitCode.XProtectNotFound, Assert.Single(Plan(Machine()).Refusals).Code);

        SetupRefusal old = Assert.Single(Plan(Machine(null, false, Part(XProtectPart.SmartClient, new Version(24, 2)))).Refusals);
        Assert.Equal(SetupExitCode.XProtectTooOld, old.Code);
        Assert.Contains("XProtect 2024 R2", old.Text);
        Assert.Contains("XProtect 2026 R1 or newer", old.Text);

        // A version that could not be read is not held against the computer; a newer one is fine.
        Assert.True(Plan(Machine(null, false, new PartState(XProtectPart.SmartClient, true, null, false))).CanGoOn);
        Assert.True(Plan(Machine(null, false, Part(XProtectPart.SmartClient, new Version(27, 2)))).CanGoOn);

        Assert.Contains(Plan(Machine(null, false, Part(XProtectPart.SmartClient)), payload: PayloadInfo.None).Refusals, r => r.Code == SetupExitCode.NoPlugin);
    }

    [Fact]
    public void Open_clients_have_to_be_closed_by_their_users_when_files_are_replaced()
    {
        SetupPlan plan = Plan(Machine(new Version(0, 1, 0), false, Part(XProtectPart.SmartClient, running: true), Part(XProtectPart.ManagementClient, running: true)));

        Assert.Equal(new[] { XProtectPart.SmartClient, XProtectPart.ManagementClient }, plan.ClientsToClose);
        Assert.Equal("Wait for the Smart Client and the Management Client on this computer to be closed. They hold the plugin's files open.", plan.Steps[0]);
    }

    [Fact]
    public void The_event_server_is_only_restarted_with_someones_say_so()
    {
        MachineState server = Machine(new Version(0, 1, 0), true, Part(XProtectPart.EventServer, running: true));

        // The pages ask; nothing is refused yet, but nothing will be restarted either.
        SetupPlan asked = Plan(server);
        Assert.True(asked.AskAboutRestart);
        Assert.True(asked.RestartRequired);
        Assert.False(asked.WillRestart);
        Assert.True(asked.CanGoOn);

        SetupPlan allowed = Plan(server, new SetupOptions { RestartEventServer = true });
        Assert.True(allowed.WillRestart);
        Assert.StartsWith("Stop the Event Server.", allowed.Steps[0]);
        Assert.StartsWith("Start the Event Server again", allowed.Steps[2]);

        Assert.Equal(SetupExitCode.RestartNotAllowed, Assert.Single(Plan(server, new SetupOptions { RestartEventServer = false }).Refusals).Code);

        // Unattended, it has to be said on the command line.
        SetupRefusal quiet = Assert.Single(Plan(server, new SetupOptions { Quiet = true }).Refusals);
        Assert.Equal(SetupExitCode.RestartNotAllowed, quiet.Code);
        Assert.Contains("/restart-event-server", quiet.Text);
    }

    [Fact]
    public void A_first_install_may_leave_a_running_event_server_alone()
    {
        MachineState server = Machine(null, false, Part(XProtectPart.EventServer, running: true));

        SetupPlan plan = Plan(server, new SetupOptions { Quiet = true, RestartEventServer = false });

        Assert.True(plan.CanGoOn);
        Assert.False(plan.WillRestart);
        Assert.Contains(plan.Afterwards, a => a.Contains("loads it the next time it is started"));
    }

    [Fact]
    public void Removing_keeps_the_data_unless_asked_and_says_what_removing_it_costs()
    {
        MachineState state = Machine(new Version(0, 2, 0), true, Part(XProtectPart.EventServer, running: false));

        SetupPlan keep = Plan(state, new SetupOptions { Mode = SetupMode.Uninstall });
        Assert.Equal(SetupAction.Uninstall, keep.Action);
        Assert.False(keep.RemoveData);
        Assert.Contains(keep.Afterwards, a => a.StartsWith("Its data stays in"));

        SetupPlan remove = Plan(state, new SetupOptions { Mode = SetupMode.Uninstall, RemoveData = true });
        Assert.True(remove.RemoveData);
        Assert.Contains(remove.Steps, s => s.Contains("the key the panel passcodes are encrypted with"));
        Assert.Contains(remove.Afterwards, a => a.Contains("can no longer be read"));

        Assert.Equal(SetupAction.Nothing, Plan(Machine(null, false, Part(XProtectPart.SmartClient)), new SetupOptions { Mode = SetupMode.Uninstall }).Action);
    }

    // ---- The command line ----

    [Fact]
    public void The_command_line_is_read_and_written_back_alike()
    {
        SetupOptions? options = SetupCommandLine.Parse(new[] { "/uninstall", "--quiet", "/RESTART-EVENT-SERVER", "/wait", "90", "/remove-data", "/log", @"C:\logs\setup.log" }, out _);

        Assert.NotNull(options);
        Assert.Equal((SetupMode.Uninstall, true, true, 90, true), (options!.Mode, options.Quiet, options.RestartEventServer == true, options.WaitSeconds, options.RemoveData));
        Assert.Equal(@"C:\logs\setup.log", options.LogFile);

        SetupOptions again = SetupCommandLine.Parse(SplitLikeWindows(SetupCommandLine.Write(options)), out _)!;
        Assert.Equal(SetupCommandLine.Write(options), SetupCommandLine.Write(again));
    }

    [Theory]
    [InlineData("/restart-event-server /no-restart")]
    [InlineData("/remove-data")]
    [InlineData("/uninstall /allow-older")]
    [InlineData("/wait")]
    [InlineData("/wait soon")]
    [InlineData("/trial-machine smartclient=26.1")]
    [InlineData("/frobnicate")]
    [InlineData("install")]
    public void A_command_line_that_does_not_make_sense_is_refused_with_a_reason(string line)
    {
        Assert.Null(SetupCommandLine.Parse(line.Split(' '), out string problem));
        Assert.False(string.IsNullOrWhiteSpace(problem));
    }

    [Fact]
    public void A_made_up_computer_is_read_from_its_description()
    {
        TrialSpec spec = TrialSpec.Parse("eventserver=26.1 running; smartclient=25.3 stays-open", out _)!;

        Assert.Equal(3, spec.Parts.Count);
        Assert.True(spec.Parts[0].Present && spec.Parts[0].Running);
        Assert.False(spec.Parts[1].Present);
        Assert.Equal(new Version(25, 3), spec.Parts[2].Version);
        Assert.Equal(new[] { XProtectPart.SmartClient }, spec.StaysOpen);

        Assert.All(TrialSpec.Parse("nothing", out _)!.Parts, p => Assert.False(p.Present));
        Assert.Null(TrialSpec.Parse("recorder=26.1", out string problem));
        Assert.Contains("recorder", problem);
    }

    // ---- Smaller pieces ----

    [Fact]
    public void Versions_and_paths_are_put_in_plain_words_and_unsafe_paths_refused()
    {
        Assert.Equal("2026 R1", SetupText.XProtectName(new Version(26, 1, 19310)));
        Assert.Equal("2024 R2", SetupText.XProtectName(new Version(24, 2)));
        Assert.Equal("0.2.0", SetupText.PluginVersion(new Version(0, 2)));

        Assert.Equal("licenses/Outfit-OFL.txt", PluginFiles.Normalize(@"\licenses\Outfit-OFL.txt"));
        Assert.Null(PluginFiles.Normalize("../outside.dll"));
        Assert.Null(PluginFiles.Normalize(@"C:\Windows\x.dll"));
        Assert.Null(PluginFiles.Normalize(""));
        Assert.True(PluginFiles.IsNeverInstalled("Demo-Data.txt"));
    }

    [Fact]
    public void The_list_inside_the_installer_reads_back_as_it_was_written()
    {
        var manifest = new PayloadManifest(new Version(0, 2, 0), R1, new[] { new PayloadFile("XpIntrusion.Plugin.dll", 1234, "ab"), new PayloadFile("licenses/x.txt", 5, "cd") });

        PayloadManifest read = PayloadManifest.Parse(manifest.Write())!;

        Assert.Equal((new Version(0, 2, 0), R1, 2), (read.Version, read.NeedsXProtect, read.Files.Count));
        Assert.Equal(("licenses/x.txt", 5L, "cd"), (read.Files[1].Path, read.Files[1].Length, read.Files[1].Sha256));
        Assert.Null(PayloadManifest.Parse("needs-xprotect=26.1\r\nfile=a.dll|1|x"));
        Assert.Null(PayloadManifest.Parse("version=0.2.0\r\nfile=../a.dll|1|x"));
    }

    [Fact]
    public void Whether_the_event_server_took_the_plugin_in_is_read_from_its_log()
    {
        var since = new DateTime(2026, 11, 19, 10, 0, 0);
        string[] lines =
        {
            "2026-11-19 09:59:00 INFO  IntrusionEventServerPlugin: Started with 1 panel(s).",
            "2026-11-19 10:00:02 INFO  IntrusionEventServerPlugin: Incidents: 5 open or recently closed.",
        };

        Assert.Equal(PluginLoad.NotSeen, PluginLogCheck.Since(lines, since));
        Assert.Equal(PluginLoad.Loaded, PluginLogCheck.Since(lines.Append("2026-11-19 10:00:03 INFO  IntrusionEventServerPlugin: Started with 1 panel(s)."), since));
        Assert.Equal(PluginLoad.Problem, PluginLogCheck.Since(lines.Append("2026-11-19 10:00:03 ERROR Init: System.Exception: boom"), since));
    }

    // ---- Whole runs against a made-up computer ----

    private string Staged(string version = "0.2.0")
    {
        string folder = Path.Combine(_root, "staged-" + version);
        Directory.CreateDirectory(Path.Combine(folder, "licenses"));
        File.WriteAllText(Path.Combine(folder, "plugin.def"), "def " + version);
        File.WriteAllText(Path.Combine(folder, "XpIntrusion.Core.dll"), "core " + version);
        File.WriteAllText(Path.Combine(folder, "licenses", "Outfit-OFL.txt"), "licence");
        File.WriteAllText(Path.Combine(folder, "demo-data.txt"), "never installed");
        return folder;
    }

    private (TrialMachine Machine, List<string> Said) Trial(string spec, string payloadFolder, string version = "0.2.0")
    {
        var payload = new FolderPayload(payloadFolder, Version.Parse(version), R1);
        var machine = new TrialMachine(Path.Combine(_root, "computer"), TrialSpec.Parse(spec, out _)!, payload, _ => { });
        return (machine, new List<string>());
    }

    [Fact]
    public void A_trial_install_puts_the_files_down_without_the_demo_marker_and_lists_it()
    {
        var (machine, said) = Trial("smartclient=26.1", Staged());

        SetupResult result = new SetupRunner(machine, said.Add).Run(new SetupOptions { Quiet = true });

        Assert.Equal(SetupExitCode.Done, result.Code);
        Assert.Equal(SetupAction.Install, result.Action);
        Assert.Equal(new[] { "licenses/Outfit-OFL.txt", "plugin.def", "XpIntrusion.Core.dll" }, PluginFiles.Present(machine.PluginFolder));
        Assert.True(File.Exists(machine.AppsEntry));
        Assert.Equal("Installed", result.Headline);
    }

    [Fact]
    public void A_dry_run_says_what_would_happen_and_changes_nothing()
    {
        var (machine, said) = Trial("eventserver=26.1 running", Staged());

        SetupResult result = new SetupRunner(machine, said.Add).Run(new SetupOptions { Quiet = true, DryRun = true, RestartEventServer = true });

        Assert.Equal(SetupExitCode.Done, result.Code);
        Assert.False(result.Changed);
        Assert.Contains(said, s => s.StartsWith("1. "));
        Assert.Empty(PluginFiles.Present(machine.PluginFolder));
        Assert.True(machine.EventServerRunning);
    }

    [Fact]
    public void An_upgrade_on_a_server_restarts_it_replaces_old_files_and_sees_the_plugin_come_up()
    {
        var (first, _) = Trial("eventserver=26.1 running", Staged("0.1.0"), "0.1.0");
        new SetupRunner(first).Run(new SetupOptions { Quiet = true, RestartEventServer = true });
        File.WriteAllText(Path.Combine(first.PluginFolder, "demo-data.txt"), "left by a developer");

        var (machine, said) = Trial("eventserver=26.1 running", Staged("0.2.0"));
        SetupResult result = new SetupRunner(machine, said.Add).Run(new SetupOptions { Quiet = true, RestartEventServer = true });

        Assert.Equal(SetupExitCode.Done, result.Code);
        Assert.Equal("core 0.2.0", File.ReadAllText(Path.Combine(machine.PluginFolder, "XpIntrusion.Core.dll")));
        Assert.False(File.Exists(Path.Combine(machine.PluginFolder, "demo-data.txt")));
        Assert.Contains("Stopping the Event Server.", said);
        Assert.Contains("The Event Server is running again and has loaded the plugin.", said);
        Assert.True(machine.EventServerRunning);
    }

    [Fact]
    public void Unattended_it_waits_for_open_clients_only_as_long_as_it_was_told_and_never_closes_them()
    {
        var (installed, _) = Trial("smartclient=26.1", Staged());
        new SetupRunner(installed).Run(new SetupOptions { Quiet = true });

        var (machine, said) = Trial("smartclient=26.1 stays-open", Staged());
        SetupResult result = new SetupRunner(machine, said.Add).Run(new SetupOptions { Quiet = true, WaitSeconds = 5 });

        Assert.Equal(SetupExitCode.FilesInUse, result.Code);
        Assert.False(result.Changed);
        Assert.Contains(said, s => s.StartsWith("Close the Smart Client on this computer and run this again."));

        // One that its user closes after a moment is waited for.
        var (patient, _) = Trial("smartclient=26.1 open", Staged());
        Assert.Equal(SetupExitCode.Done, new SetupRunner(patient).Run(new SetupOptions { Quiet = true, WaitSeconds = 30 }).Code);
    }

    [Fact]
    public void Removing_takes_the_files_and_the_listing_away_and_the_data_only_when_asked()
    {
        var (machine, _) = Trial("eventserver=26.1", Staged());
        new SetupRunner(machine).Run(new SetupOptions { Quiet = true });
        Directory.CreateDirectory(Path.Combine(machine.DataFolder, "events"));
        File.WriteAllText(Path.Combine(machine.DataFolder, "events", "events-20261119.jsonl"), "{}");

        SetupResult kept = new SetupRunner(machine).Run(new SetupOptions { Quiet = true, Mode = SetupMode.Uninstall });
        Assert.Equal(SetupExitCode.Done, kept.Code);
        Assert.Empty(PluginFiles.Present(machine.PluginFolder));
        Assert.False(File.Exists(machine.AppsEntry));
        Assert.True(Directory.Exists(machine.DataFolder));

        SetupResult removed = new SetupRunner(machine).Run(new SetupOptions { Quiet = true, Mode = SetupMode.Uninstall, RemoveData = true });
        Assert.Equal(SetupExitCode.Done, removed.Code);
        Assert.False(Directory.Exists(machine.DataFolder));
    }

    [Fact]
    public void A_file_held_open_by_another_program_leaves_everything_as_it_was()
    {
        var (machine, _) = Trial("smartclient=26.1", Staged("0.1.0"), "0.1.0");
        new SetupRunner(machine).Run(new SetupOptions { Quiet = true });

        var (again, said) = Trial("smartclient=26.1", Staged("0.2.0"));
        using (File.Open(Path.Combine(again.PluginFolder, "plugin.def"), FileMode.Open, FileAccess.Read, FileShare.None))
        {
            SetupResult result = new SetupRunner(again, said.Add).Run(new SetupOptions { Quiet = true });
            Assert.Equal(SetupExitCode.FilesInUse, result.Code);
        }

        Assert.Equal("def 0.1.0", File.ReadAllText(Path.Combine(again.PluginFolder, "plugin.def")));
        Assert.Contains(said, s => s.StartsWith("plugin.def in the plugin's folder is still held open"));
    }

    [Fact]
    public void The_plugin_inside_the_installer_is_checked_before_anything_is_touched()
    {
        string staged = Staged();
        var folder = new FolderPayload(staged, new Version(0, 2, 0), R1);
        string zip = Path.Combine(_root, "payload.zip");
        using (var archive = ZipFile.Open(zip, ZipArchiveMode.Create))
        {
            foreach (PayloadFile file in folder.Files) archive.CreateEntryFromFile(Path.Combine(staged, file.Path), file.Path);

            // The list says the plugin definition is something it is not.
            var lying = new PayloadManifest(folder.Info.Version, R1, folder.Files.Select(f => f.Path == "plugin.def" ? new PayloadFile(f.Path, f.Length, new string('0', 64)) : f).ToList());
            using var writer = new StreamWriter(archive.CreateEntry(PayloadManifest.FileName).Open(), new UTF8Encoding(false));
            writer.Write(lying.Write());
        }

        using var payload = new ZipPayload(File.OpenRead(zip));
        var machine = new TrialMachine(Path.Combine(_root, "computer"), TrialSpec.Parse("smartclient=26.1", out _)!, payload, _ => { });
        var said = new List<string>();
        SetupResult result = new SetupRunner(machine, said.Add).Run(new SetupOptions { Quiet = true });

        Assert.Equal(SetupExitCode.Failed, result.Code);
        Assert.Contains(said, s => s.Contains("The installer is damaged"));
        Assert.Empty(PluginFiles.Present(machine.PluginFolder));
    }

    /// <summary>Splits a command line the way Windows hands it to a program: on spaces outside quotes, with \" for a quote.</summary>
    // ---- Alarm Tools for XProtect, carried along ----

    private static readonly PayloadInfo WithAlarmTools = new(true, new Version(0, 2, 0), R1, 5, new Version(1, 1, 0));

    private static MachineState WithInstalledAlarmTools(Version alarmTools, params PartState[] parts) =>
        new(parts, null, false, false, false, true, true, @"C:\P\XpIntrusion", @"C:\D\XpIntrusion", alarmTools);

    [Fact]
    public void Alarm_tools_goes_on_with_the_plugin_when_it_is_missing_or_older()
    {
        SetupPlan fresh = Plan(Machine(null, false, Part(XProtectPart.SmartClient, running: true)), payload: WithAlarmTools);
        Assert.True(fresh.InstallAlarmTools);
        Assert.Equal(new[] { XProtectPart.SmartClient }, fresh.ClientsToClose);
        Assert.Contains(fresh.Steps, s => s.StartsWith("Wait for") && s.Contains("Alarm Tools for XProtect is installed into it"));
        Assert.Contains(fresh.Steps, s => s.StartsWith("Install Alarm Tools for XProtect"));

        SetupPlan older = Plan(WithInstalledAlarmTools(new Version(1, 0, 0), Part(XProtectPart.SmartClient)), payload: WithAlarmTools);
        Assert.True(older.InstallAlarmTools);
        Assert.Contains(older.Steps, s => s.StartsWith("Install Alarm Tools for XProtect") && s.Contains("in place of"));
    }

    [Theory]
    [InlineData("1.1.0")]
    [InlineData("1.2.0")]
    public void Alarm_tools_at_that_version_or_newer_is_left_alone(string installed)
    {
        SetupPlan plan = Plan(WithInstalledAlarmTools(Version.Parse(installed), Part(XProtectPart.SmartClient, running: true)), payload: WithAlarmTools);
        Assert.False(plan.InstallAlarmTools);
        Assert.Empty(plan.ClientsToClose);
        Assert.Contains(plan.Afterwards, a => a.Contains("is already installed here"));
    }

    [Fact]
    public void Alarm_tools_needs_the_event_server_restart_and_is_left_out_without_it()
    {
        MachineState server = Machine(null, false, Part(XProtectPart.EventServer, running: true));
        var safe = new PayloadInfo(true, new Version(0, 2, 0), R1, 5, SetupPlanner.AlarmToolsSafeOnEventServer);

        SetupPlan allowed = Plan(server, new SetupOptions { Quiet = true, RestartEventServer = true }, safe);
        Assert.True(allowed.InstallAlarmTools);
        Assert.True(allowed.RestartRequired);
        Assert.True(allowed.WillRestart);

        SetupPlan refused = Plan(server, new SetupOptions { Quiet = true, RestartEventServer = false }, safe);
        Assert.True(refused.CanGoOn);
        Assert.False(refused.InstallAlarmTools);
        Assert.False(refused.WillRestart);
        Assert.Contains(refused.Afterwards, a => a.StartsWith("Alarm Tools for XProtect was left out"));
    }

    [Fact]
    public void Without_alarm_tools_inside_nothing_changes()
    {
        SetupPlan plan = Plan(Machine(null, false, Part(XProtectPart.SmartClient, running: true)));
        Assert.False(plan.InstallAlarmTools);
        Assert.Empty(plan.ClientsToClose);
        Assert.DoesNotContain(plan.Steps, s => s.Contains("Alarm Tools"));
    }

    [Fact]
    public void Removing_the_plugin_leaves_alarm_tools_and_says_so()
    {
        MachineState state = new(new[] { Part(XProtectPart.SmartClient) }, new Version(0, 2, 0), true, true, false, true, true, "p", "d", new Version(1, 1, 0));
        Assert.Contains(Plan(state, new SetupOptions { Mode = SetupMode.Uninstall }).Afterwards, a => a.StartsWith("Alarm Tools for XProtect stays installed"));
    }

    [Fact]
    public void The_list_inside_says_which_alarm_tools_it_carries()
    {
        PayloadManifest manifest = PayloadManifest.Parse("version=0.2.0\r\nneeds-xprotect=26.1\r\nalarm-tools=1.1.0\r\nfile=plugin.def|3|abc\r\n")!;
        Assert.Equal(new Version(1, 1, 0), manifest.AlarmTools);
        Assert.Contains("alarm-tools=1.1.0", manifest.Write());
        Assert.Null(PayloadManifest.Parse("version=0.2.0\r\nfile=plugin.def|3|abc\r\n")!.AlarmTools);
    }

    [Fact]
    public void A_trial_install_puts_alarm_tools_on_after_the_plugin()
    {
        var payload = new FolderPayload(Staged(), new Version(0, 2, 0), R1, new Version(1, 1, 0));
        var machine = new TrialMachine(Path.Combine(_root, "computer"), TrialSpec.Parse("smartclient=26.1", out _)!, payload, _ => { });
        var said = new List<string>();

        SetupResult result = new SetupRunner(machine, said.Add).Run(new SetupOptions { Quiet = true });

        Assert.Equal(SetupExitCode.Done, result.Code);
        Assert.Contains(said, l => l.StartsWith("Installing Alarm Tools for XProtect"));
        Assert.Equal(new Version(1, 1, 0), machine.Read().AlarmToolsInstalled);

        // Run again: the same Alarm Tools is there, so it is not put on a second time.
        var again = new List<string>();
        Assert.Equal(SetupExitCode.Done, new SetupRunner(machine, again.Add).Run(new SetupOptions { Quiet = true }).Code);
        Assert.DoesNotContain(again, l => l.StartsWith("Installing Alarm Tools"));
    }

    [Fact]
    public void An_event_server_stopped_on_purpose_is_stopped_again_after_alarm_tools()
    {
        var payload = new FolderPayload(Staged(), new Version(0, 2, 0), R1, SetupPlanner.AlarmToolsSafeOnEventServer);
        var machine = new TrialMachine(Path.Combine(_root, "computer"), TrialSpec.Parse("eventserver=26.1", out _)!, payload, _ => { });
        Assert.Contains(SetupPlanner.Plan(machine.Read(), payload.Info, new SetupOptions()).Steps, s => s.Contains("so it is stopped again afterwards"));
        var said = new List<string>();

        SetupResult result = new SetupRunner(machine, said.Add).Run(new SetupOptions { Quiet = true });

        Assert.Equal(SetupExitCode.Done, result.Code);
        Assert.Contains(said, l => l.StartsWith("Alarm Tools' installer started the Event Server"));
        Assert.False(machine.EventServerRunning);
    }

    [Fact]
    public void Alarm_tools_1_2_0_is_held_back_on_event_server_computers_and_still_goes_on_clients()
    {
        var old = new PayloadInfo(true, new Version(0, 2, 0), R1, 5, new Version(1, 2, 0));
        SetupPlan server = Plan(Machine(null, false, Part(XProtectPart.EventServer, running: true)), new SetupOptions { RestartEventServer = true }, old);
        Assert.False(server.InstallAlarmTools);
        Assert.Contains(server.Afterwards, a => a.StartsWith("Alarm Tools for XProtect 1.2.0 is left off this computer because it runs the Event Server"));

        Assert.True(Plan(Machine(null, false, Part(XProtectPart.SmartClient)), null, old).InstallAlarmTools);
        Assert.True(Plan(Machine(null, false, Part(XProtectPart.EventServer, running: true)), new SetupOptions { RestartEventServer = true },
            new PayloadInfo(true, new Version(0, 2, 0), R1, 5, SetupPlanner.AlarmToolsSafeOnEventServer)).InstallAlarmTools);
    }

    [Fact]
    public void A_restart_with_alarm_tools_still_sees_the_plugin_load()
    {
        var payload = new FolderPayload(Staged(), new Version(0, 2, 0), R1, SetupPlanner.AlarmToolsSafeOnEventServer);
        var machine = new TrialMachine(Path.Combine(_root, "computer"), TrialSpec.Parse("eventserver=26.1 running", out _)!, payload, _ => { });
        var said = new List<string>();

        SetupResult result = new SetupRunner(machine, said.Add).Run(new SetupOptions { Quiet = true, RestartEventServer = true });

        Assert.Equal(SetupExitCode.Done, result.Code);
        Assert.True(machine.EventServerRunning);
        Assert.Contains("The Event Server is running again and has loaded the plugin.", said);
        Assert.DoesNotContain(said, l => l.StartsWith("Alarm Tools' installer started"));
    }

    private static string[] SplitLikeWindows(string line)
    {
        var words = new List<string>();
        var word = new StringBuilder();
        bool quoted = false, any = false;
        for (int i = 0; i < line.Length; i++)
        {
            char c = line[i];
            if (c == '\\' && i + 1 < line.Length && line[i + 1] == '"') { word.Append('"'); i++; any = true; }
            else if (c == '\\' && i + 1 < line.Length && line[i + 1] == '\\' && i + 2 < line.Length && line[i + 2] == '"') { word.Append('\\'); i++; any = true; }
            else if (c == '"') { quoted = !quoted; any = true; }
            else if (c == ' ' && !quoted) { if (any) words.Add(word.ToString()); word.Clear(); any = false; }
            else { word.Append(c); any = true; }
        }

        if (any) words.Add(word.ToString());
        return words.ToArray();
    }
}
