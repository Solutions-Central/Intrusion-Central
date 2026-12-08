using XpIntrusion.Core.Config;
using XpIntrusion.Core.Model;

namespace XpIntrusion.Core.Tests;

public class ItemPlanTests
{
    [Fact]
    public void A_panels_sections_are_listed_in_the_order_they_hang_under_it()
    {
        Assert.Equal(new[] { "Keypads and Devices", "Areas", "Doors", "Outputs", "User Groups", "Authority Levels", "Schedules" },
            PanelSections.All.Select(PanelSections.Name));

        // Areas, doors and outputs follow the panel as it changes. The rest is how the panel is set up, read about once an hour.
        Assert.Equal(new[] { PanelSection.Areas, PanelSection.Doors, PanelSection.Outputs }, PanelSections.All.Where(PanelSections.IsLive));
        Assert.StartsWith("Read from the panel and kept in step with it.", PanelSections.Status(PanelSection.Doors));
        Assert.Contains("about once an hour", PanelSections.Status(PanelSection.Schedules));
        Assert.All(PanelSections.All, s => Assert.False(string.IsNullOrWhiteSpace(PanelSections.About(s))));
    }

    [Fact]
    public void A_section_has_an_id_of_its_own_that_never_changes_and_is_found_again_from_it()
    {
        var panel = new Guid("40ca76f9-9787-42f2-84d5-fe6b1b7c3c0d");
        var other = new Guid("11111111-2222-3333-4444-555555555555");

        // Pinned: the Management Client remembers which line was open by these.
        Assert.Equal((int)PanelSection.Areas, 2);
        Assert.Equal(ItemIds.Section(panel, PanelSection.Areas), ItemIds.Section(panel, PanelSection.Areas));
        Assert.Equal(7, PanelSections.All.Select(s => ItemIds.Section(panel, s)).Distinct().Count());
        Assert.NotEqual(ItemIds.Section(panel, PanelSection.Areas), ItemIds.Section(other, PanelSection.Areas));
        Assert.NotEqual(ItemIds.Section(panel, PanelSection.Areas), ItemIds.Area(panel, 2));

        Assert.Equal(PanelSection.Outputs, PanelSections.Find(panel, ItemIds.Section(panel, PanelSection.Outputs)));
        Assert.Null(PanelSections.Find(other, ItemIds.Section(panel, PanelSection.Outputs)));
        Assert.Null(PanelSections.Find(panel, Guid.NewGuid()));
    }

    private static readonly Guid PanelId = new("11111111-2222-3333-4444-555555555555");
    private static readonly Guid OtherPanel = new("99999999-2222-3333-4444-555555555555");

    [Fact]
    public void The_same_area_or_point_always_gets_the_same_id_and_no_two_share_one()
    {
        Assert.Equal(ItemIds.Point(PanelId, 14), ItemIds.Point(PanelId, 14));

        var ids = new HashSet<Guid> { PanelId };
        for (int n = 1; n <= 600; n++)
        {
            Assert.True(ids.Add(ItemIds.Area(PanelId, n)));
            Assert.True(ids.Add(ItemIds.Point(PanelId, n)));
            Assert.True(ids.Add(ItemIds.Point(OtherPanel, n)));
        }
    }

    [Fact]
    public void Ids_do_not_change_between_versions()
    {
        // Rules and alarm definitions store these. A change here would cut every one of them loose.
        // The values below were worked out once, outside this code, and must stay as they are.
        Assert.Equal(new Guid("03cedfcc-9b82-ad79-81fd-8f4a2bb469ae"), ItemIds.Area(PanelId, 2));
        Assert.Equal(new Guid("784cd394-98e3-93ea-3198-66bef234ee80"), ItemIds.Point(PanelId, 14));
    }

    [Fact]
    public void A_panel_seen_for_the_first_time_gets_an_item_for_every_area_and_then_every_point()
    {
        PanelState panel = Online(
            Area(1, "Lobby", Point(1, "Front Door"), Point(2, "Lobby Motion")),
            Area(2, "Warehouse", Point(14, "Loading Dock Door")));

        IReadOnlyList<ItemChange> plan = ItemPlan.For(panel, Array.Empty<ItemRecord>());

        Assert.All(plan, c => Assert.Equal(ItemChangeKind.Create, c.Kind));
        Assert.Equal(
            new[] { "Area 1 · Lobby", "Area 2 · Warehouse", "Point 1 · Front Door", "Point 2 · Lobby Motion", "Point 14 · Loading Dock Door" },
            plan.Select(c => c.Name));

        // Areas hang under the panel, points under their area.
        Assert.All(plan.Where(c => !c.IsPoint), c => Assert.Equal(PanelId, c.ParentId));
        Assert.Equal(ItemIds.Area(PanelId, 2), plan.Single(c => c.Number == 14).ParentId);
        Assert.Equal(ItemIds.Point(PanelId, 14), plan.Single(c => c.Number == 14).Id);
    }

