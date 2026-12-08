using System;
using System.Linq;
using System.Windows.Threading;
using XpIntrusion.Core.Feed;
using XpIntrusion.Core.Link;
using XpIntrusion.Core.Model;
using XpIntrusion.Ui.Video;
using XpIntrusion.Ui.ViewModels;
using XpIntrusion.Ui.Views;

namespace XpIntrusion.Preview
{
    /// <summary>The Settings dialog in the preview: made-up settings and cameras for the demo site, and flags to open and fill it.</summary>
    internal static class SettingsPreview
    {
        public static void Attach(IntrusionShell shell, SiteSnapshot site)
        {
            var settings = new LocalSettings(DemoSettings.Build(site));
            shell.SetSettings(settings, () => DemoSettings.Cameras.Select(c => new CameraChoice(c.Key, c.Value)).ToList(), true);
        }

        /// <returns>False when the flags ask for something that is not there; what is there is then printed.</returns>
        public static bool Apply(string[] args, IntrusionShell shell)
        {
            int at = Array.IndexOf(args, "--settings-row");
            if (at < 0 || at + 1 >= args.Length) return true;

            var rows = shell.ViewModel.Workspace.Rows;
            int index = int.Parse(args[at + 1]);
            if (index < 0 || index >= rows.Count || !rows[index].ActionLabels.Contains(WorkspaceRowViewModel.SettingsLabel))
            {
                Console.WriteLine("Row " + index + " has no Settings entry.");
                for (int i = 0; i < rows.Count; i++) Console.WriteLine("  " + i + "  " + rows[i].Name + ": " + string.Join(", ", rows[i].ActionLabels));
                return false;
            }

            rows[index].Pick(WorkspaceRowViewModel.SettingsLabel);
            SettingsViewModel dialog = shell.ViewModel.Settings;

            int fill = Array.IndexOf(args, "--settings");
            if (fill >= 0 && fill + 1 < args.Length)
            {
                foreach (string part in args[fill + 1].Split(';').Select(p => p.Trim()).Where(p => p.Length > 0))
                {
                    string[] pair = part.Split('=');
                    switch (pair[0])
                    {
                        case "type":
                            dialog.DeviceTypeIndex = Math.Max(0, dialog.DeviceTypeNames.ToList().IndexOf(pair[1]));
                            break;
                        case "save":
                            dialog.Save.Execute(null);
                            shell.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
                            break;
                    }
                }
            }

            Console.WriteLine("Settings of " + dialog.Subject + ": " + (dialog.IsOpen ? "open" : "saved and closed") + (dialog.HasError ? ", " + dialog.Error : string.Empty)
                + (dialog.IsOpen ? " · cameras " + string.Join(", ", dialog.CameraNames)
                    + (dialog.HasDeviceType ? " · " + dialog.DeviceTypeNames[dialog.DeviceTypeIndex] : string.Empty) : string.Empty));
            if (args.Contains("--settings-list"))
            {
                foreach (var thing in dialog.Source!.Current.Things) Console.WriteLine("  kept: " + thing.Key + " " + thing.Value.Cameras.Count + " camera(s) " + thing.Value.DeviceType);
            }
            return true;
        }
    }
}
