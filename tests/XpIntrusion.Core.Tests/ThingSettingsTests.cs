using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using XpIntrusion.Core.Config;
using XpIntrusion.Core.Link;
using XpIntrusion.Core.Model;
using Xunit;

namespace XpIntrusion.Core.Tests;

public class ThingSettingsTests
{
    private static readonly Guid Panel = new Guid("3f1c2a90-5b7e-4d21-9c3a-0a1b2c3d4e01");
    private static readonly string P = Panel.ToString("N");
    private static readonly Guid Cam1 = new Guid("11111111-1111-1111-1111-111111111111");
    private static readonly Guid Cam2 = new Guid("22222222-2222-2222-2222-222222222222");
    private static readonly Guid Cam3 = new Guid("33333333-3333-3333-3333-333333333333");

    [Fact]
    public void Workspace_row_keys_name_things_and_a_point_is_kept_by_its_panel_and_number_only()
    {
        Assert.Equal("p:" + P, ThingSettings.KeyOf("p:" + P));
        Assert.Equal("a:" + P + ":2", ThingSettings.KeyOf("a:" + P + ":2"));
        Assert.Equal("pt:" + P + ":14", ThingSettings.KeyOf("a:" + P + ":2:14"));
        Assert.Equal("pt:" + P + ":14", ThingSettings.KeyOf("a:" + P + ":3:14"));
        Assert.Equal("d:" + P + ":1", ThingSettings.KeyOf("d:" + P + ":1"));
        Assert.Equal("v:" + P + ":7001", ThingSettings.KeyOf("v:" + P + ":7001"));
        Assert.Equal(ThingKind.Output, ThingSettings.KindOf("o:" + P + ":3"));

        // Headings and anything that is not a key name nothing.
        Assert.Null(ThingSettings.KeyOf("dg:" + P));
        Assert.Null(ThingSettings.KeyOf("vg:" + P));
        Assert.Null(ThingSettings.KeyOf("a:nope:1"));
        Assert.Null(ThingSettings.KeyOf(null));
    }

    [Fact]
    public void A_change_makes_a_new_version_and_an_empty_setting_removes_the_thing()
    {
        ThingSettings one = ThingSettings.Empty.With("a:" + P + ":2:14", new ThingSetting(new[] { Cam1, Cam1, Guid.Empty }, PointKind.Window));
        Assert.Equal((1L, 1), (one.Version, one.Count));
        Assert.Equal(new[] { Cam1 }, one.Get("a:" + P + ":9:14").Cameras);
        Assert.Equal(PointKind.Window, one.Get("a:" + P + ":2:14").DeviceType);

        ThingSettings two = one.With("a:" + P + ":2:14", ThingSetting.None);
        Assert.Equal((2L, 0), (two.Version, two.Count));
        Assert.True(two.Get("a:" + P + ":2:14").IsEmpty);
    }

    [Fact]
    public void What_cannot_be_kept_is_refused_in_words()
    {
        Assert.Equal("Only a point has a device type.", ThingSettings.Problem("d:" + P + ":1", new ThingSetting(Array.Empty<Guid>(), PointKind.Window)));
        Assert.Equal("At most 2 cameras go with one thing.", ThingSettings.Problem("p:" + P, new ThingSetting(new[] { Cam1, Cam2, Cam3 })));
        Assert.StartsWith("Settings can only be kept for", ThingSettings.Problem("dg:" + P, ThingSetting.None));
        Assert.Throws<ArgumentException>(() => ThingSettings.Empty.With("dg:" + P, new ThingSetting(new[] { Cam1 })));
        Assert.Equal(string.Empty, ThingSettings.Problem("a:" + P + ":1:3", new ThingSetting(new[] { Cam1, Cam2 }, PointKind.Motion)));
    }

    [Fact]
    public void The_most_specific_choice_of_cameras_wins()
    {
        ThingSettings s = ThingSettings.Empty
            .With("p:" + P, new ThingSetting(new[] { Cam3 }))
            .With("a:" + P + ":2", new ThingSetting(new[] { Cam2 }))
            .With("a:" + P + ":2:14", new ThingSetting(new[] { Cam1, Cam2 }))
            .With("a:" + P + ":2:15", new ThingSetting(Array.Empty<Guid>(), PointKind.Motion));

        Assert.Equal(new[] { Cam1, Cam2 }, s.CamerasFor(Panel, ThingKind.Point, 2, 14));
        Assert.Equal(new[] { Cam2 }, s.CamerasFor(Panel, ThingKind.Point, 2, 15));
        Assert.Equal(new[] { Cam3 }, s.CamerasFor(Panel, ThingKind.Point, 0, 15));
        Assert.Equal(new[] { Cam2 }, s.CamerasFor(Panel, ThingKind.Area, 2, 0));
        Assert.Equal(new[] { Cam3 }, s.CamerasFor(Panel, ThingKind.Door, 0, 1));
        Assert.Equal(new[] { Cam3 }, s.CamerasFor(Panel, ThingKind.Panel, 0, 0));
        Assert.Empty(ThingSettings.Empty.CamerasFor(Panel, ThingKind.Point, 2, 14));
    }

