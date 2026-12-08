using System;
using System.Collections.Generic;
using System.Linq;
using XpIntrusion.Core.Access;
using XpIntrusion.Core.Events;
using XpIntrusion.Core.Feed;
using XpIntrusion.Core.Model;
using Xunit;

namespace XpIntrusion.Core.Tests;

public class AccessModelTests
{
    private static readonly Guid PanelId = new Guid("3f1c2a90-5b7e-4d21-9c3a-0a1b2c3d4e01");
    private static readonly string P = PanelId.ToString("N");
    private static readonly DateTimeOffset Now = new DateTimeOffset(2026, 11, 20, 12, 0, 0, TimeSpan.FromHours(-6));

    private static SiteSnapshot Site(ConnectionState connection = ConnectionState.Online, ArmState arm = ArmState.Disarmed, PointStatus point7 = PointStatus.Normal,
        DoorMode door = DoorMode.Locked, bool keypadAnswering = true)
    {
        var area = new AreaState(1, "Shop", arm, 2, new[]
        {
            new PointState(7, "Front Door", PointKind.DoorContact, point7, Now),
            new PointState(8, "Hall Motion", PointKind.Motion, PointStatus.Normal, Now),
        }, Now);
        var panel = new PanelState(PanelId, "Main", PanelModel.B9512G, connection, new[] { area },
            Outputs: new[] { new OutputState(1, "Siren", false, Now) },
            Doors: new[] { new DoorState(1, "Back Door", door, Now) },
            Devices: new[] { new PanelDevice(PanelDeviceKind.Keypad, 1, "1.1.22", keypadAnswering, false, false, null) });
        return new SiteSnapshot(new[] { panel }, Now, false);
    }

    private static AccessUnitState State(SiteSnapshot site, string unit) => AccessModel.States(site).Single(s => s.UnitId == unit);

    [Fact]
    public void A_unit_is_called_by_its_letter_number_and_name_with_its_area_and_panel_as_details()
    {
        IReadOnlyList<AccessUnit> units = AccessModel.Units(Site());
        Dictionary<string, string> Details(AccessUnit u) => u.Details!.ToDictionary(d => d.Key, d => d.Value);

        AccessUnit point = units.Single(u => u.Id.EndsWith(":1:7", StringComparison.Ordinal));
        Assert.Equal("P7 - Front Door", point.Name);
        Assert.Equal(new[] { "Name", "Point", "Area", "Device Type", "Panel" }, point.Details!.Select(d => d.Key).ToArray());
        Assert.Equal("Front Door", Details(point)["Name"]);
        Assert.Equal("7", Details(point)["Point"]);
        Assert.Equal("A1 - Shop", Details(point)["Area"]);

        AccessUnit area = units.Single(u => u.Id == "a:" + P + ":1");
        Assert.Equal("A1 - Shop", area.Name);
        Assert.Equal("Shop", Details(area)["Name"]);
        Assert.Equal("1", Details(area)["Area"]);

        AccessUnit door = units.Single(u => u.Id == "d:" + P + ":1");
        Assert.Equal("D1 - Back Door", door.Name);
        Assert.Equal("Back Door", Details(door)["Name"]);
        AccessUnit panel = units.Single(u => u.Id.StartsWith("p:", StringComparison.Ordinal));
        Assert.Equal("Main", panel.Name);
        Assert.Equal("B9512G", Details(panel)["Model"]);

        // A point the panel has no name for is called by its letter and number and shows no empty Name line.
        var unnamed = Site() with { Panels = new[] { Site().Panels[0] with { Areas = new[] { Site().Panels[0].Areas[0] with { Points = new[] { new PointState(9, " ", PointKind.Motion, PointStatus.Normal, Now) } } } } } };
        AccessUnit nine = AccessModel.Units(unnamed).Single(u => u.Id.EndsWith(":9", StringComparison.Ordinal));
        Assert.Equal("P9", nine.Name);
        Assert.DoesNotContain(nine.Details!, d => d.Key == "Name");

        // An event carries where it happened beside it, each part named as it is everywhere: panel, area, point and who.
        AccessEvent e = AccessModel.EventFor(new PanelEvent(5, Now, PanelEventKind.PointAlarm, PanelId, "Main", 1, "Shop", 7, "Front Door", "Jordan"))!;
        Assert.Equal(new[] { ("Panel", "Main"), ("Area", "A1 - Shop"), ("Point", "P7 - Front Door"), ("By", "Jordan") }, e.Details!.Select(d => (d.Key, d.Value)).ToArray());
    }

