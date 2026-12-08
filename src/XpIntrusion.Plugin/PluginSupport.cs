using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using VideoOS.Platform;

namespace XpIntrusion.Plugin
{
    /// <summary>
    /// Writes to XProtect's own log and to a file of the plugin's own, because the Smart Client does not
    /// always keep a log an administrator can find. The file is in %ProgramData%\XpIntrusion\logs on the
    /// Event Server and in %LocalAppData%\XpIntrusion\logs on a client. Passcodes are never written.
    /// </summary>
    internal static class PluginLog
    {
        private const long MaxBytes = 1024 * 1024;
        private static readonly object Gate = new object();
        private static string? _file;

        public static void Error(string where, Exception ex) => Write(true, where, ex.ToString());

        public static void Info(string where, string text) => Write(false, where, text);

        /// <summary>The plugin's own log file for this process, or null when it could not be set up.</summary>
        public static string? FilePath
        {
            get
            {
                lock (Gate)
                {
                    if (_file != null) return _file;
                    try
                    {
                        EnvironmentType where = EnvironmentManager.Instance.EnvironmentType;
                        bool server = where == EnvironmentType.Service;
                        string root = Environment.GetFolderPath(server ? Environment.SpecialFolder.CommonApplicationData : Environment.SpecialFolder.LocalApplicationData);
                        string folder = System.IO.Path.Combine(root, "XpIntrusion", "logs");
                        System.IO.Directory.CreateDirectory(folder);
                        string name = server ? "EventServer" : where == EnvironmentType.Administration ? "ManagementClient" : "SmartClient";
                        _file = System.IO.Path.Combine(folder, name + ".log");
                    }
                    catch
                    {
                        // No file then; XProtect's log still gets everything.
                    }

                    return _file;
                }
            }
        }

