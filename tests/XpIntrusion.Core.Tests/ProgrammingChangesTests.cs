using System.Security.Cryptography;
using XpIntrusion.Core.Link;
using XpIntrusion.Core.Programming;
using XpIntrusion.Core.Security;

namespace XpIntrusion.Core.Tests;

/// <summary>The rules a set of programming edits goes through before and after it reaches a panel, and the link that carries them.</summary>
public class ProgrammingChangesTests
{
    private static readonly Guid Panel = new("3f1c2a90-5b7e-4d21-9c3a-0a1b2c3d4e02");

    private static ProgrammingRow Row(int n, params (string, string)[] cells) => new(n, cells.ToDictionary(c => c.Item1, c => c.Item2));

    /// <summary>A panel in memory that takes whatever row it is given, unless told to refuse or to keep something back.</summary>
    private sealed class FakePanel : IPanelProgramming
    {
        public readonly List<RowWrite> Writes = new();
        public Func<RowWrite, RowWriteResult?>? Override;

        public FakePanel(ProgrammingSheet sheet) => Sheet = sheet;

        public Guid PanelId => Panel;

        public ProgrammingSchema.Limits Limits => ProgrammingSchema.Limits.B9512G;

        public ProgrammingSheet? Sheet { get; private set; }

        public Task<ProgrammingSheet> ReadSheetAsync(CancellationToken cancellationToken) => Task.FromResult(Sheet!);

        public Task<RowWriteResult> WriteRowAsync(RowWrite write, CancellationToken cancellationToken)
        {
            Writes.Add(write);
            RowWriteResult? forced = Override?.Invoke(write);
            if (forced != null) return Task.FromResult(forced);
            ProgrammingRow? row = write.Kind == RowWriteKind.Remove ? null : new ProgrammingRow(write.Row, write.Cells);
            var tables = Sheet!.Tables.ToDictionary(t => t.Key, t => t.Value);
            var rows = (tables.TryGetValue(write.Table, out var list) ? list : Array.Empty<ProgrammingRow>()).Where(r => r.Number != write.Row).ToList();
            if (row != null) rows.Add(row);
            tables[write.Table] = rows.OrderBy(r => r.Number).ToList();
            Sheet = new ProgrammingSheet(Panel, Sheet.ReadAt, tables);
            return Task.FromResult(new RowWriteResult(row, null));
        }
    }

    private static FakePanel Sample() => new(new ProgrammingSheet(Panel, DateTimeOffset.Now, new Dictionary<ProgrammingTable, IReadOnlyList<ProgrammingRow>>
    {
        [ProgrammingTable.Areas] = new[] { Row(1, ("name", "Office")), Row(2, ("name", "Floor")) },
        [ProgrammingTable.Points] = new[] { Row(3, ("name", "Window"), ("area", "1"), ("profile", "3"), ("bypassable", "true")) },
        [ProgrammingTable.Users] = new[] { Row(0, ("name", "Installer"), ("group", "0"), ("levels", "")), Row(2, ("name", "Two"), ("group", "1"), ("levels", "1=3")) },
        [ProgrammingTable.Cards] = new[] { Row(2, ("cardType", "26"), ("siteCode", ""), ("cardNumber", ""), ("fob", "")) },
        [ProgrammingTable.AuthorityLevels] = new[] { Row(3, ("name", "Staff"), ("allows", "1,20,25")), Row(15, ("name", ""), ("allows", "20,25")) },
        [ProgrammingTable.Schedules] = new[] { Row(1, ("enabled", "false"), ("function", ""), ("areas", ""), ("days", "Mon"), ("date", ""), ("time", "23:00"), ("holidays", ""), ("skipHolidays", "false"), ("keypadEditable", "true")) },
        [ProgrammingTable.UserGroupWindows] = new[] { Row(1, ("enabled", "false"), ("group", "1"), ("days", ""), ("start", "00:00"), ("end", "00:00"), ("holidays", ""), ("skipHolidays", "false")) },
    }));

    private static ProgrammingChangeRequest Request(params ProgrammingEdit[] edits) => new("r1", Panel, edits);

