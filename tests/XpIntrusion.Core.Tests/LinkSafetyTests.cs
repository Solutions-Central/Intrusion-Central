using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using XpIntrusion.Core.Config;
using XpIntrusion.Core.Events;
using XpIntrusion.Core.Link;
using XpIntrusion.Core.Model;
using XpIntrusion.Core.Recording;
using XpIntrusion.Core.Text;
using Xunit;

namespace XpIntrusion.Core.Tests;

/// <summary>
/// After a refresh froze the Management Client on 2026-12-08 (its window thread and one of the plugin's timer threads
/// each waiting for the other inside XProtect's code): the link's timers never run twice at once, and in the
/// Management Client every use of XProtect's bus is queued to one thread. Also the Recording Rules picker's explicit
/// "All Panels" line, after a rule meant for every panel was saved for one point.
/// </summary>
public class LinkSafetyTests
{
    /// <summary>A channel that records what it is asked, on which thread.</summary>
    private sealed class RecordingChannel : IRestorableChannel
    {
        public readonly List<(string Id, int Thread)> Sent = new();
        public int Restores;
        public bool MoveOnRestore;
        public bool FailSends;

        public event EventHandler<LinkMessage>? Received;

        public void Send(string id, string text, object? to = null)
        {
            if (FailSends) throw new InvalidOperationException("Unable to Transmit");
            lock (Sent) Sent.Add((id, Environment.CurrentManagedThreadId));
        }

        public bool Restore()
        {
            Restores++;
            return MoveOnRestore;
        }

        public void Raise(string id) => Received?.Invoke(this, new LinkMessage(id, "{}", null));
    }

    [Fact]
    public void A_tick_that_comes_while_the_last_is_running_is_skipped()
    {
        var gate = new TickGate();
        Assert.True(gate.TryEnter());
        Assert.False(gate.TryEnter());
        Assert.True(gate.IsRunning);
        gate.Exit();
        Assert.True(gate.TryEnter());
    }

    [Fact]
    public void Sends_are_queued_to_the_host_thread_never_made_on_the_callers()
    {
        var inner = new RecordingChannel();
        var queue = new Queue<Action>();
        var channel = new HostThreadChannel(inner, queue.Enqueue, () => true);

        channel.Send("XpIntrusion.SnapshotRequest", "{}");
        Assert.Empty(inner.Sent);
        Assert.Single(queue);

        queue.Dequeue()();
        Assert.Equal("XpIntrusion.SnapshotRequest", Assert.Single(inner.Sent).Id);
    }

    [Fact]
    public void Nothing_is_sent_while_XProtect_signs_in_again_and_a_queued_send_is_dropped_if_it_did_meanwhile()
    {
        var inner = new RecordingChannel();
        var queue = new Queue<Action>();
        bool ready = false;
        var channel = new HostThreadChannel(inner, queue.Enqueue, () => ready);

        Assert.Throws<InvalidOperationException>(() => channel.Send("a", "{}"));
        Assert.Empty(queue);

        ready = true;
        channel.Send("b", "{}");
        ready = false;
        queue.Dequeue()();
        Assert.Empty(inner.Sent);
    }

    [Fact]
    public void Only_one_look_at_the_connection_waits_at_a_time_and_a_move_is_reported_on_the_next()
    {
        var inner = new RecordingChannel { MoveOnRestore = true };
        var queue = new Queue<Action>();
        var channel = new HostThreadChannel(inner, queue.Enqueue, () => true);

        Assert.False(channel.Restore());
        Assert.False(channel.Restore());
        Assert.False(channel.Restore());
        Assert.Single(queue);

        queue.Dequeue()();
        Assert.Equal(1, inner.Restores);
        Assert.True(channel.Restore());
        Assert.False(channel.Restore());
    }

    [Fact]
    public void A_send_that_fails_on_the_host_thread_is_logged_not_thrown_and_nothing_runs_after_disposal()
    {
        var inner = new RecordingChannel { FailSends = true };
        var queue = new Queue<Action>();
        var logged = new List<string>();
        var channel = new HostThreadChannel(inner, queue.Enqueue, () => true, (text, ex) => logged.Add(text));

        channel.Send("a", "{}");
        queue.Dequeue()();
        Assert.Single(logged);

        inner.FailSends = false;
        channel.Send("b", "{}");
        channel.Dispose();
        queue.Dequeue()();
        Assert.Empty(inner.Sent);
        Assert.Throws<ObjectDisposedException>(() => channel.Send("c", "{}"));
    }

    [Fact]
    public void Messages_from_the_server_still_arrive_through_the_host_thread_channel()
    {
        var inner = new RecordingChannel();
        var channel = new HostThreadChannel(inner, a => a(), () => true);
        string? heard = null;
        channel.Received += (s, m) => heard = m.Id;
        inner.Raise("XpIntrusion.Snapshot");
        Assert.Equal("XpIntrusion.Snapshot", heard);
    }

