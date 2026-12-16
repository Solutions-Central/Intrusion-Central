using System;
using System.Collections.Generic;
using System.Linq;

namespace XpIntrusion.Setup
{
    /// <summary>
    /// Decides what a run of the installer does on a computer, from how the computer was found and
    /// what was asked for. It touches nothing: the same state and the same options always give the
    /// same plan, which is what the pages show, the dry run reports and the tests check.
    /// </summary>
    public static class SetupPlanner
    {
        /// <summary>
        /// The first Alarm Tools for XProtect that may go on a computer with the Event Server. 1.2.0's Event Server part
        /// stopped XProtect delivering other plugins' answers by address there (found 2026-12-15 on a 2026 R1 server: the
        /// Intrusion tab kept saying the Event Server had stopped answering), so until a fixed version is carried it is
        /// only put on Smart Client and Management Client computers.
        /// </summary>
        public static readonly Version AlarmToolsSafeOnEventServer = new Version(1, 2, 1);

        public static SetupPlan Plan(MachineState state, PayloadInfo payload, SetupOptions options)
        {
            if (state is null) throw new ArgumentNullException(nameof(state));
            if (payload is null) throw new ArgumentNullException(nameof(payload));
            if (options is null) throw new ArgumentNullException(nameof(options));

            return options.Mode == SetupMode.Uninstall ? PlanUninstall(state, options) : PlanInstall(state, payload, options);
        }

