namespace XpIntrusion.Simulator;

/// <summary>What one simulated panel has. Names are made up from the numbers, so every run is the same.</summary>
public sealed class SimLayout
{
    public int Areas { get; set; } = 4;

    /// <summary>Points in the whole panel, spread over the areas in turn.</summary>
    public int Points { get; set; } = 30;

    public int Doors { get; set; } = 1;

    public int Outputs { get; set; } = 2;

    public int Keypads { get; set; } = 2;

    /// <summary>Panel users besides user 0, the installer.</summary>
    public int Users { get; set; } = 10;

    public string Passcode { get; set; } = "simulator1";

    /// <summary>How many automation connections the panel takes at once. Real panels allow few.</summary>
    public int MaxAutomationConnections { get; set; } = 1;

    /// <summary>How long an exit delay runs before an area armed with one is fully armed.</summary>
    public TimeSpan ExitDelay { get; set; } = TimeSpan.FromSeconds(10);

    /// <summary>How long a cycled door stays unlocked.</summary>
    public TimeSpan DoorCycleTime { get; set; } = TimeSpan.FromSeconds(3);

    // Words that make the plugin's device-type guess pick something (window, door, motion...), so icons can be tested.
    private static readonly string[] PointWords =
    {
        "Front Door", "Kitchen Window", "Hall Motion", "Back Door", "Bedroom Window", "Garage Door", "Office Motion",
        "Glass Break", "Basement Window", "Smoke Detector", "Water Leak", "Panic Button", "Living Room Window", "Side Door",
    };

    public static string AreaName(int area) => "Area Name " + area;

    public static string PointName(int point) => PointWords[(point - 1) % PointWords.Length] + " " + point;

    public static string DoorName(int door) => "Door Name " + door;

    public static string OutputName(int output) => "Output Name " + output;

    public static string UserName(int user) => user == 0 ? "Installer" : "User Name " + user;

    /// <summary>Throws when the layout is outside what a B9512G can hold or our driver can send.</summary>
    public void Validate()
    {
        static void Check(bool ok, string what)
        {
            if (!ok) throw new ArgumentException(what);
        }

        Check(Areas is >= 1 and <= 32, "Areas must be 1 to 32.");
        Check(Points >= Areas && Points + Doors <= 599, "Points must be at least one an area, and points plus doors at most 599.");
        Check(Doors is >= 0 and <= 32, "Doors must be 0 to 32.");
        Check(Outputs is >= 0 and <= 599, "Outputs must be 0 to 599.");
        Check(Keypads is >= 0 and <= 32, "Keypads must be 0 to 32.");
        Check(Users is >= 0 and <= 1999, "Users must be 0 to 1999.");
        Check(MaxAutomationConnections >= 1, "At least one automation connection is needed.");
        int length = System.Text.Encoding.UTF8.GetByteCount(Passcode ?? string.Empty);
        Check(length is >= 6 and <= 24, "The passcode must be 6 to 24 characters.");
    }

    /// <summary>The area a point is in: points go round the areas in turn.</summary>
    public int AreaOf(int point) => (point - 1) % Math.Max(1, Areas) + 1;
}
