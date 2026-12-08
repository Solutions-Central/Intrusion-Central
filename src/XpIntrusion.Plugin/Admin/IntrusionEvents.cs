using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Linq;
using System.Threading;
using System.Windows.Forms;
using VideoOS.Platform;
using VideoOS.Platform.Admin;
using XpIntrusion.Core.Config;
using XpIntrusion.Core.Link;
using XpIntrusion.Core.Model;
using XpIntrusion.Core.Recording;
using XpIntrusion.Plugin.Link;

namespace XpIntrusion.Plugin.Admin
{
    /// <summary>
    /// "Intrusion Events" in the Management Client, under Rules and Events: one entry per panel, each with a
    /// Point Events tab (which points keep their Faulted and Restored events) and a Recording Rules tab (XProtect's
    /// recording rules, one per kind of event for every Intrusion panel: the same table whichever panel is chosen).
    /// The panels and their points come from the Event Server over the same link the Smart Client uses, made the
    /// first time the page is opened; nothing is kept in XProtect's configuration, so there is nothing to add,
    /// rename or delete here.
    /// </summary>
    internal sealed class IntrusionEventsItemManager : ItemManager
    {
        /// <summary>How long the page waits for the Event Server's first answer before it shows what it has.</summary>
        private static readonly TimeSpan FirstAnswer = TimeSpan.FromSeconds(4);

        /// <summary>How long a save waits for the Event Server to keep it.</summary>
        private static readonly TimeSpan SaveWait = TimeSpan.FromSeconds(20);

        private PointEventsTab? _points;
        private RecordingRulesTab? _recording;

        /// <summary>Keeps the link to the Event Server running while a page is open (see <see cref="ClientLink.Use"/>).</summary>
        private IDisposable? _lease;

        public override void Init()
        {
            ManagementClientThread.Capture();
        }

        /// <summary>
        /// The Management Client is closing or reloading (a refresh does it): the link stops at once, so nothing of the
        /// plugin's is using XProtect's connection while XProtect builds it again.
        /// </summary>
        public override void Close()
        {
            _lease?.Dispose();
            _lease = null;
            ClientLink.Shutdown();
        }

        /// <summary>Panels come from the Event Server: none is added, renamed or deleted here.</summary>
        public override bool IsContextMenuValid(string command) => false;

        public override ItemNodeUserControl GenerateOverviewUserControl() => new IntrusionEventsOverview();

        /// <summary>None: the page is the tabs below, the Management Client's own way of showing them.</summary>
        public override UserControl GenerateDetailUserControl() => null!;

        public override List<DetailedUserControl> GenerateDetailUserControlList()
        {
            ManagementClientThread.Capture();
            _lease ??= ClientLink.Use();
            _points = new PointEventsTab();
            _points.Page.Changed += ConfigurationChangedByUserHandler;
            _recording = new RecordingRulesTab();
            _recording.Page.Changed += ConfigurationChangedByUserHandler;
            _recording.Page.MotionChosen += OnMotionChosen;
            return new List<DetailedUserControl> { _points, _recording };
        }

        public override void ReleaseUserControl()
        {
            _lease?.Dispose();
            _lease = null;
            if (_points != null)
            {
                _points.Page.Changed -= ConfigurationChangedByUserHandler;
                _points.Dispose();
                _points = null;
            }

            if (_recording != null)
            {
                _recording.Page.Changed -= ConfigurationChangedByUserHandler;
                _recording.Page.MotionChosen -= OnMotionChosen;
                _recording.Dispose();
                _recording = null;
            }
        }

        /// <summary>"Motion detectors: … · Choose…": the Point Events tab, showing the motion detectors, to tick the ones that matter.</summary>
        private void OnMotionChosen(object? sender, EventArgs e)
        {
            if (_points == null) return;
            _points.Page.ShowMotionDetectors();
            Control? at = _points;
            while (at != null && !(at is TabPage)) at = at.Parent;
            if (at is TabPage page && page.Parent is TabControl tabs) tabs.SelectedTab = page;
        }

