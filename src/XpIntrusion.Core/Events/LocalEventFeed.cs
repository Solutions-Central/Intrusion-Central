using System;
using System.Collections.Generic;
using System.Linq;
using XpIntrusion.Core.Feed;
using XpIntrusion.Core.Model;

namespace XpIntrusion.Core.Events
{
    /// <summary>
    /// History made on the spot from a site feed, for where there is no Event Server keeping one: the
    /// demo data and the preview tool. It starts with whatever it is given and adds what it sees happen.
    /// </summary>
    public sealed class LocalEventFeed : IEventFeed
    {
        private readonly ISiteFeed _feed;
        private readonly Func<DateTimeOffset> _clock;
        private readonly object _gate = new object();
        private readonly List<PanelEvent> _events = new List<PanelEvent>();
        private IReadOnlyList<PanelEvent> _shown;
        private SiteSnapshot _before = SiteSnapshot.Empty;
        private long _last;
        private bool _started;

        /// <summary>What operators asked for from the screens, so the events that answer it can say who asked. Without it no event names anyone.</summary>
        public ActionLedger? Ledger { get; set; }

        public LocalEventFeed(ISiteFeed feed, IReadOnlyList<PanelEvent>? earlier = null, Func<DateTimeOffset>? clock = null)
        {
            _feed = feed ?? throw new ArgumentNullException(nameof(feed));
            _clock = clock ?? (() => DateTimeOffset.Now);
            if (earlier != null)
            {
                foreach (PanelEvent e in earlier.OrderBy(e => e.At)) _events.Add(e with { Number = ++_last });
            }

            _shown = _events.ToArray();
        }

        public IReadOnlyList<PanelEvent> Events
        {
            get
            {
                lock (_gate) return _shown;
            }
        }

        public event EventHandler? Changed;

        public void Start()
        {
            lock (_gate)
            {
                if (_started) return;
                _started = true;
                _before = _feed.Current;
            }

            _feed.Changed += OnFeedChanged;
        }

        public void Dispose()
        {
            _feed.Changed -= OnFeedChanged;
            Changed = null;
        }

        private void OnFeedChanged(object? sender, SiteSnapshot snapshot)
        {
            lock (_gate)
            {
                IReadOnlyList<PanelEvent> events = EventDeriver.Between(_before, snapshot, _clock());
                _before = snapshot;
                if (events.Count == 0) return;
                foreach (PanelEvent e in events) _events.Add((Ledger?.Name(e) ?? e) with { Number = ++_last });
                _shown = _events.ToArray();
            }

            Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>A made-up history that agrees with what the demo site shows: each point's and area's state got there somehow.</summary>
    public static class DemoEvents
    {
        public static IReadOnlyList<PanelEvent> Build(SiteSnapshot site)
        {
            if (site is null) throw new ArgumentNullException(nameof(site));

            var events = new List<PanelEvent>();
            foreach (PanelState panel in site.Panels)
            {
                foreach (AreaState area in panel.Areas)
                {
                    if (area.LastChange != null)
                    {
                        PanelEventKind kind = area.ArmState == ArmState.AllOn ? PanelEventKind.AreaAllOn
                            : area.ArmState == ArmState.PartOn ? PanelEventKind.AreaPartOn
                            : PanelEventKind.AreaDisarmed;
                        events.Add(new PanelEvent(0, area.LastChange.Value, kind, panel.Id, panel.Name, area.Number, area.Name, 0, string.Empty));
                    }

                    foreach (PointState point in area.Points)
                    {
                        if (point.LastChange == null) continue;
                        DateTimeOffset at = point.LastChange.Value;
                        PanelEvent Make(PanelEventKind kind, DateTimeOffset when) =>
                            new PanelEvent(0, when, kind, panel.Id, panel.Name, area.Number, area.Name, point.Number, point.Name);

                        switch (point.Status)
                        {
                            case PointStatus.Alarm:
                                events.Add(Make(PanelEventKind.PointAlarm, at));
                                break;
                            case PointStatus.Faulted:
                                events.Add(Make(PanelEventKind.PointFaulted, at));
                                break;
                            case PointStatus.Trouble:
                                events.Add(Make(PanelEventKind.PointTrouble, at));
                                break;
                            case PointStatus.Bypassed:
                                events.Add(Make(PanelEventKind.PointBypassed, at));
                                break;
                            default:
                                // A quiet point last changed by closing again, a little after it opened.
                                events.Add(Make(PanelEventKind.PointFaulted, at.AddSeconds(-40)));
                                events.Add(Make(PanelEventKind.PointRestored, at));
                                break;
                        }
                    }
                }
            }

            return events.OrderBy(e => e.At).ToList();
        }
    }
}
