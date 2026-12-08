using XpIntrusion.Core.Model;
using XpIntrusion.Core.Programming;
using XpIntrusion.Drivers.Bosch;
using XpIntrusion.Simulator;

namespace XpIntrusion.Core.Tests;

/// <summary>
/// The programming tables end to end: our driver (BoschSiteFeed, BoschProgrammingSheet, Mode2Client) reading
/// and writing a simulated panel over real TLS, every edit confirmed by reading the panel back. The simulator
/// mirrors what our driver sends; it does not prove a real panel answers the same way.
/// </summary>
public class ProgrammingSimulatorTests
{
    private const string Passcode = "simulator1";

    private static SimFarm Farm() => SimFarm.Start(new SimFarmOptions
    {
        Panels = 1,
        BasePort = 0,
        Layout = new SimLayout { Areas = 2, Points = 6, Doors = 1, Outputs = 2, Keypads = 1, Users = 3, Passcode = Passcode },
    });

    private static async Task<BoschSiteFeed> Online(SimFarm farm)
    {
        var feed = new BoschSiteFeed(new BoschPanelSettings { Host = "127.0.0.1", Port = farm.Ports[0], Name = "Simulated", PinnedCertificateSha256 = farm.CertificateSha256 },
            () => Passcode, programmingInterval: TimeSpan.Zero);
        feed.Start();
        var clock = System.Diagnostics.Stopwatch.StartNew();
        while (feed.Current.Panels.FirstOrDefault()?.Connection != ConnectionState.Online)
        {
            if (clock.Elapsed > TimeSpan.FromSeconds(10)) throw new Xunit.Sdk.XunitException("The simulated panel did not come online: " + feed.LastError);
            await Task.Delay(25);
        }

        return feed;
    }

    private static async Task<ProgrammingChangeReply> Send(BoschSiteFeed feed, params ProgrammingEdit[] edits) =>
        await ProgrammingChanges.ApplyAsync(new ProgrammingChangeRequest("t", feed.PanelId, edits), feed, null, CancellationToken.None);

    private static ProgrammingRow RowOf(ProgrammingSheet sheet, ProgrammingTable table, int n) => sheet.Rows(table).Single(r => r.Number == n);

    [Fact]
    public async Task Reads_every_table()
    {
        using SimFarm farm = Farm();
        using BoschSiteFeed feed = await Online(farm);
        ProgrammingSheet sheet = await feed.ReadSheetAsync(CancellationToken.None);

        Assert.Equal(new[] { 1, 2 }, sheet.Rows(ProgrammingTable.Areas).Select(r => r.Number));
        Assert.Equal("Area Name 1", RowOf(sheet, ProgrammingTable.Areas, 1).Cell("name"));
        Assert.Equal(6, sheet.Rows(ProgrammingTable.Points).Count);
        Assert.Equal("1", RowOf(sheet, ProgrammingTable.Points, 3).Cell("area"));
        Assert.Equal("Door Name 1", RowOf(sheet, ProgrammingTable.Doors, 1).Cell("name"));
        Assert.Equal("0", RowOf(sheet, ProgrammingTable.Outputs, 2).Cell("profile"));
        Assert.Equal(new[] { 0, 1, 2, 3 }, sheet.Rows(ProgrammingTable.Users).Select(r => r.Number));
        Assert.Equal("26", RowOf(sheet, ProgrammingTable.Cards, 1).Cell("cardType"));
        Assert.Equal(32, sheet.Rows(ProgrammingTable.UserGroups).Count);
        Assert.Equal(15, sheet.Rows(ProgrammingTable.AuthorityLevels).Count);
        Assert.Contains("20", RowOf(sheet, ProgrammingTable.AuthorityLevels, 3).Cell("allows").Split(','));
        Assert.Equal(80, sheet.Rows(ProgrammingTable.Schedules).Count);
        Assert.Equal(32, sheet.Rows(ProgrammingTable.UserGroupWindows).Count);
        Assert.Equal(32, sheet.Rows(ProgrammingTable.OpenCloseWindows).Count);
        Assert.Equal(8, sheet.Rows(ProgrammingTable.Holidays).Count);
        Assert.Equal(63, sheet.Rows(ProgrammingTable.OutputProfiles).Count);
        Assert.Equal(32, sheet.Rows(ProgrammingTable.CustomFunctions).Count);

        // A passcode is never part of what is read.
        Assert.All(sheet.Rows(ProgrammingTable.Users), r => Assert.False(r.Cells.ContainsKey("passcode")));
    }

