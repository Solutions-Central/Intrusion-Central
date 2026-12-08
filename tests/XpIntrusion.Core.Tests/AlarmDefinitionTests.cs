using XpIntrusion.Core.Access;
using XpIntrusion.Core.Alarms;
using XpIntrusion.Core.Events;
using XpIntrusion.Core.Model;

namespace XpIntrusion.Core.Tests;

/// <summary>The alarm definitions the plugin makes for each panel, and when their alarms close.</summary>
public class AlarmDefinitionTests
{
    private static readonly Guid Panel = new("9c3dc66c-59df-4885-aa06-682f214ca2d7");
    private static readonly Guid AccessPlugin = new("8f6a2c41-3b7d-4e95-a0c2-6d1f4b8e7a35");
    private static string N => Panel.ToString("N");

    private static Guid U(int n) => new("00000000-0000-0000-0000-" + n.ToString("D12"));

    /// <summary>A panel's units as XProtect has them: the panel, an area, two points, a door and a keypad.</summary>
    private static Dictionary<string, Guid> Units() => new()
    {
        ["p:" + N] = U(1),
        ["a:" + N + ":1"] = U(2),
        ["a:" + N + ":1:11"] = U(3),
        ["a:" + N + ":1:12"] = U(4),
        ["d:" + N + ":1"] = U(5),
        ["v:" + N + ":1001"] = U(6),
        ["o:" + N + ":1"] = U(7),
        ["a:" + Guid.NewGuid().ToString("N") + ":1:11"] = U(8),
    };

    private static readonly EventCategory[] All = { EventCategory.Alarm, EventCategory.Trouble, EventCategory.Warning };

    [Fact]
    public void Built_in_category_ids_are_worked_out_as_XProtect_gives_them()
    {
        // As a 2026 R1 Event Server listed them.
        Assert.Equal(new Guid("396c61f9-432c-55b1-a935-a3f4d5bb0e9d"), IntrusionAlarms.BuiltInCategoryId(IntrusionAlarms.AlarmCategoryKey));
        Assert.Equal(new Guid("b46e40ba-9696-5174-9462-f79844f99cb7"), IntrusionAlarms.BuiltInCategoryId(IntrusionAlarms.WarningCategoryKey));
        Assert.Equal(new Guid("d8ddac09-44df-56ae-8304-a3e66523af67"), IntrusionAlarms.BuiltInCategoryId("BuiltInEventTypeCategories.Error"));
    }

    [Fact]
    public void Each_kind_of_event_is_in_the_category_the_user_chose_with_its_priority()
    {
        Assert.Equal(EventCategory.Alarm, IntrusionAlarms.CategoryOf(PanelEventKind.PointAlarm));
        foreach (PanelEventKind trouble in new[] { PanelEventKind.DeviceTrouble, PanelEventKind.DoorTrouble, PanelEventKind.PanelTrouble, PanelEventKind.PanelOffline, PanelEventKind.PointTrouble })
        {
            Assert.Equal(EventCategory.Trouble, IntrusionAlarms.CategoryOf(trouble));
        }

        Assert.Equal(EventCategory.Warning, IntrusionAlarms.CategoryOf(PanelEventKind.PointBypassed));
        foreach (PanelEventKind back in new[] { PanelEventKind.PointRestored, PanelEventKind.PointUnbypassed, PanelEventKind.DeviceRestored, PanelEventKind.PanelTroubleCleared, PanelEventKind.PanelOnline, PanelEventKind.DoorLocked })
        {
            Assert.Equal(EventCategory.Restore, IntrusionAlarms.CategoryOf(back));
        }

        Assert.Equal(EventCategory.None, IntrusionAlarms.CategoryOf(PanelEventKind.PointFaulted));
        Assert.Equal(EventCategory.None, IntrusionAlarms.CategoryOf(PanelEventKind.AreaAllOn));

        Assert.Equal(AlarmPriority.High, IntrusionAlarms.Spec(EventCategory.Alarm).Priority);
        Assert.Equal(AlarmPriority.Medium, IntrusionAlarms.Spec(EventCategory.Trouble).Priority);
        Assert.Equal(AlarmPriority.Low, IntrusionAlarms.Spec(EventCategory.Warning).Priority);
    }

