using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;
using XpIntrusion.Core.Model;
using XpIntrusion.Core.Programming;
using XpIntrusion.Ui.ViewModels;
using XpIntrusion.Ui.Views;

namespace XpIntrusion.Preview
{
    /// <summary>
    /// The programming pages in the preview, on made-up programming (no real names). Options:
    ///   --section Programming | --programming [Table]   open the first panel's programming on a table (Points by default)
    ///   --edit-demo                                     make a few changes (and one that needs fixing) to see them highlighted
    ///   --editor levels|days|passcode|dates|allows|areas  open a cell's own editor (first row of the table on screen)
    ///   --review [--review-send]                        open Review and Send (and press Send to Panel)
    ///   --point-plan                                    open Plan Point Numbers with some devices typed in
    ///   --find-panels                                   open Find Panels and search the made-up network
    ///   --many                                          599 points and 2,000 users, to see the tables hold up (prints timings)
    ///   --read-only                                     a role without Configure
    /// </summary>
    internal static class ProgrammingPreview
    {
        public static void Apply(string[] args, IntrusionShell shell, SiteSnapshot site, Func<DateTimeOffset> clock)
        {
            bool wanted = args.Contains("--programming") || Value(args, "--section") == "Programming" || args.Contains("--point-plan") || args.Contains("--find-panels");
            var service = new DemoProgrammingService(site, clock, args.Contains("--many"), !args.Contains("--read-only"));
            shell.SetProgramming(service);
            if (!wanted || site.Panels.Count == 0) return;

            ShellViewModel vm = shell.ViewModel;
            vm.Programming.Clock = clock;
            if (args.Contains("--find-panels"))
            {
                vm.Workspace.FindPanels.Execute(null);
                vm.FindPanels.Search.Execute(null);
                Pump(shell);
                return;
            }

            string? tableName = Value(args, "--programming");
            ProgrammingTable table = tableName != null && !tableName.StartsWith("--", StringComparison.Ordinal) && Enum.TryParse(tableName, true, out ProgrammingTable t) ? t : ProgrammingTable.Points;
            PanelState panel = site.Panels[0];
            var timer = Stopwatch.StartNew();
            var row = vm.Workspace.Rows.FirstOrDefault(r => r.Key.StartsWith("p:", StringComparison.Ordinal));
            if (row != null) row.Pick(WorkspaceRowViewModel.ProgrammingLabel);
            else vm.Programming.Open(panel.Id, panel.Name);
            vm.Programming.ShowTable(table);
            Pump(shell);
            if (args.Contains("--many")) Console.WriteLine("Opened " + table + " (" + vm.Programming.Rows.Count + " rows) in " + timer.ElapsedMilliseconds + " ms.");

            if (args.Contains("--edit-demo")) EditDemo(vm.Programming);

            if (Value(args, "--editor") is string editor)
            {
                var column = vm.Programming.Columns.FirstOrDefault(c => c.Column.Key.Equals(editor, StringComparison.OrdinalIgnoreCase));
                var first = vm.Programming.Rows.FirstOrDefault();
                if (column == null || first == null) Console.WriteLine("No column \"" + editor + "\" in " + table + ". Columns: " + string.Join(", ", vm.Programming.Columns.Select(c => c.Column.Key)));
                else vm.Programming.OpenEditor(first.Cells[column.Index]);
            }

            if (args.Contains("--point-plan"))
            {
                vm.Programming.ShowTable(ProgrammingTable.Points);
                vm.Programming.OpenPlan.Execute(null);
                var counts = new[] { new[] { "2", "2", "1", "0", "1", "2" }, new[] { "2", "4", "2", "2", "1", "0" }, new[] { "2", "3", "2", "1", "1", "1" }, new[] { "1", "0", "1", "0", "1", "2" } };
                vm.Programming.Plan.InstalledModules = "3";
                for (int i = 0; i < vm.Programming.Plan.Areas.Count && i < counts.Length; i++)
                {
                    PlanAreaRow a = vm.Programming.Plan.Areas[i];
                    a.Doors = counts[i][0]; a.Windows = counts[i][1]; a.Motion = counts[i][2]; a.Glass = counts[i][3]; a.Fire = counts[i][4]; a.Other = counts[i][5];
                }
            }

            if (args.Contains("--review") || args.Contains("--review-send"))
            {
                if (!vm.Programming.HasChanges) EditDemo(vm.Programming, withProblem: false);
                vm.Programming.ReviewAndSend.Execute(null);
                if (args.Contains("--review-send")) vm.Programming.Review.Send.Execute(null);
            }

            Pump(shell);
        }