    [Fact]
    public void A_state_lists_its_panel_and_where_it_is_but_not_the_name_and_number_shown_above()
    {
        var details = AccessModel.StateDetails(Site());

        var point = details["a:" + P + ":1:7"];
        Assert.Equal(new[] { "Panel", "Area", "Device Type" }, point.Select(d => d.Key).ToArray());
        Assert.Equal(new[] { "Main", "A1 - Shop" }, point.Take(2).Select(d => d.Value).ToArray());

        Assert.Equal(new[] { ("Panel", "Main") }, details["a:" + P + ":1"].Select(d => (d.Key, d.Value)).ToArray());
        Assert.Equal(new[] { ("Panel", "Main") }, details["d:" + P + ":1"].Select(d => (d.Key, d.Value)).ToArray());
        Assert.Equal(new[] { ("Model", "B9512G") }, details["p:" + P].Select(d => (d.Key, d.Value)).ToArray());

        // Every unit XProtect is told a state for has its line here.
        Assert.All(AccessModel.States(Site()), s => Assert.True(details.ContainsKey(s.UnitId), s.UnitId));
    }

    [Fact]
    public void An_alarm_names_its_unit_as_the_unit_is_called()
    {
        PanelEvent Event(PanelEventKind kind, int area, string areaName, int point, string pointName) =>
            new PanelEvent(5, Now, kind, PanelId, "Main", area, areaName, point, pointName, string.Empty);

        Assert.Equal("P7 - Front Door", AccessModel.UnitName(Event(PanelEventKind.PointAlarm, 1, "Shop", 7, "Front Door")));
        Assert.Equal("P9", AccessModel.UnitName(Event(PanelEventKind.PointAlarm, 1, "Shop", 9, " ")));
        Assert.Equal("A1 - Shop", AccessModel.UnitName(Event(PanelEventKind.AreaAllOn, 1, "Shop", 0, string.Empty)));
        Assert.Equal("A2", AccessModel.UnitName(Event(PanelEventKind.AreaAllOn, 2, string.Empty, 0, string.Empty)));
        Assert.Equal("D1 - Back Door", AccessModel.UnitName(Event(PanelEventKind.DoorUnlocked, 0, string.Empty, 1, "Back Door")));
        Assert.Equal("Main", AccessModel.UnitName(Event(PanelEventKind.PanelOffline, 0, string.Empty, 0, string.Empty)));
    }

    [Fact]
    public void Every_part_of_the_panel_is_a_unit_under_the_right_parent_with_ids_that_are_workspace_row_keys()
    {
        IReadOnlyList<AccessUnit> units = AccessModel.Units(Site());

        Assert.Equal(new[]
        {
            ("p:" + P, "Main", "intrusion.panel", ""),
            ("a:" + P + ":1", "A1 - Shop", "intrusion.area", "p:" + P),
            ("a:" + P + ":1:7", "P7 - Front Door", "intrusion.point", "a:" + P + ":1"),
            ("a:" + P + ":1:8", "P8 - Hall Motion", "intrusion.point", "a:" + P + ":1"),
            ("d:" + P + ":1", "D1 - Back Door", "intrusion.door", "p:" + P),
            ("o:" + P + ":1", "O1 - Siren", "intrusion.output", "p:" + P),
            ("v:" + P + ":7001", "Keypad 1", "intrusion.device", "p:" + P),
        }, units.Select(u => (u.Id, u.Name, u.TypeId, u.ParentId)));
    }

    [Fact]
    public void Each_unit_is_listed_with_its_own_picture_a_window_as_a_window_a_keypad_as_a_keypad()
    {
        SiteSnapshot site = Site();
        var withModule = site with
        {
            Panels = new[] { site.Panels[0] with { Devices = site.Panels[0].Devices!.Concat(new[] { new PanelDevice(PanelDeviceKind.DoorController, 1, "1.6.3", true, false, false, null) }).ToList() } },
        };

        Dictionary<string, string> icons = AccessModel.Units(withModule).ToDictionary(u => u.Id, u => u.IconKey);

        Assert.Equal("xpi.point.doorcontact.normal", icons["a:" + P + ":1:7"]);
        Assert.Equal("xpi.point.motion.normal", icons["a:" + P + ":1:8"]);
        Assert.Equal("xpi.device.keypad.normal", icons["v:" + P + ":7001"]);
        Assert.Equal("xpi.device.module.normal", icons["v:" + P + ":8001"]);
        Assert.Equal("xpi.door.normal", icons["d:" + P + ":1"]);
        Assert.Equal("xpi.device.keypad.trouble", State(Site(keypadAnswering: false), "v:" + P + ":7001").IconKey);

        var window = site with { Panels = new[] { site.Panels[0] with { Areas = new[] { site.Panels[0].Areas[0] with { Points = new[] { new PointState(9, "Kitchen", PointKind.Window, PointStatus.Faulted, Now) } } } } } };
        Assert.Equal("xpi.point.window.normal", AccessModel.Units(window).Single(u => u.Id.EndsWith(":9", StringComparison.Ordinal)).IconKey);
        Assert.Equal("xpi.point.window.open", State(window, "a:" + P + ":1:9").IconKey);
    }

