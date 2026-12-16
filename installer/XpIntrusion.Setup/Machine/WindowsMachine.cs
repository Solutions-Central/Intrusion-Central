using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Principal;
using System.ServiceProcess;
using System.Threading;
using Microsoft.Win32;

namespace XpIntrusion.Setup
{
    /// <summary>
    /// The real computer. This is the only place the installer stops a service, writes under Program
    /// Files or touches the registry. It never closes a Smart Client or a Management Client, and it
    /// never touches any other plugin's folder, except that it runs the Alarm Tools for XProtect MSI it
    /// carries, which installs that plugin (the clients have been closed by their users before).
    /// </summary>
    internal sealed class WindowsMachine : ISetupMachine
    {
        private const string Service = "MilestoneEventServerService";
        private const string ServerProcess = "VideoOS.Event.Server";
        private const string AppsKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\XpIntrusion";
        private const string SetupFile = "Intrusion-Setup.exe";
        private const string UninstallKeys = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall";
        private const string AlarmToolsName = "Alarm Tools for XProtect";
        private const string AlarmToolsResource = "AlarmTools.msi";

        private readonly IPayload _payload;
        private readonly SetupLog _log;
        private readonly string _milestone;
        private readonly string _pluginFolder;
        private readonly string _dataFolder;
        private readonly string _setupFolder;
        private readonly string _formerSetupFolder;
        private readonly string? _httpdocs;
        private IReadOnlyCollection<Guid> _keptDefinitions = new List<Guid>();

        public WindowsMachine(IPayload payload, SetupLog log)
        {
            _payload = payload;
            _log = log;

            string programFiles = Environment.GetEnvironmentVariable("ProgramW6432") ?? Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);

            // XProtect's parts and the plugin folder they share stand side by side. Where the Event Server was
            // put somewhere else than the usual place, the others are looked for beside it.
            string? server = ServerFolder();
            string usual = Path.Combine(programFiles, "Milestone");
            _milestone = server != null && !Directory.Exists(usual) ? Path.GetDirectoryName(server.TrimEnd('\\')) ?? usual : usual;
            _pluginFolder = Path.Combine(_milestone, "MIPPlugins", "XpIntrusion");
            _dataFolder = DataFolderPath;
            _setupFolder = Path.Combine(programFiles, SetupText.Product);
            _formerSetupFolder = Path.Combine(programFiles, SetupText.FormerProduct);
            _httpdocs = Httpdocs();
        }

        /// <summary>Where the Management Server is when it is not on this computer, for removing the recording rules.</summary>
        public string? ManagementServer { get; set; }

