using System;
using System.Collections.Generic;
using System.Linq;
using XpIntrusion.Core.Access;
using XpIntrusion.Core.Config;
using XpIntrusion.Core.Events;
using XpIntrusion.Core.Model;
using Xunit;

namespace XpIntrusion.Core.Tests;

public class AccessDirectoryTests
{
    private static readonly Guid Home = new("9c3dc66c-59df-4885-aa06-682f214ca2d7");
    private static readonly Guid Barn = new("11111111-2222-3333-4444-555555555555");
    private static readonly Guid CamA = new("e4b37b36-fff6-49d6-b8b1-4fca99a9c85e");
    private static readonly Guid CamB = new("a0c155d8-0c5e-4d77-8231-01ecfde34828");
    private static readonly Guid CamC = new("c891a984-a757-45da-8772-3debd5e396c2");
    private static readonly Guid Mic = new("0b1c2d3e-0000-0000-0000-000000000001");
    private const string CameraKind = "5135ba21-f1dc-4321-806a-6ce2017343c0";
    private static readonly DateTimeOffset Now = new(2026, 12, 4, 9, 0, 0, TimeSpan.Zero);

    private static string N(Guid id) => id.ToString("N");

    private static string Fqid(Guid camera, string kind = CameraKind) =>
        "{\"ServerId\":{\"Type\":\"XPCORS\",\"Hostname\":\"xprotect-server\",\"Port\":7563,\"Id\":\"88a3249c-9610-4f3d-bd6e-3f76457223e1\",\"Scheme\":\"http\"},"
        + "\"ParentId\":\"88a3249c-9610-4f3d-bd6e-3f76457223e1\",\"ObjectId\":\"" + camera.ToString("D") + "\",\"FolderType\":0,\"Kind\":\"" + kind + "\"}";

    private static string Element(string type, string externalId, params string[] related) =>
        "{\"type\":\"" + type + "\",\"data\":{\"id\":\"" + Guid.NewGuid().ToString("D") + "\",\"name\":\"x\",\"externalId\":\"" + externalId + "\","
        + "\"relatedSurveillanceItems\":[" + string.Join(",", related) + "]}}";

    /// <summary>As the Event Server's access control service answers for a system's elements (shape seen on 2026 R1).</summary>
    private static string Elements(params string[] elements) => "{\"array\":[" + string.Join(",", elements) + "]}";

    [Theory]
    [InlineData("Intrusion - Home", "Home")]
    [InlineData("Intrusion · Home", "Home")]
    [InlineData("intrusion: Barn", "Barn")]
    [InlineData("Home", "Home")]
    [InlineData("  Warehouse East  ", "Warehouse East")]
    [InlineData("Intrusion - ", "Intrusion -")]
    [InlineData("Intrusion Panels", "Intrusion Panels")]
    [InlineData("", "")]
    public void A_panel_is_called_what_its_integration_is_called_less_a_leading_intrusion(string integration, string panel)
    {
        Assert.Equal(panel, AccessDirectory.PanelName(integration));
    }

    [Fact]
    public void The_systems_list_gives_each_integrations_id_and_name()
    {
        Guid id = new("82e5c8a5-b486-4847-b2cc-08d099211729");
        string json = "{\"array\":[{\"id\":\"" + id.ToString("D") + "\",\"name\":\"Intrusion - Home\",\"personalizedLoginSupported\":false},{\"id\":\"not a guid\",\"name\":\"x\"}]}";

        Assert.Equal(new[] { (id, "Intrusion - Home") }, AccessDirectory.ReadSystems(json));
        Assert.Empty(AccessDirectory.ReadSystems("[]"));
        Assert.Throws<FormatException>(() => AccessDirectory.ReadSystems("\"text\""));
    }

    [Fact]
    public void An_integrations_elements_give_its_panels_and_the_cameras_associated_with_each_unit()
    {
        string json = Elements(
            Element("AccessControlServer", "server:" + N(Home)),
            Element("AccessControlUnit", "p:" + N(Home)),
            Element("AccessControlUnit", "a:" + N(Home) + ":1"),
            Element("AccessControlUnit", "a:" + N(Home) + ":1:11", Fqid(CamA)),
            Element("AccessControlUnit", "a:" + N(Home) + ":2:47", Fqid(CamB), Fqid(Mic, "aaaaaaaa-0000-0000-0000-000000000000"), Fqid(CamB)),
            Element("AccessControlStateType", "point.alarm"));

        AccessIntegration read = AccessDirectory.ReadElements(Guid.Empty, "Intrusion - Home", json);

        Assert.Equal(new[] { Home }, read.Panels);
        Assert.Equal(new[] { CamA }, read.Cameras["a:" + N(Home) + ":1:11"]);

        // Only cameras, each once.
        Assert.Equal(new[] { CamB }, read.Cameras["a:" + N(Home) + ":2:47"]);
        Assert.False(read.Cameras.ContainsKey("a:" + N(Home) + ":1"));
    }

