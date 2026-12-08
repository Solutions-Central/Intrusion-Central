using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using XpIntrusion.Core.Model;

namespace XpIntrusion.Plugin.Server
{
    /// <summary>
    /// The pictures areas, points, doors, outputs, keypads and panels get on XProtect's maps: a colored
    /// disc with a white mark for the kind. The color says how it stands on the classic map, which can
    /// change an item's picture; the Smart Map shows one picture per kind, the plain one.
    ///
    /// XProtect wants each as an icon of exactly six images, 8, 16, 24, 32, 48 and 64 pixels, in that
    /// order. The classic map keeps pictures by their id, so an id must never be given to a different
    /// picture: change <see cref="Version"/> when a picture is redrawn.
    /// </summary>
    internal static class MapIcons
    {
        private const string Version = "v2";
        private static readonly int[] Sizes = { 8, 16, 24, 32, 48, 64 };

        /// <summary>The look each map picture stands for. Normal is also the kind's own picture.</summary>
        public static IReadOnlyList<MapLook> Looks { get; } = (MapLook[])Enum.GetValues(typeof(MapLook));

        /// <summary>The kind's own picture: what the Smart Map shows, and the classic map for an item at rest.</summary>
        public static Icon Default(MapItemKind kind) => Make(kind, MapLook.Normal);

        /// <summary>Every look's picture for a kind, by the id an item names it with. Normal goes by the kind's own id.</summary>
        public static Dictionary<Guid, Icon> All(MapItemKind kind, Guid kindId)
        {
            var icons = new Dictionary<Guid, Icon>();
            foreach (MapLook look in Looks) icons[KeyFor(kindId, look)] = Make(kind, look);
            return icons;
        }

        /// <summary>The id of a look's picture. The plain look is the kind itself, which XProtect takes as "the kind's own picture".</summary>
        public static Guid KeyFor(Guid kindId, MapLook look)
        {
            if (look == MapLook.Normal) return kindId;
            using (MD5 md5 = MD5.Create())
            {
                byte[] hash = md5.ComputeHash(Encoding.UTF8.GetBytes("xpintrusion-map|" + Version + "|" + kindId.ToString("N") + "|" + look));
                return new Guid(hash);
            }
        }

        // Open is yellow, as asked (2026-11-20); trouble is a deeper orange so the two are not mistaken for each other.
        private static Color Fill(MapLook look)
        {
            switch (look)
            {
                case MapLook.Alarm: return Color.FromArgb(211, 52, 58);
                case MapLook.Trouble: return Color.FromArgb(214, 108, 28);
                case MapLook.Bypassed: return Color.FromArgb(110, 86, 168);
                case MapLook.Armed: return Color.FromArgb(44, 108, 181);
                case MapLook.Active: return Color.FromArgb(37, 140, 160);
                case MapLook.Open: return Color.FromArgb(232, 184, 20);
                default: return Color.FromArgb(70, 80, 94);
            }
        }

        public static Icon Make(MapItemKind kind, MapLook look) => Make(kind, look, PointKind.Other, false);

        /// <param name="pointKind">For a point: what kind of device it is, which decides its mark.</param>
        /// <param name="pulse">The second picture of something in alarm: white, with the mark in alarm red. Switching between the two makes it pulse.</param>
        /// <param name="module">For a device: a module (door controller, input or output module) rather than a keypad.</param>
        public static Icon Make(MapItemKind kind, MapLook look, PointKind pointKind, bool pulse, bool module = false)
        {
            using (var data = new MemoryStream())
            {
                Write(data, kind, look, pointKind, pulse, module);
                data.Position = 0;
                return new Icon(data);
            }
        }

        /// <summary>Writes an .ico of six 32-bit images. Exposed for the preview tool, which saves them to look at.</summary>
        public static void Write(Stream output, MapItemKind kind, MapLook look) => Write(output, kind, look, PointKind.Other, false);

        public static void Write(Stream output, MapItemKind kind, MapLook look, PointKind pointKind, bool pulse, bool module = false)
        {
            var images = new List<byte[]>();
            foreach (int size in Sizes)
            {
                using (Bitmap bitmap = Draw(kind, look, pointKind, pulse, module, size)) images.Add(Dib(bitmap));
            }

            var writer = new BinaryWriter(output);
            writer.Write((short)0);
            writer.Write((short)1);
            writer.Write((short)Sizes.Length);
            int offset = 6 + 16 * Sizes.Length;
            for (int i = 0; i < Sizes.Length; i++)
            {
                writer.Write((byte)Sizes[i]);
                writer.Write((byte)Sizes[i]);
                writer.Write((byte)0);
                writer.Write((byte)0);
                writer.Write((short)1);
                writer.Write((short)32);
                writer.Write(images[i].Length);
                writer.Write(offset);
                offset += images[i].Length;
            }

            foreach (byte[] image in images) writer.Write(image);
            writer.Flush();
        }

