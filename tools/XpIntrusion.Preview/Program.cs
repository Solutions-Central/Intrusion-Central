using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using XpIntrusion.Core.Feed;
using XpIntrusion.Drivers.Bosch;
using XpIntrusion.Ui.Views;

namespace XpIntrusion.Preview
{
    /// <summary>
    /// Usage:
    ///   XpIntrusion.Preview                        opens the Intrusion tab in a window, with demo data
    ///   XpIntrusion.Preview --png out.png          renders it to an image and exits
    ///   --section Activity                         starts on another section: Workspace (the first), Activity or Reports
    ///   --status 1                                 Workspace status filter: 0 all, 1 needs attention, 2 alarm, 3 faulted, 4 trouble, 5 bypassed
    ///   --quiet                                    demo data with nothing in alarm
    ///   --open "Doors;Outputs"                     open closed Workspace rows by name, as clicking their arrows would
    ///   --pick-row 2 --pick-action "Disarm"        open the confirmation for an entry of a Workspace row's Actions menu
    ///   --send                                     with the two above, also press the confirm button (demo data only)
    ///   --then "All On · Delay"                    with --send, then pick and confirm a second action of the same row
    ///   --bypass-and-arm                           with --send, then press Bypass and Arm, which a refusal to arm offers
    ///   --report "Alarms by Point" [--range 0|1|2] [--report-panel 1] [--table] [--csv out.csv]
    ///   --report "Users by Group" --print out.png  what Print would put on paper, as a picture [--print-page 2]
    ///                                              on Reports, show a report by name: over 7, 30 or 90 days, for one panel of the
    ///                                              choice (0 is All Panels), as a table, and written out the way Export CSV writes it
    ///   --custom "2026-11-01 8:00 AM|2026-11-12 5:00 PM" [--type 1]
    ///                                              on the Activity page, choose Custom Range with these dates and times (and an event type)
    ///   --calendar --png out.png                   with --custom, render the open calendar of the From date, by itself
    ///   --pick-event 3                             on the Activity page, select an event (0 is the newest) to see its recording panel
    ///   --layout "Time=90; Name=420"               Activity list widths, as if its dividers had been dragged there
    ///   --drag Area:-60 --png out.png              move a column divider of the page on screen as a drag would: this one 60 to the left
    ///   --one-panel                             the demo site with only its first panel, which is how a site with one panel reads
    ///   --refuse                                 demo data where every action is refused, to see how a refusal reads
    ///   --notice connecting|silent|stale|refused|empty
    ///                                              how the pages read while the Event Server is being reached, never answers,
    ///                                              stops answering, refuses this client, or has no panels yet
    ///   --menu-row 2 --png out.png                 render the open Actions menu of a Workspace row, by itself
    ///   --settings-row 4 [--settings "type=Window;save"]
    ///                                              open the Settings dialog of a Workspace row (its cameras are shown, as linked
    ///                                              in Access Control); choose a device type (by name, or Automatic), press Save
    ///   --clip exporting                           with --pick-event, bring Export Clip to a state:
    ///                                              idle, choosing, exporting, done, failed, cancelled, added, playback-failed
    ///   --panel 192.168.1.5 --name "Headquarters"     show a real panel instead of demo data (asks for the passcode); read-only
    ///   --allow-actions                            with --panel, turn on the Actions menus: confirming one changes the real panel
    ///   --size 1440x900                            window or image size
    ///   --programming [Points|Users|Schedules|...] the programming tables on made-up programming; see ProgrammingPreview.cs
    ///                                              (--edit-demo, --editor levels, --review [--review-send], --point-plan, --find-panels, --many, --read-only)
    ///   --section People|Schedules|Profiles|Groups|Apply  the shared (multi-panel) pages on a made-up school district; see SharedPreview.cs
    ///                                              (--shared-edit, --shared-apply, --shared-many, --shared-read-only, --show-all, --holidays, --passcode)
    ///   --point-video waiting|alarm|open|closed|none|unset, --point-video-settings, --choose-points [--find x] [--every]
    ///                                              the Intrusion Point Video cell on the demo site; see PointVideoPreview.cs
    ///   --synthetic 600 [--points 104] [--changes-per-second 20] [--window] [--open] [--fresh] [--status 1] [--section Activity]
    ///                                              no window to look at: times the tab with a large made-up site and a stream
    ///                                              of changes, and prints what it measured (see SyntheticBench.cs)
    /// </summary>
    internal static class Program
    {
        [STAThread]
        private static int Main(string[] args)
        {
            // How the tab holds up with hundreds of panels: made-up data and timings. See SyntheticBench.cs.
            if (args.Contains("--synthetic")) return SyntheticBench.Run(args, Value);

            string? png = Value(args, "--png");
            string section = Value(args, "--section") ?? XpIntrusion.Ui.ViewModels.ShellViewModel.WorkspaceSection;

            // The page of what happened is called Activity. Its old name still finds it.
            if (section == "Events") section = XpIntrusion.Ui.ViewModels.ShellViewModel.EventsSection;
            bool quiet = args.Contains("--quiet");
            int width = 1440, height = 900;
            string? size = Value(args, "--size");
            if (size != null)
            {
                var parts = size.Split('x');
                width = int.Parse(parts[0]);
                height = int.Parse(parts[1]);
            }

            var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };

