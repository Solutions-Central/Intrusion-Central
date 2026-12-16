using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;

namespace XpIntrusion.Setup
{
    /// <summary>
    /// A made-up computer under one folder, for trying the installer out. Everything it would do to the
    /// real computer it does to files under that folder instead: the plugin's folder, the data folder,
    /// the list of installed apps and the Event Server's log. XProtect, its services and the registry are
    /// never touched. What XProtect parts there are, and whether they run, comes from a <see cref="TrialSpec"/>.
    /// </summary>
    public sealed class TrialMachine : ISetupMachine
    {
        private readonly string _root;
        private readonly IPayload _payload;
        private readonly TrialSpec _spec;
        private readonly Action<TimeSpan> _pause;
        private readonly HashSet<XProtectPart> _open;
        private readonly Dictionary<XProtectPart, int> _polls = new Dictionary<XProtectPart, int>();
        private bool _serverRunning;
        private DateTime _now;

        /// <param name="pause">How a wait is done. Left out, a trial waits a fifth of the time a real run would.</param>
        public TrialMachine(string root, TrialSpec spec, IPayload payload, Action<TimeSpan>? pause = null)
        {
            _root = Path.GetFullPath(root ?? throw new ArgumentNullException(nameof(root)));
            _spec = spec ?? throw new ArgumentNullException(nameof(spec));
            _payload = payload ?? throw new ArgumentNullException(nameof(payload));
            _pause = pause ?? (t => System.Threading.Thread.Sleep(TimeSpan.FromMilliseconds(t.TotalMilliseconds / 5)));
            _open = new HashSet<XProtectPart>(spec.Parts.Where(p => p.Present && p.Running && p.Part != XProtectPart.EventServer).Select(p => p.Part));
            _serverRunning = spec.Parts.Any(p => p.Part == XProtectPart.EventServer && p.Present && p.Running);
            _now = DateTime.Now;
            Directory.CreateDirectory(_root);
            if (spec.ManagementServer && !DownloadPages.Present(Httpdocs)) SampleDownloadPages.Write(Httpdocs);
        }

        /// <summary>Stands for the Management Server's download pages (its IIS\Httpdocs).</summary>
        public string Httpdocs => Path.Combine(_root, "httpdocs");

        /// <summary>Stands for this installer's own file, which the download pages offer.</summary>
        public string InstallerFile => Path.Combine(_root, "IntrusionCentral-Setup.exe");

        /// <summary>What was removed from XProtect's configuration, one line each.</summary>
        public string XProtectRemovals => Path.Combine(_root, "xprotect-removed.txt");

        public string PluginFolder => Path.Combine(_root, "Milestone", "MIPPlugins", "XpIntrusion");

        public string DataFolder => Path.Combine(_root, "ProgramData", "XpIntrusion");

        /// <summary>Stands for the plugin's entry in Windows' list of installed apps.</summary>
        public string AppsEntry => Path.Combine(_root, "installed-apps", "XpIntrusion.txt");

        public string EventServerLog => Path.Combine(DataFolder, "logs", "EventServer.log");

        /// <summary>Stands for Alarm Tools for XProtect's entry in Windows' list of installed apps: its version.</summary>
        public string AlarmToolsEntry => Path.Combine(_root, "installed-apps", "AlarmTools.txt");

        public bool EventServerRunning => _serverRunning;

        public PayloadInfo Payload => _payload.Info;

        public DateTime Now => _now;

        public string LogPath => Path.Combine(_root, "Setup.log");

        public MachineState Read()
        {
            var parts = _spec.Parts.Select(p => new PartState(p.Part, p.Present, p.Version,
                p.Part == XProtectPart.EventServer ? _serverRunning : _open.Contains(p.Part))).ToList();
            bool data = Directory.Exists(DataFolder) && Directory.GetFiles(DataFolder, "*", SearchOption.AllDirectories).Length > 0;
            Version? alarmTools = File.Exists(AlarmToolsEntry) && Version.TryParse(File.ReadAllText(AlarmToolsEntry).Trim(), out Version? found) ? found : null;
            return new MachineState(parts, InstalledVersion(PluginFolder), PluginFiles.Present(PluginFolder).Count > 0, File.Exists(AppsEntry), data,
                isAdministrator: false, administratorNeeded: false, PluginFolder, DataFolder, alarmTools,
                DownloadPages.Present(Httpdocs), DownloadPages.Registered(Httpdocs));
        }

        /// <summary>A client that is merely "open" is closed by its user after it has been looked at twice; one that "stays-open" never is.</summary>
        public IReadOnlyList<XProtectPart> OpenClients()
        {
            foreach (XProtectPart part in _open.ToList())
            {
                _polls[part] = (_polls.TryGetValue(part, out int n) ? n : 0) + 1;
                if (_polls[part] > 2 && !_spec.StaysOpen.Contains(part)) _open.Remove(part);
            }

            return _open.ToList();
        }