        private static SetupPlan PlanInstall(MachineState state, PayloadInfo payload, SetupOptions options)
        {
            var refusals = new List<SetupRefusal>();
            Version? installed = state.Installed == null ? null : SetupText.Three(state.Installed);
            Version mine = SetupText.Three(payload.Version);

            // Something is there to replace when the folder has files, whether or not their version could be read.
            bool replacing = state.PluginFilesPresent || installed != null;
            SetupAction action =
                !replacing ? SetupAction.Install
                : installed == null ? SetupAction.Repair
                : installed < mine ? SetupAction.Upgrade
                : installed == mine ? SetupAction.Repair
                : SetupAction.InstallOlder;

            if (!payload.Present)
            {
                refusals.Add(new SetupRefusal(SetupExitCode.NoPlugin,
                    "This copy of the installer has no plugin in it: it was built without one. Build it with build.ps1 -Installer."));
            }

            if (!state.AnyXProtect && !state.DownloadPages)
            {
                refusals.Add(new SetupRefusal(SetupExitCode.XProtectNotFound,
                    "XProtect was not found on this computer. " + SetupText.ShortName + " is a plugin for the XProtect Smart Client, Management Client and Event Server, so one of them has to be installed here first."));
            }

            // Only a version that is known to be older stops it. One that could not be read is not held against the computer.
            foreach (PartState part in state.Parts.Where(p => p.Present && p.Version != null && payload.Present && Older(p.Version!, payload.NeedsXProtect)))
            {
                refusals.Add(new SetupRefusal(SetupExitCode.XProtectTooOld,
                    "The " + SetupText.Name(part.Part) + " on this computer is XProtect " + SetupText.XProtectName(part.Version) + ". "
                    + SetupText.ShortName + " " + SetupText.PluginVersion(mine) + " needs XProtect " + SetupText.XProtectName(payload.NeedsXProtect) + " or newer. Update XProtect first."));
            }

            if (action == SetupAction.InstallOlder && !options.AllowOlder)
            {
                refusals.Add(new SetupRefusal(SetupExitCode.NewerInstalled,
                    SetupText.ShortName + " " + SetupText.PluginVersion(installed) + " is installed here, which is newer than the " + SetupText.PluginVersion(mine)
                    + " in this installer. To put the older version on anyway, run the installer with /allow-older."));
            }

            bool serverRunning = state.Part(XProtectPart.EventServer).Present && state.Part(XProtectPart.EventServer).Running;

            // Alarm Tools for XProtect (Solutions Central's Alarm Manager additions) travels with the plugin and is put on
            // when it is not here or older. Its own installer restarts an Event Server here and closes the clients, so it
            // needs the same say-so; where restarting was ruled out, the plugin goes on without it.
            Version? carried = payload.Present ? payload.AlarmTools : null;
            bool heldBack = carried != null && state.Part(XProtectPart.EventServer).Present && SetupText.Three(carried) < AlarmToolsSafeOnEventServer;
            bool alarmToolsWanted = carried != null && !heldBack && (state.AlarmToolsInstalled == null || SetupText.Three(state.AlarmToolsInstalled) < SetupText.Three(carried));
            bool alarmTools = alarmToolsWanted && !(serverRunning && options.RestartEventServer == false);

            // A client that is open holds the plugin's files once the plugin is installed. On a first install there is nothing
            // to hold, unless Alarm Tools is being put into it.
            List<XProtectPart> clients = replacing || alarmTools ? OpenClients(state) : new List<XProtectPart>();
            bool restartRequired = serverRunning && (replacing || alarmTools);
            bool ask = serverRunning && options.RestartEventServer == null && !options.Quiet;
            bool willRestart = serverRunning && options.RestartEventServer == true;
            RefuseRestart(refusals, serverRunning, restartRequired, options, "replaced");

            var steps = new List<string>();
            if (clients.Count > 0)
            {
                steps.Add("Wait for " + SetupText.Clients(clients) + " on this computer to be closed. "
                    + (replacing ? Capital(Hold(clients)) + " the plugin's files open." : "Alarm Tools for XProtect is installed into " + (clients.Count == 1 ? "it." : "them.")));
            }

            if (willRestart) steps.Add("Stop the Event Server. XProtect raises no events or alarms until it is started again, about half a minute later.");
            steps.Add((replacing ? "Replace the plugin's files in " : "Copy the plugin's " + Count(payload.FileCount, "file", "files") + " to ") + state.PluginFolder + "."
                + (action == SetupAction.Upgrade ? " " + SetupText.PluginVersion(installed) + " becomes " + SetupText.PluginVersion(mine) + "." : string.Empty));
            if (alarmTools)
            {
                steps.Add("Install Alarm Tools for XProtect " + SetupText.PluginVersion(carried) + " (Solutions Central's Alarm Manager additions: Send To, "
                    + "and each point's Panel, Area and cameras in the Alarm Manager)"
                    + (state.AlarmToolsInstalled != null ? " in place of " + SetupText.PluginVersion(state.AlarmToolsInstalled) : string.Empty) + "."
                    + (state.Part(XProtectPart.EventServer).Present && !serverRunning
                        ? " Its installer starts the Event Server, which is stopped here, so it is stopped again afterwards." : string.Empty));
            }

            if (willRestart) steps.Add("Start the Event Server again, and see whether it loads the plugin.");
            steps.Add("List " + SetupText.Product + " among Windows' installed apps, so it can be removed from there.");
            if (state.DownloadPages)
            {
                steps.Add("Put this installer on the Management Server's download pages, the Smart Client page and the administrator page, "
                    + "so the other computers can get it from there" + (state.OnDownloadPages ? ", in place of the version there now." : "."));
            }

            var afterwards = new List<string>();
            PartState server = state.Part(XProtectPart.EventServer);
            if (server.Present && !serverRunning) afterwards.Add("The Event Server is not running. It loads the plugin when it is started.");
            else if (serverRunning && !willRestart && !restartRequired && options.RestartEventServer == false)
            {
                afterwards.Add("The Event Server keeps running without the plugin. It loads it the next time it is started.");
            }

            List<XProtectPart> stillOpen = replacing || alarmTools ? new List<XProtectPart>() : OpenClients(state);
            if (stillOpen.Count > 0) afterwards.Add("Close and reopen " + SetupText.Clients(stillOpen) + " to load the plugin.");
            if (alarmToolsWanted && !alarmTools)
            {
                afterwards.Add("Alarm Tools for XProtect was left out: its installer restarts the Event Server, and that was not allowed. "
                    + "Install it later from https://github.com/Solutions-Central/Alarm-Tools-for-XProtect/releases.");
            }
            else if (heldBack)
            {
                afterwards.Add("Alarm Tools for XProtect " + SetupText.PluginVersion(carried) + " is left off this computer because it runs the Event Server: "
                    + "that version disturbs other plugins' messages there. Smart Client and Management Client computers still get it."
                    + (state.AlarmToolsInstalled != null && SetupText.Three(state.AlarmToolsInstalled) < AlarmToolsSafeOnEventServer
                        ? " The Alarm Tools " + SetupText.PluginVersion(state.AlarmToolsInstalled) + " installed here should be removed from Windows' installed apps." : string.Empty));
            }
            else if (carried != null && !alarmTools && state.AlarmToolsInstalled != null)
            {
                afterwards.Add("Alarm Tools for XProtect " + SetupText.PluginVersion(state.AlarmToolsInstalled) + " is already installed here.");
            }
            if (state.Part(XProtectPart.SmartClient).Present) afterwards.Add("In the Smart Client, look for the Intrusion tab.");
            if (state.Part(XProtectPart.ManagementClient).Present)
            {
                afterwards.Add("In the Management Client, add each panel under Access Control: Create access control system integration, Intrusion Panels.");
            }

            if (!server.Present) afterwards.Add("The plugin also has to be installed on the computer that runs the XProtect Event Server: that is where the panels are connected from.");
            if (state.DownloadPages) afterwards.Add("Other computers can get this installer from the Management Server's download pages: http://<management server>/installation/ for Smart Clients, /installation/admin/ for the Event Server and Management Clients.");

            return new SetupPlan(action, refusals, clients, serverRunning, restartRequired, willRestart, ask, false, steps, afterwards, installAlarmTools: alarmTools,
                downloadPages: state.DownloadPages);
        }

