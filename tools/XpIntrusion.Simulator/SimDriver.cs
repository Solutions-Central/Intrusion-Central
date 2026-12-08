using System.Diagnostics;
using XpIntrusion.Core.Model;
using XpIntrusion.Drivers.Bosch;

namespace XpIntrusion.Simulator;

/// <summary>
/// Our own driver (one BoschSiteFeed a panel, as the Event Server runs them) pointed at the farm, in this
/// process, to measure it at scale without XProtect: how long until every panel is online, and how long a
/// change on a panel takes to show in the driver's snapshot. It is the driver side only; the Event Server's
/// own work on top (events, maps, the Smart Client) is not in these numbers.
/// </summary>
public sealed class SimDriver : IDisposable
{
    private readonly SimFarm _farm;
    private readonly List<BoschSiteFeed> _feeds = new();
    private readonly Stopwatch _sinceStart = Stopwatch.StartNew();
    private readonly List<double> _latencies = new();
    private readonly object _gate = new();
    private readonly CancellationTokenSource _stop = new();
    private double? _allOnlineAfter;

    public SimDriver(SimFarm farm, string host, string passcode)
    {
        _farm = farm;
        for (int i = 0; i < farm.Panels.Count; i++)
        {
            var feed = new BoschSiteFeed(
                new BoschPanelSettings { Host = host, Port = farm.Ports[i], Name = "Simulated " + (i + 1), PinnedCertificateSha256 = farm.CertificateSha256 },
                () => passcode);
            _feeds.Add(feed);
        }
    }

    public void Start()
    {
        foreach (BoschSiteFeed feed in _feeds) feed.Start();
        _ = Task.Run(() => WatchAsync(_stop.Token));
        _ = Task.Run(() => ProbeAsync(_stop.Token));
    }

    /// <summary>Notes the moment every panel is first online.</summary>
    private async Task WatchAsync(CancellationToken stop)
    {
        try
        {
            while (Online < _feeds.Count) await Task.Delay(100, stop).ConfigureAwait(false);
            lock (_gate) _allOnlineAfter ??= _sinceStart.Elapsed.TotalSeconds;
        }
        catch (OperationCanceledException)
        {
        }
    }

    public int Online => _feeds.Count(f => f.Current.Panels.FirstOrDefault()?.Connection == ConnectionState.Online);

    public string Line()
    {
        lock (_gate)
        {
            int online = Online;
            string all = _allOnlineAfter is double s ? $"all online after {s:0.0} s, online now {online}/{_feeds.Count}" : $"{online}/{_feeds.Count} online after {_sinceStart.Elapsed.TotalSeconds:0} s";
            string latency = _latencies.Count == 0 ? "no change measured yet" : $"change to snapshot p50 {Percentile(0.5):0} ms, p95 {Percentile(0.95):0} ms, max {_latencies.Max():0} ms over {_latencies.Count}";
            string offline = string.Join(", ", _feeds.Where(f => f.Current.Panels.FirstOrDefault()?.Connection != ConnectionState.Online && f.LastError.Length > 0)
                .Select(f => f.LastError).Distinct().Take(2));
            return $"driver: {all}; {latency}" + (offline.Length > 0 ? "; last error: " + offline : string.Empty);
        }
    }

    public void Dispose()
    {
        _stop.Cancel();

        // Each feed signs out as it stops; in parallel, so hundreds do not take minutes.
        Parallel.ForEach(_feeds, feed => feed.Dispose());
    }

    /// <summary>Every couple of seconds, opens a point on a panel picked in turn and times how long until the driver shows it; then closes it again.</summary>
    private async Task ProbeAsync(CancellationToken stop)
    {
        int turn = 0;
        while (!stop.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(2000, stop).ConfigureAwait(false);
                int index = turn++ % _feeds.Count;
                BoschSiteFeed feed = _feeds[index];
                PanelState? state = feed.Current.Panels.FirstOrDefault();
                if (state?.Connection != ConnectionState.Online) continue;

                SimPanel panel = _farm.Panels[index];
                int point = panel.PointNumbers.FirstOrDefault(p => !panel.PointFaulted(p));
                if (point == 0) continue;

                var clock = Stopwatch.StartNew();
                panel.Fault(point);
                while (clock.Elapsed < TimeSpan.FromSeconds(30) && !stop.IsCancellationRequested)
                {
                    PointState? seen = feed.Current.Panels.FirstOrDefault()?.Areas.SelectMany(a => a.Points).FirstOrDefault(p => p.Number == point);
                    if (seen != null && seen.Status != PointStatus.Normal) break;
                    await Task.Delay(5, stop).ConfigureAwait(false);
                }

                lock (_gate) _latencies.Add(clock.Elapsed.TotalMilliseconds);
                panel.Restore(point);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    private double Percentile(double p)
    {
        List<double> sorted = _latencies.OrderBy(x => x).ToList();
        return sorted[Math.Min(sorted.Count - 1, (int)Math.Ceiling(p * sorted.Count) - 1)];
    }
}
