using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using XpIntrusion.Core.Model;
using XpIntrusion.Ui.ViewModels;
using XpIntrusion.Ui.Views;

namespace XpIntrusion.Preview
{
    /// <summary>
    /// The preview's options for looking at the Workspace's detail card, its Columns menu and the
    /// device icons:
    ///   --columns "Point=off;Status=off"           hide (off) or show (on) Workspace columns, as the Columns menu would
    ///   --hover-row 3 --png out.png                render the detail card of a Workspace row, by itself
    ///   --columns-menu --png out.png               render the open Columns menu, by itself
    ///   --icons --png out.png                      render every device icon, enlarged, with its name
    /// </summary>
    internal static class WorkspacePreview
    {
        /// <summary>Options that change what the page shows. Called before anything is rendered.</summary>
        public static void Apply(string[] args, IntrusionShell shell)
        {
            int at = Array.IndexOf(args, "--columns");
            if (at < 0 || at + 1 >= args.Length) return;

            foreach (string part in args[at + 1].Split(';'))
            {
                string[] pair = part.Split('=');
                if (pair.Length != 2) continue;
                shell.ViewModel.Workspace.Layout.Show(pair[0].Trim(), !string.Equals(pair[1].Trim(), "off", StringComparison.OrdinalIgnoreCase));
            }

            Console.WriteLine("Workspace layout: " + shell.ViewModel.Workspace.Layout.Text);
        }

        /// <summary>Renders one of the pieces that live in a window of their own. Null when none of them was asked for.</summary>
        public static int? Render(string[] args, IntrusionShell shell, Window window, string png)
        {
            if (args.Contains("--icons")) return Icons(png);

            int hover = Array.IndexOf(args, "--hover-row");
            bool menu = args.Contains("--columns-menu");
            if (hover < 0 && !menu) return null;

            // Shown off screen, so the popup is really made and laid out, and then rendered alone.
            window.WindowStartupLocation = WindowStartupLocation.Manual;
            window.Left = -30000;
            window.Top = -30000;
            window.ShowInTaskbar = false;
            window.ShowActivated = false;
            window.Show();
            Pump(shell);
            try
            {
                if (menu)
                {
                    ComboBox? columns = Descendants<ComboBox>(shell).FirstOrDefault(c => c.Name == "ColumnsMenu");
                    if (columns == null)
                    {
                        Console.WriteLine("The Columns menu is on the Workspace: add --section Workspace.");
                        return 1;
                    }

                    columns.IsDropDownOpen = true;
                    Settle(shell);
                    var list = (FrameworkElement)((Popup)columns.Template.FindName("PART_Popup", columns)).Child;
                    Save(list, png);
                    columns.IsDropDownOpen = false;
                    return 0;
                }

                var rows = shell.ViewModel.Workspace.Rows;
                if (hover + 1 >= args.Length || !int.TryParse(args[hover + 1], out int index) || index < 0 || index >= rows.Count)
                {
                    Console.WriteLine("--hover-row takes the number of a Workspace row:");
                    for (int i = 0; i < rows.Count; i++) Console.WriteLine("  " + i + "  " + rows[i].Name);
                    return 1;
                }

                shell.ViewModel.Workspace.ShowDetail(rows[index].Key);
                Settle(shell);
                Popup? card = Descendants<Popup>(shell).FirstOrDefault(p => p.Name == "DetailPopup");
                if (card == null || !shell.ViewModel.Workspace.Detail.IsOpen || !(card.Child is FrameworkElement content))
                {
                    Console.WriteLine("Row " + index + " has no detail card.");
                    return 1;
                }

                Console.WriteLine(shell.ViewModel.Workspace.Detail.Title);
                foreach (DetailLine line in shell.ViewModel.Workspace.Detail.Lines) Console.WriteLine("  " + line.Label.PadRight(14) + line.Value);
                Save(content, png);
                shell.ViewModel.Workspace.HideDetail();
                return 0;
            }
            finally
            {
                window.Close();
            }
        }

        /// <summary>Every device icon at three times its size on the page's own background, so its drawing can be judged.</summary>
        private static int Icons(string png)
        {
            var sheet = new WrapPanel { Width = 720, Background = new SolidColorBrush(Color.FromRgb(0x15, 0x1A, 0x21)) };
            var line = new SolidColorBrush(Color.FromRgb(0x9A, 0xA6, 0xB5));
            foreach (ItemIcon icon in Enum.GetValues(typeof(ItemIcon)).Cast<ItemIcon>().Where(i => i != ItemIcon.None))
            {
                var cell = new StackPanel { Width = 120, Margin = new Thickness(0, 14, 0, 14) };
                foreach (double size in new[] { 54.0, 18.0 })
                {
                    var canvas = new Canvas { Width = 24, Height = 24 };
                    canvas.Children.Add(new System.Windows.Shapes.Path
                    {
                        Data = DeviceIcons.For(icon),
                        Stroke = line,
                        StrokeThickness = 1.7,
                        StrokeStartLineCap = PenLineCap.Round,
                        StrokeEndLineCap = PenLineCap.Round,
                        StrokeLineJoin = PenLineJoin.Round,
                    });
                    cell.Children.Add(new Viewbox { Width = size, Height = size, Child = canvas, Margin = new Thickness(0, 0, 0, 8) });
                }

                cell.Children.Add(new TextBlock { Text = icon.ToString(), Foreground = line, FontSize = 13, HorizontalAlignment = HorizontalAlignment.Center });
                sheet.Children.Add(cell);
            }

            sheet.Measure(new Size(720, double.PositiveInfinity));
            sheet.Arrange(new Rect(sheet.DesiredSize));
            sheet.UpdateLayout();
            Save(sheet, png);
            return 0;
        }

        private static void Settle(Visual visual)
        {
            Pump(visual);
            System.Threading.Thread.Sleep(300);
            Pump(visual);
        }

        private static void Pump(Visual visual) => visual.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);

        private static void Save(FrameworkElement visual, string png)
        {
            var bitmap = new RenderTargetBitmap((int)Math.Ceiling(visual.ActualWidth), (int)Math.Ceiling(visual.ActualHeight), 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(visual);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            string path = System.IO.Path.GetFullPath(png);
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!);
            using (var stream = File.Create(path)) encoder.Save(stream);
            Console.WriteLine("Wrote " + path);
        }

        private static IEnumerable<T> Descendants<T>(DependencyObject root)
            where T : DependencyObject
        {
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            {
                DependencyObject child = VisualTreeHelper.GetChild(root, i);
                if (child is T match) yield return match;
                foreach (T deeper in Descendants<T>(child)) yield return deeper;
            }
        }
    }
}
