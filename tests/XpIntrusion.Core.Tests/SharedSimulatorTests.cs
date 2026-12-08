using XpIntrusion.Core.Model;
using XpIntrusion.Core.Programming;
using XpIntrusion.Core.Shared;
using XpIntrusion.Drivers.Bosch;
using XpIntrusion.Simulator;

namespace XpIntrusion.Core.Tests;

/// <summary>
/// Shared programming end to end against twenty simulated panels: our driver over real TLS, the engine planning
/// and writing each panel (eight at a time), every write read back. One panel is offline and catches up when it
/// returns; a change made "at a keypad" becomes a difference that is put back, or kept as that person's access.
/// </summary>
public class SharedSimulatorTests
{
    private const string Passcode = "simulator1";
    private const int Worker = 120;

    /// <summary>A panel that can be taken offline: reads fail and writes are refused as a disconnected panel's are.</summary>
    private sealed class Switchable : IPanelProgramming
    {
        private readonly BoschSiteFeed _inner;

        public Switchable(BoschSiteFeed inner) => _inner = inner;

        public bool Offline { get; set; }

        public Guid PanelId => _inner.PanelId;

        public ProgrammingSchema.Limits Limits => _inner.Limits;

        public ProgrammingSheet? Sheet => _inner.Sheet;

        public Task<ProgrammingSheet> ReadSheetAsync(CancellationToken cancellationToken) =>
            Offline ? throw new IOException("The panel is not connected.") : _inner.ReadSheetAsync(cancellationToken);

        public Task<RowWriteResult> WriteRowAsync(RowWrite write, CancellationToken cancellationToken) =>
            Offline ? Task.FromResult(RowWriteResult.Refused("The panel is not connected.")) : _inner.WriteRowAsync(write, cancellationToken);
    }

    private static async Task<List<BoschSiteFeed>> Online(SimFarm farm)
    {
        var feeds = farm.Ports.Select((port, i) => new BoschSiteFeed(
            new BoschPanelSettings { Host = "127.0.0.1", Port = port, Name = "Simulated " + (i + 1), PinnedCertificateSha256 = farm.CertificateSha256 },
            () => Passcode, programmingInterval: TimeSpan.Zero)).ToList();
        feeds.ForEach(f => f.Start());
        var clock = System.Diagnostics.Stopwatch.StartNew();
        while (feeds.Any(f => f.Current.Panels.FirstOrDefault()?.Connection != ConnectionState.Online))
        {
            if (clock.Elapsed > TimeSpan.FromSeconds(30)) throw new Xunit.Sdk.XunitException("The simulated panels did not all come online.");
            await Task.Delay(50);
        }

        return feeds;
    }

    private static async Task Settle(SharedEngine engine)
    {
        for (int i = 0; i < 3; i++) await engine.Pending;
    }

    private static PanelSync StateOf(SharedEngine engine, Guid panel) => engine.Sync().Single(s => s.PanelId == panel);

