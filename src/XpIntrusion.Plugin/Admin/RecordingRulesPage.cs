using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Windows.Forms;
using XpIntrusion.Core.Config;
using XpIntrusion.Core.Events;
using XpIntrusion.Core.Model;
using XpIntrusion.Core.Recording;

namespace XpIntrusion.Plugin.Admin
{
    /// <summary>
    /// The Recording Rules tab in the Management Client (Rules and Events, Intrusion Events): one XProtect rule per kind
    /// of event, for every Intrusion panel, turned on and off and set here, saved with the Management Client's Save. The
    /// same table shows whichever panel is selected: the rules are for every panel. A plain WinForms page in the
    /// Management Client's own light look; it knows nothing about XProtect, so it can be drawn without it.
    /// </summary>
    internal sealed class RecordingRulesPage : UserControl
    {
        private readonly Label _title = new Label { AutoSize = true, Margin = new Padding(0, 0, 0, 6), Text = "Recording Rules · Every Intrusion Panel" };
        private readonly Label _about = new Label
        {
            AutoSize = true,
            MaximumSize = new Size(960, 0),
            Margin = new Padding(0, 0, 0, 10),
            Text = "One XProtect rule for each kind of event, for every Intrusion panel, under Rules and Events › Rules, named like "
                + "\"Intrusion: Record on Point Alarm\". Each records the cameras associated with the point, area or door the event came from.",
        };

        private readonly SizableGrid _grid = new SizableGrid();
        private readonly DataGridViewCheckBoxColumn _onColumn = new DataGridViewCheckBoxColumn { HeaderText = "Rule", Width = 50, MinimumWidth = 40, SortMode = DataGridViewColumnSortMode.NotSortable };
        private readonly DataGridViewTextBoxColumn _eventColumn = new DataGridViewTextBoxColumn { HeaderText = "Event", Width = 150, MinimumWidth = 90, ReadOnly = true, SortMode = DataGridViewColumnSortMode.NotSortable };
        private readonly DataGridViewComboBoxColumn _stopColumn = Combo("Stop", 200);
        private readonly DataGridViewComboBoxColumn _beforeColumn = Combo("Record Before", 120);
        private readonly DataGridViewComboBoxColumn _afterColumn = Combo("Then Keep Recording", 150);
        private readonly DataGridViewTextBoxColumn _appliesColumn = new DataGridViewTextBoxColumn { HeaderText = "Applies To", Width = 180, MinimumWidth = 90, ReadOnly = true, SortMode = DataGridViewColumnSortMode.NotSortable };
        private readonly DataGridViewButtonColumn _chooseColumn = new DataGridViewButtonColumn { HeaderText = string.Empty, Text = "Choose…", UseColumnTextForButtonValue = true, Width = 80, MinimumWidth = 70, FlatStyle = FlatStyle.System };
        private readonly DataGridViewTextBoxColumn _statusColumn = new DataGridViewTextBoxColumn { HeaderText = "In XProtect", Width = 190, MinimumWidth = 90, ReadOnly = true, SortMode = DataGridViewColumnSortMode.NotSortable };

        private readonly LinkLabel _motion = new LinkLabel { AutoSize = true, Margin = new Padding(0, 8, 0, 0), LinkBehavior = LinkBehavior.HoverUnderline };
        private readonly Label _follows = new Label
        {
            AutoSize = true,
            MaximumSize = new Size(960, 0),
            Margin = new Padding(0, 4, 0, 0),
            ForeColor = Color.FromArgb(90, 90, 90),
            Text = "Which points record follows Point Events (events off = no recording) and each point's associated cameras (no camera = nothing to record).",
        };

        private readonly Label _notice = new Label { AutoSize = true, MaximumSize = new Size(960, 0), Margin = new Padding(0, 6, 0, 0), ForeColor = Color.FromArgb(160, 60, 30), Visible = false };

        private List<RecordingChoice> _rows = new List<RecordingChoice>();
        private Dictionary<PanelEventKind, RecordingChoice> _inXProtect = new Dictionary<PanelEventKind, RecordingChoice>();
        private Dictionary<PanelEventKind, ExistingRule> _rules = new Dictionary<PanelEventKind, ExistingRule>();
        private SiteSnapshot _site = SiteSnapshot.Empty;
        private ThingSettings _settings = ThingSettings.Empty;
        private bool _filling;

