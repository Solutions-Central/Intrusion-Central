namespace XpIntrusion.Simulator;

/// <summary>
/// Makes things happen on the panels at a steady rate, the way a busy site would: mostly points opening
/// and closing again, now and then someone arming or disarming at a keypad, an alarm while armed, a card
/// at a door, a keypad that stops answering for a while, mains power or the battery failing and coming back.
/// The same seed gives the same choices in the same order.
/// </summary>
public sealed class SimChanges : IDisposable
{
    private readonly IReadOnlyList<SimPanel> _panels;
    private readonly double _perPanelPerMinute;
    private readonly Random _random;
    private readonly object _gate = new();
    private readonly CancellationTokenSource _stop = new();
    private Task? _loop;
    private long _made;

    /// <param name="perPanelPerMinute">How many changes each panel makes a minute, on average. The farm as a whole makes that many times the number of panels.</param>
    public SimChanges(IReadOnlyList<SimPanel> panels, double perPanelPerMinute, int seed)
    {
        _panels = panels ?? throw new ArgumentNullException(nameof(panels));
        _perPanelPerMinute = perPanelPerMinute;
        _random = new Random(seed);
    }

    /// <summary>Changes made so far.</summary>
    public long Made => Interlocked.Read(ref _made);

    public void Start()
    {
        if (_perPanelPerMinute <= 0 || _loop != null) return;
        _loop = Task.Run(() => RunAsync(_stop.Token));
    }

    public void Dispose()
    {
        _stop.Cancel();
        try
        {
            _loop?.Wait(TimeSpan.FromSeconds(2));
        }
        catch (AggregateException)
        {
        }
    }

    private async Task RunAsync(CancellationToken stop)
    {
        double perSecond = _perPanelPerMinute * _panels.Count / 60.0;
        var clock = System.Diagnostics.Stopwatch.StartNew();
        long done = 0;
        while (!stop.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(50, stop).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }

            // Catch up with where the rate says we should be, so a slow tick does not lower the rate.
            long due = (long)(clock.Elapsed.TotalSeconds * perSecond);
            while (done < due && !stop.IsCancellationRequested)
            {
                done++;
                try
                {
                    One();
                }
                catch (Exception ex)
                {
                    Console.Error.WriteLine("Change failed: " + ex.Message);
                }
            }
        }
    }

    /// <summary>Makes one change on a panel picked at random.</summary>
    public void One()
    {
        SimPanel panel;
        int roll;
        lock (_gate)
        {
            panel = _panels[_random.Next(_panels.Count)];
            roll = _random.Next(100);
        }

        Interlocked.Increment(ref _made);
        SimLayout layout = panel.Layout;

        if (roll < 70 || (roll < 74 && !AlarmWhileArmed(panel)))
        {
            // A point opens and closes again a few seconds later.
            int point = Pick(panel.PointNumbers);
            if (point == 0) return;
            panel.Fault(point);
            Later(Next(2000, 8000), () => panel.Restore(point));
            return;
        }

        if (roll < 74) return;

        if (roll < 82)
        {
            // Someone at a keypad arms an area that is disarmed, or disarms one that is armed.
            int area = Pick(panel.AreaNumbers);
            if (area == 0) return;
            int user = Next(1, Math.Max(1, layout.Users) + 1);
            panel.KeypadArm(area, panel.IsArmed(area) ? SimPanel.Disarmed : SimPanel.AllOnExit, user);
            return;
        }

        if (roll < 90)
        {
            if (layout.Doors > 0) panel.CardAtDoor(Next(1, layout.Doors + 1), Next(1, Math.Max(1, layout.Users) + 1));
            return;
        }

        if (roll < 94)
        {
            if (layout.Keypads == 0) return;
            int keypad = Next(1, layout.Keypads + 1);
            panel.KeypadAnswering(keypad, false);
            Later(Next(30_000, 90_000), () => panel.KeypadAnswering(keypad, true));
            return;
        }

        if (roll < 97)
        {
            panel.MainsFailed(true);
            Later(Next(20_000, 60_000), () => panel.MainsFailed(false));
            return;
        }

        panel.BatteryLow(true);
        Later(Next(20_000, 60_000), () => panel.BatteryLow(false));
    }

    /// <summary>A point opens in an armed area: an alarm. False when no area is armed.</summary>
    private bool AlarmWhileArmed(SimPanel panel)
    {
        List<int> armed = panel.AreaNumbers.Where(a => panel.AreaCode(a) is SimPanel.AllOn or SimPanel.AllOnInstant).ToList();
        if (armed.Count == 0) return false;
        int area = armed[Next(0, armed.Count)];
        int point = Pick(panel.PointsIn(area));
        if (point == 0) return false;
        panel.Fault(point);
        Later(Next(3000, 10_000), () => panel.Restore(point));
        return true;
    }

    private int Pick(IReadOnlyList<int> numbers) => numbers.Count == 0 ? 0 : numbers[Next(0, numbers.Count)];

    private int Next(int from, int to)
    {
        lock (_gate) return _random.Next(from, to);
    }

    private void Later(int milliseconds, Action action)
    {
        _ = Task.Delay(milliseconds, _stop.Token).ContinueWith(t =>
        {
            if (!t.IsCanceled) action();
        }, TaskScheduler.Default);
    }
}
