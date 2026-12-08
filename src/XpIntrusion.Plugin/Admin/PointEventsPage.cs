using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using XpIntrusion.Core.Config;
using XpIntrusion.Core.Model;

namespace XpIntrusion.Plugin.Admin
{
    /// <summary>
    /// The Point Events page for one panel, in the Management Client (Rules and Events, Intrusion Events): which
    /// points keep their Faulted and Restored events, and what kind of device each is. A plain WinForms page in the
    /// Management Client's own light look; it knows nothing about XProtect, so it can be drawn without it.
    /// </summary>
    internal sealed class PointEventsPage : UserControl
    {
        private const string MotionOnly = "Motion Detectors";
        private const string AllPoints = "All Points";

        private readonly Label _title = new Label { AutoSize = true, Margin = new Padding(0, 0, 0, 6) };
        private readonly Label _about = new Label
        {
            AutoSize = true,
            MaximumSize = new Size(900, 0),
            Margin = new Padding(0, 0, 0, 10),
            Text = "Faulted and Restored events are kept, shown in Activity and sent to XProtect only for the points ticked here. "
                + "Motion detectors start unticked: they fault each time someone walks past while the area is disarmed. "
                + "Alarms, troubles and bypasses are always kept.",
        };

        private readonly ComboBox _show = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 150, Margin = new Padding(6, 3, 18, 3) };
        private readonly TextBox _find = new TextBox { Width = 220, Margin = new Padding(6, 3, 3, 3) };
        private readonly Button _tickAll = new Button { Text = "Tick All Shown", AutoSize = true, Margin = new Padding(6, 1, 0, 1) };
        private readonly Button _untickAll = new Button { Text = "Untick All Shown", AutoSize = true, Margin = new Padding(6, 1, 0, 1) };
        private readonly SizableGrid _grid = new SizableGrid();
        private readonly Label _count = new Label { AutoSize = true, Margin = new Padding(0, 8, 0, 0), ForeColor = Color.FromArgb(90, 90, 90) };
        private readonly Label _notice = new Label { AutoSize = true, MaximumSize = new Size(900, 0), Margin = new Padding(0, 6, 0, 0), ForeColor = Color.FromArgb(160, 60, 30), Visible = false };

        private readonly DataGridViewCheckBoxColumn _eventsColumn = new DataGridViewCheckBoxColumn { HeaderText = "Events", Width = 70, MinimumWidth = 50, SortMode = DataGridViewColumnSortMode.NotSortable };
        private readonly DataGridViewTextBoxColumn _pointColumn = new DataGridViewTextBoxColumn { HeaderText = "Point", Width = 70, MinimumWidth = 44, ReadOnly = true, SortMode = DataGridViewColumnSortMode.NotSortable };
        private readonly DataGridViewTextBoxColumn _nameColumn = new DataGridViewTextBoxColumn { HeaderText = "Name", Width = 320, MinimumWidth = 120, ReadOnly = true, SortMode = DataGridViewColumnSortMode.NotSortable };
        private readonly DataGridViewTextBoxColumn _areaColumn = new DataGridViewTextBoxColumn { HeaderText = "Area", Width = 220, MinimumWidth = 80, ReadOnly = true, SortMode = DataGridViewColumnSortMode.NotSortable };
        private readonly DataGridViewComboBoxColumn _kindColumn = new DataGridViewComboBoxColumn
        {
            HeaderText = "Device Type",
            Width = 170,
            MinimumWidth = 100,
            FlatStyle = FlatStyle.Flat,
            DisplayStyle = DataGridViewComboBoxDisplayStyle.DropDownButton,
            SortMode = DataGridViewColumnSortMode.NotSortable,
        };

        private List<PointEventRow> _rows = new List<PointEventRow>();
        private bool _filling;

        public PointEventsPage()
        {
            Font = SystemFonts.MessageBoxFont;
            BackColor = Color.White;
            Dock = DockStyle.Fill;
            _title.Font = new Font(Font.FontFamily, 13f);
            _title.Text = "Point Events";

            _show.Items.AddRange(new object[] { MotionOnly, AllPoints });
            _show.SelectedIndex = 0;
            _show.SelectedIndexChanged += (s, e) => ShowRows();
            _find.TextChanged += (s, e) => ShowRows();
            _tickAll.Click += (s, e) => TickShown(true);
            _untickAll.Click += (s, e) => TickShown(false);

            foreach (PointKind kind in PointKinds.All) _kindColumn.Items.Add(PointKinds.Name(kind));
            BuildGrid();

            var filters = new TableLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, ColumnCount = 6, Margin = new Padding(0, 0, 0, 8) };
            filters.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            filters.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            filters.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            filters.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            filters.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            filters.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            var findBox = new FlowLayoutPanel { AutoSize = true, Margin = Padding.Empty, WrapContents = false };
            findBox.Controls.Add(new Label { Text = "Find", AutoSize = true, Margin = new Padding(0, 6, 0, 0) });
            findBox.Controls.Add(_find);
            filters.Controls.Add(new Label { Text = "Show", AutoSize = true, Margin = new Padding(0, 6, 0, 0) }, 0, 0);
            filters.Controls.Add(_show, 1, 0);
            filters.Controls.Add(findBox, 2, 0);
            filters.Controls.Add(_tickAll, 4, 0);
            filters.Controls.Add(_untickAll, 5, 0);

