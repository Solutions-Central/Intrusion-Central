using System.Globalization;
using System.Net;
using XpIntrusion.Simulator;

const string Usage = """
    XpIntrusion.Simulator: simulated Bosch B/G panels on the Mode 2 automation protocol (TLS 1.2).

      --panels N               how many panels (default 1)
      --base-port P            first panel's port; the rest follow one by one (default 17700)
      --bind ADDRESS           address to listen on (default 127.0.0.1; 0.0.0.0 for every address)
      --passcode TEXT          automation passcode, 6 to 24 characters (default simulator1)
      --areas N --points N --doors N --outputs N --keypads N --users N   what each panel has
      --max-connections N      automation connections a panel takes at once (default 1)
      --exit-delay SECONDS     (default 10)
      --changes-per-minute N   changes each panel makes a minute (default 0: none)
      --seed N                 the same seed makes the same changes (default 1)
      --reply-delay MS         added before every reply, as a real panel's time to answer (default 0)
      --handshake-delay MS     added before the TLS handshake (a real B9512G takes about 10000)
      --scenario FILE          run these commands once started (see help at the console)
      --stats-every SECONDS    print the counters this often (default 10; 0 never)
      --no-console             do not read commands from the console (runs until Ctrl+C)
      --run-for SECONDS        stop by itself after this long (for unattended load runs)
      --panel-list FILE        write the panels as "Name=address:port; ..." on one line, for the Panels box of one
                               XProtect Access integration (address: --list-address, default this PC's name)
      --list-address HOST      the address the Event Server should use to reach this PC
      --drive                  also run our driver against every panel, in this process, and report how
                               long until all are online and how long a change takes to show
    """;

var options = new SimFarmOptions();
SimLayout layout = options.Layout;
double changesPerMinute = 0;
int seed = 1;
string? scenario = null;
int statsEvery = 10;
bool console = true;
int runFor = 0;
string? panelList = null;
string listAddress = Environment.MachineName;
bool drive = false;

try
{
    for (int i = 0; i < args.Length; i++)
    {
        string Value() => i + 1 < args.Length ? args[++i] : throw new ArgumentException("A value is missing after " + args[i] + ".");
        int Int() => int.Parse(Value(), NumberStyles.Integer, CultureInfo.InvariantCulture);
        switch (args[i].ToLowerInvariant())
        {
            case "--panels": options.Panels = Int(); break;
            case "--base-port": options.BasePort = Int(); break;
            case "--bind": options.Bind = IPAddress.Parse(Value()); break;
            case "--passcode": layout.Passcode = Value(); break;
            case "--areas": layout.Areas = Int(); break;
            case "--points": layout.Points = Int(); break;
            case "--doors": layout.Doors = Int(); break;
            case "--outputs": layout.Outputs = Int(); break;
            case "--keypads": layout.Keypads = Int(); break;
            case "--users": layout.Users = Int(); break;
            case "--max-connections": layout.MaxAutomationConnections = Int(); break;
            case "--exit-delay": layout.ExitDelay = TimeSpan.FromSeconds(Int()); break;
            case "--changes-per-minute": changesPerMinute = double.Parse(Value(), CultureInfo.InvariantCulture); break;
            case "--seed": seed = Int(); break;
            case "--reply-delay": options.ReplyDelay = TimeSpan.FromMilliseconds(Int()); break;
            case "--handshake-delay": options.HandshakeDelay = TimeSpan.FromMilliseconds(Int()); break;
            case "--scenario": scenario = Path.GetFullPath(Value()); break;
            case "--stats-every": statsEvery = Int(); break;
            case "--no-console": console = false; break;
            case "--run-for": runFor = Int(); break;
            case "--panel-list": panelList = Path.GetFullPath(Value()); break;
            case "--list-address": listAddress = Value(); break;
            case "--drive": drive = true; break;
            case "-h":
            case "--help":
            case "/?":
                Console.WriteLine(Usage);
                return 0;
            default:
                throw new ArgumentException("Unknown option " + args[i] + ".");
        }
    }

    layout.Validate();
}
catch (Exception ex) when (ex is ArgumentException or FormatException or OverflowException)
{
    Console.Error.WriteLine(ex.Message);
    Console.Error.WriteLine(Usage);
    return 2;
}

using var stop = new CancellationTokenSource();
Console.CancelKeyPress += (s, e) =>
{
    e.Cancel = true;
    stop.Cancel();
};