    [Fact]
    public void Only_a_door_is_marked_as_a_door_so_only_doors_take_a_door_license()
    {
        Assert.Equal(new[] { "intrusion.door" }, AccessModel.UnitTypes.Where(t => t.IsDoor).Select(t => t.Id));
    }

    [Fact]
    public void Each_unit_shows_the_state_and_picture_it_stands_in()
    {
        Assert.Equal(("point.alarm", "xpi.point.doorcontact.alarm"), (State(Site(arm: ArmState.AllOn, point7: PointStatus.Alarm), "a:" + P + ":1:7").StateTypeId, State(Site(arm: ArmState.AllOn, point7: PointStatus.Alarm), "a:" + P + ":1:7").IconKey));
        Assert.Equal("area.alarm", State(Site(arm: ArmState.AllOn, point7: PointStatus.Alarm), "a:" + P + ":1").StateTypeId);
        Assert.Equal("panel.alarm", State(Site(point7: PointStatus.Alarm), "p:" + P).StateTypeId);
        Assert.Equal(("point.faulted", "xpi.point.doorcontact.open"), (State(Site(point7: PointStatus.Faulted), "a:" + P + ":1:7").StateTypeId, State(Site(point7: PointStatus.Faulted), "a:" + P + ":1:7").IconKey));
        Assert.Equal(("area.parton", "xpi.area.armed"), (State(Site(arm: ArmState.PartOn), "a:" + P + ":1").StateTypeId, State(Site(arm: ArmState.PartOn), "a:" + P + ":1").IconKey));
        Assert.Equal("door.unlocked", State(Site(door: DoorMode.Unlocked), "d:" + P + ":1").StateTypeId);
        Assert.Equal("device.notanswering", State(Site(keypadAnswering: false), "v:" + P + ":7001").StateTypeId);
        Assert.Equal("panel.trouble", State(Site(keypadAnswering: false), "p:" + P).StateTypeId);
        Assert.Equal("output.off", State(Site(), "o:" + P + ":1").StateTypeId);
    }

    [Fact]
    public void A_point_shows_its_kind_of_device_and_only_what_is_in_alarm_pulses()
    {
        SiteSnapshot site = Site(arm: ArmState.AllOn, point7: PointStatus.Alarm);

        Assert.Equal("xpi.point.motion.normal", State(site, "a:" + P + ":1:8").IconKey);
        Assert.True(AccessModel.Pulses(State(site, "a:" + P + ":1:7")));
        Assert.True(AccessModel.Pulses(State(site, "a:" + P + ":1")));
        Assert.False(AccessModel.Pulses(State(site, "a:" + P + ":1:8")));
        Assert.False(AccessModel.Pulses(State(Site(point7: PointStatus.Faulted), "a:" + P + ":1:7")));
        Assert.Equal("xpi.point.doorcontact.alarm.pulse", AccessModel.PulseKey(State(site, "a:" + P + ":1:7").IconKey));
    }

    [Theory]
    [InlineData("Kitchen Window", PointKind.Window)]
    [InlineData("Basement Windows", PointKind.Window)]
    [InlineData("Window Glass Break", PointKind.GlassBreak)]
    [InlineData("Window Motion", PointKind.Motion)]
    public void A_window_is_guessed_from_its_name(string name, PointKind kind)
    {
        Assert.Equal(kind, PointKinds.Guess(name));
        Assert.Equal("Window", PointKinds.Name(PointKind.Window));
        Assert.Equal(ItemIcon.Window, PointKinds.Icon(PointKind.Window));
    }

    [Fact]
    public void While_the_panel_is_not_connected_its_parts_are_not_known()
    {
        SiteSnapshot site = Site(ConnectionState.Offline, point7: PointStatus.Alarm);

        Assert.Equal("panel.offline", State(site, "p:" + P).StateTypeId);
        Assert.All(AccessModel.States(site).Where(s => !s.UnitId.StartsWith("p:", StringComparison.Ordinal)), s => Assert.Equal(AccessModel.UnknownStateId, s.StateTypeId));
    }

    [Fact]
    public void No_two_elements_of_the_configuration_share_an_id()
    {
        // XProtect refused "More than one ACElement has the id: 'area.allon'" when a state and a command shared it.
        IReadOnlyList<string> ids = AccessModel.ElementIds(Site());

        Assert.Empty(ids.GroupBy(i => i).Where(g => g.Count() > 1).Select(g => g.Key));
        Assert.Contains("command.area.allon", ids);
        Assert.Contains("area.allon", ids);
    }

