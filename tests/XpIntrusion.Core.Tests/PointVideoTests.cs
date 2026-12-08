using XpIntrusion.Core.Events;
using XpIntrusion.Core.Model;

namespace XpIntrusion.Core.Tests;

/// <summary>What an Intrusion Point Video cell chooses to show, and how its settings are kept with the view.</summary>
public class PointVideoTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 8, 2, 14, 0, TimeSpan.FromHours(-5));
    private static readonly Guid Hq = new("11111111-2222-3333-4444-555555555555");
    private static readonly Guid Annex = new("66666666-7777-8888-9999-000000000000");
    private static long _number;

    private static PanelEvent E(PanelEventKind kind, int point, Guid? panel = null, int seconds = 0) =>
        new(++_number, T0.AddSeconds(seconds), kind, panel ?? Hq, "Headquarters", 2, "Warehouse", point, "Point " + point + " Name");

    private static PointVideoSettings Watching(PointVideoKinds kinds, TimeSpan? after, params int[] points) =>
        new(kinds, false, points.Select(p => new PointKey(Hq, p)), after);

    [Fact]
    public void Settings_survive_being_kept_as_text()
    {
        var settings = new PointVideoSettings(PointVideoKinds.Alarm | PointVideoKinds.Closed, false,
            new[] { new PointKey(Hq, 15), new PointKey(Hq, 14), new PointKey(Annex, 3), new PointKey(Hq, 14) }, TimeSpan.FromMinutes(5));

        string text = settings.ToText();
        PointVideoSettings back = PointVideoSettings.Parse(text);

        Assert.Equal(text, back.ToText());
        Assert.Equal(PointVideoKinds.Alarm | PointVideoKinds.Closed, back.Kinds);
        Assert.Equal(3, back.Points.Count);
        Assert.Equal(TimeSpan.FromMinutes(5), back.ShowFor);
        Assert.False(back.EveryPoint);
        Assert.True(back.Watches(new PointKey(Annex, 3)));
        Assert.False(back.Watches(new PointKey(Annex, 14)));
    }

    [Fact]
    public void Keep_showing_and_every_point_survive_too()
    {
        var settings = new PointVideoSettings(PointVideoKinds.Bypassed, true, null, null);
        PointVideoSettings back = PointVideoSettings.Parse(settings.ToText());

        Assert.True(back.EveryPoint);
        Assert.Null(back.ShowFor);
        Assert.Equal(PointVideoKinds.Bypassed, back.Kinds);
        Assert.True(back.Watches(new PointKey(Guid.NewGuid(), 999)));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("nonsense")]
    public void A_new_cell_or_unreadable_text_takes_the_defaults(string? text)
    {
        PointVideoSettings settings = PointVideoSettings.Parse(text);

        Assert.Equal(PointVideoKinds.Alarm | PointVideoKinds.Open | PointVideoKinds.Bypassed, settings.Kinds);
        Assert.Empty(settings.Points);
        Assert.Equal(TimeSpan.FromMinutes(1), settings.ShowFor);
        Assert.Equal("No Points Are Chosen Yet", PointVideoText.Waiting(settings));
    }

    [Fact]
    public void Parts_that_cannot_be_read_are_passed_over()
    {
        PointVideoSettings settings = PointVideoSettings.Parse("kinds=Alarm,Sparkle; after=x; points=nothex:1|" + Hq.ToString("N") + ":4,zero,0");

        Assert.Equal(PointVideoKinds.Alarm, settings.Kinds);
        Assert.Equal(new[] { new PointKey(Hq, 4) }, settings.Points);
    }

    [Theory]
    [InlineData(PanelEventKind.PointAlarm, PointVideoKinds.Alarm)]
    [InlineData(PanelEventKind.PointFaulted, PointVideoKinds.Open)]
    [InlineData(PanelEventKind.PointRestored, PointVideoKinds.Closed)]
    [InlineData(PanelEventKind.PointBypassed, PointVideoKinds.Bypassed)]
    [InlineData(PanelEventKind.PointTrouble, PointVideoKinds.None)]
    [InlineData(PanelEventKind.PointUnbypassed, PointVideoKinds.None)]
    [InlineData(PanelEventKind.DoorUnlocked, PointVideoKinds.None)]
    public void Each_event_counts_as_one_kind_or_none(PanelEventKind kind, PointVideoKinds expected)
    {
        Assert.Equal(expected, PointVideoSettings.KindOf(E(kind, 14)));
    }

    [Fact]
    public void Only_chosen_kinds_on_chosen_points_are_shown()
    {
        var chooser = new PointVideoChooser(Watching(PointVideoKinds.Alarm | PointVideoKinds.Open, TimeSpan.FromMinutes(1), 14, 17));

        Assert.False(chooser.Take(new[] { E(PanelEventKind.PointFaulted, 12), E(PanelEventKind.PointRestored, 14), E(PanelEventKind.PointFaulted, 17, Annex) }, T0));
        Assert.Null(chooser.Current);

        Assert.True(chooser.Take(new[] { E(PanelEventKind.PointFaulted, 17) }, T0));
        Assert.Equal(17, chooser.Current!.PointNumber);
    }

    [Fact]
    public void The_newest_wins_but_only_an_alarm_takes_an_alarm_off_the_screen()
    {
        var chooser = new PointVideoChooser(Watching(PointVideoKinds.Alarm | PointVideoKinds.Open | PointVideoKinds.Closed | PointVideoKinds.Bypassed, null, 14, 15, 17));

        chooser.Take(new[] { E(PanelEventKind.PointFaulted, 17), E(PanelEventKind.PointBypassed, 15) }, T0);
        Assert.Equal(15, chooser.Current!.PointNumber);

        chooser.Take(new[] { E(PanelEventKind.PointAlarm, 14) }, T0.AddSeconds(5));
        Assert.Equal(PanelEventKind.PointAlarm, chooser.Current!.Kind);

        // Opening, closing and bypassing elsewhere, and the alarmed point itself closing, leave the alarm on screen.
        Assert.False(chooser.Take(new[] { E(PanelEventKind.PointFaulted, 17), E(PanelEventKind.PointRestored, 14), E(PanelEventKind.PointBypassed, 15) }, T0.AddSeconds(10)));
        Assert.Equal(14, chooser.Current!.PointNumber);

        // A newer alarm does take its place.
        Assert.True(chooser.Take(new[] { E(PanelEventKind.PointAlarm, 17) }, T0.AddSeconds(12)));
        Assert.Equal(17, chooser.Current!.PointNumber);
    }

    [Fact]
    public void With_nothing_newer_the_cell_goes_back_to_waiting_after_the_time_chosen()
    {
        var chooser = new PointVideoChooser(Watching(PointVideoKinds.Alarm | PointVideoKinds.Open, TimeSpan.FromMinutes(1), 14, 17));
        chooser.Take(new[] { E(PanelEventKind.PointAlarm, 14) }, T0);

        Assert.False(chooser.Tick(T0.AddSeconds(59)));
        Assert.True(chooser.Tick(T0.AddSeconds(60)));
        Assert.Null(chooser.Current);
        Assert.Equal(14, chooser.LastShown!.PointNumber);

        // After its time an alarm no longer holds the screen against what comes next.
        chooser.Take(new[] { E(PanelEventKind.PointAlarm, 14) }, T0.AddSeconds(100));
        Assert.True(chooser.Take(new[] { E(PanelEventKind.PointFaulted, 17) }, T0.AddSeconds(170)));
        Assert.Equal(17, chooser.Current!.PointNumber);
    }

    [Fact]
    public void Keep_showing_never_goes_back_to_waiting()
    {
        var chooser = new PointVideoChooser(Watching(PointVideoKinds.Open, null, 17));
        chooser.Take(new[] { E(PanelEventKind.PointFaulted, 17) }, T0);

        Assert.False(chooser.Tick(T0.AddDays(2)));
        Assert.NotNull(chooser.Current);
    }

    [Fact]
    public void New_settings_keep_what_is_shown_only_if_they_still_bring_it_in()
    {
        var chooser = new PointVideoChooser(Watching(PointVideoKinds.Alarm | PointVideoKinds.Open, null, 14, 17));
        chooser.Take(new[] { E(PanelEventKind.PointFaulted, 17) }, T0);

        Assert.False(chooser.Use(Watching(PointVideoKinds.Open, null, 17)));
        Assert.True(chooser.Use(Watching(PointVideoKinds.Alarm, null, 17)));
        Assert.Null(chooser.Current);
    }

    [Fact]
    public void The_cell_says_what_it_waits_for_and_where()
    {
        var names = new Dictionary<Guid, string> { [Hq] = "Headquarters", [Annex] = "Annex" };
        PointVideoSettings six = Watching(PointVideoKinds.Alarm | PointVideoKinds.Open | PointVideoKinds.Bypassed, TimeSpan.FromMinutes(1), 1, 14, 15, 16, 17, 20);

        Assert.Equal("Waiting for Alarm, Open or Bypassed", PointVideoText.Waiting(six));
        Assert.Equal("On 6 points · Headquarters", PointVideoText.Watching(six, names));
        Assert.Equal("On every point", PointVideoText.Watching(six.With(everyPoint: true), names));
        Assert.Equal("On 2 points on 2 panels", PointVideoText.Watching(six.With(points: new[] { new PointKey(Hq, 1), new PointKey(Annex, 1) }), names));
        Assert.Equal("Waiting for Closed", PointVideoText.Waiting(six.With(kinds: PointVideoKinds.Closed)));
        Assert.Equal("Nothing Is Chosen to Show", PointVideoText.Waiting(six.With(kinds: PointVideoKinds.None)));

        PanelEvent alarm = new(1, T0, PanelEventKind.PointAlarm, Hq, "Headquarters", 2, "Warehouse", 14, "Loading Dock Door");
        Assert.Equal("A2 - Warehouse · Headquarters", PointVideoText.Where(alarm));
        Assert.Equal("2:14:00 AM · 00:12 Ago", PointVideoText.When(alarm, T0.AddSeconds(12)));
        Assert.Equal("2:14:00 AM · 00:12 Ago · By Front Desk", PointVideoText.When(alarm with { By = "Front Desk" }, T0.AddSeconds(12)));
        Assert.Equal("Last shown: P14 - Loading Dock Door · Alarm · 2:14 AM", PointVideoText.LastShown(alarm, T0.AddMinutes(3)));
    }
}