using SimFarm farm = SimFarm.Start(options);
using var changes = new SimChanges(farm.Panels, changesPerMinute, seed);
changes.Start();

if (runFor > 0) stop.CancelAfter(TimeSpan.FromSeconds(runFor));
if (panelList != null)
{
    // One line, entries separated by "; ": the Panels box in the Management Client's wizard may be a single-line field.
    File.WriteAllText(panelList, string.Join("; ", farm.Panels.Select(p => $"Simulated Panel {p.Index:000}={listAddress}:{farm.Ports[p.Index - 1]}")));
    Console.WriteLine($"Panel list for the Access integration written to {panelList}.");
}

using SimDriver? driver = drive ? new SimDriver(farm, options.Bind.Equals(IPAddress.Any) ? "127.0.0.1" : options.Bind.ToString(), layout.Passcode) : null;
driver?.Start();

var meter = new SimMeter(farm, changes, driver);
var commands = new SimCommands(farm, meter.Line);

Console.WriteLine($"{farm.Panels.Count} simulated panel(s) on {options.Bind}, ports {farm.Ports[0]}..{farm.Ports[^1]}.");
Console.WriteLine($"Each: {layout.Areas} areas, {layout.Points} points, {layout.Doors} doors, {layout.Outputs} outputs, {layout.Keypads} keypads, {layout.Users} users; " +
    $"{layout.MaxAutomationConnections} automation connection(s) at once; {changesPerMinute} change(s) a minute.");
Console.WriteLine("Certificate SHA-256: " + farm.CertificateSha256);
Console.WriteLine("The passcode is the one given with --passcode (not shown). Type help for the commands, quit to stop.");

Task statsLoop = Task.Run(async () =>
{
    if (statsEvery <= 0) return;
    while (!stop.IsCancellationRequested)
    {
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(statsEvery), stop.Token);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        Console.WriteLine(meter.Line());
    }
});

if (scenario != null)
{
    _ = Task.Run(async () =>
    {
        try
        {
            await commands.RunFileAsync(scenario, Console.WriteLine, stop.Token);
            Console.WriteLine("Scenario finished.");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Console.Error.WriteLine("Scenario stopped: " + ex.Message);
        }
    });
}

if (console && !Console.IsInputRedirected)
{
    while (!stop.IsCancellationRequested)
    {
        string? line = await Task.Run(Console.ReadLine);
        if (line == null) break;
        (string output, bool quit) = await commands.RunAsync(line, stop.Token);
        if (output.Length > 0) Console.WriteLine(output);
        if (quit) break;
    }

    stop.Cancel();
}
else
{
    try
    {
        await Task.Delay(Timeout.Infinite, stop.Token);
    }
    catch (OperationCanceledException)
    {
    }
}

await statsLoop;
Console.WriteLine(meter.Line());
return 0;

/// <summary>Counters as one line, with rates since the line before.</summary>
internal sealed class SimMeter
{
    private readonly SimFarm _farm;
    private readonly SimChanges _changes;
    private readonly SimDriver? _driver;
    private readonly System.Diagnostics.Stopwatch _clock = System.Diagnostics.Stopwatch.StartNew();
    private readonly object _gate = new();
    private double _lastAt;
    private long _lastCommands, _lastPushes, _lastBytes;

    public SimMeter(SimFarm farm, SimChanges changes, SimDriver? driver)
    {
        _farm = farm;
        _changes = changes;
        _driver = driver;
    }

    public string Line()
    {
        lock (_gate)
        {
            SimStats s = _farm.Stats;
            double now = _clock.Elapsed.TotalSeconds, span = Math.Max(0.001, now - _lastAt);
            long commands = s.Commands, pushes = s.Pushes, bytes = s.BytesOut;
            string line = $"[{DateTime.Now:HH:mm:ss}] connections {s.OpenConnections}, signed in {s.SignedIn}/{_farm.Panels.Count}, " +
                $"commands {(commands - _lastCommands) / span:0.0}/s (total {commands}, refused {s.Naks}), pushes {(pushes - _lastPushes) / span:0.0}/s, " +
                $"out {(bytes - _lastBytes) / span / 1024:0.0} KB/s, handshakes {s.Handshakes} (failed {s.HandshakeFailures}), sign-ins turned away {s.RejectedSignIns}, changes made {_changes.Made}";
            _lastAt = now;
            _lastCommands = commands;
            _lastPushes = pushes;
            _lastBytes = bytes;
            return _driver == null ? line : line + Environment.NewLine + "  " + _driver.Line();
        }
    }
}
