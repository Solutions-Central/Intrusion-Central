using XpIntrusion.Core.Config;
using XpIntrusion.Core.Events;
using XpIntrusion.Core.Feed;
using XpIntrusion.Core.Link;
using XpIntrusion.Core.Model;

namespace XpIntrusion.Core.Tests;

/// <summary>
/// Doors, outputs and how a panel is set up, on their way through the plugin: into XProtect's items,
/// into the history, to the clients, and onto the Workspace.
/// </summary>
public class PanelPartsTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 18, 9, 0, 0, TimeSpan.Zero);
    private static readonly Guid PanelId = new("11111111-2222-3333-4444-555555555555");

    private static PanelState Headquarters() => DemoSiteFeed.Build(Now).Panels.Single(p => p.Name == "Headquarters") with { Id = PanelId };

    private static IReadOnlyList<StoredItem> Applied(IReadOnlyList<PanelItemChange> plan, IReadOnlyList<StoredItem>? before = null)
    {
        var items = (before ?? Array.Empty<StoredItem>()).ToDictionary(i => i.Id);
        foreach (PanelItemChange change in plan)
        {
            if (change.Change == PanelItemChangeKind.Remove) items.Remove(change.Id);
            else items[change.Id] = new StoredItem(change.Kind, change.Id, change.ParentId, change.Number, change.Name, change.Facts.ToDictionary(f => f.Key, f => f.Value));
        }

        return items.Values.ToList();
    }

    [Fact]
    public void A_panel_seen_for_the_first_time_gets_an_item_for_everything_else_it_has()
    {
        PanelState panel = Headquarters();

        IReadOnlyList<PanelItemChange> plan = PanelItems.Plan(PanelItems.Wanted(panel), Array.Empty<StoredItem>());

        Assert.All(plan, c => Assert.Equal(PanelItemChangeKind.Create, c.Change));
        Assert.Equal(new[] { "Keypad 1", "Keypad 2", "Keypad 3", "Door Controller 1", "Input Module 1", "Wireless Receiver 1" },
            plan.Where(c => c.Kind == PanelItemKind.Device).Select(c => c.Name));
        Assert.Equal(new[] { "Door 1 · Front Entrance", "Door 2 · Server Room", "Door 3 · Loading Dock Office" }, plan.Where(c => c.Kind == PanelItemKind.Door).Select(c => c.Name));
        Assert.Equal(new[] { "Output 1 · Bell", "Output 4 · Yard Lights", "Output 5 · Yard Gate Motor" }, plan.Where(c => c.Kind == PanelItemKind.Output).Select(c => c.Name));
        Assert.Equal(new[] { "User Group 1 · Day Shift", "User Group 2 · Night Shift", "User Group 3 · Cleaning Crew", "No User Group" },
            plan.Where(c => c.Kind == PanelItemKind.UserGroup).Select(c => c.Name));
        Assert.Equal(6, plan.Count(c => c.Kind == PanelItemKind.User));
        Assert.Equal(new[] { "Authority Level 1 · Manager", "Authority Level 2 · Supervisor", "Authority Level 3 · Staff", "Authority Level 4 · Arm Only" },
            plan.Where(c => c.Kind == PanelItemKind.AuthorityLevel).Select(c => c.Name));
        Assert.Equal(new[] { "Schedule 1 · Mon to Fri · 10:30 PM", "Schedule 2 · Mon to Fri · 6:00 AM", "Schedule 3 · Off · Sat, Sun · 6:00 PM", "Schedule 4 · December 31 · 4:00 PM" },
            plan.Where(c => c.Kind == PanelItemKind.Schedule).Select(c => c.Name));

        // A group is made before the users that hang under it; everything else hangs under the panel.
        PanelItemChange ana = plan.Single(c => c.Kind == PanelItemKind.User && c.Number == 2);
        Assert.Equal(ItemIds.UserGroup(PanelId, 1), ana.ParentId);
        Assert.True(plan.ToList().FindIndex(c => c.Id == ana.ParentId) < plan.ToList().IndexOf(ana));
        Assert.Equal(ItemIds.UserGroup(PanelId, 0), plan.Single(c => c.Kind == PanelItemKind.User && c.Number == 1).ParentId);
        Assert.All(plan.Where(c => c.Kind != PanelItemKind.User), c => Assert.Equal(PanelId, c.ParentId));
    }

    [Fact]
    public void An_items_page_carries_what_the_panel_says_about_it()
    {
        IReadOnlyList<WantedItem> items = PanelItems.Wanted(Headquarters()).Items;
        string Fact(PanelItemKind kind, int number, string name) => items.Single(i => i.Kind == kind && i.Number == number).Facts.Single(f => f.Key == name).Value;

        Assert.Equal("Normal", Fact(PanelItemKind.Device, 7001, PanelItems.Status));
        Assert.Equal("1.1.22", Fact(PanelItemKind.Device, 7001, PanelItems.Firmware));
        Assert.Equal("Not Answering", Fact(PanelItemKind.Device, 7003, PanelItems.Status));
        Assert.Equal("Tampered", Fact(PanelItemKind.Device, 1001, PanelItems.Status));

        Assert.Equal("None", Fact(PanelItemKind.User, 1, PanelItems.Group));
        Assert.Equal("Level 1 · Manager in Areas 1 to 6", Fact(PanelItemKind.User, 1, PanelItems.Authority));
        Assert.Equal("User Group 1 · Day Shift", Fact(PanelItemKind.User, 2, PanelItems.Group));
        Assert.Equal("Level 2 · Supervisor in Areas 1, 2 and 4", Fact(PanelItemKind.User, 2, PanelItems.Authority));
        Assert.Equal("Level 3 · Staff in Areas 2 and 5", Fact(PanelItemKind.User, 4, PanelItems.Authority));
        Assert.Equal("None in Any Area", Fact(PanelItemKind.User, 13, PanelItems.Authority));

        Assert.Equal("Arm, Disarm, View Status and History", Fact(PanelItemKind.AuthorityLevel, 3, PanelItems.Allows));
        Assert.Equal("Mon to Fri at 10:30 PM", Fact(PanelItemKind.Schedule, 1, PanelItems.Runs));
        Assert.Equal(("Yes", "Does Not Run", "No"), (Fact(PanelItemKind.Schedule, 1, PanelItems.Enabled), Fact(PanelItemKind.Schedule, 1, PanelItems.Holidays), Fact(PanelItemKind.Schedule, 1, PanelItems.KeypadEdit)));

        // Every fact a page shows has words to show it under, and a door or an output has none: only its name and its cameras.
        Assert.All(items.SelectMany(i => i.Facts), f => Assert.False(string.IsNullOrWhiteSpace(PanelItems.Label(f.Key))));
        Assert.All(items, i => Assert.Equal(PanelItems.FactsOf(i.Kind), i.Facts.Select(f => f.Key)));
        Assert.Empty(PanelItems.FactsOf(PanelItemKind.Door));
    }

    [Fact]
    public void The_ids_of_these_items_do_not_change_between_versions_and_no_two_share_one()
    {
        // Rules, alarm definitions and camera choices refer to these. They were worked out once and must stay as they are.
        Assert.Equal(PanelItems.IdOf(PanelId, PanelItemKind.Door, 1), ItemIds.Door(PanelId, 1));
        Assert.Equal(ItemIds.Door(PanelId, 1), ItemIds.Door(PanelId, 1));

        var ids = new HashSet<Guid> { PanelId };
        foreach (PanelItemKind kind in Enum.GetValues<PanelItemKind>())
        {
            for (int n = 0; n <= 60; n++) Assert.True(ids.Add(PanelItems.IdOf(PanelId, kind, n)));
        }

        Assert.True(ids.Add(ItemIds.Area(PanelId, 1)));
        Assert.True(ids.Add(ItemIds.Point(PanelId, 1)));
        Assert.NotEqual(ItemIds.Door(PanelId, 1), ItemIds.Door(Guid.NewGuid(), 1));
    }

    [Fact]
    public void Nothing_is_done_when_the_items_already_match_the_panel()
    {
        PanelItemList wanted = PanelItems.Wanted(Headquarters());
        IReadOnlyList<StoredItem> stored = Applied(PanelItems.Plan(wanted, Array.Empty<StoredItem>()));

        Assert.Empty(PanelItems.Plan(wanted, stored));

        // Other things kept on an item, such as its cameras, are not the panel's business.
        IReadOnlyList<StoredItem> withCameras = stored.Select(s => s with { Facts = s.Facts.Concat(new[] { new KeyValuePair<string, string>("Camera1", "abc") }).ToDictionary(f => f.Key, f => f.Value) }).ToList();
        Assert.Empty(PanelItems.Plan(wanted, withCameras));
    }

    [Fact]
    public void A_new_name_or_a_changed_fact_updates_the_item_and_a_user_put_in_another_group_moves()
    {
        PanelState panel = Headquarters();
        IReadOnlyList<StoredItem> stored = Applied(PanelItems.Plan(PanelItems.Wanted(panel), Array.Empty<StoredItem>()));

        PanelProgramming programming = panel.Programming!;
        PanelState changed = panel with
        {
            Doors = panel.Doors!.Select(d => d.Number == 2 ? d with { Name = "Server Hall" } : d).ToList(),
            Programming = programming with
            {
                Users = programming.Users!.Select(u => u.Number == 3 ? u with { Group = 2 } : u).ToList(),
                Schedules = programming.Schedules!.Select(s => s.Number == 2 ? s with { Enabled = false } : s).ToList(),
            },
        };

        IReadOnlyList<PanelItemChange> plan = PanelItems.Plan(PanelItems.Wanted(changed), stored);

        Assert.Equal(new[]
        {
            (PanelItemChangeKind.Update, "Door 2 · Server Hall"),
            (PanelItemChangeKind.Move, "User 3 · Operator 3"),
            (PanelItemChangeKind.Update, "Schedule 2 · Off · Mon to Fri · 6:00 AM"),
        }, plan.Select(c => (c.Change, c.Name)));
        Assert.Equal(ItemIds.UserGroup(PanelId, 2), plan[1].ParentId);
        Assert.Equal("User Group 2 · Night Shift", plan[1].Facts.Single(f => f.Key == PanelItems.Group).Value);
        Assert.Empty(PanelItems.Plan(PanelItems.Wanted(changed), Applied(plan, stored)));
    }

    [Fact]
    public void A_user_the_panel_no_longer_has_is_removed_but_a_door_an_output_or_a_device_never_is()
    {
        PanelState panel = Headquarters();
        IReadOnlyList<StoredItem> stored = Applied(PanelItems.Plan(PanelItems.Wanted(panel), Array.Empty<StoredItem>()));

        PanelProgramming programming = panel.Programming!;
        PanelState less = panel with
        {
            Doors = panel.Doors!.Where(d => d.Number != 3).ToList(),
            Outputs = Array.Empty<OutputState>(),

            // As the set-up read lists them: only the devices that answer. The live list is not there yet.
            Devices = null,
            Programming = programming with
            {
                Devices = programming.Devices!.Where(d => d.Number != 7002).ToList(),
                Users = programming.Users!.Where(u => u.Group != 3).ToList(),
                Schedules = Array.Empty<PanelSchedule>(),
            },
        };

        IReadOnlyList<PanelItemChange> plan = PanelItems.Plan(PanelItems.Wanted(less), stored);

        // Both cleaners go, and the schedules. Their group has a name, so it stays listed, empty.
        // The keypad that was taken out stays and says it is not answering. Door 3 and the outputs are left as they are.
        Assert.Equal(new[]
        {
            (PanelItemChangeKind.Update, PanelItemKind.Device, 7002),
            (PanelItemChangeKind.Remove, PanelItemKind.Schedule, 4),
            (PanelItemChangeKind.Remove, PanelItemKind.Schedule, 3),
            (PanelItemChangeKind.Remove, PanelItemKind.Schedule, 2),
            (PanelItemChangeKind.Remove, PanelItemKind.Schedule, 1),
            (PanelItemChangeKind.Remove, PanelItemKind.User, 13),
            (PanelItemChangeKind.Remove, PanelItemKind.User, 12),
        }, plan.OrderBy(c => c.Change == PanelItemChangeKind.Remove ? 1 : 0).ThenByDescending(c => (int)c.Kind).ThenByDescending(c => c.Number).Select(c => (c.Change, c.Kind, c.Number)));

        PanelItemChange keypad = plan.Single(c => c.Kind == PanelItemKind.Device);
        Assert.Equal("Not Answering", keypad.Facts.Single(f => f.Key == PanelItems.Status).Value);
        Assert.Equal("1.1.22", keypad.Facts.Single(f => f.Key == PanelItems.Firmware).Value);

        // Said once: the next look finds nothing more to do.
        Assert.Empty(PanelItems.Plan(PanelItems.Wanted(less), Applied(plan, stored)));
    }

    [Fact]
    public void A_group_without_a_name_goes_when_its_last_user_does_and_the_user_goes_first()
    {
        var none = Array.Empty<KeyValuePair<int, int>>();
        PanelState With(params PanelUser[] users) => Headquarters() with
        {
            Doors = null,
            Outputs = null,
            Devices = null,
            Programming = new PanelProgramming(null, new[] { new PanelUserGroup(5, string.Empty) }, users, null, null),
        };

        IReadOnlyList<StoredItem> stored = Applied(PanelItems.Plan(PanelItems.Wanted(With(new PanelUser(1, "Ana", 5, none), new PanelUser(2, "Ben", 5, none))), Array.Empty<StoredItem>()));
        Assert.Equal(new[] { "User Group 5", "User 1 · Ana", "User 2 · Ben" }, stored.OrderBy(s => (int)s.Kind).ThenBy(s => s.Number).Select(s => s.Name));

        // Ben leaves the panel and Ana leaves the group. The group is then empty and unnamed, so it is no longer listed.
        IReadOnlyList<PanelItemChange> plan = PanelItems.Plan(PanelItems.Wanted(With(new PanelUser(1, "Ana", 0, none))), stored);

        Assert.Equal(new[]
        {
            (PanelItemChangeKind.Create, "No User Group"),
            (PanelItemChangeKind.Move, "User 1 · Ana"),
            (PanelItemChangeKind.Remove, "User 2 · Ben"),
            (PanelItemChangeKind.Remove, "User Group 5"),
        }, plan.Select(c => (c.Change, c.Name)));
    }

    [Fact]
    public void What_the_panel_has_not_been_read_for_is_left_exactly_as_it_is()
    {
        PanelState panel = Headquarters();
        IReadOnlyList<StoredItem> stored = Applied(PanelItems.Plan(PanelItems.Wanted(panel), Array.Empty<StoredItem>()));

        // The users could not be read this time, the doors were never told, and the set-up of another panel is not known at all.
        PanelState partly = panel with { Doors = null, Programming = panel.Programming! with { Users = null } };
        PanelItemList wanted = PanelItems.Wanted(partly);

        Assert.DoesNotContain(PanelItemKind.Door, wanted.Known);
        Assert.DoesNotContain(PanelItemKind.User, wanted.Known);
        Assert.DoesNotContain(PanelItemKind.UserGroup, wanted.Known);
        Assert.Contains(PanelItemKind.Schedule, wanted.Known);
        Assert.Empty(PanelItems.Plan(wanted, stored));

        Assert.Empty(PanelItems.Plan(PanelItems.Wanted(panel with { Outputs = null, Doors = null, Programming = null }), stored));

        // A panel that is not online says nothing about what it has.
        PanelItemList offline = PanelItems.Wanted(panel with { Connection = ConnectionState.Offline });
        Assert.Empty(offline.Known);
        Assert.Empty(PanelItems.Plan(offline, stored));
    }

    [Fact]
    public void Only_groups_with_a_name_or_a_user_are_listed_and_users_in_none_get_a_place_of_their_own()
    {
        var programming = new PanelProgramming(null,
            new[] { new PanelUserGroup(1, "Family"), new PanelUserGroup(2, string.Empty), new PanelUserGroup(3, string.Empty) },
            new[] { new PanelUser(1, "Ana", 0, Array.Empty<KeyValuePair<int, int>>()), new PanelUser(2, "Ben", 3, Array.Empty<KeyValuePair<int, int>>()), new PanelUser(3, "Cy", 9, Array.Empty<KeyValuePair<int, int>>()) },
            null, null);

        // Group 2 has neither. Group 9 is one the panel did not list, but a user is in it.
        Assert.Equal(new[] { "User Group 1 · Family", "User Group 3", "User Group 9", "No User Group" }, programming.ListedGroups().Select(PanelProgramming.GroupName));
        Assert.Empty(PanelProgramming.Unknown.ListedGroups());
    }

    [Fact]
    public void A_door_or_an_output_changing_is_an_event_about_the_panel_that_carries_its_number_and_name()
    {
        SiteSnapshot before = DemoSiteFeed.Build(Now);
        PanelState hq = before.Panels[0];
        SiteSnapshot after = before with
        {
            Panels = before.Panels.Select(p => p.Id != hq.Id ? p : p with
            {
                Doors = p.Doors!.Select(d => d.Number == 1 ? d with { Mode = DoorMode.Locked } : d.Number == 2 ? d with { Mode = DoorMode.Cycling } : d with { Mode = DoorMode.Secured }).ToList(),
                Outputs = p.Outputs!.Select(o => o.Number == 4 ? o with { IsOn = true } : o.Number == 1 ? o with { IsOn = false } : o).ToList(),
            }).ToList(),
        };

        IReadOnlyList<PanelEvent> events = EventDeriver.Between(before, after, Now);

        Assert.Equal(new[]
        {
            (PanelEventKind.OutputOff, 1, "Bell"), (PanelEventKind.OutputOn, 4, "Yard Lights"),
            (PanelEventKind.DoorLocked, 1, "Front Entrance"), (PanelEventKind.DoorCycled, 2, "Server Room"), (PanelEventKind.DoorSecured, 3, "Loading Dock Office"),
        }, events.Select(e => (e.Kind, e.PointNumber, e.PointName)));
        Assert.All(events, e => Assert.Equal((0, hq.Id), (e.AreaNumber, e.PanelId)));
        Assert.Equal(new[] { "Output", "Output", "Door", "Door", "Door" }, events.Select(e => e.NumberedAs));
        Assert.Equal("Front Entrance", events[2].Subject);

        // A door that let someone through locks again by itself: that it did is not news.
        Assert.Empty(EventDeriver.Between(after, after with
        {
            Panels = after.Panels.Select(p => p.Id != hq.Id ? p : p with { Doors = p.Doors!.Select(d => d.Number == 2 ? d with { Mode = DoorMode.Locked } : d).ToList() }).ToList(),
        }, Now));
    }

    [Fact]
    public void A_door_seen_for_the_first_time_has_not_changed_and_neither_has_any_when_doors_were_not_read_before()
    {
        SiteSnapshot site = DemoSiteFeed.Build(Now);
        SiteSnapshot without = site with { Panels = site.Panels.Select(p => p with { Doors = null, Outputs = null }).ToList() };
        SiteSnapshot fewer = site with { Panels = site.Panels.Select(p => p with { Doors = p.Doors?.Take(1).ToList(), Outputs = p.Outputs?.Take(1).ToList() }).ToList() };

        Assert.Empty(EventDeriver.Between(without, site, Now));
        Assert.Empty(EventDeriver.Between(site, without, Now));
        Assert.Empty(EventDeriver.Between(fewer, site, Now));
    }

    [Fact]
    public void Every_kind_of_event_has_a_name_a_label_and_an_id_of_its_own()
    {
        PanelEventKind[] kinds = Enum.GetValues<PanelEventKind>();

        Assert.Equal(kinds.Length, EventCatalog.All.Count);
        Assert.Equal(kinds.Length, EventCatalog.All.Select(e => e.Id).Distinct().Count());
        Assert.Equal(kinds.Length, EventCatalog.All.Select(e => e.Name).Distinct().Count());
        Assert.Equal(kinds.Length, kinds.Select(EventList.Label).Distinct().Count());
        Assert.Equal(EventLevel.Attention, EventCatalog.Of(PanelEventKind.DoorTrouble).Level);
        Assert.Equal(StatusTone.Trouble, EventList.Tone(PanelEventKind.DoorTrouble));

        // Pinned: rules and alarm definitions refer to these.
        Assert.Equal(new Guid("e025716a-73a0-4689-87c8-4338c8c9370f"), EventCatalog.Of(PanelEventKind.DoorUnlocked).Id);
        Assert.Equal(new Guid("eba00d8d-12f9-438c-b205-b090ef045e2e"), EventCatalog.Of(PanelEventKind.OutputOn).Id);

    }

    [Fact]
    public void A_door_or_output_change_an_operator_asked_for_carries_the_operators_name()
    {
        var ledger = new ActionLedger();
        PanelEvent Door(PanelEventKind kind, int number, int seconds) => new(0, Now.AddSeconds(seconds), kind, PanelId, "Head Office", 0, string.Empty, number, "Door");

        ledger.Asked("r1", PanelRequest.ForDoor(PanelId, 2, PanelAction.DoorUnlock), "Dana", Now);
        ledger.Asked("r2", PanelRequest.ForOutput(PanelId, 2, true), "Eli", Now);
        ledger.Asked("r3", PanelRequest.ForDoor(PanelId, 3, PanelAction.DoorUnsecure), "Fay", Now);
        ledger.Asked("r4", new PanelRequest(PanelId, PanelAction.SilenceBells, new[] { 1 }, Array.Empty<int>()), "Gus", Now);

        Assert.Equal("Dana", ledger.Name(Door(PanelEventKind.DoorUnlocked, 2, 1)).By);

        // Another door, and the same door a second time, are nobody's doing here.
        Assert.Equal(string.Empty, ledger.Name(Door(PanelEventKind.DoorUnlocked, 1, 2)).By);
        Assert.Equal(string.Empty, ledger.Name(Door(PanelEventKind.DoorUnlocked, 2, 3)).By);

        // Output 2 is not door 2 and not point 2.
        Assert.Equal(string.Empty, ledger.Name(Door(PanelEventKind.PointBypassed, 2, 4)).By);
        Assert.Equal("Eli", ledger.Name(Door(PanelEventKind.OutputOn, 2, 5)).By);

        // Ending a secure shows as the door being locked.
        Assert.Equal("Fay", ledger.Name(Door(PanelEventKind.DoorLocked, 3, 6)).By);
    }

    [Fact]
    public void Doors_and_outputs_reach_the_clients_with_the_site_and_how_the_panel_is_set_up_never_does()
    {
        SiteSnapshot site = DemoSiteFeed.Build(Now);
        string text = LinkJson.Write(new SnapshotMessage(7, site));

        SiteSnapshot read = LinkJson.ReadSnapshot(text).Snapshot!;

        PanelState hq = read.Panels[0], annex = read.Panels[1];
        Assert.Equal(new[] { (1, "Front Entrance", DoorMode.Unlocked), (2, "Server Room", DoorMode.Locked), (3, "Loading Dock Office", DoorMode.Locked) }, hq.Doors!.Select(d => (d.Number, d.Name, d.Mode)));
        Assert.Equal(new[] { (1, "Bell", true), (4, "Yard Lights", false), (5, "Yard Gate Motor", false) }, hq.Outputs!.Select(o => (o.Number, o.Name, o.IsOn)));
        Assert.Equal(site.Panels[0].Doors![0].LastChange, hq.Doors![0].LastChange);

        // None is not the same as not known: the Annex has none, and says so.
        Assert.Empty(annex.Doors!);
        Assert.Empty(annex.Outputs!);
        SiteSnapshot unknown = LinkJson.ReadSnapshot(LinkJson.Write(new SnapshotMessage(8, site with { Panels = site.Panels.Select(p => p with { Doors = null, Outputs = null }).ToList() }))).Snapshot!;
        Assert.All(unknown.Panels, p => Assert.Null(p.Doors));
        Assert.All(unknown.Panels, p => Assert.Null(p.Outputs));

        // The panel's users, groups, levels and schedules stay on the Event Server.
        Assert.NotNull(site.Panels[0].Programming);
        Assert.Null(hq.Programming);
        Assert.DoesNotContain("Operator 3", text);
        Assert.DoesNotContain("Cleaning Crew", text);
        Assert.DoesNotContain("Manager", text);

        // A door changing is something new to send; the set-up being read again is not.
        Assert.NotEqual(LinkJson.Content(site), LinkJson.Content(site with
        {
            Panels = site.Panels.Select((p, i) => i != 0 ? p : p with { Doors = p.Doors!.Select(d => d with { Mode = DoorMode.Secured }).ToList() }).ToList(),
        }));
        Assert.Equal(LinkJson.Content(site), LinkJson.Content(site with { Panels = site.Panels.Select(p => p with { Programming = PanelProgramming.Unknown }).ToList() }));
    }

    [Fact]
    public void A_request_about_a_door_or_an_output_crosses_to_the_server_whole_and_one_that_names_none_is_refused()
    {
        CommandMessage door = LinkJson.ReadCommand(LinkJson.Write(new CommandMessage("r1", "Dana", PanelRequest.ForDoor(PanelId, 2, PanelAction.DoorSecure))));
        CommandMessage output = LinkJson.ReadCommand(LinkJson.Write(new CommandMessage("r2", "Dana", PanelRequest.ForOutput(PanelId, 300, false))));
        CommandMessage bells = LinkJson.ReadCommand(LinkJson.Write(new CommandMessage("r3", "Dana", new PanelRequest(PanelId, PanelAction.SilenceBells, new[] { 2, 3 }, Array.Empty<int>()))));

        Assert.Equal((PanelAction.DoorSecure, 2), (door.Request.Action, door.Request.DoorNumbers.Single()));
        Assert.Empty(door.Request.OutputNumbers);
        Assert.Equal((PanelAction.OutputOff, 300), (output.Request.Action, output.Request.OutputNumbers.Single()));
        Assert.Equal((PanelAction.SilenceBells, 2), (bells.Request.Action, bells.Request.Areas.Count));
        Assert.Null(bells.Request.Doors);

        // Doors named on a request that is not about doors mean nothing and are dropped.
        string stray = LinkJson.Write(new CommandMessage("r4", "Dana", new PanelRequest(PanelId, PanelAction.Disarm, new[] { 1 }, Array.Empty<int>(), Doors: new[] { 5 })));
        Assert.Null(LinkJson.ReadCommand(stray).Request.Doors);

        string noDoor = LinkJson.Write(new CommandMessage("r5", "Dana", new PanelRequest(PanelId, PanelAction.DoorUnlock, Array.Empty<int>(), Array.Empty<int>())));
        string noOutput = LinkJson.Write(new CommandMessage("r6", "Dana", new PanelRequest(PanelId, PanelAction.OutputOn, Array.Empty<int>(), Array.Empty<int>())));
        Assert.Throws<FormatException>(() => LinkJson.ReadCommand(noDoor));
        Assert.Throws<FormatException>(() => LinkJson.ReadCommand(noOutput));
    }

    [Fact]
    public void A_panels_doors_and_outputs_are_listed_after_its_areas_and_open_when_asked()
    {
        SiteSnapshot site = DemoSiteFeed.Build(Now);
        string id = site.Panels[0].Id.ToString("N");
        var open = new Dictionary<string, bool> { ["dg:" + id] = true, ["og:" + id] = true };

        IReadOnlyList<WorkspaceRow> rows = WorkspaceTree.Build(site, site.Panels[0].Id, WorkspaceStatusFilter.All, open);

        WorkspaceRow doors = rows.Single(r => r.Name == "Doors"), outputs = rows.Single(r => r.Name == "Outputs");
        Assert.Equal(("3 Doors", "1 Unlocked", StatusTone.Bypassed, true), (doors.Detail, doors.StatusText, doors.Tone, doors.IsExpanded));
        Assert.Equal(("3 Outputs", "1 On", StatusTone.Armed), (outputs.Detail, outputs.StatusText, outputs.Tone));
        Assert.True(rows.ToList().IndexOf(doors) > rows.ToList().FindLastIndex(r => r.Kind == WorkspaceRowKind.Area));

        Assert.Equal(new[] { ("D1", "Front Entrance", "Unlocked", StatusTone.Bypassed), ("D2", "Server Room", "Locked", StatusTone.Normal), ("D3", "Loading Dock Office", "Locked", StatusTone.Normal) },
            rows.Where(r => r.Kind == WorkspaceRowKind.Door).Select(r => (r.Number, r.Name, r.StatusText, r.Tone)));
        Assert.Equal(new[] { ("O1", "Bell", "On", StatusTone.Armed), ("O4", "Yard Lights", "Off", StatusTone.Quiet), ("O5", "Yard Gate Motor", "Off", StatusTone.Quiet) },
            rows.Where(r => r.Kind == WorkspaceRowKind.Output).Select(r => (r.Number, r.Name, r.StatusText, r.Tone)));

        // A panel with neither has neither heading.
        Assert.DoesNotContain(WorkspaceTree.Build(site, site.Panels[1].Id, WorkspaceStatusFilter.All), r => r.Kind == WorkspaceRowKind.Group);
    }

    [Fact]
    public void A_door_in_trouble_opens_the_doors_by_itself_and_is_found_by_the_filters_for_trouble()
    {
        SiteSnapshot calm = DemoSiteFeed.Build(Now);
        SiteSnapshot site = calm with
        {
            Panels = calm.Panels.Select((p, i) => i != 2 ? p : p with { Doors = p.Doors!.Select(d => d with { Mode = DoorMode.Trouble }).ToList() }).ToList(),
        };
        Guid distribution = site.Panels[2].Id;
        var openPanel = new Dictionary<string, bool> { ["p:" + distribution.ToString("N")] = true };

        IReadOnlyList<WorkspaceRow> rows = WorkspaceTree.Build(site, distribution, WorkspaceStatusFilter.All, openPanel);
        WorkspaceRow doors = rows.Single(r => r.Name == "Doors");
        Assert.Equal(("Trouble", StatusTone.Trouble, true), (doors.StatusText, doors.Tone, doors.IsExpanded));
        Assert.Equal(("Trouble", StatusTone.Trouble), (rows.Single(r => r.Kind == WorkspaceRowKind.Door).StatusText, rows.Single(r => r.Kind == WorkspaceRowKind.Door).Tone));

        // A door in trouble cannot be told anything.
        Assert.Empty(WorkspaceActions.For(site, rows.Single(r => r.Kind == WorkspaceRowKind.Door).Key));

        Assert.Single(WorkspaceTree.Build(site, distribution, WorkspaceStatusFilter.Trouble), r => r.Kind == WorkspaceRowKind.Door);
        Assert.Single(WorkspaceTree.Build(site, distribution, WorkspaceStatusFilter.NeedsAttention), r => r.Kind == WorkspaceRowKind.Door);
        Assert.DoesNotContain(WorkspaceTree.Build(site, distribution, WorkspaceStatusFilter.Bypassed), r => r.Kind == WorkspaceRowKind.Door || r.Kind == WorkspaceRowKind.Output);
        Assert.DoesNotContain(WorkspaceTree.Build(calm, distribution, WorkspaceStatusFilter.Trouble), r => r.Kind == WorkspaceRowKind.Group);
    }

    [Fact]
    public void Who_the_panel_says_made_a_change_is_on_its_event_and_an_operators_name_goes_over_automation()
    {
        SiteSnapshot before = DemoSiteFeed.Build(Now);
        PanelState hq = before.Panels[0];
        SiteSnapshot after = before with
        {
            Panels = before.Panels.Select(p => p.Id != hq.Id ? p : p with
            {
                Areas = p.Areas.Select(a =>
                    a.Number == 2 ? a with { ArmState = ArmState.Disarmed, ChangedBy = "Sam" }
                    : a.Number == 3 ? a with { ArmState = ArmState.Disarmed, ChangedBy = "Automation" }
                    : a.Number == 4 ? a with { ArmState = ArmState.Disarmed, ChangedBy = "Automation" }
                    : a.Number == 1 ? a with { Points = a.Points.Select(pt => pt.Number == 1 ? pt with { Status = PointStatus.Bypassed, ChangedBy = "Ana" } : pt).ToList() }
                    : a).ToList(),
                Doors = p.Doors!.Select(d => d.Number == 2 ? d with { Mode = DoorMode.Unlocked, ChangedBy = "Ana" } : d).ToList(),
            }).ToList(),
        };

        // An operator asked XProtect to disarm area 4 a moment before.
        var ledger = new ActionLedger();
        ledger.Asked("r1", new PanelRequest(hq.Id, PanelAction.Disarm, new[] { 4 }, Array.Empty<int>()), "Dana", Now.AddSeconds(-2));

        List<PanelEvent> events = EventDeriver.Between(before, after, Now).Select(ledger.Name).ToList();
        string By(PanelEventKind kind, int area, int point = 0) => events.Single(e => e.Kind == kind && e.AreaNumber == area && e.PointNumber == point).By;

        // The keypad user, as the panel named them. Another system. And this system, with the operator who asked.
        Assert.Equal("Sam", By(PanelEventKind.AreaDisarmed, 2));
        Assert.Equal("Automation", By(PanelEventKind.AreaDisarmed, 3));
        Assert.Equal("Dana", By(PanelEventKind.AreaDisarmed, 4));
        Assert.Equal("Ana", By(PanelEventKind.PointBypassed, 1, 1));
        Assert.Equal("Ana", By(PanelEventKind.DoorUnlocked, 0, 2));

        // The name is the Event Server's to know. It is not in what the clients are sent as the site; they get it on the event.
        Assert.DoesNotContain("Sam", LinkJson.Write(new SnapshotMessage(1, after)));
        Assert.Equal(LinkJson.Content(after), LinkJson.Content(after with { Panels = after.Panels.Select(p => p with { Areas = p.Areas.Select(a => a with { ChangedBy = string.Empty }).ToList() }).ToList() }));
        Assert.Contains("\"by\":\"Sam\"", LinkJson.WriteEvent(events.Single(e => e.Kind == PanelEventKind.AreaDisarmed && e.AreaNumber == 2)));
    }

    [Fact]
    public void Something_wrong_with_the_panel_itself_is_an_event_when_it_starts_and_when_it_clears()
    {
        SiteSnapshot calm = DemoSiteFeed.Build(Now);
        SiteSnapshot With(params string[] troubles) => calm with { Panels = calm.Panels.Select((p, i) => i != 1 ? p : p with { Troubles = troubles }).ToList() };
        PanelState annex = calm.Panels[1];

        // Mains power fails, then the battery runs low as well, then the power is back.
        PanelEvent failed = Assert.Single(EventDeriver.Between(With(), With("Mains Power Failure"), Now));
        Assert.Equal((PanelEventKind.PanelTrouble, annex.Id, 0, 0, "Mains Power Failure"), (failed.Kind, failed.PanelId, failed.AreaNumber, failed.PointNumber, failed.PointName));
        Assert.Equal("Mains Power Failure", failed.Subject);

        Assert.Equal(new[] { (PanelEventKind.PanelTrouble, "Battery Low"), (PanelEventKind.PanelTroubleCleared, "Mains Power Failure") },
            EventDeriver.Between(With("Mains Power Failure"), With("Battery Low"), Now).Select(e => (e.Kind, e.PointName)));

        // Nothing is said when it was not known before, or is not known now. A panel event without a trouble is still about the panel.
        Assert.Empty(EventDeriver.Between(calm, With("Battery Low"), Now));
        Assert.Empty(EventDeriver.Between(With("Battery Low"), calm, Now));
        Assert.Equal("Annex", new PanelEvent(0, Now, PanelEventKind.PanelOffline, annex.Id, "Annex", 0, string.Empty, 0, string.Empty).Subject);

        // It is listed with the faults and troubles, quietly once cleared.
        Assert.True(EventList.Matches(EventTypeFilter.FaultsAndTroubles, PanelEventKind.PanelTrouble));
        Assert.Equal(("Panel Trouble", StatusTone.Trouble), (EventList.Label(PanelEventKind.PanelTrouble), EventList.Tone(PanelEventKind.PanelTrouble)));
        Assert.Equal(("Trouble Cleared", StatusTone.Normal), (EventList.Label(PanelEventKind.PanelTroubleCleared), EventList.Tone(PanelEventKind.PanelTroubleCleared)));
    }

    [Fact]
    public void A_panels_troubles_its_firmware_and_an_areas_delay_reach_the_clients_and_show_in_the_workspace()
    {
        SiteSnapshot calm = DemoSiteFeed.Build(Now);
        SiteSnapshot site = calm with
        {
            Panels = calm.Panels.Select((p, i) => i != 1 ? p : p with
            {
                Troubles = new[] { "Mains Power Failure", "Battery Low" },
                Firmware = "3.15.24",
                Areas = p.Areas.Select(a => a.Number == 2 ? a with { Delay = AreaDelay.Entry } : a).ToList(),
            }).ToList(),
        };

        PanelState read = LinkJson.ReadSnapshot(LinkJson.Write(new SnapshotMessage(3, site))).Snapshot!.Panels[1];
        Assert.Equal(new[] { "Mains Power Failure", "Battery Low" }, read.Troubles);
        Assert.Equal("3.15.24", read.Firmware);
        Assert.Equal(new[] { AreaDelay.None, AreaDelay.Entry }, read.Areas.Select(a => a.Delay));

        // Not known is not the same as nothing wrong, and a trouble starting is something new to send.
        PanelState other = LinkJson.ReadSnapshot(LinkJson.Write(new SnapshotMessage(3, site))).Snapshot!.Panels[2];
        Assert.Null(other.Troubles);
        Assert.Equal(string.Empty, other.Firmware);
        Assert.NotEqual(LinkJson.Content(calm), LinkJson.Content(site));

        var open = new Dictionary<string, bool> { ["p:" + site.Panels[1].Id.ToString("N")] = true };
        IReadOnlyList<WorkspaceRow> rows = WorkspaceTree.Build(site, site.Panels[1].Id, WorkspaceStatusFilter.All, open);
        Assert.Equal(("Trouble", StatusTone.Trouble, "2 Areas · 31 Points · Mains Power Failure, Battery Low"), (rows[0].StatusText, rows[0].Tone, rows[0].Detail));
        Assert.Equal("12 Points · Entry Delay Running", rows.Single(r => r.Name == "A2 - Annex Storage").Detail);

        // An alarm still comes first, and a panel with nothing wrong reads as before.
        PanelState hq = site.Panels[0] with { Troubles = new[] { "Battery Low" } };
        Assert.Equal("Alarm", WorkspaceTree.Build(site with { Panels = new[] { hq } }, null, WorkspaceStatusFilter.All)[0].StatusText);
        Assert.Equal("Normal", WorkspaceTree.Build(calm with { Panels = new[] { calm.Panels[1] with { Troubles = Array.Empty<string>() } } }, null, WorkspaceStatusFilter.All)[0].StatusText);
    }

    [Fact]
    public void The_activity_list_is_narrowed_by_what_the_operator_types()
    {
        PanelEvent Make(long n, PanelEventKind kind, int area, string areaName, int point, string pointName, string by = "") =>
            new(n, Now.AddMinutes(-n), kind, PanelId, "Head Office", area, areaName, point, pointName, by);
        var events = new[]
        {
            Make(1, PanelEventKind.PointFaulted, 2, "Warehouse", 14, "Loading Dock Door"),
            Make(2, PanelEventKind.AreaDisarmed, 2, "Warehouse", 0, string.Empty, "Sam"),
            Make(3, PanelEventKind.PointAlarm, 1, "Lobby", 2, "Lobby Motion"),
            Make(4, PanelEventKind.DoorUnlocked, 0, string.Empty, 1, "Front Entrance", "Dana"),
            Make(5, PanelEventKind.PointFaulted, 1, "Lobby", 114, "Side Door"),
        };
        long[] Found(string find) => EventList.Build(events, EventTypeFilter.All, null, EventRange.Last24Hours, Now, find).Rows.Where(r => !r.IsDay).Select(r => r.Number).ToArray();

        // A name, in any case, in part. An area. A person. What happened.
        Assert.Equal(new long[] { 1 }, Found("dock"));
        Assert.Equal(new long[] { 1, 2 }, Found("WAREHOUSE"));
        Assert.Equal(new long[] { 2 }, Found("sam"));
        Assert.Equal(new long[] { 3 }, Found("alarm"));
        Assert.Equal(new long[] { 4 }, Found("unlocked"));

        // A number is that point or that area exactly: 14 is not 114, and 2 is area 2 and point 2.
        Assert.Equal(new long[] { 1 }, Found("14"));
        Assert.Equal(new long[] { 1, 2, 3 }, Found("2"));

        // Every word has to be found. Nothing typed finds everything.
        Assert.Equal(new long[] { 1, 5 }, Found("door faulted"));
        Assert.Empty(Found("door sam"));
        Assert.Equal(5, Found("  ").Length);
        Assert.Equal(5, Found(null!).Length);

        // The same on the Event Server for a custom range, and the words cross with the search.
        var query = new EventQuery(Now.AddDays(-1), Now, EventTypeFilter.All, null, Find: "lobby");
        Assert.Equal(new long[] { 5, 3 }, EventSearch.Run(events, query).Events.Select(e => e.Number));
        EventQuery read = LinkJson.ReadEventSearchRequest(LinkJson.WriteEventSearchRequest("r1", query), out _);
        Assert.Equal("lobby", read.Find);
        Assert.Equal(string.Empty, LinkJson.ReadEventSearchRequest(LinkJson.WriteEventSearchRequest("r2", query with { Find = string.Empty }), out _).Find);
    }

    [Fact]
    public void The_activity_list_is_saved_as_a_file_a_spreadsheet_opens()
    {
        var events = new[]
        {
            new PanelEvent(7, new DateTimeOffset(2026, 11, 18, 15, 4, 5, TimeSpan.Zero), PanelEventKind.AreaDisarmed, PanelId, "Head Office", 2, "Warehouse, East", 0, string.Empty, "Sam"),
            new PanelEvent(6, new DateTimeOffset(2026, 11, 18, 3, 0, 0, TimeSpan.Zero), PanelEventKind.PointAlarm, PanelId, "Head Office", 2, "Warehouse, East", 14, "=Dock \"A\" Door"),
            new PanelEvent(5, new DateTimeOffset(2026, 11, 18, 2, 0, 0, TimeSpan.Zero), PanelEventKind.PanelTrouble, PanelId, "Head Office", 0, string.Empty, 0, "Battery Low"),
        };

        string[] lines = EventList.ToCsv(events, TimeSpan.FromHours(-5)).Split(new[] { "\r\n" }, StringSplitOptions.RemoveEmptyEntries);

        // The reader's own time, a cell with a comma in quotes, and a name that begins like a formula made plain text.
        Assert.Equal("Date,Time,Event,Number,Name,Area,Panel,By", lines[0]);
        Assert.Equal("2026-11-18,10:04:05,Area Disarmed,,\"Warehouse, East\",\"A2 - Warehouse, East\",Head Office,Sam", lines[1]);
        Assert.Equal("2026-11-17,22:00:00,Point Alarm,P14,\"'=Dock \"\"A\"\" Door\",\"A2 - Warehouse, East\",Head Office,", lines[2]);
        Assert.Equal("2026-11-17,21:00:00,Panel Trouble,,Battery Low,,Head Office,", lines[3]);

        // Every event the filters ask for is in it, however many the page has room to list.
        var many = Enumerable.Range(1, 800).Select(n => new PanelEvent(n, Now.AddSeconds(-n), PanelEventKind.PointFaulted, PanelId, "Head Office", 1, "Lobby", 3, "Door")).ToList();
        Assert.Equal(800, EventList.Select(many, EventTypeFilter.All, null, EventRange.LastHour, Now).Count);
        Assert.Equal(300, EventList.Build(many, EventTypeFilter.All, null, EventRange.LastHour, Now).Shown);
    }

    [Fact]
    public async Task An_area_disarmed_after_an_alarm_offers_to_clear_its_alarm_memory_and_only_then()
    {
        var feed = new DemoSiteFeed(() => Now);
        feed.Start();
        PanelState hq = feed.Current.Panels[0];
        string warehouse = "a:" + hq.Id.ToString("N") + ":2";
        Assert.DoesNotContain("Clear Alarm Memory", WorkspaceActions.For(feed.Current, warehouse).Select(a => a.Label));

        // Disarmed while point 14 is in alarm: the panel remembers it.
        await feed.SendAsync(new PanelRequest(hq.Id, PanelAction.Disarm, new[] { 2 }, Array.Empty<int>()), CancellationToken.None);
        AreaState area = feed.Current.Panels[0].Areas.Single(a => a.Number == 2);
        Assert.Equal(new[] { 14 }, area.AlarmMemoryPoints);
        // The door that caused it is still open, so the area is not ready to arm either.
        Assert.Equal("41 Points · Not Ready to Arm · Alarm Memory", WorkspaceTree.Build(feed.Current, hq.Id, WorkspaceStatusFilter.All).Single(r => r.Name == "A2 - Warehouse").Detail);

        RowAction clear = WorkspaceActions.For(feed.Current, warehouse).Single(a => a.Label == "Clear Alarm Memory");
        Assert.Equal((PanelAction.ClearAlarmMemory, "Clear the Alarm Memory in A2 - Warehouse?"), (clear.Request.Action, clear.Question));
        Assert.Equal("On Headquarters. The keypads stop showing the alarm on Point 14. Nothing else changes: the area stays disarmed.", clear.Detail);
        Assert.Equal(new[] { "ARM_DISARM" }, XpIntrusion.Core.Link.PanelPermissions.Needed(clear.Request));

        // It reaches the clients, and a clear is carried across to the server whole.
        AreaState read = LinkJson.ReadSnapshot(LinkJson.Write(new SnapshotMessage(1, feed.Current))).Snapshot!.Panels[0].Areas.Single(a => a.Number == 2);
        Assert.Equal(new[] { 14 }, read.AlarmMemoryPoints);
        Assert.Equal(PanelAction.ClearAlarmMemory, LinkJson.ReadCommand(LinkJson.Write(new CommandMessage("r", "Dana", clear.Request))).Request.Action);

        Assert.True((await feed.SendAsync(clear.Request, CancellationToken.None)).Succeeded);
        Assert.False(feed.Current.Panels[0].Areas.Single(a => a.Number == 2).HasAlarmMemory);
        Assert.DoesNotContain("Clear Alarm Memory", WorkspaceActions.For(feed.Current, warehouse).Select(a => a.Label));
    }
}