            // The Intrusion Point Video cell, its settings and Choose Points: see PointVideoPreview.cs.
            if (PointVideoPreview.Wanted(args)) return PointVideoPreview.Run(args, Value, width, height, png);

            // A fixed clock keeps rendered images identical from run to run.
            var frozen = new DateTimeOffset(2026, 11, 13, 2, 15, 20, TimeSpan.Zero);
            Func<DateTimeOffset> clock = png != null ? () => frozen : () => DateTimeOffset.Now;

            ISiteFeed feed;
            string? panelHost = Value(args, "--panel");
            if (panelHost != null)
            {
                // A real panel. The passcode is typed here and kept only in this process's memory.
                string passcode;
                try
                {
                    passcode = XpIntrusion.Tools.PasscodePrompt.Read();
                }
                catch (InvalidOperationException ex)
                {
                    Console.WriteLine(ex.Message);
                    return 1;
                }

                bool fromSaved = XpIntrusion.Tools.PasscodePrompt.LastSource == XpIntrusion.Tools.PasscodeSource.Saved;
                var settings = new BoschPanelSettings { Name = Value(args, "--name") ?? panelHost, Host = panelHost };
                var panel = new BoschSiteFeed(settings, () => passcode);
                string lastShown = string.Empty;
                panel.Changed += (s, snapshot) =>
                {
                    var connection = snapshot.Panels[0].Connection;
                    string state = connection
                        + (connection != Core.Model.ConnectionState.Online ? string.Empty : panel.LiveUpdates ? " (the panel announces changes)" : " (read every few seconds)")
                        + (panel.LastError.Length > 0 ? ": " + panel.LastError : string.Empty);
                    if (state != lastShown) Console.WriteLine(lastShown = state);
                    if (panel.PasscodeRejected && fromSaved)
                    {
                        fromSaved = false;
                        if (XpIntrusion.Tools.PasscodePrompt.Forget()) Console.WriteLine("The saved passcode was removed, so it is not sent to the panel again.");
                    }
                };
                Console.WriteLine("Connecting to " + panelHost + ". The panel takes about fifteen seconds to sign in.");
                feed = panel;
            }
            else
            {
                feed = quiet ? new QuietFeed(clock, args.Contains("--one-panel"))
                    : args.Contains("--one-panel") ? new QuietFeed(clock, true, keepStatus: true)
                    : Value(args, "--notice") is string notice ? new NoticeFeed(notice, clock)
                    : args.Contains("--refuse") ? new RefusingFeed(new DemoSiteFeed(clock))
                    : (ISiteFeed)new DemoSiteFeed(clock);
            }

            feed.Start();

            // No Event Server here, so the history is made on the spot: a made-up day for the demo site,
            // and for a real panel whatever happens while the preview is open.
            // Behind the demo site's made-up day stand three made-up months, so the reports have something to show.
            var events = new XpIntrusion.Core.Events.LocalEventFeed(feed,
                feed.Current.IsDemo
                    ? XpIntrusion.Core.Reports.DemoHistory.Events(feed.Current, clock()).Concat(XpIntrusion.Core.Events.DemoEvents.Build(feed.Current)).ToList()
                    : null,
                clock);
            events.Start();