        private static void Write(bool error, string where, string text)
        {
            try
            {
                EnvironmentManager.Instance.Log(error, "Intrusion." + where, text);
            }
            catch
            {
                // Logging is best effort; there is nowhere else to report a failure to log.
            }

            try
            {
                string? file = FilePath;
                if (file == null) return;
                string line = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture)
                    + (error ? " ERROR " : " INFO  ") + where + ": " + text + Environment.NewLine;
                lock (Gate)
                {
                    // Keep one earlier file, so the log cannot grow without limit.
                    var info = new System.IO.FileInfo(file);
                    if (info.Exists && info.Length > MaxBytes)
                    {
                        string earlier = file + ".1";
                        if (System.IO.File.Exists(earlier)) System.IO.File.Delete(earlier);
                        System.IO.File.Move(file, earlier);
                    }

                    System.IO.File.AppendAllText(file, line);
                }
            }
            catch
            {
                // Same: best effort.
            }
        }
    }

    internal static class DataFolder
    {
        /// <summary>%ProgramData%\XpIntrusion, where the Event Server keeps its key for passcodes.</summary>
        public static string Path
        {
            get
            {
                string folder = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "XpIntrusion");
                System.IO.Directory.CreateDirectory(folder);
                return folder;
            }
        }
    }

    internal static class PluginIcons
    {
        /// <summary>Draws the shield mark at the requested size, so no image files have to ship yet.</summary>
        public static Image Shield(int size)
        {
            var bitmap = new Bitmap(size, size);
            float s = size / 24f;
            using (var g = Graphics.FromImage(bitmap))
            using (var path = new GraphicsPath())
            using (var pen = new Pen(Color.FromArgb(230, 234, 240), Math.Max(1f, 1.7f * s)) { LineJoin = LineJoin.Round })
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.Clear(Color.Transparent);
                path.AddLine(12 * s, 3 * s, 20 * s, 6 * s);
                path.AddLine(20 * s, 6 * s, 20 * s, 12 * s);
                path.AddBezier(20 * s, 12 * s, 20 * s, 17 * s, 16.5f * s, 20 * s, 12 * s, 21 * s);
                path.AddBezier(12 * s, 21 * s, 7.5f * s, 20 * s, 4 * s, 17 * s, 4 * s, 12 * s);
                path.AddLine(4 * s, 12 * s, 4 * s, 6 * s);
                path.CloseFigure();
                g.DrawPath(pen, path);
            }

            return bitmap;
        }

        private static readonly Color Blue = Color.FromArgb(44, 108, 181);
        private static readonly Color BlueLight = Color.FromArgb(77, 163, 255);
        private static readonly Color Slate = Color.FromArgb(84, 96, 112);
        private static readonly Color Faded = Color.FromArgb(150, 158, 168);

        private static Image Draw(int size, Action<Graphics, float> draw)
        {
            var bitmap = new Bitmap(size, size);
            using (var g = Graphics.FromImage(bitmap))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.Clear(Color.Transparent);
                draw(g, size / 16f);
            }

            return bitmap;
        }

        /// <summary>
        /// Intrusion Panels in the Management Client's tree: a filled blue shield with a white tick. Solid
        /// colors, so it reads on the tree's light background as well as on a dark one.
        /// </summary>
        public static Image Panels(int size) => Draw(size, (g, s) =>
        {
            using (var path = new GraphicsPath())
            using (var fill = new LinearGradientBrush(new RectangleF(0, 0, 16 * s, 16 * s), BlueLight, Blue, LinearGradientMode.Vertical))
            using (var tick = new Pen(Color.White, 1.8f * s) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
            {
                path.AddLine(8 * s, 0.8f * s, 14.2f * s, 3 * s);
                path.AddLine(14.2f * s, 3 * s, 14.2f * s, 7.6f * s);
                path.AddBezier(14.2f * s, 7.6f * s, 14.2f * s, 11.6f * s, 11.4f * s, 14.2f * s, 8 * s, 15.3f * s);
                path.AddBezier(8 * s, 15.3f * s, 4.6f * s, 14.2f * s, 1.8f * s, 11.6f * s, 1.8f * s, 7.6f * s);
                path.AddLine(1.8f * s, 7.6f * s, 1.8f * s, 3 * s);
                path.CloseFigure();
                g.FillPath(fill, path);
                g.DrawLines(tick, new[] { new PointF(5 * s, 8.2f * s), new PointF(7.2f * s, 10.4f * s), new PointF(11 * s, 5.8f * s) });
            }
        });

        /// <summary>A make of panel: the panel's box with its keypad. Faded for a make that cannot be added yet.</summary>
        public static Image PanelBox(int size, bool available) => Draw(size, (g, s) =>
        {
            Color body = available ? Slate : Faded;
            using (var box = RoundedRectangle(1.5f * s, 2 * s, 13 * s, 12 * s, 2.2f * s))
            using (var fill = new SolidBrush(body))
            using (var screen = new SolidBrush(available ? BlueLight : Color.FromArgb(205, 210, 216)))
            using (var keys = new SolidBrush(Color.White))
            {
                g.FillPath(fill, box);
                g.FillRectangle(screen, 4 * s, 4.2f * s, 8 * s, 3 * s);
                for (int row = 0; row < 2; row++)
                {
                    for (int column = 0; column < 3; column++)
                    {
                        g.FillEllipse(keys, (4.3f + column * 2.9f) * s, (8.6f + row * 2.3f) * s, 1.5f * s, 1.5f * s);
                    }
                }
            }
        });

        /// <summary>One of a panel's sections: a folder.</summary>
        public static Image Folder(int size) => Draw(size, (g, s) =>
        {
            using (var back = new SolidBrush(Color.FromArgb(120, 134, 152)))
            using (var front = new SolidBrush(Color.FromArgb(160, 174, 192)))
            using (var tab = RoundedRectangle(1.5f * s, 3 * s, 6 * s, 4 * s, 1.2f * s))
            using (var body = RoundedRectangle(1.5f * s, 5 * s, 13 * s, 8.5f * s, 1.5f * s))
            {
                g.FillPath(back, tab);
                g.FillPath(front, body);
            }
        });

        /// <summary>An area: a room's outline.</summary>
        public static Image Area(int size) => Draw(size, (g, s) =>
        {
            using (var outline = RoundedRectangle(2.5f * s, 2.5f * s, 11 * s, 11 * s, 2 * s))
            using (var pen = new Pen(Blue, 1.7f * s))
            using (var fill = new SolidBrush(Color.FromArgb(60, BlueLight)))
            {
                g.FillPath(fill, outline);
                g.DrawPath(pen, outline);
            }
        });

        /// <summary>A point: one sensor.</summary>
        public static Image Point(int size) => Draw(size, (g, s) =>
        {
            using (var ring = new Pen(Slate, 1.5f * s))
            using (var dot = new SolidBrush(Blue))
            {
                g.DrawEllipse(ring, 3 * s, 3 * s, 10 * s, 10 * s);
                g.FillEllipse(dot, 6 * s, 6 * s, 4 * s, 4 * s);
            }
        });

        /// <summary>A door: a door leaf with its handle.</summary>
        public static Image Door(int size) => Draw(size, (g, s) =>
        {
            using (var leaf = RoundedRectangle(4 * s, 1.5f * s, 8 * s, 13 * s, 1.2f * s))
            using (var fill = new SolidBrush(Color.FromArgb(60, BlueLight)))
            using (var pen = new Pen(Blue, 1.6f * s))
            using (var handle = new SolidBrush(Slate))
            {
                g.FillPath(fill, leaf);
                g.DrawPath(pen, leaf);
                g.FillEllipse(handle, 9 * s, 7.4f * s, 1.8f * s, 1.8f * s);
            }
        });

        /// <summary>An output: something the panel switches. A ring with a power mark.</summary>
        public static Image Output(int size) => Draw(size, (g, s) =>
        {
            using (var pen = new Pen(Blue, 1.7f * s) { StartCap = LineCap.Round, EndCap = LineCap.Round })
            {
                g.DrawArc(pen, 2.8f * s, 3.4f * s, 10.4f * s, 10.4f * s, -55, 290);
                g.DrawLine(pen, 8 * s, 1.6f * s, 8 * s, 7.4f * s);
            }
        });

        /// <summary>A keypad or module on the panel's bus: a small box with a screen and keys.</summary>
        public static Image Device(int size) => Draw(size, (g, s) =>
        {
            using (var box = RoundedRectangle(3 * s, 1.5f * s, 10 * s, 13 * s, 1.8f * s))
            using (var pen = new Pen(Slate, 1.5f * s))
            using (var screen = new SolidBrush(BlueLight))
            using (var keys = new SolidBrush(Slate))
            {
                g.DrawPath(pen, box);
                g.FillRectangle(screen, 5.2f * s, 3.6f * s, 5.6f * s, 2.8f * s);
                for (int row = 0; row < 2; row++)
                {
                    for (int column = 0; column < 3; column++)
                    {
                        g.FillEllipse(keys, (5.1f + column * 2.2f) * s, (8 + row * 2.3f) * s, 1.4f * s, 1.4f * s);
                    }
                }
            }
        });

        /// <summary>A user: head and shoulders.</summary>
        public static Image User(int size) => Draw(size, (g, s) => Person(g, s, 8, Blue));

        /// <summary>A user group: two people.</summary>
        public static Image UserGroup(int size) => Draw(size, (g, s) =>
        {
            Person(g, s, 10.6f, Faded);
            Person(g, s, 6, Blue);
        });

        /// <summary>An authority level: a key.</summary>
        public static Image Authority(int size) => Draw(size, (g, s) =>
        {
            using (var pen = new Pen(Blue, 1.7f * s) { StartCap = LineCap.Round, EndCap = LineCap.Round })
            {
                g.DrawEllipse(pen, 2 * s, 5.2f * s, 5.6f * s, 5.6f * s);
                g.DrawLine(pen, 7.6f * s, 8 * s, 14 * s, 8 * s);
                g.DrawLine(pen, 11.4f * s, 8 * s, 11.4f * s, 10.6f * s);
                g.DrawLine(pen, 13.6f * s, 8 * s, 13.6f * s, 10 * s);
            }
        });

        /// <summary>A schedule: a clock.</summary>
        public static Image Schedule(int size) => Draw(size, (g, s) =>
        {
            using (var ring = new Pen(Blue, 1.6f * s))
            using (var hands = new Pen(Slate, 1.5f * s) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
            {
                g.DrawEllipse(ring, 2 * s, 2 * s, 12 * s, 12 * s);
                g.DrawLines(hands, new[] { new PointF(8 * s, 4.6f * s), new PointF(8 * s, 8 * s), new PointF(10.6f * s, 9.6f * s) });
            }
        });

        private static void Person(Graphics g, float s, float centre, Color color)
        {
            using (var fill = new SolidBrush(color))
            using (var body = new GraphicsPath())
            {
                g.FillEllipse(fill, (centre - 2.5f) * s, 2 * s, 5 * s, 5 * s);
                body.AddArc((centre - 5) * s, 8.2f * s, 10 * s, 10 * s, 180, 180);
                body.CloseFigure();
                g.FillPath(fill, body);
            }
        }

        private static GraphicsPath RoundedRectangle(float x, float y, float width, float height, float radius)
        {
            var path = new GraphicsPath();
            float d = radius * 2;
            path.AddArc(x, y, d, d, 180, 90);
            path.AddArc(x + width - d, y, d, d, 270, 90);
            path.AddArc(x + width - d, y + height - d, d, d, 0, 90);
            path.AddArc(x, y + height - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }
    }
}