        /// <summary>One image as an icon holds it: a bitmap header, the pixels bottom row first, and an empty mask.</summary>
        private static byte[] Dib(Bitmap bitmap)
        {
            int size = bitmap.Width;
            int maskRow = ((size + 31) / 32) * 4;
            using (var data = new MemoryStream())
            using (var writer = new BinaryWriter(data))
            {
                writer.Write(40);
                writer.Write(size);
                writer.Write(size * 2);
                writer.Write((short)1);
                writer.Write((short)32);
                writer.Write(0);
                writer.Write(size * size * 4 + maskRow * size);
                writer.Write(0);
                writer.Write(0);
                writer.Write(0);
                writer.Write(0);

                BitmapData bits = bitmap.LockBits(new Rectangle(0, 0, size, size), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
                try
                {
                    var row = new byte[size * 4];
                    for (int y = size - 1; y >= 0; y--)
                    {
                        System.Runtime.InteropServices.Marshal.Copy(bits.Scan0 + y * bits.Stride, row, 0, row.Length);
                        writer.Write(row);
                    }
                }
                finally
                {
                    bitmap.UnlockBits(bits);
                }

                writer.Write(new byte[maskRow * size]);
                writer.Flush();
                return data.ToArray();
            }
        }

        private static Bitmap Draw(MapItemKind kind, MapLook look, PointKind pointKind, bool pulse, bool module, int size)
        {
            var bitmap = new Bitmap(size, size, PixelFormat.Format32bppArgb);
            float s = size / 24f;
            using (Graphics g = Graphics.FromImage(bitmap))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.Clear(Color.Transparent);

                // The pulse picture turns the colors round: a white disc in a red ring, with the mark in red.
                Color fill = Fill(look);
                Color ring = pulse ? fill : Color.White;
                Color disc = pulse ? Color.White : fill;
                Color mark = pulse ? fill : Color.White;

                // A thin rim keeps the disc apart from a dark floor plan, and from the Smart Map's grey marker.
                using (var rim = new SolidBrush(ring))
                using (var face = new SolidBrush(disc))
                {
                    g.FillEllipse(rim, 0.5f * s, 0.5f * s, 23 * s, 23 * s);
                    float inset = pulse ? 3.2f : 1.6f;
                    g.FillEllipse(face, inset * s, inset * s, (24 - 2 * inset) * s, (24 - 2 * inset) * s);
                }

                // Below 16 pixels a mark is a smudge: the color alone says it.
                if (size >= 16) Mark(g, kind, pointKind, module, mark, s);
            }

            return bitmap;
        }