    [Fact]
    public void Trouble_is_the_sites_own_category_when_it_has_one_else_the_plugins()
    {
        Guid alarm = IntrusionAlarms.BuiltInCategoryId(IntrusionAlarms.AlarmCategoryKey);
        Guid ours = IntrusionAlarms.PluginCategoryId(AccessPlugin, IntrusionAlarms.TroubleCategoryId);
        Guid sites = Guid.NewGuid();
        KeyValuePair<Guid, string> C(Guid id, string name) => new(id, name);

        Assert.Equal(sites, IntrusionAlarms.ResolveCategory(EventCategory.Trouble, AccessPlugin, new[] { C(ours, "Trouble"), C(sites, "Trouble"), C(alarm, "Alarm") }));
        Assert.Equal(ours, IntrusionAlarms.ResolveCategory(EventCategory.Trouble, AccessPlugin, new[] { C(ours, "Trouble"), C(alarm, "Alarm") }));
        Assert.Null(IntrusionAlarms.ResolveCategory(EventCategory.Trouble, AccessPlugin, new[] { C(alarm, "Alarm") }));
        Assert.Equal(alarm, IntrusionAlarms.ResolveCategory(EventCategory.Alarm, AccessPlugin, new[] { C(alarm, "Alarm") }));
        Assert.Null(IntrusionAlarms.ResolveCategory(EventCategory.Warning, AccessPlugin, new[] { C(alarm, "Alarm") }));
    }

    [Fact]
    public void Each_definition_is_for_the_panels_units_that_can_raise_its_events()
    {
        Assert.Equal(new[] { U(3), U(4) }, AlarmDefinitionPlanner.SourcesFor(EventCategory.Alarm, Panel, Units()));
        Assert.Equal(new[] { U(3), U(4) }, AlarmDefinitionPlanner.SourcesFor(EventCategory.Warning, Panel, Units()));
        Assert.Equal(new[] { U(1), U(3), U(4), U(5), U(6) }, AlarmDefinitionPlanner.SourcesFor(EventCategory.Trouble, Panel, Units()));
    }

    [Fact]
    public void A_panel_without_definitions_gets_three_once_its_units_are_known()
    {
        DefinitionPlan none = AlarmDefinitionPlanner.Plan(Panel, "Home", new Dictionary<string, Guid>(), Array.Empty<KeptDefinition>(), Array.Empty<ExistingDefinition>(), All);
        Assert.Empty(none.Actions);
        Assert.Empty(none.Kept);

        DefinitionPlan plan = AlarmDefinitionPlanner.Plan(Panel, "Home", Units(), Array.Empty<KeptDefinition>(), Array.Empty<ExistingDefinition>(), All);
        Assert.Equal(new[] { "Intrusion: Alarm · Home", "Intrusion: Trouble · Home", "Intrusion: Warning · Home" }, plan.Actions.Select(a => a.Name));
        Assert.All(plan.Actions, a => Assert.Equal(DefinitionChange.Create, a.Change));
        Assert.Equal(new[] { AlarmPriority.High, AlarmPriority.Medium, AlarmPriority.Low }, plan.Actions.Select(a => a.Priority));
        Assert.Equal(plan.Actions.Select(a => a.DefinitionId), plan.Kept.Select(k => k.DefinitionId));

        // A category the Event Server does not list yet waits; the others are made.
        DefinitionPlan partial = AlarmDefinitionPlanner.Plan(Panel, "Home", Units(), Array.Empty<KeptDefinition>(), Array.Empty<ExistingDefinition>(), new[] { EventCategory.Alarm, EventCategory.Warning });
        Assert.Equal(new[] { EventCategory.Alarm, EventCategory.Warning }, partial.Actions.Select(a => a.Category));
    }

