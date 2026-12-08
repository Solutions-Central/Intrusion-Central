using System.Security.Cryptography;
using XpIntrusion.Core.Link;
using XpIntrusion.Core.Programming;
using XpIntrusion.Core.Security;
using XpIntrusion.Core.Shared;
using XpIntrusion.Core.Text;

namespace XpIntrusion.Core.Tests;

/// <summary>Shared programming over the link: what a Smart Client sends and gets, passcodes sealed on the way, Configure checked.</summary>
public class SharedLinkTests
{
    /// <summary>A server and a client joined in memory; delivery on a worker thread, as XProtect's bus does.</summary>
    private sealed class Pipe : IMessageChannel
    {
        public Pipe? Other { get; set; }

        public List<(string Id, string Text)> Sent { get; } = new();

        public event EventHandler<LinkMessage>? Received;

        public void Send(string id, string text, object? to = null)
        {
            lock (Sent) Sent.Add((id, text));
            Pipe other = Other!;
            Task.Run(() => other.Received?.Invoke(other, new LinkMessage(id, text, this)));
        }
    }

    private static (Pipe Server, Pipe Client) Join()
    {
        var server = new Pipe();
        var client = new Pipe { Other = server };
        server.Other = client;
        return (server, client);
    }

    private static SharedProgramming Sample(long version) =>
        new(version, Array.Empty<PanelGroup>(), new[] { new AccessProfile(Guid.NewGuid(), "Visiting", 7, new[] { 74 }) },
            new[] { new Person(Guid.NewGuid(), "Person One", 10, false, null, 0, Array.Empty<AccessAssignment>()) },
            new[] { new HolidayCalendar(Guid.NewGuid(), "District Holidays", 1, new[] { new DateTime(2026, 12, 25) }, true) }, Array.Empty<SharedSchedule>());

    [Fact]
    public async Task A_client_reads_saves_with_a_sealed_passcode_previews_and_is_told_of_changes()
    {
        (Pipe server, Pipe client) = Join();
        RSAParameters key = SecretBox.CreateKey();
        string publicKey = SecretBox.PublicKeyJson(key);
        string folder = Path.Combine(Path.GetTempPath(), "xpi-shared-" + Guid.NewGuid().ToString("N"));
        string? opened = null;
        using var engine = new SharedEngine(new SharedStore(folder), () => Array.Empty<IPanelProgramming>(), s => opened = SecretBox.Decrypt(s, key));

        // The Event Server's key, as the programming link hands it out.
        server.Received += (s, m) =>
        {
            if (m.Id == ProgrammingLinkIds.KeyRequest) server.Send(ProgrammingLinkIds.KeyReply, Json.Obj().Set("requestId", Json.Parse(m.Text)["requestId"].Text).Set("key", publicKey).ToString());
        };
        using var link = new SharedLinkServer(server, engine, announceEvery: TimeSpan.FromMilliseconds(50));
        link.Start();
        using var remote = new RemoteSharedProgramming(client, () => "Operator", () => true, TimeSpan.FromSeconds(10));
        var changed = new TaskCompletionSource();
        remote.Changed += (s, e) => changed.TrySetResult();

        SharedProgramming start = await remote.GetAsync(CancellationToken.None);
        Assert.Equal(0, start.Version);

        SharedProgramming mine = Sample(start.Version);
        SharedSaveResult result = await remote.SaveAsync(mine, new Dictionary<Guid, string> { [mine.People[0].Id] = "482915" }, CancellationToken.None);
        Assert.Null(result.Problem);
        Assert.Equal(1, result.Version);
        Assert.Equal("482915", opened);
        lock (client.Sent) Assert.DoesNotContain(client.Sent, m => m.Text.Contains("482915"));

        SharedProgramming back = await remote.GetAsync(CancellationToken.None);
        Assert.True(back.People[0].HasPasscode);
        Assert.Equal("District Holidays", back.Calendars[0].Name);
        Assert.Equal(new DateTime(2026, 12, 25), back.Calendars[0].Dates[0]);

        Assert.Empty(await remote.PreviewAsync(back, CancellationToken.None));
        Assert.Empty(await remote.GetSyncAsync(CancellationToken.None));
        await changed.Task.WaitAsync(TimeSpan.FromSeconds(5));

        SharedSaveResult stale = await remote.SaveAsync(mine, null, CancellationToken.None);
        Assert.Contains("Someone else saved", stale.Problem);

        await Assert.ThrowsAsync<InvalidOperationException>(() => remote.AnswerAsync("nothing", DifferenceAnswer.PutBack, CancellationToken.None));
    }

    /// <summary>The site link as a client sees it, told what to say.</summary>
    private sealed class SayingFeed : Feed.ISiteFeed
    {
        public Model.SiteSnapshot Current { get; private set; } = Model.SiteSnapshot.Empty;

        public event EventHandler<Model.SiteSnapshot>? Changed;

        public void Say(Model.SiteNotice? notice)
        {
            Current = Model.SiteSnapshot.Empty with { Notice = notice };
            Changed?.Invoke(this, Current);
        }

        public void Start()
        {
        }