        private static void Mark(Graphics g, MapItemKind kind, PointKind pointKind, bool module, Color color, float s)
        {
            using (var pen = new Pen(color, 1.7f * s) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
            using (var white = new SolidBrush(color))
            {
                switch (kind)
                {
                    case MapItemKind.Panel:
                        // A shield.
                        using (var shield = new GraphicsPath())
                        {
                            shield.AddLine(12 * s, 6 * s, 17 * s, 8 * s);
                            shield.AddLine(17 * s, 8 * s, 17 * s, 12 * s);
                            shield.AddBezier(17 * s, 12 * s, 17 * s, 15.5f * s, 14.8f * s, 17.4f * s, 12 * s, 18.4f * s);
                            shield.AddBezier(12 * s, 18.4f * s, 9.2f * s, 17.4f * s, 7 * s, 15.5f * s, 7 * s, 12 * s);
                            shield.AddLine(7 * s, 12 * s, 7 * s, 8 * s);
                            shield.CloseFigure();
                            g.DrawPath(pen, shield);
                        }

                        break;
                    case MapItemKind.Area:
                        // A room's outline.
                        g.DrawRectangle(pen, 7 * s, 7 * s, 10 * s, 10 * s);
                        break;
                    case MapItemKind.Point:
                        PointMark(g, pointKind, pen, white, s);
                        break;
                    case MapItemKind.Door:
                        // A door leaf with its handle.
                        g.DrawRectangle(pen, 8.5f * s, 6 * s, 7 * s, 12 * s);
                        g.FillEllipse(white, 12.6f * s, 11.4f * s, 1.8f * s, 1.8f * s);
                        break;
                    case MapItemKind.Output:
                        // The power mark: something the panel switches.
                        g.DrawArc(pen, 7.2f * s, 7.6f * s, 9.6f * s, 9.6f * s, -55, 290);
                        g.DrawLine(pen, 12 * s, 6 * s, 12 * s, 11.6f * s);
                        break;
                    default:
                        if (module)
                        {
                            // A module: a board with pins along two sides.
                            g.DrawRectangle(pen, 8 * s, 8 * s, 8 * s, 8 * s);
                            for (int pin = 0; pin < 3; pin++)
                            {
                                g.DrawLine(pen, (9.5f + pin * 2.5f) * s, 6 * s, (9.5f + pin * 2.5f) * s, 8 * s);
                                g.DrawLine(pen, (9.5f + pin * 2.5f) * s, 16 * s, (9.5f + pin * 2.5f) * s, 18 * s);
                            }

                            break;
                        }

                        // A keypad: a screen over keys.
                        g.DrawRectangle(pen, 8 * s, 6 * s, 8 * s, 12 * s);
                        g.FillRectangle(white, 9.8f * s, 7.8f * s, 4.4f * s, 2.4f * s);
                        for (int row = 0; row < 2; row++)
                        {
                            for (int column = 0; column < 2; column++) g.FillEllipse(white, (9.6f + column * 3.4f) * s, (12 + row * 2.8f) * s, 1.4f * s, 1.4f * s);
                        }

                        break;
                }
            }
        }

        /// <summary>A point's mark says what kind of device it is, drawn inside the disc's middle (7 to 17).</summary>
        private static void PointMark(Graphics g, PointKind kind, Pen pen, Brush fill, float s)
        {
            switch (kind)
            {
                case PointKind.Window:
                    // A window: a frame with its cross bars.
                    g.DrawRectangle(pen, 7 * s, 7 * s, 10 * s, 10 * s);
                    g.DrawLine(pen, 12 * s, 7 * s, 12 * s, 17 * s);
                    g.DrawLine(pen, 7 * s, 12 * s, 17 * s, 12 * s);
                    break;
                case PointKind.DoorContact:
                    // A door leaf with its handle.
                    g.DrawRectangle(pen, 8.5f * s, 6 * s, 7 * s, 12 * s);
                    g.FillEllipse(fill, 12.6f * s, 11.4f * s, 1.8f * s, 1.8f * s);
                    break;
                case PointKind.OverheadDoor:
                    // A garage: a gable over a door of slats.
                    g.DrawLines(pen, new[] { new PointF(6.5f * s, 11 * s), new PointF(12 * s, 6.5f * s), new PointF(17.5f * s, 11 * s) });
                    g.DrawRectangle(pen, 8 * s, 11 * s, 8 * s, 6.5f * s);
                    g.DrawLine(pen, 8 * s, 14.2f * s, 16 * s, 14.2f * s);
                    break;
                case PointKind.Motion:
                    // A detector and the waves it watches.
                    g.FillEllipse(fill, 6.5f * s, 10.5f * s, 3 * s, 3 * s);
                    g.DrawArc(pen, 7 * s, 8 * s, 7 * s, 8 * s, -60, 120);
                    g.DrawArc(pen, 6 * s, 5.5f * s, 11 * s, 13 * s, -60, 120);
                    break;
                case PointKind.GlassBreak:
                    // A pane with a crack through it.
                    g.DrawRectangle(pen, 7.5f * s, 6.5f * s, 9 * s, 11 * s);
                    g.DrawLines(pen, new[] { new PointF(12.5f * s, 6.5f * s), new PointF(10.8f * s, 10.5f * s), new PointF(13.6f * s, 12.6f * s), new PointF(11.5f * s, 17.5f * s) });
                    break;
                case PointKind.Panic:
                    // An exclamation mark.
                    g.DrawLine(pen, 12 * s, 6.5f * s, 12 * s, 13.5f * s);
                    g.FillEllipse(fill, 10.8f * s, 15.6f * s, 2.4f * s, 2.4f * s);
                    break;
                case PointKind.Smoke:
                    // A detector with smoke rising to it.
                    g.DrawLine(pen, 7 * s, 8 * s, 17 * s, 8 * s);
                    g.DrawBezier(pen, 10 * s, 17.5f * s, 8.5f * s, 15.5f * s, 11.5f * s, 13.5f * s, 10 * s, 11 * s);
                    g.DrawBezier(pen, 14 * s, 17.5f * s, 12.5f * s, 15.5f * s, 15.5f * s, 13.5f * s, 14 * s, 11 * s);
                    break;
                case PointKind.Water:
                    // A drop.
                    using (var drop = new GraphicsPath())
                    {
                        drop.AddBezier(12 * s, 6 * s, 14.5f * s, 9.5f * s, 16.5f * s, 11.5f * s, 16.5f * s, 13.5f * s);
                        drop.AddArc(7.5f * s, 9 * s, 9 * s, 9 * s, 0, 180);
                        drop.AddBezier(7.5f * s, 13.5f * s, 7.5f * s, 11.5f * s, 9.5f * s, 9.5f * s, 12 * s, 6 * s);
                        g.DrawPath(pen, drop);
                    }

                    break;
                case PointKind.Temperature:
                    // A thermometer.
                    g.DrawLine(pen, 12 * s, 6.5f * s, 12 * s, 13 * s);
                    g.DrawEllipse(pen, 9.5f * s, 13 * s, 5 * s, 5 * s);
                    break;
                default:
                    // A sensor of no particular kind: a ring with a dot.
                    g.DrawEllipse(pen, 7 * s, 7 * s, 10 * s, 10 * s);
                    g.FillEllipse(fill, 10.2f * s, 10.2f * s, 3.6f * s, 3.6f * s);
                    break;
            }
        }
    }
}