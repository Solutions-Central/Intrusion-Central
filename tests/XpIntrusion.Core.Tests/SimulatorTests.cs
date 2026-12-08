using XpIntrusion.Core.Feed;
using XpIntrusion.Core.Model;
using XpIntrusion.Drivers.Bosch;
using XpIntrusion.Simulator;

namespace XpIntrusion.Core.Tests;

/// <summary>
/// Our driver, unchanged (BoschSiteFeed, Mode2Connection, Mode2Client), against simulated panels over real
/// TLS on this machine: signing in, the full read, changes the panel announces, commands, the read of the
/// panel's set-up, and who made a change. The simulator mirrors what our driver expects, so these show the
/// pieces work together; they do not prove a real panel answers the same way.
/// </summary>
public class SimulatorTests
{
    private const string Passcode = "simulator1";
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(10);

    private static SimFarm Farm(int panels = 1, int maxConnections = 1) => SimFarm.Start(new SimFarmOptions
    {
        Panels = panels,
        BasePort = 0,
        Layout = new SimLayout
        {
            Areas = 2,
            Points = 8,
            Doors = 1,
            Outputs = 2,
            Keypads = 2,
            Users = 3,
            Passcode = Passcode,
            MaxAutomationConnections = maxConnections,
            ExitDelay = TimeSpan.FromSeconds(1),
            DoorCycleTime = TimeSpan.FromMilliseconds(500),
        },
    });

    private static BoschSiteFeed Feed(SimFarm farm, int panel = 1, string passcode = Passcode, TimeSpan? deviceInterval = null)
    {
        var feed = new BoschSiteFeed(
            new BoschPanelSettings { Host = "127.0.0.1", Port = farm.Ports[panel - 1], Name = "Simulated " + panel, PinnedCertificateSha256 = farm.CertificateSha256 },
            () => passcode,
            deviceInterval: deviceInterval);
        feed.Start();
        return feed;
    }

    /// <summary>Waits until the feed's panel stands as asked. Fails with what it last saw.</summary>
    private static async Task<PanelState> Until(BoschSiteFeed feed, Func<PanelState, bool> condition, string what)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        while (clock.Elapsed < Patience)
        {
            PanelState? panel = feed.Current.Panels.FirstOrDefault();
            if (panel != null && condition(panel)) return panel;
            await Task.Delay(25);
        }

