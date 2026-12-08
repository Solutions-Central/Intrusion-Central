using System;
using System.Collections.Generic;
using System.Linq;
using XpIntrusion.Core.Events;
using XpIntrusion.Core.Link;
using XpIntrusion.Core.Recording;
using XpIntrusion.Core.Text;
using Xunit;

namespace XpIntrusion.Core.Tests;

/// <summary>
/// XProtect recording rules made from the Management Client's Recording Rules tab: one per kind of event, for every
/// Intrusion panel, shaped like the rules an administrator makes under Rules.
/// </summary>
public class RecordingRulesTests
{
    /// <summary>The plugin's XProtect Access plugin id.</summary>
    private static readonly Guid Plugin = new("8f6a2c41-3b7d-4e95-a0c2-6d1f4b8e7a35");

    private static readonly Guid PanelId = new("11111111-2222-3333-4444-555555555555");
    private static readonly string P = PanelId.ToString("N");

    private const string SystemA = "aaaaaaaa-0000-0000-0000-000000000001";
    private const string SystemB = "bbbbbbbb-0000-0000-0000-000000000002";
    private const string PanelGroup = "cccccccc-0000-0000-0000-000000000003";
    private const string Area2Group = "dddddddd-0000-0000-0000-000000000004";
    private const string Area3Group = "dddddddd-0000-0000-0000-000000000005";
    private const string Point12Group = "eeeeeeee-0000-0000-0000-000000000006";

    private static RecordingSources Sources(params string[] systems) => new(systems.Length == 0 ? new[] { SystemA } : systems, new Dictionary<string, string>
    {
        ["p:" + P] = PanelGroup,
        ["a:" + P + ":2"] = Area2Group,
        ["a:" + P + ":3"] = Area3Group,
        ["a:" + P + ":2:12"] = Point12Group,
    });

    private static IReadOnlyList<RecordingChoice> Defaults() => RecordingRules.Kinds.Select(RecordingRules.Default).ToList();

    /// <summary>A rule as XProtect's REST API lists it, made from the plugin's own whole rule.</summary>
    private static ExistingRule Existing(Json whole, string id, Action<Json>? change = null)
    {
        Json rule = Json.Parse(whole.ToString());
        rule.Set("id", id);
        change?.Invoke(rule);
        return ExistingRule.Read(rule);
    }

    private static PanelEvent Event(PanelEventKind kind, int area, int point) =>
        new(1, DateTimeOffset.Now, kind, PanelId, "Demo Panel", area, "Area", point, "Point");

    [Fact]
    public void Event_type_ids_are_worked_out_as_XProtect_lists_them()
    {
        Assert.Equal(new Guid("52dd8186-9fa8-59ba-9e78-9576d25029d2"), RecordingRules.EventTypeId(Plugin, PanelEventKind.PointAlarm));
        Assert.Equal(new Guid("bf216b76-f918-5b34-b169-168a80d7e916"), RecordingRules.EventTypeId(Plugin, PanelEventKind.PointFaulted));
        Assert.Equal(new Guid("a59c5b6f-4be3-574f-a5f3-73c83913462b"), RecordingRules.EventTypeId(Plugin, PanelEventKind.PointRestored));
        Assert.Equal(new Guid("50a6ad22-9a81-5bdd-aba5-cc98d73b100a"), RecordingRules.EventTypeId(Plugin, PanelEventKind.AreaDisarmed));
    }

    [Fact]
    public void Only_Point_Alarm_and_Point_Faulted_are_on_by_default()
    {
        Assert.Equal(new[] { PanelEventKind.PointAlarm, PanelEventKind.PointFaulted }, Defaults().Where(c => c.On).Select(c => c.Kind));
        RecordingChoice alarm = RecordingRules.Default(PanelEventKind.PointAlarm);
        Assert.Equal((RecordingStop.WhenAreaDisarmed, 5, 5, true), (alarm.Stop, alarm.BeforeSeconds, alarm.AfterSeconds, alarm.AllPanels));
        RecordingChoice faulted = RecordingRules.Default(PanelEventKind.PointFaulted);
        Assert.Equal((RecordingStop.WhenItRestores, 5, 5, true), (faulted.Stop, faulted.BeforeSeconds, faulted.AfterSeconds, faulted.AllPanels));
        Assert.Equal(RecordingStop.AfterTime, RecordingRules.Default(PanelEventKind.PointBypassed).Stop);
    }