            var unticked = new Panel { AutoSize = true, Dock = DockStyle.Fill, BackColor = Color.FromArgb(247, 249, 252), Padding = new Padding(12, 10, 12, 10), Margin = new Padding(0, 12, 0, 0), BorderStyle = BorderStyle.FixedSingle };
            var untickedTitle = new Label { AutoSize = true, Text = "Unticked means, for that point", Margin = new Padding(0, 0, 0, 4) };
            untickedTitle.Font = new Font(Font, FontStyle.Bold);
            var untickedText = new Label
            {
                AutoSize = true,
                MaximumSize = new Size(880, 0),
                Margin = Padding.Empty,
                Text = "\u00B7 Its Faulted and Restored events are not kept: not in Activity, not in reports." + Environment.NewLine
                    + "\u00B7 They are not sent to XProtect, so no rule, alarm definition or Point Video cell reacts to them, and its cameras don't start recording for them." + Environment.NewLine
                    + "\u00B7 The Smart Client's Workspace and Smart Maps still show it Faulted while it is." + Environment.NewLine
                    + "\u00B7 A Restored that ends an alarm, a trouble or a bypass is always kept, so the panel clearing an alarm still closes it in XProtect.",
            };
            var untickedLines = new TableLayoutPanel { AutoSize = true, ColumnCount = 1, Dock = DockStyle.Fill, Margin = Padding.Empty, BackColor = Color.Transparent };
            untickedLines.Controls.Add(untickedTitle);
            untickedLines.Controls.Add(untickedText);
            unticked.Controls.Add(untickedLines);

            var footer = new Label
            {
                AutoSize = true,
                MaximumSize = new Size(900, 0),
                Margin = new Padding(0, 10, 0, 0),
                ForeColor = Color.FromArgb(90, 90, 90),
                Text = "Saved with the Management Client's Save button, and kept on the Event Server for every client. Changing it takes the Configure permission (Roles, Intrusion).",
            };

