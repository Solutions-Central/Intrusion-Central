using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace XpIntrusion.Core.Programming
{
    /// <summary>The kinds of device a point plan is made from.</summary>
    public enum PlanDevice
    {
        Door,
        Window,
        Motion,
        GlassBreak,
        Fire,
        Other,
    }

    /// <summary>
    /// Where a panel model's inputs are: its on-board inputs and the points each input module address covers.
    /// This is data, not knowledge: the layout given for a model must be confirmed against the manufacturer's
    /// installation documents before a plan is wired. <see cref="IsPlaceholder"/> says when it has not been.
    /// </summary>
    /// <param name="FirstModulePoint">The first point of module address 1.</param>
    /// <param name="ModuleStride">How far apart the first points of consecutive module addresses are.</param>
    /// <param name="LastPoint">The highest point number of the model.</param>
    public sealed record ModuleLayout(
        string Model,
        int FirstOnboardPoint,
        int OnboardInputs,
        int InputsPerModule,
        int FirstModulePoint,
        int ModuleStride,
        int MaxModules,
        int LastPoint,
        bool IsPlaceholder,
        string Note)
    {
        /// <summary>
        /// PLACEHOLDER layout for a B9512G-class panel, used until the real one is taken from the installation
        /// documents: 8 on-board inputs from point 1, 8-input modules whose address n starts at 11 + 8(n−1).
        /// </summary>
        public static ModuleLayout PlaceholderB9512G { get; } = new ModuleLayout(
            "B9512G", FirstOnboardPoint: 1, OnboardInputs: 8, InputsPerModule: 8, FirstModulePoint: 11, ModuleStride: 8, MaxModules: 59, LastPoint: 599,
            IsPlaceholder: true,
            Note: "Placeholder layout: confirm the on-board inputs and each module address's points in the panel's installation documents before wiring.");

        /// <summary>The first point of a module address (1 and up).</summary>
        public int FirstPointOf(int address) => FirstModulePoint + (address - 1) * ModuleStride;

        /// <summary>The most module addresses whose points all fit within the model.</summary>
        public int UsableModules => Math.Max(0, Math.Min(MaxModules, (LastPoint - FirstModulePoint - InputsPerModule + 1) / Math.Max(1, ModuleStride) + 1));
    }

    /// <summary>What goes into one area.</summary>
    public sealed record PlanArea(int Number, string Name, IReadOnlyDictionary<PlanDevice, int> Devices)
    {
        public int Total => Devices.Values.Sum();

        public int Count(PlanDevice device) => Devices.TryGetValue(device, out int n) ? n : 0;
    }

    /// <summary>How a plan is laid out.</summary>
    /// <param name="SparePerModule">Inputs left free at the end of each module, for growth.</param>
    /// <param name="OneAreaPerModule">Each area starts on a block (on-board or a module) of its own.</param>
    /// <param name="DoorsFirst">Doors take the first inputs of each area's block.</param>
    /// <param name="FireLast">Fire and 24-hour devices take the last inputs of each area's block.</param>
    /// <param name="InstalledModules">Module addresses already in place (1 to n).</param>
    public sealed record PlanOptions(int SparePerModule = 2, bool OneAreaPerModule = true, bool DoorsFirst = true, bool FireLast = true, int InstalledModules = 0);

    /// <summary>One planned point.</summary>
    /// <param name="Module">The module address, or 0 for an on-board input.</param>
    /// <param name="Input">The input on that module or on the panel, from 1.</param>
    public sealed record PlannedPoint(int Point, int Area, PlanDevice Device, int Module, int Input, string Profile, string Name)
    {
        public string Wiring => Module == 0 ? "On-board " + Input : "Module " + Module + " · input " + Input;
    }

    /// <summary>A run of planned points on one block for one area: one line of the plan.</summary>
    public sealed record PlanLine(int FirstPoint, int LastPoint, int Area, string AreaName, int Module, int FirstInput, int LastInput, string Devices, string Profiles, string Why, bool NeedsNewModule)
    {
        public string Points => FirstPoint == LastPoint ? FirstPoint.ToString(CultureInfo.InvariantCulture) : FirstPoint + "–" + LastPoint;

        public string Wiring => (Module == 0 ? "On-board " : "Module " + Module + " · ") + (FirstInput == LastInput ? FirstInput.ToString(CultureInfo.InvariantCulture) : FirstInput + "–" + LastInput);
    }

    /// <summary>The whole plan: lines, every point, the hardware it needs, and anything that does not fit.</summary>
    public sealed record PointPlan(
        IReadOnlyList<PlanLine> Lines,
        IReadOnlyList<PlannedPoint> Points,
        int OnboardUsed,
        int OnboardInputs,
        int ModulesNeeded,
        IReadOnlyList<int> NewModuleAddresses,
        int PointsLeft,
        IReadOnlyList<string> Problems,
        ModuleLayout Layout);

    /// <summary>
    /// Suggests point numbers for the devices going into each area: which inputs they are wired to, which
    /// profile each kind usually takes, and which input modules are needed. Pure: the same input gives the same
    /// plan. Profiles are words ("Entry Delay"), not panel profile numbers: the installer maps them at the panel.
    /// </summary>
    public static class PointPlanner
    {
        public static string ProfileFor(PlanDevice device, bool firstDoorOfArea) => device switch
        {
            PlanDevice.Door => firstDoorOfArea ? "Entry Delay" : "Perimeter Instant",
            PlanDevice.Window => "Perimeter Instant",
            PlanDevice.GlassBreak => "Perimeter Instant",
            PlanDevice.Motion => "Interior Follower",
            PlanDevice.Fire => "Fire",
            _ => "24-Hour",
        };

        public static string Word(PlanDevice device, int count) => device switch
        {
            PlanDevice.Door => count == 1 ? "door" : "doors",
            PlanDevice.Window => count == 1 ? "window" : "windows",
            PlanDevice.Motion => "motion",
            PlanDevice.GlassBreak => "glass break",
            PlanDevice.Fire => count == 1 ? "smoke/heat" : "smoke/heat",
            _ => "other",
        };

        public static string Title(PlanDevice device) => device switch
        {
            PlanDevice.Door => "Door",
            PlanDevice.Window => "Window",
            PlanDevice.Motion => "Motion",
            PlanDevice.GlassBreak => "Glass Break",
            PlanDevice.Fire => "Smoke",
            _ => "Point",
        };

        /// <summary>The order an area's devices are wired in.</summary>
        public static IReadOnlyList<PlanDevice> Order(PlanOptions options)
        {
            var order = new List<PlanDevice> { PlanDevice.Door, PlanDevice.Window, PlanDevice.GlassBreak, PlanDevice.Motion, PlanDevice.Other, PlanDevice.Fire };
            if (!options.DoorsFirst)
            {
                order.Remove(PlanDevice.Door);
                order.Insert(1, PlanDevice.Door);
            }

            if (!options.FireLast)
            {
                order.Remove(PlanDevice.Fire);
                order.Insert(order.IndexOf(PlanDevice.Motion), PlanDevice.Fire);
            }

            return order;
        }

        public static PointPlan Plan(IReadOnlyList<PlanArea> areas, PlanOptions options, ModuleLayout layout)
        {
            if (areas is null) throw new ArgumentNullException(nameof(areas));
            if (options is null) throw new ArgumentNullException(nameof(options));
            if (layout is null) throw new ArgumentNullException(nameof(layout));

            int spare = Math.Max(0, Math.Min(layout.InputsPerModule - 1, options.SparePerModule));
            int usablePerModule = layout.InputsPerModule - spare;
            var problems = new List<string>();
            var points = new List<PlannedPoint>();
            var lines = new List<PlanLine>();
            var order = Order(options);

            // The block being filled: 0 = on-board, n = module address n; and the next free input on it.
            int block = 0;
            int nextInput = 1;
            int Capacity(int b) => b == 0 ? layout.OnboardInputs : usablePerModule;
            int PointOf(int b, int input) => b == 0 ? layout.FirstOnboardPoint + input - 1 : layout.FirstPointOf(b) + input - 1;
            bool full = false;

            foreach (PlanArea area in areas.Where(a => a.Total > 0).OrderBy(a => a.Number))
            {
                if (full) break;

                // Each area to a block of its own: move on unless this block is still untouched.
                if (options.OneAreaPerModule && nextInput > 1)
                {
                    block++;
                    nextInput = 1;
                }

                var devices = order.SelectMany(d => Enumerable.Repeat(d, Math.Max(0, area.Count(d)))).ToList();
                var counters = new Dictionary<PlanDevice, int>();
                bool firstDoor = true;
                var run = new List<PlannedPoint>();

                void CloseRun(string why)
                {
                    if (run.Count == 0) return;
                    var kinds = run.GroupBy(p => p.Device).Select(g => g.Count() + " " + Word(g.Key, g.Count()));
                    var profiles = run.Select(p => p.Profile).Distinct();
                    int module = run[0].Module;
                    lines.Add(new PlanLine(run[0].Point, run[run.Count - 1].Point, area.Number, area.Name, module, run[0].Input, run[run.Count - 1].Input,
                        string.Join(", ", kinds), string.Join(" / ", profiles), why, module > options.InstalledModules));
                    run.Clear();
                }

                foreach (PlanDevice device in devices)
                {
                    if (nextInput > Capacity(block))
                    {
                        CloseRun(block == 0 ? "Fills the on-board inputs" : spare > 0 ? "Inputs " + (usablePerModule + 1) + "–" + layout.InputsPerModule + " left spare" : "Module full");
                        block++;
                        nextInput = 1;
                    }

                    if (block > layout.UsableModules)
                    {
                        problems.Add("Not everything fits: the panel has inputs for " + points.Count + " of these devices.");
                        full = true;
                        break;
                    }

                    counters[device] = counters.TryGetValue(device, out int c) ? c + 1 : 1;
                    string profile = ProfileFor(device, device == PlanDevice.Door && firstDoor);
                    if (device == PlanDevice.Door) firstDoor = false;
                    string name = (area.Name.Length > 0 ? area.Name + " " : "Area " + area.Number + " ") + Title(device) + " " + counters[device];
                    if (name.Length > 32) name = name.Substring(0, 32).TrimEnd();
                    var point = new PlannedPoint(PointOf(block, nextInput), area.Number, device, block, nextInput, profile, name);
                    points.Add(point);
                    run.Add(point);
                    nextInput++;
                }

                string reason = run.Count > 0 && run[0].Module > options.InstalledModules ? "New module needed (address " + run[0].Module + ")"
                    : options.OneAreaPerModule && run.Count > 0 && run[0].Module > 0 ? "Area kept on its own module"
                    : run.Count > 0 && run.Any(p => p.Device == PlanDevice.Door) && options.DoorsFirst ? "Doors first, entry door on the first input"
                    : string.Empty;
                CloseRun(reason);
            }

            int onboardUsed = points.Count(p => p.Module == 0);
            int modulesNeeded = points.Count == 0 ? 0 : points.Max(p => p.Module);
            var newModules = Enumerable.Range(options.InstalledModules + 1, Math.Max(0, modulesNeeded - options.InstalledModules)).ToList();
            int capacity = layout.OnboardInputs + layout.UsableModules * layout.InputsPerModule;
            int left = Math.Max(0, capacity - points.Count);
            return new PointPlan(lines, points, onboardUsed, layout.OnboardInputs, modulesNeeded, newModules, left, problems, layout);
        }
    }
}
