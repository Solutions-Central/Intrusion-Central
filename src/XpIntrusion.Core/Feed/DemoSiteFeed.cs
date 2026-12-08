using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using XpIntrusion.Core.Model;

namespace XpIntrusion.Core.Feed
{
    /// <summary>
    /// Made-up data matching the approved mockups: three panels, eleven areas, one alarm.
    /// Used to build and test the screens before a panel is connected. Snapshots are marked
    /// <see cref="SiteSnapshot.IsDemo"/> so the screens can say so.
    /// </summary>
    public sealed class DemoSiteFeed : ISiteFeed, IPanelCommands
    {
        private readonly Func<DateTimeOffset> _clock;

        public DemoSiteFeed(Func<DateTimeOffset>? clock = null)
        {
            _clock = clock ?? (() => DateTimeOffset.Now);
        }

        public SiteSnapshot Current { get; private set; } = SiteSnapshot.Empty;

        public event EventHandler<SiteSnapshot>? Changed;

        public void Start()
        {
            Current = Build(_clock());
            Changed?.Invoke(this, Current);
        }

        /// <summary>Pretends the panel did what was asked, so the actions can be tried without a panel.</summary>
        public Task<PanelReply> SendAsync(PanelRequest request, CancellationToken cancellationToken)
        {
            if (request is null) throw new ArgumentNullException(nameof(request));
            PanelState? asked = Current.Panels.FirstOrDefault(p => p.Id == request.PanelId);
            if (asked == null) return Task.FromResult(PanelReply.Failed("That panel is not in the demo."));

            // As a panel does: an area with an open point does not arm, unless it is told to bypass what is open.
            if (request.IsArming && !request.BypassOpen
                && asked.Areas.Any(a => request.Areas.Contains(a.Number) && !a.IsArmed && a.Points.Any(p => p.Status == PointStatus.Faulted)))
            {
                return Task.FromResult(PanelReply.NotReadyToArm("The panel would not arm. A point in the area is open or bypassed."));
            }

            DateTimeOffset now = _clock();

            // Silencing bells and resetting sensors change nothing the screens show.
            if (request.Action == PanelAction.SilenceBells || request.Action == PanelAction.ResetSensors) return Task.FromResult(PanelReply.Done);

            if (request.Action == PanelAction.ClearAlarmMemory)
            {
                Current = Current with
                {
                    Panels = Current.Panels.Select(p => p.Id != request.PanelId ? p : p with
                    {
                        Areas = p.Areas.Select(a => request.Areas.Contains(a.Number) ? a with { AlarmMemory = null } : a).ToList(),
                    }).ToList(),
                    TakenAt = now,
                };
                Changed?.Invoke(this, Current);
                return Task.FromResult(PanelReply.Done);
            }

            if (request.IsAboutOutputs)
            {
                if (asked.Outputs == null || request.OutputNumbers.Any(n => asked.Outputs.All(o => o.Number != n)))
                {
                    return Task.FromResult(PanelReply.Failed("The panel has no such output."));
                }

                bool on = request.Action == PanelAction.OutputOn;
                Replace(asked with
                {
                    Outputs = asked.Outputs.Select(o => request.OutputNumbers.Contains(o.Number) && o.IsOn != on ? o with { IsOn = on, LastChange = now } : o).ToList(),
                }, now);
                return Task.FromResult(PanelReply.Done);
            }

            if (request.IsAboutDoors)
            {
                if (asked.Doors == null || request.DoorNumbers.Any(n => asked.Doors.All(d => d.Number != n)))
                {
                    return Task.FromResult(PanelReply.Failed("The panel has no such door."));
                }

                DoorMode mode = request.Action == PanelAction.DoorCycle ? DoorMode.Cycling
                    : request.Action == PanelAction.DoorUnlock ? DoorMode.Unlocked
                    : request.Action == PanelAction.DoorSecure ? DoorMode.Secured
                    : DoorMode.Locked;
                PanelState With(DoorMode to) => Current.Panels.First(p => p.Id == request.PanelId) with
                {
                    Doors = Current.Panels.First(p => p.Id == request.PanelId).Doors!
                        .Select(d => request.DoorNumbers.Contains(d.Number) && d.Mode != to ? d with { Mode = to, LastChange = now } : d).ToList(),
                };
                Replace(With(mode), now);

                // A door that was cycled locks again by itself. Here it does so at once.
                if (mode == DoorMode.Cycling) Replace(With(DoorMode.Locked), now);
                return Task.FromResult(PanelReply.Done);
            }

            var panels = Current.Panels.Select(panel => panel.Id != request.PanelId ? panel : panel with
            {
                Areas = panel.Areas.Select(area => Apply(area, request, now)).ToList(),
            }).ToList();

            Current = WithReadiness(Current with { Panels = panels, TakenAt = now });
            Changed?.Invoke(this, Current);
            return Task.FromResult(PanelReply.Done);
        }