        public void StopEventServer() => _serverRunning = false;

        public bool WaitForEventServerToEnd(TimeSpan most) => true;

        public bool StartEventServer()
        {
            _serverRunning = true;

            // What the plugin writes when the Event Server has taken it in, so the check afterwards has something to find.
            if (PluginFiles.Present(PluginFolder).Count > 0)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(EventServerLog)!);
                File.AppendAllText(EventServerLog, _now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)
                    + " INFO  IntrusionEventServerPlugin: Started with 0 panel(s)." + Environment.NewLine);
            }

            return true;
        }

        public string? FileInUse() => PluginFiles.InUse(PluginFolder);

        public InstallOutcome InstallFiles() => PluginFiles.Install(_payload, PluginFolder, Path.Combine(_root, "work-" + Guid.NewGuid().ToString("N")));

        public void RemoveFiles() => PluginFiles.Remove(PluginFolder);

        public void RemoveData()
        {
            if (Directory.Exists(DataFolder)) Directory.Delete(DataFolder, true);
        }

        public void ListInApps()
        {
            Directory.CreateDirectory(Path.GetDirectoryName(AppsEntry)!);
            File.WriteAllText(AppsEntry, SetupText.Product + " " + SetupText.PluginVersion(_payload.Info.Version) + Environment.NewLine);
        }

        /// <summary>Like its MSI on a real computer: restarts an Event Server that is running, and "installs" by writing the entry.</summary>
        public string? InstallAlarmTools()
        {
            if (_payload.Info.AlarmTools == null) return "This installer does not carry Alarm Tools for XProtect.";
            Directory.CreateDirectory(Path.GetDirectoryName(AlarmToolsEntry)!);
            File.WriteAllText(AlarmToolsEntry, _payload.Info.AlarmTools.ToString(3));
            if (_spec.Parts.Any(p => p.Part == XProtectPart.EventServer && p.Present)) _serverRunning = true;
            return null;
        }

        public void UnlistFromApps()
        {
            if (File.Exists(AppsEntry)) File.Delete(AppsEntry);
        }

        public string? PublishOnDownloadPages()
        {
            if (!File.Exists(InstallerFile)) File.WriteAllText(InstallerFile, SetupText.Product + " " + SetupText.PluginVersion(_payload.Info.Version));
            return DownloadPages.Publish(Httpdocs, InstallerFile, SetupText.PluginVersion(_payload.Info.Version));
        }

        public string? RemoveFromDownloadPages() => DownloadPages.Remove(Httpdocs);

        /// <summary>Like its MSI: takes the entry away, and starts an Event Server on the computer.</summary>
        public string? UninstallAlarmTools()
        {
            if (File.Exists(AlarmToolsEntry)) File.Delete(AlarmToolsEntry);
            if (_spec.Parts.Any(p => p.Part == XProtectPart.EventServer && p.Present)) _serverRunning = true;
            return null;
        }

        public CleanupOutcome FindInXProtect(bool panels, bool settings) =>
            new CleanupOutcome(new[] { panels ? "Would remove the panels." : null, settings ? "Would remove the alarm definitions and recording rules." : null }.OfType<string>().ToList(), null);

        public CleanupOutcome RemovePanels() => Removed("panels", _serverRunning, "Removed the panels' Access Control integrations.");

        public CleanupOutcome RemoveSettings() => Removed("settings", _serverRunning, "Removed the plugin's alarm definitions and recording rules.");

        private CleanupOutcome Removed(string what, bool possible, string said)
        {
            if (!possible) return new CleanupOutcome(Array.Empty<string>(), "The Event Server was not running, so the " + what + " were not removed.");
            File.AppendAllText(XProtectRemovals, what + Environment.NewLine);
            return new CleanupOutcome(new[] { said }, null);
        }

        public PluginLoad PluginLoadedSince(DateTime since) =>
            File.Exists(EventServerLog) ? PluginLogCheck.Since(File.ReadAllLines(EventServerLog), since) : PluginLoad.NotSeen;

        public void Pause(TimeSpan time)
        {
            _pause(time);
            _now += time;
        }

        /// <summary>The version of the plugin in a folder, from its main file. Null when it is not there or cannot be read.</summary>
        public static Version? InstalledVersion(string folder)
        {
            try
            {
                string file = Path.Combine(folder, "XpIntrusion.Plugin.dll");
                return File.Exists(file) ? AssemblyName.GetAssemblyName(file).Version : null;
            }
            catch (Exception ex) when (ex is IOException || ex is BadImageFormatException || ex is UnauthorizedAccessException)
            {
                return null;
            }
        }
    }

    /// <summary>What the installer assumes about the plugin it carries when nothing else says.</summary>
    public static class PayloadDefaults
    {
        /// <summary>The plugin is built against the XProtect 2026 R1 platform and does not load in anything older.</summary>
        public static Version NeedsXProtect { get; } = new Version(26, 1);
    }
}