    [Fact]
    public async Task Senders_on_many_threads_all_reach_the_bus_from_the_one_host_thread()
    {
        // The Management Client's window thread, played by one thread working through a queue.
        var work = new BlockingCollection<Action>();
        int hostThread = 0;
        var host = new Thread(() =>
        {
            hostThread = Environment.CurrentManagedThreadId;
            foreach (Action a in work.GetConsumingEnumerable()) a();
        });
        host.Start();
        var inner = new RecordingChannel();
        var channel = new HostThreadChannel(inner, work.Add, () => true);

        await Task.WhenAll(Enumerable.Range(0, 20).Select(i => Task.Run(() => channel.Send("m" + i, "{}"))));
        work.CompleteAdding();
        host.Join();

        Assert.Equal(20, inner.Sent.Count);
        Assert.All(inner.Sent, s => Assert.Equal(hostThread, s.Thread));
    }

    // ---- Recording Rules: All Panels as the top line of the picker ----

    private static readonly Guid PanelId = new("11111111-2222-3333-4444-555555555555");
    private static string Id => PanelId.ToString("N");

    private static AppliesToNode Everything()
    {
        PointState Point(int n) => new(n, "P" + n + " - Point", PointKind.Other, PointStatus.Normal, null);
        var areas = new[]
        {
            new AreaState(1, "A1 - Front", ArmState.Disarmed, 2, new[] { Point(1), Point(151) }, null),
            new AreaState(2, "A2 - Back", ArmState.Disarmed, 1, new[] { Point(3) }, null),
        };
        var panel = new PanelState(PanelId, "Demo Panel", PanelModel.B9512G, ConnectionState.Online, areas);
        return AppliesTo.Everything(new SiteSnapshot(new[] { panel }, DateTimeOffset.Now, false), points: true);
    }

    [Fact]
    public void A_rule_for_every_panel_opens_with_All_Panels_ticked_and_stays_so()
    {
        AppliesToNode everything = Everything();
        Assert.Equal(AppliesTo.AllText, everything.Text);
        HashSet<string> ticked = AppliesTo.TickedFor(everything, Array.Empty<string>());
        Assert.Equal(TickState.All, AppliesTo.StateOf(everything, ticked));
        Assert.Empty(AppliesTo.ChosenFor(everything, ticked)!);
    }

    [Fact]
    public void Unticking_one_point_under_All_Panels_keeps_the_rest_and_unticking_all_allows_no_OK()
    {
        AppliesToNode everything = Everything();
        HashSet<string> ticked = AppliesTo.TickedFor(everything, Array.Empty<string>());
        AppliesToNode p151 = everything.Children[0].Children[0].Children[1];
        AppliesTo.Set(p151, ticked, false);

        Assert.Equal(TickState.Some, AppliesTo.StateOf(everything, ticked));
        Assert.Equal(new[] { "a:" + Id + ":1:1", "a:" + Id + ":2" }, AppliesTo.ChosenFor(everything, ticked));

        AppliesTo.Set(everything, ticked, false);
        Assert.Null(AppliesTo.ChosenFor(everything, ticked));
    }

    [Fact]
    public void A_rule_kept_for_one_point_opens_with_exactly_that_point_ticked()
    {
        AppliesToNode everything = Everything();
        HashSet<string> ticked = AppliesTo.TickedFor(everything, new[] { "a:" + Id + ":1:151" });
        Assert.Equal(new[] { "a:" + Id + ":1:151" }, ticked);
        Assert.Equal(TickState.Some, AppliesTo.StateOf(everything, ticked));
        Assert.Empty(AppliesTo.NotInTree(everything, new[] { "a:" + Id + ":1:151" }));
        Assert.Single(AppliesTo.NotInTree(everything, new[] { "g:0000" }));
    }

    [Fact]
    public void A_rule_naming_parts_XProtect_does_not_list_is_never_read_as_every_panel()
    {
        Guid plugin = new("8f6a2c41-3b7d-4e95-a0c2-6d1f4b8e7a35");
        Json whole = RecordingRulePlan.Whole(RecordingRules.Default(PanelEventKind.PointFaulted),
            new RecordingSources(new[] { "aaaaaaaa-0000-0000-0000-000000000001" }, new Dictionary<string, string>()), plugin);
        whole.Set("id", "rule-1");
        whole.Set("startEventSources", Json.Arr().Add(Json.Obj().Set("type", "accessControlRuleGroups").Set("id", "5d7b34af-73ef-160c-004b-0102f3532fc0")));
        ExistingRule rule = ExistingRule.Read(whole);

        // Before the Event Server has said where rules come from, and after: the one unlisted part is shown as such.
        foreach (RecordingSources sources in new[] { RecordingSources.None, new RecordingSources(new[] { "aaaaaaaa-0000-0000-0000-000000000001" }, new Dictionary<string, string>()) })
        {
            RecordingChoice read = RecordingRulePlan.Read(PanelEventKind.PointFaulted, rule, sources, plugin);
            Assert.False(read.AllPanels);
            Assert.Equal(new[] { "g:5d7b34af-73ef-160c-004b-0102f3532fc0" }, read.AppliesTo);
            Assert.Equal(new[] { "5d7b34af-73ef-160c-004b-0102f3532fc0" }, RecordingRulePlan.StartSources(read, sources));
        }
    }
}
