using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using XpIntrusion.Core.Reports;
using XpIntrusion.Ui.ViewModels;

namespace XpIntrusion.Ui.Views
{
    public partial class ReportsView : UserControl
    {
        /// <summary>The most lines of a fuller table that are laid out on the page. Export CSV and Print have them all.</summary>
        public const int MostDetailRows = 200;

        private ReportsViewModel? _watched;
        private ReportTable? _shown;

        public ReportsView()
        {
            InitializeComponent();
            DataContextChanged += (s, e) => Watch(e.NewValue as ReportsViewModel);
            Unloaded += (s, e) => Watch(null);
            Loaded += (s, e) => Watch(DataContext as ReportsViewModel);
        }

        /// <summary>Told when something fails that the page carries on without. Set by whoever hosts the screens, who writes it to a log.</summary>
        public Action<string>? Log { get; set; }

        /// <summary>Saves the report on screen as a file a spreadsheet opens, where the operator chooses.</summary>
        private void OnExport(object sender, RoutedEventArgs e)
        {
            ExportError.Visibility = Visibility.Collapsed;
            if (!(DataContext is ReportsViewModel viewModel) || !viewModel.CanExport) return;

            try
            {
                var dialog = new Microsoft.Win32.SaveFileDialog
                {
                    Title = "Export Report",
                    FileName = viewModel.CsvFileName,
                    DefaultExt = ".csv",
                    Filter = "Comma-Separated Values (*.csv)|*.csv",
                    OverwritePrompt = true,
                };
                if (dialog.ShowDialog(Window.GetWindow(this)) != true) return;

                // With a byte order mark, so a spreadsheet reads names with accents and the "·" between them correctly.
                File.WriteAllText(dialog.FileName, viewModel.CsvText, new UTF8Encoding(true));
            }
            catch (Exception ex)
            {
                ExportError.Text = "The report could not be saved. " + ex.Message;
                ExportError.Visibility = Visibility.Visible;
                Log?.Invoke("A report could not be exported. " + ex);
            }
        }

        /// <summary>
        /// Prints the report on screen through the Windows print dialog, on whatever the operator
        /// chooses there: a printer, or a PDF with Microsoft Print to PDF.
        /// </summary>
        private void OnPrint(object sender, RoutedEventArgs e)
        {
            ExportError.Visibility = Visibility.Collapsed;
            if (!(DataContext is ReportsViewModel viewModel) || viewModel.Current == null) return;

            try
            {
                var dialog = new PrintDialog();
                if (dialog.ShowDialog() != true) return;

                // The page is made for the paper that was chosen, after it was chosen.
                var paper = new Size(dialog.PrintableAreaWidth, dialog.PrintableAreaHeight);
                if (double.IsNaN(paper.Width) || double.IsNaN(paper.Height) || paper.Width < 200 || paper.Height < 200) paper = ReportPrint.Letter;
                FlowDocument document = ReportPrint.Document(viewModel.Current, viewModel.AsTable, viewModel.PanelText, viewModel.UsesRange, DateTimeOffset.Now, paper);
                dialog.PrintDocument(((IDocumentPaginatorSource)document).DocumentPaginator, viewModel.Current.Name);
            }
            catch (Exception ex)
            {
                ExportError.Text = "The report could not be printed. " + ex.Message;
                ExportError.Visibility = Visibility.Visible;
                Log?.Invoke("A report could not be printed. " + ex);
            }
        }

        /// <summary>Follows the page's report, so its fuller table is laid out again whenever another report comes on screen.</summary>
        private void Watch(ReportsViewModel? viewModel)
        {
            if (ReferenceEquals(viewModel, _watched))
            {
                if (viewModel != null) ShowDetail(viewModel.Detail);
                return;
            }

            if (_watched != null) _watched.PropertyChanged -= OnReportChanged;
            _watched = viewModel;
            if (viewModel != null) viewModel.PropertyChanged += OnReportChanged;
            ShowDetail(viewModel?.Detail);
        }

        private void OnReportChanged(object? sender, PropertyChangedEventArgs e) => ShowDetail(_watched?.Detail);

        /// <summary>
        /// Lays the fuller table out: a heading line, then a line for each row. The column with the
        /// most to say takes the room the others leave and wraps; columns of numbers stand to the right.
        /// </summary>
        private void ShowDetail(ReportTable? table)
        {
            if (ReferenceEquals(table, _shown)) return;
            _shown = table;

            try
            {
                DetailGrid.Children.Clear();
                DetailGrid.ColumnDefinitions.Clear();
                DetailGrid.RowDefinitions.Clear();
                DetailMore.Visibility = Visibility.Collapsed;
                if (table == null || table.Headings.Count == 0) return;

                List<IReadOnlyList<string>> rows = table.Rows.Take(MostDetailRows).ToList();
                int columns = table.Headings.Count;
                int widest = ReportColumns.Widest(table.Headings, rows);
                bool[] numeric = ReportColumns.Numeric(table.Headings, rows);
                for (int c = 0; c < columns; c++)
                {
                    DetailGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = c == widest ? new GridLength(1, GridUnitType.Star) : GridLength.Auto });
                }

                var hover = (Brush)FindResource("Hover");
                var hairline = (Brush)FindResource("Hairline");
                var secondary = (Brush)FindResource("TextSecondary");

                void Line(int row, IReadOnlyList<string> cells, bool heading)
                {
                    DetailGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto, MinHeight = heading ? 44 : 42 });
                    var back = new Border
                    {
                        Background = heading ? hover : Brushes.Transparent,
                        BorderBrush = hairline,
                        BorderThickness = new Thickness(0, heading ? 0 : 1, 0, 0),
                    };
                    Grid.SetRow(back, row);
                    Grid.SetColumnSpan(back, columns);
                    DetailGrid.Children.Add(back);

                    for (int c = 0; c < columns; c++)
                    {
                        var text = new TextBlock
                        {
                            Text = c < cells.Count ? cells[c] : string.Empty,
                            Margin = new Thickness(16, 9, c == columns - 1 ? 16 : 4, 9),
                            VerticalAlignment = VerticalAlignment.Center,
                            HorizontalAlignment = numeric[c] ? HorizontalAlignment.Right : HorizontalAlignment.Left,
                            TextAlignment = numeric[c] ? TextAlignment.Right : TextAlignment.Left,
                            TextWrapping = TextWrapping.Wrap,
                            MaxWidth = c == widest ? double.PositiveInfinity : 260,
                        };
                        if (heading)
                        {
                            text.FontSize = 14;
                            text.FontWeight = FontWeights.Medium;
                            text.Foreground = secondary;
                        }

                        Grid.SetRow(text, row);
                        Grid.SetColumn(text, c);
                        DetailGrid.Children.Add(text);
                    }
                }

                Line(0, table.Headings, true);
                for (int r = 0; r < rows.Count; r++) Line(r + 1, rows[r], false);

                if (rows.Count == 0)
                {
                    DetailMore.Text = "There is nothing to list.";
                    DetailMore.Visibility = Visibility.Visible;
                }
                else if (table.Rows.Count > rows.Count)
                {
                    DetailMore.Text = "And " + (table.Rows.Count - rows.Count).ToString("N0", CultureInfo.InvariantCulture) + " More. Export CSV and Print have them all.";
                    DetailMore.Visibility = Visibility.Visible;
                }
            }
            catch (Exception ex)
            {
                // The page carries on without the table rather than fail as a whole.
                Log?.Invoke("A report's table could not be laid out. " + ex);
            }
        }
    }
}
