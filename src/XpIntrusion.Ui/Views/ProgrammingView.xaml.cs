using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Threading;
using XpIntrusion.Core.Programming;
using XpIntrusion.Ui.ViewModels;

namespace XpIntrusion.Ui.Views
{
    /// <summary>
    /// The programming tables. The grid's columns change with the table on screen, so they are made here from
    /// the view model's columns. Keys: Ctrl+Tab / Ctrl+Shift+Tab between tables, Tab between cells, Enter or
    /// F2 to edit, Esc to cancel, Ctrl+D to fill down, Ctrl+V to paste from a spreadsheet.
    /// </summary>
    public partial class ProgrammingView : UserControl
    {
        private const string Ns = "xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml'";
        private readonly Dictionary<DataGridColumn, int> _columnIndex = new Dictionary<DataGridColumn, int>();
        private ProgrammingViewModel? _viewModel;
        private bool _editing;

        public ProgrammingView()
        {
            InitializeComponent();
            DataContextChanged += (s, e) => Attach(e.NewValue as ProgrammingViewModel);
            PreviewKeyDown += OnPageKeyDown;
        }

        private void Attach(ProgrammingViewModel? viewModel)
        {
            if (_viewModel != null)
            {
                _viewModel.PropertyChanged -= OnViewModelChanged;
                _viewModel.Editor.PropertyChanged -= OnEditorChanged;
            }

            _viewModel = viewModel;
            if (_viewModel != null)
            {
                _viewModel.PropertyChanged += OnViewModelChanged;
                _viewModel.Editor.PropertyChanged += OnEditorChanged;
            }

            BuildColumns();
        }