        public RecordingRulesPage()
        {
            Font = SystemFonts.MessageBoxFont;
            BackColor = Color.White;
            Dock = DockStyle.Fill;
            _title.Font = new Font(Font.FontFamily, 13f);
            foreach (int seconds in RecordingRules.SecondsChoices)
            {
                _beforeColumn.Items.Add(RecordingRules.SecondsText(seconds));
                _afterColumn.Items.Add(RecordingRules.SecondsText(seconds));
            }

            BuildGrid();
            _motion.LinkClicked += (s, e) => MotionChosen?.Invoke(this, EventArgs.Empty);

            var box = new Panel { AutoSize = true, Dock = DockStyle.Fill, BackColor = Color.FromArgb(247, 249, 252), Padding = new Padding(12, 10, 12, 10), Margin = new Padding(0, 12, 0, 0), BorderStyle = BorderStyle.FixedSingle };
            var boxLines = new TableLayoutPanel { AutoSize = true, ColumnCount = 1, Dock = DockStyle.Fill, Margin = Padding.Empty, BackColor = Color.Transparent };
            var boxTitle = new Label { AutoSize = true, Text = "How these rules work", Margin = new Padding(0, 0, 0, 4) };
            boxTitle.Font = new Font(Font, FontStyle.Bold);
            boxLines.Controls.Add(boxTitle);
            boxLines.Controls.Add(new Label
            {
                AutoSize = true,
                MaximumSize = new Size(940, 0),
                Margin = Padding.Empty,
                Text = "· Stop: When It Restores waits for the same point or door to say it is over (Point Restored, Unbypassed, Door Locked); "
                    + "When the Area Is Disarmed waits for its area; After a Set Time records for the time under Then Keep Recording." + Environment.NewLine
                    + "· Applies To: every Intrusion panel, including ones added later, unless Choose… limits a rule to some panels, areas, points or doors." + Environment.NewLine
                    + "· Nothing changes in XProtect until the Management Client's Save. A rule turned off here is turned off under Rules, not deleted." + Environment.NewLine
                    + "· Changes made to these rules under Rules are kept; this page sets only what it shows. Once a rule is on, the plugin stops starting recording for that event by itself.",
            });
            box.Controls.Add(boxLines);

            var footer = new Label
            {
                AutoSize = true,
                MaximumSize = new Size(960, 0),
                Margin = new Padding(0, 10, 0, 0),
                ForeColor = Color.FromArgb(90, 90, 90),
                Text = "Saved with the Management Client's Save button, as the administrator signed in to it. The rules are the same whichever panel is selected.",
            };

            var page = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, Padding = new Padding(16, 14, 16, 12), BackColor = Color.White };
            page.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            page.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            page.RowStyles.Add(new RowStyle(SizeType.Absolute, 300));
            for (int i = 0; i < 5; i++) page.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            page.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            page.Controls.Add(_title, 0, 0);
            page.Controls.Add(_about, 0, 1);
            page.Controls.Add(_grid, 0, 2);
            page.Controls.Add(_motion, 0, 3);
            page.Controls.Add(_follows, 0, 4);
            page.Controls.Add(_notice, 0, 5);
            page.Controls.Add(box, 0, 6);
            page.Controls.Add(footer, 0, 7);
            Controls.Add(page);
        }

        /// <summary>Raised when something is changed on the page: the Management Client's Save comes alive.</summary>
        public event EventHandler? Changed;

        /// <summary>The motion detectors line was clicked: the Point Events tab should show them.</summary>
        public event EventHandler? MotionChosen;

        /// <summary>The rows as set on the page.</summary>
        public IReadOnlyList<RecordingChoice> Wanted => _rows;

        /// <summary>Where the rules can come from, as the Event Server said when the page was filled.</summary>
        public RecordingSources Sources { get; private set; } = RecordingSources.None;

        /// <summary>
        /// Whether saving would change anything in XProtect: a row set differently from what its rule says now, or a
        /// rule that is on here and not made yet (Point Alarm and Point Faulted, until they are first saved).
        /// </summary>
        public bool HasChanges => _rows.Any(Differs);

        /// <summary>One line in colour under the table: what went wrong, or what stands in the way. Empty hides it.</summary>
        public string Notice
        {
            get => _notice.Text;
            set
            {
                _notice.Text = value ?? string.Empty;
                _notice.Visible = _notice.Text.Length > 0;
            }
        }

