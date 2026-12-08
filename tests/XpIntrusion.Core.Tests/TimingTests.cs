using System;
using System.Linq;
using System.Threading;
using XpIntrusion.Core.Link;
using XpIntrusion.Drivers.Bosch;
using Xunit;

namespace XpIntrusion.Core.Tests;

public class TimingTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 4, 11, 0, 0, TimeSpan.FromHours(-5));

    [Theory]
    [InlineData(0, "0 ms")]
    [InlineData(180.4, "180 ms")]
    [InlineData(999.4, "999 ms")]
    [InlineData(1000, "1.0 s")]
    [InlineData(1449, "1.4 s")]
    [InlineData(12600, "12.6 s")]
    public void A_length_of_time_reads_as_a_person_would_say_it(double ms, string text)
    {
        Assert.Equal(text, DelayTally.Text(ms));
    }

    [Fact]
    public void A_slow_one_is_said_at_once_and_how_long_they_usually_take_every_so_often()
    {
        DateTimeOffset now = Start;
        var tally = new DelayTally("Timing: changes", 1000, TimeSpan.FromMinutes(15), () => now);

        Assert.Empty(tally.Add(200));
        Assert.Equal(new[] { "Timing: changes: one took 1.4 s (it waited 1.1 s)." }, tally.Add(1400, "it waited 1.1 s"));
        now = now.AddMinutes(5);
        Assert.Empty(tally.Add(300));

        now = now.AddMinutes(10);
        Assert.Equal(new[] { "Timing: changes: 4 in the last 15 minutes, usually 250 ms, the slowest 1.4 s." }, tally.Add(200));

        // The count starts again.
        now = now.AddMinutes(5);
        Assert.Empty(tally.Add(90));
        now = now.AddMinutes(10);
        Assert.Equal(new[] { "Timing: changes: 2 in the last 15 minutes, usually 100 ms, the slowest 110 ms." }, tally.Add(110));
    }

    [Fact]
    public void After_a_quiet_spell_the_first_one_starts_a_new_count_instead_of_being_summed_up_alone()
    {
        DateTimeOffset now = Start;
        var tally = new DelayTally("Timing: changes", 1000, TimeSpan.FromMinutes(15), () => now);

        now = now.AddHours(3);
        Assert.Empty(tally.Add(120));
        now = now.AddMinutes(15);
        Assert.Equal(new[] { "Timing: changes: 2 in the last 15 minutes, usually 125 ms, the slowest 130 ms." }, tally.Add(130));
    }

    [Fact]
    public void Updates_are_timed_once_the_clocks_are_matched_from_an_answer()
    {
        DateTimeOffset now = Start;
        var timing = new LinkTiming(TimeSpan.FromMinutes(15), () => now);

        // The server's clock is 2 s ahead. Before any answer, nothing can be timed.
        TimeSpan ahead = TimeSpan.FromSeconds(2);
        Assert.Empty(timing.Pushed(now + ahead, now));

        // Asked at now, answered 40 ms later by the server's clock, here 80 ms after asking.
        timing.Answered(now, now + ahead + TimeSpan.FromMilliseconds(40), now + TimeSpan.FromMilliseconds(80));
        Assert.Equal(2000, timing.ServerAheadMs!.Value, 1);

        // Sent 1.5 s ago by the server's clock.
        now = now.AddSeconds(10);
        Assert.Equal(new[] { "Timing: updates from the Event Server to this client: one took 1.5 s (clocks matched to within 40 ms)." },
            timing.Pushed(now + ahead - TimeSpan.FromMilliseconds(1500), now));
        Assert.Empty(timing.Pushed(now + ahead - TimeSpan.FromMilliseconds(120), now));
    }

    [Fact]
    public void The_quickest_answer_matches_the_clocks_and_a_stale_match_gives_way()
    {
        DateTimeOffset now = Start;
        var timing = new LinkTiming(TimeSpan.FromMinutes(15), () => now);

        timing.Answered(now, now + TimeSpan.FromMilliseconds(300), now + TimeSpan.FromMilliseconds(400));
        Assert.Equal(100, timing.ServerAheadMs!.Value, 1);

        // A slower answer does not replace a quicker one.
        timing.Answered(now, now + TimeSpan.FromMilliseconds(900), now + TimeSpan.FromMilliseconds(1000));
        Assert.Equal(100, timing.ServerAheadMs!.Value, 1);

        // A quicker one does.
        timing.Answered(now, now + TimeSpan.FromMilliseconds(30), now + TimeSpan.FromMilliseconds(40));
        Assert.Equal(10, timing.ServerAheadMs!.Value, 1);

        // After ten minutes any answer does, so a clock that drifts is followed.
        now = now.AddMinutes(11);
        timing.Answered(now, now + TimeSpan.FromMilliseconds(500), now + TimeSpan.FromMilliseconds(600));
        Assert.Equal(200, timing.ServerAheadMs!.Value, 1);
    }

    [Fact]
    public void Site_messages_say_when_they_were_sent_and_an_answer_says_when_it_was_asked()
    {
        DateTimeOffset asked = Start;
        DateTimeOffset sent = Start.AddMilliseconds(35);

        string request = LinkJson.WriteSnapshotRequest(7, asked);
        Assert.Equal(7, LinkJson.ReadSnapshotRequest(request, out DateTimeOffset? askedAt));
        Assert.Equal(asked, askedAt);

        // An older client's question has no time, and its answer then has none either.
        Assert.Equal(7, LinkJson.ReadSnapshotRequest(LinkJson.WriteSnapshotRequest(7), out DateTimeOffset? none));
        Assert.Null(none);

        SnapshotMessage answer = LinkJson.ReadSnapshot(LinkJson.Write(new SnapshotMessage(8, null) { SentAt = sent, AskedAt = asked }));
        Assert.Equal(sent, answer.SentAt);
        Assert.Equal(asked, answer.AskedAt);

        SnapshotMessage pushed = LinkJson.ReadSnapshot(LinkJson.Write(new SnapshotMessage(9, null) { SentAt = sent }));
        Assert.Equal(sent, pushed.SentAt);
        Assert.Null(pushed.AskedAt);

        var change = new SitePanelsMessage(9, 10, sent, false, null, Array.Empty<Model.PanelState>(), Array.Empty<Guid>(), null) { SentAt = sent };
        Assert.Equal(sent, LinkJson.ReadSitePanels(LinkJson.Write(change)).SentAt);

        // From an older server: no times, and nothing breaks.
        Assert.Null(LinkJson.ReadSnapshot("{\"version\":3}").SentAt);
    }

    [Fact]
    public void The_inbox_says_how_long_its_oldest_message_waited()
    {
        var inbox = new StatusInbox();
        Assert.Empty(inbox.Drain());
        Assert.Equal(TimeSpan.Zero, inbox.LastWait);

        inbox.Add(new byte[] { 1 });
        Thread.Sleep(60);
        inbox.Add(new byte[] { 2 });
        Assert.Equal(2, inbox.Drain().Count);
        Assert.InRange(inbox.LastWait.TotalMilliseconds, 50, 5000);

        // Taken: the next drain starts from its own first message.
        inbox.Add(new byte[] { 3 });
        Assert.Single(inbox.Drain());
        Assert.InRange(inbox.LastWait.TotalMilliseconds, 0, 50);
    }
}