        private void Replace(PanelState panel, DateTimeOffset now)
        {
            Current = Current with { Panels = Current.Panels.Select(p => p.Id == panel.Id ? panel : p).ToList(), TakenAt = now };
            Changed?.Invoke(this, Current);
        }

        /// <summary>Says of each disarmed area whether it is ready to arm, the way a panel says it: not while a point in it is open.</summary>
        private static SiteSnapshot WithReadiness(SiteSnapshot site)
        {
            // A panel or an area that it changes nothing about is handed on as it was, not as a copy.
            bool any = false;
            var panels = site.Panels.Select(panel =>
            {
                bool changed = false;
                var areas = panel.Areas.Select(a =>
                {
                    bool? ready = a.IsArmed ? (bool?)null : !a.Points.Any(p => p.Status == PointStatus.Faulted);
                    if (ready == a.ReadyToArm) return a;
                    changed = true;
                    return a with { ReadyToArm = ready };
                }).ToList();
                if (!changed) return panel;
                any = true;
                return panel with { Areas = areas };
            }).ToList();
            return any ? site with { Panels = panels } : site;
        }

        private static AreaState Apply(AreaState area, PanelRequest request, DateTimeOffset now)
        {
            switch (request.Action)
            {
                case PanelAction.Bypass:
                case PanelAction.Unbypass:
                    PointStatus status = request.Action == PanelAction.Bypass ? PointStatus.Bypassed : PointStatus.Normal;
                    return area with
                    {
                        Points = area.Points.Select(p => request.Points.Contains(p.Number) && p.Status != status ? p with { Status = status, LastChange = now } : p).ToList(),
                    };

                default:
                    if (!request.Areas.Contains(area.Number)) return area;
                    ArmState arm = request.Action == PanelAction.Disarm ? ArmState.Disarmed
                        : request.Action == PanelAction.PartOnDelay || request.Action == PanelAction.PartOnInstant ? ArmState.PartOn
                        : ArmState.AllOn;
                    if (arm == area.ArmState) return area;

                    // Disarming ends an alarm, as it does on a panel. The door that caused it is still open, and
                    // the panel remembers the alarm until it is cleared or the area is armed again.
                    // Arming over open points bypasses them, which is what the panel was told to do.
                    var points = arm == ArmState.Disarmed
                        ? area.Points.Select(p => p.Status == PointStatus.Alarm ? p with { Status = PointStatus.Faulted, LastChange = now } : p).ToList()
                        : request.BypassOpen
                            ? area.Points.Select(p => p.Status == PointStatus.Faulted ? p with { Status = PointStatus.Bypassed, LastChange = now } : p).ToList()
                            : area.Points;
                    IReadOnlyList<int>? memory = arm == ArmState.Disarmed
                        ? area.Points.Where(p => p.Status == PointStatus.Alarm).Select(p => p.Number).Concat(area.AlarmMemoryPoints).Distinct().OrderBy(n => n).ToList()
                        : null;
                    return area with { ArmState = arm, Points = points, LastChange = now, AlarmMemory = memory != null && memory.Count > 0 ? memory : null };
            }
        }

        public void Dispose()
        {
            Changed = null;
        }

