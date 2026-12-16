using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace XpIntrusion.Setup
{
    /// <summary>
    /// Where the installer starts. It reads the command line, finds the plugin it carries, and either
    /// shows its pages or, unattended, does the work and ends with an exit code. Nothing on the
    /// computer is changed before what will be done has been worked out and, with the pages, shown.
    /// </summary>
    internal static class Program
    {
        [STAThread]
        private static int Main(string[] args)
        {
            SetupOptions? options = SetupCommandLine.Parse(args, out string problem);
            bool quiet = options == null || options.Quiet || options.ShowHelp || options.DryRun || options.RenderFolder != null;
            if (quiet) AttachToConsole();

            if (options == null)
            {
                Say(problem);
                Say(string.Empty);
                Say(SetupCommandLine.Usage);
                return (int)SetupExitCode.BadArguments;
            }

            if (options.ShowHelp)
            {
                Say(SetupCommandLine.Usage);
                return (int)SetupExitCode.Done;
            }

            try
            {
                if (options.RenderFolder != null) return PageRenderer.RenderAll(options.RenderFolder);
                return Run(options);
            }
            catch (SetupException ex)
            {
                Say(ex.Message);
                return (int)ex.Code;
            }
            catch (Exception ex)
            {
                // Nothing may end without saying why.
                string text = "The installer stopped unexpectedly: " + ex.Message;
                Say(text);
                if (!options.Quiet) MessageBox.Show(text, SetupText.Product, MessageBoxButtons.OK, MessageBoxIcon.Error);
                return (int)SetupExitCode.Failed;
            }
        }

        private static int Run(SetupOptions options)
        {
            bool trial = options.TrialFolder != null;

            // A real run that may change the computer is started again as an administrator, the proper way: Windows asks.
            // Unattended, nobody is there to answer Windows, so it ends instead.
            if (!trial && !options.DryRun && !WindowsMachine.IsAdministrator())
            {
                if (!options.Quiet) return Elevate(options);
                Say("This has to be run as an administrator: it writes under Program Files. Nothing was changed.");
                return (int)SetupExitCode.NeedsAdministrator;
            }

            using (IPayload payload = LoadPayload(options))
            {
                SetupLog log;
                ISetupMachine machine;
                WindowsMachine? windows = null;
                if (trial)
                {
                    TrialSpec? spec = TrialSpec.Parse(options.TrialMachine, out string problem);
                    if (spec == null) throw new SetupException(problem, SetupExitCode.BadArguments);
                    var made = new TrialMachine(options.TrialFolder!, spec, payload);
                    log = new SetupLog(options.LogFile, made.LogPath);
                    machine = made;
                }
                else
                {
                    log = new SetupLog(options.LogFile, WindowsMachine.UsualLog);
                    windows = new WindowsMachine(payload, log) { ManagementServer = options.ManagementServer };
                    machine = windows;
                }

                log.Write(SetupText.Product + " setup " + SetupText.PluginVersion(payload.Info.Version) + ", started with: " + SetupCommandLine.Write(options)
                    + (trial ? " (trial: nothing outside the trial folder is touched)" : string.Empty));

                int code;
                if (options.Quiet || options.DryRun)
                {
                    SetupResult result = new SetupRunner(machine, line =>
                    {
                        log.Write(line);
                        Say(line);
                    }).Run(options);
                    code = (int)result.Code;
                    Say(SetupText.Describe(result.Code) + " Log: " + log.Path);
                }
                else
                {
                    Application.EnableVisualStyles();
                    Application.SetCompatibleTextRenderingDefault(false);
                    using (var form = new SetupForm(machine, options, log.Write, log.Path))
                    {
                        Application.Run(form);
                        code = (int)form.ExitCode;
                    }
                }

                log.Write("Ended with exit code " + code + ": " + SetupText.Describe((SetupExitCode)code));
                windows?.RemoveSelfLater();
                return code;
            }
        }

        /// <summary>
        /// The plugin's files: from a folder when one was named, otherwise from inside this installer.
        /// An installer built without them still runs, and says so instead of installing.
        /// </summary>
        private static IPayload LoadPayload(SetupOptions options)
        {
            if (options.PayloadFolder != null)
            {
                string folder = Path.GetFullPath(options.PayloadFolder);
                if (!Directory.Exists(folder)) throw new SetupException("The folder " + folder + " named with /payload does not exist.", SetupExitCode.BadArguments);
                return new FolderPayload(folder, TrialMachine.InstalledVersion(folder) ?? new Version(0, 0, 0), PayloadDefaults.NeedsXProtect);
            }

            Stream? zip = Assembly.GetExecutingAssembly().GetManifestResourceStream("payload.zip");
            return zip == null ? new NoPayload() : (IPayload)new ZipPayload(zip);
        }

        private static int Elevate(SetupOptions options)
        {
            try
            {
                var start = new ProcessStartInfo(Assembly.GetExecutingAssembly().Location, SetupCommandLine.Write(options))
                {
                    UseShellExecute = true,
                    Verb = "runas",
                };
                using (Process? elevated = Process.Start(start))
                {
                    if (elevated == null) return (int)SetupExitCode.NeedsAdministrator;
                    elevated.WaitForExit();
                    return elevated.ExitCode;
                }
            }
            catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)
            {
                // The person said no when Windows asked.
                string text = "The installer needs an administrator, and none was given. Nothing was changed.";
                Say(text);
                if (!options.Quiet) MessageBox.Show(text, SetupText.Product, MessageBoxButtons.OK, MessageBoxIcon.Information);
                return (int)SetupExitCode.NeedsAdministrator;
            }
        }

        private static void Say(string line)
        {
            try
            {
                Console.WriteLine(line);
            }
            catch (IOException)
            {
                // No console to write to; the log has it.
            }
        }

        /// <summary>A windowed program has no console of its own. When started from one, it writes to that.</summary>
        private static void AttachToConsole() => AttachConsole(-1);

        [DllImport("kernel32.dll")]
        private static extern bool AttachConsole(int processId);
    }
}
