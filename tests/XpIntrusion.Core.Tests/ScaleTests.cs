using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using XpIntrusion.Core.Feed;
using XpIntrusion.Core.Link;
using XpIntrusion.Core.Model;
using Xunit;

namespace XpIntrusion.Core.Tests;

/// <summary>
/// Hundreds of panels: what changes on one panel must cost about one panel, on the server, on the wire
/// and in each client. The budgets are generous (several times what a developer laptop measures) so
/// they only fail when something goes back to working on the whole site.
/// </summary>
public class ScaleTests
{
    private static readonly DateTimeOffset T0 = new DateTimeOffset(2026, 11, 20, 12, 0, 0, TimeSpan.FromHours(-6));

    /// <summary>A site like a large customer's: each panel 8 areas of 13 points, 4 doors, 4 keypads.</summary>
    public static SiteSnapshot Site(int panels, int seed = 1)
    {
        var list = new List<PanelState>(panels);
        for (int p = 0; p < panels; p++)
        {
            var areas = new List<AreaState>();
            for (int a = 1; a <= 8; a++)
            {
                var points = Enumerable.Range(1, 13)
                    .Select(n => new PointState((a - 1) * 13 + n, "Point " + p + "-" + a + "-" + n, PointKind.DoorContact, n % 7 == 0 ? PointStatus.Faulted : PointStatus.Normal, T0))
                    .ToList();
                areas.Add(new AreaState(a, "Area " + p + "-" + a, ArmState.AllOn, points.Count, points, T0));
            }

            list.Add(new PanelState(new Guid(seed, (short)(p >> 16), (short)p, 1, 2, 3, 4, 5, 6, 7, 8), "Panel " + p, PanelModel.B9512G, ConnectionState.Online, areas,
                Outputs: new List<OutputState>(),
                Doors: Enumerable.Range(1, 4).Select(n => new DoorState(n, "Door " + n, DoorMode.Locked, T0)).ToList(),
                Devices: Enumerable.Range(1, 4).Select(n => new PanelDevice(PanelDeviceKind.Keypad, n, "1.1.22", true, false, false, 13600)).ToList()));
        }

        return new SiteSnapshot(list, T0, false);
    }

    /// <summary>The same site with one point on one panel changed; every other panel the very same object.</summary>
    public static SiteSnapshot WithOneChange(SiteSnapshot site, int panelIndex, PointStatus status)
    {
        PanelState panel = site.Panels[panelIndex];
        AreaState area = panel.Areas[0];
        PanelState changed = panel with { Areas = new[] { area with { Points = new[] { area.Points[0] with { Status = status } }.Concat(area.Points.Skip(1)).ToList() } }.Concat(panel.Areas.Skip(1)).ToList() };
        var panels = site.Panels.ToList();
        panels[panelIndex] = changed;
        return site with { Panels = panels };
    }

    private static double Fastest(int runs, Action act)
    {
        double best = double.MaxValue;
        for (int i = 0; i < runs; i++)
        {
            var watch = Stopwatch.StartNew();
            act();
            best = Math.Min(best, watch.Elapsed.TotalMilliseconds);
        }

        return best;
    }

    [Theory]
    [InlineData(300, 20.0)]
    [InlineData(600, 40.0)]
    public void One_panel_changing_costs_about_one_panel_on_the_server(int panels, double budgetMs)
    {
        SiteSnapshot site = Site(panels);
        var tracker = new SiteChangeTracker();
        tracker.Take(site);

        int i = 0;
        SiteChange last = null!;
        double ms = Fastest(5, () => last = tracker.Take(site = WithOneChange(site, i++ % panels, PointStatus.Alarm)));

        Assert.Single(last.Changed);
        Assert.Null(last.Order);
        Assert.True(ms < budgetMs, $"Working out one change among {panels} panels took {ms:0.0} ms (budget {budgetMs} ms).");
    }

