using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Windows.Forms;

namespace XpIntrusion.Setup
{
    /// <summary>
    /// The installer's pages: what is on this computer and what will happen; the work as it is done;
    /// and how it ended. Calm and plain. Nothing is changed until the button on the first page is pressed.
    /// </summary>
    internal sealed class SetupForm : Form
    {
        private static readonly Color Ink = Color.FromArgb(28, 33, 40);
        private static readonly Color Quiet = Color.FromArgb(96, 104, 116);
        private static readonly Color Line = Color.FromArgb(222, 226, 232);
        private static readonly Color Accent = Color.FromArgb(44, 108, 181);
        private static readonly Color Problem = Color.FromArgb(160, 40, 40);
        private static readonly Color ProblemBack = Color.FromArgb(251, 239, 238);

        private readonly ISetupMachine _machine;
        private readonly SetupOptions _options;
        private readonly Action<string> _log;
        private readonly string _logPath;
        private readonly Panel _page = new Panel { Dock = DockStyle.Fill, AutoScroll = true, Padding = new Padding(32, 24, 32, 8) };
        private readonly FlowLayoutPanel _buttons = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 64, FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(24, 14, 24, 14) };
        private volatile bool _cancelled;
        private bool _working;

        public SetupForm(ISetupMachine machine, SetupOptions options, Action<string>? log, string logPath)
        {
            _machine = machine ?? throw new ArgumentNullException(nameof(machine));
            _options = options.Copy();
            _log = log ?? (_ => { });
            _logPath = logPath ?? string.Empty;

            Text = SetupText.Product + " Setup";
            Font = new Font("Segoe UI", 10f);
            BackColor = Color.White;
            ForeColor = Ink;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = new Size(680, 700);
            using (var icon = typeof(SetupForm).Assembly.GetManifestResourceStream("Setup.ico"))
            {
                if (icon != null) Icon = new Icon(icon);
            }

            var rule = new Panel { Dock = DockStyle.Bottom, Height = 1, BackColor = Line };
            Controls.Add(_page);
            Controls.Add(rule);
            Controls.Add(_buttons);
            ShowPlan();
        }

        public SetupExitCode ExitCode { get; private set; } = SetupExitCode.Cancelled;

        // ---- Page one: what is here, and what will happen ----

