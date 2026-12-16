using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Windows.Forms;

namespace XpIntrusion.Setup
{
    /// <summary>
    /// Draws each of the installer's pages to an image, for checking how they look without running
    /// anything. Every page is shown for a made-up computer; nothing on this one is read or changed.
    /// </summary>
    internal static class PageRenderer
    {
        public static int RenderAll(string folder)
        {
            Directory.CreateDirectory(folder);
            var payload = new PayloadInfo(true, new Version(1, 0, 0), new Version(26, 1), 6, new Version(1, 2, 0));
            Version r1 = new Version(26, 1);

            // A server with an older plugin on it, its Event Server running.
            MachineState server = State(new Version(0, 1, 0), dataPresent: true,
                new PartState(XProtectPart.EventServer, true, r1, true), new PartState(XProtectPart.ManagementClient, true, r1, false), new PartState(XProtectPart.SmartClient, false, null, false));
            Render(folder, "installer-upgrade.png", new StaticMachine(server, payload), new SetupOptions(), null);
            Render(folder, "installer-upgrade-allowed.png", new StaticMachine(server, payload), new SetupOptions { RestartEventServer = true }, null);

            // An operator's PC with an old Smart Client.
            MachineState old = State(null, dataPresent: false,
                new PartState(XProtectPart.EventServer, false, null, false), new PartState(XProtectPart.ManagementClient, false, null, false), new PartState(XProtectPart.SmartClient, true, new Version(24, 2), true));
            Render(folder, "installer-too-old.png", new StaticMachine(old, payload), new SetupOptions(), null);

            Render(folder, "installer-remove.png", new StaticMachine(server, payload), new SetupOptions { Mode = SetupMode.Uninstall, RestartEventServer = true, RemoveData = true }, null);

            // The Management Server's computer, with the Event Server, the download pages and Alarm Tools on it.
            MachineState main = State(new Version(0, 9, 0), dataPresent: true,
                new PartState(XProtectPart.EventServer, true, r1, true), new PartState(XProtectPart.ManagementClient, true, r1, false), new PartState(XProtectPart.SmartClient, false, null, false),
                alarmTools: new Version(1, 2, 0), downloadPages: true);
            Render(folder, "installer-main-install.png", new StaticMachine(main, payload), new SetupOptions { RestartEventServer = true }, null);
            Render(folder, "installer-main-remove.png", new StaticMachine(main, payload), new SetupOptions { Mode = SetupMode.Uninstall, RestartEventServer = true }, null);
            Render(folder, "installer-main-remove-all.png", new StaticMachine(main, payload),
                new SetupOptions { Mode = SetupMode.Uninstall, RestartEventServer = true, RemoveSettings = true, RemovePanels = true, RemoveAlarmTools = true }, null);

            Render(folder, "installer-working.png", new StaticMachine(server, payload), new SetupOptions { RestartEventServer = true }, form =>
                form.ShowWorking("Installing", new[] { "Stopping the Event Server.", "Replacing the plugin's files.", "Installing Alarm Tools for XProtect 1.0.0." }));

            Render(folder, "installer-done.png", new StaticMachine(server, payload), new SetupOptions { RestartEventServer = true }, form =>
                form.ShowDone(new SetupResult(SetupExitCode.Done, SetupAction.Upgrade, true, new[]
                {
                    "Stopping the Event Server.",
                    "Replacing the plugin's files.",
                    "Installing Alarm Tools for XProtect 1.0.0.",
                    "Starting the Event Server.",
                    "The Event Server is running again and has loaded the plugin.",
                    "In the Management Client, add each panel under Access Control: Create access control system integration, Intrusion Panels.",
                })));
            return 0;
        }

        private static MachineState State(Version? installed, bool dataPresent, params PartState[] parts) => State(installed, dataPresent, parts, null, false);