    [Fact]
    public void Made_definitions_keep_what_an_administrator_changed_and_only_their_sources_follow_the_panel()
    {
        DefinitionPlan made = AlarmDefinitionPlanner.Plan(Panel, "Home", Units(), Array.Empty<KeptDefinition>(), Array.Empty<ExistingDefinition>(), All);
        Guid alarm = made.Kept.Single(k => k.Category == EventCategory.Alarm).DefinitionId;
        Guid trouble = made.Kept.Single(k => k.Category == EventCategory.Trouble).DefinitionId;
        Guid warning = made.Kept.Single(k => k.Category == EventCategory.Warning).DefinitionId;

        // In step: nothing to do. The administrator renamed the warning one to a name of their own: kept.
        var existing = new List<ExistingDefinition>
        {
            new(alarm, "Intrusion: Alarm · Home", new[] { U(3), U(4) }),
            new(trouble, "Intrusion: Trouble · Home", new[] { U(1), U(3), U(4), U(5), U(6) }),
            new(warning, "Bypasses at Home", new[] { U(3), U(4) }),
        };
        Assert.Empty(AlarmDefinitionPlanner.Plan(Panel, "Home", Units(), made.Kept, existing, All).Actions);

        // A point added at the panel: sources follow. The panel renamed: the plugin's names follow, the administrator's does not.
        Dictionary<string, Guid> more = Units();
        more["a:" + N + ":1:13"] = U(9);
        DefinitionPlan next = AlarmDefinitionPlanner.Plan(Panel, "Main House", more, made.Kept, existing, All);
        Assert.Equal(3, next.Actions.Count(a => a.Change == DefinitionChange.UpdateSources));
        Assert.Equal(new[] { "Intrusion: Alarm · Main House", "Intrusion: Trouble · Main House" },
            next.Actions.Where(a => a.Change == DefinitionChange.Rename).Select(a => a.Name));
        Assert.DoesNotContain(next.Actions, a => a.Change == DefinitionChange.Create);
    }

    [Fact]
    public void A_definition_an_administrator_deleted_is_not_made_again_and_its_alarms_stay_with_it()
    {
        DefinitionPlan made = AlarmDefinitionPlanner.Plan(Panel, "Home", Units(), Array.Empty<KeptDefinition>(), Array.Empty<ExistingDefinition>(), All);
        Guid alarm = made.Kept.Single(k => k.Category == EventCategory.Alarm).DefinitionId;
        var existing = made.Kept.Where(k => k.Category != EventCategory.Alarm)
            .Select(k => new ExistingDefinition(k.DefinitionId, AlarmDefinitionPlanner.Name(k.Category, "Home"), AlarmDefinitionPlanner.SourcesFor(k.Category, Panel, Units()))).ToList();

        DefinitionPlan after = AlarmDefinitionPlanner.Plan(Panel, "Home", Units(), made.Kept, existing, All);
        Assert.Empty(after.Actions);
        Assert.True(after.Kept.Single(k => k.Category == EventCategory.Alarm).Removed);
        Assert.Empty(AlarmDefinitionPlanner.Plan(Panel, "Home", Units(), after.Kept, existing, All).Actions);

        // The plugin's own alarm for a point alarm stays off: the administrator chose to have none.
        var pointAlarm = new PanelEvent(1, DateTimeOffset.Now, PanelEventKind.PointAlarm, Panel, "Home", 1, "Area", 11, "Point");
        Assert.True(AlarmDefinitionPlanner.HandedOver(pointAlarm, after.Kept));
        Assert.Equal(alarm, after.Kept.Single(k => k.Category == EventCategory.Alarm).DefinitionId);
    }

    [Fact]
    public void One_with_the_plugins_name_is_taken_on_and_other_panels_are_left_as_they_are()
    {
        Guid other = Guid.NewGuid();
        var theirs = new KeptDefinition(other, EventCategory.Alarm, Guid.NewGuid());
        Guid found = Guid.NewGuid();
        var existing = new[] { new ExistingDefinition(found, "Intrusion: Alarm · Home", new[] { U(3), U(4) }) };

        DefinitionPlan plan = AlarmDefinitionPlanner.Plan(Panel, "Home", Units(), new[] { theirs }, existing, All);
        Assert.Equal(found, plan.Kept.Single(k => k.PanelId == Panel && k.Category == EventCategory.Alarm).DefinitionId);
        Assert.Contains(theirs, plan.Kept);
        Assert.DoesNotContain(plan.Actions, a => a.Category == EventCategory.Alarm);
    }

