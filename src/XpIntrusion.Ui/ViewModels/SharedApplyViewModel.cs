using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Input;
using System.Windows.Media;
using XpIntrusion.Core.Shared;

namespace XpIntrusion.Ui.ViewModels
{
    /// <summary>A line of the plan: what changes and on how many panels.</summary>
    public sealed class SharedPlanLine
    {
        public SharedPlanLine(string text, int panels)
        {
            Text = text;
            Panels = panels.ToString(System.Globalization.CultureInfo.CurrentCulture);
        }

        public string Text { get; }

        public string Panels { get; }
    }

    /// <summary>A panel that refused something.</summary>
    public sealed class RefusalLine
    {
        public RefusalLine(string panel, string reason)
        {
            Panel = panel;
            Reason = reason;
        }

        public string Panel { get; }

        public string Reason { get; }
    }

    /// <summary>Something changed at a panel that XProtect manages: put it back, or keep the panel's.</summary>
    public sealed class DifferenceLine
    {
        public DifferenceLine(string panel, PanelDifference difference, ICommand putBack, ICommand keep)
        {
            Panel = panel;
            Text = difference.What + ": " + difference.PanelHas + " at the panel; XProtect says " + difference.SharedSays + ".";
            Origin = difference.ChangedAtPanel ? "Changed at a keypad or in RPS" : "Not as XProtect last wrote it";
            PutBack = putBack;
            Keep = keep;
        }

        public string Panel { get; }

        public string Text { get; }

        public string Origin { get; }

        public ICommand PutBack { get; }

        public ICommand Keep { get; }
    }

    /// <summary>
    /// Review and Apply: what applying would change, panel by panel (from the Event Server's preview); then the
    /// apply itself, with progress across the panels; and what was changed at panels since XProtect wrote them.
    /// </summary>
    public sealed class SharedApplyViewModel : ObservableObject
    {
        private bool _isApplying;
        private bool _applied;
        private bool _nothingSent;
        private string _result = string.Empty;
        private bool _resultIsProblem;

        internal SharedApplyViewModel(SharedViewModel owner)
        {
            Owner = owner;
            Apply = new RelayCommand(async () => await ApplyAsync());
            Back = new RelayCommand(() => Owner.CloseApply?.Invoke());
            Reload = new RelayCommand(async () =>
            {
                try
                {
                    await Owner.PreviewAsync();
                    await Owner.LoadAsync(reloadModel: false);
                }
                catch (Exception ex)
                {
                    Result = "Could not read the panels' state: " + ex.Message;
                }
            });
        }

        internal SharedViewModel Owner { get; }

        public ICommand Apply { get; }

        public ICommand Back { get; }

        public ICommand Reload { get; }

        public string Title
        {
            get
            {
                int changes = Owner.ChangeCount;
                int panels = Owner.Plan.Count(p => p.Changes.Count > 0);
                if (changes == 0) return !_applied ? "Nothing to Apply" : _nothingSent ? "Saved, Nothing Sent" : "Applied";
                return "Apply " + changes + (changes == 1 ? " Change" : " Changes") + (panels > 0 ? " to " + panels + (panels == 1 ? " Panel" : " Panels") : string.Empty);
            }
        }

        public string Note => "Each panel is changed and read back on its own; one panel failing does not stop the others. Panels that are offline catch up when they reconnect.";

        /// <summary>The preview, grouped: "Change · N panels".</summary>
        public IReadOnlyList<SharedPlanLine> PlanLines
        {
            get
            {
                var lines = SharedText.GroupChanges(Owner.Plan).Select(l => new SharedPlanLine(l.Text, l.Panels)).ToList();

                // New passcodes travel only with Apply, so the Event Server's preview cannot know of them.
                foreach (Guid id in Owner.Passcodes.Keys)
                {
                    Person? p = Owner.Working.People.FirstOrDefault(x => x.Id == id);
                    if (p != null) lines.Add(new SharedPlanLine(p.Name + " · new passcode", SharedGroups.PanelsOf(p, Owner.Working.Groups).Count));
                }

                return lines;
            }
        }

        public bool HasChangeLines => HasPlan || ShowLocalChanges;

        /// <summary>The changes made here, before the Event Server has said what they mean per panel.</summary>
        public IReadOnlyList<string> LocalChanges => Owner.LocalChanges;

        public bool HasPlan => PlanLines.Count > 0;

        public bool ShowLocalChanges => !HasPlan && Owner.HasChanges;

        public IReadOnlyList<string> Warnings => Owner.PlanWarnings;

        public bool HasWarnings => Warnings.Count > 0;

        public IReadOnlyList<string> Problems => Owner.Problems;

        public bool HasProblems => Problems.Count > 0;

        public bool CanApply => Owner.MayConfigure && Owner.HasChanges && !Owner.HasProblems && !_isApplying;

        public bool IsApplying
        {
            get => _isApplying;
            private set
            {
                if (Set(ref _isApplying, value))
                {
                    Raise(nameof(CanApply));
                    Raise(nameof(ShowsRunInBackground));
                }
            }
        }

        public string Result
        {
            get => _result;
            private set
            {
                if (Set(ref _result, value)) Raise(nameof(HasResult));
            }
        }

        public bool HasResult => _result.Length > 0;

        public Brush ResultBrush => _resultIsProblem ? SharedViewModel.ProblemBrush : SharedViewModel.DoneBrush;

