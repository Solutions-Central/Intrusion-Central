using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using XpIntrusion.Core.Events;
using XpIntrusion.Core.Feed;
using XpIntrusion.Core.Model;
using XpIntrusion.Ui.Video;
using XpIntrusion.Ui.ViewModels;
using XpIntrusion.Ui.Views;

namespace XpIntrusion.Preview
{
    /// <summary>
    /// The Intrusion Point Video cell on the demo site, rendered to an image:
    ///   --point-video waiting|alarm|open|closed|none [--size 959x511] --png out.png
    ///       waiting: nothing new yet, after showing an alarm; alarm: a point with two cameras in alarm;
    ///       open: a point with one camera opened; closed: a point restored; none: a point with no camera bypassed
    ///   --point-video unset --png out.png        a cell just put in a view, with no points chosen
    ///   --point-video-settings --png out.png      the cell's settings, as in the Smart Client's Properties pane
    ///   --choose-points [--find text] [--every] --png out.png   the Choose Points dialog
    /// </summary>
    internal static class PointVideoPreview
    {
        public static bool Wanted(string[] args) => args.Contains("--point-video") || args.Contains("--point-video-settings") || args.Contains("--choose-points");

        public static int Run(string[] args, Func<string[], string, string?> value, int width, int height, string? png)
        {
            var now = new DateTimeOffset(2026, 11, 13, 2, 15, 20, TimeSpan.Zero);
            var feed = new DemoSiteFeed(() => now);
            feed.Start();
            SiteSnapshot site = feed.Current;
            PanelState hq = site.Panels[0];

            // Six points of the warehouse and one of reception: the mockup's choice.
            var settings = new PointVideoSettings(PointVideoKinds.Alarm | PointVideoKinds.Open | PointVideoKinds.Bypassed, false,
                new[] { 1, 14, 15, 16, 17, 20 }.Select(n => new PointKey(hq.Id, n)), TimeSpan.FromMinutes(1));

            // --waiting-camera: a camera shown live while the cell waits (the demo's first made-up camera).
            KeyValuePair<Guid, string> waitingCamera = DemoSettings.Cameras.First();
            if (args.Contains("--waiting-camera")) settings = settings.With(waitingCamera: waitingCamera.Key);
            Func<Guid, string?> cameraName = id => DemoSettings.Cameras.Where(c => c.Key == id).Select(c => c.Value).FirstOrDefault();
            Func<IReadOnlyList<CameraChoice>> cameras = () => DemoSettings.Cameras.Select(c => new CameraChoice(c.Key, c.Value)).ToList();

            CameraLookup lookup = (panelId, areaNumber, pointNumber, subject) =>
            {
                PointState? point = site.Panels.Where(p => p.Id == panelId).SelectMany(p => p.Areas).SelectMany(a => a.Points).FirstOrDefault(p => p.Number == pointNumber);
                AreaState? area = site.Panels.Where(p => p.Id == panelId).SelectMany(p => p.Areas).FirstOrDefault(a => a.Number == areaNumber);
                var overview = new CameraChoice(Guid.NewGuid(), (area?.Name ?? "Area") + " Overview");
                return point == null ? Array.Empty<CameraChoice>()
                    : point.Status == PointStatus.Trouble ? Array.Empty<CameraChoice>()
                    : point.Status == PointStatus.Bypassed ? new[] { new CameraChoice(Guid.NewGuid(), point.Name + " Camera") }
                    : new[] { new CameraChoice(Guid.NewGuid(), point.Name + " Camera"), overview };
            };

            FrameworkElement visual;
            if (args.Contains("--choose-points"))
            {
                var dialog = new ChoosePointsViewModel(site, settings.With(everyPoint: args.Contains("--every")), lookup);
                if (value(args, "--find") is string find) dialog.FindText = find;
                visual = new ChoosePointsView(dialog);
                width = 0;
                height = 0;
            }
            else if (args.Contains("--point-video-settings"))
            {
                var viewModel = new PointVideoSettingsViewModel(settings) { Site = () => site, CameraLookup = lookup, Cameras = cameras };
                visual = new PointVideoSettingsView(viewModel) { Width = 300 };
                width = 300;
                height = 0;
            }
            else
            {
                string state = value(args, "--point-video") ?? "alarm";
                var view = new PointVideoView { Width = width, Height = height, Clock = () => now, CameraLookup = lookup, CameraName = cameraName, VideoFactory = () => new StillVideo() };
                view.Settings = state == "unset" ? PointVideoSettings.Default : state == "closed" ? settings.With(kinds: settings.Kinds | PointVideoKinds.Closed) : settings;
                var history = new List<PanelEvent>();
                long number = 0;
                PanelEvent At(PanelEventKind kind, int area, int point, int secondsAgo, string by = "")
                {
                    AreaState a = hq.Areas.First(x => x.Number == area);
                    PointState p = a.Points.First(x => x.Number == point);
                    return new PanelEvent(++number, now.AddSeconds(-secondsAgo), kind, hq.Id, hq.Name, a.Number, a.Name, p.Number, p.Name, by);
                }

                // What was there before the cell started is passed over.
                history.Add(At(PanelEventKind.PointFaulted, 2, 17, 3600));
                view.ViewModel.Start(now.AddSeconds(-30));
                view.ViewModel.SetPanels(site);
                view.ViewModel.TakeEvents(history, now.AddSeconds(-30));

                switch (state)
                {
                    case "alarm":
                        history.Add(At(PanelEventKind.PointAlarm, 2, 14, 12));
                        break;
                    case "open":
                        history.Add(At(PanelEventKind.PointFaulted, 2, 15, 2));
                        break;
                    case "closed":
                        history.Add(At(PanelEventKind.PointRestored, 2, 16, 5));
                        break;
                    case "none":
                        view.Settings = view.Settings.With(points: view.Settings.Points.Concat(new[] { new PointKey(hq.Id, 6) }));
                        history.Add(At(PanelEventKind.PointBypassed, 1, 6, 40, "Front Desk"));
                        break;
                    case "waiting":
                        history.Add(At(PanelEventKind.PointAlarm, 2, 14, 180));
                        break;
                }

                view.ViewModel.TakeEvents(history, now.AddSeconds(state == "waiting" ? -170 : 0));
                view.ViewModel.Tick(now);
                Console.WriteLine("Point Video: " + (view.ViewModel.IsShowing ? view.ViewModel.PillText + " · " + view.ViewModel.Title : view.ViewModel.WaitingTitle));
                visual = view;
            }

            if (png == null)
            {
                var window = new Window { Content = visual, SizeToContent = width == 0 ? SizeToContent.WidthAndHeight : SizeToContent.Manual, Width = width > 0 ? width : double.NaN, Height = height > 0 ? height : double.NaN, Background = Brushes.Black };
                window.ShowDialog();
                return 0;
            }

            visual.Measure(new Size(width > 0 ? width : double.PositiveInfinity, height > 0 ? height : double.PositiveInfinity));
            visual.Arrange(new Rect(new Point(0, 0), visual.DesiredSize));
            visual.UpdateLayout();
            visual.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            visual.UpdateLayout();
            visual.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);

            int w = (int)Math.Ceiling(width > 0 ? width : visual.ActualWidth), h = (int)Math.Ceiling(height > 0 ? height : visual.ActualHeight);
            var bitmap = new RenderTargetBitmap(Math.Max(1, w), Math.Max(1, h), 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(visual);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            string path = Path.GetFullPath(png);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            using (var stream = File.Create(path)) encoder.Save(stream);
            Console.WriteLine("Wrote " + path);
            feed.Dispose();
            return 0;
        }
    }
}