    private static Task<ProgrammingChangeReply> Apply(FakePanel panel, params ProgrammingEdit[] edits) => ProgrammingChanges.ApplyAsync(Request(edits), panel, null, CancellationToken.None);

    [Fact]
    public async Task A_name_change_is_written_with_the_rest_of_its_row_and_confirmed_by_reading_back()
    {
        FakePanel panel = Sample();
        ProgrammingChangeReply reply = await Apply(panel, new ProgrammingEdit(ProgrammingTable.Points, 3, "name", "Window", "Kitchen Window"));
        Assert.True(Assert.Single(reply.Results).Done);
        RowWrite write = Assert.Single(panel.Writes);
        Assert.Equal("Kitchen Window", write.Cell("name"));
        Assert.Equal(new[] { "name" }, write.Changed);
        Assert.False(write.Cells.ContainsKey("deviceType"));
    }

    [Fact]
    public async Task Edits_that_cannot_be_made_are_refused_before_anything_is_sent()
    {
        FakePanel panel = Sample();
        ProgrammingChangeReply reply = await Apply(panel,
            new ProgrammingEdit(ProgrammingTable.Points, 3, "profile", "3", "4"),
            new ProgrammingEdit(ProgrammingTable.Areas, 1, "name", "Old Name", "New"),
            new ProgrammingEdit(ProgrammingTable.Areas, 2, "name", "Floor", new string('x', 40)),
            new ProgrammingEdit(ProgrammingTable.Users, 2, "levels", "1=3", "1=15"),
            new ProgrammingEdit(ProgrammingTable.Users, 0, "levels", "", "1=1"),
            new ProgrammingEdit(ProgrammingTable.AuthorityLevels, 15, "name", "", "Mine"),
            new ProgrammingEdit(ProgrammingTable.AuthorityLevels, 3, "allows", "1,20,25", "1"),
            new ProgrammingEdit(ProgrammingTable.Schedules, 1, "function", "", "1"),
            new ProgrammingEdit(ProgrammingTable.Areas, 9, "name", "", "Nowhere"),
            new ProgrammingEdit(ProgrammingTable.Cards, 2, "fob", "", "XYZ"));

        Assert.Empty(panel.Writes);
        Assert.All(reply.Results, r => Assert.False(r.Done));
        Assert.Contains("set at the panel or in RPS", reply.Results[0].Refusal);
        Assert.Equal(ProgrammingChanges.Stale, reply.Results[1].Refusal);
        Assert.Contains("at most 32", reply.Results[2].Refusal);
        Assert.Contains("installer", reply.Results[3].Refusal);
        Assert.Contains("User 0", reply.Results[4].Refusal);
        Assert.Contains("Level 15", reply.Results[5].Refusal);
        Assert.Contains("Silence Bells", reply.Results[6].Refusal);
        Assert.Contains("RPS", reply.Results[7].Refusal);
        Assert.Contains("does not exist", reply.Results[8].Refusal);
        Assert.Contains("hexadecimal", reply.Results[9].Refusal);
    }

    [Fact]
    public async Task A_new_user_is_added_before_its_card_and_a_removed_one_goes_last()
    {
        FakePanel panel = Sample();
        ProgrammingChangeReply reply = await Apply(panel,
            new ProgrammingEdit(ProgrammingTable.Users, 2, null, null, "remove"),
            new ProgrammingEdit(ProgrammingTable.Cards, 7, "siteCode", "", "42"),
            new ProgrammingEdit(ProgrammingTable.Cards, 7, "cardNumber", "", "10233"),
            new ProgrammingEdit(ProgrammingTable.Users, 7, "name", "", "Seven"),
            new ProgrammingEdit(ProgrammingTable.Users, 7, null, null, "add"),
            new ProgrammingEdit(ProgrammingTable.Users, 7, "passcode", null, "13579"));

        Assert.All(reply.Results, r => Assert.True(r.Done, r.Refusal));
        Assert.Equal(new[] { (ProgrammingTable.Users, 7, RowWriteKind.Add), (ProgrammingTable.Cards, 7, RowWriteKind.Edit), (ProgrammingTable.Users, 2, RowWriteKind.Remove) },
            panel.Writes.Select(w => (w.Table, w.Row, w.Kind)));
        Assert.Equal("13579", panel.Writes[0].Passcode);
        Assert.Equal("Seven", panel.Writes[0].Cell("name"));
        Assert.Equal("26", panel.Writes[1].Cell("cardType"));
        Assert.DoesNotContain("13579", panel.Writes[0].ToString());
    }