        /// <summary>
        /// --try-edit: drives the table as a person would, off screen: edits a Name cell in the grid (begin, type,
        /// commit), cancels another edit, fills down and pastes, then says what the changes are. Returns 0 when all
        /// of it did what it should.
        /// </summary>
        public static int TryEdit(IntrusionShell shell, System.Windows.Window window)
        {
            window.WindowStartupLocation = System.Windows.WindowStartupLocation.Manual;
            window.Left = -30000;
            window.Top = -30000;
            window.ShowInTaskbar = false;
            window.ShowActivated = false;
            window.Show();
            Pump(shell);
            ProgrammingViewModel page = shell.ViewModel.Programming;
            var grid = Find<System.Windows.Controls.DataGrid>(shell, "Grid");
            if (grid == null || page.Rows.Count < 4)
            {
                Console.WriteLine("No programming table on screen: add --programming Points.");
                return 1;
            }

            int failures = 0;
            void Check(bool ok, string what)
            {
                Console.WriteLine((ok ? "ok    " : "FAIL  ") + what);
                if (!ok) failures++;
            }

            // Type a new name into the first row's Name cell and keep it.
            var row = page.Rows[0];
            grid.CurrentCell = new System.Windows.Controls.DataGridCellInfo(row, grid.Columns[1]);
            grid.Focus();
            grid.BeginEdit();
            Pump(shell);
            var box = Find<System.Windows.Controls.TextBox>(grid, null, b => b.IsVisible && b.IsKeyboardFocusWithin) ?? Find<System.Windows.Controls.TextBox>(grid, null, b => b.IsVisible);
            Check(box != null, "editing a Name cell opens a text box");
            if (box != null) box.Text = "Edited In The Grid";
            grid.CommitEdit(System.Windows.Controls.DataGridEditingUnit.Cell, true);
            Pump(shell);
            Check(page.Draft?.Value(ProgrammingTable.Points, row.Number, "name") == "Edited In The Grid", "the typed name is a change");

            // Esc: an edit cancelled changes nothing.
            var second = page.Rows[1];
            string before = page.Draft!.Value(ProgrammingTable.Points, second.Number, "name");
            grid.CurrentCell = new System.Windows.Controls.DataGridCellInfo(second, grid.Columns[1]);
            grid.BeginEdit();
            Pump(shell);
            var box2 = Find<System.Windows.Controls.TextBox>(grid, null, b => b.IsVisible && b.IsKeyboardFocusWithin) ?? Find<System.Windows.Controls.TextBox>(grid, null, b => b.IsVisible);
            if (box2 != null) box2.Text = "Not Kept";
            grid.CancelEdit(System.Windows.Controls.DataGridEditingUnit.Cell);
            Pump(shell);
            Check(page.Draft.Value(ProgrammingTable.Points, second.Number, "name") == before, "a cancelled edit changes nothing");

            // A locked column does not open for editing.
            grid.CurrentCell = new System.Windows.Controls.DataGridCellInfo(row, grid.Columns[3]);
            grid.BeginEdit();
            Pump(shell);
            Check(page.Status.Contains("set at the panel"), "a locked cell says where it is set: \"" + page.Status + "\"");

            // Fill down and paste.
            page.FillDown(new[] { (0, 0), (1, 0), (2, 0) });
            Check(page.Draft.Value(ProgrammingTable.Points, page.Rows[2].Number, "name") == "Edited In The Grid", "Ctrl+D fills the column down");
            page.Paste(3, 0, "Pasted One\r\nPasted Two\r\n");
            Check(page.Draft.Value(ProgrammingTable.Points, page.Rows[4].Number, "name") == "Pasted Two", "pasted rows land in the rows below");
            page.NextTab(1);
            Check(page.CurrentTable == ProgrammingTable.Doors, "the next table is Doors");
            page.NextTab(-2);
            Check(page.CurrentTable == ProgrammingTable.Areas, "two back is Areas");

            Console.WriteLine(page.ChangesText);
            window.Close();
            return failures == 0 ? 0 : 1;
        }

        private static T? Find<T>(System.Windows.DependencyObject root, string? name, Func<T, bool>? test = null) where T : System.Windows.FrameworkElement
        {
            for (int i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(root); i++)
            {
                var child = System.Windows.Media.VisualTreeHelper.GetChild(root, i);
                if (child is T hit && (name == null || hit.Name == name) && (test == null || test(hit))) return hit;
                if (Find(child, name, test) is T deeper) return deeper;
            }

            return null;
        }