    [Fact]
    public async Task Twenty_panels_are_brought_in_step_and_an_offline_panel_and_a_keypad_change_are_handled()
    {
        using SimFarm farm = SimFarm.Start(new SimFarmOptions
        {
            Panels = 20,
            BasePort = 0,
            Layout = new SimLayout { Areas = 2, Points = 4, Doors = 1, Outputs = 1, Keypads = 1, Users = 3, Passcode = Passcode },
        });
        List<BoschSiteFeed> feeds = await Online(farm);
        try
        {
            var panels = feeds.Select(f => new Switchable(f)).ToList();
            List<Guid> ids = panels.Select(p => p.PanelId).ToList();
            List<Guid> elementary = ids.Take(15).ToList(), highSchool = ids.Skip(15).ToList();
            Guid home = elementary[0], offline = highSchool[1], notSetUp = highSchool[4];
            panels[ids.IndexOf(offline)].Offline = true;

            string folder = Path.Combine(Path.GetTempPath(), "xpi-shared-" + Guid.NewGuid().ToString("N"));
            var audit = new List<string>();
            using var engine = new SharedEngine(new SharedStore(folder), () => panels, sealedText => sealedText, audit: line => { lock (audit) audit.Add(line); },
                today: () => new DateTime(2026, 11, 21), parallelism: 8);

            var staff = new AccessProfile(Guid.NewGuid(), "Staff · Home Building", 6, new[] { 1, 3, 6, 9, 72, 73, 74, 75 });
            var visiting = new AccessProfile(Guid.NewGuid(), "Maintenance · Visiting", 7, new[] { 74 });
            var elemGroup = new PanelGroup(Guid.NewGuid(), "All Elementary Schools", elementary, Array.Empty<Guid>());
            var hsGroup = new PanelGroup(Guid.NewGuid(), "High School Campus", highSchool, Array.Empty<Guid>());
            var holidays = new HolidayCalendar(Guid.NewGuid(), "District Holidays", 1, new[] { new DateTime(2026, 11, 26), new DateTime(2026, 12, 25) }, true);
            var weekdays = new[] { DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday, DayOfWeek.Friday };
            var unlock = new SharedSchedule(Guid.NewGuid(), "Front Doors · Unlock", SharedAction.UnlockDoors, 9, new TimeSpan(8, 0, 0), weekdays, new[] { holidays.Id }, hsGroup.Id, Array.Empty<Guid>(), true);
            var lockUp = unlock with { Id = Guid.NewGuid(), Name = "Front Doors · Lock", Action = SharedAction.LockDoors, Slot = 10, At = new TimeSpan(9, 0, 0) };
            var person = new Person(Guid.NewGuid(), "Worker One", Worker, false, new Credential(42, 10233, null), 2, new[]
            {
                new AccessAssignment(elemGroup.Id, null, visiting.Id, null, false),
                new AccessAssignment(null, home, staff.Id, null, true),
            });
            var shared = new SharedProgramming(0, new[] { elemGroup, hsGroup }, new[] { staff, visiting }, new[] { person }, new[] { holidays }, new[] { unlock, lockUp })
            {
                PreparedSlots = highSchool.Where(p => p != notSetUp)
                    .SelectMany(p => new[] { new PreparedSlot(p, 9, SharedAction.UnlockDoors), new PreparedSlot(p, 10, SharedAction.LockDoors) }).ToList(),
            };

            SharedSaveResult saved = engine.Save(shared, new Dictionary<Guid, string> { [person.Id] = "482915" }, "Operator");
            Assert.Null(saved.Problem);
            Assert.Equal(1, saved.Version);
            await Settle(engine);

            // One code, entered once, on every elementary school; staff at home, visiting elsewhere; not at the high school.
            for (int i = 0; i < 20; i++)
            {
                SimPanel sim = farm.Panel(i + 1);
                if (i < 15)
                {
                    Assert.True(sim.HasUser(Worker), "panel " + (i + 1) + ": " + string.Join(" / ", engine.Sync().Where(x => x.PanelId == ids[i]).Select(x => x.State + " " + string.Join("; ", x.Refusals))) + " | sync count " + engine.Sync().Count);
                    Assert.Equal("482915", sim.PasscodeOf(Worker));
                    Assert.Equal(ids[i] == home ? 6 : 7, sim.LevelOf(Worker, 1));
                    Assert.Equal(PanelSyncState.InStep, StateOf(engine, ids[i]).State);
                }
                else
                {
                    Assert.False(sim.HasUser(Worker), "panel " + (i + 1));
                }
            }

            // The visiting level opens doors only while disarmed and does not disarm; the home level does both.
            ProgrammingSheet second = feeds[1].Sheet!;
            IReadOnlyList<int> visitingAllows = ProgrammingCells.ToNumbers(second.Rows(ProgrammingTable.AuthorityLevels).Single(r => r.Number == 7).Cell("allows"));
            Assert.Contains(74, visitingAllows);
            Assert.DoesNotContain(72, visitingAllows);
            Assert.DoesNotContain(75, visitingAllows);

            // The campus's front-door schedules, holidays off, on every prepared panel; the unprepared one is NotReady; the offline one waits.
            foreach (Guid p in highSchool.Where(p => p != offline && p != notSetUp))
            {
                ProgrammingRow slot = feeds[ids.IndexOf(p)].Sheet!.Rows(ProgrammingTable.Schedules).Single(r => r.Number == 9);
                Assert.Equal("08:00", slot.Cell("time"));
                Assert.Equal("Mon,Tue,Wed,Thu,Fri", slot.Cell("days"));
                Assert.Equal("true", slot.Cell("skipHolidays"));
                Assert.Equal(PanelSyncState.InStep, StateOf(engine, p).State);
            }

            Assert.Equal(PanelSyncState.NotReady, StateOf(engine, notSetUp).State);
            Assert.Equal(PanelSyncState.Waiting, StateOf(engine, offline).State);

            // The offline panel comes back and catches up.
            panels[ids.IndexOf(offline)].Offline = false;
            await engine.ApplyAsync(new[] { offline }, SharedEngine.Background, false);
            Assert.Equal(PanelSyncState.InStep, StateOf(engine, offline).State);
            Assert.Equal("09:00", feeds[ids.IndexOf(offline)].Sheet!.Rows(ProgrammingTable.Schedules).Single(r => r.Number == 10).Cell("time"));

            // Someone changes the worker's level at a keypad: a difference, not overwritten...
            Guid changedAt = elementary[1];
            SimPanel atKeypad = farm.Panel(2);
            atKeypad.SetLevelAtKeypad(Worker, 1, 2);
            await engine.ApplyAsync(new[] { changedAt }, SharedEngine.Background, true);
            PanelSync different = StateOf(engine, changedAt);
            Assert.Equal(PanelSyncState.Different, different.State);
            Assert.Equal(2, atKeypad.LevelOf(Worker, 1));

            // ...until it is put back.
            Assert.Null(await engine.AnswerAsync(Assert.Single(different.Differences).Key, DifferenceAnswer.PutBack, "Operator"));
            Assert.Equal(7, atKeypad.LevelOf(Worker, 1));
            Assert.Equal(PanelSyncState.InStep, StateOf(engine, changedAt).State);

            // A keypad change to a level that is an access profile's is kept as that person's own access on that panel.
            Guid keptAt = elementary[2];
            SimPanel keeps = farm.Panel(3);
            keeps.SetLevelAtKeypad(Worker, 1, 6);
            await engine.ApplyAsync(new[] { keptAt }, SharedEngine.Background, true);
            PanelDifference d = Assert.Single(StateOf(engine, keptAt).Differences);
            Assert.Null(await engine.AnswerAsync(d.Key, DifferenceAnswer.KeepPanels, "Operator"));
            Assert.Equal(6, keeps.LevelOf(Worker, 1));
            Assert.Equal(7, keeps.LevelOf(Worker, 2));
            Assert.Equal(PanelSyncState.InStep, StateOf(engine, keptAt).State);
            Assert.Contains(engine.Current.People.Single().Access, a => a.Panel == keptAt && a.Profile == staff.Id && a.IsHome);

            // Taking the worker's elementary access away removes them from every elementary school but home.
            SharedProgramming now = engine.Current;
            Person without = now.People.Single() with { Access = now.People.Single().Access.Where(a => a.PanelGroup == null).ToList() };
            Assert.Null(engine.Save(now with { People = new[] { without } }, null, "Operator").Problem);
            await Settle(engine);
            Assert.True(farm.Panel(1).HasUser(Worker));
            Assert.True(farm.Panel(3).HasUser(Worker));
            Assert.False(farm.Panel(2).HasUser(Worker));
            Assert.All(Enumerable.Range(4, 12), n => Assert.False(farm.Panel(n).HasUser(Worker)));

            // Every change is written down, never with the passcode.
            lock (audit)
            {
                Assert.Contains(audit, l => l.Contains("Operator") && l.Contains("passcode"));
                Assert.DoesNotContain(audit, l => l.Contains("482915"));
            }

            // What was written to each panel is remembered across a restart of the engine.
            using var again = new SharedEngine(new SharedStore(folder), () => panels, s => s, today: () => new DateTime(2026, 11, 21));
            Assert.Equal(engine.Current.Version, again.Current.Version);
            Assert.True(again.Current.People.Single().HasPasscode);
        }
        finally
        {
            feeds.ForEach(f => f.Dispose());
        }
    }