        /// <summary>
        /// Fills the page: each kind of event as its rule says now, or as proposed where there is none, and the motion
        /// detectors' line from the panels and their Point Events settings.
        /// </summary>
        public void Fill(IReadOnlyList<ExistingRule> rules, RecordingSources sources, Guid accessPlugin, SiteSnapshot site, ThingSettings settings, string notice)
        {
            Sources = sources ?? RecordingSources.None;
            _site = site ?? SiteSnapshot.Empty;
            _settings = settings ?? ThingSettings.Empty;
            _rules = RecordingRulePlan.Ours(rules ?? Array.Empty<ExistingRule>()).ToDictionary(r => r.Key, r => r.Value);
            _inXProtect = _rules.ToDictionary(r => r.Key, r => RecordingRulePlan.Read(r.Key, r.Value, Sources, accessPlugin));
            _rows = RecordingRules.Kinds.Select(k => _inXProtect.TryGetValue(k, out RecordingChoice? now) ? now : RecordingRules.Default(k)).ToList();
            Notice = notice;
            ShowRows();
        }

        public void Clear() => Fill(Array.Empty<ExistingRule>(), RecordingSources.None, Guid.Empty, SiteSnapshot.Empty, ThingSettings.Empty, string.Empty);

        private bool Differs(RecordingChoice row) => _inXProtect.TryGetValue(row.Kind, out RecordingChoice? now) ? !row.SameAs(now) : row.On;

        private static DataGridViewComboBoxColumn Combo(string header, int width) => new DataGridViewComboBoxColumn
        {
            HeaderText = header,
            Width = width,
            MinimumWidth = 80,
            FlatStyle = FlatStyle.Flat,
            DisplayStyle = DataGridViewComboBoxDisplayStyle.DropDownButton,
            SortMode = DataGridViewColumnSortMode.NotSortable,
        };

        private void BuildGrid()
        {
            _grid.Dock = DockStyle.Fill;
            _grid.AllowUserToAddRows = false;
            _grid.AllowUserToDeleteRows = false;
            _grid.AllowUserToResizeRows = false;
            _grid.RowHeadersVisible = false;
            _grid.SelectionMode = DataGridViewSelectionMode.CellSelect;
            _grid.MultiSelect = false;
            _grid.BackgroundColor = Color.White;
            _grid.BorderStyle = BorderStyle.FixedSingle;
            _grid.GridColor = Color.FromArgb(237, 237, 237);
            _grid.CellBorderStyle = DataGridViewCellBorderStyle.SingleHorizontal;
            _grid.ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.DisableResizing;
            _grid.ColumnHeadersHeight = 26;
            _grid.RowTemplate.Height = 28;
            _grid.EditMode = DataGridViewEditMode.EditOnEnter;
            _grid.DefaultCellStyle.SelectionBackColor = Color.FromArgb(229, 241, 251);
            _grid.DefaultCellStyle.SelectionForeColor = Color.Black;
            _grid.Columns.AddRange(_onColumn, _eventColumn, _stopColumn, _beforeColumn, _afterColumn, _appliesColumn, _chooseColumn, _statusColumn);
            _grid.FillColumn = _appliesColumn;

            // A tick or a choice takes effect at once, not when the cell is left.
            _grid.CurrentCellDirtyStateChanged += (s, e) =>
            {
                if (_grid.IsCurrentCellDirty) _grid.CommitEdit(DataGridViewDataErrorContexts.Commit);
            };
            _grid.CellValueChanged += OnCellChanged;
            _grid.CellContentClick += OnChoose;
            _grid.DataError += (s, e) => e.ThrowException = false;
        }

        private void ShowRows()
        {
            _filling = true;
            try
            {
                _grid.Rows.Clear();
                foreach (RecordingChoice row in _rows)
                {
                    int index = _grid.Rows.Add();
                    DataGridViewRow line = _grid.Rows[index];
                    line.Tag = row.Kind;

                    // Each kind offers only the stops that make sense for it; a stop set otherwise under Rules is shown as such.
                    var stop = (DataGridViewComboBoxCell)line.Cells[_stopColumn.Index];
                    foreach (RecordingStop choice in RecordingRules.Stops(row.Kind)) stop.Items.Add(RecordingRules.StopText(row.Kind, choice));
                    if (row.Stop == RecordingStop.Other) stop.Items.Add(RecordingRules.StopText(RecordingStop.Other));
                    Seconds((DataGridViewComboBoxCell)line.Cells[_beforeColumn.Index], row.BeforeSeconds);
                    Seconds((DataGridViewComboBoxCell)line.Cells[_afterColumn.Index], row.AfterSeconds);
                    Show(line, row);
                }

                // Nothing starts out being edited: a cell in edit shows its editor, not its value.
                _grid.CurrentCell = null;
                _grid.ClearSelection();
            }
            finally
            {
                _filling = false;
            }

            ShowMotion();
        }

