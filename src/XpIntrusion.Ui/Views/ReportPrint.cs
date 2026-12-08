using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using XpIntrusion.Core.Reports;

namespace XpIntrusion.Ui.Views
{
    /// <summary>
    /// A report as a page for paper: black on white, its name, what it covers, the large number, the
    /// sentence, the chart or the table that is on screen, and the note. It is a document that flows,
    /// so a long table carries on over as many pages as it needs. Through the Windows print dialog it
    /// goes to a printer, or to a PDF with Microsoft Print to PDF.
    /// </summary>
    public static class ReportPrint
    {
        /// <summary>A sheet of Letter paper at 96 to the inch, for where no printer has said how large its page is.</summary>
        public static readonly Size Letter = new Size(816, 1056);

        private const double Padding = 56;

        private static readonly Brush Ink = Brushes.Black;
        private static readonly Brush Soft = Frozen("#555555");
        private static readonly Brush Rule = Frozen("#C8C8C8");
        private static readonly Brush Mark = Frozen("#333333");

        /// <summary>The page's typeface: the screens' own, and Segoe UI where a printer cannot take it.</summary>
        public static FontFamily Font => new FontFamily("pack://application:,,,/XpIntrusion.Ui;component/Fonts/#Outfit, Segoe UI");

        /// <param name="asTable">Print the table, as when it is the table that is on screen. Otherwise the chart.</param>
        /// <param name="panel">The panel the report is for, as the page's panel choice names it.</param>
        /// <param name="coversTime">False for a report on how a panel is set up now: its days are then not printed.</param>
        /// <param name="page">The size of the paper's printable area.</param>
        public static FlowDocument Document(Report report, bool asTable, string panel, bool coversTime, DateTimeOffset printedAt, Size page)
        {
            if (report is null) throw new ArgumentNullException(nameof(report));

            double width = Math.Max(240, page.Width - 2 * Padding);
            var document = new FlowDocument
            {
                PageWidth = page.Width,
                PageHeight = page.Height,
                PagePadding = new Thickness(Padding),
                ColumnWidth = double.PositiveInfinity,
                Background = Brushes.White,
                Foreground = Ink,
                FontFamily = Font,
                FontSize = 12.5,
                TextAlignment = TextAlignment.Left,
                IsHyphenationEnabled = false,
            };

            Paragraph Line(string text, double size, FontWeight weight, Brush brush, double below) => new Paragraph(new Run(text))
            {
                FontSize = size,
                FontWeight = weight,
                Foreground = brush,
                Margin = new Thickness(0, 0, 0, below),
            };

            document.Blocks.Add(Line(report.Name, 22, FontWeights.SemiBold, Ink, 2));
            string days = report.From.ToString("MMM d, yyyy", CultureInfo.InvariantCulture) + " to " + report.To.ToString("MMM d, yyyy", CultureInfo.InvariantCulture);
            document.Blocks.Add(Line((coversTime ? days + " · " : string.Empty) + panel + " · Printed " + printedAt.ToString("MMM d, yyyy, h:mm tt", CultureInfo.InvariantCulture),
                11, FontWeights.Normal, Soft, 22));

            document.Blocks.Add(Line(report.Hero, 44, FontWeights.Light, Ink, 0));
            document.Blocks.Add(Line(report.Caption, 15, FontWeights.SemiBold, Ink, 4));
            if (report.Summary.Length > 0) document.Blocks.Add(Line(report.Summary, 12.5, FontWeights.Normal, Ink, 20));

            if (asTable)
            {
                document.Blocks.Add(report.Detail != null
                    ? Table(report.Detail.Headings, report.Detail.Rows)
                    : Table(new[] { report.LabelHeading, report.ValueHeading }, report.Bars.Select(b => (IReadOnlyList<string>)new[] { b.Label, b.ValueText }).ToList()));
            }
            else if (report.Form == ReportForm.Columns)
            {
                document.Blocks.Add(new BlockUIContainer(Columns(report, width)) { Margin = new Thickness(0, 0, 0, 18) });
            }
            else if (report.Bars.Count > 0)
            {
                document.Blocks.Add(new BlockUIContainer(Bars(report, width)) { Margin = new Thickness(0, 0, 0, 18) });
            }
            else
            {
                document.Blocks.Add(Line("There is nothing to draw for this time.", 12.5, FontWeights.Normal, Soft, 18));
            }

            if (report.Note.Length > 0) document.Blocks.Add(Line(report.Note, 10.5, FontWeights.Normal, Soft, 0));
            return document;
        }

        /// <summary>How many pages the document takes on its paper.</summary>
        public static int Pages(FlowDocument document)
        {
            DocumentPaginator paginator = ((IDocumentPaginatorSource)document).DocumentPaginator;
            paginator.ComputePageCount();
            return paginator.PageCount;
        }

