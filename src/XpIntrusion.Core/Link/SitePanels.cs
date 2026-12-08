using System;
using System.Collections.Generic;
using System.Linq;
using XpIntrusion.Core.Model;

namespace XpIntrusion.Core.Link
{
    /// <summary>
    /// What changed on the site between two versions: the panels that changed or were added, the ones
    /// that went, and the order when it changed. With hundreds of panels, a door opening on one of them
    /// sends that one panel to the clients, not all of them (about 1 KB instead of 200 KB or more).
    /// </summary>
    public sealed class SitePanelsMessage
    {
        /// <param name="baseVersion">The version this applies to. A client holding any other asks for the whole site.</param>
        /// <param name="order">Every panel's id in the order they are listed, when the order or the set changed; null when it did not.</param>
        public SitePanelsMessage(long baseVersion, long version, DateTimeOffset at, bool isDemo, SiteNotice? notice,
            IReadOnlyList<PanelState> panels, IReadOnlyList<Guid> removed, IReadOnlyList<Guid>? order)
        {
            Base = baseVersion;
            Version = version;
            At = at;
            IsDemo = isDemo;
            Notice = notice;
            Panels = panels ?? throw new ArgumentNullException(nameof(panels));
            Removed = removed ?? throw new ArgumentNullException(nameof(removed));
            Order = order;
        }

        public long Base { get; }

        public long Version { get; }

        public DateTimeOffset At { get; }

        public bool IsDemo { get; }

        public SiteNotice? Notice { get; }

        /// <summary>Panels that changed or were added, whole.</summary>
        public IReadOnlyList<PanelState> Panels { get; }

        public IReadOnlyList<Guid> Removed { get; }

        public IReadOnlyList<Guid>? Order { get; }

        /// <summary>When the server sent it, by the server's clock. Null from a server that does not say.</summary>
        public DateTimeOffset? SentAt { get; init; }

        /// <summary>
        /// The site a client holds with this change made. Panels it does not touch are the very same
        /// objects as before, so whatever a screen keeps per panel stays valid for them.
        /// </summary>
        public SiteSnapshot ApplyTo(SiteSnapshot held)
        {
            if (held is null) throw new ArgumentNullException(nameof(held));

            var byId = new Dictionary<Guid, PanelState>(held.Panels.Count + Panels.Count);
            foreach (PanelState panel in held.Panels) byId[panel.Id] = panel;
            foreach (Guid id in Removed) byId.Remove(id);
            foreach (PanelState panel in Panels) byId[panel.Id] = panel;

            List<PanelState> list;
            if (Order != null)
            {
                list = new List<PanelState>(Order.Count);
                foreach (Guid id in Order)
                {
                    if (byId.TryGetValue(id, out PanelState? panel)) list.Add(panel);
                }
            }
            else
            {
                // The order is the one held; a panel the client did not have yet goes at the end.
                list = new List<PanelState>(byId.Count);
                var placed = new HashSet<Guid>();
                foreach (PanelState panel in held.Panels)
                {
                    if (byId.TryGetValue(panel.Id, out PanelState? now) && placed.Add(panel.Id)) list.Add(now);
                }

                foreach (PanelState panel in Panels)
                {
                    if (placed.Add(panel.Id)) list.Add(panel);
                }
            }

            return new SiteSnapshot(list, At, IsDemo, Notice);
        }
    }

    /// <summary>
    /// The server's record of what it last sent, panel by panel, for telling cheaply what changed since.
    /// A panel whose state is the very same object as last time is taken as unchanged without looking;
    /// only a panel that is a new object is written out and compared. Not thread-safe: the caller locks.
    /// </summary>
    public sealed class SiteChangeTracker
    {
        private readonly Dictionary<Guid, Known> _known = new Dictionary<Guid, Known>();
        private List<Guid> _order = new List<Guid>();
        private string _notice = string.Empty;
        private bool _demo;
        private bool _any;

        private sealed class Known
        {
            public Known(PanelState state, string text)
            {
                State = state;
                Text = text;
            }

            public PanelState State { get; set; }

            public string Text { get; set; }
        }

        /// <summary>What changed in <paramref name="site"/> since the last call, and makes it the new last.</summary>
        public SiteChange Take(SiteSnapshot site)
        {
            if (site is null) throw new ArgumentNullException(nameof(site));

            var changed = new List<PanelState>();
            var seen = new HashSet<Guid>();
            foreach (PanelState panel in site.Panels)
            {
                if (!seen.Add(panel.Id)) continue;
                if (_known.TryGetValue(panel.Id, out Known? known))
                {
                    if (ReferenceEquals(known.State, panel)) continue;

                    // A new object, but perhaps the same content: a panel is read again every half minute.
                    string text = LinkJson.PanelContent(panel);
                    known.State = panel;
                    if (text == known.Text) continue;
                    known.Text = text;
                    changed.Add(panel);
                }
                else
                {
                    _known[panel.Id] = new Known(panel, LinkJson.PanelContent(panel));
                    changed.Add(panel);
                }
            }

            List<Guid> removed = _known.Keys.Where(id => !seen.Contains(id)).ToList();
            foreach (Guid id in removed) _known.Remove(id);

            List<Guid> order = site.Panels.Select(p => p.Id).Distinct().ToList();
            bool orderChanged = !order.SequenceEqual(_order);
            _order = order;

            string notice = site.Notice == null ? string.Empty : site.Notice.Title + "\n" + site.Notice.Detail;
            bool siteChanged = !_any || notice != _notice || site.IsDemo != _demo;
            _notice = notice;
            _demo = site.IsDemo;
            _any = true;

            return new SiteChange(changed, removed, orderChanged ? order : null, siteChanged || orderChanged || changed.Count > 0 || removed.Count > 0);
        }
    }

    /// <param name="Order">Every panel in order, when the order or the set of panels changed; otherwise null.</param>
    /// <param name="Any">False when nothing a client would see changed.</param>
    public sealed record SiteChange(IReadOnlyList<PanelState> Changed, IReadOnlyList<Guid> Removed, IReadOnlyList<Guid>? Order, bool Any);
}
