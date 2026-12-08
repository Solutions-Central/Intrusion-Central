using System;
using System.Collections.Generic;
using System.Linq;
using XpIntrusion.Core.Shared;
using Xunit;

namespace XpIntrusion.Core.Tests;

public class SharedUiTests
{
    private static readonly Guid A = Guid.NewGuid(), B = Guid.NewGuid(), C = Guid.NewGuid();

    private static AccessProfile Profile(string name, int level, params int[] allows) => new AccessProfile(Guid.NewGuid(), name, level, allows);

    [Fact]
    public void A_level_says_in_plain_words_what_a_passcode_does_at_a_keypad_and_then_a_card_at_a_door()
    {
        var home = Profile("Home", 3, SharedPermissions.With(SharedPermissions.With(new[] { 72, 73, 74, 75 }, SharedPermissions.Arm, true), SharedPermissions.Disarm, true).ToArray());
        Assert.Equal("Passcode arms and disarms at a keypad. Card opens doors at any time, and disarms.", SharedPermissions.Meaning(home));
        Assert.Equal("Keypad: arm, disarm · Doors: any time, disarms", SharedPermissions.Summary(home));

        var visiting = Profile("Visiting", 5, 74, 20, 25);
        Assert.Equal("No arming or disarming at a keypad. Card opens doors only while disarmed.", SharedPermissions.Meaning(visiting));
        Assert.Equal("Keypad: none · Doors: while disarmed", SharedPermissions.Summary(visiting));

        var keypadOnly = Profile("Keypad", 4, SharedPermissions.Templates[0].Allows.ToArray());
        Assert.Equal("Passcode arms and disarms at a keypad. No door access.", SharedPermissions.Meaning(keypadOnly));
        Assert.Equal("Keypad: arm, disarm · Doors: none", SharedPermissions.Summary(keypadOnly));

        Assert.Equal("No arming or disarming at a keypad. No door access.", SharedPermissions.Meaning(Profile("None", 6)));
        Assert.Equal("No access.", SharedPermissions.Meaning(null));
    }

    [Fact]
    public void Ready_made_levels_put_the_keypad_first_and_a_new_level_takes_the_highest_panel_level_free()
    {
        Assert.Equal("Arm and Disarm", SharedPermissions.Templates[0].Name);
        Assert.Equal("Keypad: everything · Doors: any time, disarms", SharedPermissions.Summary(Profile("All", 1, SharedPermissions.Templates[4].Allows.ToArray())));

        // A level that allows exactly the same is that ready-made level, whatever its name and wherever the always-on ones are.
        var mine = Profile("Night Staff", 9, SharedPermissions.Arm.Concat(SharedPermissions.Disarm).ToArray());
        Assert.Equal("Arm and Disarm", SharedPermissions.TemplateOf(mine)!.Name);
        Assert.Null(SharedPermissions.TemplateOf(Profile("Odd", 2, 1)));

        Assert.Equal(14, SharedPermissions.FreeLevel(Array.Empty<AccessProfile>()));
        Assert.Equal(12, SharedPermissions.FreeLevel(new[] { Profile("a", 14), Profile("b", 13), Profile("c", 1) }));
        Assert.Equal(0, SharedPermissions.FreeLevel(Enumerable.Range(1, 14).Select(n => Profile("l" + n, n))));

        // Side by Side asks about the keypad before the door.
        Assert.Equal(SharedPermissions.KeypadSide, SharedPermissions.Comparison[0].Side);
        Assert.Equal(SharedPermissions.DoorSide, SharedPermissions.Comparison.Last().Side);
    }