        public void Dispose()
        {
        }
    }

    [Fact]
    public void A_client_reads_shared_programming_again_when_the_Event_Server_is_back_after_being_away()
    {
        (Pipe _, Pipe client) = Join();
        using var remote = new RemoteSharedProgramming(client);
        int reads = 0;
        remote.Changed += (s, e) => reads++;
        var feed = new SayingFeed();
        remote.Follow(feed);

        // Started before the server answered: read once it does.
        feed.Say(RemoteSiteFeed.ConnectingNotice);
        Assert.Equal(0, reads);
        feed.Say(null);
        Assert.Equal(1, reads);
        feed.Say(null);
        Assert.Equal(1, reads);

        // Restarted: away, then back before its panels are connected. Read again then, not again once they are.
        feed.Say(RemoteSiteFeed.StoppedAnsweringNotice);
        Assert.Equal(1, reads);
        feed.Say(RemoteSiteFeed.NoPanelsNotice);
        Assert.Equal(2, reads);
        feed.Say(null);
        Assert.Equal(2, reads);

        feed.Say(RemoteSiteFeed.RefusedNotice);
        feed.Say(null);
        Assert.Equal(3, reads);
    }

    [Fact]
    public async Task A_role_without_Configure_cannot_save_and_a_passcode_in_the_clear_is_never_kept()
    {
        (Pipe server, Pipe client) = Join();
        string folder = Path.Combine(Path.GetTempPath(), "xpi-shared-" + Guid.NewGuid().ToString("N"));
        using var engine = new SharedEngine(new SharedStore(folder), () => Array.Empty<IPanelProgramming>(), s => s);
        bool allow = false;
        using var link = new SharedLinkServer(server, engine, m => allow ? CommandVerdict.Allowed("Operator") : CommandVerdict.Denied(PanelPermissions.ConfigureRefusal));
        link.Start();
        using var remote = new RemoteSharedProgramming(client, () => "Operator", () => false, TimeSpan.FromSeconds(10));

        SharedSaveResult refused = await remote.SaveAsync(Sample(0), null, CancellationToken.None);
        Assert.Equal(PanelPermissions.ConfigureRefusal, refused.Problem);
        Assert.Equal(0, engine.Current.Version);

        // A client that skips sealing is refused, not trusted.
        allow = true;
        SharedProgramming sample = Sample(0);
        var reply = new TaskCompletionSource<Json>();
        client.Received += (s, m) => { if (m.Id == SharedLinkIds.SaveReply) reply.TrySetResult(Json.Parse(m.Text)); };
        client.Send(SharedLinkIds.Save, Json.Obj().Set("requestId", "x").Set("user", "Operator").Set("shared", SharedJson.Write(sample))
            .Set("passcodes", Json.Obj().Set(sample.People[0].Id.ToString("D"), "482915")).ToString());
        Json answer = await reply.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Contains("did not arrive sealed", answer["problem"].Text);
        Assert.Equal(0, engine.Current.Version);
    }

    [Fact]
    public void Shared_programming_survives_the_trip_to_text_and_back()
    {
        var group = new PanelGroup(Guid.NewGuid(), "Campus", new[] { Guid.NewGuid() }, new[] { Guid.NewGuid() });
        var profile = new AccessProfile(Guid.NewGuid(), "Staff", 6, new[] { 72, 73, 74, 75 });
        var person = new Person(Guid.NewGuid(), "Person One", 1207, true, new Credential(42, 10233, "3A91F2"), 2,
            new[] { new AccessAssignment(group.Id, null, profile.Id, null, false), new AccessAssignment(null, Guid.NewGuid(), profile.Id, new[] { 1, 2 }, true) },
            new DateTime(2026, 8, 1), new DateTime(2027, 6, 30));
        var calendar = new HolidayCalendar(Guid.NewGuid(), "District Holidays", 1, new[] { new DateTime(2026, 11, 26) }, true);
        var schedule = new SharedSchedule(Guid.NewGuid(), "Front Doors", SharedAction.UnlockDoors, 9, new TimeSpan(8, 0, 0),
            new[] { DayOfWeek.Monday, DayOfWeek.Friday }, new[] { calendar.Id }, group.Id, Array.Empty<Guid>(), true);
        var shared = new SharedProgramming(4, new[] { group }, new[] { profile }, new[] { person }, new[] { calendar }, new[] { schedule })
        {
            PreparedSlots = new[] { new PreparedSlot(group.Panels[0], 9, SharedAction.UnlockDoors) },
        };

        SharedProgramming back = SharedJson.Read(Json.Parse(SharedJson.Write(shared).ToString()));
        Assert.Equal(SharedJson.Write(shared).ToString(), SharedJson.Write(back).ToString());
        Assert.Equal(new TimeSpan(8, 0, 0), back.Schedules[0].At);
        Assert.Equal(new[] { 1, 2 }, back.People[0].Access[1].Areas);
        Assert.Null(back.People[0].Access[0].Areas);
        Assert.Equal("3A91F2", back.People[0].Credential!.Fob);
        Assert.Single(back.PreparedSlots);
    }
}