    [Fact]
    public async Task Names_of_areas_points_doors_outputs_groups_levels_profiles_and_functions_are_written_and_read_back()
    {
        using SimFarm farm = Farm();
        using BoschSiteFeed feed = await Online(farm);
        ProgrammingSheet sheet = await feed.ReadSheetAsync(CancellationToken.None);

        ProgrammingEdit Name(ProgrammingTable table, int n, string after) => new(table, n, "name", RowOf(sheet, table, n).Cell("name"), after);
        ProgrammingChangeReply reply = await Send(feed,
            Name(ProgrammingTable.Areas, 2, "Warehouse"),
            Name(ProgrammingTable.Points, 4, "Dock Door"),
            Name(ProgrammingTable.Doors, 1, "Shipping"),
            Name(ProgrammingTable.Outputs, 1, "Siren"),
            new ProgrammingEdit(ProgrammingTable.Outputs, 2, "profile", "0", "3"),
            Name(ProgrammingTable.UserGroups, 5, "Cleaners"),
            Name(ProgrammingTable.AuthorityLevels, 4, "Night Staff"),
            Name(ProgrammingTable.OutputProfiles, 7, "Strobe"),
            Name(ProgrammingTable.CustomFunctions, 2, "Lobby Lights"));

        Assert.All(reply.Results, r => Assert.True(r.Done, r.Edit.Table + ": " + r.Refusal));
        ProgrammingSheet again = await feed.ReadSheetAsync(CancellationToken.None);
        Assert.Equal("Warehouse", RowOf(again, ProgrammingTable.Areas, 2).Cell("name"));
        Assert.Equal("Dock Door", RowOf(again, ProgrammingTable.Points, 4).Cell("name"));
        Assert.Equal("3", RowOf(again, ProgrammingTable.Outputs, 2).Cell("profile"));
        Assert.Equal("Lobby Lights", RowOf(again, ProgrammingTable.CustomFunctions, 2).Cell("name"));
    }

    [Fact]
    public async Task Users_are_added_changed_given_cards_and_removed_and_a_shared_passcode_is_refused()
    {
        using SimFarm farm = Farm();
        using BoschSiteFeed feed = await Online(farm);
        ProgrammingSheet sheet = await feed.ReadSheetAsync(CancellationToken.None);
        SimPanel sim = farm.Panel(1);

        ProgrammingChangeReply reply = await Send(feed,
            new ProgrammingEdit(ProgrammingTable.Users, 9, null, null, "add"),
            new ProgrammingEdit(ProgrammingTable.Users, 9, "name", null, "Nine"),
            new ProgrammingEdit(ProgrammingTable.Users, 9, "group", null, "2"),
            new ProgrammingEdit(ProgrammingTable.Users, 9, "levels", null, "1=3,2=1"),
            new ProgrammingEdit(ProgrammingTable.Users, 9, "passcode", null, "246810"),
            new ProgrammingEdit(ProgrammingTable.Cards, 9, "siteCode", null, "42"),
            new ProgrammingEdit(ProgrammingTable.Cards, 9, "cardNumber", null, "10233"),
            new ProgrammingEdit(ProgrammingTable.Cards, 9, "fob", null, "003A91F2"));
        Assert.All(reply.Results, r => Assert.True(r.Done, r.Edit.Table + " " + r.Edit.Column + ": " + r.Refusal));
        Assert.Equal("246810", sim.PasscodeOf(9));

        // An edit keeps what it does not change: the passcode stays as it was.
        string before = sim.PasscodeOf(2);
        reply = await Send(feed, new ProgrammingEdit(ProgrammingTable.Users, 2, "name", RowOf(sheet, ProgrammingTable.Users, 2).Cell("name"), "Renamed"));
        Assert.True(reply.Results[0].Done, reply.Results[0].Refusal);
        Assert.Equal(before, sim.PasscodeOf(2));

        reply = await Send(feed, new ProgrammingEdit(ProgrammingTable.Users, 3, "passcode", null, "246810"));
        Assert.False(reply.Results[0].Done);
        Assert.Contains("already has a user with that passcode", reply.Results[0].Refusal);

        ProgrammingSheet after = feed.Sheet!;
        Assert.Equal("1=3,2=1", RowOf(after, ProgrammingTable.Users, 9).Cell("levels"));
        Assert.Equal("10233", RowOf(after, ProgrammingTable.Cards, 9).Cell("cardNumber"));
        Assert.Equal("003A91F2", RowOf(after, ProgrammingTable.Cards, 9).Cell("fob"));

        reply = await Send(feed, new ProgrammingEdit(ProgrammingTable.Users, 9, null, null, "remove"));
        Assert.True(reply.Results[0].Done, reply.Results[0].Refusal);
        Assert.DoesNotContain(feed.Sheet!.Rows(ProgrammingTable.Users), r => r.Number == 9);
        Assert.DoesNotContain(feed.Sheet!.Rows(ProgrammingTable.Cards), r => r.Number == 9);
    }