    [Fact]
    public void Marking_a_panel_as_having_a_schedule_set_up_is_a_change_to_apply()
    {
        var schedule = new SharedSchedule(Guid.NewGuid(), "Night Arm", SharedAction.AllOn, 11, new TimeSpan(22, 0, 0), new[] { DayOfWeek.Monday }, Array.Empty<Guid>(), null, new[] { A, B }, true);
        var before = SharedProgramming.Empty with { Schedules = new[] { schedule } };
        var after = before with { PreparedSlots = new[] { new PreparedSlot(A, 11, SharedAction.AllOn), new PreparedSlot(B, 11, SharedAction.AllOn) } };
        Assert.Equal(new[] { "Schedule Night Arm · Marked as set up at 2 panels" }, SharedDiff.Changes(before, after));
        Assert.Equal(new[] { "Schedule Night Arm · Set-up mark taken off 2 panels" }, SharedDiff.Changes(after, before));
        Assert.Empty(SharedDiff.Changes(after, after with { PreparedSlots = after.PreparedSlots.Reverse().ToList() }));
    }

    [Fact]
    public void Choices_turn_whole_sets_on_and_off_and_the_always_on_permissions_stay()
    {
        IReadOnlyList<int> a = SharedPermissions.With(Array.Empty<int>(), SharedPermissions.Arm, true);
        Assert.True(SharedPermissions.Has(a, SharedPermissions.Arm));
        Assert.Contains(20, a);
        Assert.Contains(25, a);

        a = SharedPermissions.With(a, SharedPermissions.SilenceAndReset, false);
        Assert.Contains(20, a);
        Assert.DoesNotContain(21, a);
        a = SharedPermissions.With(a, SharedPermissions.Arm, false);
        Assert.False(SharedPermissions.Has(a, SharedPermissions.Arm));
    }

    [Fact]
    public void Days_are_written_as_people_say_them()
    {
        Assert.Equal("Mon–Fri", SharedText.Days(new[] { DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday, DayOfWeek.Friday }));
        Assert.Equal("Sat, Sun", SharedText.Days(new[] { DayOfWeek.Sunday, DayOfWeek.Saturday }));
        Assert.Equal("Every Day", SharedText.Days(Enum.GetValues(typeof(DayOfWeek)).Cast<DayOfWeek>().ToList()));
        Assert.Equal("Mon, Tue, Thu", SharedText.Days(new[] { DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Thursday }));
        Assert.Equal("No Days", SharedText.Days(Array.Empty<DayOfWeek>()));
    }

    [Fact]
    public void Times_and_dates_read_and_write()
    {
        Assert.True(SharedText.TryTime("08:00", out TimeSpan t));
        Assert.Equal("08:00", SharedText.Time(t));
        Assert.False(SharedText.TryTime("25:00", out _));
        Assert.True(SharedText.TryDate("12-25", out DateTime d));
        Assert.Equal(2000, d.Year);
        Assert.Equal("Dec 25", SharedText.Date(d, everyYear: true));
        Assert.True(SharedText.TryDate("2026-12-09", out d));
        Assert.Equal("Dec 9, 2026", SharedText.Date(d, everyYear: false));
        Assert.False(SharedText.TryDate("tomorrow", out _));
    }

    [Fact]
    public void The_sync_chip_counts_panels_and_differences()
    {
        var syncs = new List<PanelSync>();
        for (int i = 0; i < 214; i++) syncs.Add(new PanelSync(Guid.NewGuid(), PanelSyncState.InStep, 0, Array.Empty<PanelDifference>(), Array.Empty<string>()));
        syncs.Add(new PanelSync(Guid.NewGuid(), PanelSyncState.Waiting, 3, Array.Empty<PanelDifference>(), Array.Empty<string>()));
        syncs.Add(new PanelSync(Guid.NewGuid(), PanelSyncState.Waiting, 1, Array.Empty<PanelDifference>(), Array.Empty<string>()));
        Guid p = Guid.NewGuid();
        syncs.Add(new PanelSync(p, PanelSyncState.Different, 0, new[] { new PanelDifference("k", p, "Level", "3", "5", true) }, Array.Empty<string>()));
        Assert.Equal("214 panels in step · 2 waiting · 1 difference", SharedText.SyncSummary(syncs));
        Assert.True(SharedText.SyncNeedsAttention(syncs));
        Assert.Equal("No Panels Yet", SharedText.SyncSummary(Array.Empty<PanelSync>()));
    }