    [Fact]
    public void Only_kinds_a_definition_covers_are_handed_over_and_only_for_its_panel()
    {
        var kept = new[] { new KeptDefinition(Panel, EventCategory.Trouble, Guid.NewGuid()) };
        PanelEvent E(PanelEventKind kind, Guid panel) => new(1, DateTimeOffset.Now, kind, panel, "Home", 0, string.Empty, 0, string.Empty);

        Assert.True(AlarmDefinitionPlanner.HandedOver(E(PanelEventKind.PanelOffline, Panel), kept));
        Assert.False(AlarmDefinitionPlanner.HandedOver(E(PanelEventKind.PointAlarm, Panel), kept));
        Assert.False(AlarmDefinitionPlanner.HandedOver(E(PanelEventKind.PanelOffline, Guid.NewGuid()), kept));
        Assert.False(AlarmDefinitionPlanner.HandedOver(E(PanelEventKind.PointFaulted, Panel), kept));
    }

    [Fact]
    public void The_kept_list_reads_back_what_was_written_and_passes_over_what_it_cannot_read()
    {
        var kept = new[] { new KeptDefinition(Panel, EventCategory.Alarm, Guid.NewGuid()), new KeptDefinition(Panel, EventCategory.Warning, Guid.NewGuid(), Removed: true) };
        Assert.Equal(kept, AlarmDefinitionPlanner.Parse(AlarmDefinitionPlanner.ToText(kept)));
        Assert.Empty(AlarmDefinitionPlanner.Parse("# nothing\r\nnot a line\r\n" + N + " Restore " + Guid.NewGuid()));
        Assert.Empty(AlarmDefinitionPlanner.Parse(null));
    }

    // ---- Closing: only when the panel reports the condition over.

    private static PanelState P(ConnectionState connection, params (int Point, PointStatus Status)[] points) =>
        new(Panel, "Home", PanelModel.B9512G, connection,
            new[] { new AreaState(1, "Area", ArmState.Disarmed, points.Length, points.Select(p => new PointState(p.Point, "Point", PointKind.Other, p.Status, null)).ToList(), null) });

    private static PanelState Online(params (int Point, PointStatus Status)[] points) => P(ConnectionState.Online, points);

    [Fact]
    public void A_point_out_of_alarm_ends_its_alarm_whatever_it_goes_to()
    {
        AlarmCondition ended = Assert.Single(AlarmClosing.Ended(Online((11, PointStatus.Alarm)), Online((11, PointStatus.Faulted))));
        Assert.Equal(new AlarmCondition(Panel, "a:" + N + ":1:11", PanelEventKind.PointAlarm), ended);
        Assert.Single(AlarmClosing.Ended(Online((11, PointStatus.Alarm)), Online((11, PointStatus.Normal))));
        Assert.Single(AlarmClosing.Ended(Online((11, PointStatus.Alarm)), Online((11, PointStatus.Bypassed))));
    }

    [Fact]
    public void A_circuit_change_while_the_panel_still_reports_alarm_ends_nothing()
    {
        Assert.Empty(AlarmClosing.Ended(Online((11, PointStatus.Alarm)), Online((11, PointStatus.Alarm), (12, PointStatus.Faulted))));

        // A point that was only faulted ends no alarm: there was none.
        Assert.Empty(AlarmClosing.Ended(Online((11, PointStatus.Faulted)), Online((11, PointStatus.Normal))));
    }

    [Fact]
    public void Trouble_and_bypass_end_when_the_panel_reports_them_over()
    {
        Assert.Equal(PanelEventKind.PointTrouble, Assert.Single(AlarmClosing.Ended(Online((11, PointStatus.Trouble)), Online((11, PointStatus.Faulted)))).Kind);
        Assert.Equal(PanelEventKind.PointBypassed, Assert.Single(AlarmClosing.Ended(Online((11, PointStatus.Bypassed)), Online((11, PointStatus.Normal)))).Kind);
    }

    [Fact]
    public void A_panel_that_is_not_reporting_ends_nothing_and_coming_back_ends_its_offline_alarm()
    {
        // Gone offline: its points say nothing, and nothing is over.
        Assert.Empty(AlarmClosing.Ended(Online((11, PointStatus.Alarm)), P(ConnectionState.Offline, (11, PointStatus.Normal))));

        // Back online: offline is over. What its points show now is where they stand, not a report that an alarm ended.
        AlarmCondition back = Assert.Single(AlarmClosing.Ended(P(ConnectionState.Offline, (11, PointStatus.Alarm)), Online((11, PointStatus.Normal))));
        Assert.Equal(new AlarmCondition(Panel, "p:" + N, PanelEventKind.PanelOffline), back);

        // Not read before: nothing.
        Assert.Empty(AlarmClosing.Ended(null, Online((11, PointStatus.Normal))));
    }

