namespace XpIntrusion.Core.Model
{
    /// <summary>The kinds of thing that show on XProtect's maps and in XProtect Access, each with its own picture.</summary>
    public enum MapItemKind
    {
        Panel,
        Area,
        Point,
        Door,
        Output,
        Device,
    }

    /// <summary>The picture something shows in, by how it stands. Only alarm is loud.</summary>
    public enum MapLook
    {
        Normal = 0,

        /// <summary>A point that is open, or a door that is unlocked: ordinary, but not at rest. Yellow.</summary>
        Open,

        /// <summary>An output that is on.</summary>
        Active,

        /// <summary>An area that is armed, or a door that is secured.</summary>
        Armed,
        Bypassed,
        Trouble,
        Alarm,
    }
}
