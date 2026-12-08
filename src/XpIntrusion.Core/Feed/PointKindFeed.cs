using System;
using System.Collections.Generic;
using System.Linq;
using XpIntrusion.Core.Model;

namespace XpIntrusion.Core.Feed
{
    /// <summary>
    /// A feed with each point's kind of device filled in. A panel does not say what is wired to a
    /// point, so what a panel's feed reports is always Other. Here the kind an administrator chose for
    /// the point is put in, and where none was chosen, a careful guess from the point's name.
    ///
    /// It adds nothing to the way to the panel: the choices are handed in as a list already read, and
    /// working them in is a walk through what is in memory. Where nothing changes, the very same
    /// objects are handed on.
    /// </summary>
    public sealed class PointKindFeed : ISiteFeed
    {
        private readonly object _gate = new object();
        private readonly ISiteFeed _inner;
        private readonly Func<Guid, IReadOnlyDictionary<int, PointKind>?> _chosen;
        private SiteSnapshot _from = SiteSnapshot.Empty;
        private SiteSnapshot _current = SiteSnapshot.Empty;

        // Each panel as it came in and as it went out. A panel that comes in as the same object as last time
        // goes out as the same object as last time, without its points being looked at again. Emptied when
        // the choices change.
        private Dictionary<Guid, KeyValuePair<PanelState, PanelState>> _done = new Dictionary<Guid, KeyValuePair<PanelState, PanelState>>();

        /// <param name="chosen">
        /// The kinds chosen for a panel's points, by point number, or null when none are. Asked for
        /// every snapshot, so it must answer from memory.
        /// </param>
        public PointKindFeed(ISiteFeed inner, Func<Guid, IReadOnlyDictionary<int, PointKind>?> chosen)
        {
            _inner = inner ?? throw new ArgumentNullException(nameof(inner));
            _chosen = chosen ?? throw new ArgumentNullException(nameof(chosen));
            _inner.Changed += OnInnerChanged;
            Take(_inner.Current, false);
        }

        public SiteSnapshot Current
        {
            get
            {
                lock (_gate) return _current;
            }
        }

        public event EventHandler<SiteSnapshot>? Changed;

        public void Start() => _inner.Start();

        /// <summary>The feed underneath is not this one's to stop: whoever made it stops it.</summary>
        public void Dispose()
        {
            _inner.Changed -= OnInnerChanged;
            Changed = null;
        }

        /// <summary>The choices have changed: work them in again and, if that changes anything, say so.</summary>
        public void Refresh()
        {
            lock (_gate) _done = new Dictionary<Guid, KeyValuePair<PanelState, PanelState>>();
            Take(_inner.Current, true);
        }

        /// <summary>
        /// <see cref="Apply"/>, panel by panel, skipping every panel that is the same object as last time.
        /// With hundreds of panels, a change on one is worked in for that one.
        /// </summary>
        private SiteSnapshot ApplyChanged(SiteSnapshot snapshot)
        {
            Dictionary<Guid, KeyValuePair<PanelState, PanelState>> done;
            lock (_gate) done = _done;

            bool any = false;
            var panels = new List<PanelState>(snapshot.Panels.Count);
            var next = new Dictionary<Guid, KeyValuePair<PanelState, PanelState>>(snapshot.Panels.Count);
            foreach (PanelState panel in snapshot.Panels)
            {
                PanelState made;
                if (done.TryGetValue(panel.Id, out KeyValuePair<PanelState, PanelState> was) && ReferenceEquals(was.Key, panel))
                {
                    made = was.Value;
                }
                else
                {
                    SiteSnapshot one = Apply(new SiteSnapshot(new[] { panel }, snapshot.TakenAt, snapshot.IsDemo), _chosen);
                    made = one.Panels[0];
                }

                next[panel.Id] = new KeyValuePair<PanelState, PanelState>(panel, made);
                panels.Add(made);
                any |= !ReferenceEquals(made, panel);
            }

            lock (_gate)
            {
                // Only kept if the choices were not changed meanwhile.
                if (ReferenceEquals(_done, done)) _done = next;
            }

            return any ? snapshot with { Panels = panels } : snapshot;
        }

        /// <summary>
        /// The kind a point is shown as: the one chosen, else the one it already has, else what its name says, else what its
        /// point profile says (<paramref name="motionProfiles"/>: its panel's, see <see cref="PointRecognition"/>).
        /// </summary>
        public static PointKind KindOf(PointState point, IReadOnlyDictionary<int, PointKind>? chosen, IReadOnlyCollection<int>? motionProfiles = null) =>
            PointRecognition.KindOf(point, chosen, motionProfiles, out _);

        /// <summary>The snapshot with every point's kind worked in. Panels, areas and points it changes nothing about are the same objects as before.</summary>
        public static SiteSnapshot Apply(SiteSnapshot snapshot, Func<Guid, IReadOnlyDictionary<int, PointKind>?> chosen)
        {
            if (snapshot is null) throw new ArgumentNullException(nameof(snapshot));
            if (chosen is null) throw new ArgumentNullException(nameof(chosen));

            bool any = false;
            var panels = new List<PanelState>(snapshot.Panels.Count);
            foreach (PanelState panel in snapshot.Panels)
            {
                IReadOnlyDictionary<int, PointKind>? kinds = chosen(panel.Id);
                IReadOnlyCollection<int> profiles = PointRecognition.MotionProfiles(panel, kinds);
                bool panelChanged = false;
                var areas = new List<AreaState>(panel.Areas.Count);
                foreach (AreaState area in panel.Areas)
                {
                    bool areaChanged = false;
                    var points = new List<PointState>(area.Points.Count);
                    foreach (PointState point in area.Points)
                    {
                        PointKind kind = KindOf(point, kinds, profiles);
                        if (kind == point.Kind)
                        {
                            points.Add(point);
                            continue;
                        }

                        points.Add(point with { Kind = kind });
                        areaChanged = true;
                    }

                    areas.Add(areaChanged ? area with { Points = points } : area);
                    panelChanged |= areaChanged;
                }

                panels.Add(panelChanged ? panel with { Areas = areas } : panel);
                any |= panelChanged;
            }

            return any ? snapshot with { Panels = panels } : snapshot;
        }

        private void OnInnerChanged(object? sender, SiteSnapshot snapshot) => Take(snapshot, false);

        private void Take(SiteSnapshot snapshot, bool onlyIfDifferent)
        {
            SiteSnapshot made;
            try
            {
                made = ApplyChanged(snapshot);
            }
            catch (Exception)
            {
                // Kinds are a nicety. Whatever goes wrong with them, the site itself is passed on as it came.
                made = snapshot;
            }

            // One at a time and in order: the feed underneath reports from its own thread, and the
            // choices are worked in again from another.
            lock (_gate)
            {
                bool same = ReferenceEquals(snapshot, _from) && SameKinds(made, _current);
                _from = snapshot;
                _current = made;
                if (onlyIfDifferent && same) return;
                Changed?.Invoke(this, made);
            }
        }

        private static bool SameKinds(SiteSnapshot a, SiteSnapshot b)
        {
            if (ReferenceEquals(a, b)) return true;
            return Kinds(a).SequenceEqual(Kinds(b));
        }

        private static IEnumerable<KeyValuePair<Guid, KeyValuePair<int, PointKind>>> Kinds(SiteSnapshot snapshot) =>
            from panel in snapshot.Panels
            from area in panel.Areas
            from point in area.Points
            select new KeyValuePair<Guid, KeyValuePair<int, PointKind>>(panel.Id, new KeyValuePair<int, PointKind>(point.Number, point.Kind));
    }
}