        private static SetupPlan PlanUninstall(MachineState state, SetupOptions options)
        {
            bool installed = state.PluginFilesPresent || state.Installed != null;
            bool removeData = options.RemoveData && state.DataPresent;
            PartState server = state.Part(XProtectPart.EventServer);
            bool serverRunning = server.Present && server.Running;

            // What the plugin added to XProtect is removed through the Event Server on this computer, so only where it runs.
            bool removeSettings = options.RemoveSettings && serverRunning;
            bool removePanels = options.RemovePanels && serverRunning;
            bool removeAlarmTools = options.RemoveAlarmTools && state.AlarmToolsInstalled != null;
            bool pages = state.OnDownloadPages;
            if (!installed && !state.ListedInApps && !removeData && !removeSettings && !removePanels && !removeAlarmTools && !pages)
            {
                return new SetupPlan(SetupAction.Nothing, new List<SetupRefusal>(), new List<XProtectPart>(), false, false, false, false, false,
                    new List<string>(), new List<string> { SetupText.ShortName + " is not installed on this computer." });
            }

            var refusals = new List<SetupRefusal>();

            // Alarm Tools lives in the clients too, and its own installer restarts the Event Server.
            List<XProtectPart> clients = installed || removeAlarmTools ? OpenClients(state) : new List<XProtectPart>();

            // The Event Server holds the plugin's files while the plugin is installed, and its data while it runs.
            bool restartRequired = serverRunning && (installed || removeData || removeAlarmTools);
            bool ask = restartRequired && options.RestartEventServer == null && !options.Quiet;
            bool willRestart = restartRequired && options.RestartEventServer == true;
            RefuseRestart(refusals, restartRequired, restartRequired, options, "removed");

            var steps = new List<string>();
            if (clients.Count > 0) steps.Add("Wait for " + SetupText.Clients(clients) + " on this computer to be closed. " + Capital(Hold(clients)) + " the plugin's files open.");
            if (removePanels)
            {
                steps.Add("Remove the panels from XProtect: every Access Control integration of the Intrusion plugin, with its units. "
                    + "This is done first, while the Event Server still has the plugin.");
            }

            if (willRestart) steps.Add("Stop the Event Server. XProtect raises no events or alarms until it is started again, about half a minute later.");
            if (installed) steps.Add("Remove the plugin's files from " + state.PluginFolder + ".");
            if (removeData) steps.Add("Remove its data in " + state.DataFolder + ": the history, the incidents and the key the panel passcodes are encrypted with.");
            if (pages) steps.Add("Take this installer off the Management Server's download pages.");
            if (removeAlarmTools)
            {
                steps.Add("Remove Alarm Tools for XProtect " + SetupText.PluginVersion(state.AlarmToolsInstalled) + " with its own installer"
                    + (server.Present ? ", which stops the Event Server and starts it again." : "."));
            }

            if (willRestart) steps.Add("Start the Event Server again.");
            if (removeSettings) steps.Add("Remove the alarm definitions and the recording rules the plugin made in XProtect, now that the Event Server runs without it.");
            steps.Add("Take " + SetupText.Product + " off Windows' list of installed apps.");

            var afterwards = new List<string>();
            if (state.DataPresent && !removeData) afterwards.Add("Its data stays in " + state.DataFolder + ", so nothing is lost if it is installed again.");
            if (removeData) afterwards.Add("The panel passcodes saved in XProtect can no longer be read. They have to be entered again if the plugin is installed again.");
            if ((options.RemoveSettings || options.RemovePanels) && !serverRunning)
            {
                afterwards.Add(server.Present
                    ? "The Event Server is not running, so what the plugin added to XProtect cannot be removed now. Start it and run this again, or delete it in the Management Client."
                    : "What the plugin added to XProtect is removed on the computer that runs the Event Server, not here.");
            }

            if (!removePanels && server.Present) afterwards.Add("The panels that were added in the Management Client stay in XProtect's configuration.");
            if (!removeSettings && server.Present) afterwards.Add("The alarm definitions and recording rules the plugin made stay in XProtect, for an administrator to keep or delete.");
            if (state.AlarmToolsInstalled != null && !removeAlarmTools) afterwards.Add("Alarm Tools for XProtect stays installed. Remove it from Windows' installed apps if it is not wanted.");

            return new SetupPlan(SetupAction.Uninstall, refusals, clients, serverRunning, restartRequired, willRestart, ask, removeData, steps, afterwards,
                downloadPages: pages, removeSettings: removeSettings, removePanels: removePanels, removeAlarmTools: removeAlarmTools);
        }