            var page = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, Padding = new Padding(16, 14, 16, 12), BackColor = Color.White };
            page.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            page.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            page.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            page.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            page.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            page.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            page.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            page.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            page.Controls.Add(_title, 0, 0);
            page.Controls.Add(_about, 0, 1);
            page.Controls.Add(filters, 0, 2);
            page.Controls.Add(_grid, 0, 3);
            page.Controls.Add(_count, 0, 4);
            page.Controls.Add(_notice, 0, 5);
            page.Controls.Add(unticked, 0, 6);
            page.Controls.Add(footer, 0, 7);
            Controls.Add(page);
        }

        /// <summary>Raised when the operator ticks, unticks or changes a device type: the Management Client's Save comes alive.</summary>
        public event EventHandler? Changed;

        /// <summary>Whether anything was changed on the page since it was filled.</summary>
        public bool HasChanges => _rows.Any(r => r.IsChanged);

        /// <summary>Fills the page for a panel. A notice says what stands in the way (the Event Server not answering, the panel unknown).</summary>
        public void Fill(string panelName, PanelState? panel, ThingSettings settings, string notice)
        {
            _title.Text = "Point Events" + (string.IsNullOrEmpty(panelName) ? string.Empty : " \u00B7 " + panelName);
            _rows = panel == null ? new List<PointEventRow>() : PointEventRows.For(panel, settings);
            Notice = notice;
            ShowRows();
        }

        /// <summary>Empties the page.</summary>
        public void Clear() => Fill(string.Empty, null, ThingSettings.Empty, string.Empty);

        /// <summary>What saving sends: the points changed on the page, each as its whole setting.</summary>
        public List<KeyValuePair<string, ThingSetting>> Changes(ThingSettings current) => PointEventRows.Changes(_rows, current);

        /// <summary>One line in colour under the list: what went wrong, or what stands in the way. Empty hides it.</summary>
        public string Notice
        {
            get => _notice.Text;
            set
            {
                _notice.Text = value ?? string.Empty;
                _notice.Visible = _notice.Text.Length > 0;
            }
        }

        /// <summary>Shows the motion detectors, every one of them: from the Recording Rules tab's motion detectors line.</summary>
        public void ShowMotionDetectors()
        {
            _find.Text = string.Empty;
            _show.SelectedItem = MotionOnly;
        }

        /// <summary>For drawing the page without XProtect: show every point rather than the motion detectors only.</summary>
        public void ShowAllPoints() => _show.SelectedItem = AllPoints;

        private void BuildGrid()
        {
            _grid.Dock = DockStyle.Fill;
            _grid.AllowUserToAddRows = false;
            _grid.AllowUserToDeleteRows = false;
            _grid.AllowUserToResizeRows = false;
            _grid.RowHeadersVisible = false;
            _grid.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
            _grid.MultiSelect = true;
            _grid.BackgroundColor = Color.White;
            _grid.BorderStyle = BorderStyle.FixedSingle;
            _grid.GridColor = Color.FromArgb(237, 237, 237);
            _grid.CellBorderStyle = DataGridViewCellBorderStyle.SingleHorizontal;
            _grid.ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.DisableResizing;
            _grid.ColumnHeadersHeight = 26;
            _grid.RowTemplate.Height = 26;
            _grid.MinimumSize = new Size(0, 160);
            _grid.EditMode = DataGridViewEditMode.EditOnEnter;
            _grid.DefaultCellStyle.SelectionBackColor = Color.FromArgb(229, 241, 251);
            _grid.DefaultCellStyle.SelectionForeColor = Color.Black;
            _grid.Columns.AddRange(_eventsColumn, _pointColumn, _nameColumn, _areaColumn, _kindColumn);
            _grid.FillColumn = _nameColumn;

            // A tick takes effect at once, not when the cell is left.
            _grid.CurrentCellDirtyStateChanged += (s, e) =>
            {
                if (_grid.IsCurrentCellDirty) _grid.CommitEdit(DataGridViewDataErrorContexts.Commit);
            };
            _grid.CellValueChanged += OnCellChanged;
            _grid.DataError += (s, e) => e.ThrowException = false;
        }

        private void ShowRows()
        {
            bool motion = Equals(_show.SelectedItem, MotionOnly);
            List<PointEventRow> shown = PointEventRows.Shown(_rows, motion, _find.Text);
            _filling = true;
            try
            {
                _grid.Rows.Clear();
                foreach (PointEventRow row in shown)
                {
                    int index = _grid.Rows.Add(row.Kept, row.PointText, row.Name, row.AreaText, PointKinds.Name(row.Kind));
                    _grid.Rows[index].Tag = row;
                }
            }
            finally
            {
                _filling = false;
            }

            _count.Text = PointEventRows.Count(shown, motion)
                + (motion && _rows.Count > 0 ? ". Show All Points to switch events for any other point, or to set a point's Device Type when its name does not say it." : ".");
        }

        private void OnCellChanged(object? sender, DataGridViewCellEventArgs e)
        {
            if (_filling || e.RowIndex < 0 || !(_grid.Rows[e.RowIndex].Tag is PointEventRow row)) return;
            DataGridViewRow line = _grid.Rows[e.RowIndex];
            if (e.ColumnIndex == _eventsColumn.Index)
            {
                row.SetKept(line.Cells[_eventsColumn.Index].Value is bool on && on);
            }
            else if (e.ColumnIndex == _kindColumn.Index)
            {
                string? name = line.Cells[_kindColumn.Index].Value as string;
                PointKind kind = PointKinds.All.FirstOrDefault(k => PointKinds.Name(k) == name);
                if (name != null) row.SetKind(kind);

                // A box left to the default follows the new kind of device.
                _filling = true;
                try
                {
                    line.Cells[_eventsColumn.Index].Value = row.Kept;
                }
                finally
                {
                    _filling = false;
                }
            }
            else
            {
                return;
            }

            UpdateCount();
            Changed?.Invoke(this, EventArgs.Empty);
        }

        private void TickShown(bool on)
        {
            bool any = false;
            _filling = true;
            try
            {
                foreach (DataGridViewRow line in _grid.Rows)
                {
                    if (!(line.Tag is PointEventRow row) || row.Kept == on) continue;
                    row.SetKept(on);
                    line.Cells[_eventsColumn.Index].Value = on;
                    any = true;
                }
            }
            finally
            {
                _filling = false;
            }

            if (!any) return;
            UpdateCount();
            Changed?.Invoke(this, EventArgs.Empty);
        }

        private void UpdateCount()
        {
            bool motion = Equals(_show.SelectedItem, MotionOnly);
            List<PointEventRow> shown = _grid.Rows.Cast<DataGridViewRow>().Select(l => l.Tag).OfType<PointEventRow>().ToList();
            string rest = _count.Text.Contains(". ") ? _count.Text.Substring(_count.Text.IndexOf(". ", StringComparison.Ordinal)) : ".";
            _count.Text = PointEventRows.Count(shown, motion) + rest;
        }
    }
}
