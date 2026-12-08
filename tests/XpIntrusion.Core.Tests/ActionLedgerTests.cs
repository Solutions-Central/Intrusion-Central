using XpIntrusion.Core.Events;
using XpIntrusion.Core.Feed;
using XpIntrusion.Core.Link;

namespace XpIntrusion.Core.Tests;

public class ActionLedgerTests
{
    private static readonly DateTimeOffset T0 = new(2026, 11, 18, 9, 30, 0, TimeSpan.FromHours(-6));
    private static readonly Guid Hq = new("11111111-2222-3333-4444-555555555555");
    private static readonly Guid Annex = new("99999999-2222-3333-4444-555555555555");
    private static readonly int[] None = Array.Empty<int>();

    private static PanelEvent Area(PanelEventKind kind, int area, double seconds, Guid? panel = null) =>
        new(0, T0.AddSeconds(seconds), kind, panel ?? Hq, "Headquarters", area, "Area " + area, 0, string.Empty);

    private static PanelEvent Point(PanelEventKind kind, int point, double seconds) =>
        new(0, T0.AddSeconds(seconds), kind, Hq, "Headquarters", 2, "Warehouse", point, "Point " + point);

    [Fact]
    public void A_change_that_follows_what_an_operator_asked_for_carries_the_operators_name()
    {
        var ledger = new ActionLedger();
        ledger.Asked("r1", new PanelRequest(Hq, PanelAction.Disarm, new[] { 2 }, None), "LAB\\alex", T0);

        Assert.Equal("LAB\\alex", ledger.Name(Area(PanelEventKind.AreaDisarmed, 2, 1)).By);
    }

    [Fact]
    public void Only_the_change_that_was_asked_for_is_named()
    {
        var ledger = new ActionLedger();
        ledger.Asked("r1", new PanelRequest(Hq, PanelAction.Disarm, new[] { 2 }, None), "LAB\\alex", T0);

        Assert.Equal(string.Empty, ledger.Name(Area(PanelEventKind.AreaDisarmed, 3, 1)).By);            // another area
        Assert.Equal(string.Empty, ledger.Name(Area(PanelEventKind.AreaAllOn, 2, 1)).By);               // not what was asked
        Assert.Equal(string.Empty, ledger.Name(Area(PanelEventKind.AreaDisarmed, 2, 1, Annex)).By);     // another panel
        Assert.Equal(string.Empty, ledger.Name(Point(PanelEventKind.PointRestored, 2, 1)).By);          // a point with the area's number
        Assert.Equal("LAB\\alex", ledger.Name(Area(PanelEventKind.AreaDisarmed, 2, 2)).By);
    }

    [Fact]
    public void Each_thing_asked_for_is_answered_once()
    {
        var ledger = new ActionLedger();
        ledger.Asked("r1", new PanelRequest(Hq, PanelAction.Disarm, new[] { 2 }, None), "LAB\\alex", T0);

        Assert.Equal("LAB\\alex", ledger.Name(Area(PanelEventKind.AreaDisarmed, 2, 1)).By);

        // Armed at the keypad and disarmed there again a moment later: nobody here asked for that.
        Assert.Equal(string.Empty, ledger.Name(Area(PanelEventKind.AreaDisarmed, 2, 20)).By);
    }

    [Fact]
    public void Arming_several_areas_names_each_of_them_as_it_reports()
    {
        var ledger = new ActionLedger();
        ledger.Asked("r1", new PanelRequest(Hq, PanelAction.AllOnDelay, new[] { 1, 2, 3 }, None), "LAB\\alex", T0);

        Assert.Equal("LAB\\alex", ledger.Name(Area(PanelEventKind.AreaAllOn, 2, 1)).By);
        Assert.Equal("LAB\\alex", ledger.Name(Area(PanelEventKind.AreaAllOn, 1, 3)).By);
        Assert.Equal(string.Empty, ledger.Name(Area(PanelEventKind.AreaAllOn, 2, 4)).By);
        Assert.Equal("LAB\\alex", ledger.Name(Area(PanelEventKind.AreaAllOn, 3, 5)).By);
    }

    [Theory]
    [InlineData(PanelAction.AllOnInstant, PanelEventKind.AreaAllOn)]
    [InlineData(PanelAction.PartOnDelay, PanelEventKind.AreaPartOn)]
    [InlineData(PanelAction.PartOnInstant, PanelEventKind.AreaPartOn)]
    public void Every_way_of_arming_is_answered_by_the_area_reporting_it(PanelAction action, PanelEventKind reported)
    {
        var ledger = new ActionLedger();
        ledger.Asked("r1", new PanelRequest(Hq, action, new[] { 4 }, None), "sam", T0);

        Assert.Equal("sam", ledger.Name(Area(reported, 4, 2)).By);
    }