    [Fact]
    public void A_whole_rule_is_shaped_like_one_made_under_Rules()
    {
        Json rule = RecordingRulePlan.Whole(RecordingRules.Default(PanelEventKind.PointFaulted), Sources(SystemA, SystemB), Plugin);

        Assert.Equal("Intrusion: Record on Point Faulted", rule["name"].Text);
        Assert.Contains("[intrusion-recording:PointFaulted]", rule["description"].Text);
        Assert.Equal("Event", rule["startRuleType"].Text);
        Assert.Equal("AccessControlEvent", rule["startEventGroup"].Text);
        Assert.Equal("bf216b76-f918-5b34-b169-168a80d7e916", rule["startEventType"].Text);
        Assert.Equal(new[] { SystemA, SystemB }, rule["startEventSources"].Items.Select(s => s["id"].Text));
        Assert.All(rule["startEventSources"].Items, s => Assert.Equal("accessControlRuleGroups", s["type"].Text));
        Assert.Equal("Event", rule["stopRuleType"].Text);
        Assert.Equal("AccessControlEvent", rule["stopEventGroup"].Text);
        Assert.Equal("a59c5b6f-4be3-574f-a5f3-73c83913462b", rule["stopEventType"].Text);
        Assert.Equal(new[] { SystemA, SystemB }, rule["stopEventSources"].Items.Select(s => s["id"].Text));
        Assert.Equal("StartRecording", rule["startActions"].Text);
        Assert.Equal(-5, rule["start.StartRecording.Delay"].Int);
        Assert.Equal("11111111-1111-1111-1111-111111111111", rule["start.StartRecording.DeviceIds"][0]["id"].Text);
        Assert.Equal("cameras", rule["start.StartRecording.DeviceIds"][0]["type"].Text);
        Assert.Equal("StopRecording", rule["stopActions"].Text);
        Assert.Equal(5, rule["stop.StopRecording.Delay"].Int);
    }

    [Fact]
    public void A_timed_stop_uses_XProtects_timer()
    {
        var bypass = RecordingRules.Default(PanelEventKind.PointBypassed) with { On = true, AfterSeconds = 60 };
        Json rule = RecordingRulePlan.Whole(bypass, Sources(), Plugin);
        Assert.Equal("Timer", rule["stopRuleType"].Text);
        Assert.Equal(60, rule["timerTime"].Int);
        Assert.False(rule["stopEventType"].Exists);
        Assert.Equal(0, rule["stop.StopRecording.Delay"].Int);
    }

    [Fact]
    public void Saving_the_defaults_with_no_rules_makes_the_two_that_are_on()
    {
        IReadOnlyList<RuleChange> changes = RecordingRulePlan.Changes(Defaults(), Array.Empty<ExistingRule>(), Sources(), Plugin);
        Assert.Equal(new[] { PanelEventKind.PointAlarm, PanelEventKind.PointFaulted }, changes.Select(c => c.Kind));
        Assert.All(changes, c => Assert.True(c.IsCreate));
    }

    [Fact]
    public void A_rule_as_wanted_is_not_touched_and_an_administrators_edits_outside_the_page_stay()
    {
        RecordingChoice want = RecordingRules.Default(PanelEventKind.PointAlarm);
        ExistingRule edited = Existing(RecordingRulePlan.Whole(want, Sources(), Plugin), "r1", r =>
        {
            r.Set("name", "Front Office Alarm Recording");
            r.Set("start.StartRecording.DeviceIds", Json.Arr().Add(Json.Obj().Set("type", "cameras").Set("id", "99999999-0000-0000-0000-000000000000")));
        });

        Assert.Empty(RecordingRulePlan.Changes(new[] { want }, new[] { edited }, Sources(), Plugin));
        Assert.Equal(PanelEventKind.PointAlarm, edited.Kind);
    }

    [Fact]
    public void A_changed_value_patches_only_that_field()
    {
        RecordingChoice want = RecordingRules.Default(PanelEventKind.PointFaulted);
        ExistingRule rule = Existing(RecordingRulePlan.Whole(want, Sources(), Plugin), "r2");

        RuleChange change = Assert.Single(RecordingRulePlan.Changes(new[] { want with { AfterSeconds = 30 } }, new[] { rule }, Sources(), Plugin));
        Assert.Equal("r2", change.RuleId);
        Assert.Equal(new[] { "stop.StopRecording.Delay" }, change.Body.Properties.Select(p => p.Key));
        Assert.Equal(30, change.Body["stop.StopRecording.Delay"].Int);
    }