    [Fact]
    public async Task What_the_panel_does_not_take_is_reported_as_it_reads_back()
    {
        FakePanel panel = Sample();
        panel.Override = w => new RowWriteResult(Row(w.Row, ("name", "Office")), null);
        ProgrammingChangeReply reply = await Apply(panel, new ProgrammingEdit(ProgrammingTable.Areas, 1, "name", "Office", "Front"));
        Assert.False(reply.Results[0].Done);
        Assert.Contains("still reads \"Office\"", reply.Results[0].Refusal);

        panel.Override = w => RowWriteResult.Refused("The panel already has a user with that passcode. Choose another.");
        reply = await Apply(panel, new ProgrammingEdit(ProgrammingTable.Users, 2, "passcode", null, "1234"), new ProgrammingEdit(ProgrammingTable.Users, 2, "name", "Two", "Second"));
        Assert.All(reply.Results, r => Assert.Contains("already has a user", r.Refusal));
        Assert.Single(panel.Writes, w => w.Table == ProgrammingTable.Users);
    }

    [Fact]
    public async Task Values_are_compared_the_way_they_are_meant_not_the_way_they_are_typed()
    {
        FakePanel panel = Sample();
        ProgrammingChangeReply reply = await Apply(panel,
            new ProgrammingEdit(ProgrammingTable.Schedules, 1, "days", "mon", "Fri, Mon"),
            new ProgrammingEdit(ProgrammingTable.Schedules, 1, "time", "23:00", "07:05"));
        Assert.All(reply.Results, r => Assert.True(r.Done, r.Refusal));
        Assert.Equal("Mon,Fri", panel.Writes[0].Cell("days"));
    }

    [Fact]
    public async Task A_window_turned_on_needs_its_times_and_the_same_cell_twice_takes_the_later()
    {
        FakePanel panel = Sample();
        ProgrammingChangeReply reply = await Apply(panel, new ProgrammingEdit(ProgrammingTable.UserGroupWindows, 1, "enabled", "false", "true"));
        Assert.Contains("times", reply.Results[0].Refusal);
        Assert.Empty(panel.Writes);

        reply = await Apply(panel,
            new ProgrammingEdit(ProgrammingTable.Areas, 1, "name", "Office", "A"),
            new ProgrammingEdit(ProgrammingTable.Areas, 1, "name", "Office", "B"));
        Assert.False(reply.Results[0].Done);
        Assert.True(reply.Results[1].Done);
        Assert.Equal("B", Assert.Single(panel.Writes).Cell("name"));
    }

    [Fact]
    public async Task XProtect_columns_go_to_the_Event_Servers_settings_not_the_panel()
    {
        FakePanel panel = Sample();
        var kept = new List<ProgrammingEdit>();
        ProgrammingChangeReply reply = await ProgrammingChanges.ApplyAsync(Request(new ProgrammingEdit(ProgrammingTable.Points, 3, "deviceType", null, "Window")), panel,
            e => { kept.Add(e); return Task.FromResult<string?>(null); }, CancellationToken.None);
        Assert.True(reply.Results[0].Done);
        Assert.Empty(panel.Writes);
        Assert.Single(kept);
    }

    [Fact]
    public void A_passcode_never_shows_in_an_edit_printed_or_logged()
    {
        var edit = new ProgrammingEdit(ProgrammingTable.Users, 4, "passcode", null, "97531");
        Assert.DoesNotContain("97531", edit.ToString());
        Assert.DoesNotContain("97531", edit.ForLog(null));
    }

    // ---- The link -----------------------------------------------------------------------------------

    private sealed class Pair
    {
        public readonly List<(string Id, string Text)> Sent = new();
        public End Server { get; }
        public End Client { get; }