        private static void EditDemo(ProgrammingViewModel page, bool withProblem = true)
        {
            ProgrammingDraft? draft = page.Draft;
            if (draft == null) return;
            var points = draft.Sheet.Rows(ProgrammingTable.Points);
            if (points.Count > 2)
            {
                draft.Set(ProgrammingTable.Points, points[1].Number, "name", points[1].Cell("name") + " Window");
                draft.Set(ProgrammingTable.Points, points[2].Number, "name", withProblem ? "A Name Far Too Long For The Panel To Keep" : points[2].Cell("name") + " East");
            }

            draft.Set(ProgrammingTable.Users, 2, "levels", "1=3,2=6");
            draft.Set(ProgrammingTable.Users, 2, "passcode", "123456");
            draft.Set(ProgrammingTable.Schedules, 2, "time", "22:30");
        }

        private static void Pump(IntrusionShell shell) => shell.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);

        private static string? Value(string[] args, string name)
        {
            int i = Array.IndexOf(args, name);
            return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
        }
    }

    /// <summary>
    /// Made-up programming for the demo site, kept here: what is sent changes it (a passcode of 111111 is
    /// refused as already used, as a panel would), and Find Panels finds three made-up panels.
    /// </summary>
    internal sealed class DemoProgrammingService : IProgrammingService
    {
        private static readonly string[] Allows =
        {
            "Arm", "Disarm", "Arm Over Open Points", "Bypass Points", "Silence Bells and Reset Sensors", "Control Outputs",
            "Control Doors", "Change Users", "Change Schedules", "Run Tests", "Program the Panel", "View Status and History",
        };

        private static readonly string[] People = { "Alex Rivera", "Jordan Lee", "Sam Patel", "Cleaning Crew", "Morgan Diaz", "Casey Brooks", "Riley Chen", "Taylor Quinn", "Jamie Fox", "Drew Ellis", "Avery Stone", "Front Desk", "Night Guard" };

        private readonly SiteSnapshot _site;
        private readonly Func<DateTimeOffset> _clock;
        private readonly bool _many;
        private readonly Dictionary<Guid, ProgrammingSheet> _sheets = new Dictionary<Guid, ProgrammingSheet>();

        public DemoProgrammingService(SiteSnapshot site, Func<DateTimeOffset> clock, bool many, bool mayConfigure)
        {
            _site = site;
            _clock = clock;
            _many = many;
            MayConfigure = mayConfigure;
        }

        public bool MayConfigure { get; }

        public event EventHandler<Guid>? SheetChanged;

        public Task<ProgrammingSheet?> GetSheetAsync(Guid panelId, CancellationToken cancellationToken)
        {
            if (!_sheets.TryGetValue(panelId, out ProgrammingSheet? sheet))
            {
                PanelState? panel = _site.Panels.FirstOrDefault(p => p.Id == panelId);
                if (panel == null) return Task.FromResult<ProgrammingSheet?>(null);
                sheet = Make(panel);
                _sheets[panelId] = sheet;
            }

            return Task.FromResult<ProgrammingSheet?>(sheet);
        }

        public Task<ProgrammingChangeReply> SendAsync(ProgrammingChangeRequest request, CancellationToken cancellationToken)
        {
            var results = new List<ProgrammingEditResult>();
            ProgrammingSheet sheet = _sheets[request.PanelId];
            var tables = sheet.Tables.ToDictionary(t => t.Key, t => t.Value.ToDictionary(r => r.Number, r => r.Cells.ToDictionary(c => c.Key, c => c.Value)));
            foreach (ProgrammingEdit e in request.Edits)
            {
                if (!tables.TryGetValue(e.Table, out var rows)) tables[e.Table] = rows = new Dictionary<int, Dictionary<string, string>>();
                if (e.IsAddRow)
                {
                    rows[e.Row] = new Dictionary<string, string>();
                    results.Add(new ProgrammingEditResult(e, true, null));
                }
                else if (e.IsRemoveRow)
                {
                    rows.Remove(e.Row);
                    results.Add(new ProgrammingEditResult(e, true, null));
                }
                else if (e.Column == "passcode")
                {
                    bool taken = e.After == "111111";
                    results.Add(new ProgrammingEditResult(e, !taken, taken ? "The panel already has a user with that passcode." : null));
                }
                else if (rows.TryGetValue(e.Row, out var cells))
                {
                    cells[e.Column!] = e.After ?? string.Empty;
                    results.Add(new ProgrammingEditResult(e, true, null));
                }
                else
                {
                    results.Add(new ProgrammingEditResult(e, false, "The panel has no " + e.Table + " " + e.Row + "."));
                }
            }

            _sheets[request.PanelId] = new ProgrammingSheet(request.PanelId, _clock(), tables.ToDictionary(t => t.Key,
                t => (IReadOnlyList<ProgrammingRow>)t.Value.OrderBy(r => r.Key).Select(r => new ProgrammingRow(r.Key, r.Value)).ToList()));
            SheetChanged?.Invoke(this, request.PanelId);
            return Task.FromResult(new ProgrammingChangeReply(request.RequestId, results));
        }

        public Task<IReadOnlyList<DiscoveredPanel>> DiscoverAsync(string fromAddress, string toAddress, int port, CancellationToken cancellationToken)
        {
            Guid? known = _site.Panels.Count > 0 ? _site.Panels[0].Id : (Guid?)null;
            IReadOnlyList<DiscoveredPanel> found = new[]
            {
                new DiscoveredPanel("192.168.1.77", port, "B5512", "3.12", false, null),
                new DiscoveredPanel("192.168.1.5", port, "B9512G", "3.15", true, known),
                new DiscoveredPanel("192.168.1.31", port, "B6512", "3.15", true, null),
            };
            return Task.FromResult(found);
        }

        private ProgrammingSheet Make(PanelState panel)
        {
            static ProgrammingRow Row(int n, params (string, string)[] cells) => new ProgrammingRow(n, cells.ToDictionary(c => c.Item1, c => c.Item2));
            string S(int n) => n.ToString(CultureInfo.InvariantCulture);
            var areas = panel.Areas.Select(a => Row(a.Number, ("name", a.Name))).ToList();
            int[] profiles = { 1, 3, 3, 5, 3, 9, 10 };
            var points = new List<ProgrammingRow>();
            foreach (AreaState area in panel.Areas)
            {
                foreach (PointState p in area.Points)
                {
                    points.Add(Row(p.Number, ("name", p.Name), ("area", S(area.Number)), ("profile", S(profiles[p.Number % profiles.Length])), ("bypassable", p.Number % 9 == 0 ? "false" : "true"),
                        ("deviceType", System.Text.RegularExpressions.Regex.Replace(p.Kind.ToString(), "(?<=[a-z])(?=[A-Z])", " ")),("cameras", p.Number % 3 == 0 ? "Hall" : string.Empty)));
                }
            }

            if (_many)
            {
                var used = new HashSet<int>(points.Select(p => p.Number));
                for (int n = 1; n <= 599; n++)
                {
                    if (used.Contains(n)) continue;
                    int area = panel.Areas.Count == 0 ? 1 : panel.Areas[n % panel.Areas.Count].Number;
                    points.Add(Row(n, ("name", n % 7 == 0 ? string.Empty : "Zone " + n), ("area", S(area)), ("profile", S(profiles[n % profiles.Length])), ("bypassable", "true"), ("deviceType", "Motion"), ("cameras", string.Empty)));
                }
            }

            var users = Enumerable.Range(0, _many ? 2000 : People.Length).Select(i =>
                Row(i + 1, ("name", i < People.Length ? People[i] : "User " + (i + 1)), ("passcode", string.Empty), ("group", S(i % 4)),
                    ("levels", i == 0 ? string.Join(",", panel.Areas.Select(a => a.Number + "=1")) : i % 3 == 0 ? string.Empty : string.Join(",", panel.Areas.Take(2).Select(a => a.Number + "=3"))))).ToList();
            var cards = new[] { Row(1, ("cardType", "26"), ("siteCode", "42"), ("cardNumber", "10231"), ("fob", string.Empty)), Row(2, ("cardType", "26"), ("siteCode", "42"), ("cardNumber", "10233"), ("fob", "0x3A91F2")) };
            var groups = new[] { "Staff", "Managers", "After Hours", "Vendors" }.Select((g, i) => Row(i + 1, ("name", g))).Concat(Enumerable.Range(5, 4).Select(n => Row(n, ("name", string.Empty)))).ToList();
            var levelNames = new[] { "Master", "Manager", "Arm and Disarm", "Supervisor", "Staff", "Arm Only", "Bells Only", "", "", "", "", "", "", "Disarm Only", "Service" };
            var levels = levelNames.Select((name, i) => Row(i + 1, ("name", name), ("allows", string.Join(",", Allows.Where((a, k) => (k + i) % (i < 3 ? 1 : 3) == 0))))).ToList();
            var skeds = new[]
            {
                Row(1, ("enabled", "true"), ("function", "5"), ("areas", "1"), ("days", "Mon,Tue,Wed,Thu,Fri"), ("date", string.Empty), ("time", "07:00"), ("holidays", "1")),
                Row(2, ("enabled", "true"), ("function", "3"), ("areas", panel.Areas.Count > 1 ? S(panel.Areas[1].Number) : "1"), ("days", "Mon,Tue,Wed,Thu,Fri,Sat,Sun"), ("date", string.Empty), ("time", "23:00"), ("holidays", string.Empty)),
                Row(3, ("enabled", "false"), ("function", "1"), ("areas", string.Join(",", panel.Areas.Select(a => a.Number))), ("days", "Sat,Sun"), ("date", string.Empty), ("time", "18:00"), ("holidays", string.Empty)),
                Row(4, ("enabled", "false"), ("function", "5"), ("areas", string.Empty), ("days", string.Empty), ("date", "12-24"), ("time", "12:00"), ("holidays", string.Empty)),
            };
            var windows = Enumerable.Range(1, 4).Select(n => Row(n, ("enabled", n <= 2 ? "true" : "false"), ("group", S(n)), ("days", n == 1 ? "Mon,Tue,Wed,Thu,Fri" : "Sat"), ("start", n == 1 ? "07:00" : "09:00"), ("end", n == 1 ? "19:00" : "13:00"))).ToList();
            var openClose = Enumerable.Range(1, 4).Select(n => Row(n, ("enabled", n == 1 ? "true" : "false"), ("days", "Mon,Tue,Wed,Thu,Fri"), ("holidays", "1"),
                ("openEarly", "06:30"), ("openStart", "07:00"), ("openStop", "08:00"), ("closeEarly", "17:00"), ("closeStart", "18:00"), ("closeStop", "19:00"))).ToList();
            var holidays = Enumerable.Range(1, 8).Select(n => Row(n, ("dates", n == 1 ? "01-01,07-04,11-26,11-27,12-24,12-25" : string.Empty))).ToList();
            var outputs = (panel.Outputs ?? Array.Empty<OutputState>()).Select(o => Row(o.Number, ("name", o.Name), ("profile", S(o.Number % 3)))).ToList();
            if (outputs.Count == 0) outputs = Enumerable.Range(1, 4).Select(n => Row(n, ("name", "Output " + n), ("profile", S(n % 3)))).ToList();
            var outputProfiles = new[] { "Steady On", "Pulse 2 s", "Follow Alarm", "Follow Schedule", "Strobe" }.Select((p, i) => Row(i + 1, ("name", p))).ToList();
            var doors = (panel.Doors ?? Array.Empty<DoorState>()).Select(d => Row(d.Number, ("name", d.Name))).ToList();
            if (doors.Count == 0) doors = new List<ProgrammingRow> { Row(1, ("name", "Front Entrance")), Row(2, ("name", "Dock")) };
            var functions = Enumerable.Range(128, 4).Select(n => Row(n, ("name", n == 128 ? "Lobby Lights" : n == 129 ? "Gate Open" : string.Empty))).ToList();

            return new ProgrammingSheet(panel.Id, _clock().AddMinutes(-14), new Dictionary<ProgrammingTable, IReadOnlyList<ProgrammingRow>>
            {
                [ProgrammingTable.Areas] = areas,
                [ProgrammingTable.Points] = points.OrderBy(p => p.Number).ToList(),
                [ProgrammingTable.Doors] = doors,
                [ProgrammingTable.Outputs] = outputs,
                [ProgrammingTable.OutputProfiles] = outputProfiles,
                [ProgrammingTable.Users] = users,
                [ProgrammingTable.Cards] = cards,
                [ProgrammingTable.UserGroups] = groups,
                [ProgrammingTable.AuthorityLevels] = levels,
                [ProgrammingTable.Schedules] = skeds,
                [ProgrammingTable.UserGroupWindows] = windows,
                [ProgrammingTable.OpenCloseWindows] = openClose,
                [ProgrammingTable.Holidays] = holidays,
                [ProgrammingTable.CustomFunctions] = functions,
            });
        }
    }
}