    [Fact]
    public void Device_types_are_given_by_point_number_for_the_point_kind_feed()
    {
        ThingSettings s = ThingSettings.Empty
            .With("a:" + P + ":2:14", new ThingSetting(Array.Empty<Guid>(), PointKind.Window))
            .With("a:" + P + ":1:3", new ThingSetting(new[] { Cam1 }));

        Assert.Equal(new Dictionary<int, PointKind> { [14] = PointKind.Window }, s.KindsFor(Panel));
        Assert.Null(s.KindsFor(Guid.NewGuid()));
    }

    [Fact]
    public void Settings_survive_the_trip_as_text_and_the_file()
    {
        ThingSettings s = ThingSettings.Empty
            .With("a:" + P + ":2:14", new ThingSetting(new[] { Cam1, Cam2 }, PointKind.Window))
            .With("d:" + P + ":1", new ThingSetting(new[] { Cam3 }));

        ThingSettings back = ThingSettings.FromJson(s.ToJson());
        Assert.Equal(s.Version, back.Version);
        Assert.Equal(s.Things.Keys.OrderBy(k => k), back.Things.Keys.OrderBy(k => k));
        Assert.True(back.Get("pt:" + P + ":14").SameAs(s.Get("pt:" + P + ":14")));

        string folder = Path.Combine(Path.GetTempPath(), "xpi-settings-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new SettingsStore(folder);
            Assert.False(store.Exists);
            Assert.Same(ThingSettings.Empty, store.Load());
            store.Save(s);
            store.Save(s.With("p:" + P, new ThingSetting(new[] { Cam1 })));
            ThingSettings loaded = store.Load();
            Assert.Equal((3L, 3), (loaded.Version, loaded.Count));
            Assert.False(File.Exists(store.FilePath + ".new"));
        }
        finally
        {
            if (Directory.Exists(folder)) Directory.Delete(folder, true);
        }
    }

    [Fact]
    public void Unknown_or_broken_entries_in_kept_text_are_left_out()
    {
        string text = "{\"version\":\"5\",\"things\":[{\"key\":\"dg:" + P + "\",\"cameras\":[\"" + Cam1 + "\"]},"
            + "{\"key\":\"d:" + P + ":1\",\"cameras\":[],\"deviceType\":\"Window\"},"
            + "{\"key\":\"a:" + P + ":2\",\"cameras\":[\"not a guid\",\"" + Cam2 + "\"],\"deviceType\":\"Teleporter\"}]}";

        ThingSettings s = ThingSettings.FromJson(text);

        Assert.Equal(5L, s.Version);
        Assert.Equal(new[] { "a:" + P + ":2" }, s.Things.Keys);
        Assert.Equal(new[] { Cam2 }, s.Get("a:" + P + ":2").Cameras);
    }

    [Fact]
    public async Task A_client_gets_the_settings_changes_one_thing_and_every_client_hears_of_it()
    {
        string folder = Path.Combine(Path.GetTempPath(), "xpi-settings-" + Guid.NewGuid().ToString("N"));
        try
        {
            var wire = new Wire();
            var store = new SettingsStore(folder);
            var logged = new List<string>();
            using var server = new SettingsLinkServer(store, ThingSettings.Empty.With("p:" + P, new ThingSetting(new[] { Cam3 })), wire.Server,
                (message, user) => user == "admin", (text, ex) => logged.Add(text));
            server.Start();
            using var client = new RemoteSettings(wire.Client, () => "admin", every: TimeSpan.FromHours(1));

            client.Ask();
            Assert.Equal(new[] { Cam3 }, client.Current.CamerasFor(Panel, ThingKind.Door, 0, 1));

            int heard = 0;
            client.Changed += (s, e) => heard++;
            string answer = await client.ChangeAsync("a:" + P + ":2:14", new ThingSetting(new[] { Cam1 }, PointKind.Window), CancellationToken.None);

            Assert.Equal(string.Empty, answer);
            Assert.Equal(1, heard);
            Assert.Equal(PointKind.Window, client.Current.Get("a:" + P + ":2:14").DeviceType);
            Assert.Equal(2L, store.Load().Version);
            Assert.Equal(new[] { "Settings changed for a point." }, logged);

            // Asked again with the version it has, the server has nothing to send.
            int before = wire.ToClient;
            client.Ask();
            Assert.Equal(before, wire.ToClient);
        }
        finally
        {
            if (Directory.Exists(folder)) Directory.Delete(folder, true);
        }
    }

