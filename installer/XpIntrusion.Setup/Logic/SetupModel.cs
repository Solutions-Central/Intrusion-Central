using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace XpIntrusion.Setup
{
    /// <summary>
    /// What the installer tells whoever started it when it ends. Unattended roll-outs go by these, so
    /// a number never changes its meaning once released.
    /// </summary>
    public enum SetupExitCode
    {
        /// <summary>Done, or there was nothing to do.</summary>
        Done = 0,

        /// <summary>Something went wrong that none of the others describe. The log says what.</summary>
        Failed = 1,

        BadArguments = 2,

        /// <summary>It was not started as an administrator and could not ask for one. Nothing was changed.</summary>
        NeedsAdministrator = 3,

        /// <summary>No XProtect Smart Client, Management Client or Event Server is on this computer.</summary>
        XProtectNotFound = 4,

        /// <summary>XProtect here is older than the plugin was built for.</summary>
        XProtectTooOld = 5,

        /// <summary>The plugin's files are held open and stayed so. Nothing was replaced.</summary>
        FilesInUse = 6,

        /// <summary>The Event Server would have to be restarted and nobody allowed it. Nothing was changed.</summary>
        RestartNotAllowed = 7,

        /// <summary>A newer version of the plugin is installed than this installer holds.</summary>
        NewerInstalled = 8,

        /// <summary>This copy of the installer was built without the plugin in it.</summary>
        NoPlugin = 9,

        Cancelled = 10,

        /// <summary>The work was done, but the Event Server did not start again afterwards.</summary>
        EventServerNotStarted = 11,

        /// <summary>The plugin was installed, but Alarm Tools for XProtect, which the installer carries, was not. The log says why.</summary>
        AlarmToolsNotInstalled = 12,

        /// <summary>The plugin was removed, but some of what it added to XProtect's configuration, which was asked to go too, is still there. The log says what.</summary>
        XProtectNotCleanedUp = 13,
    }

    public enum SetupMode
    {
        Install,
        Uninstall,
    }

    /// <summary>What a run comes down to on this particular computer.</summary>
    public enum SetupAction
    {
        Install,
        Upgrade,

        /// <summary>The same version is there already: its files are put down again.</summary>
        Repair,

        /// <summary>An older version over a newer one, which only happens when asked for.</summary>
        InstallOlder,
        Uninstall,

        /// <summary>There is nothing to do: asked to remove what is not there.</summary>
        Nothing,
    }

    /// <summary>The parts of XProtect a plugin loads in.</summary>
    public enum XProtectPart
    {
        EventServer,
        ManagementClient,
        SmartClient,
    }

    /// <summary>One part of XProtect as it was found on the computer.</summary>
    public sealed class PartState
    {
        public PartState(XProtectPart part, bool present, Version? version, bool running)
        {
            Part = part;
            Present = present;
            Version = version;
            Running = running;
        }

        public XProtectPart Part { get; }

        public bool Present { get; }

        /// <summary>Its XProtect version, or null when that could not be read.</summary>
        public Version? Version { get; }

        /// <summary>The Event Server's service is running, or the client is open.</summary>
        public bool Running { get; }
    }

    /// <summary>Everything about the computer that decides what the installer does. Read once, before anything is changed.</summary>
    public sealed class MachineState
    {
        public MachineState(IReadOnlyList<PartState> parts, Version? installed, bool pluginFilesPresent, bool listedInApps, bool dataPresent,
            bool isAdministrator, bool administratorNeeded, string pluginFolder, string dataFolder, Version? alarmToolsInstalled = null,
            bool downloadPages = false, bool onDownloadPages = false)
        {
            AlarmToolsInstalled = alarmToolsInstalled;
            DownloadPages = downloadPages;
            OnDownloadPages = onDownloadPages;
            Parts = parts ?? throw new ArgumentNullException(nameof(parts));
            Installed = installed;
            PluginFilesPresent = pluginFilesPresent;
            ListedInApps = listedInApps;
            DataPresent = dataPresent;
            IsAdministrator = isAdministrator;
            AdministratorNeeded = administratorNeeded;
            PluginFolder = pluginFolder ?? string.Empty;
            DataFolder = dataFolder ?? string.Empty;
        }

        public IReadOnlyList<PartState> Parts { get; }

        /// <summary>The version of the plugin that is installed, or null when it is not, or its version cannot be read.</summary>
        public Version? Installed { get; }

        /// <summary>The plugin's folder has files in it. True without <see cref="Installed"/> for a damaged install.</summary>
        public bool PluginFilesPresent { get; }

        /// <summary>The plugin is in Windows' list of installed apps.</summary>
        public bool ListedInApps { get; }

        /// <summary>The Event Server's data is there: the history, the incidents and the key the panel passcodes are encrypted with.</summary>
        public bool DataPresent { get; }

        public bool IsAdministrator { get; }

        /// <summary>False only when trying the installer out against a made-up folder.</summary>
        public bool AdministratorNeeded { get; }

        public string PluginFolder { get; }

        public string DataFolder { get; }

        /// <summary>The version of Alarm Tools for XProtect installed here, or null when it is not.</summary>
        public Version? AlarmToolsInstalled { get; }

        /// <summary>The XProtect Management Server's download pages are on this computer (its Download Manager's IIS\Httpdocs).</summary>
        public bool DownloadPages { get; }

        /// <summary>This installer is offered on those download pages now.</summary>
        public bool OnDownloadPages { get; }

        public PartState Part(XProtectPart part) => Parts.FirstOrDefault(p => p.Part == part) ?? new PartState(part, false, null, false);

        public bool AnyXProtect => Parts.Any(p => p.Present);
    }

    /// <summary>What the installer carries: which version of the plugin, and the oldest XProtect it loads in.</summary>
    public sealed class PayloadInfo
    {
        public PayloadInfo(bool present, Version version, Version needsXProtect, int fileCount, Version? alarmTools = null, string? label = null)
        {
            AlarmTools = alarmTools;
            Label = string.IsNullOrWhiteSpace(label) ? null : label!.Trim();
            Present = present;
            Version = version ?? new Version(0, 0, 0);
            NeedsXProtect = needsXProtect ?? new Version(0, 0);
            FileCount = fileCount;
        }

        public static PayloadInfo None { get; } = new PayloadInfo(false, new Version(0, 0, 0), new Version(0, 0), 0);

        public bool Present { get; }

        public Version Version { get; }

        public Version NeedsXProtect { get; }

        /// <summary>The release as people see it, such as "1.0.0-beta.1"; null when it is the version itself.</summary>
        public string? Label { get; }

        /// <summary>A pre-release, such as a beta: its label has a part after the version ("1.0.0-beta.1").</summary>
        public bool IsPreRelease => Label != null && Label.IndexOf('-') > 0;

        public int FileCount { get; }

        /// <summary>The version of Alarm Tools for XProtect (Solutions Central's Alarm Manager additions) the installer carries; null when none.</summary>
        public Version? AlarmTools { get; }
    }

    /// <summary>What whoever started the installer asked for.</summary>
    public sealed class SetupOptions
    {
        public SetupMode Mode { get; set; } = SetupMode.Install;

        /// <summary>Unattended: no pages and no questions. The exit code and the log say what happened.</summary>
        public bool Quiet { get; set; }

        /// <summary>Only say what would be done. Nothing is changed and no administrator is needed.</summary>
        public bool DryRun { get; set; }

        /// <summary>
        /// Whether the Event Server may be stopped and started. Null means nobody has said: the pages
        /// ask, and an unattended run on a computer with a running Event Server refuses.
        /// </summary>
        public bool? RestartEventServer { get; set; }

        /// <summary>Unattended: how long to wait for an open Smart Client or Management Client to be closed.</summary>
        public int WaitSeconds { get; set; }

        /// <summary>With uninstall: also remove the history, the incidents and the key for the passcodes.</summary>
        public bool RemoveData { get; set; }

        /// <summary>With uninstall on the Event Server: also remove the alarm definitions and recording rules the plugin made in XProtect.</summary>
        public bool RemoveSettings { get; set; }

        /// <summary>With uninstall on the Event Server: also remove the panels, that is every Access Control integration of the plugin.</summary>
        public bool RemovePanels { get; set; }

        /// <summary>With uninstall: also remove Alarm Tools for XProtect.</summary>
        public bool RemoveAlarmTools { get; set; }

        /// <summary>The Management Server's address, where it is not on this computer. Only needed to remove the recording rules.</summary>
        public string? ManagementServer { get; set; }

        /// <summary>Put this version on even though a newer one is there.</summary>
        public bool AllowOlder { get; set; }

        public string? LogFile { get; set; }

        /// <summary>For trying the installer out: everything goes under this folder, and XProtect, services and the registry are left alone.</summary>
        public string? TrialFolder { get; set; }

        /// <summary>With a trial: the made-up computer to pretend to be on.</summary>
        public string? TrialMachine { get; set; }

        /// <summary>Use the plugin files in this folder instead of the ones inside the installer.</summary>
        public string? PayloadFolder { get; set; }

        public bool ShowHelp { get; set; }

        /// <summary>For checking the pages: draw each of them to an image in this folder and end.</summary>
        public string? RenderFolder { get; set; }

        public SetupOptions Copy() => (SetupOptions)MemberwiseClone();
    }

    /// <summary>A reason the installer will not go on, and what it then ends with.</summary>
    public sealed class SetupRefusal
    {
        public SetupRefusal(SetupExitCode code, string text)
        {
            Code = code;
            Text = text;
        }

        public SetupExitCode Code { get; }

        public string Text { get; }
    }

    /// <summary>What will be done on this computer, worked out before anything is touched.</summary>
    public sealed class SetupPlan
    {
        public SetupPlan(SetupAction action, IReadOnlyList<SetupRefusal> refusals, IReadOnlyList<XProtectPart> clientsToClose, bool eventServerRunning,
            bool restartRequired, bool willRestart, bool askAboutRestart, bool removeData, IReadOnlyList<string> steps, IReadOnlyList<string> afterwards,
            bool installAlarmTools = false, bool downloadPages = false, bool removeSettings = false, bool removePanels = false, bool removeAlarmTools = false)
        {
            InstallAlarmTools = installAlarmTools;
            DownloadPages = downloadPages;
            RemoveSettings = removeSettings;
            RemovePanels = removePanels;
            RemoveAlarmTools = removeAlarmTools;
            Action = action;
            Refusals = refusals;
            ClientsToClose = clientsToClose;
            EventServerRunning = eventServerRunning;
            RestartRequired = restartRequired;
            WillRestart = willRestart;
            AskAboutRestart = askAboutRestart;
            RemoveData = removeData;
            Steps = steps;
            Afterwards = afterwards;
        }

        public SetupAction Action { get; }

        /// <summary>Why it cannot go on. Empty when it can.</summary>
        public IReadOnlyList<SetupRefusal> Refusals { get; }

        /// <summary>Clients that are open and hold the plugin's files. They have to be closed by whoever has them open.</summary>
        public IReadOnlyList<XProtectPart> ClientsToClose { get; }

        public bool EventServerRunning { get; }

        /// <summary>The Event Server has the plugin's files open, so nothing can be replaced or removed without restarting it.</summary>
        public bool RestartRequired { get; }

        /// <summary>The Event Server will be stopped and started again.</summary>
        public bool WillRestart { get; }

        /// <summary>Nobody has said yet whether the Event Server may be restarted. The pages ask.</summary>
        public bool AskAboutRestart { get; }

        public bool RemoveData { get; }

        /// <summary>What will be done, in order, in plain words.</summary>
        public IReadOnlyList<string> Steps { get; }

        /// <summary>What is left for a person to do or know once it is done.</summary>
        public IReadOnlyList<string> Afterwards { get; }

        /// <summary>The Alarm Tools for XProtect the installer carries is installed after the plugin's files.</summary>
        public bool InstallAlarmTools { get; }

        /// <summary>The installer is put on (installing) or taken off (removing) the Management Server's download pages on this computer.</summary>
        public bool DownloadPages { get; }

        /// <summary>The plugin's alarm definitions and recording rules are removed from XProtect, once the Event Server runs without the plugin.</summary>
        public bool RemoveSettings { get; }

        /// <summary>The panels' Access Control integrations are removed from XProtect, first, while the Event Server still has the plugin.</summary>
        public bool RemovePanels { get; }

        /// <summary>Alarm Tools for XProtect is removed too.</summary>
        public bool RemoveAlarmTools { get; }

        public bool CanGoOn => Refusals.Count == 0;
    }

    /// <summary>The words used for versions, parts and actions, in one place so the pages, the log and the tests agree.</summary>
    public static class SetupText
    {
        public const string Product = "Intrusion Central for XProtect";

        /// <summary>The product's name up to 1.0.0-beta.1. Its installer folder and download page entries are taken away on upgrade.</summary>
        public const string FormerProduct = "Intrusion Central";

        public const string Publisher = "Solutions Central";

        public const string ShortName = Product;

        public static string Name(XProtectPart part) =>
            part == XProtectPart.EventServer ? "Event Server" : part == XProtectPart.ManagementClient ? "Management Client" : "Smart Client";

        /// <summary>"2026 R1" for 26.1, which is how XProtect versions are known. Anything else as its numbers.</summary>
        public static string XProtectName(Version? version)
        {
            if (version == null) return "an Unknown Version";
            if (version.Major >= 13 && version.Major <= 60 && version.Minor >= 1 && version.Minor <= 4)
            {
                return (2000 + version.Major).ToString(CultureInfo.InvariantCulture) + " R" + version.Minor.ToString(CultureInfo.InvariantCulture);
            }

            return version.ToString(2);
        }

        /// <summary>The release the installer carries, as people see it: its label ("1.0.0-beta.1"), else its version.</summary>
        public static string Release(PayloadInfo payload) => payload.Label ?? PluginVersion(payload.Version);

        /// <summary>A plugin version the way it is shown: three numbers.</summary>
        public static string PluginVersion(Version? version) => version == null ? "an Unknown Version" : Three(version).ToString(3);

        /// <summary>The first three numbers of a version, which is all that tells one plugin version from another.</summary>
        public static Version Three(Version version) => new Version(version.Major, version.Minor, Math.Max(0, version.Build));

        /// <summary>The word on the button that starts it.</summary>
        public static string Verb(SetupAction action)
        {
            switch (action)
            {
                case SetupAction.Upgrade: return "Upgrade";
                case SetupAction.Repair: return "Repair";
                case SetupAction.InstallOlder: return "Install Older Version";
                case SetupAction.Uninstall: return "Remove";
                case SetupAction.Nothing: return "Close";
                default: return "Install";
            }
        }

        /// <summary>What is said when it is done: "Installed", "Upgraded", "Repaired", "Removed".</summary>
        public static string Done(SetupAction action)
        {
            switch (action)
            {
                case SetupAction.Upgrade: return "Upgraded";
                case SetupAction.Repair: return "Repaired";
                case SetupAction.Uninstall: return "Removed";
                case SetupAction.Nothing: return "Nothing to Do";
                default: return "Installed";
            }
        }

        /// <summary>What is said when it was not done.</summary>
        public static string NotDone(SetupAction action)
        {
            switch (action)
            {
                case SetupAction.Upgrade: return "Not Upgraded";
                case SetupAction.Repair: return "Not Repaired";
                case SetupAction.Uninstall: return "Not Removed";
                default: return "Not Installed";
            }
        }

        /// <summary>"the Smart Client", "the Smart Client and the Management Client".</summary>
        public static string Clients(IReadOnlyList<XProtectPart> clients) => string.Join(" and ", clients.Select(c => "the " + Name(c)));

        public static string Describe(SetupExitCode code)
        {
            switch (code)
            {
                case SetupExitCode.Done: return "Done.";
                case SetupExitCode.BadArguments: return "The command line was not understood.";
                case SetupExitCode.NeedsAdministrator: return "An administrator is needed.";
                case SetupExitCode.XProtectNotFound: return "XProtect was not found on this computer.";
                case SetupExitCode.XProtectTooOld: return "XProtect on this computer is too old.";
                case SetupExitCode.FilesInUse: return "The plugin's files are in use.";
                case SetupExitCode.RestartNotAllowed: return "The Event Server would have to be restarted, and that was not allowed.";
                case SetupExitCode.NewerInstalled: return "A newer version is already installed.";
                case SetupExitCode.NoPlugin: return "This installer has no plugin in it.";
                case SetupExitCode.Cancelled: return "Cancelled.";
                case SetupExitCode.EventServerNotStarted: return "The Event Server did not start again.";
                case SetupExitCode.AlarmToolsNotInstalled: return "Alarm Tools for XProtect was not installed.";
                case SetupExitCode.XProtectNotCleanedUp: return "Some of what it added to XProtect is still there.";
                default: return "It failed.";
            }
        }
    }

    /// <summary>Something went wrong that the installer can say in plain words.</summary>
    public sealed class SetupException : Exception
    {
        public SetupException(string message, SetupExitCode code = SetupExitCode.Failed, Exception? inner = null) : base(message, inner)
        {
            Code = code;
        }

        public SetupExitCode Code { get; }
    }
}