    [Fact]
    public void One_panel_changing_sends_a_few_kilobytes_and_is_applied_quickly_at_300_panels()
    {
        SiteSnapshot site = Site(300);
        var tracker = new SiteChangeTracker();
        tracker.Take(site);
        SiteSnapshot next = WithOneChange(site, 42, PointStatus.Alarm);
        SiteChange change = tracker.Take(next);

        string packed = Wire.Pack(LinkJson.Write(new SitePanelsMessage(1, 2, T0, false, null, change.Changed, change.Removed, change.Order)));
        SiteSnapshot held = LinkJson.ReadSnapshot(LinkJson.Write(new SnapshotMessage(1, site))).Snapshot!;

        SiteSnapshot applied = held;
        double ms = Fastest(5, () => applied = LinkJson.ReadSitePanels(Wire.Unpack(packed)).ApplyTo(held));

        Assert.True(packed.Length < 5 * 1024, $"The change for one panel was {packed.Length} bytes on the wire (budget 5 KB).");
        Assert.True(ms < 20, $"Applying one panel's change took {ms:0.0} ms (budget 20 ms).");
        Assert.Equal(LinkJson.Content(next), LinkJson.Content(applied));

        // Every panel that did not change is the very object the client held: its screens can skip it.
        Assert.All(Enumerable.Range(0, 300).Where(i => i != 42), i => Assert.Same(held.Panels[i], applied.Panels[i]));
    }

    [Fact]
    public void Added_removed_and_reordered_panels_arrive_as_they_are()
    {
        SiteSnapshot site = Site(5);
        var tracker = new SiteChangeTracker();
        tracker.Take(site);
        SiteSnapshot extra = Site(1, seed: 9);
        SiteSnapshot next = site with { Panels = new[] { extra.Panels[0], site.Panels[3], site.Panels[0], site.Panels[1], site.Panels[2] }, Notice = new SiteNotice("A", "B") };

        SiteChange change = tracker.Take(next);
        SiteSnapshot applied = new SitePanelsMessage(1, 2, T0, false, next.Notice, change.Changed, change.Removed, change.Order).ApplyTo(site);

        Assert.Equal(new[] { site.Panels[4].Id }, change.Removed);
        Assert.Equal(next.Panels.Select(p => p.Id), applied.Panels.Select(p => p.Id));
        Assert.Equal(LinkJson.Content(next), LinkJson.Content(applied));
        Assert.False(tracker.Take(next).Any);
    }

    [Fact]
    public void A_panel_read_again_with_nothing_new_sends_nothing()
    {
        SiteSnapshot site = Site(3);
        var tracker = new SiteChangeTracker();
        tracker.Take(site);

        // A new object with the same content: what a panel's half-minute re-read gives.
        var panels = site.Panels.ToList();
        panels[1] = panels[1] with { };
        Assert.False(tracker.Take(site with { Panels = panels }).Any);
    }

    [Fact]
    public void A_client_follows_the_server_change_by_change_and_catches_up_after_a_missed_one()
    {
        var bus = new Bus();
        var feed = new SiteSource(Site(20));
        using var server = new SiteLinkServer(feed, new NoCommands(), bus.Server);
        var client = new RemoteSiteFeed(bus.AddClient(), "dana", clock: () => DateTimeOffset.Now);
        client.Start(withTimer: false);
        server.Start();
        client.Check();
        Assert.Equal(LinkJson.Content(feed.Current), LinkJson.Content(client.Current));

        feed.Set(WithOneChange(feed.Current, 3, PointStatus.Alarm));
        Assert.Equal(LinkIds.SitePanels, bus.Server.Sent.Last().Id);
        Assert.Equal(LinkJson.Content(feed.Current), LinkJson.Content(client.Current));

        // A change the client never gets: the next one does not fit, so it asks for the whole site.
        bus.Down = true;
        feed.Set(WithOneChange(feed.Current, 4, PointStatus.Alarm));
        bus.Down = false;
        feed.Set(WithOneChange(feed.Current, 5, PointStatus.Alarm));
        Assert.NotEqual(LinkJson.Content(feed.Current), LinkJson.Content(client.Current));

        client.Check();
        Assert.Equal(LinkJson.Content(feed.Current), LinkJson.Content(client.Current));
        client.Dispose();
    }