            var shell = new IntrusionShell { Clock = clock, Width = width, Height = height };

            // No XProtect here, so no cameras and no video. For the demo site, points and areas get
            // made-up cameras and a still picture stands in for the viewer; panel events get none, which
            // shows what the page says then. A real panel in the preview has no cameras at all.
            if (feed.Current.IsDemo)
            {
                shell.CameraLookup = (panelId, areaNumber, pointNumber, subject) =>
                {
                    // A door has one camera of its own here, and an output none.
                    if (subject == XpIntrusion.Ui.Video.CameraSubject.Door)
                    {
                        var door = feed.Current.Panels.Where(p => p.Id == panelId).SelectMany(p => p.Doors ?? Array.Empty<Core.Model.DoorState>()).FirstOrDefault(d => d.Number == pointNumber);
                        return door == null ? Array.Empty<XpIntrusion.Ui.Video.CameraChoice>() : new[] { new XpIntrusion.Ui.Video.CameraChoice(Guid.NewGuid(), door.Name + " Camera") };
                    }

                    if (subject == XpIntrusion.Ui.Video.CameraSubject.Output) return Array.Empty<XpIntrusion.Ui.Video.CameraChoice>();

                    var area = feed.Current.Panels.Where(p => p.Id == panelId).SelectMany(p => p.Areas).FirstOrDefault(a => a.Number == areaNumber);
                    var point = area?.Points.FirstOrDefault(p => p.Number == pointNumber);
                    var overview = new XpIntrusion.Ui.Video.CameraChoice(Guid.NewGuid(), (area?.Name ?? "Area") + " Overview");

                    // Bypassed points get one camera and trouble points none, so both of those states of a page can be looked at.
                    return point == null ? (area == null ? Array.Empty<XpIntrusion.Ui.Video.CameraChoice>() : new[] { overview })
                        : point.Status == Core.Model.PointStatus.Trouble ? Array.Empty<XpIntrusion.Ui.Video.CameraChoice>()
                        : point.Status == Core.Model.PointStatus.Bypassed ? new[] { overview }
                        : new[] { new XpIntrusion.Ui.Video.CameraChoice(Guid.NewGuid(), point.Name + " Camera"), overview };
                };
                shell.VideoFactory = () => new StillVideo();
            }

            // Reports are worked out on the spot from the same history, the way the Event Server works them out.
            var reports = new XpIntrusion.Core.Link.LocalReports(query =>
                XpIntrusion.Core.Reports.ReportBuilder.Build(query, events.Events, feed.Current, clock()));
            shell.Attach(feed, events, reports, new XpIntrusion.Core.Events.LocalEventSearch(events));

            // Things' settings (cameras, device types): made-up ones for the demo site, kept here. See SettingsPreview.cs.
            if (feed.Current.IsDemo) SettingsPreview.Attach(shell, feed.Current);

            // What is asked of a panel from these screens is remembered the way the Event Server does it, so the
            // change that follows is shown with the operator's name.
            if (feed is IPanelCommands direct)
            {
                var ledger = new XpIntrusion.Core.Events.ActionLedger();
                events.Ledger = ledger;
                shell.ViewModel.SetCommands(new XpIntrusion.Core.Events.LedgerCommands(direct, ledger, () => "Preview Operator", clock));
            }

            if (panelHost != null && !args.Contains("--allow-actions"))
            {
                // A real panel is only looked at unless asked otherwise, so nothing here can arm or disarm it by a stray click.
                shell.ViewModel.SetCommands(null);
                Console.WriteLine("Read-only. Add --allow-actions to turn on the Actions menus for this panel.");
            }

            if (png != null && feed is BoschSiteFeed real)
            {
                // An image of a real panel is only worth having once the panel has been read.
                var patience = System.Diagnostics.Stopwatch.StartNew();
                while (patience.Elapsed < TimeSpan.FromSeconds(90)
                    && !real.PasscodeRejected
                    && (real.Current.Panels.Count == 0 || real.Current.Panels[0].Connection != Core.Model.ConnectionState.Online))
                {
                    shell.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
                    System.Threading.Thread.Sleep(100);
                }

                shell.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            }
            shell.ViewModel.Go(section);