    [Fact]
    public void Every_state_a_unit_can_show_has_a_picture_and_every_state_id_is_unique()
    {
        var ids = AccessModel.UnitTypes.SelectMany(t => t.States).Select(s => s.Id).Concat(new[] { AccessModel.UnknownStateId }).ToList();
        Assert.Equal(ids.Count, ids.Distinct().Count());
        Assert.All(AccessModel.UnitTypes.SelectMany(t => t.Commands).GroupBy(c => c.Id), g => Assert.Single(g));
    }

    [Fact]
    public void A_command_asks_the_panel_what_the_workspace_would_and_refuses_what_does_not_apply()
    {
        (PanelRequest? arm, string _) = AccessModel.Command(Site(), "a:" + P + ":1", "command.area.allon");
        Assert.Equal((PanelAction.AllOnDelay, PanelId, 1), (arm!.Action, arm.PanelId, arm.Areas.Single()));

        (PanelRequest? bypass, string _) = AccessModel.Command(Site(), "a:" + P + ":1:7", "command.point.bypass");
        Assert.Equal((PanelAction.Bypass, 7), (bypass!.Action, bypass.Points.Single()));

        (PanelRequest? unlock, string _) = AccessModel.Command(Site(), "d:" + P + ":1", "command.door.unlock");
        Assert.Equal((PanelAction.DoorUnlock, 1), (unlock!.Action, unlock.DoorNumbers.Single()));

        (PanelRequest? none, string why) = AccessModel.Command(Site(), "a:" + P + ":1", "command.area.disarm");
        Assert.Null(none);
        Assert.Equal("A1 - Shop is already disarmed.", why);

        // The whole menu: the panel arms and disarms every area; an area can also be armed with no delay.
        Assert.Equal(PanelAction.AllOnDelay, AccessModel.Command(Site(), "p:" + P, "command.panel.armall").Request!.Action);
        Assert.Equal("Every area is already disarmed.", AccessModel.Command(Site(), "p:" + P, "command.panel.disarmall").Refusal);
        Assert.Equal(PanelAction.PartOnInstant, AccessModel.Command(Site(), "a:" + P + ":1", "command.area.partoninstant").Request!.Action);
        Assert.Equal("A1 - Shop is already armed. Disarm it first.", AccessModel.Command(Site(arm: ArmState.AllOn), "a:" + P + ":1", "command.area.allon").Refusal);
        Assert.Equal("P7 - Front Door is not bypassed.", AccessModel.Command(Site(), "a:" + P + ":1:7", "command.point.unbypass").Refusal);
        Assert.Equal("D1 - Back Door is locked.", AccessModel.Command(Site(), "d:" + P + ":1", "command.door.lock").Refusal);
        Assert.Equal(new[] { "Disarm", "All On", "Part On", "All On · Instant", "Part On · Instant", "Silence Bells", "Reset Sensors", "Clear Alarm Memory" },
            AccessModel.TypeOf(MapItemKind.Area).Commands.OrderBy(c => c.Order).Select(c => c.Name));

        Assert.Equal("The panel is not connected.", AccessModel.Command(Site(ConnectionState.Offline), "a:" + P + ":1", "command.area.allon").Refusal);
        Assert.Equal("This command is not known.", AccessModel.Command(Site(), "a:" + P + ":1", "command.area.explode").Refusal);
    }

    [Fact]
    public void An_event_lands_on_the_unit_it_happened_to()
    {
        AccessEvent? Of(PanelEventKind kind, int area, int number) =>
            AccessModel.EventFor(new PanelEvent(12, Now, kind, PanelId, "Main", area, "Shop", number, "x", "Dana"));

        Assert.Equal(("e12", "event.PointAlarm", "a:" + P + ":1:7", "Point Alarm · By Dana"), (Of(PanelEventKind.PointAlarm, 1, 7)!.Id, Of(PanelEventKind.PointAlarm, 1, 7)!.EventTypeId, Of(PanelEventKind.PointAlarm, 1, 7)!.UnitId, Of(PanelEventKind.PointAlarm, 1, 7)!.Message));
        Assert.Equal("a:" + P + ":1", Of(PanelEventKind.AreaAllOn, 1, 0)!.UnitId);
        Assert.Equal("d:" + P + ":1", Of(PanelEventKind.DoorUnlocked, 0, 1)!.UnitId);
        Assert.Equal("v:" + P + ":7001", Of(PanelEventKind.DeviceTrouble, 0, 7001)!.UnitId);
        Assert.Equal("p:" + P, Of(PanelEventKind.PanelOffline, 0, 0)!.UnitId);

        // Every kind of event belongs to exactly one kind of unit.
        Assert.Equal(EventCatalog.All.Select(e => e.Kind).OrderBy(k => k), AccessModel.UnitTypes.SelectMany(t => t.Events).OrderBy(k => k));
    }
}