        /// <summary>A seconds list that also holds a value set otherwise under Rules.</summary>
        private static void Seconds(DataGridViewComboBoxCell cell, int seconds)
        {
            if (RecordingRules.SecondsChoices.Contains(seconds)) return;
            foreach (int s in RecordingRules.SecondsChoices) cell.Items.Add(RecordingRules.SecondsText(s));
            cell.Items.Add(RecordingRules.SecondsText(seconds));
        }

        private void Show(DataGridViewRow line, RecordingChoice row)
        {
            line.Cells[_onColumn.Index].Value = row.On;
            line.Cells[_eventColumn.Index].Value = RecordingRules.EventText(row.Kind);
            line.Cells[_stopColumn.Index].Value = RecordingRules.StopText(row.Kind, row.Stop);
            line.Cells[_beforeColumn.Index].Value = RecordingRules.SecondsText(row.BeforeSeconds);
            line.Cells[_afterColumn.Index].Value = RecordingRules.SecondsText(row.AfterSeconds);
            line.Cells[_appliesColumn.Index].Value = AppliesText(row);
            line.Cells[_statusColumn.Index].Value = Status(row);
            Color text = row.On ? Color.Black : Color.FromArgb(120, 120, 120);
            line.DefaultCellStyle.ForeColor = text;
            line.Cells[_statusColumn.Index].Style.ForeColor = Differs(row) ? Color.FromArgb(31, 111, 197) : Color.FromArgb(90, 90, 90);
        }

        /// <summary>
        /// "All Panels", or what a rule is limited to, named when it is a few ("Only P151", "Only Home, A2") and counted
        /// when it is more ("Only 2 Points, 1 Area"), so a rule kept for one point is plain to see.
        /// </summary>
        private string AppliesText(RecordingChoice row)
        {
            if (row.AllPanels) return "All Panels";
            if (row.AppliesTo.Count <= 3) return "Only " + string.Join(", ", row.AppliesTo.Select(ShortName));
            int points = 0, areas = 0, panels = 0, doors = 0, unlisted = 0;
            foreach (string unit in row.AppliesTo)
            {
                string[] parts = unit.Split(':');
                if (unit.StartsWith(AppliesTo.UnlistedPrefix, StringComparison.Ordinal)) unlisted++;
                else if (parts[0] == "a" && parts.Length == 4) points++;
                else if (parts[0] == "a") areas++;
                else if (parts[0] == "d") doors++;
                else panels++;
            }

            var said = new List<string>();
            if (panels > 0) said.Add(Count(panels, "Panel"));
            if (areas > 0) said.Add(Count(areas, "Area"));
            if (points > 0) said.Add(Count(points, "Point"));
            if (doors > 0) said.Add(Count(doors, "Door"));
            if (unlisted > 0) said.Add(Count(unlisted, "Part") + " Not Listed");
            return "Only " + string.Join(", ", said);
        }

        /// <summary>A part's short name: the panel's name, "A2", "P151", "D1", or that XProtect does not list it now.</summary>
        private string ShortName(string unit)
        {
            if (unit.StartsWith(AppliesTo.UnlistedPrefix, StringComparison.Ordinal)) return "1 Part Not Listed";
            string[] parts = unit.Split(':');
            if (parts.Length < 2) return unit;
            if (parts[0] == "p")
            {
                PanelState? panel = _site.Panels.FirstOrDefault(p => p.Id.ToString("N") == parts[1]);
                return panel?.Name ?? "1 Panel";
            }

            if (parts[0] == "d" && parts.Length == 3) return "D" + parts[2];
            if (parts[0] == "a" && parts.Length == 4) return "P" + parts[3];
            if (parts[0] == "a" && parts.Length == 3) return "A" + parts[2];
            return unit;
        }

        private static string Count(int n, string what) => n.ToString(CultureInfo.InvariantCulture) + " " + what + (n == 1 ? string.Empty : "s");