    [Fact]
    public void Doors_devices_and_panel_troubles_end_only_when_the_panel_reports_them_clear()
    {
        PanelState before = Online() with
        {
            Doors = new[] { new DoorState(1, "Door", DoorMode.Trouble, null) },
            Devices = new[] { new PanelDevice(PanelDeviceKind.Keypad, 1, string.Empty, false, false, false, null) },
            Troubles = new[] { "AC Fail", "Battery Low" },
        };

        // One trouble of two cleared: the panel still reports trouble, so its trouble alarm stays.
        PanelState some = before with
        {
            Doors = new[] { new DoorState(1, "Door", DoorMode.Locked, null) },
            Devices = new[] { new PanelDevice(PanelDeviceKind.Keypad, 1, string.Empty, true, false, false, null) },
            Troubles = new[] { "Battery Low" },
        };
        IReadOnlyList<AlarmCondition> ended = AlarmClosing.Ended(before, some);
        Assert.Contains(new AlarmCondition(Panel, "d:" + N + ":1", PanelEventKind.DoorTrouble), ended);
        Assert.Contains(new AlarmCondition(Panel, "v:" + N + ":" + before.Devices![0].Number, PanelEventKind.DeviceTrouble), ended);
        Assert.DoesNotContain(ended, c => c.Kind == PanelEventKind.PanelTrouble);

        Assert.Equal(new AlarmCondition(Panel, "p:" + N, PanelEventKind.PanelTrouble), Assert.Single(AlarmClosing.Ended(some, some with { Troubles = Array.Empty<string>() })));
    }

    [Fact]
    public void Only_the_open_alarm_of_that_definition_unit_and_kind_is_closed()
    {
        var ended = new AlarmCondition(Panel, "a:" + N + ":1:11", PanelEventKind.PointAlarm);
        var open = new OpenAlarm(Guid.NewGuid(), "Intrusion: Alarm · Home", "Point Alarm", U(3), 1);

        Assert.True(AlarmClosing.Closes(ended, open, "Intrusion: Alarm · Home", U(3)));
        Assert.True(AlarmClosing.Closes(ended, open with { Message = "Point Alarm · By Front Desk", State = 4 }, "Intrusion: Alarm · Home", U(3)));
        Assert.False(AlarmClosing.Closes(ended, open with { State = AlarmClosing.ClosedState }, "Intrusion: Alarm · Home", U(3)));
        Assert.False(AlarmClosing.Closes(ended, open with { SourceId = U(4) }, "Intrusion: Alarm · Home", U(3)));
        Assert.False(AlarmClosing.Closes(ended, open with { Name = "Some Other Definition" }, "Intrusion: Alarm · Home", U(3)));
        Assert.False(AlarmClosing.Closes(ended, open with { Message = "Point Alarm Test" }, "Intrusion: Alarm · Home", U(3)));

        // Both troubles of the panel are on its own unit, in one definition: told apart by their event.
        var offline = new AlarmCondition(Panel, "p:" + N, PanelEventKind.PanelOffline);
        var trouble = new OpenAlarm(Guid.NewGuid(), "Intrusion: Trouble · Home", "Panel Trouble", U(1), 1);
        Assert.False(AlarmClosing.Closes(offline, trouble, "Intrusion: Trouble · Home", U(1)));
        Assert.True(AlarmClosing.Closes(offline, trouble with { Message = "Panel Offline" }, "Intrusion: Trouble · Home", U(1)));
    }

    [Fact]
    public void An_integrations_elements_give_each_units_own_xprotect_id()
    {
        Guid unit = Guid.NewGuid();
        string json = "{\"array\":[{\"type\":\"AccessControlUnit\",\"data\":{\"id\":\"" + unit + "\",\"externalId\":\"p:" + N + "\"}},"
            + "{\"type\":\"AccessControlStateType\",\"data\":{\"id\":\"" + Guid.NewGuid() + "\",\"externalId\":\"point.alarm\"}}]}";
        AccessIntegration read = AccessDirectory.ReadElements(Guid.Empty, "Intrusion - Home", json);
        Assert.Equal(unit, read.UnitIds["p:" + N]);
        Assert.Single(read.UnitIds);
    }
}