    [Fact]
    public void Bypassing_and_unbypassing_are_answered_by_the_point()
    {
        var ledger = new ActionLedger();
        ledger.Asked("r1", new PanelRequest(Hq, PanelAction.Bypass, None, new[] { 15 }), "sam", T0);
        ledger.Asked("r2", new PanelRequest(Hq, PanelAction.Unbypass, None, new[] { 16 }), "alex", T0);

        Assert.Equal("sam", ledger.Name(Point(PanelEventKind.PointBypassed, 15, 1)).By);
        Assert.Equal("alex", ledger.Name(Point(PanelEventKind.PointUnbypassed, 16, 1)).By);
        Assert.Equal(string.Empty, ledger.Name(Point(PanelEventKind.PointBypassed, 16, 2)).By);
    }

    [Fact]
    public void A_change_more_than_a_minute_later_is_not_the_answer()
    {
        var ledger = new ActionLedger();
        ledger.Asked("r1", new PanelRequest(Hq, PanelAction.Disarm, new[] { 2 }, None), "LAB\\alex", T0);

        Assert.Equal(string.Empty, ledger.Name(Area(PanelEventKind.AreaDisarmed, 2, 61)).By);
    }

    [Fact]
    public void A_change_from_before_it_was_asked_is_not_the_answer()
    {
        var ledger = new ActionLedger();
        ledger.Asked("r1", new PanelRequest(Hq, PanelAction.Disarm, new[] { 2 }, None), "LAB\\alex", T0);

        Assert.Equal(string.Empty, ledger.Name(Area(PanelEventKind.AreaDisarmed, 2, -10)).By);
    }

    [Fact]
    public void What_the_panel_refused_names_nothing_that_follows()
    {
        var ledger = new ActionLedger();
        ledger.Asked("r1", new PanelRequest(Hq, PanelAction.AllOnDelay, new[] { 2 }, None), "LAB\\alex", T0);
        ledger.NotDone("r1");

        // Someone on site closes the door and arms at the keypad.
        Assert.Equal(string.Empty, ledger.Name(Area(PanelEventKind.AreaAllOn, 2, 30)).By);
    }

    [Fact]
    public void A_request_from_nobody_names_nobody()
    {
        var ledger = new ActionLedger();
        ledger.Asked("r1", new PanelRequest(Hq, PanelAction.Disarm, new[] { 2 }, None), "  ", T0);

        Assert.Equal(string.Empty, ledger.Name(Area(PanelEventKind.AreaDisarmed, 2, 1)).By);
    }

    [Fact]
    public void The_name_is_kept_in_the_history_and_sent_to_clients_and_absent_where_there_is_none()
    {
        PanelEvent named = Area(PanelEventKind.AreaDisarmed, 2, 1) with { Number = 7, By = "LAB\\alex" };
        PanelEvent plain = Area(PanelEventKind.AreaDisarmed, 2, 1) with { Number = 8 };

        Assert.True(LinkJson.TryReadEvent(LinkJson.WriteEvent(named), out PanelEvent? back));
        Assert.Equal(named, back);
        Assert.DoesNotContain("\"by\"", LinkJson.WriteEvent(plain));

        // A line written before events carried a name reads as one without.
        Assert.True(LinkJson.TryReadEvent(LinkJson.WriteEvent(plain), out PanelEvent? old));
        Assert.Equal(string.Empty, old!.By);
    }

    [Fact]
    public void The_events_list_says_who_beside_what_it_happened_to()
    {
        Assert.Equal("Area 2 · By LAB\\alex", EventList.Name(Area(PanelEventKind.AreaDisarmed, 2, 1) with { By = "LAB\\alex" }));
        Assert.Equal("Area 2", EventList.Name(Area(PanelEventKind.AreaDisarmed, 2, 1)));
    }

    [Fact]
    public async Task Commands_sent_past_a_ledger_are_remembered_and_a_refusal_is_forgotten()
    {
        var ledger = new ActionLedger();
        var done = new LedgerCommands(new Answering(PanelReply.Done), ledger, () => "Preview Operator", () => T0);
        var refused = new LedgerCommands(new Answering(PanelReply.Failed("no")), ledger, () => "Preview Operator", () => T0);

        await done.SendAsync(new PanelRequest(Hq, PanelAction.Disarm, new[] { 2 }, None), CancellationToken.None);
        await refused.SendAsync(new PanelRequest(Hq, PanelAction.Disarm, new[] { 3 }, None), CancellationToken.None);

        Assert.Equal("Preview Operator", ledger.Name(Area(PanelEventKind.AreaDisarmed, 2, 1)).By);
        Assert.Equal(string.Empty, ledger.Name(Area(PanelEventKind.AreaDisarmed, 3, 1)).By);
    }

    private sealed class Answering : IPanelCommands
    {
        private readonly PanelReply _reply;

        public Answering(PanelReply reply) => _reply = reply;

        public Task<PanelReply> SendAsync(PanelRequest request, CancellationToken cancellationToken) => Task.FromResult(_reply);
    }
}