    [Fact]
    public void Each_integrations_own_panel_takes_its_name_and_a_new_one_without_units_is_matched_when_it_is_the_only_one()
    {
        var home = new AccessIntegration(Guid.NewGuid(), "Intrusion - Home", new[] { Home }, new Dictionary<string, IReadOnlyList<Guid>>());
        var barn = new AccessIntegration(Guid.NewGuid(), "Barn", Array.Empty<Guid>(), new Dictionary<string, IReadOnlyList<Guid>>());

        // The barn's integration was just made: its configuration has not been read, so it has no units yet.
        IReadOnlyDictionary<Guid, string> names = AccessDirectory.Names(new[] { home, barn }, new[] { Home, Barn });
        Assert.Equal("Home", names[Home]);
        Assert.Equal("Barn", names[Barn]);

        // With two of each unmatched, nothing is guessed.
        var shed = barn with { Id = Guid.NewGuid(), Name = "Shed" };
        Guid third = Guid.NewGuid();
        IReadOnlyDictionary<Guid, string> unsure = AccessDirectory.Names(new[] { home, barn, shed }, new[] { Home, Barn, third });
        Assert.Equal(new[] { Home }, unsure.Keys);

        // A panel listed under More Panels keeps the name given it there.
        var both = home with { Panels = new[] { Home, Barn } };
        Assert.Equal(new[] { Home }, AccessDirectory.Names(new[] { both }, new[] { Home }).Keys);
    }

    [Fact]
    public void Cameras_go_by_settings_key_at_most_two_and_the_servers_go_with_the_panel_when_it_has_none()
    {
        var home = new AccessIntegration(Guid.NewGuid(), "Home", new[] { Home }, new Dictionary<string, IReadOnlyList<Guid>>
        {
            ["a:" + N(Home) + ":1:11"] = new[] { CamA, CamB, CamC },
            ["a:" + N(Home) + ":2"] = new[] { CamC },
            ["server:" + N(Home)] = new[] { CamB },
        });

        IReadOnlyDictionary<string, IReadOnlyList<Guid>> cameras = AccessDirectory.Cameras(new[] { home });
        Assert.Equal(new[] { CamA, CamB }, cameras[ThingSettings.PointKey(Home, 11)]);
        Assert.Equal(new[] { CamC }, cameras[ThingSettings.AreaKey(Home, 2)]);
        Assert.Equal(new[] { CamB }, cameras[ThingSettings.PanelKey(Home)]);

        // The panel unit's own come first.
        var own = home with { Cameras = new Dictionary<string, IReadOnlyList<Guid>>(home.Cameras) { ["p:" + N(Home)] = new[] { CamA } } };
        Assert.Equal(new[] { CamA }, AccessDirectory.Cameras(new[] { own })[ThingSettings.PanelKey(Home)]);
    }

    [Fact]
    public void Linked_cameras_replace_those_of_the_panels_given_and_keep_device_types_and_other_panels()
    {
        ThingSettings start = ThingSettings.Empty
            .With(ThingSettings.PointKey(Home, 11), new ThingSetting(new[] { CamC }, PointKind.Window))
            .With(ThingSettings.PointKey(Home, 12), new ThingSetting(new[] { CamC }))
            .With(ThingSettings.PointKey(Barn, 3), new ThingSetting(new[] { CamC }));

        var linked = new Dictionary<string, IReadOnlyList<Guid>>
        {
            ["a:" + N(Home) + ":1:11"] = new[] { CamA },
            [ThingSettings.AreaKey(Home, 2)] = new[] { CamB },
        };
        ThingSettings next = start.WithLinkedCameras(new[] { Home }, linked);

        Assert.Equal(start.Version + 1, next.Version);
        Assert.Equal(new[] { CamA }, next.Get(ThingSettings.PointKey(Home, 11)).Cameras);
        Assert.Equal(PointKind.Window, next.Get(ThingSettings.PointKey(Home, 11)).DeviceType);
        Assert.Equal(new[] { CamB }, next.Get(ThingSettings.AreaKey(Home, 2)).Cameras);

        // One Access Control gives no cameras has none, and is not kept when nothing else is chosen for it.
        Assert.False(next.Things.ContainsKey(ThingSettings.PointKey(Home, 12)));

        // A panel Access Control was not read for keeps what it has.
        Assert.Equal(new[] { CamC }, next.Get(ThingSettings.PointKey(Barn, 3)).Cameras);

        // Nothing new: the same set, so nothing is saved or sent.
        Assert.Same(next, next.WithLinkedCameras(new[] { Home }, linked));
    }

    [Fact]
    public void Parts_are_called_by_letter_number_and_name_everywhere()
    {
        Assert.Equal("A2 - Warehouse", UnitNames.Area(2, "Warehouse"));
        Assert.Equal("P14 - Loading Dock Door", UnitNames.Point(14, " Loading Dock Door "));
        Assert.Equal("D2 - Front Door", UnitNames.Door(2, "Front Door"));
        Assert.Equal("O3 - Siren", UnitNames.Output(3, "Siren"));

        // Without a name of its own, or with the panel's default text, the letter and number alone.
        Assert.Equal("P9", UnitNames.Point(9, " "));
        Assert.Equal("P9", UnitNames.Point(9, "POINT 9"));
        Assert.Equal("P9", UnitNames.Point(9, "Point9"));
        Assert.Equal("A4", UnitNames.Area(4, "Area 4"));
        Assert.Equal("P9 - Point 10", UnitNames.Point(9, "Point 10"));

        PanelEvent Event(PanelEventKind kind, int area, string areaName, int number, string name) => new(1, Now, kind, Home, "Home", area, areaName, number, name);
        Assert.Equal("Home · A2 - Warehouse · P14 - Loading Dock Door", UnitNames.Where(Event(PanelEventKind.PointAlarm, 2, "Warehouse", 14, "Loading Dock Door")));
        Assert.Equal("Home · A4 - Offices", UnitNames.Where(Event(PanelEventKind.AreaAllOn, 4, "Offices", 0, string.Empty)));
        Assert.Equal("Home · D1 - Front Door", UnitNames.Where(Event(PanelEventKind.DoorUnlocked, 0, string.Empty, 1, "Front Door")));
        Assert.Equal("Home", UnitNames.Where(Event(PanelEventKind.PanelOffline, 0, string.Empty, 0, string.Empty)));
    }
}