        public Pair()
        {
            Server = new End(this, true);
            Client = new End(this, false);
        }

        public sealed class End : IMessageChannel
        {
            private readonly Pair _pair;
            private readonly bool _server;

            public End(Pair pair, bool server)
            {
                _pair = pair;
                _server = server;
            }

            public event EventHandler<LinkMessage>? Received;

            public void Send(string id, string text, object? to = null)
            {
                lock (_pair.Sent) _pair.Sent.Add((id, text));
                End other = _server ? _pair.Client : _pair.Server;
                other.Received?.Invoke(other, new LinkMessage(id, text, _server ? null : this));
            }
        }
    }

    [Fact]
    public async Task Over_the_link_a_passcode_travels_only_encrypted_and_comes_back_never()
    {
        RSAParameters key = SecretBox.CreateKey();
        var pair = new Pair();
        FakePanel panel = Sample();
        var audit = new List<string>();
        using var server = new ProgrammingLinkServer(pair.Server, id => id == Panel ? panel : null, message => CommandVerdict.Allowed("Operator One"),
            decrypt: s => SecretBox.Decrypt(s, key), publicKey: () => SecretBox.PublicKeyJson(key), audit: audit.Add);
        server.Start();
        using var client = new RemoteProgramming(pair.Client, () => "typed name", () => true, TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(10));

        ProgrammingSheet? sheet = await client.GetSheetAsync(Panel, CancellationToken.None);
        Assert.Equal("Window", sheet!.Rows(ProgrammingTable.Points).Single().Cell("name"));

        ProgrammingChangeReply reply = await client.SendAsync(Request(
            new ProgrammingEdit(ProgrammingTable.Users, 2, "passcode", null, "86420"),
            new ProgrammingEdit(ProgrammingTable.Users, 2, "name", "Two", "Second")), CancellationToken.None);

        Assert.All(reply.Results, r => Assert.True(r.Done, r.Refusal));
        Assert.Equal("86420", panel.Writes.Single().Passcode);
        Assert.Null(reply.Results[0].Edit.After);
        lock (pair.Sent) Assert.DoesNotContain(pair.Sent, m => m.Text.Contains("86420"));
        Assert.DoesNotContain(audit, line => line.Contains("86420"));
        Assert.Contains(audit, line => line.Contains("Operator One") && line.Contains("(new passcode)"));
        lock (pair.Sent) Assert.Contains(pair.Sent, m => m.Id == ProgrammingLinkIds.SheetChanged);
    }

    [Fact]
    public async Task A_role_without_Configure_changes_nothing()
    {
        var pair = new Pair();
        FakePanel panel = Sample();
        using var server = new ProgrammingLinkServer(pair.Server, id => panel, message => CommandVerdict.Denied(PanelPermissions.ConfigureRefusal));
        server.Start();
        using var client = new RemoteProgramming(pair.Client, null, () => true, TimeSpan.FromSeconds(10));

        ProgrammingChangeReply reply = await client.SendAsync(Request(new ProgrammingEdit(ProgrammingTable.Areas, 1, "name", "Office", "X")), CancellationToken.None);
        Assert.False(reply.Results[0].Done);
        Assert.Equal(PanelPermissions.ConfigureRefusal, reply.Results[0].Refusal);
        Assert.Empty(panel.Writes);
    }

    [Fact]
    public void A_sheet_reads_back_as_it_was_written()
    {
        ProgrammingSheet sheet = Sample().Sheet!;
        ProgrammingSheet back = ProgrammingJson.ReadSheet(Text.Json.Parse(ProgrammingJson.Sheet(sheet).ToString()));
        Assert.Equal(sheet.PanelId, back.PanelId);
        foreach (var table in sheet.Tables)
        {
            Assert.Equal(table.Value.Select(r => (r.Number, string.Join(";", r.Cells.OrderBy(c => c.Key).Select(c => c.Key + "=" + c.Value)))),
                back.Rows(table.Key).Select(r => (r.Number, string.Join(";", r.Cells.OrderBy(c => c.Key).Select(c => c.Key + "=" + c.Value)))));
        }
    }
}