    [Fact]
    public void Turning_a_rule_off_only_turns_it_off()
    {
        RecordingChoice want = RecordingRules.Default(PanelEventKind.PointFaulted);
        ExistingRule rule = Existing(RecordingRulePlan.Whole(want, Sources(), Plugin), "r3");

        RuleChange change = Assert.Single(RecordingRulePlan.Changes(new[] { want with { On = false, AfterSeconds = 99 } }, new[] { rule }, Sources(), Plugin));
        Assert.True(change.TurnsOff);
        Assert.Equal(new[] { "enabled" }, change.Body.Properties.Select(p => p.Key));
        Assert.False(change.Body["enabled"].Bool);
    }

    [Fact]
    public void Another_integration_makes_every_panel_rule_name_both_systems()
    {
        RecordingChoice want = RecordingRules.Default(PanelEventKind.PointFaulted);
        ExistingRule rule = Existing(RecordingRulePlan.Whole(want, Sources(SystemA), Plugin), "r4");

        RuleChange change = Assert.Single(RecordingRulePlan.Changes(new[] { want }, new[] { rule }, Sources(SystemA, SystemB), Plugin));
        Assert.Equal(new[] { "startEventSources", "stopEventSources" }, change.Body.Properties.Select(p => p.Key));
        Assert.Equal(new[] { SystemA, SystemB }, change.Body["startEventSources"].Items.Select(s => s["id"].Text));
    }

    [Fact]
    public void A_rule_reads_back_as_the_page_shows_it()
    {
        RecordingChoice timed = RecordingRules.Default(PanelEventKind.PointTrouble) with { On = true, BeforeSeconds = 10, AfterSeconds = 120 };
        ExistingRule rule = Existing(RecordingRulePlan.Whole(timed, Sources(), Plugin), "r5");
        Assert.True(timed.SameAs(RecordingRulePlan.Read(PanelEventKind.PointTrouble, rule, Sources(), Plugin)));

        // Stopped some other way under Rules: shown as such, and left alone until another stop is chosen.
        ExistingRule other = Existing(RecordingRulePlan.Whole(RecordingRules.Default(PanelEventKind.PointAlarm), Sources(), Plugin), "r6",
            r => r.Set("stopEventType", Guid.NewGuid().ToString("D")));
        RecordingChoice read = RecordingRulePlan.Read(PanelEventKind.PointAlarm, other, Sources(), Plugin);
        Assert.Equal(RecordingStop.Other, read.Stop);
        Assert.Empty(RecordingRulePlan.Changes(new[] { read }, new[] { other }, Sources(), Plugin));
    }

    [Fact]
    public void A_rule_limited_to_a_point_stops_on_its_areas_disarming()
    {
        var want = RecordingRules.Default(PanelEventKind.PointAlarm) with { AppliesTo = new[] { "a:" + P + ":2:12" } };
        Json rule = RecordingRulePlan.Whole(want, Sources(), Plugin);
        Assert.Equal(new[] { Point12Group }, rule["startEventSources"].Items.Select(s => s["id"].Text));
        Assert.Equal(new[] { Area2Group }, rule["stopEventSources"].Items.Select(s => s["id"].Text));

        RecordingChoice read = RecordingRulePlan.Read(PanelEventKind.PointAlarm, Existing(rule, "r7"), Sources(), Plugin);
        Assert.Equal(new[] { "a:" + P + ":2:12" }, read.AppliesTo);
    }

    [Fact]
    public void A_part_XProtect_does_not_know_yet_stops_the_save_with_a_reason()
    {
        var want = RecordingRules.Default(PanelEventKind.PointAlarm) with { AppliesTo = new[] { "a:" + P + ":9:99" } };
        Assert.Throws<InvalidOperationException>(() => RecordingRulePlan.Changes(new[] { want }, Array.Empty<ExistingRule>(), Sources(), Plugin));
        Assert.Throws<InvalidOperationException>(() => RecordingRulePlan.Changes(Defaults(), Array.Empty<ExistingRule>(), RecordingSources.None, Plugin));
    }

