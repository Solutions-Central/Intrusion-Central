using XpIntrusion.Core.Feed;
using XpIntrusion.Core.Model;
using XpIntrusion.Core.Text;

namespace XpIntrusion.Core.Tests;

public class SiteSummaryTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 13, 2, 15, 20, TimeSpan.Zero);

    [Fact]
    public void Demo_site_matches_the_numbers_on_the_approved_home_page()
    {
        var summary = SiteSummary.From(DemoSiteFeed.Build(Now));

        Assert.Equal(3, summary.PanelsOnline);
        Assert.Equal(8, summary.AreasArmed);
        Assert.Equal(11, summary.AreaCount);

        var alarm = Assert.Single(summary.Alarms);
        Assert.Equal(14, alarm.PointNumber);
        Assert.Equal("Loading Dock Door", alarm.PointName);
        Assert.Equal("Warehouse", alarm.AreaName);
        Assert.Equal("Headquarters", alarm.PanelName);

        Assert.Equal(4, summary.OtherAttention.Count);
    }

    [Fact]
    public void Other_attention_is_ordered_most_serious_first_then_newest()
    {
        var summary = SiteSummary.From(DemoSiteFeed.Build(Now));

        Assert.Equal(
            new[] { PointStatus.Faulted, PointStatus.Trouble, PointStatus.Bypassed, PointStatus.Bypassed },
            summary.OtherAttention.Select(a => a.Status).ToArray());

        // Of the two bypassed points, the more recent one comes first.
        Assert.Equal("Roll-Up Door 1", summary.OtherAttention[2].PointName);
        Assert.Equal("Shipping Door 2", summary.OtherAttention[3].PointName);
    }

    [Fact]
    public void Each_panel_reports_its_armed_areas_and_worst_status()
    {
        var panels = SiteSummary.From(DemoSiteFeed.Build(Now)).Panels;

        Assert.Equal(("Headquarters", 5, 6, PointStatus.Alarm), (panels[0].Name, panels[0].AreasArmed, panels[0].AreaCount, panels[0].WorstStatus));
        Assert.Equal(("Annex", 1, 2, PointStatus.Normal), (panels[1].Name, panels[1].AreasArmed, panels[1].AreaCount, panels[1].WorstStatus));
        Assert.Equal(("Distribution Center", 2, 3, PointStatus.Bypassed), (panels[2].Name, panels[2].AreasArmed, panels[2].AreaCount, panels[2].WorstStatus));
    }

    [Fact]
    public void An_empty_site_summarizes_to_nothing()
    {
        var summary = SiteSummary.From(SiteSnapshot.Empty);

        Assert.Empty(summary.Panels);
        Assert.Empty(summary.Alarms);
        Assert.Empty(summary.OtherAttention);
        Assert.Equal(0, summary.AreaCount);
    }

    [Fact]
    public void Demo_data_is_always_marked_as_demo()
    {
        using var feed = new DemoSiteFeed(() => Now);
        SiteSnapshot? raised = null;
        feed.Changed += (_, s) => raised = s;

        feed.Start();

        Assert.True(feed.Current.IsDemo);
        Assert.Same(feed.Current, raised);
    }

    [Theory]
    [InlineData(0, 0, 18, "00:18 Ago")]
    [InlineData(0, 1, 13, "01:13 Ago")]
    [InlineData(0, 9, 59, "09:59 Ago")]
    [InlineData(0, 22, 50, "22 min Ago")]
    [InlineData(4, 17, 8, "4 h 17 min Ago")]
    [InlineData(24, 0, 0, "1 Day Ago")]
    [InlineData(72, 5, 0, "3 Days Ago")]
    public void Ages_read_the_way_the_screens_show_them(int hours, int minutes, int seconds, string expected)
    {
        Assert.Equal(expected, AgeText.Format(new TimeSpan(hours, minutes, seconds)));
    }

    [Fact]
    public void A_time_in_the_future_reads_as_now()
    {
        Assert.Equal("00:00 Ago", AgeText.Format(TimeSpan.FromSeconds(-5)));
    }
}
