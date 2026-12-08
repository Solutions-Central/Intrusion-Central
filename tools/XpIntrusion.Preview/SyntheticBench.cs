using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using XpIntrusion.Core.Events;
using XpIntrusion.Core.Model;
using XpIntrusion.Ui.Views;

namespace XpIntrusion.Preview
{
    /// <summary>
    /// How the Intrusion tab holds up with a large site: hundreds of panels, tens of thousands of points,
    /// and a steady stream of changes. Made-up data, nothing connected. Prints what it measured.
    ///
    ///   --synthetic N            panels (default 600)
    ///   --points P               points per panel, in areas of 13 (default 104)
    ///   --changes-per-second C   point, door and keypad changes, spread over the panels (default 20)
    ///   --seconds S              how long to keep changing things (default 10)
    ///   --section Workspace|Activity
    ///   --status I               the Workspace's status filter: 0 All, 1 Needs Attention, 2 Alarm ... (default 0)
    ///   --open                   open every panel and area, as an operator might
    ///   --window                 measure in a real window (off screen) instead of a bare layout
    ///   --fresh                  every change hands over a site made of all-new objects, as when a whole
    ///                            site is read from one message, not only the panel that changed
    ///   --profile                also time the pieces of taking a new site, one by one
    ///   --png file               also save what the page looks like at the end
    /// </summary>
    internal static class SyntheticBench
    {
        public static int Run(string[] args, Func<string[], string, string?> value)
        {
            int panels = int.Parse(value(args, "--synthetic") ?? "600", CultureInfo.InvariantCulture);
            int points = int.Parse(value(args, "--points") ?? "104", CultureInfo.InvariantCulture);
            int rate = int.Parse(value(args, "--changes-per-second") ?? "20", CultureInfo.InvariantCulture);
            int seconds = int.Parse(value(args, "--seconds") ?? "10", CultureInfo.InvariantCulture);
            int status = int.Parse(value(args, "--status") ?? "0", CultureInfo.InvariantCulture);
            string section = value(args, "--section") ?? XpIntrusion.Ui.ViewModels.ShellViewModel.WorkspaceSection;
            if (section == "Events") section = XpIntrusion.Ui.ViewModels.ShellViewModel.EventsSection;
            bool inWindow = args.Contains("--window");
            bool fresh = args.Contains("--fresh");
            string? png = value(args, "--png");
            var random = new Random(7);

            var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            DateTimeOffset now = DateTimeOffset.Now;
            SiteSnapshot site = Site(panels, points, now);
            var history = new List<PanelEvent>();
            long number = 1;

            // The history a client holds: up to 20,000 of the newest events, as the Event Server link keeps.
            foreach (PanelEvent e in Enumerable.Range(0, 20000).Select(i => MakeEvent(site, random, now.AddSeconds(-i * 3), 0)).Reverse())
            {
                history.Add(e with { Number = number++ });
            }

            var shell = new IntrusionShell { Clock = () => now };
            shell.ViewModel.Go(section);
            shell.ViewModel.Workspace.SelectedStatusIndex = status;
            Window? window = null;
            var area = new Rect(0, 0, 1440, 900);

            void LayOut()
            {
                if (window != null)
                {
                    shell.Dispatcher.Invoke(() => { }, DispatcherPriority.Render);
                    return;
                }

                shell.Measure(area.Size);
                shell.Arrange(area);
                shell.UpdateLayout();
            }

            if (inWindow)
            {
                window = new Window
                {
                    Content = shell, Width = 1440, Height = 900, WindowStartupLocation = WindowStartupLocation.Manual,
                    Left = -30000, Top = -30000, ShowInTaskbar = false, ShowActivated = false,
                };
                window.Show();
            }

            long memoryBefore = GC.GetTotalMemory(true);
            var watch = Stopwatch.StartNew();
            shell.ViewModel.Apply(site, now);
            shell.ViewModel.ApplyEvents(history, now);
            if (args.Contains("--open")) OpenEverything(shell, site);
            LayOut();
            double first = watch.Elapsed.TotalMilliseconds;
            long memoryAfter = GC.GetTotalMemory(true);

            Console.WriteLine(string.Format(CultureInfo.InvariantCulture,
                "Site: {0} panels, {1:N0} points, {2:N0} doors, {3:N0} keypads. Section {4}, status filter {5}{6}, {7}.",
                panels, site.Panels.Sum(p => p.Areas.Sum(a => a.Points.Count)), site.Panels.Sum(p => p.Doors?.Count ?? 0), site.Panels.Sum(p => p.Devices?.Count ?? 0),
                section, status, (args.Contains("--open") ? ", everything open" : string.Empty) + (fresh ? ", all-new site each change" : string.Empty),
                inWindow ? "in a window" : "bare layout"));
            Console.WriteLine(string.Format(CultureInfo.InvariantCulture,
                "First render: {0:0} ms. Rows {1:N0}, row visuals made {2:N0}. Activity lines {4:N0}, made {5:N0}. Memory for the page {3:N0} KB.",
                first, shell.ViewModel.Workspace.Rows.Count, Realized(shell), (memoryAfter - memoryBefore) / 1024,
                shell.ViewModel.Events.Rows.Count, Realized<XpIntrusion.Ui.ViewModels.EventRowViewModel>(shell)));

            // Most of the first render is the program's own start (code compiled on first use, the page's
            // XAML read): the same with one panel as with six hundred. A second page made the same way shows
            // what the size of the site costs on its own.
            {
                var again = new IntrusionShell { Clock = () => now };
                again.ViewModel.Go(section);
                again.ViewModel.Workspace.SelectedStatusIndex = status;
                var warm = Stopwatch.StartNew();
                again.ViewModel.Apply(site, now);
                double siteTime = warm.Elapsed.TotalMilliseconds;
                again.ViewModel.ApplyEvents(history, now);
                double historyTime = warm.Elapsed.TotalMilliseconds - siteTime;
                again.Measure(area.Size);
                again.Arrange(area);
                again.UpdateLayout();
                Console.WriteLine(string.Format(CultureInfo.InvariantCulture,
                    "The same page again, once started (bare layout): {0:0} ms, of which the site {1:0} ms, the history {2:0} ms, layout {3:0} ms.",
                    warm.Elapsed.TotalMilliseconds, siteTime, historyTime, warm.Elapsed.TotalMilliseconds - siteTime - historyTime));
            }

            if (args.Contains("--profile"))
            {
                // Where the time of taking a new site goes, screen by screen.
                var vm = shell.ViewModel;
                void Time(string what, Action action)
                {
                    // The median of many, so other work on the machine does not decide the answer.
                    var each = new List<double>();
                    for (int i = 0; i < 21; i++)
                    {
                        var w = Stopwatch.StartNew();
                        action();
                        each.Add(w.Elapsed.TotalMilliseconds);
                    }

                    each.Sort();
                    Console.WriteLine(string.Format(CultureInfo.InvariantCulture, "  {0}: {1:0.0} ms (fastest {2:0.0} ms)", what, each[each.Count / 2], each[0]));
                }

                // Where the first layout of a page goes, view by view.
                foreach (Func<FrameworkElement> make in new Func<FrameworkElement>[]
                {
                    () => new WorkspaceView { DataContext = vm.Workspace },
                    () => new EventsView { DataContext = vm.Events },
                    () => new EventsView { DataContext = new XpIntrusion.Ui.ViewModels.EventsViewModel() },
                    () => new ReportsView { DataContext = vm.Reports },
                    () => new Border(),
                })
                {
                    var w = Stopwatch.StartNew();
                    FrameworkElement view = make();
                    double made = w.Elapsed.TotalMilliseconds;
                    view.Measure(area.Size);
                    view.Arrange(area);
                    view.UpdateLayout();
                    Console.WriteLine(string.Format(CultureInfo.InvariantCulture, "  {0}: made {1:0} ms, first layout {2:0} ms", view.GetType().Name, made, w.Elapsed.TotalMilliseconds - made));
                }

                (SiteSnapshot other, _) = Change(site, random, now);
                SiteSnapshot freshSite = Fresh(site), freshOther = Fresh(other);
                Time("SiteSummary", () => SiteSummary.From(other));
                bool flip = false;
                Time("Workspace.Apply, one panel changed", () => vm.Workspace.Apply((flip = !flip) ? other : site, now));
                Time("Workspace.Apply, all-new site", () => vm.Workspace.Apply((flip = !flip) ? freshOther : freshSite, now));
                Time("WorkspaceTree.Build", () => WorkspaceTree.Build(other, null, WorkspaceStatusFilter.All));
                Time("Events.SetPanels", () => vm.Events.SetPanels(other));
                Time("Reports.SetPanels", () => vm.Reports.SetPanels(other));
                Time("Confirm.Apply", () => vm.Confirm.Apply(other));
            }

            // A steady stream of changes, as many a second as asked, each handed to the screens the way the
            // link hands them over: a new site, and the history with the new events.
            var times = new List<double>();
            var lags = new List<double>();
            var siteTimes = new List<double>();
            var eventTimes = new List<double>();
            var layoutTimes = new List<double>();
            int ticks = Math.Max(1, rate);
            var timer = new DispatcherTimer(DispatcherPriority.Normal) { Interval = TimeSpan.FromMilliseconds(1000.0 / ticks) };
            DateTime stopAt = DateTime.UtcNow.AddSeconds(seconds);
            DateTime due = DateTime.UtcNow;
            timer.Tick += (s, e) =>
            {
                lags.Add(Math.Max(0, (DateTime.UtcNow - due).TotalMilliseconds - timer.Interval.TotalMilliseconds));
                due = DateTime.UtcNow;
                if (DateTime.UtcNow > stopAt)
                {
                    timer.Stop();
                    app.Dispatcher.BeginInvoke(new Action(() => app.Shutdown()), DispatcherPriority.ApplicationIdle);
                    return;
                }

                now = now.AddMilliseconds(1000.0 / ticks);
                (site, PanelEvent? happened) = Change(site, random, now);

                // --fresh: every panel a new object, as when the whole site is read afresh from one message,
                // rather than only the panel that changed (the copying is not timed).
                if (fresh) site = Fresh(site);
                if (happened != null)
                {
                    history.Add(happened with { Number = number++ });
                    if (history.Count > 20000) history.RemoveAt(0);
                }

                var one = Stopwatch.StartNew();
                shell.ViewModel.Apply(site, now);
                double a1 = one.Elapsed.TotalMilliseconds;
                shell.ViewModel.ApplyEvents(history, now);
                double a2 = one.Elapsed.TotalMilliseconds;
                LayOut();
                times.Add(one.Elapsed.TotalMilliseconds);
                siteTimes.Add(a1);
                eventTimes.Add(a2 - a1);
                layoutTimes.Add(one.Elapsed.TotalMilliseconds - a2);
            };

            timer.Start();
            app.Run();

            times.Sort();
            lags.Sort();
            siteTimes.Sort();
            eventTimes.Sort();
            layoutTimes.Sort();
            double P(List<double> list, double q) => list.Count == 0 ? 0 : list[Math.Min(list.Count - 1, (int)(q * list.Count))];
            Console.WriteLine(string.Format(CultureInfo.InvariantCulture,
                "Updates: {0} in {1} s. Time on the screen's thread per update: median {2:0.0} ms, 95% {3:0.0} ms, worst {4:0.0} ms. Timer late by: median {5:0} ms, 95% {6:0} ms.",
                times.Count, seconds, P(times, 0.5), P(times, 0.95), times.Count == 0 ? 0 : times[times.Count - 1], P(lags, 0.5), P(lags, 0.95)));
            Console.WriteLine(string.Format(CultureInfo.InvariantCulture, "  of which (median): the site {0:0.0} ms, the history {1:0.0} ms, layout and drawing {2:0.0} ms.",
                P(siteTimes, 0.5), P(eventTimes, 0.5), P(layoutTimes, 0.5)));
            Console.WriteLine(string.Format(CultureInfo.InvariantCulture, "Rows now {0:N0}, row visuals made {1:N0}. Memory in use {2:N0} KB.",
                shell.ViewModel.Workspace.Rows.Count, Realized(shell), GC.GetTotalMemory(false) / 1024));

            if (png != null)
            {
                if (window != null) window.Content = null;
                shell.Measure(area.Size);
                shell.Arrange(area);
                shell.UpdateLayout();
                var bitmap = new System.Windows.Media.Imaging.RenderTargetBitmap(1440, 900, 96, 96, PixelFormats.Pbgra32);
                bitmap.Render(shell);
                var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
                encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bitmap));
                using (var file = System.IO.File.Create(png)) encoder.Save(file);
                Console.WriteLine("Wrote " + System.IO.Path.GetFullPath(png));
            }