    [Fact]
    public async Task Schedules_windows_holidays_and_authority_levels_are_written_and_read_back()
    {
        using SimFarm farm = Farm();
        using BoschSiteFeed feed = await Online(farm);
        ProgrammingSheet sheet = await feed.ReadSheetAsync(CancellationToken.None);
        ProgrammingEdit Cell(ProgrammingTable t, int n, string c, string after) => new(t, n, c, RowOf(sheet, t, n).Cell(c), after);

        ProgrammingChangeReply reply = await Send(feed,
            Cell(ProgrammingTable.Schedules, 2, "enabled", "true"),
            Cell(ProgrammingTable.Schedules, 2, "days", "Sat,Sun"),
            Cell(ProgrammingTable.Schedules, 2, "time", "22:15"),
            Cell(ProgrammingTable.Schedules, 2, "holidays", "1,3"),
            Cell(ProgrammingTable.Schedules, 2, "skipHolidays", "true"),
            Cell(ProgrammingTable.UserGroupWindows, 1, "enabled", "true"),
            Cell(ProgrammingTable.UserGroupWindows, 1, "days", "Mon,Tue,Wed,Thu,Fri"),
            Cell(ProgrammingTable.UserGroupWindows, 1, "start", "07:00"),
            Cell(ProgrammingTable.UserGroupWindows, 1, "end", "19:00"),
            Cell(ProgrammingTable.OpenCloseWindows, 1, "enabled", "true"),
            Cell(ProgrammingTable.OpenCloseWindows, 1, "areas", "1,2"),
            Cell(ProgrammingTable.OpenCloseWindows, 1, "openEarly", "06:30"),
            Cell(ProgrammingTable.OpenCloseWindows, 1, "openStart", "07:00"),
            Cell(ProgrammingTable.OpenCloseWindows, 1, "openStop", "08:00"),
            Cell(ProgrammingTable.Holidays, 1, "dates", "01-01,02-29,12-25,12-31"),
            Cell(ProgrammingTable.AuthorityLevels, 4, "allows", "1,3,18,20,25"));
        Assert.All(reply.Results, r => Assert.True(r.Done, r.Edit.Table + " " + r.Edit.Column + ": " + r.Refusal));

        ProgrammingSheet again = await feed.ReadSheetAsync(CancellationToken.None);
        Assert.Equal("Sat,Sun", RowOf(again, ProgrammingTable.Schedules, 2).Cell("days"));
        Assert.Equal("true", RowOf(again, ProgrammingTable.Schedules, 2).Cell("skipHolidays"));
        Assert.Equal("1,3", RowOf(again, ProgrammingTable.Schedules, 2).Cell("holidays"));
        Assert.Equal("19:00", RowOf(again, ProgrammingTable.UserGroupWindows, 1).Cell("end"));
        Assert.Equal("1,2", RowOf(again, ProgrammingTable.OpenCloseWindows, 1).Cell("areas"));
        Assert.Equal("01-01,02-29,12-25,12-31", RowOf(again, ProgrammingTable.Holidays, 1).Cell("dates"));
        Assert.Equal("1,3,18,20,25", RowOf(again, ProgrammingTable.AuthorityLevels, 4).Cell("allows"));

        // Times out of order are the panel's to refuse, and it is said why.
        reply = await Send(feed, Cell(ProgrammingTable.OpenCloseWindows, 2, "enabled", "true"), Cell(ProgrammingTable.OpenCloseWindows, 2, "openStart", "09:00"),
            Cell(ProgrammingTable.OpenCloseWindows, 2, "openStop", "08:00"));
        Assert.All(reply.Results, r => Assert.Contains("early to late", r.Refusal));
    }

    [Fact]
    public async Task Finds_the_panel_on_its_address_without_signing_in()
    {
        using SimFarm farm = Farm();
        var known = Guid.NewGuid();
        var discovery = new BoschDiscovery((host, port) => port == farm.Ports[0] ? known : null, connectTimeout: TimeSpan.FromSeconds(2), answerTimeout: TimeSpan.FromSeconds(5));
        IReadOnlyList<DiscoveredPanel> found = await discovery.DiscoverAsync("127.0.0.1", "127.0.0.1", farm.Ports[0], CancellationToken.None);
        DiscoveredPanel panel = Assert.Single(found);
        Assert.Equal("B9512G", panel.Model);
        Assert.Equal(known, panel.KnownPanelId);
        Assert.Equal(0, farm.Stats.SignedIn);

        Assert.Throws<ArgumentException>(() => BoschDiscovery.Range("192.168.1.1", "192.168.2.9"));
        Assert.Equal(254, BoschDiscovery.Range("192.168.1.1", "192.168.1.254").Count);
    }
}