        /// <summary>What XProtect has now, and whether saving changes it.</summary>
        private string Status(RecordingChoice row)
        {
            bool made = _rules.TryGetValue(row.Kind, out ExistingRule? rule);
            if (!made) return row.On ? "Made When You Save" : "Not Made";
            if (Differs(row)) return row.On && !rule!.Enabled ? "Turned On When You Save" : !row.On ? "Turned Off When You Save" : "Changed When You Save";
            if (row.Stop == RecordingStop.Other) return "On · Stop Set Under Rules";
            return rule!.Enabled ? "On" : "Off";
        }

        private void OnCellChanged(object? sender, DataGridViewCellEventArgs e)
        {
            if (_filling || e.RowIndex < 0 || !(_grid.Rows[e.RowIndex].Tag is PanelEventKind kind)) return;
            DataGridViewRow line = _grid.Rows[e.RowIndex];
            int at = _rows.FindIndex(r => r.Kind == kind);
            if (at < 0) return;
            RecordingChoice row = _rows[at];

            if (e.ColumnIndex == _onColumn.Index)
            {
                row = row with { On = line.Cells[_onColumn.Index].Value is bool on && on };
            }
            else if (e.ColumnIndex == _stopColumn.Index)
            {
                string? text = line.Cells[_stopColumn.Index].Value as string;
                RecordingStop stop = RecordingRules.Stops(kind).FirstOrDefault(s => RecordingRules.StopText(kind, s) == text);
                if (text == RecordingRules.StopText(RecordingStop.Other)) stop = RecordingStop.Other;
                int after = row.AfterSeconds;

                // A timer needs a time; a stop event can follow at once.
                if (stop == RecordingStop.AfterTime && row.Stop != RecordingStop.AfterTime && after < 10) after = 30;
                if (stop != RecordingStop.AfterTime && row.Stop == RecordingStop.AfterTime && after > 60) after = 5;
                row = row with { Stop = stop, AfterSeconds = after };
            }
            else if (e.ColumnIndex == _beforeColumn.Index || e.ColumnIndex == _afterColumn.Index)
            {
                int seconds = SecondsOf(line.Cells[e.ColumnIndex].Value as string);
                if (seconds < 0) return;
                row = e.ColumnIndex == _beforeColumn.Index ? row with { BeforeSeconds = seconds } : row with { AfterSeconds = seconds };
            }
            else
            {
                return;
            }

            _rows[at] = row;
            Redraw(line, row);
            Changed?.Invoke(this, EventArgs.Empty);
        }

        private void Redraw(DataGridViewRow line, RecordingChoice row)
        {
            _filling = true;
            try
            {
                Show(line, row);
            }
            finally
            {
                _filling = false;
            }

            ShowMotion();
        }

        private static int SecondsOf(string? text)
        {
            foreach (int seconds in RecordingRules.SecondsChoices.Concat(Enumerable.Range(0, 3601)))
            {
                if (RecordingRules.SecondsText(seconds) == text) return seconds;
            }

            return -1;
        }

        /// <summary>Choose…: limits a rule to some parts, or back to every panel.</summary>
        private void OnChoose(object? sender, DataGridViewCellEventArgs e)
        {
            if (e.RowIndex < 0 || e.ColumnIndex != _chooseColumn.Index || !(_grid.Rows[e.RowIndex].Tag is PanelEventKind kind)) return;
            int at = _rows.FindIndex(r => r.Kind == kind);
            if (at < 0) return;
            IReadOnlyList<string>? chosen = AppliesToDialog.Ask(FindForm(), RecordingRules.EventText(kind), _site, _rows[at].AppliesTo, RecordingRules.IsPointEvent(kind));
            if (chosen == null) return;
            RecordingChoice row = _rows[at] with { AppliesTo = chosen };
            if (row.SameAs(_rows[at])) return;
            _rows[at] = row;
            Redraw(_grid.Rows[e.RowIndex], row);
            Changed?.Invoke(this, EventArgs.Empty);
        }