        public void ShowPlan()
        {
            MachineState state = _machine.Read();
            PayloadInfo payload = _machine.Payload;
            SetupPlan plan = SetupPlanner.Plan(state, payload, _options);
            Clear();

            Title(_options.Mode == SetupMode.Uninstall ? "Remove " + SetupText.ShortName : SetupText.Product);
            Small(payload.Present ? "Version " + SetupText.PluginVersion(payload.Version) + " · For XProtect " + SetupText.XProtectName(payload.NeedsXProtect) + " and Newer" : "No Plugin in This Installer");

            Heading("On This Computer");
            foreach (PartState part in state.Parts)
            {
                Row(SetupText.Name(part.Part), !part.Present ? "Not Installed"
                    : "XProtect " + SetupText.XProtectName(part.Version) + (part.Running ? (part.Part == XProtectPart.EventServer ? " · Running" : " · Open") : string.Empty));
            }

            Row(SetupText.ShortName, state.Installed != null ? SetupText.PluginVersion(state.Installed) + " Installed"
                : state.PluginFilesPresent ? "Installed, Version Unknown" : "Not Installed");
            if (payload.AlarmTools != null || state.AlarmToolsInstalled != null)
            {
                Row("Alarm Tools", state.AlarmToolsInstalled != null ? SetupText.PluginVersion(state.AlarmToolsInstalled) + " Installed" : "Not Installed");
            }

            if (!plan.CanGoOn)
            {
                Heading("Why It Cannot Go On");
                Warning(string.Join(Environment.NewLine + Environment.NewLine, plan.Refusals.Select(r => r.Text)));
            }
            else if (plan.Steps.Count > 0)
            {
                Heading("What Will Happen");
                for (int i = 0; i < plan.Steps.Count; i++) Text_((i + 1).ToString(CultureInfo.InvariantCulture) + ".  " + plan.Steps[i]);
            }

            if (plan.EventServerRunning && plan.Action != SetupAction.Nothing)
            {
                Heading("Event Server");
                var allow = new CheckBox
                {
                    Text = "Allow the Event Server to be stopped and started again",
                    AutoSize = true,
                    Checked = _options.RestartEventServer == true,
                    Margin = new Padding(0, 2, 0, 0),
                };
                allow.CheckedChanged += (s, e) =>
                {
                    _options.RestartEventServer = allow.Checked;
                    ShowPlan();
                };
                Add(allow);
                Note(plan.RestartRequired
                    ? "It has the plugin's files open, so this is needed. XProtect raises no events or alarms for about half a minute while it restarts."
                    : "Without it the Event Server keeps running and takes the plugin in the next time it is started.");
            }

            if (_options.Mode == SetupMode.Uninstall && state.DataPresent)
            {
                Heading("Its Data");
                var data = new CheckBox { Text = "Also remove its data", AutoSize = true, Checked = _options.RemoveData, Margin = new Padding(0, 2, 0, 0) };
                data.CheckedChanged += (s, e) =>
                {
                    _options.RemoveData = data.Checked;
                    ShowPlan();
                };
                Add(data);
                if (_options.RemoveData)
                {
                    Warning("The history, the incidents and the key the panel passcodes are encrypted with are removed for good. "
                        + "The passcodes saved in XProtect can then no longer be read, and have to be entered again if " + SetupText.ShortName + " is installed again.");
                }
                else
                {
                    Note("Kept unless this is ticked: the history, the incidents, and the key the panel passcodes are encrypted with.");
                }
            }

            // What the plugin added to XProtect goes only when asked: the panels in particular cannot be brought back.
            if (_options.Mode == SetupMode.Uninstall && state.Part(XProtectPart.EventServer).Present)
            {
                Heading("In XProtect");
                Choice("Also remove its alarm definitions and recording rules", _options.RemoveSettings, ticked => _options.RemoveSettings = ticked);
                Note("Only the ones the plugin made. Unticked, they stay in XProtect for an administrator to keep or delete.");
                Choice("Also remove the panels (their Access Control integrations)", _options.RemovePanels, ticked => _options.RemovePanels = ticked);
                if (_options.RemovePanels)
                {
                    Warning("Every panel added under Access Control as Intrusion Panels goes from XProtect, with its units, the cameras set on them "
                        + "and the categories chosen for its events. This cannot be undone: a panel added again starts from the beginning.");
                }
                else
                {
                    Note("Unticked, the panels stay in XProtect's configuration, without the plugin to connect them.");
                }
            }

            if (_options.Mode == SetupMode.Uninstall && state.AlarmToolsInstalled != null)
            {
                Heading("Alarm Tools");
                Choice("Also remove Alarm Tools for XProtect", _options.RemoveAlarmTools, ticked => _options.RemoveAlarmTools = ticked);
                Note("It works on its own (Send To, Hide and the Alarm Manager's filters), so it stays unless this is ticked.");
            }

            if (plan.CanGoOn && plan.Afterwards.Count > 0)
            {
                Heading("Good to Know");
                foreach (string note in plan.Afterwards) Note(note);
            }

            // Removing it is offered from here too, so nobody has to look for it in Windows' settings.
            if (_options.Mode == SetupMode.Install && (state.Installed != null || state.PluginFilesPresent))
            {
                var remove = new LinkLabel { Text = "Remove " + SetupText.ShortName + " Instead", AutoSize = true, LinkColor = Accent, Margin = new Padding(0, 18, 0, 0) };
                remove.LinkClicked += (s, e) =>
                {
                    _options.Mode = SetupMode.Uninstall;
                    ShowPlan();
                };
                Add(remove);
            }

            if (plan.Action == SetupAction.Nothing)
            {
                Button(SetupText.Verb(plan.Action), true, () => Finish(SetupExitCode.Done));
                ToTop();
                return;
            }

            Button(SetupText.Verb(plan.Action), plan.CanGoOn && (!plan.RestartRequired || plan.WillRestart), Start);
            Button("Cancel", true, () => Finish(SetupExitCode.Cancelled));
            ToTop();
        }