    [Fact]
    public async Task A_burst_of_changes_goes_out_together()
    {
        var bus = new Bus();
        var feed = new SiteSource(Site(20));
        using var server = new SiteLinkServer(feed, new NoCommands(), bus.Server, sendEvery: TimeSpan.FromMilliseconds(200));
        server.Start();
        int before = bus.Server.Sent.Count;

        for (int i = 0; i < 10; i++) feed.Set(WithOneChange(feed.Current, i, PointStatus.Alarm));
        await Task.Delay(600);

        int sent = bus.Server.Sent.Count - before;
        Assert.InRange(sent, 1, 3);
    }

    [Fact]
    public void Unchanged_panels_stay_the_same_objects_through_the_hub_and_the_device_types()
    {
        var feeds = Enumerable.Range(0, 3).Select(i => new SiteSource(Site(1, seed: 10 + i))).ToList();
        using var hub = new PanelHub(() => T0);
        hub.Configure(feeds.Select((f, i) => new PanelSource(f.Current.Panels[0].Id, "Panel " + i, "key", string.Empty, () => f)).ToList());
        using var kinds = new PointKindFeed(hub, _ => null);

        SiteSnapshot before = kinds.Current;
        feeds[1].Set(WithOneChange(feeds[1].Current, 0, PointStatus.Alarm));
        SiteSnapshot after = kinds.Current;

        Assert.Same(before.Panels[0], after.Panels[0]);
        Assert.NotSame(before.Panels[1], after.Panels[1]);
        Assert.Same(before.Panels[2], after.Panels[2]);
        Assert.Equal(PointStatus.Alarm, after.Panels[1].Areas[0].Points[0].Status);

        // Device types are still worked in for the panel that changed.
        Assert.Equal(PointKind.DoorContact, after.Panels[1].Areas[0].Points[0].Kind);
    }

    /// <summary>A feed a test sets by hand.</summary>
    private sealed class SiteSource : ISiteFeed
    {
        public SiteSource(SiteSnapshot site)
        {
            Current = site;
        }

        public SiteSnapshot Current { get; private set; }

        public event EventHandler<SiteSnapshot>? Changed;

        public void Set(SiteSnapshot site)
        {
            Current = site;
            Changed?.Invoke(this, site);
        }

        public void Start()
        {
        }

        public void Dispose()
        {
        }
    }

    private sealed class NoCommands : IPanelCommands
    {
        public Task<PanelReply> SendAsync(PanelRequest request, CancellationToken cancellationToken) => Task.FromResult(PanelReply.Failed("no"));
    }

    /// <summary>A message bus in memory: delivery at once, on the sender's thread.</summary>
    private sealed class Bus
    {
        private readonly List<End> _clients = new();

        public Bus()
        {
            Server = new End(this, true);
        }

        public End Server { get; }

        public bool Down { get; set; }

        public End AddClient()
        {
            var client = new End(this, false);
            lock (_clients) _clients.Add(client);
            return client;
        }

        public sealed class End : IMessageChannel
        {
            private readonly Bus _bus;
            private readonly bool _isServer;
            private readonly List<(string Id, string Text)> _sent = new();

            public End(Bus bus, bool isServer)
            {
                _bus = bus;
                _isServer = isServer;
            }

            public event EventHandler<LinkMessage>? Received;

            public IReadOnlyList<(string Id, string Text)> Sent
            {
                get
                {
                    lock (_sent) return _sent.ToList();
                }
            }

            public void Send(string id, string text, object? to = null)
            {
                lock (_sent) _sent.Add((id, text));
                if (_bus.Down) return;
                if (!_isServer)
                {
                    _bus.Server.Deliver(id, text, this);
                    return;
                }

                List<End> targets;
                lock (_bus._clients) targets = to is End one ? new List<End> { one } : _bus._clients.ToList();
                foreach (End target in targets) target.Deliver(id, text, null);
            }

            public void Deliver(string id, string text, object? from) => Received?.Invoke(this, new LinkMessage(id, text, from));
        }
    }
}
