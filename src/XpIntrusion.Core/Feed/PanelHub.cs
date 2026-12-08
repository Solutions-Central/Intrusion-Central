using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using XpIntrusion.Core.Model;

namespace XpIntrusion.Core.Feed
{
    /// <summary>One panel as an administrator set it up, and how to start watching it.</summary>
    public sealed class PanelSource
    {
        /// <param name="connectionKey">
        /// Text that changes whenever the panel has to be connected to again (address, port, passcode).
        /// It is only compared, so put a hash of any secret in it, never the secret.
        /// </param>
        /// <param name="problem">Why the panel cannot be connected to at all, such as a missing address. Empty when it can.</param>
        /// <param name="create">Makes the feed that keeps this panel current. Not called while there is a problem.</param>
        public PanelSource(Guid id, string name, string connectionKey, string problem, Func<ISiteFeed> create)
        {
            Id = id;
            Name = name ?? string.Empty;
            ConnectionKey = connectionKey ?? string.Empty;
            Problem = problem ?? string.Empty;
            Create = create ?? throw new ArgumentNullException(nameof(create));
        }

        public Guid Id { get; }

        public string Name { get; }

        public string ConnectionKey { get; }

        public string Problem { get; }

        public Func<ISiteFeed> Create { get; }
    }

    /// <summary>
    /// Every configured panel behind one feed. It runs one feed per panel, puts their panels in one
    /// snapshot in the order they were configured, and sends each action to the panel it is for.
    /// When the configuration changes, only panels whose connection details changed are connected to
    /// again: a rename or an unrelated edit does not drop a working connection.
    /// </summary>
    public sealed class PanelHub : ISiteFeed, IPanelCommands
    {
        private readonly object _gate = new object();
        private readonly Func<DateTimeOffset> _clock;
        private List<Entry> _entries = new List<Entry>();
        private bool _disposed;

        public PanelHub(Func<DateTimeOffset>? clock = null)
        {
            _clock = clock ?? (() => DateTimeOffset.Now);
        }

        public SiteSnapshot Current { get; private set; } = SiteSnapshot.Empty;

        /// <summary>Raised in order, one snapshot at a time. Handlers must be quick and must not call back into the hub.</summary>
        public event EventHandler<SiteSnapshot>? Changed;

        /// <summary>Nothing to do: panels start when they are configured.</summary>
        public void Start()
        {
        }

        /// <summary>Sets which panels exist. Safe to call again whenever the configuration changes.</summary>
        public void Configure(IReadOnlyList<PanelSource> sources)
        {
            if (sources is null) throw new ArgumentNullException(nameof(sources));

            var retired = new List<Entry>();
            var added = new List<Entry>();
            lock (_gate)
            {
                if (_disposed) return;

                var next = new List<Entry>();
                foreach (PanelSource source in sources)
                {
                    if (next.Any(e => e.Source.Id == source.Id)) continue;

                    Entry? existing = _entries.FirstOrDefault(e => e.Source.Id == source.Id);
                    if (existing != null && existing.Source.ConnectionKey == source.ConnectionKey && existing.Source.Problem == source.Problem)
                    {
                        // Same connection: keep it, and take the new name.
                        existing.Source = source;
                        next.Add(existing);
                    }
                    else
                    {
                        var entry = new Entry(source);
                        next.Add(entry);
                        added.Add(entry);
                    }
                }

                retired.AddRange(_entries.Where(e => !next.Contains(e)));
                foreach (Entry entry in retired) entry.Detach();
                _entries = next;
            }

            // Let go of the old connections before making new ones: a panel has few automation connections,
            // and one that was replaced must be free before it is connected to again.
            foreach (Entry entry in retired) entry.Feed?.Dispose();

            foreach (Entry entry in added)
            {
                if (entry.Source.Problem.Length > 0) continue;

                ISiteFeed feed = entry.Source.Create();
                EventHandler<SiteSnapshot> handler = (s, e) => Publish();
                bool start;
                lock (_gate)
                {
                    // Configured again, or shut down, while this feed was being made.
                    start = !_disposed && _entries.Contains(entry);
                    if (start) entry.Attach(feed, handler);
                }

                if (start) feed.Start();
                else feed.Dispose();
            }

            Publish();
        }