        private void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(ProgrammingViewModel.Columns) || string.IsNullOrEmpty(e.PropertyName)) BuildColumns();
        }

        private void OnEditorChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName != nameof(CellEditorViewModel.IsOpen) || _viewModel == null) return;

            // The passcode boxes start empty every time and are emptied when the box closes.
            Secret1.Clear();
            Secret2.Clear();
            if (_viewModel.Editor.IsOpen)
            {
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    if (_viewModel.Editor.IsSecret) Secret1.Focus();
                }), DispatcherPriority.Input);
            }
            else
            {
                Dispatcher.BeginInvoke(new Action(() => Grid.Focus()), DispatcherPriority.Input);
            }
        }

        private void OnSecretChanged(object sender, RoutedEventArgs e) => _viewModel?.Editor.SetSecret(Secret1.Password, Secret2.Password);

        /// <summary>Makes the grid's columns for the table on screen: the row number, then one per column.</summary>
        private void BuildColumns()
        {
            Grid.Columns.Clear();
            _columnIndex.Clear();
            if (_viewModel == null) return;

            var number = new DataGridTemplateColumn
            {
                Header = _viewModel.RowLabel,
                Width = 74,
                IsReadOnly = true,
                CellTemplate = MakeTemplate(
                    "<DataTemplate " + Ns + "><DockPanel Margin='9,0'>" +
                    "<TextBlock DockPanel.Dock='Right' Text='{Binding NumberNote}' FontSize='10.5' Foreground='#A9D2FF' VerticalAlignment='Center' />" +
                    "<TextBlock Text='{Binding NumberText}' Foreground='#9AA6B5' VerticalAlignment='Center' /></DockPanel></DataTemplate>"),
                ClipboardContentBinding = new Binding("NumberText"),
            };
            Grid.Columns.Add(number);

            foreach (ProgrammingColumnViewModel column in _viewModel.Columns)
            {
                string cell = "Cells[" + column.Index + "]";
                var header = new StackPanel { Orientation = Orientation.Horizontal, ToolTip = column.IsLocked ? column.LockTip : null };
                header.Children.Add(new TextBlock { Text = column.Header, VerticalAlignment = VerticalAlignment.Center });
                if (column.IsLocked)
                {
                    header.Children.Add(new System.Windows.Shapes.Path
                    {
                        Data = (Geometry)FindResource("LockGlyph"),
                        Stroke = (Brush)FindResource("TextTertiary"),
                        StrokeThickness = 1.3,
                        Width = 10,
                        Height = 11,
                        Stretch = Stretch.Uniform,
                        Margin = new Thickness(6, 0, 0, 0),
                        VerticalAlignment = VerticalAlignment.Center,
                    });
                }

                var gridColumn = new DataGridTemplateColumn
                {
                    Header = header,
                    Width = column.Width,
                    MinWidth = 60,
                    // Locked columns are not read-only to the grid: an edit is asked for and refused in OnBeginningEdit,
                    // so the status line can say where the value is set.
                    IsReadOnly = false,
                    CellTemplate = MakeTemplate(
                        "<DataTemplate " + Ns + ">" +
                        "<Border Background='{Binding " + cell + ".Background}' BorderBrush='{Binding " + cell + ".ProblemBrush}' BorderThickness='0,0,0,2' Padding='9,0' ToolTip='{Binding " + cell + ".Tip}'>" +
                        "<TextBlock Text='{Binding " + cell + ".Display}' Foreground='{Binding " + cell + ".Foreground}' TextTrimming='CharacterEllipsis' VerticalAlignment='Center' />" +
                        "</Border></DataTemplate>"),
                    ClipboardContentBinding = new Binding(cell + ".Display"),
                };

                if (!column.IsLocked && !column.UsesEditor)
                {
                    gridColumn.CellEditingTemplate = column.UsesChoices
                        ? MakeTemplate(
                            "<DataTemplate " + Ns + "><ComboBox ItemsSource='{Binding " + cell + ".Options}' DisplayMemberPath='Label' SelectedValuePath='Value' " +
                            "SelectedValue='{Binding " + cell + ".Value, Mode=OneWay}' Style='{DynamicResource SmallSelect}' ItemContainerStyle='{DynamicResource SelectItem}' " +
                            "Height='28' MinWidth='60' /></DataTemplate>")
                        : MakeTemplate(
                            "<DataTemplate " + Ns + "><TextBox Text='{Binding " + cell + ".EditText, Mode=OneWay}' FontSize='12.5' Padding='6,0' BorderThickness='0' " +
                            "VerticalContentAlignment='Center' Background='#0F1318' Foreground='#E6EAF0' CaretBrush='#E6EAF0' " +
                            (column.Column.MaxLength > 0 ? "MaxLength='" + column.Column.MaxLength + "' ToolTip='Up to " + column.Column.MaxLength + " characters' " : string.Empty) +
                            "/></DataTemplate>");
                }

                _columnIndex[gridColumn] = column.Index;
                Grid.Columns.Add(gridColumn);
            }
        }

        private static DataTemplate MakeTemplate(string xaml) => (DataTemplate)XamlReader.Parse(xaml);

        private ProgrammingCellViewModel? CellOf(object? item, DataGridColumn? column) =>
            item is ProgrammingRowViewModel row && column != null && _columnIndex.TryGetValue(column, out int i) && i < row.Cells.Count ? row.Cells[i] : null;

        private void OnBeginningEdit(object? sender, DataGridBeginningEditEventArgs e)
        {
            ProgrammingCellViewModel? cell = CellOf(e.Row.Item, e.Column);
            if (cell == null || _viewModel == null)
            {
                e.Cancel = true;
                return;
            }

            if (!_viewModel.CanChange(cell))
            {
                e.Cancel = true;
                return;
            }

            if (ProgrammingText.NeedsEditor(cell.Column))
            {
                e.Cancel = true;
                _viewModel.OpenEditor(cell);
                return;
            }

            _editing = true;
        }

        private void OnPreparingCellForEdit(object? sender, DataGridPreparingCellForEditEventArgs e)
        {
            // The editor's template is put in place on the next layout pass; it is focused then.
            FrameworkElement editing = e.EditingElement;
            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (Find<TextBox>(editing) is TextBox box)
                {
                    box.Focus();
                    box.SelectAll();
                }
                else if (Find<ComboBox>(editing) is ComboBox list)
                {
                    list.Focus();
                    list.IsDropDownOpen = true;
                }
            }), DispatcherPriority.Loaded);
        }

        private void OnCellEditEnding(object? sender, DataGridCellEditEndingEventArgs e)
        {
            _editing = false;
            if (e.EditAction != DataGridEditAction.Commit || _viewModel == null) return;
            ProgrammingCellViewModel? cell = CellOf(e.Row.Item, e.Column);
            if (cell == null) return;
            if (Find<TextBox>(e.EditingElement) is TextBox box) _viewModel.Commit(cell, box.Text);
            else if (Find<ComboBox>(e.EditingElement) is ComboBox list) _viewModel.CommitValue(cell, list.SelectedValue as string);
        }

        private void OnPageKeyDown(object? sender, KeyEventArgs e)
        {
            if (_viewModel == null || !_viewModel.IsTables || _viewModel.Editor.IsOpen || _viewModel.Review.IsOpen) return;
            bool ctrl = (Keyboard.Modifiers & ModifierKeys.Control) != 0;
            if (ctrl && e.Key == Key.Tab)
            {
                if (_editing) Grid.CommitEdit(DataGridEditingUnit.Cell, true);
                _viewModel.NextTab((Keyboard.Modifiers & ModifierKeys.Shift) != 0 ? -1 : 1);
                e.Handled = true;
                Dispatcher.BeginInvoke(new Action(FocusFirstCell), DispatcherPriority.Input);
            }
        }

        private void OnGridKeyDown(object? sender, KeyEventArgs e)
        {
            if (_viewModel == null || _editing) return;
            bool ctrl = (Keyboard.Modifiers & ModifierKeys.Control) != 0;

            if (e.Key == Key.Enter && !ctrl && Grid.CurrentCell.IsValid)
            {
                // Enter starts editing the current cell, as F2 does; Enter again (in the editor) keeps it.
                Grid.BeginEdit();
                e.Handled = true;
            }
            else if (ctrl && e.Key == Key.D)
            {
                _viewModel.FillDown(Grid.SelectedCells.Select(Position).Where(p => p.RowIndex >= 0 && p.ColumnIndex >= 0).ToList());
                e.Handled = true;
            }
            else if (ctrl && e.Key == Key.V)
            {
                string text = string.Empty;
                try
                {
                    if (Clipboard.ContainsText()) text = Clipboard.GetText();
                }
                catch (Exception)
                {
                    // The clipboard can be busy with another program; nothing is pasted then.
                }

                (int RowIndex, int ColumnIndex) at = Grid.CurrentCell.IsValid ? Position(Grid.CurrentCell) : (0, 0);
                if (text.Length > 0 && at.RowIndex >= 0) _viewModel.Paste(at.RowIndex, Math.Max(0, at.ColumnIndex), text);
                e.Handled = true;
            }
            else if (e.Key == Key.Delete && Grid.CurrentCell.IsValid && CellOf(Grid.CurrentCell.Item, Grid.CurrentCell.Column) is ProgrammingCellViewModel cell && cell.IsChanged)
            {
                // Delete puts a changed cell back to what the panel holds.
                _viewModel.Draft?.Revert(cell.Table, cell.Row, cell.Column.Key);
                e.Handled = true;
            }
        }

        private (int RowIndex, int ColumnIndex) Position(DataGridCellInfo info)
        {
            int row = _viewModel == null ? -1 : IndexOf(_viewModel.Rows, info.Item);
            int column = info.Column != null && _columnIndex.TryGetValue(info.Column, out int i) ? i : -1;
            return (row, column);
        }

        private static int IndexOf(IReadOnlyList<ProgrammingRowViewModel> rows, object item)
        {
            for (int i = 0; i < rows.Count; i++) if (ReferenceEquals(rows[i], item)) return i;
            return -1;
        }

        private void FocusFirstCell()
        {
            if (_viewModel == null || _viewModel.Rows.Count == 0 || Grid.Columns.Count < 2) return;
            Grid.CurrentCell = new DataGridCellInfo(_viewModel.Rows[0], Grid.Columns[1]);
            Grid.SelectedCells.Clear();
            Grid.SelectedCells.Add(Grid.CurrentCell);
            Grid.Focus();
        }

        private void OnRemoveRow(object sender, RoutedEventArgs e)
        {
            if (_viewModel == null) return;
            object? item = Grid.CurrentCell.IsValid ? Grid.CurrentCell.Item : Grid.SelectedCells.FirstOrDefault().Item;
            _viewModel.RemoveRow.Execute(item as ProgrammingRowViewModel);
        }

        private static T? Find<T>(DependencyObject? root) where T : DependencyObject
        {
            if (root == null) return null;
            if (root is T hit) return hit;
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            {
                if (Find<T>(VisualTreeHelper.GetChild(root, i)) is T found) return found;
            }

            return null;
        }
    }
}