        private static MachineState State(Version? installed, bool dataPresent, PartState es, PartState mc, PartState sc, Version? alarmTools, bool downloadPages) =>
            State(installed, dataPresent, new[] { es, mc, sc }, alarmTools, downloadPages);

        private static MachineState State(Version? installed, bool dataPresent, PartState[] parts, Version? alarmTools, bool downloadPages) =>
            new MachineState(parts, installed, installed != null, installed != null, dataPresent, true, true,
                @"C:\Program Files\Milestone\MIPPlugins\XpIntrusion", @"C:\ProgramData\XpIntrusion", alarmTools, downloadPages, downloadPages && installed != null);

        private static void Render(string folder, string name, ISetupMachine machine, SetupOptions options, Action<SetupForm>? page)
        {
            using (var form = new SetupForm(machine, options, null, @"C:\ProgramData\XpIntrusion\logs\Setup.log"))
            {
                form.StartPosition = FormStartPosition.Manual;
                form.Location = new Point(-6000, -6000);
                form.ShowInTaskbar = false;
                form.Show();
                page?.Invoke(form);

                // The whole page, not only what the window shows before scrolling.
                form.ClientSize = new Size(form.ClientSize.Width, 1500);
                Application.DoEvents();
                using (var bitmap = new Bitmap(form.Width, form.Height))
                {
                    form.DrawToBitmap(bitmap, new Rectangle(0, 0, form.Width, form.Height));
                    bitmap.Save(Path.Combine(folder, name), ImageFormat.Png);
                }

                // And the page's content on its own, however long it is.
                if (form.PageContent is Control content && content.Height > 0)
                {
                    using (var bitmap = new Bitmap(content.Width, content.Height))
                    {
                        content.DrawToBitmap(bitmap, new Rectangle(0, 0, content.Width, content.Height));
                        bitmap.Save(Path.Combine(folder, Path.GetFileNameWithoutExtension(name) + "-content.png"), ImageFormat.Png);
                    }
                }

                form.Hide();
            }

            Console.WriteLine("Wrote " + Path.Combine(folder, name));
        }

        /// <summary>A computer that is only ever looked at.</summary>
        private sealed class StaticMachine : ISetupMachine
        {
            private readonly MachineState _state;

            public StaticMachine(MachineState state, PayloadInfo payload)
            {
                _state = state;
                Payload = payload;
            }

            public PayloadInfo Payload { get; }

            public DateTime Now => DateTime.Now;

            public string LogPath => string.Empty;

            public MachineState Read() => _state;

            public IReadOnlyList<XProtectPart> OpenClients() => new List<XProtectPart>();

            public void StopEventServer() => throw new InvalidOperationException();

            public bool WaitForEventServerToEnd(TimeSpan most) => throw new InvalidOperationException();

            public bool StartEventServer() => throw new InvalidOperationException();

            public string? FileInUse() => throw new InvalidOperationException();

            public InstallOutcome InstallFiles() => throw new InvalidOperationException();

            public void RemoveFiles() => throw new InvalidOperationException();

            public void RemoveData() => throw new InvalidOperationException();

            public void ListInApps() => throw new InvalidOperationException();

            public string? InstallAlarmTools() => throw new InvalidOperationException();

            public void UnlistFromApps() => throw new InvalidOperationException();

            public string? PublishOnDownloadPages() => throw new InvalidOperationException();

            public string? RemoveFromDownloadPages() => throw new InvalidOperationException();

            public string? UninstallAlarmTools() => throw new InvalidOperationException();

            public CleanupOutcome RemovePanels() => throw new InvalidOperationException();

            public CleanupOutcome RemoveSettings() => throw new InvalidOperationException();

            public CleanupOutcome FindInXProtect(bool panels, bool settings) => throw new InvalidOperationException();

            public PluginLoad PluginLoadedSince(DateTime since) => PluginLoad.NotSeen;

            public void Pause(TimeSpan time)
            {
            }
        }
    }
}