        // Progress across all panels, from their sync state.
        public string Done => Count(PanelSyncState.InStep);

        public string Sending => Count(PanelSyncState.Applying);

        public string Waiting => Count(PanelSyncState.Waiting);

        public string Refused => RefusedCount.ToString(System.Globalization.CultureInfo.CurrentCulture);

        private int RefusedCount => Owner.Sync.Count(s => s.State == PanelSyncState.Refused || s.State == PanelSyncState.NotReady);

        /// <summary>The count is amber only when something was refused or is not ready; a zero is just a zero.</summary>
        public bool HasRefusedOrNotReady => RefusedCount > 0;

        /// <summary>A panel is in shared programming: the counts and the bar mean something.</summary>
        public bool HasPanels => Owner.Sync.Count > 0;

        public bool HasNoPanels => !HasPanels;

        public string NoPanelsNote => "No panel is in shared programming yet. A panel joins when someone has access on it, or a shared schedule or holiday calendar is set for it.";

        /// <summary>Leaving the page while panels are still being written, or wait offline, lets them finish on their own.</summary>
        public bool ShowsRunInBackground => _isApplying || Owner.Sync.Any(s => s.State == PanelSyncState.Applying || s.State == PanelSyncState.Waiting);

        public double Progress => Owner.Sync.Count == 0 ? 0 : 100.0 * Owner.Sync.Count(s => s.State == PanelSyncState.InStep) / Owner.Sync.Count;

        public bool HasRefusals => Refusals.Count > 0;

        public IReadOnlyList<RefusalLine> Refusals => Owner.Sync
            .Where(s => s.State == PanelSyncState.Refused || s.State == PanelSyncState.NotReady || s.Refusals.Count > 0)
            .SelectMany(s => (s.Refusals.Count > 0 ? s.Refusals : new[] { s.State == PanelSyncState.NotReady ? "Not ready: a shared schedule's slot is not set to its action at the panel." : "Refused." })
                .Select(r => new RefusalLine(Owner.PanelName(s.PanelId), r)))
            .OrderBy(r => r.Panel, StringComparer.CurrentCultureIgnoreCase).ToList();

        public IReadOnlyList<DifferenceLine> Differences => Owner.Sync.SelectMany(s => s.Differences.Select(d => new DifferenceLine(
                Owner.PanelName(d.PanelId),
                d,
                new RelayCommand(async () => await AnswerAsync(d.Key, DifferenceAnswer.PutBack)),
                new RelayCommand(async () => await AnswerAsync(d.Key, DifferenceAnswer.KeepPanels)))))
            .OrderBy(d => d.Panel, StringComparer.CurrentCultureIgnoreCase).ToList();

        public bool HasDifferences => Differences.Count > 0;

        public bool HasNoDifferences => !HasDifferences;

        public bool CanAnswer => Owner.MayConfigure;

        public string ReadOnlyReason => Owner.ReadOnlyReason;

        public bool IsReadOnly => !Owner.MayConfigure;

        private string Count(PanelSyncState state) => Owner.Sync.Count(s => s.State == state).ToString("N0", System.Globalization.CultureInfo.CurrentCulture);

        internal void Opened()
        {
            _applied = false;
            _nothingSent = false;
            Result = string.Empty;
            if (Owner.HasChanges) _ = Owner.PreviewAsync();
            RaiseAll();
        }

        internal void Refresh() => RaiseAll();

        internal void PlanChanged() => RaiseAll();

        internal void SyncChanged()
        {
            foreach (string n in new[]
            {
                nameof(Done), nameof(Sending), nameof(Waiting), nameof(Refused), nameof(HasRefusedOrNotReady), nameof(HasPanels), nameof(HasNoPanels), nameof(ShowsRunInBackground),
                nameof(Progress), nameof(Refusals), nameof(HasRefusals), nameof(Differences), nameof(HasDifferences), nameof(HasNoDifferences),
            })
            {
                Raise(n);
            }
        }

        private void RaiseAll()
        {
            Raise(string.Empty);
        }

        private async Task ApplyAsync()
        {
            // An async handler must let nothing escape: it would take the Smart Client down.
            try
            {
                if (!CanApply) return;
                IsApplying = true;
                Result = "Sending to the Event Server…";
                _resultIsProblem = false;
                SharedSaveResult? saved = await Owner.SaveAsync();
                if (saved == null) return;
                if (saved.Problem != null)
                {
                    _resultIsProblem = true;
                    Result = saved.Problem;
                }
                else
                {
                    _applied = true;
                    _nothingSent = saved.PanelsAffected == 0;
                    Result = _nothingSent
                        ? SharedText.NothingSent(Owner.Working)
                        : "Saved. The Event Server is applying it to " + saved.PanelsAffected + (saved.PanelsAffected == 1 ? " panel" : " panels") + "; progress shows below. You can leave this page.";
                }
            }
            catch (Exception ex)
            {
                _resultIsProblem = true;
                Result = "Could not apply: " + ex.Message;
            }
            finally
            {
                IsApplying = false;
                RaiseAll();
            }
        }

        private async Task AnswerAsync(string key, DifferenceAnswer answer)
        {
            try
            {
                await Owner.AnswerAsync(key, answer);
            }
            catch (Exception ex)
            {
                _resultIsProblem = true;
                Result = "Could not answer that difference: " + ex.Message;
            }
        }
    }
}