        PanelState? last = feed.Current.Panels.FirstOrDefault();
        throw new Xunit.Sdk.XunitException($"Waited {Patience.TotalSeconds} s for {what}. Last seen: {last?.Connection} {feed.LastError}");
    }

    private static Task<PanelState> Online(BoschSiteFeed feed) => Until(feed, p => p.Connection == ConnectionState.Online, "the panel to come online");

    private static AreaState Area(PanelState panel, int area) => panel.Areas.Single(a => a.Number == area);

    private static PointState Point(PanelState panel, int point) => panel.Areas.SelectMany(a => a.Points).Single(p => p.Number == point);

    private static PanelRequest Arm(Guid panel, PanelAction action, params int[] areas) => new(panel, action, areas, Array.Empty<int>());

    [Fact]
    public async Task Signs_in_and_reads_the_whole_panel()
    {
        using SimFarm farm = Farm();
        using BoschSiteFeed feed = Feed(farm);
        PanelState panel = await Online(feed);

        Assert.Equal(PanelModel.B9512G, panel.Model);
        Assert.True(feed.LiveUpdates);
        Assert.Equal(new[] { 1, 2 }, panel.Areas.Select(a => a.Number));
        Assert.Equal("Area Name 1", Area(panel, 1).Name);
        Assert.Equal(new[] { 1, 3, 5, 7 }, Area(panel, 1).Points.Select(p => p.Number));
        Assert.Equal("Kitchen Window 2", Point(panel, 2).Name);
        Assert.All(panel.Areas.SelectMany(a => a.Points), p => Assert.Equal(PointStatus.Normal, p.Status));
        Assert.Equal("Door Name 1", Assert.Single(panel.Doors!).Name);
        Assert.Equal(new[] { "Output Name 1", "Output Name 2" }, panel.Outputs!.Select(o => o.Name));
        Assert.Equal(1, farm.Stats.SignedIn);
    }

    [Fact]
    public async Task Shows_a_change_the_panel_announces()
    {
        using SimFarm farm = Farm();
        using BoschSiteFeed feed = Feed(farm);
        await Online(feed);
        SimPanel sim = farm.Panel(1);

        sim.Fault(3);
        await Until(feed, p => Point(p, 3).Status == PointStatus.Faulted, "point 3 to show open");
        sim.Restore(3);
        await Until(feed, p => Point(p, 3).Status == PointStatus.Normal, "point 3 to show normal again");

        // Armed, a point that opens is an alarm. Disarming keeps only the panel's memory of it, which clearing ends.
        Guid id = feed.Current.Panels[0].Id;
        Assert.True((await feed.SendAsync(Arm(id, PanelAction.AllOnInstant, 1), CancellationToken.None)).Succeeded);
        sim.Fault(5);
        await Until(feed, p => Point(p, 5).Status == PointStatus.Alarm, "point 5 to show an alarm");
        sim.Restore(5);
        Assert.True((await feed.SendAsync(Arm(id, PanelAction.Disarm, 1), CancellationToken.None)).Succeeded);
        await Until(feed, p => Area(p, 1).HasAlarmMemory && Point(p, 5).Status != PointStatus.Alarm, "the alarm to become memory");
        Assert.True((await feed.SendAsync(Arm(id, PanelAction.ClearAlarmMemory, 1), CancellationToken.None)).Succeeded);
        await Until(feed, p => !Area(p, 1).HasAlarmMemory, "the alarm memory to clear");
    }

    [Fact]
    public async Task Arms_disarms_and_bypasses_and_names_who_did_it()
    {
        using SimFarm farm = Farm();
        using BoschSiteFeed feed = Feed(farm);
        Guid id = (await Online(feed)).Id;
        SimPanel sim = farm.Panel(1);

        Assert.True((await feed.SendAsync(Arm(id, PanelAction.AllOnInstant, 1), CancellationToken.None)).Succeeded);
        PanelState armed = await Until(feed, p => Area(p, 1).ArmState == ArmState.AllOn && Area(p, 1).ChangedBy.Length > 0, "area 1 armed and named");
        Assert.Equal("Automation", Area(armed, 1).ChangedBy);
        Assert.True(sim.IsArmed(1));

        Assert.True((await feed.SendAsync(Arm(id, PanelAction.Disarm, 1), CancellationToken.None)).Succeeded);
        await Until(feed, p => Area(p, 1).ArmState == ArmState.Disarmed, "area 1 disarmed");

        // With a point open the panel will not arm, and the operator is told it is about the points.
        sim.Fault(2);
        await Until(feed, p => Point(p, 2).Status == PointStatus.Faulted, "point 2 open");
        PanelReply refused = await feed.SendAsync(Arm(id, PanelAction.AllOnInstant, 2), CancellationToken.None);
        Assert.False(refused.Succeeded);
        Assert.True(refused.NotReady);
        Assert.False(sim.IsArmed(2));

        Assert.True((await feed.SendAsync(new PanelRequest(id, PanelAction.Bypass, Array.Empty<int>(), new[] { 2 }), CancellationToken.None)).Succeeded);
        PanelState bypassed = await Until(feed, p => Point(p, 2).Status == PointStatus.Bypassed && Point(p, 2).ChangedBy.Length > 0, "point 2 bypassed and named");
        Assert.Equal("Automation", Point(bypassed, 2).ChangedBy);
        Assert.True(sim.PointBypassed(2));
        Assert.True((await feed.SendAsync(new PanelRequest(id, PanelAction.Unbypass, Array.Empty<int>(), new[] { 2 }), CancellationToken.None)).Succeeded);
        await Until(feed, p => Point(p, 2).Status == PointStatus.Faulted, "point 2 back in service");

        // With an exit delay, who armed is only written when the delay ends; the name follows then.
        sim.Restore(2);
        Assert.True((await feed.SendAsync(Arm(id, PanelAction.AllOnDelay, 2), CancellationToken.None)).Succeeded);
        await Until(feed, p => Area(p, 2).Delay == AreaDelay.Exit, "area 2 counting down its exit delay");
        await Until(feed, p => Area(p, 2).Delay == AreaDelay.None && Area(p, 2).ChangedBy == "Automation", "area 2 armed and named after the delay");
    }

    [Fact]
    public async Task Works_doors_and_outputs()
    {
        using SimFarm farm = Farm();
        using BoschSiteFeed feed = Feed(farm);
        Guid id = (await Online(feed)).Id;

        Assert.True((await feed.SendAsync(PanelRequest.ForDoor(id, 1, PanelAction.DoorUnlock), CancellationToken.None)).Succeeded);
        PanelState unlocked = await Until(feed, p => p.Doors![0].Mode == DoorMode.Unlocked && p.Doors[0].ChangedBy.Length > 0, "door 1 unlocked and named");
        Assert.Equal("Automation", unlocked.Doors![0].ChangedBy);
        Assert.True((await feed.SendAsync(PanelRequest.ForDoor(id, 1, PanelAction.DoorLock), CancellationToken.None)).Succeeded);
        await Until(feed, p => p.Doors![0].Mode == DoorMode.Locked, "door 1 locked");

        // A cycle locks again by itself.
        Assert.True((await feed.SendAsync(PanelRequest.ForDoor(id, 1, PanelAction.DoorCycle), CancellationToken.None)).Succeeded);
        await Until(feed, p => p.Doors![0].Mode == DoorMode.Cycling, "door 1 cycling");
        await Until(feed, p => p.Doors![0].Mode == DoorMode.Locked, "door 1 locked again");

        Assert.True((await feed.SendAsync(PanelRequest.ForOutput(id, 2, true), CancellationToken.None)).Succeeded);
        await Until(feed, p => p.Outputs!.Single(o => o.Number == 2).IsOn, "output 2 on");
    }

    [Fact]
    public async Task Reads_the_panels_set_up_and_names_keypad_users()
    {
        using SimFarm farm = Farm();
        using BoschSiteFeed feed = Feed(farm, deviceInterval: TimeSpan.FromMilliseconds(500));
        PanelState panel = await Until(feed, p => p.Connection == ConnectionState.Online && p.Programming?.Users != null && p.Devices != null, "the set-up to be read");

        PanelProgramming programming = panel.Programming!;
        Assert.Equal(new[] { 0, 1, 2, 3 }, programming.Users!.Select(u => u.Number));
        Assert.Equal("User Name 2", programming.Users![2].Name);
        Assert.NotEmpty(programming.Users![2].Authority);
        Assert.Equal(15, programming.AuthorityLevels!.Count);
        Assert.Equal(4, programming.Schedules!.Count);
        Assert.Contains(programming.UserGroups!, g => g.Name == "Group Name 1");
        Assert.Equal("3.15.24", panel.Firmware);
        Assert.Equal(new[] { 1, 2 }, panel.Devices!.Where(d => d.Kind == PanelDeviceKind.Keypad).Select(d => d.Address));
        Assert.All(panel.Devices!, d => Assert.Equal(13600, d.Millivolts));
        Assert.Single(panel.Devices!, d => d.Kind == PanelDeviceKind.DoorController);

        // Who did something at a keypad is named from the panel's own users.
        SimPanel sim = farm.Panel(1);
        Assert.True(sim.KeypadArm(2, SimPanel.AllOnInstant, 2));
        await Until(feed, p => Area(p, 2).ArmState == ArmState.AllOn && Area(p, 2).ChangedBy == "User Name 2", "area 2 armed by User Name 2");

        // A keypad that stops answering shows within the device check.
        sim.KeypadAnswering(1, false);
        await Until(feed, p => p.Devices?.Any(d => d.Kind == PanelDeviceKind.Keypad && d.Address == 1 && !d.Answering) == true, "keypad 1 not answering");
        sim.KeypadAnswering(1, true);
        await Until(feed, p => p.Devices?.All(d => d.Answering) == true, "keypad 1 answering again");
    }

    [Fact]
    public async Task Turns_away_a_wrong_passcode_and_a_second_connection()
    {
        using SimFarm farm = Farm();
        using (BoschSiteFeed wrong = Feed(farm, passcode: "not-the-passcode"))
        {
            await Until(wrong, p => wrong.PasscodeRejected, "the passcode to be rejected");
            Assert.Equal(ConnectionState.Offline, wrong.Current.Panels[0].Connection);
        }

        using BoschSiteFeed first = Feed(farm);
        await Online(first);
        using BoschSiteFeed second = Feed(farm);
        await Until(second, p => second.LastError.Contains("in use", StringComparison.Ordinal), "the second connection to be turned away");
        Assert.False(second.PasscodeRejected);
        Assert.Equal(1, farm.Stats.SignedIn);
    }

    [Fact]
    public async Task Several_panels_at_once()
    {
        using SimFarm farm = Farm(panels: 3);
        var feeds = Enumerable.Range(1, 3).Select(n => Feed(farm, n)).ToList();
        try
        {
            foreach (BoschSiteFeed feed in feeds) await Online(feed);
            farm.Panel(2).Fault(4);
            await Until(feeds[1], p => Point(p, 4).Status == PointStatus.Faulted, "point 4 open on panel 2");
            Assert.Equal(PointStatus.Normal, Point(feeds[0].Current.Panels[0], 4).Status);
            Assert.Equal(PointStatus.Normal, Point(feeds[2].Current.Panels[0], 4).Status);
            Assert.Equal(3, farm.Stats.SignedIn);
        }
        finally
        {
            foreach (BoschSiteFeed feed in feeds) feed.Dispose();
        }
    }

    [Fact]
    public async Task Reconnects_after_the_panel_drops_the_connection()
    {
        using SimFarm farm = Farm();
        using BoschSiteFeed feed = Feed(farm);
        await Online(feed);
        Assert.Equal(1, farm.Drop(farm.Panel(1)));
        await Until(feed, p => p.Connection != ConnectionState.Online, "the feed to notice the drop");
        await Online(feed);
        farm.Panel(1).Fault(1);
        await Until(feed, p => Point(p, 1).Status == PointStatus.Faulted, "a change after reconnecting");
    }

    [Fact]
    public void Splits_change_messages_to_the_panels_size()
    {
        // A panel's whole state, announced at once, must fit the messages our driver reads.
        var layout = new SimLayout { Areas = 32, Points = 599 - 32, Doors = 32, Passcode = Passcode };
        layout.Validate();
        var panel = new SimPanel(1, layout);
        IReadOnlyList<byte[]> items = panel.FullState(true);
        Assert.All(items, i => Assert.True(i.Length <= Mode2Frame.MaxStatusLength));
        IReadOnlyList<Mode2StatusItem> parsed = items.SelectMany(i => Mode2Status.Parse(i, out bool complete).Where(_ => complete)).ToList();
        Assert.Equal(567, parsed.Where(i => i.Type == Mode2StatusType.PointExtended).Sum(i => i.Entries.Count));
        Assert.Equal(32, parsed.Where(i => i.Type == Mode2StatusType.AreaOnOff).Sum(i => i.Entries.Count));
    }
}