            // As in a cell of a Smart Client view: the one page, compact, no header.
            if (args.Contains("--cell")) shell.ShowOnly(section);
            if (Value(args, "--status") is string status) shell.ViewModel.Workspace.SelectedStatusIndex = int.Parse(status);

            // For checking the Activity page's Find box: type into it.
            if (Value(args, "--find") is string findText) shell.ViewModel.Events.FindText = findText;

            // The Workspace's own options (columns, detail card, icons) are in WorkspacePreview.cs.
            WorkspacePreview.Apply(args, shell);

            // The programming pages (on made-up programming for the demo site) are in ProgrammingPreview.cs.
            if (feed.Current.IsDemo) ProgrammingPreview.Apply(args, shell, feed.Current, clock);

            // The shared (multi-panel) pages, on a made-up school district, are in SharedPreview.cs.
            // --no-shared: as a production Smart Client shows it, without the shared pages (they are on only beside a marker file).
            if (feed.Current.IsDemo && !args.Contains("--no-shared")) SharedPreview.Apply(args, shell, feed.Current);

            // For looking at what is under a closed Workspace row: open rows by name, as clicking their arrows would.
            if (Value(args, "--open") is string openRows)
            {
                foreach (string name in openRows.Split(';'))
                {
                    shell.ViewModel.Workspace.Rows.FirstOrDefault(r => r.Name == name.Trim() && r.CanExpand && !r.IsExpanded)?.Toggle.Execute(null);
                }
            }

            // For checking the Settings dialog: open it for a row, as its Settings entry would, and change it.
            if (!SettingsPreview.Apply(args, shell)) return 1;

            // For checking the confirmation: pick an entry from a Workspace row's Actions menu, as a click would.
            if (Value(args, "--pick-row") is string pickRow && Value(args, "--pick-action") is string pickAction)
            {
                var rows = shell.ViewModel.Workspace.Rows;
                int index = int.Parse(pickRow);
                if (index < 0 || index >= rows.Count || !rows[index].ActionLabels.Contains(pickAction))
                {
                    Console.WriteLine("Row " + pickRow + " has no action called \"" + pickAction + "\".");
                    for (int i = 0; i < rows.Count; i++) Console.WriteLine("  " + i + "  " + rows[i].Name + ": " + string.Join(", ", rows[i].ActionLabels));
                    return 1;
                }

                rows[index].Pick(pickAction);

                if (args.Contains("--send"))
                {
                    // Pressing the confirm button from the command line is only ever allowed on demo data.
                    if (panelHost != null)
                    {
                        Console.WriteLine("--send is refused with --panel. A real panel is only changed by pressing the button in the window.");
                        return 1;
                    }

                    shell.ViewModel.Confirm.Confirm.Execute(null);
                    shell.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);

                    // A second action on the same row, confirmed too: disarm an area, then try to arm it again.
                    if (Value(args, "--then") is string then)
                    {
                        var again = shell.ViewModel.Workspace.Rows[index];
                        if (!again.ActionLabels.Contains(then))
                        {
                            Console.WriteLine("After that, row " + pickRow + " has no action called \"" + then + "\". It has: " + string.Join(", ", again.ActionLabels));
                            return 1;
                        }

                        again.Pick(then);

                        // With --only-ask the question is left open, to see what it says before anything is sent.
                        if (!args.Contains("--only-ask")) shell.ViewModel.Confirm.Confirm.Execute(null);
                        shell.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
                    }

                    // And the button a refusal to arm offers.
                    if (args.Contains("--bypass-and-arm"))
                    {
                        shell.ViewModel.Confirm.BypassAndArm.Execute(null);
                        shell.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
                    }

                    var asked = shell.ViewModel.Confirm;
                    Console.WriteLine("Confirmation: " + (asked.IsOpen
                        ? "open, " + (asked.HasError ? "refused: " + asked.Error : "waiting")
                          + (asked.IsNotReady ? " · not ready, " + asked.OpenPoints.Count + " point(s) listed: " + string.Join("; ", asked.OpenPoints.Select(p => p.Label + " " + p.StatusText)) + " · " + asked.Advice : string.Empty)
                        : "closed, done"));
                }
            }