            window?.Close();
            return 0;
        }

        /// <summary>Opens every panel and area, through the rows' own arrows, as an operator might.</summary>
        private static void OpenEverything(IntrusionShell shell, SiteSnapshot site)
        {
            // Every panel, area and heading marked open at once, as if each had been opened by hand
            // (opening them one by one here would measure thousands of rebuilds, which no operator does).
            var expanded = (Dictionary<string, bool>)typeof(XpIntrusion.Ui.ViewModels.WorkspaceViewModel)
                .GetField("_expanded", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(shell.ViewModel.Workspace)!;
            foreach (PanelState panel in site.Panels)
            {
                string id = panel.Id.ToString("N");
                expanded["p:" + id] = true;
                foreach (AreaState area in panel.Areas) expanded["a:" + id + ":" + area.Number] = true;
                expanded["dg:" + id] = true;
                expanded["og:" + id] = true;
                expanded["vg:" + id] = true;
            }

            // The lines kept per panel were laid out closed; they are laid out again open.
            typeof(XpIntrusion.Ui.ViewModels.WorkspaceViewModel)
                .GetMethod("ForgetLayout", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)?.Invoke(shell.ViewModel.Workspace, null);
            shell.ViewModel.Workspace.Apply(site, DateTimeOffset.Now);
        }

        /// <summary>The same site made of all-new objects, as reading it again from a message gives.</summary>
        private static SiteSnapshot Fresh(SiteSnapshot site) => site with
        {
            Panels = site.Panels.Select(p => p with
            {
                Areas = p.Areas.Select(a => a with { Points = a.Points.Select(x => x with { }).ToList() }).ToList(),
                Doors = p.Doors?.Select(x => x with { }).ToList(),
                Outputs = p.Outputs?.Select(x => x with { }).ToList(),
                Devices = p.Devices?.Select(x => x with { }).ToList(),
            }).ToList(),
        };

        /// <summary>How many rows of the Workspace list have been made into something on screen.</summary>
        private static int Realized(DependencyObject root) => Realized<XpIntrusion.Ui.ViewModels.WorkspaceRowViewModel>(root);

        /// <summary>How many lines of a list, told by what they show, have been made into something on screen.</summary>
        private static int Realized<T>(DependencyObject root)
        {
            int count = 0;
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            {
                DependencyObject child = VisualTreeHelper.GetChild(root, i);
                if (child is Button button && button.DataContext is T) count++;
                else count += Realized<T>(child);
            }

            return count;
        }

        private static readonly string[] AreaNames = { "Lobby", "Office", "Warehouse", "Server Room", "Loading Dock", "Shop Floor", "Storage", "Executive Suite" };
        private static readonly string[] PointNames = { "Front Door", "Back Door", "Motion", "Window", "Glass Break", "Smoke", "Overhead Door", "Panic", "Water", "Temperature", "Side Door", "Hall Motion", "Office Window" };

        public static SiteSnapshot Site(int panels, int points, DateTimeOffset now)
        {
            var list = new List<PanelState>(panels);
            for (int p = 1; p <= panels; p++)
            {
                var areas = new List<AreaState>();
                int areaCount = Math.Max(1, (points + 12) / 13);
                int number = 1;
                for (int a = 1; a <= areaCount; a++)
                {
                    var inArea = new List<PointState>();
                    for (int i = 0; i < 13 && number <= points; i++, number++)
                    {
                        string name = PointNames[(number - 1) % PointNames.Length];
                        inArea.Add(new PointState(number, name, PointKinds.Guess(name), PointStatus.Normal, now.AddMinutes(-number)));
                    }

                    areas.Add(new AreaState(a, AreaNames[(a - 1) % AreaNames.Length], a % 3 == 0 ? ArmState.Disarmed : ArmState.AllOn, inArea.Count, inArea, now.AddHours(-a)));
                }

                list.Add(new PanelState(new Guid(p, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0), "Site " + p.ToString("000", CultureInfo.InvariantCulture), PanelModel.B9512G, ConnectionState.Online, areas,
                    Outputs: Enumerable.Range(1, 2).Select(o => new OutputState(o, "Output " + o, false, now)).ToList(),
                    Doors: Enumerable.Range(1, 3).Select(d => new DoorState(d, "Door " + d, DoorMode.Locked, now)).ToList(),
                    Devices: Enumerable.Range(1, 3).Select(k => new PanelDevice(PanelDeviceKind.Keypad, k, "1.1.22", true, false, false, 13600)).ToList()));
            }

            return new SiteSnapshot(list, now, false);
        }

        /// <summary>One change somewhere on the site: mostly points opening and closing, sometimes an alarm, a door or a keypad.</summary>
        private static (SiteSnapshot Site, PanelEvent? Event) Change(SiteSnapshot site, Random random, DateTimeOffset now)
        {
            int p = random.Next(site.Panels.Count);
            PanelState panel = site.Panels[p];
            int roll = random.Next(100);
            PanelState changed;
            PanelEvent? happened;

            if (roll < 85 && panel.Areas.Count > 0)
            {
                int a = random.Next(panel.Areas.Count);
                AreaState area = panel.Areas[a];
                if (area.Points.Count == 0) return (site, null);
                int i = random.Next(area.Points.Count);
                PointState point = area.Points[i];
                PointStatus next = roll < 2 ? PointStatus.Alarm : point.Status == PointStatus.Normal ? PointStatus.Faulted : PointStatus.Normal;
                var points = area.Points.ToList();
                points[i] = point with { Status = next, LastChange = now };
                var areas = panel.Areas.ToList();
                areas[a] = area with { Points = points };
                changed = panel with { Areas = areas };
                happened = new PanelEvent(0, now, next == PointStatus.Alarm ? PanelEventKind.PointAlarm : next == PointStatus.Faulted ? PanelEventKind.PointFaulted : PanelEventKind.PointRestored,
                    panel.Id, panel.Name, area.Number, area.Name, point.Number, point.Name);
            }
            else if (roll < 95 && panel.Doors != null && panel.Doors.Count > 0)
            {
                var doors = panel.Doors.ToList();
                int d = random.Next(doors.Count);
                DoorMode mode = doors[d].Mode == DoorMode.Locked ? DoorMode.Unlocked : DoorMode.Locked;
                doors[d] = doors[d] with { Mode = mode, LastChange = now };
                changed = panel with { Doors = doors };
                happened = new PanelEvent(0, now, EventCatalog.OfDoor(mode), panel.Id, panel.Name, 0, string.Empty, doors[d].Number, doors[d].Name);
            }
            else
            {
                var devices = (panel.Devices ?? Array.Empty<PanelDevice>()).ToList();
                if (devices.Count == 0) return (site, null);
                int k = random.Next(devices.Count);
                bool answering = !devices[k].Answering;
                devices[k] = devices[k] with { Answering = answering, LastChange = now };
                changed = panel with { Devices = devices };
                happened = new PanelEvent(0, now, answering ? PanelEventKind.DeviceRestored : PanelEventKind.DeviceTrouble, panel.Id, panel.Name, 0, string.Empty, devices[k].Number, devices[k].Name);
            }

            var panels = site.Panels.ToList();
            panels[p] = changed;
            return (site with { Panels = panels, TakenAt = now }, happened);
        }

        private static PanelEvent MakeEvent(SiteSnapshot site, Random random, DateTimeOffset at, long number)
        {
            PanelState panel = site.Panels[random.Next(site.Panels.Count)];
            AreaState area = panel.Areas[random.Next(panel.Areas.Count)];
            PointState point = area.Points[random.Next(area.Points.Count)];
            PanelEventKind kind = random.Next(10) < 5 ? PanelEventKind.PointFaulted : PanelEventKind.PointRestored;
            return new PanelEvent(number, at, kind, panel.Id, panel.Name, area.Number, area.Name, point.Number, point.Name);
        }
    }
}