        public override void FillUserControl(Item item)
        {
            CurrentItem = item;
            if (item == null || _points == null) return;
            try
            {
                Fill(item.FQID.ObjectId, item.Name);
            }
            catch (Exception ex)
            {
                PluginLog.Error(nameof(IntrusionEventsItemManager), ex);
                _points.Page.Notice = "The points could not be shown. " + ex.Message;
            }
        }

        public override void ClearUserControl()
        {
            CurrentItem = null;
            _points?.Page.Clear();
            _recording?.Page.Clear();
        }

        public override bool ValidateAndSaveUserControl()
        {
            if (CurrentItem == null) return true;
            if (!SavePointEvents()) return false;
            return SaveRecordingRules();
        }

        /// <summary>The Point Events tab's changes, kept by the Event Server.</summary>
        private bool SavePointEvents()
        {
            if (CurrentItem == null || _points == null || !_points.Page.HasChanges) return true;

            RemoteSettings settings = ClientLink.Settings;
            List<KeyValuePair<string, ThingSetting>> changes = _points.Page.Changes(settings.Current);
            string answer;
            Cursor? was = Cursor.Current;
            Cursor.Current = Cursors.WaitCursor;
            try
            {
                long before = settings.Current.Version;
                // Waited for with the window still working: in the Management Client the change itself is sent from this
                // window's thread (ManagementClientThread), so blocking it would hold the change back until the wait ran out.
                var task = settings.ChangeManyAsync(changes, CancellationToken.None);
                WaitFor(() => task.IsCompleted, SaveWait);
                answer = task.IsCompleted ? task.Result : "The Event Server did not answer.";

                // The new settings reach every client just after the answer; the page is filled again from them.
                if (answer.Length == 0) WaitFor(() => settings.Current.Version != before, TimeSpan.FromSeconds(3));
            }
            catch (Exception ex)
            {
                PluginLog.Error(nameof(IntrusionEventsItemManager) + ".Save", ex);
                answer = "The change could not be sent to the Event Server. " + ex.GetBaseException().Message;
            }
            finally
            {
                Cursor.Current = was;
            }

            if (answer.Length > 0)
            {
                MessageBox.Show(answer, "Intrusion Events", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return false;
            }

            PluginLog.Info(nameof(IntrusionEventsItemManager), "Point events saved for " + changes.Count + " point(s).");
            Fill(CurrentItem.FQID.ObjectId, CurrentItem.Name);
            return true;
        }

        /// <summary>
        /// The Recording Rules tab's changes, made in XProtect's rules through its REST API as the administrator signed in
        /// to this Management Client: rules to make, and for the plugin's own rules only the fields the tab sets. Then the
        /// Event Server is asked again, so what it records for itself follows at once.
        /// </summary>
        private bool SaveRecordingRules()
        {
            if (CurrentItem == null || _recording == null || !_recording.Page.HasChanges) return true;

            int made = 0, changed = 0, off = 0;
            string refusal = string.Empty;
            Cursor? was = Cursor.Current;
            Cursor.Current = Cursors.WaitCursor;
            try
            {
                XProtectRest rest = XProtectRest.ForManagementClient();

                // Planned against the rules as they are this moment, not as they were when the page was filled.
                IReadOnlyList<ExistingRule> rules = ExistingRule.ReadAll(rest.Get("rules"));
                IReadOnlyList<RuleChange> plan = RecordingRulePlan.Changes(_recording.Page.Wanted, rules, _recording.Page.Sources, Access.IntrusionAccessPlugin.PluginId);
                foreach (RuleChange change in plan)
                {
                    if (change.IsCreate)
                    {
                        rest.Post("rules", change.Body);
                        made++;
                    }
                    else
                    {
                        rest.Patch("rules/" + change.RuleId, change.Body);
                        if (change.TurnsOff) off++;
                        else changed++;
                    }
                }
            }
            catch (Exception ex)
            {
                PluginLog.Error(nameof(IntrusionEventsItemManager) + ".SaveRecordingRules", ex);
                refusal = ex is XProtectRestException || ex is InvalidOperationException ? ex.Message : "The rules could not be changed. " + ex.GetBaseException().Message;
            }
            finally
            {
                Cursor.Current = was;
            }

            string done = Summary(made, changed, off);
            PluginLog.Info(nameof(IntrusionEventsItemManager), "Recording rules: " + done);
            if (refusal.Length > 0)
            {
                MessageBox.Show(refusal + (made + changed + off > 0 ? Environment.NewLine + Environment.NewLine + "Before that: " + done : string.Empty),
                    "Intrusion Events", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                FillRecording();
                return false;
            }

            FillRecording();
            _recording.Page.Notice = "Saved: " + done;
            return true;
        }

        private static string Summary(int made, int changed, int off) =>
            made + " rule" + (made == 1 ? string.Empty : "s") + " made, " + changed + " changed, " + off + " turned off.";

        public override string GetItemName() => CurrentItem?.Name ?? string.Empty;

        public override void SetItemName(string name)
        {
        }

        /// <summary>Every panel the Event Server reports, by the name the Intrusion tab shows.</summary>
        public override List<Item> GetItems()
        {
            ManagementClientThread.Capture();
            try
            {
                using (ClientLink.Use()) return Panels().Select(Make).ToList();
            }
            catch (Exception ex)
            {
                PluginLog.Error(nameof(IntrusionEventsItemManager) + ".GetItems", ex);
                return new List<Item>();
            }
        }

        public override List<Item> GetItems(Item parentItem) => parentItem == null ? GetItems() : new List<Item>();

        public override Item GetItem(FQID fqid)
        {
            if (fqid == null) return null!;
            ManagementClientThread.Capture();
            PanelState? panel;
            using (ClientLink.Use()) panel = Panels().FirstOrDefault(p => p.Id == fqid.ObjectId);
            return panel == null ? null! : Make(panel);
        }

        public override Item CreateItem(Item parentItem, FQID suggestedFQID) => null!;

        public override void DeleteItem(Item item)
        {
        }

        private void Fill(Guid panelId, string name)
        {
            if (_points == null) return;
            RemoteSiteFeed feed = ClientLink.Feed;
            RemoteSettings settings = ClientLink.Settings;
            WaitFor(() => RemoteSiteFeed.IsAnswering(feed.Current.Notice) && settings.Current.Version > 0, FirstAnswer);

            SiteSnapshot site = feed.Current;
            PanelState? panel = site.Panels.FirstOrDefault(p => p.Id == panelId);
            string notice = !RemoteSiteFeed.IsAnswering(site.Notice) ? site.Notice?.Detail ?? string.Empty
                : settings.Current.Version == 0 ? "The Event Server has not sent its settings yet. Close and open this page again in a moment."
                : panel == null ? "The Event Server does not report this panel at the moment."
                : panel.Connection != ConnectionState.Online ? "The panel is not connected, so its points are as they were last read." : string.Empty;
            _points.Page.Fill(panel?.Name ?? name, panel, settings.Current, notice);
            FillRecording();
        }

        /// <summary>
        /// The Recording Rules tab: XProtect's rules read with the administrator's own sign-in, and where rules can come
        /// from, asked of the Event Server (which also reads the rules again for itself).
        /// </summary>
        private void FillRecording()
        {
            if (_recording == null) return;
            var problems = new List<string>();
            IReadOnlyList<ExistingRule> rules = Array.Empty<ExistingRule>();
            try
            {
                rules = ExistingRule.ReadAll(XProtectRest.ForManagementClient().Get("rules"));
            }
            catch (Exception ex)
            {
                PluginLog.Error(nameof(IntrusionEventsItemManager) + ".FillRecording", ex);
                problems.Add(ex is XProtectRestException ? ex.Message : "XProtect's rules could not be read. " + ex.GetBaseException().Message);
            }

            RecordingSources sources = RecordingSources.None;
            try
            {
                var asked = ClientLink.RecordingSources.AskAsync(TimeSpan.FromSeconds(8), CancellationToken.None);
                WaitFor(() => asked.IsCompleted, TimeSpan.FromSeconds(9));
                if (asked.IsCompleted)
                {
                    (RecordingSources found, string problem) = asked.Result;
                    sources = found;
                    if (problem.Length > 0) problems.Add(problem);
                }
                else
                {
                    problems.Add("The Event Server did not say where rules can come from.");
                }
            }
            catch (Exception ex)
            {
                PluginLog.Error(nameof(IntrusionEventsItemManager) + ".FillRecording", ex);
                problems.Add("The Event Server could not be asked where rules can come from. " + ex.GetBaseException().Message);
            }

            if (problems.Count == 0 && !sources.IsKnown) problems.Add("XProtect does not list the Intrusion Access Control systems yet, so rules cannot be made. Refresh the integration's configuration, then open this page again.");
            _recording.Page.Fill(rules, sources, Access.IntrusionAccessPlugin.PluginId, ClientLink.Feed.Current, ClientLink.Settings.Current, string.Join(" ", problems));

            // Rules on by default and not made yet (Point Alarm, Point Faulted at first): Save is offered for them.
            if (!_recording.Page.HasChanges) return;
            if (_recording.IsHandleCreated) _recording.BeginInvoke(new Action(() => ConfigurationChangedByUserHandler(this, EventArgs.Empty)));
            else ConfigurationChangedByUserHandler(this, EventArgs.Empty);
        }

        /// <summary>The panels, waiting a moment for the Event Server's first answer when the link was only just made.</summary>
        private static IReadOnlyList<PanelState> Panels()
        {
            RemoteSiteFeed feed = ClientLink.Feed;
            WaitFor(() => RemoteSiteFeed.IsAnswering(feed.Current.Notice), FirstAnswer);
            return feed.Current.Panels;
        }

        private static Item Make(PanelState panel) =>
            new Item(new FQID(EnvironmentManager.Instance.MasterSite.ServerId, Guid.Empty, panel.Id, FolderType.No, Ids.EventsKind), panel.Name);

        /// <summary>Waits, letting the Management Client paint, until the condition holds or the time is up.</summary>
        private static void WaitFor(Func<bool> condition, TimeSpan most)
        {
            var clock = Stopwatch.StartNew();
            while (!condition() && clock.Elapsed < most)
            {
                Application.DoEvents();
                Thread.Sleep(50);
            }
        }
    }

    /// <summary>The Point Events tab, as the Management Client shows a plugin's tabs: at the bottom of the page.</summary>
    internal sealed class PointEventsTab : DetailedUserControl
    {
        public PointEventsTab()
        {
            TabDisplayName = "Point Events";
            Image = PluginIcons.Point(24);
            Page = new PointEventsPage();
            Controls.Add(Page);
        }

        public PointEventsPage Page { get; }
    }

    /// <summary>The Recording Rules tab: the same rules, for every Intrusion panel, whichever panel is chosen.</summary>
    internal sealed class RecordingRulesTab : DetailedUserControl
    {
        public RecordingRulesTab()
        {
            TabDisplayName = "Recording Rules";
            Image = PluginIcons.Schedule(24);
            Page = new RecordingRulesPage();
            Controls.Add(Page);
        }

        public RecordingRulesPage Page { get; }
    }

    /// <summary>What the Intrusion Events heading says before a panel is chosen.</summary>
    internal sealed class IntrusionEventsOverview : ItemNodeUserControl
    {
        public IntrusionEventsOverview()
        {
            Font = SystemFonts.MessageBoxFont;
            Dock = DockStyle.Fill;
            var page = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 1, Padding = new Padding(16) };
            page.Controls.Add(new Label { Text = "Intrusion Events", AutoSize = true, Font = new Font(SystemFonts.MessageBoxFont.FontFamily, 13f), Margin = new Padding(3, 3, 3, 10) });
            page.Controls.Add(new Label
            {
                Text = "Choose a panel to say which of its points keep their Faulted and Restored events (motion detectors start with them off; "
                    + "alarms, troubles and bypasses are always kept), and to set XProtect's recording rules for every Intrusion panel.",
                AutoSize = true,
                MaximumSize = new Size(640, 0),
                Margin = new Padding(3),
            });
            Controls.Add(page);
        }
    }
}