        /// <summary>One page of the document as a picture, for looking at what would be printed without a printer.</summary>
        public static BitmapSource Picture(FlowDocument document, int page)
        {
            DocumentPaginator paginator = ((IDocumentPaginatorSource)document).DocumentPaginator;
            paginator.PageSize = new Size(document.PageWidth, document.PageHeight);
            DocumentPage sheet = paginator.GetPage(page);

            // The page's own picture has no paper under it, so it is drawn onto a white sheet.
            var visual = new DrawingVisual();
            using (DrawingContext context = visual.RenderOpen())
            {
                var area = new Rect(0, 0, document.PageWidth, document.PageHeight);
                context.DrawRectangle(Brushes.White, null, area);
                context.DrawRectangle(new VisualBrush(sheet.Visual) { Stretch = Stretch.None, AlignmentX = AlignmentX.Left, AlignmentY = AlignmentY.Top }, null, area);
            }

            var bitmap = new RenderTargetBitmap((int)Math.Ceiling(document.PageWidth), (int)Math.Ceiling(document.PageHeight), 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(visual);
            bitmap.Freeze();
            return bitmap;
        }

        /// <summary>Upright columns against a scale, with the first, middle and last column named underneath, as on screen.</summary>
        private static FrameworkElement Columns(Report report, double width)
        {
            double top = ReportScale.Top(report.Bars.Count == 0 ? 0 : report.Bars.Max(b => b.Value));
            string Scale(double value) => value.ToString("N0", CultureInfo.InvariantCulture);

            const double axis = 48, height = 200;
            var chart = new Grid { Width = width, Height = height + 24 };
            chart.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(axis) });
            chart.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            chart.RowDefinitions.Add(new RowDefinition { Height = new GridLength(height) });
            chart.RowDefinitions.Add(new RowDefinition { Height = new GridLength(24) });

            // The scale: a line at the top, the middle and the bottom, each with its number.
            var lines = new Canvas();
            foreach (double share in new[] { 0.0, 0.5, 1.0 })
            {
                double y = height * (1 - share);
                var line = new Rectangle { Width = width - axis, Height = 1, Fill = share == 0 ? Ink : Rule };
                Canvas.SetTop(line, y - (share == 0 ? 1 : 0));
                lines.Children.Add(line);

                var number = new TextBlock { Text = share == 0 ? "0" : Scale(top * share), FontSize = 10, Foreground = Soft, Width = axis - 8, TextAlignment = TextAlignment.Right };
                Canvas.SetLeft(number, -axis);
                Canvas.SetTop(number, Math.Max(0, Math.Min(height - 13, y - 7)));
                lines.Children.Add(number);
            }

            Grid.SetColumn(lines, 1);
            chart.Children.Add(lines);