    [Fact]
    public void A_save_made_against_an_older_version_or_with_a_passcode_someone_else_has_is_refused()
    {
        string folder = Path.Combine(Path.GetTempPath(), "xpi-shared-" + Guid.NewGuid().ToString("N"));
        using var engine = new SharedEngine(new SharedStore(folder), () => Array.Empty<IPanelProgramming>(), s => s);
        var profile = new AccessProfile(Guid.NewGuid(), "Staff", 3, new[] { 74 });
        var a = new Person(Guid.NewGuid(), "Person One", 10, false, null, 0, Array.Empty<AccessAssignment>());
        var b = a with { Id = Guid.NewGuid(), Name = "Person Two", UserNumber = 11 };
        var shared = new SharedProgramming(0, Array.Empty<PanelGroup>(), new[] { profile }, new[] { a, b }, Array.Empty<HolidayCalendar>(), Array.Empty<SharedSchedule>());

        Assert.Contains("same passcode", engine.Save(shared, new Dictionary<Guid, string> { [a.Id] = "1234", [b.Id] = "1234" }, "Operator").Problem);
        Assert.Contains("3 to 6 digits", engine.Save(shared, new Dictionary<Guid, string> { [a.Id] = "12" }, "Operator").Problem);
        Assert.Null(engine.Save(shared, new Dictionary<Guid, string> { [a.Id] = "1234" }, "Operator").Problem);
        Assert.Contains("Someone else saved", engine.Save(shared, null, "Operator").Problem);
        Assert.True(engine.Current.People.Single(p => p.Id == a.Id).HasPasscode);
        Assert.False(engine.Current.People.Single(p => p.Id == b.Id).HasPasscode);

        // The passcode is on disk only sealed and protected, never as typed.
        Assert.DoesNotContain("\"1234\"", File.ReadAllText(Path.Combine(folder, "shared.json")));
    }
}