        /// <summary>A page starts at its top, with the keyboard on the buttons rather than on a box further down.</summary>
        private void ToTop()
        {
            ActiveControl = _buttons.Controls.Count > 0 ? _buttons.Controls[_buttons.Controls.Count - 1] : null;
            _page.AutoScrollPosition = Point.Empty;
        }

        // ---- Page two: the work as it is done ----

        private void Start()
        {
            _working = true;
            ShowWorking(_options.Mode == SetupMode.Uninstall ? "Removing" : "Installing", Array.Empty<string>());
            var worker = new Thread(() =>
            {
                SetupResult result;
                try
                {
                    result = new SetupRunner(_machine, line =>
                    {
                        _log(line);
                        if (IsHandleCreated) BeginInvoke(new Action(() => AddLine(line)));
                    }, () => _cancelled).Run(_options);
                }
                catch (Exception ex)
                {
                    _log(ex.ToString());
                    result = new SetupResult(SetupExitCode.Failed, SetupAction.Install, true, new[] { "It did not work: " + ex.Message });
                }

                if (IsHandleCreated) BeginInvoke(new Action(() => ShowDone(result)));
            })
            {
                IsBackground = true,
                Name = "Setup",
            };
            worker.Start();
        }

        private TextBox? _lines;

        public void ShowWorking(string title, IEnumerable<string> lines)
        {
            Clear();
            Title(title);
            Small("Waiting for a Smart Client or a Management Client to be closed can be cancelled. Once files are being replaced it runs to the end.");
            _lines = new TextBox
            {
                Multiline = true,
                ReadOnly = true,
                ScrollBars = ScrollBars.Vertical,
                BorderStyle = BorderStyle.None,
                BackColor = Color.FromArgb(246, 247, 249),
                Width = 600,
                Height = 300,
                Margin = new Padding(0, 18, 0, 12),
            };
            Add(_lines);
            foreach (string line in lines) AddLine(line);
            Add(new ProgressBar { Style = ProgressBarStyle.Marquee, Width = 600, Height = 6, MarqueeAnimationSpeed = 30 });
            Button("Cancel", true, () =>
            {
                _cancelled = true;
                AddLine("Cancelling once the current step allows it.");
            });
        }

        private void AddLine(string line)
        {
            if (_lines == null) return;
            _lines.AppendText((_lines.TextLength > 0 ? Environment.NewLine : string.Empty) + line);
        }

        // ---- Page three: how it ended ----

        public void ShowDone(SetupResult result)
        {
            _working = false;
            ExitCode = result.Code;
            Clear();
            Title(result.Headline);
            if (!result.Succeeded) Small(SetupText.Describe(result.Code) + (result.Changed ? string.Empty : " Nothing was changed."));
            foreach (string line in result.Lines) Text_(line);
            if (_logPath.Length > 0) Note("Everything above is also in the log: " + _logPath);

            Button("Close", true, () => Finish(result.Code));
            if (_logPath.Length > 0)
            {
                Button("Open Log", true, () =>
                {
                    try
                    {
                        Process.Start(new ProcessStartInfo("notepad.exe", "\"" + _logPath + "\"") { UseShellExecute = false });
                    }
                    catch (Exception ex) when (ex is System.ComponentModel.Win32Exception || ex is InvalidOperationException)
                    {
                        MessageBox.Show("The log could not be opened: " + ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
                    }
                });
            }

            ToTop();
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            // Closing the window while files are being replaced would leave them half done.
            if (_working && e.CloseReason == CloseReason.UserClosing)
            {
                _cancelled = true;
                e.Cancel = true;
                AddLine("It cannot be closed now. It finishes what it is doing first.");
                return;
            }

            base.OnFormClosing(e);
        }

        private void Finish(SetupExitCode code)
        {
            ExitCode = code;
            Close();
        }

        // ---- Building blocks ----

        private FlowLayoutPanel? _column;

        /// <summary>The page's content, all of it, for drawing the page to an image.</summary>
        internal Control? PageContent => _column;

        private void Clear()
        {
            _page.Controls.Clear();
            _buttons.Controls.Clear();
            _column = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, Dock = DockStyle.Top };
            _page.Controls.Add(_column);
        }

