using System;
using System.Collections.Generic;
using System.Linq;
using XpIntrusion.Core.Access;
using XpIntrusion.Core.Model;
using Xunit;

namespace XpIntrusion.Core.Tests;

public class SourceColumnsTextTests
{
    private static readonly Guid Publisher = new("8f6a2c41-3b7d-4e95-a0c2-6d1f4b8e7a35");
    private static readonly Guid PanelId = new("3f1c2a90-5b7e-4d21-9c3a-0a1b2c3d4e01");
    private static readonly string P = PanelId.ToString("N");
    private static readonly DateTimeOffset Now = new(2026, 12, 8, 12, 0, 0, TimeSpan.FromHours(-6));

    private static SiteSnapshot Site(string panelName = "Main")
    {
        var area = new AreaState(1, "Shop", ArmState.Disarmed, 2, new[]
        {
            new PointState(7, "Front Door", PointKind.DoorContact, PointStatus.Normal, Now),
        }, Now);
        var panel = new PanelState(PanelId, panelName, PanelModel.B9512G, ConnectionState.Online, new[] { area },
            Doors: new[] { new DoorState(1, "Back Door", DoorMode.Locked, Now) });
        return new SiteSnapshot(new[] { panel }, Now, false);
    }

    private static AccessIntegration Integration(params (string Unit, Guid XProtect)[] units) =>
        new(Guid.NewGuid(), "Main", Array.Empty<Guid>(), new Dictionary<string, IReadOnlyList<Guid>>(), units.ToDictionary(u => u.Unit, u => u.XProtect));

    private static Dictionary<Guid, string> Lines(string text) =>
        text.Split('\n').Skip(3).Where(l => l.Length > 0).ToDictionary(l => Guid.Parse(l.Substring(0, l.IndexOf('|'))), l => l.Substring(l.IndexOf('|') + 1));

    [Fact]
    public void Points_and_areas_get_panel_and_area_others_the_panel()
    {
        Guid panel = Guid.NewGuid(), area = Guid.NewGuid(), point = Guid.NewGuid(), door = Guid.NewGuid();
        string text = SourceColumnsText.Write(Publisher, Site(), new[]
        {
            Integration(("p:" + P, panel), ("a:" + P + ":1", area), ("a:" + P + ":1:7", point), ("d:" + P + ":1", door)),
        });

        Assert.StartsWith("v1\n" + Publisher + "\nPanel|Area\n", text);
        var lines = Lines(text);
        string areaName = UnitNames.Area(1, "Shop");
        Assert.Equal("Main|" + areaName, lines[point]);
        Assert.Equal("Main|" + areaName, lines[area]);
        Assert.Equal("Main|", lines[panel]);
        Assert.Equal("Main|", lines[door]);
    }

    [Fact]
    public void Units_XProtect_has_no_id_for_are_left_out()
    {
        Guid point = Guid.NewGuid();
        var lines = Lines(SourceColumnsText.Write(Publisher, Site(), new[] { Integration(("a:" + P + ":1:7", point)) }));
        Assert.Single(lines);
        Assert.True(lines.ContainsKey(point));
    }

    [Fact]
    public void A_separator_in_a_name_is_escaped()
    {
        Guid point = Guid.NewGuid();
        var lines = Lines(SourceColumnsText.Write(Publisher, Site("North|South"), new[] { Integration(("a:" + P + ":1:7", point)) }));
        Assert.StartsWith("North\\|South|", lines[point]);
    }

    [Fact]
    public void No_site_yet_is_just_the_titles() =>
        Assert.Equal("v1\n" + Publisher + "\nPanel|Area\n", SourceColumnsText.Write(Publisher, null, Array.Empty<AccessIntegration>()));
}
