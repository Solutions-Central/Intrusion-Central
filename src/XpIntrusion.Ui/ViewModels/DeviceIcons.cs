using System.Collections.Generic;
using System.Windows.Media;
using XpIntrusion.Core.Model;

namespace XpIntrusion.Ui.ViewModels
{
    /// <summary>
    /// The small pictures that go beside a point, a door or an output: one for each kind of device.
    /// Drawn here as plain lines on a 24 by 24 grid, in the same quiet line as the rest of the tab,
    /// so they take the color of the text around them and nothing has to ship as an image.
    /// </summary>
    public static class DeviceIcons
    {
        private static readonly Dictionary<ItemIcon, Geometry> Shapes = new Dictionary<ItemIcon, Geometry>
        {
            // A ring with a dot: a sensor of no particular kind.
            [ItemIcon.Sensor] = Shape("M12,5 a7,7 0 1 0 0,14 a7,7 0 1 0 0,-14 M12,10 a2,2 0 1 0 0,4 a2,2 0 1 0 0,-4"),

            // A door leaf with its handle.
            [ItemIcon.DoorContact] = Shape("M7,3.5 h10 v17 h-10 z M13.6,12 a0.9,0.9 0 1 0 1.8,0 a0.9,0.9 0 1 0 -1.8,0"),

            // A gabled bay with a door of slats.
            [ItemIcon.OverheadDoor] = Shape("M4,20.5 V8 l8,-4 l8,4 V20.5 M7.5,20.5 V11.5 h9 V20.5 M7.5,14.5 h9 M7.5,17.5 h9"),

            // A detector and the waves it watches.
            [ItemIcon.Motion] = Shape("M4.8,12 a1.4,1.4 0 1 0 2.8,0 a1.4,1.4 0 1 0 -2.8,0 M11,7.5 a6.4,6.4 0 0 1 0,9 M15,4.5 a10.6,10.6 0 0 1 0,15"),

            // A pane with a crack through it.
            [ItemIcon.GlassBreak] = Shape("M5,4 h14 v16 h-14 z M12.5,4 l-2.5,6 l4.5,3 l-3.5,7"),

            // A round button with an exclamation mark.
            [ItemIcon.Panic] = Shape("M12,3.5 a8.5,8.5 0 1 0 0,17 a8.5,8.5 0 1 0 0,-17 M12,7.5 v6 M11.2,16.6 a0.8,0.8 0 1 0 1.6,0 a0.8,0.8 0 1 0 -1.6,0"),

            // A detector on the ceiling, turned over, with smoke rising to it.
            [ItemIcon.Smoke] = Shape("M4.5,18 h15 M7,18 a5,5 0 0 1 10,0 M9.5,10 c0,-2 2,-2 2,-4 M13.5,10 c0,-2 2,-2 2,-4"),

            // A drop.
            [ItemIcon.Water] = Shape("M12,3.5 c3.5,4.5 6,7.6 6,11 a6,6 0 0 1 -12,0 c0,-3.4 2.5,-6.5 6,-11 z"),

            // A thermometer.
            [ItemIcon.Temperature] = Shape("M10,5 a2,2 0 0 1 4,0 v8.6 a4,4 0 1 1 -4,0 z M12,10 v6.5"),

            // A doorway with its door standing ajar: a door the panel locks and unlocks.
            [ItemIcon.Door] = Shape("M5,20.5 V3.5 h14 V20.5 M9,6 l6.5,1.8 v10.4 l-6.5,1.8 z M12.4,12 a0.7,0.7 0 1 0 1.4,0 a0.7,0.7 0 1 0 -1.4,0"),

            // The mark on a power switch: something the panel turns on and off.
            [ItemIcon.Output] = Shape("M12,3.5 v8 M7.4,6.8 a7,7 0 1 0 9.2,0"),

            // A window: a frame with its cross bars.
            [ItemIcon.Window] = Shape("M5,4.5 h14 v15 h-14 z M12,4.5 v15 M5,12 h14"),

            // A keypad: a small screen over three rows of keys.
            [ItemIcon.Keypad] = Shape("M5.5,3.5 h13 v17 h-13 z M8,6 h8 v3.5 h-8 z M8.5,12.5 h1 M11.5,12.5 h1 M14.5,12.5 h1 M8.5,15 h1 M11.5,15 h1 M14.5,15 h1 M8.5,17.5 h1 M11.5,17.5 h1 M14.5,17.5 h1"),

            // A module: a board with pins along two sides.
            [ItemIcon.Module] = Shape("M6.5,6.5 h11 v11 h-11 z M9.5,6.5 v-3 M12,6.5 v-3 M14.5,6.5 v-3 M9.5,17.5 v3 M12,17.5 v3 M14.5,17.5 v3 M10,10 h4 v4 h-4 z"),
        };

        /// <summary>The picture, or null where there is none to show.</summary>
        public static Geometry? For(ItemIcon icon) => Shapes.TryGetValue(icon, out Geometry? shape) ? shape : null;

        public static Geometry? For(PointKind kind) => For(PointKinds.Icon(kind));

        private static Geometry Shape(string path)
        {
            Geometry shape = Geometry.Parse(path);
            shape.Freeze();
            return shape;
        }
    }
}
