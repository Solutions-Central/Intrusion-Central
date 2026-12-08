using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using XpIntrusion.Core.Config;
using XpIntrusion.Core.Events;
using XpIntrusion.Core.Link;
using XpIntrusion.Core.Model;
using Xunit;

namespace XpIntrusion.Core.Tests;

/// <summary>Motion detectors' Faulted and Restored events: off by default, switched per point in the Management Client.</summary>
public class FaultedEventsTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 8, 14, 0, 0, TimeSpan.FromHours(-5));
    private static readonly Guid PanelId = new("11111111-2222-3333-4444-555555555555");

    private static SiteSnapshot Site(params PointState[] points) =>
        new(new[] { new PanelState(PanelId, "Demo Panel", PanelModel.B9512G, ConnectionState.Online,
            new[] { new AreaState(2, "Warehouse", ArmState.Disarmed, points.Length, points, null) }) }, T0, false);

    private static PointState Motion(PointStatus status) => new(12, "Dock Motion East", PointKind.Other, status, null);

    private static PointState Door(PointStatus status) => new(14, "Loading Dock Door", PointKind.Other, status, null);

    private static IReadOnlyList<PanelEvent> Kept(SiteSnapshot before, SiteSnapshot after, ThingSettings settings) =>
        FaultedEvents.Filter(EventDeriver.Between(before, after, T0), before, after, settings);

    [Fact]
    public void A_motion_detector_faulting_and_restoring_at_rest_keeps_nothing()
    {
        Assert.Empty(Kept(Site(Motion(PointStatus.Normal)), Site(Motion(PointStatus.Faulted)), ThingSettings.Empty));
        Assert.Empty(Kept(Site(Motion(PointStatus.Faulted)), Site(Motion(PointStatus.Normal)), ThingSettings.Empty));
    }

    [Theory]
    [InlineData(PointStatus.Alarm, PointStatus.Normal, PanelEventKind.PointRestored)]
    [InlineData(PointStatus.Alarm, PointStatus.Faulted, PanelEventKind.PointFaulted)]
    [InlineData(PointStatus.Trouble, PointStatus.Normal, PanelEventKind.PointRestored)]
    [InlineData(PointStatus.Bypassed, PointStatus.Faulted, PanelEventKind.PointFaulted)]
    [InlineData(PointStatus.Faulted, PointStatus.Alarm, PanelEventKind.PointAlarm)]
    [InlineData(PointStatus.Normal, PointStatus.Bypassed, PanelEventKind.PointBypassed)]
    public void What_ends_or_is_an_alarm_trouble_or_bypass_is_always_kept_for_a_motion_detector(PointStatus from, PointStatus to, PanelEventKind kind)
    {
        PanelEvent e = Assert.Single(Kept(Site(Motion(from)), Site(Motion(to)), ThingSettings.Empty));
        Assert.Equal(kind, e.Kind);
    }

    [Fact]
    public void A_door_contact_keeps_its_events_and_a_motion_detector_turned_on_keeps_its()
    {
        Assert.Equal(PanelEventKind.PointFaulted, Assert.Single(Kept(Site(Door(PointStatus.Normal)), Site(Door(PointStatus.Faulted)), ThingSettings.Empty)).Kind);

        ThingSettings on = ThingSettings.Empty.With(ThingSettings.PointKey(PanelId, 12), new ThingSetting(Array.Empty<Guid>(), null, true));
        Assert.Equal(PanelEventKind.PointFaulted, Assert.Single(Kept(Site(Motion(PointStatus.Normal)), Site(Motion(PointStatus.Faulted)), on)).Kind);
        Assert.Equal(PanelEventKind.PointRestored, Assert.Single(Kept(Site(Motion(PointStatus.Faulted)), Site(Motion(PointStatus.Normal)), on)).Kind);

        // A door turned off, and a point chosen to be a motion detector though its name does not say so.
        ThingSettings off = ThingSettings.Empty.With(ThingSettings.PointKey(PanelId, 14), new ThingSetting(Array.Empty<Guid>(), null, false));
        Assert.Empty(Kept(Site(Door(PointStatus.Normal)), Site(Door(PointStatus.Faulted)), off));
        ThingSettings chosen = ThingSettings.Empty.With(ThingSettings.PointKey(PanelId, 14), new ThingSetting(Array.Empty<Guid>(), PointKind.Motion));
        Assert.Empty(Kept(Site(Door(PointStatus.Normal)), Site(Door(PointStatus.Faulted)), chosen));
    }

    [Fact]
    public void Only_the_events_left_out_are_left_out_and_nothing_else_is_touched()
    {
        SiteSnapshot before = Site(Motion(PointStatus.Normal), Door(PointStatus.Normal));
        SiteSnapshot after = Site(Motion(PointStatus.Faulted), Door(PointStatus.Faulted));
        IReadOnlyList<PanelEvent> all = EventDeriver.Between(before, after, T0);

        IReadOnlyList<PanelEvent> kept = FaultedEvents.Filter(all, before, after, ThingSettings.Empty);
        Assert.Equal(new[] { 14 }, kept.Select(e => e.PointNumber));

        // With nothing to leave out, the very same list comes back.
        Assert.Same(all, FaultedEvents.Filter(all, before, after, ThingSettings.Empty.With(ThingSettings.PointKey(PanelId, 12), new ThingSetting(Array.Empty<Guid>(), null, true))));
    }

    [Fact]
    public void The_choice_survives_the_file_and_is_only_for_points()
    {
        string key = ThingSettings.PointKey(PanelId, 12);
        ThingSettings settings = ThingSettings.Empty.With(key, new ThingSetting(Array.Empty<Guid>(), null, true))
            .With(ThingSettings.PointKey(PanelId, 14), new ThingSetting(Array.Empty<Guid>(), PointKind.DoorContact, false));
        ThingSettings back = ThingSettings.FromJson(settings.ToJson());

        Assert.True(back.Get(key).FaultEvents);
        Assert.False(back.Get(ThingSettings.PointKey(PanelId, 14)).FaultEvents);
        Assert.Null(ThingSettings.FromJson(ThingSettings.Empty.With(key, new ThingSetting(Array.Empty<Guid>(), PointKind.Window)).ToJson()).Get(key).FaultEvents);
        Assert.Equal("Only a point has Faulted and Restored events to switch on or off.",
            ThingSettings.Problem(ThingSettings.PanelKey(PanelId), new ThingSetting(Array.Empty<Guid>(), null, false)));

        // A setting that only says "the default" is no setting at all.
        Assert.Equal(0, ThingSettings.Empty.With(key, new ThingSetting(Array.Empty<Guid>(), null, null)).Count);
    }

    [Fact]
    public void The_page_ticks_follow_the_kind_and_only_what_changed_is_sent()
    {
        SiteSnapshot site = Site(Motion(PointStatus.Normal), Door(PointStatus.Normal));
        List<PointEventRow> rows = PointEventRows.For(site.Panels[0], ThingSettings.Empty);
        PointEventRow motion = rows.Single(r => r.Number == 12);
        PointEventRow door = rows.Single(r => r.Number == 14);

        Assert.False(motion.Kept);
        Assert.True(door.Kept);
        Assert.Equal(new[] { 12 }, PointEventRows.Shown(rows, motionOnly: true, find: null).Select(r => r.Number));
        Assert.Equal(new[] { 14 }, PointEventRows.Shown(rows, motionOnly: false, find: "loading").Select(r => r.Number));
        Assert.Equal("1 motion detector · 0 with events on", PointEventRows.Count(PointEventRows.Shown(rows, true, null), true));
        Assert.Empty(PointEventRows.Changes(rows, ThingSettings.Empty));

        // Ticking a motion detector is a choice; unticking it again is the default, so nothing is chosen.
        motion.SetKept(true);
        Assert.Equal(true, motion.Choice);
        motion.SetKept(false);
        Assert.Null(motion.Choice);
        Assert.False(motion.IsChanged);

        // A door made a motion detector loses its events with the default; one ticked by hand keeps the tick.
        door.SetKind(PointKind.Motion);
        Assert.False(door.Kept);
        motion.SetKept(true);
        motion.SetKind(PointKind.DoorContact);
        Assert.True(motion.Kept);
        Assert.Null(motion.Choice);

        List<KeyValuePair<string, ThingSetting>> changes = PointEventRows.Changes(rows, ThingSettings.Empty);
        Assert.Equal(new[] { ThingSettings.PointKey(PanelId, 12), ThingSettings.PointKey(PanelId, 14) }, changes.Select(c => c.Key));
        Assert.Equal(PointKind.Motion, changes[1].Value.DeviceType);
    }

    [Fact]
    public async Task Saving_several_points_is_one_change_and_a_one_thing_change_leaves_the_choice_alone()
    {
        string folder = Path.Combine(Path.GetTempPath(), "xpi-faulted-" + Guid.NewGuid().ToString("N"));
        try
        {
            var wire = new Wire();
            var store = new SettingsStore(folder);
            var logged = new List<string>();
            using var server = new SettingsLinkServer(store, ThingSettings.Empty.AtVersion(5), wire.Server, (message, user) => user == "admin", (text, ex) => logged.Add(text));
            server.Start();
            using var client = new RemoteSettings(wire.Client, () => "admin", every: TimeSpan.FromHours(1));
            client.Ask();

            string a = ThingSettings.PointKey(PanelId, 12), b = ThingSettings.PointKey(PanelId, 13);
            var changes = new List<KeyValuePair<string, ThingSetting>>
            {
                new(a, new ThingSetting(Array.Empty<Guid>(), null, true)),
                new(b, new ThingSetting(Array.Empty<Guid>(), PointKind.Motion, null)),
            };
            Assert.Equal(string.Empty, await client.ChangeManyAsync(changes, CancellationToken.None));
            Assert.Equal(6L, store.Load().Version);
            Assert.True(client.Current.Get(a).FaultEvents);
            Assert.Equal(PointKind.Motion, client.Current.Get(b).DeviceType);
            Assert.Contains("Settings changed for 2 things.", logged);

            // The Smart Client's Settings dialog sends cameras and device type only: the events choice stays.
            Assert.Equal(string.Empty, await client.ChangeAsync(a, new ThingSetting(Array.Empty<Guid>(), PointKind.Window), CancellationToken.None));
            Assert.True(client.Current.Get(a).FaultEvents);
            Assert.Equal(PointKind.Window, client.Current.Get(a).DeviceType);

            // Someone not allowed changes nothing at all.
            using var other = new RemoteSettings(wire.Client, () => "operator", every: TimeSpan.FromHours(1));
            Assert.Equal("Only an XProtect administrator can change these settings.", await other.ChangeManyAsync(changes, CancellationToken.None));
            Assert.Equal(PointKind.Window, server.Current.Get(a).DeviceType);
        }
        finally
        {
            if (Directory.Exists(folder)) Directory.Delete(folder, true);
        }
    }

    private sealed class Wire
    {
        public Wire()
        {
            Server = new End(this, true);
            Client = new End(this, false);
        }

        public End Server { get; }

        public End Client { get; }

        public sealed class End : IMessageChannel
        {
            private readonly Wire _wire;
            private readonly bool _isServer;

            public End(Wire wire, bool isServer)
            {
                _wire = wire;
                _isServer = isServer;
            }

            public event EventHandler<LinkMessage>? Received;

            public void Send(string id, string text, object? to = null)
            {
                End other = _isServer ? _wire.Client : _wire.Server;
                other.Received?.Invoke(other, new LinkMessage(id, text, _isServer ? null : this));
            }
        }
    }
}