            // For checking the recording beside the Events list: select the Nth event, as a click would.
            if (Value(args, "--pick-event") is string pickEvent)
            {
                var eventRows = shell.ViewModel.Events.Rows.Where(r => r.IsEvent).ToList();
                int index = int.Parse(pickEvent);
                if (index < 0 || index >= eventRows.Count)
                {
                    Console.WriteLine("There is no event " + pickEvent + ". The list has " + eventRows.Count + ".");
                    return 1;
                }

                eventRows[index].Select.Execute(null);
                shell.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
                Console.WriteLine("Selected: " + shell.ViewModel.Events.DetailWhen + ", cameras: "
                    + (shell.ViewModel.Events.HasTwoCameras ? "2" : shell.ViewModel.Events.HasCameras ? "1" : "none"));

            }

            // For checking the custom range of the Activity page: choose Custom Range and set where it starts and ends.
            if (Value(args, "--custom") is string custom)
            {
                var activity = shell.ViewModel.Events;
                string[] ends = custom.Split('|');
                if (ends.Length != 2)
                {
                    Console.WriteLine("--custom takes a start and an end, like \"2026-11-01 8:00 AM|2026-11-12 5:00 PM\".");
                    return 1;
                }

                activity.SelectedRangeIndex = (int)XpIntrusion.Core.Events.EventRange.Custom;
                void SetEnd(string text, XpIntrusion.Ui.ViewModels.DatePickViewModel pick, Action<string> time)
                {
                    int space = text.Trim().IndexOf(' ');
                    pick.Date = DateTime.Parse(space < 0 ? text : text.Trim().Substring(0, space), System.Globalization.CultureInfo.InvariantCulture);
                    if (space >= 0) time(text.Trim().Substring(space + 1));
                }

                SetEnd(ends[0], activity.From, t => activity.FromTimeText = t);
                SetEnd(ends[1], activity.To, t => activity.ToTimeText = t);
                if (Value(args, "--type") is string type) activity.SelectedTypeIndex = int.Parse(type);
                shell.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
                Console.WriteLine("Custom range: " + activity.From.Text + " " + activity.FromTimeText + " to " + activity.To.Text + " " + activity.ToTimeText
                    + " · " + activity.Summary + (activity.HasFooter ? " · " + activity.FooterText : string.Empty)
                    + (activity.HasCustomProblem ? " · problem: " + activity.CustomProblem : string.Empty));
            }