    [Fact]
    public void Preview_lines_are_grouped_across_panels_most_first()
    {
        var plan = new[]
        {
            new PanelPlanSummary(A, new[] { "Holiday list 1 · add Jan 19", "Jordan Lee · new passcode" }, Array.Empty<string>()),
            new PanelPlanSummary(B, new[] { "Holiday list 1 · add Jan 19" }, new[] { "Level 5 differs" }),
            new PanelPlanSummary(C, new[] { "Holiday list 1 · add Jan 19", "Holiday list 1 · add Jan 19" }, Array.Empty<string>()),
        };
        var grouped = SharedText.GroupChanges(plan);
        Assert.Equal(("Holiday list 1 · add Jan 19", 3), grouped[0]);
        Assert.Equal(("Jordan Lee · new passcode", 1), grouped[1]);
        Assert.Single(SharedText.GroupWarnings(plan));
    }

    [Fact]
    public void Groups_reach_their_panels_through_groups_inside_them_and_cycles_are_safe()
    {
        Guid g1 = Guid.NewGuid(), g2 = Guid.NewGuid(), g3 = Guid.NewGuid();
        var groups = new[]
        {
            new PanelGroup(g1, "District", new[] { A }, new[] { g2 }),
            new PanelGroup(g2, "Elementary", new[] { B, C }, new[] { g3 }),
            new PanelGroup(g3, "Loop", new[] { C }, new[] { g2 }),
        };
        Assert.Equal(new[] { A, B, C }, SharedGroups.PanelsOf(g1, groups));
        Assert.True(SharedGroups.WouldCycle(g3, g1, groups));
        Assert.False(SharedGroups.WouldCycle(g1, Guid.NewGuid(), groups));
        var tree = SharedGroups.Tree(groups);
        Assert.Equal("District", tree[0].Group.Name);
        Assert.Equal(1, tree[1].Depth);
        Assert.Equal(3, tree.Select(t => t.Group.Id).Distinct().Count());
    }

    [Fact]
    public void Changes_and_problems_are_said_in_words()
    {
        var profile = Profile("Visiting", 5, 74);
        var person = new Person(Guid.NewGuid(), "Jordan Lee", 1207, true, null, 0, new[] { new AccessAssignment(null, A, profile.Id, null, true) });
        var before = SharedProgramming.Empty with { Profiles = new[] { profile }, People = new[] { person } };
        var after = before with
        {
            People = new[] { person with { Credential = new Credential(42, 10233, null) }, new Person(Guid.NewGuid(), "Sam Patel", 1207, false, null, 0, Array.Empty<AccessAssignment>()) },
            Profiles = Array.Empty<AccessProfile>(),
        };
        var changes = SharedDiff.Changes(before, after);
        Assert.Contains("Person Jordan Lee · Changed", changes);
        Assert.Contains("Person Sam Patel · Added", changes);
        Assert.Contains("Permission Level Visiting · Removed", changes);
        Assert.Empty(SharedDiff.Changes(before, before with { People = before.People.ToList() }));

        var problems = SharedDiff.Problems(after);
        Assert.Contains(problems, p => p.StartsWith("User 1207 is given to Jordan Lee and Sam Patel", StringComparison.Ordinal));
        Assert.Contains(problems, p => p.Contains("no permission level chosen"));
    }

    [Fact]
    public void Find_matches_names_numbers_cards_and_home_buildings()
    {
        var p = new Person(Guid.NewGuid(), "Jordan Lee", 1207, true, new Credential(42, 10233, null), 0, Array.Empty<AccessAssignment>());
        Assert.True(SharedDiff.Matches(p, "jordan", "Lincoln Elementary"));
        Assert.True(SharedDiff.Matches(p, "1207", ""));
        Assert.True(SharedDiff.Matches(p, "10233", ""));
        Assert.True(SharedDiff.Matches(p, "lincoln", "Lincoln Elementary"));
        Assert.False(SharedDiff.Matches(p, "garfield", "Lincoln Elementary"));
        Assert.Equal("JL", SharedText.Initials("Jordan Lee"));
        Assert.Equal("Site 42 · 10233", SharedDiff.Credential(p.Credential));
    }
}