    [Fact]
    public void Nothing_is_done_when_the_items_already_match_the_panel()
    {
        PanelState panel = Online(Area(1, "Lobby", Point(1, "Front Door")));
        IReadOnlyList<ItemRecord> existing = Applied(ItemPlan.For(panel, Array.Empty<ItemRecord>()));

        Assert.Empty(ItemPlan.For(panel, existing));
    }

    [Fact]
    public void New_text_on_the_panel_renames_the_item_and_a_new_point_is_added()
    {
        IReadOnlyList<ItemRecord> existing = Applied(ItemPlan.For(Online(Area(1, "Lobby", Point(1, "Front Door"))), Array.Empty<ItemRecord>()));
        PanelState now = Online(Area(1, "Reception", Point(1, "Front Door"), Point(2, "Side Door")));

        IReadOnlyList<ItemChange> plan = ItemPlan.For(now, existing);

        Assert.Equal(
            new[] { (ItemChangeKind.Rename, "Area 1 · Reception"), (ItemChangeKind.Create, "Point 2 · Side Door") },
            plan.Select(c => (c.Kind, c.Name)));
    }

    [Fact]
    public void A_point_assigned_to_another_area_moves_and_keeps_its_id()
    {
        IReadOnlyList<ItemRecord> existing = Applied(ItemPlan.For(Online(Area(1, "Lobby", Point(7, "Hall Motion")), Area(2, "Offices")), Array.Empty<ItemRecord>()));
        PanelState now = Online(Area(1, "Lobby"), Area(2, "Offices", Point(7, "Hall Motion")));

        ItemChange move = Assert.Single(ItemPlan.For(now, existing));

        Assert.Equal((ItemChangeKind.Move, ItemIds.Point(PanelId, 7), ItemIds.Area(PanelId, 2)), (move.Kind, move.Id, move.ParentId));
    }

    [Fact]
    public void Nothing_is_removed_when_an_area_or_point_is_no_longer_reported()
    {
        IReadOnlyList<ItemRecord> existing = Applied(ItemPlan.For(Online(Area(1, "Lobby", Point(1, "Front Door"), Point(2, "Side Door"))), Array.Empty<ItemRecord>()));

        Assert.Empty(ItemPlan.For(Online(Area(1, "Lobby", Point(1, "Front Door"))), existing));
        Assert.Empty(ItemPlan.For(Online(), existing));
    }

    [Theory]
    [InlineData(ConnectionState.Offline)]
    [InlineData(ConnectionState.Connecting)]
    public void A_panel_that_is_not_online_says_nothing_about_what_it_has(ConnectionState connection)
    {
        PanelState panel = Online(Area(1, "Lobby", Point(1, "Front Door"))) with { Connection = connection };

        Assert.Empty(ItemPlan.For(panel, Array.Empty<ItemRecord>()));
    }

    [Fact]
    public void An_area_or_point_without_text_is_named_by_its_number_alone()
    {
        IReadOnlyList<ItemChange> plan = ItemPlan.For(Online(Area(3, "  ", Point(9, ""))), Array.Empty<ItemRecord>());

        Assert.Equal(new[] { "Area 3", "Point 9" }, plan.Select(c => c.Name));
    }

    private static IReadOnlyList<ItemRecord> Applied(IReadOnlyList<ItemChange> plan) =>
        plan.Select(c => new ItemRecord(c.Id, c.ParentId, c.IsPoint, c.Number, c.Name)).ToList();

    private static PanelState Online(params AreaState[] areas) => new(PanelId, "Head Office", PanelModel.B9512G, ConnectionState.Online, areas);

    private static AreaState Area(int number, string name, params PointState[] points) => new(number, name, ArmState.Disarmed, points.Length, points, null);

    private static PointState Point(int number, string name) => new(number, name, PointKind.Other, PointStatus.Normal, null);
}