            // For checking a report: choose it by name, with a time range, one panel, or as a table.
            if (Value(args, "--report") is string reportName)
            {
                var entry = XpIntrusion.Core.Reports.ReportCatalog.All.FirstOrDefault(r => string.Equals(r.Name, reportName, StringComparison.OrdinalIgnoreCase));
                if (entry == null)
                {
                    Console.WriteLine("There is no report called \"" + reportName + "\". There are: "
                        + string.Join(", ", XpIntrusion.Core.Reports.ReportCatalog.All.Select(r => r.Name)) + ".");
                    return 1;
                }

                var page = shell.ViewModel.Reports;
                page.Show(entry.Kind);
                if (Value(args, "--range") is string range) page.SelectedRangeIndex = int.Parse(range);
                if (Value(args, "--report-panel") is string reportPanel) page.SelectedPanelIndex = int.Parse(reportPanel);
                if (args.Contains("--table")) page.Forms[1].Pick.Execute(null);
                shell.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
                Console.WriteLine("Report: " + page.Name + " · " + page.Hero + " · " + page.Caption + " · " + page.Summary
                    + (page.HasNote ? " · note: " + page.Note : string.Empty) + (page.HasError ? " · error: " + page.Error : string.Empty) + " · " + page.Bars.Count + " bars");
                if (Value(args, "--csv") is string csv)
                {
                    File.WriteAllText(csv, page.CsvText, new System.Text.UTF8Encoding(true));
                    Console.WriteLine("Wrote " + Path.GetFullPath(csv) + " (as " + page.CsvFileName + " would be offered)");
                }

                // For checking what Print would put on paper, without a printer: one page of it as a picture.
                if (Value(args, "--print") is string print && page.Current != null)
                {
                    var paper = XpIntrusion.Ui.Views.ReportPrint.Document(page.Current, page.AsTable, page.PanelText, page.UsesRange, clock(), XpIntrusion.Ui.Views.ReportPrint.Letter);
                    int sheet = int.Parse(Value(args, "--print-page") ?? "1");
                    var picture = new System.Windows.Media.Imaging.PngBitmapEncoder();
                    picture.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(XpIntrusion.Ui.Views.ReportPrint.Picture(paper, sheet - 1)));
                    using (var file = File.Create(print)) picture.Save(file);
                    Console.WriteLine("Wrote " + Path.GetFullPath(print) + " (page " + sheet + " of " + XpIntrusion.Ui.Views.ReportPrint.Pages(paper) + " that Print would make)");
                }
            }

            // For checking how the Events page takes other widths: as if the dividers had been dragged there.
            if (Value(args, "--layout") is string layout)
            {
                shell.ViewModel.Events.Layout.Text = layout;
                Console.WriteLine("Layout: " + shell.ViewModel.Events.Layout.Text);
            }

            var window = new Window
            {
                Title = "Intrusion Preview",
                Content = shell,
                SizeToContent = SizeToContent.WidthAndHeight,
                Background = Brushes.Black,
            };

            // For checking Open in Playback and Export Clip beside a recording: bring the clip to one of its states.
            // It is about the Activity page's recording (with --pick-event).
            if (Value(args, "--clip") is string clipState)
            {
                var recording = shell.ViewModel.Events.Recording;
                var clip = new PreviewClip(clipState);
                recording.PathAsker = (format, name) => System.IO.Path.Combine(@"C:\Exports", name + XpIntrusion.Core.Recording.ClipNaming.Extension(format));
                recording.Exporter = request => clip;
                recording.ListAdder = (cameras, from, to) => { };
                recording.FolderShower = path => { };
                recording.PlaybackOpener = (cameras, at) =>
                {
                    if (clipState == "playback-failed") throw new InvalidOperationException("The Smart Client did not answer.");
                };

                if (clipState == "playback-failed")
                {
                    recording.OpenInPlayback.Execute(null);
                }
                else if (clipState != "idle")
                {
                    if (clipState == "added") recording.SelectedFormatIndex = 2;
                    if (Value(args, "--clip-length") is string clipLength) recording.SelectedLengthIndex = int.Parse(clipLength);
                    recording.ChooseExport.Execute(null);
                    if (clipState != "choosing")
                    {
                        recording.Save.Execute(null);
                        if (clipState == "cancelled") recording.CancelExport.Execute(null);
                        recording.Poll();
                    }
                }

                shell.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
                Console.WriteLine("Clip: " + (recording.StatusText.Length > 0 ? recording.StatusText : clipState) + (recording.HasPlaybackProblem ? " Â· " + recording.PlaybackProblem : string.Empty));
            }

            if (args.Contains("--try-edit"))
            {
                int tried = ProgrammingPreview.TryEdit(shell, window);
                shell.Detach();
                feed.Dispose();
                return tried;
            }

            if (png != null && WorkspacePreview.Render(args, shell, window, png) is int rendered)
            {
                shell.Detach();
                feed.Dispose();
                return rendered;
            }

            if (png != null && Value(args, "--menu-row") is string menuRow)
            {
                // An open menu lives in a window of its own, so it is not part of the page image. To check it,
                // the page is shown off screen, the menu is opened, and the menu alone is rendered.
                window.WindowStartupLocation = WindowStartupLocation.Manual;
                window.Left = -30000;
                window.Top = -30000;
                window.ShowInTaskbar = false;
                window.ShowActivated = false;
                window.Show();
                Pump(shell);

                var wanted = shell.ViewModel.Workspace.Rows[int.Parse(menuRow)];
                ComboBox? menu = Descendants<ComboBox>(shell).FirstOrDefault(c => ReferenceEquals(c.DataContext, wanted));
                if (menu is null || !wanted.HasActions)
                {
                    Console.WriteLine("Row " + menuRow + " has no Actions menu.");
                    return 1;
                }

                menu.IsDropDownOpen = true;
                Pump(shell);
                System.Threading.Thread.Sleep(300);
                Pump(shell);

                var popup = (Popup)menu.Template.FindName("PART_Popup", menu);
                var list = (FrameworkElement)popup.Child;
                Save(list, (int)Math.Ceiling(list.ActualWidth), (int)Math.Ceiling(list.ActualHeight), png);
                menu.IsDropDownOpen = false;
                window.Close();
                shell.Detach();
                feed.Dispose();
                return 0;
            }

            if (png != null && args.Contains("--calendar"))
            {
                // The calendar a date is picked from is a popup too: the page is shown off screen, the From date's
                // calendar is opened, and the calendar alone is rendered.
                window.WindowStartupLocation = WindowStartupLocation.Manual;
                window.Left = -30000;
                window.Top = -30000;
                window.ShowInTaskbar = false;
                window.ShowActivated = false;
                window.Show();
                Pump(shell);

                var from = shell.ViewModel.Events.From;
                Popup? calendar = Descendants<Popup>(shell).FirstOrDefault(p => ReferenceEquals(p.DataContext, from));
                if (calendar == null)
                {
                    Console.WriteLine("The calendar is only there with a custom range: add --custom.");
                    return 1;
                }

                from.IsOpen = true;
                Pump(shell);
                System.Threading.Thread.Sleep(300);
                Pump(shell);
                var month = (FrameworkElement)calendar.Child;
                Save(month, (int)Math.Ceiling(month.ActualWidth), (int)Math.Ceiling(month.ActualHeight), png);
                from.IsOpen = false;
                window.Close();
                shell.Detach();
                feed.Dispose();
                return 0;
            }

            if (png == null)
            {
                shell.Width = double.NaN;
                shell.Height = double.NaN;
                window.SizeToContent = SizeToContent.Manual;
                window.Width = width;
                window.Height = height;
                window.Closed += (s, e) => app.Shutdown();
                window.Show();
                app.Run();
                shell.Detach();
                feed.Dispose();
                return 0;
            }

            // Lay the screen out without a window, so the image can be taller than the monitor.
            window.Content = null;
            var area = new Rect(0, 0, width, height);
            void LayOut()
            {
                for (int pass = 0; pass < 2; pass++)
                {
                    shell.Measure(area.Size);
                    shell.Arrange(area);
                    shell.UpdateLayout();
                    shell.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
                }
            }

            LayOut();

            // For checking the dividers of the Events page: move one as a drag would, on the page as it is laid out.
            if (Value(args, "--drag") is string drag)
            {
                string[] parts = drag.Split(':');
                // The same divider names exist on more than one page, so the one on the page showing is taken.
                Type page = shell.ViewModel.IsWorkspace ? typeof(WorkspaceView) : typeof(EventsView);
                Thumb? divider = Descendants<Thumb>(shell).FirstOrDefault(t =>
                {
                    DependencyObject? up = t;
                    while (up != null && !(up is UserControl)) up = VisualTreeHelper.GetParent(up);
                    return (t.Tag as string) == parts[0] && up?.GetType() == page;
                });
                if (divider == null || parts.Length != 2)
                {
                    Console.WriteLine("--drag takes a divider of the page on screen and a distance, like Area:-60. "
                        + "Events: Time, Event, Point, Area, Panel, Recording. Workspace: Point, Status, LastChange.");
                    return 1;
                }

                divider.RaiseEvent(new DragDeltaEventArgs(double.Parse(parts[1], System.Globalization.CultureInfo.InvariantCulture), 0));
                Console.WriteLine("Layout: " + (shell.ViewModel.IsWorkspace ? shell.ViewModel.Workspace.Layout.Text : shell.ViewModel.Events.Layout.Text));
                LayOut();
            }

            Save(shell, width, height, png);
            shell.Detach();
            feed.Dispose();
            return 0;
        }

        private static void Save(Visual visual, int width, int height, string png)
        {
            var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(visual);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            string path = Path.GetFullPath(png);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            using (var stream = File.Create(path)) encoder.Save(stream);
            Console.WriteLine("Wrote " + path);
        }

        private static void Pump(Visual visual)
        {
            visual.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
        }

        private static System.Collections.Generic.IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
        {
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            {
                DependencyObject child = VisualTreeHelper.GetChild(root, i);
                if (child is T match) yield return match;
                foreach (T deeper in Descendants<T>(child)) yield return deeper;
            }
        }

        private static string? Value(string[] args, string name)
        {
            int i = Array.IndexOf(args, name);
            return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
        }

        /// <summary>The demo site, but every action is refused the way a panel refuses to arm, to see how that reads.</summary>
        private sealed class RefusingFeed : ISiteFeed, IPanelCommands
        {
            private readonly DemoSiteFeed _demo;

            public RefusingFeed(DemoSiteFeed demo)
            {
                _demo = demo;
            }

            public Core.Model.SiteSnapshot Current => _demo.Current;

            public event EventHandler<Core.Model.SiteSnapshot>? Changed
            {
                add => _demo.Changed += value;
                remove => _demo.Changed -= value;
            }

            public void Start() => _demo.Start();

            public void Dispose() => _demo.Dispose();

            public System.Threading.Tasks.Task<PanelReply> SendAsync(PanelRequest request, System.Threading.CancellationToken cancellationToken)
            {
                const string why = "The panel would not arm. A point in the area is open or bypassed.";
                return System.Threading.Tasks.Task.FromResult(request.IsArming ? PanelReply.NotReadyToArm(why) : PanelReply.Failed(why));
            }
        }

        /// <summary>What a client shows when its link to the Event Server is not live, using the same words the real link uses.</summary>
        private sealed class NoticeFeed : ISiteFeed
        {
            private readonly string _which;
            private readonly Func<DateTimeOffset> _clock;

            public NoticeFeed(string which, Func<DateTimeOffset> clock)
            {
                _which = which;
                _clock = clock;
            }

            public Core.Model.SiteSnapshot Current { get; private set; } = Core.Model.SiteSnapshot.Empty;

            public event EventHandler<Core.Model.SiteSnapshot>? Changed;

            public void Start()
            {
                var none = Array.Empty<Core.Model.PanelState>();
                DateTimeOffset now = _clock();
                switch (_which)
                {
                    case "connecting":
                        Current = new Core.Model.SiteSnapshot(none, now, false, Core.Link.RemoteSiteFeed.ConnectingNotice);
                        break;
                    case "silent":
                        Current = new Core.Model.SiteSnapshot(none, now, false, Core.Link.RemoteSiteFeed.NeverAnsweredNotice);
                        break;
                    case "empty":
                        Current = new Core.Model.SiteSnapshot(none, now, false, Core.Link.RemoteSiteFeed.NoPanelsNotice);
                        break;
                    default:
                        // The last known state, with every panel out of reach, as when the server stops answering
                        // or, for "refused", no longer accepts this client's sign-in.
                        Core.Model.SiteNotice stale = _which == "refused" ? Core.Link.RemoteSiteFeed.RefusedNotice : Core.Link.RemoteSiteFeed.StoppedAnsweringNotice;
                        var panels = DemoSiteFeed.Build(now).Panels
                            .Select(p => p with { Connection = Core.Model.ConnectionState.Offline, Problem = stale.Detail })
                            .ToList();
                        Current = new Core.Model.SiteSnapshot(panels, now, false, stale);
                        break;
                }

                Changed?.Invoke(this, Current);
            }

            public void Dispose()
            {
                Changed = null;
            }
        }

        /// <summary>
        /// The demo site changed for a look at something else: every point back to normal, to see the page
        /// with no alarm, or only its first panel, which is how a site with one panel reads.
        /// </summary>
        private sealed class QuietFeed : ISiteFeed
        {
            private readonly Func<DateTimeOffset> _clock;
            private readonly bool _onePanel;
            private readonly bool _keepStatus;

            public QuietFeed(Func<DateTimeOffset> clock, bool onePanel = false, bool keepStatus = false)
            {
                _clock = clock;
                _onePanel = onePanel;
                _keepStatus = keepStatus;
            }

            public Core.Model.SiteSnapshot Current { get; private set; } = Core.Model.SiteSnapshot.Empty;

            public event EventHandler<Core.Model.SiteSnapshot>? Changed;

            public void Start()
            {
                var demo = DemoSiteFeed.Build(_clock());
                var panels = demo.Panels.Take(_onePanel ? 1 : int.MaxValue).Select(p => _keepStatus ? p : p with
                {
                    Areas = p.Areas.Select(a => a with
                    {
                        Points = a.Points.Select(pt => pt with { Status = Core.Model.PointStatus.Normal }).ToList(),
                    }).ToList(),
                }).ToList();
                Current = demo with { Panels = panels };
                Changed?.Invoke(this, Current);
            }

            public void Dispose()
            {
                Changed = null;
            }
        }
    }
}