        public static SiteSnapshot Build(DateTimeOffset now)
        {
            DateTimeOffset Ago(int hours, int minutes, int seconds) => now - new TimeSpan(hours, minutes, seconds);
            PointState P(int number, string name, PointKind kind, PointStatus status, DateTimeOffset at) => new PointState(number, name, kind, status, at);

            var headquarters = new PanelState(
                new Guid("3f1c2a90-5b7e-4d21-9c3a-0a1b2c3d4e01"), "Headquarters", PanelModel.B9512G, ConnectionState.Online,
                new List<AreaState>
                {
                    new AreaState(1, "Lobby and Reception", ArmState.Disarmed, 24, new List<PointState>
                    {
                        P(1, "Front Entrance Door", PointKind.DoorContact, PointStatus.Normal, Ago(20, 13, 2)),
                        P(2, "Lobby Motion", PointKind.Motion, PointStatus.Normal, Ago(20, 13, 0)),
                        P(6, "Reception Motion", PointKind.Motion, PointStatus.Trouble, Ago(0, 22, 50)),
                        P(7, "Reception Panic Button", PointKind.Panic, PointStatus.Normal, Ago(14, 35, 18)),
                    }, Ago(20, 13, 2)),
                    new AreaState(2, "Warehouse", ArmState.AllOn, 41, new List<PointState>
                    {
                        P(14, "Loading Dock Door", PointKind.DoorContact, PointStatus.Alarm, Ago(0, 1, 13)),
                        P(17, "Dock Office Window", PointKind.GlassBreak, PointStatus.Faulted, Ago(0, 0, 18)),
                        P(15, "Roll-Up Door 1", PointKind.OverheadDoor, PointStatus.Bypassed, Ago(4, 17, 8)),
                        P(12, "Dock Motion East", PointKind.Motion, PointStatus.Normal, Ago(0, 1, 1)),
                        P(13, "Dock Motion West", PointKind.Motion, PointStatus.Normal, Ago(4, 11, 39)),
                        P(16, "Roll-Up Door 2", PointKind.OverheadDoor, PointStatus.Normal, Ago(4, 11, 39)),
                        P(18, "Racking Aisle A", PointKind.Motion, PointStatus.Normal, Ago(0, 0, 39)),
                        P(20, "Cage Door", PointKind.DoorContact, PointStatus.Normal, Ago(4, 11, 39)),
                    }, Ago(0, 1, 13)),
                    new AreaState(3, "Server Room", ArmState.AllOn, 9, new List<PointState>
                    {
                        P(30, "Server Room Door", PointKind.DoorContact, PointStatus.Normal, Ago(7, 45, 36)),
                        P(31, "Server Room Motion", PointKind.Motion, PointStatus.Normal, Ago(7, 45, 40)),
                        P(32, "Rack Temperature", PointKind.Temperature, PointStatus.Normal, Ago(17, 0, 20)),
                        P(33, "Under-Floor Water", PointKind.Water, PointStatus.Normal, Ago(17, 0, 20)),
                    }, Ago(7, 45, 20)),
                    new AreaState(4, "Offices", ArmState.AllOn, 38, new List<PointState>
                    {
                        P(40, "Office Entrance", PointKind.DoorContact, PointStatus.Normal, Ago(7, 3, 30)),
                        P(42, "Hallway Smoke Detector", PointKind.Smoke, PointStatus.Normal, Ago(18, 15, 20)),
                    }, Ago(7, 3, 16)),
                    new AreaState(5, "Loading Yard", ArmState.PartOn, 22, new List<PointState>
                    {
                        P(50, "Yard Gate", PointKind.OverheadDoor, PointStatus.Normal, Ago(6, 16, 49)),
                        P(51, "Yard Motion North", PointKind.Motion, PointStatus.Normal, Ago(6, 16, 40)),
                    }, Ago(6, 15, 20)),
                    new AreaState(6, "Executive Suite", ArmState.AllOn, 14, new List<PointState>
                    {
                        P(60, "Suite Entrance", PointKind.DoorContact, PointStatus.Normal, Ago(7, 30, 22)),
                        P(61, "Suite Motion", PointKind.Motion, PointStatus.Normal, Ago(7, 30, 18)),
                    }, Ago(7, 30, 10)),
                },
                Outputs: new List<OutputState>
                {
                    new OutputState(1, "Bell", true, Ago(0, 1, 13)),
                    new OutputState(4, "Yard Lights", false, Ago(9, 2, 0)),
                    new OutputState(5, "Yard Gate Motor", false, Ago(6, 16, 49)),
                },
                Doors: new List<DoorState>
                {
                    new DoorState(1, "Front Entrance", DoorMode.Unlocked, Ago(8, 10, 0)),
                    new DoorState(2, "Server Room", DoorMode.Locked, Ago(7, 45, 36)),
                    new DoorState(3, "Loading Dock Office", DoorMode.Locked, Ago(4, 12, 5)),
                },
                Programming: DemoProgramming.Headquarters(),
                Devices: DemoProgramming.Headquarters().Devices!.Select(d => d with { LastChange = d.Answering ? (DateTimeOffset?)null : Ago(0, 42, 10) }).ToList());

            var annex = new PanelState(
                new Guid("3f1c2a90-5b7e-4d21-9c3a-0a1b2c3d4e02"), "Annex", PanelModel.B6512, ConnectionState.Online,
                new List<AreaState>
                {
                    new AreaState(1, "Annex Main", ArmState.Disarmed, 19, new List<PointState>
                    {
                        P(1, "Annex Front Door", PointKind.DoorContact, PointStatus.Normal, Ago(19, 45, 8)),
                        P(2, "Annex Motion", PointKind.Motion, PointStatus.Normal, Ago(19, 44, 20)),
                        P(3, "Annex Rear Door", PointKind.DoorContact, PointStatus.Normal, Ago(8, 54, 35)),
                    }, Ago(19, 45, 8)),
                    new AreaState(2, "Annex Storage", ArmState.AllOn, 12, new List<PointState>
                    {
                        P(8, "Storage Door", PointKind.DoorContact, PointStatus.Normal, Ago(8, 30, 30)),
                        P(9, "Storage Motion", PointKind.Motion, PointStatus.Normal, Ago(8, 30, 28)),
                    }, Ago(8, 30, 20)),
                },
                Outputs: new List<OutputState>(),
                Doors: new List<DoorState>());

            var distribution = new PanelState(
                new Guid("3f1c2a90-5b7e-4d21-9c3a-0a1b2c3d4e03"), "Distribution Center", PanelModel.B8512G, ConnectionState.Online,
                new List<AreaState>
                {
                    new AreaState(1, "Shipping", ArmState.PartOn, 28, new List<PointState>
                    {
                        P(1, "Shipping Door 1", PointKind.OverheadDoor, PointStatus.Normal, Ago(5, 16, 10)),
                        P(2, "Shipping Door 2", PointKind.OverheadDoor, PointStatus.Bypassed, Ago(5, 16, 50)),
                        P(5, "Shipping Office Motion", PointKind.Motion, PointStatus.Normal, Ago(5, 15, 50)),
                    }, Ago(5, 15, 20)),
                    new AreaState(2, "Yard", ArmState.AllOn, 20, new List<PointState>
                    {
                        P(20, "Yard Gate", PointKind.OverheadDoor, PointStatus.Normal, Ago(7, 16, 0)),
                    }, Ago(7, 15, 20)),
                    new AreaState(3, "Office", ArmState.Disarmed, 16, new List<PointState>
                    {
                        P(30, "Office Front Door", PointKind.DoorContact, PointStatus.Normal, Ago(20, 19, 39)),
                    }, Ago(20, 19, 39)),
                },
                Outputs: new List<OutputState> { new OutputState(2, "Dock Strobe", false, Ago(30, 0, 0)) },
                Doors: new List<DoorState> { new DoorState(1, "Shipping Office", DoorMode.Locked, Ago(5, 16, 10)) });

            return WithReadiness(new SiteSnapshot(new List<PanelState> { headquarters, annex, distribution }, now, true));
        }
    }
}
