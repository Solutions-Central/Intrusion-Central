using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using XpIntrusion.Core.Access;
using XpIntrusion.Core.Feed;
using XpIntrusion.Core.Link;
using XpIntrusion.Core.Model;

namespace XpIntrusion.Bench
{
    /// <summary>
    /// How the plugin's busiest paths scale with the number of panels, on a made-up site where each panel
    /// has 8 areas of 13 points, 4 doors and 4 keypads.
    ///
    ///   XpIntrusion.Bench.exe [--panels 100,300,600] [--points 13]
    ///   XpIntrusion.Bench.exe --history 300 [--days 90] [--folder D:\bench]   (the Event Server's history: see HistoryBench)
    ///
    /// "Whole site" is what every change cost before 2026-11-21 (the server sent everything every time);
    /// "one change" is what a change on one panel costs now. Times are the best of several runs.
    /// </summary>
    internal static class Program
    {
        private static readonly DateTimeOffset T0 = DateTimeOffset.Now;

        private static int Main(string[] args)
        {
            int[] sizes = { 100, 300, 600 };
            int pointsPerArea = 13;
            int history = 0, days = 90;
            string? folder = null;
            for (int i = 0; i < args.Length - 1; i++)
            {
                if (args[i] == "--history") history = int.Parse(args[i + 1], CultureInfo.InvariantCulture);
                if (args[i] == "--days") days = int.Parse(args[i + 1], CultureInfo.InvariantCulture);
                if (args[i] == "--folder") folder = args[i + 1];
            }

            if (history > 0) return HistoryBench.Run(history, days, folder);

            for (int i = 0; i < args.Length - 1; i++)
            {
                if (args[i] == "--panels") sizes = args[i + 1].Split(',').Select(s => int.Parse(s, CultureInfo.InvariantCulture)).ToArray();
                if (args[i] == "--points") pointsPerArea = int.Parse(args[i + 1], CultureInfo.InvariantCulture);
            }

            Console.WriteLine("Panels  Points   | Whole site: JSON    sent   write   read  | One change: find   sent  apply  | Access: units  states");
            foreach (int panels in sizes)
            {
                SiteSnapshot site = Site(panels, pointsPerArea);

                // Before: the whole site written, packed and read for every change.
                string json = string.Empty, packed = string.Empty;
                double write = Best(() => json = LinkJson.Write(new SnapshotMessage(1, site)));
                packed = Wire.Pack(json);
                double read = Best(() => LinkJson.ReadSnapshot(Wire.Unpack(packed)));

                // Now: one panel changes; the server finds it, sends it, the client applies it.
                var tracker = new SiteChangeTracker();
                tracker.Take(site);
                int n = 0;
                SiteChange change = null!;
                SiteSnapshot current = site;
                double find = Best(() => change = tracker.Take(current = WithOneChange(current, n++ % panels)));
                string delta = Wire.Pack(LinkJson.Write(new SitePanelsMessage(1, 2, T0, false, null, change.Changed, change.Removed, change.Order)));
                SiteSnapshot held = site;
                double apply = Best(() => LinkJson.ReadSitePanels(Wire.Unpack(delta)).ApplyTo(held));

                double states = Best(() => AccessModel.States(site));
                int units = AccessModel.Units(site).Count;

                Console.WriteLine(string.Format(CultureInfo.InvariantCulture,
                    "{0,6}  {1,7}  | {2,9}  {3,6}  {4,5:0} ms {5,5:0} ms | {6,9:0.0} ms {7,5}  {8,4:0.0} ms | {9,12}  {10,5:0} ms",
                    panels, panels * 8 * pointsPerArea, Size(json.Length), Size(packed.Length), write, read, find, Size(delta.Length), apply, units, states));
            }

            Console.WriteLine();
            Console.WriteLine("JSON = the text before packing; sent = what goes over XProtect's message bus.");
            return 0;
        }

        private static string Size(int bytes) => bytes >= 1024 * 1024 ? (bytes / 1048576.0).ToString("0.0", CultureInfo.InvariantCulture) + " MB"
            : bytes >= 1024 ? (bytes / 1024.0).ToString("0", CultureInfo.InvariantCulture) + " KB" : bytes + " B";

        private static double Best(Action act, int runs = 5)
        {
            act();
            double best = double.MaxValue;
            for (int i = 0; i < runs; i++)
            {
                var watch = Stopwatch.StartNew();
                act();
                best = Math.Min(best, watch.Elapsed.TotalMilliseconds);
            }

            return best;
        }

        private static SiteSnapshot Site(int panels, int pointsPerArea)
        {
            var list = new List<PanelState>(panels);
            for (int p = 0; p < panels; p++)
            {
                var areas = new List<AreaState>();
                for (int a = 1; a <= 8; a++)
                {
                    var points = Enumerable.Range(1, pointsPerArea)
                        .Select(n => new PointState((a - 1) * pointsPerArea + n, "Point " + p + "-" + a + "-" + n, PointKind.DoorContact, n % 7 == 0 ? PointStatus.Faulted : PointStatus.Normal, T0))
                        .ToList();
                    areas.Add(new AreaState(a, "Area " + p + "-" + a, ArmState.AllOn, points.Count, points, T0));
                }

                list.Add(new PanelState(Guid.NewGuid(), "Panel " + p, PanelModel.B9512G, ConnectionState.Online, areas,
                    Outputs: new List<OutputState>(),
                    Doors: Enumerable.Range(1, 4).Select(n => new DoorState(n, "Door " + n, DoorMode.Locked, T0)).ToList(),
                    Devices: Enumerable.Range(1, 4).Select(n => new PanelDevice(PanelDeviceKind.Keypad, n, "1.1.22", true, false, false, 13600)).ToList()));
            }

            return new SiteSnapshot(list, T0, false);
        }

        private static SiteSnapshot WithOneChange(SiteSnapshot site, int index)
        {
            PanelState panel = site.Panels[index];
            AreaState area = panel.Areas[0];
            PointStatus status = area.Points[0].Status == PointStatus.Alarm ? PointStatus.Normal : PointStatus.Alarm;
            PanelState changed = panel with { Areas = new[] { area with { Points = new[] { area.Points[0] with { Status = status } }.Concat(area.Points.Skip(1)).ToList() } }.Concat(panel.Areas.Skip(1)).ToList() };
            var panels = site.Panels.ToList();
            panels[index] = changed;
            return site with { Panels = panels };
        }
    }
}