    [Fact]
    public void The_plugins_rules_are_found_by_their_mark_else_their_exact_name()
    {
        Json whole = RecordingRulePlan.Whole(RecordingRules.Default(PanelEventKind.PointAlarm), Sources(), Plugin);
        ExistingRule renamed = Existing(whole, "r8", r => r.Set("name", "Alarm Video"));
        ExistingRule byName = Existing(whole, "r9", r => r.Set("description", string.Empty).Set("name", "Intrusion: Record on Point Faulted"));
        ExistingRule someoneElses = Existing(whole, "r10", r => r.Set("description", "Mine").Set("name", "Record on Point Alarm"));

        IReadOnlyDictionary<PanelEventKind, ExistingRule> ours = RecordingRulePlan.Ours(new[] { someoneElses, byName, renamed });
        Assert.Equal("r8", ours[PanelEventKind.PointAlarm].Id);
        Assert.Equal("r9", ours[PanelEventKind.PointFaulted].Id);
        Assert.Equal(2, ours.Count);
    }

    [Fact]
    public void The_plugins_own_recording_leaves_alone_what_a_rule_that_is_on_records()
    {
        RecordingChoice everywhere = RecordingRules.Default(PanelEventKind.PointFaulted);
        RecordingChoice area3 = RecordingRules.Default(PanelEventKind.PointAlarm) with { AppliesTo = new[] { "a:" + P + ":3" } };
        RecordingChoice offRule = RecordingRules.Default(PanelEventKind.PointTrouble) with { On = true };
        var rules = new[]
        {
            Existing(RecordingRulePlan.Whole(everywhere, Sources(), Plugin), "a"),
            Existing(RecordingRulePlan.Whole(area3, Sources(), Plugin), "b"),
            Existing(RecordingRulePlan.Whole(offRule, Sources(), Plugin), "c", r => r.Set("enabled", false)),
        };

        IReadOnlyDictionary<PanelEventKind, IReadOnlyList<string>?> covered = RecordingRulePlan.Covered(rules, Sources());
        Assert.True(RecordingRulePlan.Covers(covered, Event(PanelEventKind.PointFaulted, 2, 12)));
        Assert.True(RecordingRulePlan.Covers(covered, Event(PanelEventKind.PointAlarm, 3, 7)));
        Assert.False(RecordingRulePlan.Covers(covered, Event(PanelEventKind.PointAlarm, 2, 12)));
        Assert.False(RecordingRulePlan.Covers(covered, Event(PanelEventKind.PointTrouble, 2, 12)));
        Assert.False(RecordingRulePlan.Covers(covered, Event(PanelEventKind.PointBypassed, 2, 12)));
    }

    [Fact]
    public void Stops_are_offered_only_where_they_make_sense()
    {
        Assert.Equal(new[] { RecordingStop.WhenItRestores, RecordingStop.WhenAreaDisarmed, RecordingStop.AfterTime }, RecordingRules.Stops(PanelEventKind.PointAlarm));
        Assert.Equal(new[] { RecordingStop.WhenItRestores, RecordingStop.AfterTime }, RecordingRules.Stops(PanelEventKind.DoorUnlocked));
        Assert.Equal(new[] { RecordingStop.AfterTime }, RecordingRules.Stops(PanelEventKind.DoorCycled));
        Assert.Equal(new[] { RecordingStop.AfterTime }, RecordingRules.Stops(PanelEventKind.AreaDisarmed));
        Assert.Equal(PanelEventKind.PointUnbypassed, RecordingRules.StopEvent(PanelEventKind.PointBypassed, RecordingStop.WhenItRestores));
    }

    [Fact]
    public void The_sources_go_from_the_Event_Server_to_the_page_whole()
    {
        string text = RecordingLinkJson.WriteSources("q1", Sources(SystemA, SystemB), "a problem");
        RecordingSources read = RecordingLinkJson.ReadSources(text, out string requestId, out string problem);
        Assert.Equal("q1", requestId);
        Assert.Equal("a problem", problem);
        Assert.Equal(new[] { SystemA, SystemB }, read.Systems);
        Assert.Equal(Point12Group, read.Units["a:" + P + ":2:12"]);
        Assert.Equal("a:" + P + ":2", read.UnitOf(Area2Group.ToUpperInvariant()));
    }
}