        /// <summary>
        /// The Event Server is only ever stopped with someone's say-so. Unattended, that has to be said
        /// on the command line one way or the other; and saying no is not possible where it holds the files.
        /// </summary>
        private static void RefuseRestart(List<SetupRefusal> refusals, bool serverRunning, bool restartRequired, SetupOptions options, string done)
        {
            if (!serverRunning) return;

            if (options.RestartEventServer == false && restartRequired)
            {
                refusals.Add(new SetupRefusal(SetupExitCode.RestartNotAllowed,
                    "The Event Server on this computer has the plugin's files open. They cannot be " + done + " without stopping it and starting it again, and that was not allowed."));
            }
            else if (options.RestartEventServer == null && options.Quiet)
            {
                refusals.Add(new SetupRefusal(SetupExitCode.RestartNotAllowed,
                    "An Event Server runs on this computer. Say /restart-event-server to let the installer stop it and start it again"
                    + (restartRequired ? ". Without that nothing can be " + done + ": it has the plugin's files open." : ", or /no-restart to leave it running.")));
            }
        }

        private static List<XProtectPart> OpenClients(MachineState state) =>
            new[] { XProtectPart.SmartClient, XProtectPart.ManagementClient }.Where(c => state.Part(c).Present && state.Part(c).Running).ToList();

        /// <summary>Compared by the first two numbers: 26.1 is 2026 R1 whatever build it is.</summary>
        private static bool Older(Version found, Version needed) =>
            found.Major < needed.Major || (found.Major == needed.Major && found.Minor < needed.Minor);

        private static string Hold(List<XProtectPart> clients) => clients.Count == 1 ? "it holds" : "they hold";

        private static string Capital(string text) => text.Length == 0 ? text : char.ToUpperInvariant(text[0]) + text.Substring(1);

        private static string Count(int n, string one, string many) => n + " " + (n == 1 ? one : many);
    }
}