        public Task<PanelReply> SendAsync(PanelRequest request, CancellationToken cancellationToken)
        {
            if (request is null) throw new ArgumentNullException(nameof(request));

            ISiteFeed? feed;
            lock (_gate)
            {
                feed = _entries.FirstOrDefault(e => e.Source.Id == request.PanelId)?.Feed;
            }

            if (feed is IPanelCommands commands) return commands.SendAsync(request, cancellationToken);
            return Task.FromResult(PanelReply.Failed(feed == null ? "The panel is not connected." : "This panel cannot be controlled from here."));
        }

        /// <summary>The panel's programming, when its feed can read and write it. Null for a panel not connected or not configured.</summary>
        public Programming.IPanelProgramming? ProgrammingOf(Guid panelId)
        {
            lock (_gate)
            {
                return _entries.FirstOrDefault(e => e.Source.Id == panelId)?.Feed as Programming.IPanelProgramming;
            }
        }

        public void Dispose()
        {
            List<Entry> entries;
            lock (_gate)
            {
                if (_disposed) return;
                _disposed = true;
                entries = _entries;
                _entries = new List<Entry>();
                foreach (Entry entry in entries) entry.Detach();
                Changed = null;
            }

            // Each feed signs out of its panel as it stops. Do them side by side so many panels do not add up.
            Task.WaitAll(entries.Where(e => e.Feed != null).Select(e => Task.Run(() => e.Feed!.Dispose())).ToArray(), TimeSpan.FromSeconds(10));
        }

        private void Publish()
        {
            lock (_gate)
            {
                if (_disposed) return;

                var panels = new List<PanelState>();
                foreach (Entry entry in _entries)
                {
                    panels.Add(entry.Compose());
                }

                Current = new SiteSnapshot(panels, _clock(), false);

                // Raised while holding the lock, so two panels changing at once cannot deliver their snapshots out of order.
                Changed?.Invoke(this, Current);
            }
        }

        private sealed class Entry
        {
            private EventHandler<SiteSnapshot>? _handler;

            public Entry(PanelSource source)
            {
                Source = source;
            }

            public PanelSource Source { get; set; }

            public ISiteFeed? Feed { get; private set; }

            // What this panel was last shown as, and what it was made from. A panel that has not changed is
            // handed on as the very same object, so everything downstream can skip it without looking.
            private object? _madeFrom;
            private string _madeAs = string.Empty;
            private PanelState? _made;

            public PanelState Compose()
            {
                PanelSource source = Source;
                PanelState? reported = Feed?.Current.Panels.FirstOrDefault();
                object from = source.Problem.Length > 0 ? "problem" : (object?)reported ?? "connecting";
                string madeAs = source.Id.ToString("N") + "|" + source.Name + "|" + source.Problem;
                if (_made != null && ReferenceEquals(from, _madeFrom) && madeAs == _madeAs) return _made;

                PanelState made;
                if (source.Problem.Length > 0)
                {
                    made = new PanelState(source.Id, source.Name, PanelModel.Unknown, ConnectionState.Offline, Array.Empty<AreaState>(), source.Problem);
                }
                else if (reported == null)
                {
                    // Its feed is starting, or has not reported yet.
                    made = new PanelState(source.Id, source.Name, PanelModel.Unknown, ConnectionState.Connecting, Array.Empty<AreaState>());
                }
                else
                {
                    made = reported.Id == source.Id && reported.Name == source.Name ? reported : reported with { Id = source.Id, Name = source.Name };
                }

                _madeFrom = from;
                _madeAs = madeAs;
                _made = made;
                return made;
            }

            public void Attach(ISiteFeed feed, EventHandler<SiteSnapshot> handler)
            {
                Feed = feed;
                _handler = handler;
                feed.Changed += handler;
            }

            public void Detach()
            {
                if (Feed != null && _handler != null) Feed.Changed -= _handler;
                _handler = null;
            }
        }
    }
}