        private void Add(Control control) => _column!.Controls.Add(control);

        private void Title(string text) => Add(new Label { Text = text, AutoSize = true, Font = new Font("Segoe UI Semibold", 17f), Margin = new Padding(0, 0, 0, 2) });

        private void Small(string text) => Add(new Label { Text = text, AutoSize = true, MaximumSize = new Size(610, 0), ForeColor = Quiet, Margin = new Padding(0, 0, 0, 6) });

        private void Heading(string text) => Add(new Label { Text = text, AutoSize = true, Font = new Font("Segoe UI Semibold", 11f), Margin = new Padding(0, 18, 0, 6) });

        private void Text_(string text) => Add(new Label { Text = text, AutoSize = true, MaximumSize = new Size(610, 0), Margin = new Padding(0, 2, 0, 4) });

        private void Note(string text) => Add(new Label { Text = text, AutoSize = true, MaximumSize = new Size(610, 0), ForeColor = Quiet, Margin = new Padding(0, 2, 0, 4) });

        private void Warning(string text)
        {
            var box = new Panel { BackColor = ProblemBack, Padding = new Padding(12, 10, 12, 10), AutoSize = true, MaximumSize = new Size(612, 0), Margin = new Padding(0, 2, 0, 4) };
            box.Controls.Add(new Label { Text = text, AutoSize = true, MaximumSize = new Size(586, 0), ForeColor = Problem });
            Add(box);
        }

        /// <summary>A tick box that changes an option and shows the plan again for it.</summary>
        private void Choice(string text, bool ticked, Action<bool> set)
        {
            var box = new CheckBox { Text = text, AutoSize = true, Checked = ticked, Margin = new Padding(0, 2, 0, 0) };
            box.CheckedChanged += (s, e) =>
            {
                set(box.Checked);
                ShowPlan();
            };
            Add(box);
        }

        private void Row(string name, string value)
        {
            var row = new TableLayoutPanel { ColumnCount = 2, AutoSize = true, Margin = new Padding(0, 1, 0, 1) };
            row.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 190));
            row.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            row.Controls.Add(new Label { Text = name, AutoSize = true, ForeColor = Quiet, Margin = new Padding(0, 2, 0, 2) });
            row.Controls.Add(new Label { Text = value, AutoSize = true, Margin = new Padding(0, 2, 0, 2) });
            Add(row);
        }

        /// <summary>Buttons are laid from the right: the first one added is the one furthest right, the main one.</summary>
        private void Button(string text, bool enabled, Action click)
        {
            bool main = _buttons.Controls.Count == 0;
            var button = new Button
            {
                Text = text,
                Enabled = enabled,
                AutoSize = true,
                MinimumSize = new Size(110, 34),
                Margin = new Padding(10, 0, 0, 0),
                FlatStyle = FlatStyle.Flat,
                BackColor = main && enabled ? Accent : Color.White,
                ForeColor = main && enabled ? Color.White : Ink,
            };
            button.FlatAppearance.BorderColor = main && enabled ? Accent : Line;
            button.Click += (s, e) => click();
            _buttons.Controls.Add(button);
            if (main) AcceptButton = button;
        }
    }
}