    [Fact]
    public async Task Cameras_linked_in_access_control_reach_every_client_and_a_client_cannot_change_them()
    {
        string folder = Path.Combine(Path.GetTempPath(), "xpi-settings-" + Guid.NewGuid().ToString("N"));
        try
        {
            var wire = new Wire();
            var store = new SettingsStore(folder);
            using var server = new SettingsLinkServer(store, ThingSettings.Empty, wire.Server, (message, user) => user == "admin");
            server.Start();
            using var client = new RemoteSettings(wire.Client, () => "admin", every: TimeSpan.FromHours(1));
            client.Ask();

            var linked = new Dictionary<string, IReadOnlyList<Guid>> { ["a:" + P + ":2:14"] = new[] { Cam1 } };
            Assert.True(server.TakeLinkedCameras(new[] { Panel }, linked));
            Assert.False(server.TakeLinkedCameras(new[] { Panel }, linked));
            Assert.Equal(new[] { Cam1 }, client.Current.CamerasFor(Panel, ThingKind.Point, 2, 14));
            Assert.Equal(new[] { Cam1 }, store.Load().Get("a:" + P + ":2:14").Cameras);
            Assert.True(server.CamerasAreLinked("p:" + P));

            // A point's device type is still chosen in the Intrusion tab; the cameras that come with the change are not taken.
            Assert.Equal(string.Empty, await client.ChangeAsync("a:" + P + ":2:14", new ThingSetting(new[] { Cam2 }, PointKind.Window), CancellationToken.None));
            Assert.Equal(new[] { Cam1 }, client.Current.Get("a:" + P + ":2:14").Cameras);
            Assert.Equal(PointKind.Window, client.Current.Get("a:" + P + ":2:14").DeviceType);
        }
        finally
        {
            if (Directory.Exists(folder)) Directory.Delete(folder, true);
        }
    }

    [Fact]
    public async Task A_change_from_someone_not_allowed_or_that_cannot_be_kept_is_refused_and_nothing_changes()
    {
        string folder = Path.Combine(Path.GetTempPath(), "xpi-settings-" + Guid.NewGuid().ToString("N"));
        try
        {
            var wire = new Wire();
            var store = new SettingsStore(folder);
            using var server = new SettingsLinkServer(store, ThingSettings.Empty, wire.Server, (message, user) => user == "admin");
            server.Start();
            using var client = new RemoteSettings(wire.Client, () => "operator", every: TimeSpan.FromHours(1));

            Assert.Equal("Only an XProtect administrator can change these settings.",
                await client.ChangeAsync("p:" + P, new ThingSetting(new[] { Cam1 }), CancellationToken.None));
            Assert.Equal("Only a point has a device type.",
                await client.ChangeAsync("p:" + P, new ThingSetting(Array.Empty<Guid>(), PointKind.Window), CancellationToken.None));
            Assert.False(store.Exists);
            Assert.Equal(0L, server.Current.Version);
        }
        finally
        {
            if (Directory.Exists(folder)) Directory.Delete(folder, true);
        }
    }

    [Fact]
    public async Task Local_settings_change_at_once_for_the_demo()
    {
        var local = new LocalSettings();
        int heard = 0;
        local.Changed += (s, e) => heard++;

        Assert.Equal(string.Empty, await local.ChangeAsync("o:" + P + ":1", new ThingSetting(new[] { Cam2 }), CancellationToken.None));
        Assert.Equal(new[] { Cam2 }, local.Current.CamerasFor(Panel, ThingKind.Output, 0, 1));
        Assert.Equal(1, heard);
        Assert.Equal("Only a point has a device type.", await local.ChangeAsync("o:" + P + ":1", new ThingSetting(Array.Empty<Guid>(), PointKind.Smoke), CancellationToken.None));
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

        public int ToClient { get; set; }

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
                if (_isServer) _wire.ToClient++;
                other.Received?.Invoke(other, new LinkMessage(id, text, _isServer ? null : this));
            }
        }
    }
}