        /// <summary>"Motion detectors: 2 of 8 record when faulted · Choose…" from every panel's Point Events settings.</summary>
        private void ShowMotion()
        {
            int motion = 0, kept = 0;
            foreach (PanelState panel in _site.Panels)
            {
                foreach (PointEventRow point in PointEventRows.For(panel, _settings))
                {
                    if (!point.IsMotion) continue;
                    motion++;
                    if (point.Kept) kept++;
                }
            }

            bool recording = _rows.Any(r => r.Kind == PanelEventKind.PointFaulted && r.On);
            string what = recording ? " record when faulted" : " keep their Faulted events";
            string text = "Motion detectors: " + kept.ToString(CultureInfo.InvariantCulture) + " of " + motion.ToString(CultureInfo.InvariantCulture) + what + " · Choose…";
            _motion.Text = text;
            _motion.LinkArea = new LinkArea(text.Length - 7, 7);
            _motion.Visible = _site.Panels.Count > 0;
        }
    }

    /// <summary>Choose…: every Intrusion panel, or only the panels, areas, points and doors ticked.</summary>
    internal static class AppliesToDialog
    {
        /// <returns>The parts ticked (empty for every panel), or null when cancelled.</returns>
        public static IReadOnlyList<string>? Ask(IWin32Window? owner, string eventName, SiteSnapshot site, IReadOnlyList<string> current, bool points)
        {
            using Form form = Build(eventName, site, current, points, out Func<IReadOnlyList<string>?> chosen);
            return form.ShowDialog(owner) == DialogResult.OK ? chosen() : null;
        }

        /// <summary>The dialog, not yet shown, and what it says was chosen once OK is pressed. Separate so it can be drawn to check it.</summary>
        internal static Form Build(string eventName, SiteSnapshot site, IReadOnlyList<string> current, bool points, out Func<IReadOnlyList<string>?> chosen)
        {
            var form = new Form
            {
                Text = "Applies To · " + eventName,
                Font = SystemFonts.MessageBoxFont,
                Size = new Size(520, 600),
                MinimumSize = new Size(420, 400),
                StartPosition = FormStartPosition.CenterParent,
                ShowInTaskbar = false,
                MinimizeBox = false,
                MaximizeBox = false,
            };
            // One tree: its top line is every Intrusion panel, including ones added later, so "all of them" is one tick
            // and anything less is unticking from there. A rule for every panel opens with everything ticked; a rule
            // limited to some parts opens with exactly those ticked.
            AppliesToNode everything = AppliesTo.Everything(site, points);
            var hint = new Label
            {
                AutoSize = true,
                MaximumSize = new Size(470, 0),
                Margin = new Padding(0, 0, 0, 8),
                ForeColor = Color.FromArgb(90, 90, 90),
                Text = "Ticking a line ticks everything under it; untick what the rule should leave out.",
            };
            int unlisted = AppliesTo.NotInTree(everything, current).Count;
            var warning = new Label
            {
                AutoSize = true,
                MaximumSize = new Size(470, 0),
                Margin = new Padding(0, 0, 0, 8),
                ForeColor = Color.FromArgb(160, 90, 0),
                Visible = unlisted > 0,
                Text = "This rule also names " + unlisted.ToString(CultureInfo.InvariantCulture) + " part" + (unlisted == 1 ? string.Empty : "s")
                    + " XProtect does not list now. Choosing here and pressing OK replaces " + (unlisted == 1 ? "it" : "them") + ".",
            };
            var tree = new TriStateTree(new[] { everything }, AppliesTo.TickedFor(everything, current)) { Dock = DockStyle.Fill };
            var ok = new Button { Text = "OK", DialogResult = DialogResult.OK, AutoSize = true };

            // A rule must apply to something: OK waits for at least one tick.
            void Allow() => ok.Enabled = AppliesTo.ChosenFor(everything, tree.TickedLeaves) != null;
            tree.Ticked += (s, e) => Allow();
            Allow();
            var cancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, AutoSize = true };
            var buttons = new FlowLayoutPanel { FlowDirection = FlowDirection.RightToLeft, Dock = DockStyle.Fill, AutoSize = true, Margin = new Padding(0, 8, 0, 0) };
            buttons.Controls.Add(cancel);
            buttons.Controls.Add(ok);
            var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, Padding = new Padding(12) };
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.Controls.Add(hint, 0, 0);
            layout.Controls.Add(warning, 0, 1);
            layout.Controls.Add(tree, 0, 2);
            layout.Controls.Add(buttons, 0, 3);
            form.Controls.Add(layout);
            form.AcceptButton = ok;
            form.CancelButton = cancel;
            chosen = () => AppliesTo.ChosenFor(everything, tree.TickedLeaves);
            return form;
        }
    }

    /// <summary>
    /// A tree of tick boxes with three states, as in Windows' own: ticking a panel or an area ticks everything in it,
    /// and a panel or area with some of its parts ticked shows a partly ticked box. Space ticks the selected line.
    /// </summary>
    internal sealed class TriStateTree : TreeView
    {
        private readonly HashSet<string> _ticked;
        private readonly IReadOnlyList<AppliesToNode> _roots;

        public TriStateTree(IReadOnlyList<AppliesToNode> roots, HashSet<string> ticked)
        {
            _roots = roots ?? throw new ArgumentNullException(nameof(roots));
            _ticked = ticked ?? new HashSet<string>(StringComparer.Ordinal);
            HideSelection = false;
            CheckBoxes = false;
            StateImageList = Boxes();
            BeginUpdate();
            foreach (AppliesToNode root in roots) Nodes.Add(Make(root));
            Refresh(Nodes);
            EndUpdate();
            NodeMouseClick += (s, e) =>
            {
                if ((HitTest(e.Location).Location & TreeViewHitTestLocations.StateImage) != 0) Toggle(e.Node);
            };
            KeyDown += (s, e) =>
            {
                if (e.KeyCode != Keys.Space || SelectedNode == null) return;
                Toggle(SelectedNode);
                e.Handled = true;
                e.SuppressKeyPress = true;
            };
        }

        /// <summary>Raised when a box is ticked or unticked by the operator.</summary>
        public event EventHandler? Ticked;

        /// <summary>The points, doors and (where nothing is under them) areas and panels ticked.</summary>
        public ISet<string> TickedLeaves => _ticked;

        private static TreeNode Make(AppliesToNode part)
        {
            var node = new TreeNode(part.Text) { Tag = part, Name = part.Key };
            foreach (AppliesToNode child in part.Children) node.Nodes.Add(Make(child));
            return node;
        }

        private void Toggle(TreeNode node)
        {
            if (!Enabled || !(node.Tag is AppliesToNode part)) return;
            bool on = AppliesTo.StateOf(part, _ticked) != TickState.All;
            AppliesTo.Set(part, _ticked, on);
            BeginUpdate();
            Refresh(Nodes);
            EndUpdate();
            Ticked?.Invoke(this, EventArgs.Empty);
        }

        /// <summary>
        /// Opens the top line, and every line partly ticked down to what is ticked, so a rule limited to one point shows
        /// that point. Done once the tree has its window: lines below the top do not open before that.
        /// </summary>
        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            BeginUpdate();
            foreach (TreeNode top in Nodes)
            {
                top.Expand();
                OpenPartly(top.Nodes);
            }

            if (Nodes.Count > 0) SelectedNode = Nodes[0];
            EndUpdate();
        }

        /// <summary>Opens every line that is partly ticked, down to what is ticked.</summary>
        private static void OpenPartly(TreeNodeCollection nodes)
        {
            foreach (TreeNode node in nodes)
            {
                if (node.StateImageIndex != (int)TickState.Some) continue;
                node.Expand();
                OpenPartly(node.Nodes);
            }
        }

        private void Refresh(TreeNodeCollection nodes)
        {
            foreach (TreeNode node in nodes)
            {
                if (node.Tag is AppliesToNode part) node.StateImageIndex = (int)AppliesTo.StateOf(part, _ticked);
                Refresh(node.Nodes);
            }
        }

        /// <summary>The three boxes, drawn the way Windows draws a tick box: empty, partly ticked, ticked.</summary>
        private static ImageList Boxes()
        {
            var list = new ImageList { ImageSize = new Size(16, 16), ColorDepth = ColorDepth.Depth32Bit };
            foreach (System.Windows.Forms.VisualStyles.CheckBoxState state in new[]
            {
                System.Windows.Forms.VisualStyles.CheckBoxState.UncheckedNormal,
                System.Windows.Forms.VisualStyles.CheckBoxState.MixedNormal,
                System.Windows.Forms.VisualStyles.CheckBoxState.CheckedNormal,
            })
            {
                var image = new Bitmap(16, 16);
                using (Graphics g = Graphics.FromImage(image))
                {
                    g.Clear(Color.Transparent);
                    Size box = CheckBoxRenderer.GetGlyphSize(g, state);
                    CheckBoxRenderer.DrawCheckBox(g, new Point((16 - box.Width) / 2, (16 - box.Height) / 2), state);
                }

                list.Images.Add(image);
            }

            return list;
        }
    }
}