        /// <summary>Where the Event Server keeps the plugin's data: the history, the incidents, its logs and the key for the passcodes.</summary>
        public static string DataFolderPath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "XpIntrusion");

        public static string UsualLog => Path.Combine(DataFolderPath, "logs", "Setup.log");

        public PayloadInfo Payload => _payload.Info;

        public DateTime Now => DateTime.Now;

        public string LogPath => _log.Path;

        /// <summary>The installer's own folder under Program Files, to be removed once this program has ended. Null when there is none to remove.</summary>
        public string? RemoveAfterExit { get; private set; }

        public static bool IsAdministrator()
        {
            using (WindowsIdentity me = WindowsIdentity.GetCurrent())
            {
                return new WindowsPrincipal(me).IsInRole(WindowsBuiltInRole.Administrator);
            }
        }

        public MachineState Read()
        {
            var parts = new List<PartState> { ReadServer(), ReadClient(XProtectPart.ManagementClient), ReadClient(XProtectPart.SmartClient) };

            bool listed;
            using (RegistryKey machine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64))
            using (RegistryKey? key = machine.OpenSubKey(AppsKey))
            {
                listed = key != null;
            }

            // The installer's own log does not count as the plugin's data.
            bool data = Directory.Exists(_dataFolder) && Directory.GetFiles(_dataFolder, "*", SearchOption.AllDirectories)
                .Any(f => !string.Equals(Path.GetFileName(f), "Setup.log", StringComparison.OrdinalIgnoreCase));

            // The alarm definitions the plugin made are listed in its data, which may be removed before they are.
            _keptDefinitions = KeptDefinitions();

            return new MachineState(parts, AssemblyVersion(Path.Combine(_pluginFolder, "XpIntrusion.Plugin.dll")), PluginFiles.Present(_pluginFolder).Count > 0,
                listed, data, IsAdministrator(), true, _pluginFolder, _dataFolder, AlarmToolsVersion(),
                DownloadPages.Present(_httpdocs), DownloadPages.Registered(_httpdocs));
        }

        public IReadOnlyList<XProtectPart> OpenClients()
        {
            var open = new List<XProtectPart>();
            if (IsOpen("Client", Path.Combine(_milestone, "XProtect Smart Client"))) open.Add(XProtectPart.SmartClient);
            if (IsOpen("VideoOS.Administration", null)) open.Add(XProtectPart.ManagementClient);
            return open;
        }

        public void StopEventServer()
        {
            try
            {
                using (var service = new ServiceController(Service))
                {
                    if (service.Status == ServiceControllerStatus.Stopped) return;
                    if (service.Status != ServiceControllerStatus.StopPending) service.Stop();
                    service.WaitForStatus(ServiceControllerStatus.Stopped, TimeSpan.FromSeconds(90));
                }
            }
            catch (System.ServiceProcess.TimeoutException ex)
            {
                throw new SetupException("The Event Server did not stop within a minute and a half, so nothing was replaced.", SetupExitCode.Failed, ex);
            }
            catch (Exception ex) when (ex is InvalidOperationException || ex is Win32Exception)
            {
                throw new SetupException("The Event Server could not be stopped: " + Reason(ex) + " Nothing was replaced.", SetupExitCode.Failed, ex);
            }
        }

        public bool WaitForEventServerToEnd(TimeSpan most)
        {
            // The service says it has stopped a little before its process has gone and let go of its files.
            DateTime until = DateTime.Now + most;
            while (Process.GetProcessesByName(ServerProcess).Length > 0)
            {
                if (DateTime.Now >= until) return false;
                Thread.Sleep(500);
            }

            return true;
        }

        public bool StartEventServer()
        {
            try
            {
                using (var service = new ServiceController(Service))
                {
                    if (service.Status != ServiceControllerStatus.Running && service.Status != ServiceControllerStatus.StartPending) service.Start();
                    service.WaitForStatus(ServiceControllerStatus.Running, TimeSpan.FromSeconds(120));
                    return true;
                }
            }
            catch (Exception ex) when (ex is System.ServiceProcess.TimeoutException || ex is InvalidOperationException || ex is Win32Exception)
            {
                _log.Write("Starting the Event Server: " + Reason(ex));
                return false;
            }
        }

        public string? FileInUse() => PluginFiles.InUse(_pluginFolder);

        public InstallOutcome InstallFiles() =>
            PluginFiles.Install(_payload, _pluginFolder, Path.Combine(Path.GetTempPath(), "Intrusion-Setup-" + Guid.NewGuid().ToString("N")));

        public void RemoveFiles() => PluginFiles.Remove(_pluginFolder);

        public void RemoveData()
        {
            // The installer's log is in there too. It is carried on elsewhere first.
            _log.MoveToTemp();
            try
            {
                if (Directory.Exists(_dataFolder)) Directory.Delete(_dataFolder, true);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                throw new SetupException("Its data could not all be removed: " + ex.Message + " What is left is in " + _dataFolder + ".", SetupExitCode.Failed, ex);
            }
        }

        /// <summary>The version of Alarm Tools for XProtect in Windows' list of installed apps; null when it is not there.</summary>
        private static Version? AlarmToolsVersion()
        {
            try
            {
                using (RegistryKey machine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64))
                using (RegistryKey? apps = machine.OpenSubKey(UninstallKeys))
                {
                    foreach (string name in apps?.GetSubKeyNames() ?? new string[0])
                    {
                        using (RegistryKey? app = apps!.OpenSubKey(name))
                        {
                            if (!string.Equals(app?.GetValue("DisplayName") as string, AlarmToolsName, StringComparison.OrdinalIgnoreCase)) continue;
                            if (Version.TryParse(app!.GetValue("DisplayVersion") as string, out Version? version)) return version;
                        }
                    }
                }
            }
            catch (Exception ex) when (ex is System.Security.SecurityException || ex is UnauthorizedAccessException || ex is IOException)
            {
            }

            return null;
        }

        public string? InstallAlarmTools()
        {
            string folder = Path.Combine(Path.GetTempPath(), "Intrusion-Setup-" + Guid.NewGuid().ToString("N"));
            try
            {
                using (Stream? carried = Assembly.GetExecutingAssembly().GetManifestResourceStream(AlarmToolsResource))
                {
                    if (carried == null) return "This installer does not carry Alarm Tools for XProtect.";
                    Directory.CreateDirectory(folder);
                    string file = Path.Combine(folder, "AlarmToolsForXProtect.msi");
                    using (FileStream copy = File.Create(file)) carried.CopyTo(copy);

                    string log = Path.Combine(Path.GetDirectoryName(_log.Path) ?? folder, "AlarmTools-Setup.log");
                    var start = new ProcessStartInfo("msiexec.exe", "/i \"" + file + "\" /qn /norestart /l*v \"" + log + "\"") { UseShellExecute = false, CreateNoWindow = true };
                    using (Process? msiexec = Process.Start(start))
                    {
                        if (msiexec == null) return "Alarm Tools for XProtect could not be installed: Windows Installer did not start.";
                        if (!msiexec.WaitForExit((int)TimeSpan.FromMinutes(10).TotalMilliseconds))
                        {
                            return "Alarm Tools for XProtect was still being installed after ten minutes. Windows Installer's log: " + log;
                        }

                        _log.Write("Alarm Tools for XProtect: Windows Installer ended with " + msiexec.ExitCode + ". Its log: " + log);

                        // 3010 and 1641: installed, Windows wants a restart (which this installer never does).
                        if (msiexec.ExitCode == 0 || msiexec.ExitCode == 3010 || msiexec.ExitCode == 1641) return null;
                        return "Alarm Tools for XProtect could not be installed (Windows Installer error " + msiexec.ExitCode + "). Its log: " + log;
                    }
                }
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is Win32Exception || ex is InvalidOperationException)
            {
                _log.Write("Alarm Tools for XProtect: " + Reason(ex));
                return "Alarm Tools for XProtect could not be installed: " + Reason(ex);
            }
            finally
            {
                try { if (Directory.Exists(folder)) Directory.Delete(folder, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            }
        }

        public void ListInApps()
        {
            // A copy of this installer is kept where only administrators can write, so that removing the
            // plugin from Windows' list of apps runs something nobody else could have replaced.
            string me = Assembly.GetExecutingAssembly().Location;
            string kept = Path.Combine(_setupFolder, SetupFile);
            if (!string.Equals(Path.GetFullPath(me), kept, StringComparison.OrdinalIgnoreCase))
            {
                Directory.CreateDirectory(_setupFolder);
                File.Copy(me, kept, true);
            }

            long kilobytes = PluginFiles.Present(_pluginFolder).Sum(f => new FileInfo(Path.Combine(_pluginFolder, f.Replace('/', '\\'))).Length) / 1024;
            using (RegistryKey machine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64))
            using (RegistryKey key = machine.CreateSubKey(AppsKey))
            {
                key.SetValue("DisplayName", SetupText.Product);
                key.SetValue("Publisher", SetupText.Publisher);
                key.SetValue("DisplayVersion", SetupText.Release(_payload.Info));
                key.SetValue("DisplayIcon", kept);
                key.SetValue("InstallLocation", _pluginFolder);
                key.SetValue("UninstallString", "\"" + kept + "\" /uninstall");
                key.SetValue("QuietUninstallString", "\"" + kept + "\" /uninstall /quiet /restart-event-server");
                key.SetValue("EstimatedSize", (int)Math.Max(1, kilobytes), RegistryValueKind.DWord);
                key.SetValue("NoModify", 1, RegistryValueKind.DWord);
                key.SetValue("NoRepair", 1, RegistryValueKind.DWord);
            }

            RemoveFormerSetupFolder();
        }

        public void UnlistFromApps()
        {
            using (RegistryKey machine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64))
            {
                machine.DeleteSubKeyTree(AppsKey, false);
            }

            RemoveFormerSetupFolder();
            if (!Directory.Exists(_setupFolder)) return;

            // A program cannot remove itself while it runs. When this is the kept copy, its folder goes once it has ended.
            string me = Path.GetFullPath(Assembly.GetExecutingAssembly().Location);
            if (me.StartsWith(_setupFolder.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase))
            {
                RemoveAfterExit = _setupFolder;
                return;
            }

            try
            {
                Directory.Delete(_setupFolder, true);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                _log.Write("The installer's own folder could not be removed: " + ex.Message);
            }
        }

        /// <summary>
        /// The folder the installer was kept in before the product was renamed (Program Files\Intrusion Central): its
        /// copy of the installer goes, and the folder too once nothing else is in it.
        /// </summary>
        private void RemoveFormerSetupFolder()
        {
            if (!Directory.Exists(_formerSetupFolder)) return;
            string me = Path.GetFullPath(Assembly.GetExecutingAssembly().Location);
            if (me.StartsWith(_formerSetupFolder.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase)) return;
            try
            {
                string kept = Path.Combine(_formerSetupFolder, SetupFile);
                if (File.Exists(kept)) File.Delete(kept);
                if (!Directory.EnumerateFileSystemEntries(_formerSetupFolder).Any()) Directory.Delete(_formerSetupFolder);
                _log.Write("Removed the installer kept under the former name, in " + _formerSetupFolder + ".");
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                _log.Write("The installer's folder from before the rename could not be removed: " + ex.Message);
            }
        }

        public string? PublishOnDownloadPages()
        {
            if (_httpdocs == null) return "The Management Server's download pages are not on this computer.";
            return DownloadPages.Publish(_httpdocs, Assembly.GetExecutingAssembly().Location, SetupText.Release(_payload.Info), _log.Write);
        }

        public string? RemoveFromDownloadPages() =>
            _httpdocs == null ? "The Management Server's download pages are not on this computer." : DownloadPages.Remove(_httpdocs, _log.Write);

        public string? UninstallAlarmTools()
        {
            string? product = AlarmToolsProduct();
            if (product == null) return null;
            string log = Path.Combine(Path.GetDirectoryName(_log.Path) ?? Path.GetTempPath(), "AlarmTools-Remove.log");
            try
            {
                var start = new ProcessStartInfo("msiexec.exe", "/x " + product + " /qn /norestart /l*v \"" + log + "\"") { UseShellExecute = false, CreateNoWindow = true };
                using (Process? msiexec = Process.Start(start))
                {
                    if (msiexec == null) return "Alarm Tools for XProtect could not be removed: Windows Installer did not start.";
                    if (!msiexec.WaitForExit((int)TimeSpan.FromMinutes(10).TotalMilliseconds)) return "Alarm Tools for XProtect was still being removed after ten minutes. Windows Installer's log: " + log;
                    _log.Write("Alarm Tools for XProtect: Windows Installer ended with " + msiexec.ExitCode + " removing it. Its log: " + log);

                    // 1605: it is not installed (any more).
                    if (msiexec.ExitCode == 0 || msiexec.ExitCode == 3010 || msiexec.ExitCode == 1641 || msiexec.ExitCode == 1605) return null;
                    return "Alarm Tools for XProtect could not be removed (Windows Installer error " + msiexec.ExitCode + "). Remove it from Windows' installed apps. Its log: " + log;
                }
            }
            catch (Exception ex) when (ex is Win32Exception || ex is InvalidOperationException)
            {
                return "Alarm Tools for XProtect could not be removed: " + Reason(ex);
            }
        }

        public CleanupOutcome RemovePanels() => Cleanup(false)?.RemovePanels() ?? NoServer();

        public CleanupOutcome RemoveSettings() => Cleanup(false)?.RemoveSettings(_keptDefinitions) ?? NoServer();

        public CleanupOutcome FindInXProtect(bool panels, bool settings)
        {
            XProtectCleanup? look = Cleanup(true);
            if (look == null) return NoServer();
            var found = new List<string>();
            var problems = new List<string>();
            foreach (CleanupOutcome? outcome in new[] { panels ? look.RemovePanels() : null, settings ? look.RemoveSettings(_keptDefinitions) : null })
            {
                if (outcome == null) continue;
                found.AddRange(outcome.Done);
                if (outcome.Problem != null) problems.Add(outcome.Problem);
            }

            return new CleanupOutcome(found, problems.Count == 0 ? null : string.Join(" ", problems));
        }

        /// <param name="look">Only find what would be removed.</param>
        private XProtectCleanup? Cleanup(bool look)
        {
            string? server = ServerFolder();
            return server == null ? null : new XProtectCleanup(server, ManagementServer, _log.Write) { LookOnly = look };
        }

        private static CleanupOutcome NoServer() => new CleanupOutcome(new List<string>(), "There is no Event Server on this computer to remove it through.");

        /// <summary>The ids of the alarm definitions the plugin listed as its own; none when it has no list.</summary>
        private IReadOnlyCollection<Guid> KeptDefinitions()
        {
            var ids = new List<Guid>();
            try
            {
                string file = Path.Combine(_dataFolder, "alarm-definitions.txt");
                if (!File.Exists(file)) return ids;
                foreach (string line in File.ReadAllLines(file))
                {
                    // "<panel> <category> <definition id>", and comment lines starting with #.
                    string[] words = line.Trim().Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
                    if (words.Length >= 3 && !words[0].StartsWith("#", StringComparison.Ordinal) && Guid.TryParse(words[2], out Guid id)) ids.Add(id);
                }
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                _log.Write("The plugin's list of its alarm definitions could not be read: " + ex.Message);
            }

            return ids;
        }

        /// <summary>Windows Installer's product code of Alarm Tools for XProtect, from its entry among the installed apps. Null when it is not there.</summary>
        private static string? AlarmToolsProduct()
        {
            try
            {
                using (RegistryKey machine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64))
                using (RegistryKey? apps = machine.OpenSubKey(UninstallKeys))
                {
                    foreach (string name in apps?.GetSubKeyNames() ?? new string[0])
                    {
                        using (RegistryKey? app = apps!.OpenSubKey(name))
                        {
                            if (!string.Equals(app?.GetValue("DisplayName") as string, AlarmToolsName, StringComparison.OrdinalIgnoreCase)) continue;
                            if (Guid.TryParse(name, out Guid code)) return code.ToString("B").ToUpperInvariant();
                        }
                    }
                }
            }
            catch (Exception ex) when (ex is System.Security.SecurityException || ex is UnauthorizedAccessException || ex is IOException)
            {
            }

            return null;
        }

        /// <summary>The Management Server's download pages (its Download Manager's IIS\Httpdocs), when the Management Server is on this computer.</summary>
        private static string? Httpdocs()
        {
            string? server = ServiceFolder("Milestone XProtect Management Server");
            return server == null ? null : Path.Combine(server, "IIS", "Httpdocs");
        }

        public PluginLoad PluginLoadedSince(DateTime since)
        {
            try
            {
                string log = Path.Combine(_dataFolder, "logs", "EventServer.log");
                if (!File.Exists(log)) return PluginLoad.NotSeen;

                // The Event Server has it open for writing, so it is read without asking for it to itself.
                using (var stream = new FileStream(log, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                {
                    if (stream.Length > 65536) stream.Seek(-65536, SeekOrigin.End);
                    using (var reader = new StreamReader(stream))
                    {
                        return PluginLogCheck.Since(reader.ReadToEnd().Split('\n').Select(l => l.TrimEnd('\r')), since);
                    }
                }
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                return PluginLoad.NotSeen;
            }
        }

        public void Pause(TimeSpan time) => Thread.Sleep(time);

        /// <summary>Removes the installer's own folder a few seconds from now, by which time this program has ended.</summary>
        public void RemoveSelfLater()
        {
            if (RemoveAfterExit == null) return;
            try
            {
                Process.Start(new ProcessStartInfo("cmd.exe", "/c ping -n 4 127.0.0.1 >nul & rmdir /s /q \"" + RemoveAfterExit + "\"")
                {
                    CreateNoWindow = true,
                    UseShellExecute = false,
                    WorkingDirectory = Path.GetTempPath(),
                });
            }
            catch (Exception ex) when (ex is Win32Exception || ex is InvalidOperationException)
            {
                _log.Write("The installer's own folder is left behind: " + ex.Message);
            }
        }

        private PartState ReadServer()
        {
            try
            {
                using (var service = new ServiceController(Service))
                {
                    ServiceControllerStatus status = service.Status;
                    string? folder = ServerFolder();
                    bool running = status != ServiceControllerStatus.Stopped;
                    return new PartState(XProtectPart.EventServer, true, folder == null ? null : XProtectVersion(folder, "VideoOS.Event.Server.exe"), running);
                }
            }
            catch (InvalidOperationException)
            {
                // No such service: there is no Event Server on this computer.
                return new PartState(XProtectPart.EventServer, false, null, false);
            }
        }

        private PartState ReadClient(XProtectPart part)
        {
            bool smart = part == XProtectPart.SmartClient;
            string folder = Path.Combine(_milestone, smart ? "XProtect Smart Client" : "XProtect Management Client");
            string program = smart ? "Client.exe" : "VideoOS.Administration.exe";
            if (!File.Exists(Path.Combine(folder, program))) return new PartState(part, false, null, false);
            return new PartState(part, true, XProtectVersion(folder, program), OpenClients().Contains(part));
        }

        /// <summary>The folder the Event Server's service runs from, read from where Windows keeps it. Null when there is no such service.</summary>
        private static string? ServerFolder() => ServiceFolder(Service);

        /// <summary>The folder a service runs from, read from where Windows keeps it. Null when there is no such service.</summary>
        private static string? ServiceFolder(string service)
        {
            try
            {
                using (RegistryKey machine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64))
                using (RegistryKey? key = machine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\" + service))
                {
                    string? image = key?.GetValue("ImagePath") as string;
                    if (string.IsNullOrWhiteSpace(image)) return null;

                    // In quotes when it has spaces, and sometimes followed by what it is started with.
                    string path = image!.Trim();
                    path = path.StartsWith("\"", StringComparison.Ordinal) ? path.Substring(1, Math.Max(0, path.IndexOf('"', 1) - 1)) : path;
                    int exe = path.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
                    if (exe > 0) path = path.Substring(0, exe + 4);
                    return Path.GetDirectoryName(Environment.ExpandEnvironmentVariables(path));
                }
            }
            catch (Exception ex) when (ex is System.Security.SecurityException || ex is UnauthorizedAccessException || ex is ArgumentException || ex is IOException)
            {
                return null;
            }
        }

        /// <summary>Which XProtect a part is, from the platform file every part carries, or else from its own program. Null when neither says.</summary>
        private static Version? XProtectVersion(string folder, string program)
        {
            foreach (string name in new[] { "VideoOS.Platform.dll", program })
            {
                try
                {
                    string file = Path.Combine(folder, name);
                    if (!File.Exists(file)) continue;
                    FileVersionInfo info = FileVersionInfo.GetVersionInfo(file);
                    if (info.FileMajorPart > 0) return new Version(info.FileMajorPart, info.FileMinorPart);
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
                {
                    // Try the other file.
                }
            }

            return null;
        }

        private static Version? AssemblyVersion(string file)
        {
            try
            {
                return File.Exists(file) ? AssemblyName.GetAssemblyName(file).Version : null;
            }
            catch (Exception ex) when (ex is IOException || ex is BadImageFormatException || ex is UnauthorizedAccessException || ex is System.Security.SecurityException)
            {
                return null;
            }
        }

        /// <param name="folder">Only count a program of that name that runs from this folder. Null to count any.</param>
        private static bool IsOpen(string processName, string? folder)
        {
            foreach (Process process in Process.GetProcessesByName(processName))
            {
                using (process)
                {
                    if (folder == null) return true;
                    try
                    {
                        string? file = process.MainModule?.FileName;
                        if (file == null || file.StartsWith(folder.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase)) return true;
                    }
                    catch (Exception ex) when (ex is Win32Exception || ex is InvalidOperationException || ex is NotSupportedException)
                    {
                        // It cannot be told where it runs from. Taking it for the Smart Client is the careful reading.
                        return true;
                    }
                }
            }

            return false;
        }

        private static string Reason(Exception ex) => ex.InnerException?.Message ?? ex.Message;
    }
}
