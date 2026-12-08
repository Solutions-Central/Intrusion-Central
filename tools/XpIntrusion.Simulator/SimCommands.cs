using System.Globalization;

namespace XpIntrusion.Simulator;

/// <summary>
/// The commands typed at the simulator's console or written in a scenario file, one a line. A panel can be
/// a number (from 1) or "*" for every panel. Lines starting with # are comments.
/// </summary>
public sealed class SimCommands
{
    public const string Help = """
        alarm <panel> [<area>] <point>   point opens in an armed area (arms the area first if needed)
        fault <panel> <point>            point opens (an alarm if its area is armed)
        restore <panel> <point>          point back to normal
        trouble <panel> <point> on|off   point trouble
        arm <panel> <area> [delay|instant|part]   as a keypad user would (user 1)
        disarm <panel> <area>
        card <panel> <door>              access granted at a door: it cycles
        keypad <panel> <address> off|on|tamper|ok   keypad stops answering / answers again / tamper
        ac <panel> fail|ok               mains power
        battery <panel> low|ok
        drop <panel>                     hang up the panel's connections (network drop)
        wait <seconds>                   scenario files: pause
        status <panel>                   how a panel stands
        stats                            counters
        panels                           ports and who is signed in
        quit
        """;

    private readonly SimFarm _farm;
    private readonly Func<string> _stats;

    public SimCommands(SimFarm farm, Func<string> stats)
    {
        _farm = farm ?? throw new ArgumentNullException(nameof(farm));
        _stats = stats ?? throw new ArgumentNullException(nameof(stats));
    }

    /// <summary>Runs one line. Returns what to show, and whether the line asked to quit.</summary>
    public async Task<(string Output, bool Quit)> RunAsync(string line, CancellationToken stop)
    {
        string[] w = line.Trim().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (w.Length == 0 || w[0].StartsWith('#')) return (string.Empty, false);
        string verb = w[0].ToLowerInvariant();

        try
        {
            switch (verb)
            {
                case "quit":
                case "exit":
                    return (string.Empty, true);
                case "help":
                case "?":
                    return (Help, false);
                case "stats":
                    return (_stats(), false);
                case "panels":
                    return (string.Join(Environment.NewLine, _farm.Panels.Select(p => $"panel {p.Index,4}  port {_farm.Ports[p.Index - 1]}  signed in {p.SignedInCount}")), false);
                case "wait":
                    await Task.Delay(TimeSpan.FromSeconds(double.Parse(w[1], CultureInfo.InvariantCulture)), stop).ConfigureAwait(false);
                    return (string.Empty, false);
            }

            if (w.Length < 2) return ("Which panel? Type help for the commands.", false);
            IReadOnlyList<SimPanel> panels = w[1] == "*" || w[1].Equals("all", StringComparison.OrdinalIgnoreCase)
                ? _farm.Panels
                : new[] { _farm.Panel(Number(w[1])) };
            int Arg(int i) => Number(w[i]);
            string Word(int i) => w.Length > i ? w[i].ToLowerInvariant() : string.Empty;

            var done = new List<string>();
            foreach (SimPanel panel in panels)
            {
                switch (verb)
                {
                    case "alarm":
                    {
                        int point = w.Length >= 4 ? Arg(3) : Arg(2);
                        if (w.Length >= 4 && panel.Layout.AreaOf(point) != Arg(2))
                        {
                            return ($"Point {point} is in area {panel.Layout.AreaOf(point)}, not {Arg(2)}.", false);
                        }

                        panel.Alarm(point);
                        break;
                    }

                    case "fault":
                        panel.Fault(Arg(2));
                        break;
                    case "restore":
                        panel.Restore(Arg(2));
                        break;
                    case "trouble":
                        panel.PointTrouble(Arg(2), Word(3) != "off");
                        break;
                    case "arm":
                    {
                        byte code = Word(3) switch
                        {
                            "instant" => SimPanel.AllOnInstant,
                            "part" => SimPanel.PartOnInstant,
                            _ => SimPanel.AllOnExit,
                        };
                        if (!panel.KeypadArm(Arg(2), code, 1)) done.Add($"panel {panel.Index}: area {Arg(2)} is not ready to arm");
                        break;
                    }

                    case "disarm":
                        panel.KeypadArm(Arg(2), SimPanel.Disarmed, 1);
                        break;
                    case "card":
                        panel.CardAtDoor(Arg(2), 1);
                        break;
                    case "keypad":
                        switch (Word(3))
                        {
                            case "off": panel.KeypadAnswering(Arg(2), false); break;
                            case "tamper": panel.KeypadTampered(Arg(2), true); break;
                            case "ok": panel.KeypadTampered(Arg(2), false); break;
                            default: panel.KeypadAnswering(Arg(2), true); break;
                        }

                        break;
                    case "ac":
                        panel.MainsFailed(Word(2) == "fail" || Word(2) == "off");
                        break;
                    case "battery":
                        panel.BatteryLow(Word(2) == "low");
                        break;
                    case "drop":
                        done.Add($"panel {panel.Index}: {_farm.Drop(panel)} connection(s) dropped");
                        break;
                    case "status":
                        done.Add(Status(panel));
                        break;
                    default:
                        return ($"Unknown command '{verb}'. Type help for the commands.", false);
                }
            }

            return (string.Join(Environment.NewLine, done), false);
        }
        catch (Exception ex) when (ex is FormatException or IndexOutOfRangeException or ArgumentOutOfRangeException or OverflowException)
        {
            return ($"Could not read '{line.Trim()}'. Type help for the commands.", false);
        }
    }

    /// <summary>Runs a scenario file line by line, waits included.</summary>
    public async Task RunFileAsync(string path, Action<string> show, CancellationToken stop)
    {
        foreach (string line in await File.ReadAllLinesAsync(path, stop).ConfigureAwait(false))
        {
            if (stop.IsCancellationRequested) return;
            (string output, bool quit) = await RunAsync(line, stop).ConfigureAwait(false);
            if (output.Length > 0) show(output);
            if (quit) return;
        }
    }

    private static string Status(SimPanel panel)
    {
        var lines = new List<string> { $"panel {panel.Index}: {panel.SignedInCount} signed in" };
        foreach (int area in panel.AreaNumbers)
        {
            List<int> points = panel.PointsIn(area).ToList();
            string open = string.Join(",", points.Where(panel.PointFaulted));
            string alarm = string.Join(",", points.Where(panel.PointInAlarm));
            lines.Add($"  area {area}: code 0x{panel.AreaCode(area):X2}  open [{open}]  alarm [{alarm}]");
        }

        return string.Join(Environment.NewLine, lines);
    }

    private static int Number(string text) => int.Parse(text, NumberStyles.Integer, CultureInfo.InvariantCulture);
}