            var columns = new UniformGrid { Rows = 1 };
            foreach (ReportBar bar in report.Bars)
            {
                double share = top <= 0 ? 0 : Math.Max(0, Math.Min(1, bar.Value / top));
                var cell = new Grid();
                cell.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1 - share, GridUnitType.Star) });
                cell.RowDefinitions.Add(new RowDefinition { Height = new GridLength(share, GridUnitType.Star) });
                var column = new Rectangle { Fill = Mark, Margin = new Thickness(1.5, 0, 1.5, 0), MaxWidth = 26 };
                Grid.SetRow(column, 1);
                cell.Children.Add(column);
                columns.Children.Add(cell);
            }

            Grid.SetColumn(columns, 1);
            chart.Children.Add(columns);

            var names = new Grid { Margin = new Thickness(0, 6, 0, 0) };
            TextBlock Name(string text, HorizontalAlignment where) => new TextBlock { Text = text, FontSize = 10, Foreground = Soft, HorizontalAlignment = where };
            if (report.Bars.Count > 0) names.Children.Add(Name(report.Bars[0].Label, HorizontalAlignment.Left));
            if (report.Bars.Count > 2) names.Children.Add(Name(report.Bars[report.Bars.Count / 2].Label, HorizontalAlignment.Center));
            if (report.Bars.Count > 1) names.Children.Add(Name(report.Bars[report.Bars.Count - 1].Label, HorizontalAlignment.Right));
            Grid.SetColumn(names, 1);
            Grid.SetRow(names, 1);
            chart.Children.Add(names);
            return chart;
        }

        /// <summary>One bar across for each thing counted, with its value at the end of the bar.</summary>
        private static FrameworkElement Bars(Report report, double width)
        {
            double peak = report.Peak;
            var chart = new StackPanel { Width = width };
            foreach (ReportBar bar in report.Bars)
            {
                double share = Math.Max(0, Math.Min(1, bar.Value / peak));
                var row = new Grid { MinHeight = 26 };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Min(300, width * 0.42)) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.Children.Add(new TextBlock { Text = bar.Label, FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0) });

                var across = new Grid { VerticalAlignment = VerticalAlignment.Center };
                across.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(share, GridUnitType.Star) });
                across.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                across.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1 - share, GridUnitType.Star) });
                across.Children.Add(new Rectangle { Height = 9, MinWidth = 2, Fill = Mark });
                var value = new TextBlock { Text = bar.ValueText, FontSize = 12, FontWeight = FontWeights.SemiBold, Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
                Grid.SetColumn(value, 1);
                across.Children.Add(value);
                Grid.SetColumn(across, 1);
                row.Children.Add(across);

                chart.Children.Add(new Border { BorderBrush = Rule, BorderThickness = new Thickness(0, 1, 0, 0), Child = row });
            }

            return chart;
        }

        /// <summary>A table that breaks across pages. Columns get room by how much they have to say; numbers stand to the right.</summary>
        private static Table Table(IReadOnlyList<string> headings, IReadOnlyList<IReadOnlyList<string>> rows)
        {
            var table = new Table { CellSpacing = 0, Margin = new Thickness(0, 0, 0, 18), FontSize = 11.5 };
            bool[] numeric = ReportColumns.Numeric(headings, rows);
            double[] weights = ReportColumns.Weights(headings, rows);
            for (int c = 0; c < headings.Count; c++) table.Columns.Add(new TableColumn { Width = new GridLength(weights[c], GridUnitType.Star) });

            TableCell Cell(string text, int column, bool heading) => new TableCell(new Paragraph(new Run(text)) { Margin = new Thickness(0) })
            {
                Padding = new Thickness(column == 0 ? 0 : 8, 5, 0, 5),
                BorderBrush = heading ? Ink : Rule,
                BorderThickness = new Thickness(0, 0, 0, 1),
                FontWeight = heading ? FontWeights.SemiBold : FontWeights.Normal,
                TextAlignment = numeric[column] ? TextAlignment.Right : TextAlignment.Left,
            };

            var head = new TableRowGroup();
            var first = new TableRow();
            for (int c = 0; c < headings.Count; c++) first.Cells.Add(Cell(headings[c], c, true));
            head.Rows.Add(first);
            table.RowGroups.Add(head);

            var body = new TableRowGroup();
            foreach (IReadOnlyList<string> row in rows)
            {
                var line = new TableRow();
                for (int c = 0; c < headings.Count; c++) line.Cells.Add(Cell(c < row.Count ? row[c] : string.Empty, c, false));
                body.Rows.Add(line);
            }

            table.RowGroups.Add(body);
            return table;
        }

        private static Brush Frozen(string color)
        {
            var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(color));
            brush.Freeze();
            return brush;
        }
    }

    /// <summary>How the columns of a report's table are given room, on screen and on paper alike.</summary>
    public static class ReportColumns
    {
        /// <summary>True for a column whose every cell is a number, which then stands to the right. A column without cells is not.</summary>
        public static bool[] Numeric(IReadOnlyList<string> headings, IReadOnlyList<IReadOnlyList<string>> rows)
        {
            var numeric = new bool[headings.Count];
            for (int c = 0; c < headings.Count; c++)
            {
                numeric[c] = c > 0 && rows.Count > 0 && rows.All(r => c < r.Count
                    && double.TryParse(r[c], NumberStyles.Number, CultureInfo.InvariantCulture, out _));
            }

            return numeric;
        }

        /// <summary>The widest of a column's texts, heading included, in characters.</summary>
        public static int[] Longest(IReadOnlyList<string> headings, IReadOnlyList<IReadOnlyList<string>> rows)
        {
            var longest = new int[headings.Count];
            for (int c = 0; c < headings.Count; c++)
            {
                longest[c] = headings[c].Length;
                foreach (IReadOnlyList<string> row in rows)
                {
                    if (c < row.Count && row[c].Length > longest[c]) longest[c] = row[c].Length;
                }
            }

            return longest;
        }

        /// <summary>The column with the most to say: the one that takes the room the others leave, and wraps.</summary>
        public static int Widest(IReadOnlyList<string> headings, IReadOnlyList<IReadOnlyList<string>> rows)
        {
            int[] longest = Longest(headings, rows);
            int widest = 0;
            for (int c = 1; c < longest.Length; c++)
            {
                if (longest[c] > longest[widest]) widest = c;
            }

            return widest;
        }

        /// <summary>A share of the page's width for each column, by how much it has to say, within reason.</summary>
        public static double[] Weights(IReadOnlyList<string> headings, IReadOnlyList<IReadOnlyList<string>> rows) =>
            Longest(headings, rows).Select(n => (double)Math.Max(7, Math.Min(44, n + 2))).ToArray();
    }
}
