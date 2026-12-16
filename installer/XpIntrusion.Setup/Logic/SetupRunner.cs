using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace XpIntrusion.Setup
{
    /// <summary>Whether the Event Server took the plugin in after it was started again.</summary>
    public enum PluginLoad
    {
        /// <summary>Its log has nothing from the plugin since the start: it cannot be told.</summary>
        NotSeen,
        Loaded,

        /// <summary>The plugin reported a problem while starting.</summary>
        Problem,
    }

    /// <summary>
    /// The computer as the installer works on it. The real one stops services and writes under
    /// Program Files; the trial one does everything under a made-up folder; the tests use a fake.
    /// </summary>
    public interface ISetupMachine
    {
        MachineState Read();

        PayloadInfo Payload { get; }

        /// <summary>Which of the Smart Client and the Management Client are open right now.</summary>
        IReadOnlyList<XProtectPart> OpenClients();

        /// <summary>Stops the Event Server's service and returns once it says it has stopped.</summary>
        /// <exception cref="SetupException">It did not stop.</exception>
        void StopEventServer();

        /// <summary>Waits until the Event Server's process has ended, which is a little after its service says so. False when it is still there.</summary>
        bool WaitForEventServerToEnd(TimeSpan most);

        /// <summary>Starts the Event Server's service. False when it is not running afterwards.</summary>
        bool StartEventServer();

        /// <summary>The name of a file of the plugin that is held open, or null when all of them can be replaced.</summary>
        string? FileInUse();

        /// <exception cref="SetupException">The files were not replaced; the message says whether anything changed.</exception>
        InstallOutcome InstallFiles();

        void RemoveFiles();

        void RemoveData();

        /// <summary>Puts the plugin on, or takes it off, Windows' list of installed apps, with the copy of the installer that removes it.</summary>
        void ListInApps();

        /// <summary>
        /// Installs the Alarm Tools for XProtect the installer carries (its own MSI, unattended). Null when that worked;
        /// otherwise why not, in plain words. Its MSI restarts an Event Server on this computer and closes open clients.
        /// </summary>
        string? InstallAlarmTools();

        void UnlistFromApps();

        /// <summary>Puts this installer on the Management Server's download pages here, in place of an earlier version. Null when that worked; otherwise why not.</summary>
        string? PublishOnDownloadPages();

        /// <summary>Takes this installer off the Management Server's download pages here. Null when that worked; otherwise why not.</summary>
        string? RemoveFromDownloadPages();

        /// <summary>Removes Alarm Tools for XProtect with its own installer. Null when that worked; otherwise why not.</summary>
        string? UninstallAlarmTools();

        /// <summary>
        /// Removes every Access Control integration of the plugin (the panels) through the Event Server here, which must
        /// still have the plugin. Says what it removed; the problem is null when everything asked for went.
        /// </summary>
        CleanupOutcome RemovePanels();

        /// <summary>
        /// Removes the alarm definitions and the recording rules the plugin made, through the Event Server here and the
        /// Management Server. Waits for an Event Server that has just been started to answer.
        /// </summary>
        CleanupOutcome RemoveSettings();

        /// <summary>Only looks: what <see cref="RemovePanels"/> and <see cref="RemoveSettings"/> would remove, in plain words. Changes nothing.</summary>
        CleanupOutcome FindInXProtect(bool panels, bool settings);

        /// <summary>Looks in the plugin's own Event Server log for what it wrote since the Event Server was started.</summary>
        PluginLoad PluginLoadedSince(DateTime since);

        DateTime Now { get; }

        /// <summary>Waits. Not at all in the tests.</summary>
        void Pause(TimeSpan time);

        string LogPath { get; }
    }

    /// <summary>What removing something from XProtect's configuration did.</summary>
    public sealed class CleanupOutcome
    {
        public CleanupOutcome(IReadOnlyList<string> done, string? problem)
        {
            Done = done ?? new List<string>();
            Problem = problem;
        }

        /// <summary>What was removed, in plain words.</summary>
        public IReadOnlyList<string> Done { get; }

        /// <summary>Null when everything asked for was removed; otherwise what is left and why.</summary>
        public string? Problem { get; }
    }

    /// <summary>How a run ended.</summary>
    public sealed class SetupResult
    {
        public SetupResult(SetupExitCode code, SetupAction action, bool changed, IReadOnlyList<string> lines)
        {
            Code = code;
            Action = action;
            Changed = changed;
            Lines = lines;
        }

        public SetupExitCode Code { get; }

        public SetupAction Action { get; }

        /// <summary>False when the computer is exactly as it was.</summary>
        public bool Changed { get; }

        /// <summary>Everything that was said along the way, in order.</summary>
        public IReadOnlyList<string> Lines { get; }

        /// <summary>It did what it set out to do, even if something is left for a person to look at.</summary>
        public bool Succeeded => Code == SetupExitCode.Done;

        /// <summary>The large words on the last page.</summary>
        public string Headline =>
            Succeeded ? SetupText.Done(Action)
            : Code == SetupExitCode.EventServerNotStarted ? SetupText.Done(Action) + ", but the Event Server Did Not Start"
            : Code == SetupExitCode.AlarmToolsNotInstalled ? SetupText.Done(Action) + ", but Alarm Tools Was Not Installed"
            : Code == SetupExitCode.XProtectNotCleanedUp ? SetupText.Done(Action) + ", but Not All of Its XProtect Configuration"
            : Code == SetupExitCode.Cancelled ? "Cancelled"
            : SetupText.NotDone(Action);
    }

    /// <summary>
    /// Carries a plan out, step by step, saying what it does as it goes. Whatever happens, an Event
    /// Server it stopped is started again.
    /// </summary>
    public sealed class SetupRunner
    {
        /// <summary>How long the plugin's files may stay held after the Event Server and the clients are gone.</summary>
        public static readonly TimeSpan FilesFreeWithin = TimeSpan.FromSeconds(30);

        public static readonly TimeSpan EventServerEndsWithin = TimeSpan.FromSeconds(60);

        /// <summary>How long to look for the plugin's first words in the Event Server's log.</summary>
        public static readonly TimeSpan PluginLoadsWithin = TimeSpan.FromSeconds(60);

        private readonly ISetupMachine _machine;
        private readonly Action<string> _say;
        private readonly Func<bool> _cancelled;
        private readonly List<string> _lines = new List<string>();

        /// <param name="say">Told each line as it happens. May be null.</param>
        /// <param name="cancelled">Asked while waiting for clients to be closed, the only time a run can be given up. May be null.</param>
        public SetupRunner(ISetupMachine machine, Action<string>? say = null, Func<bool>? cancelled = null)
        {
            _machine = machine ?? throw new ArgumentNullException(nameof(machine));
            _say = say ?? (_ => { });
            _cancelled = cancelled ?? (() => false);
        }

        public SetupResult Run(SetupOptions options)
        {
            if (options is null) throw new ArgumentNullException(nameof(options));

            MachineState state = _machine.Read();
            SetupPlan plan = SetupPlanner.Plan(state, _machine.Payload, options);
            bool changed = false;

            SetupResult End(SetupExitCode code, string? last = null)
            {
                if (last != null) Say(last);
                if (code != SetupExitCode.Done && !changed) Say("Nothing was changed.");
                return new SetupResult(code, plan.Action, changed, _lines.ToList());
            }

            if (!plan.CanGoOn)
            {
                foreach (SetupRefusal refusal in plan.Refusals) Say(refusal.Text);
                return End(plan.Refusals[0].Code);
            }

            // Asked on the pages and not agreed to: where the Event Server holds the files there is no going on without it.
            if (plan.RestartRequired && !plan.WillRestart)
            {
                return End(SetupExitCode.RestartNotAllowed, "The Event Server on this computer has the plugin's files open, and stopping it was not allowed.");
            }

            if (options.DryRun)
            {
                Say("Dry run. This is what would be done:");
                for (int i = 0; i < plan.Steps.Count; i++) Say((i + 1).ToString(CultureInfo.InvariantCulture) + ". " + plan.Steps[i]);
                if (plan.RemovePanels || plan.RemoveSettings)
                {
                    CleanupOutcome found = _machine.FindInXProtect(plan.RemovePanels, plan.RemoveSettings);
                    foreach (string line in found.Done) Say(line);
                    if (found.Problem != null) Say(found.Problem);
                }

                foreach (string note in plan.Afterwards) Say(note);
                return End(SetupExitCode.Done, "Nothing was changed.");
            }

            if (plan.Action == SetupAction.Nothing)
            {
                foreach (string note in plan.Afterwards) Say(note);
                return End(SetupExitCode.Done);
            }

            if (state.AdministratorNeeded && !state.IsAdministrator)
            {
                return End(SetupExitCode.NeedsAdministrator, "This has to be run as an administrator: it writes under Program Files.");
            }

            SetupExitCode? waited = WaitForClients(plan, options);
            if (waited != null) return End(waited.Value);

            // The panels go first, while the Event Server still has the plugin: an integration whose plugin is gone may
            // not even be loaded by it. What is left over is said at the end; the plugin is removed either way.
            var leftInXProtect = new List<string>();
            if (plan.RemovePanels)
            {
                Say("Removing the panels from XProtect.");
                CleanupOutcome panels = _machine.RemovePanels();
                foreach (string line in panels.Done) Say(line);
                if (panels.Done.Count > 0) changed = true;
                if (panels.Problem != null) leftInXProtect.Add(panels.Problem);
            }

            // From here on, whatever goes wrong is kept until an Event Server that was stopped has been started again.
            SetupExitCode? wrong = null;
            string? why = null;
            string? alarmToolsProblem = null;
            bool stopped = false;
            DateTime? startedEarly = null;
            try
            {
                if (plan.WillRestart)
                {
                    Say("Stopping the Event Server.");
                    stopped = true;
                    _machine.StopEventServer();
                    if (!_machine.WaitForEventServerToEnd(EventServerEndsWithin)) Say("The Event Server is taking long to end.");
                }

                string? held = WaitUntilFree();
                if (held != null)
                {
                    wrong = SetupExitCode.FilesInUse;
                    why = held + " in the plugin's folder is still held open by another program, so nothing was replaced.";
                }
                else if (plan.Action == SetupAction.Uninstall)
                {
                    if (state.PluginFilesPresent || state.Installed != null)
                    {
                        Say("Removing the plugin's files.");
                        _machine.RemoveFiles();
                        changed = true;
                    }

                    if (plan.RemoveData)
                    {
                        Say("Removing its data.");
                        _machine.RemoveData();
                        changed = true;
                    }

                    if (plan.DownloadPages)
                    {
                        string? pages = _machine.RemoveFromDownloadPages();
                        Say(pages ?? "Taken off the Management Server's download pages.");
                        changed = true;
                    }

                    if (plan.RemoveAlarmTools)
                    {
                        // Its MSI stops and starts the Event Server itself, as when it was installed.
                        bool wasStopped = !stopped && state.Part(XProtectPart.EventServer).Present && !state.Part(XProtectPart.EventServer).Running;
                        Say("Removing Alarm Tools for XProtect.");
                        if (stopped) startedEarly = _machine.Now;
                        string? alarmTools = _machine.UninstallAlarmTools();
                        Say(alarmTools ?? "Alarm Tools for XProtect was removed.");
                        changed = true;
                        if (wasStopped && _machine.Read().Part(XProtectPart.EventServer).Running) StopAgain();
                    }

                    _machine.UnlistFromApps();
                    changed = true;
                }
                else
                {
                    Say(state.PluginFilesPresent ? "Replacing the plugin's files." : "Copying the plugin's files.");
                    InstallOutcome outcome = _machine.InstallFiles();
                    changed = true;
                    if (outcome.Removed.Any(PluginFiles.IsNeverInstalled)) Say("Took out the file that made the Smart Client show made-up data.");
                    _machine.ListInApps();

                    // The other computers get it from the Management Server's download pages. Not getting there is said, never a failure.
                    if (plan.DownloadPages)
                    {
                        string? pages = _machine.PublishOnDownloadPages();
                        Say(pages ?? "Put on the Management Server's download pages.");
                    }

                    // The plugin is in. Alarm Tools going wrong does not undo it: it is said at the end instead.
                    if (plan.InstallAlarmTools)
                    {
                        // Its MSI stops and starts the Event Server itself: one stopped here is running again when it
                        // ends, with the plugin's new files, and one that was stopped before is running too.
                        bool wasStopped = !stopped && state.Part(XProtectPart.EventServer).Present && !state.Part(XProtectPart.EventServer).Running;
                        Say("Installing Alarm Tools for XProtect " + SetupText.PluginVersion(_machine.Payload.AlarmTools) + ".");
                        if (stopped) startedEarly = _machine.Now;
                        alarmToolsProblem = _machine.InstallAlarmTools();
                        if (wasStopped && _machine.Read().Part(XProtectPart.EventServer).Running) StopAgain();
                    }
                }
            }
            catch (SetupException ex)
            {
                // Its message says whether anything was changed.
                wrong = ex.Code;
                why = ex.Message;
            }
            catch (Exception ex)
            {
                // Nothing may get past this point without the Event Server being started again below.
                wrong = SetupExitCode.Failed;
                why = "It did not work: " + ex.Message + " The log has the details: " + _machine.LogPath;
            }

            DateTime startedAt = _machine.Now;
            if (stopped)
            {
                Say("Starting the Event Server.");
                startedAt = startedEarly ?? _machine.Now;
                if (!_machine.StartEventServer())
                {
                    if (why != null) Say(why);
                    Say("The Event Server did not start again. Start \"Milestone XProtect Event Server\" in Windows' Services, or restart the computer.");
                    return new SetupResult(wrong ?? SetupExitCode.EventServerNotStarted, plan.Action, true, _lines.ToList());
                }

                if (wrong != null) Say("The Event Server is running again.");
            }

            if (wrong != null)
            {
                Say(why!);
                return new SetupResult(wrong.Value, plan.Action, changed, _lines.ToList());
            }

            if (stopped && plan.Action != SetupAction.Uninstall) Say(Loaded(startedAt));

            // The alarm definitions and the recording rules go once the Event Server runs without the plugin, which would
            // otherwise put them back.
            if (plan.RemoveSettings)
            {
                Say("Removing the plugin's alarm definitions and recording rules from XProtect.");
                CleanupOutcome settings = _machine.RemoveSettings();
                foreach (string line in settings.Done) Say(line);
                if (settings.Problem != null) leftInXProtect.Add(settings.Problem);
            }

            foreach (string note in plan.Afterwards) Say(note);
            if (leftInXProtect.Count > 0)
            {
                foreach (string line in leftInXProtect) Say(line);
                return End(SetupExitCode.XProtectNotCleanedUp);
            }

            if (alarmToolsProblem != null)
            {
                Say(alarmToolsProblem);
                Say("The plugin works without it. Alarm Tools for XProtect can be installed later from https://github.com/Solutions-Central/Alarm-Tools-for-XProtect/releases.");
                return End(SetupExitCode.AlarmToolsNotInstalled);
            }

            return End(SetupExitCode.Done);
        }

        /// <summary>
        /// Waits for the clients that hold the plugin's files to be closed by whoever has them open.
        /// They are never closed from here: someone may be in the middle of something.
        /// </summary>
        private SetupExitCode? WaitForClients(SetupPlan plan, SetupOptions options)
        {
            if (plan.ClientsToClose.Count == 0) return null;

            IReadOnlyList<XProtectPart> open = _machine.OpenClients();
            if (open.Count == 0) return null;

            // The pages wait for as long as it takes; unattended, only as long as was said.
            TimeSpan? most = options.Quiet ? TimeSpan.FromSeconds(options.WaitSeconds) : (TimeSpan?)null;
            DateTime began = _machine.Now;
            string said = string.Empty;
            while (open.Count > 0)
            {
                if (_cancelled()) return Stop(SetupExitCode.Cancelled, "Cancelled while waiting.");
                if (most != null && _machine.Now - began >= most.Value)
                {
                    return Stop(SetupExitCode.FilesInUse, "Close " + SetupText.Clients(open) + " on this computer and run this again. "
                        + (open.Count == 1 ? "It holds" : "They hold") + " the plugin's files open, and the installer does not close "
                        + (open.Count == 1 ? "it" : "them") + " itself.");
                }

                string waiting = "Waiting for " + SetupText.Clients(open) + " to be closed.";
                if (waiting != said) Say(said = waiting);
                _machine.Pause(TimeSpan.FromSeconds(1));
                open = _machine.OpenClients();
            }

            return null;

            SetupExitCode Stop(SetupExitCode code, string why)
            {
                Say(why);
                return code;
            }
        }

        /// <summary>A program lets go of its files a moment after it has ended. Null once every file can be replaced.</summary>
        private string? WaitUntilFree()
        {
            DateTime began = _machine.Now;
            string? held = _machine.FileInUse();
            while (held != null && _machine.Now - began < FilesFreeWithin)
            {
                _machine.Pause(TimeSpan.FromSeconds(2));
                held = _machine.FileInUse();
            }

            return held;
        }

        /// <summary>Alarm Tools' installer started an Event Server that had been stopped on purpose.</summary>
        private void StopAgain()
        {
            Say("Alarm Tools' installer started the Event Server. It was stopped before, so it is being stopped again.");
            try
            {
                _machine.StopEventServer();
            }
            catch (SetupException)
            {
                Say("The Event Server could not be stopped again. Stop \"Milestone XProtect Event Server\" in Windows' Services if it is to stay stopped.");
            }
        }

        private string Loaded(DateTime since)
        {
            DateTime began = _machine.Now;
            PluginLoad load = _machine.PluginLoadedSince(since);
            while (load == PluginLoad.NotSeen && _machine.Now - began < PluginLoadsWithin)
            {
                _machine.Pause(TimeSpan.FromSeconds(2));
                load = _machine.PluginLoadedSince(since);
            }

            return load == PluginLoad.Loaded ? "The Event Server is running again and has loaded the plugin."
                : load == PluginLoad.Problem ? "The Event Server is running again, but the plugin reported a problem while starting. Its log says what: " + PluginLogCheck.LogName
                : "The Event Server is running again. Whether it loaded the plugin could not be told yet; its log will say: " + PluginLogCheck.LogName;
        }

        private void Say(string line)
        {
            _lines.Add(line);
            _say(line);
        }
    }

    /// <summary>Reads the plugin's own Event Server log for whether it started after a given moment.</summary>
    public static class PluginLogCheck
    {
        public const string LogName = "ProgramData\\XpIntrusion\\logs\\EventServer.log";

        /// <param name="lines">The end of the log. Each line starts with its time: "2026-11-18 15:49:18 INFO  ...".</param>
        public static PluginLoad Since(IEnumerable<string> lines, DateTime since)
        {
            if (lines is null) throw new ArgumentNullException(nameof(lines));

            // The log's times have no fractions of a second, so a line from the very second counts.
            DateTime from = since.AddSeconds(-1);
            PluginLoad found = PluginLoad.NotSeen;
            foreach (string line in lines)
            {
                if (line.Length < 20 || !DateTime.TryParseExact(line.Substring(0, 19), "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime at) || at < from)
                {
                    continue;
                }

                // "Started with 2 panel(s)." is the last thing the plugin says when it has come up.
                if (line.IndexOf(": Started with ", StringComparison.Ordinal) > 0) return PluginLoad.Loaded;
                if (line.IndexOf(" ERROR Init:", StringComparison.Ordinal) > 0) found = PluginLoad.Problem;
            }

            return found;
        }
    }
}
