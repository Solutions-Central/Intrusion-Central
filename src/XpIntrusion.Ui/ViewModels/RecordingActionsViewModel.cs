using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows.Input;
using System.Windows.Threading;
using XpIntrusion.Core.Recording;
using XpIntrusion.Ui.Video;

namespace XpIntrusion.Ui.ViewModels
{
    /// <summary>
    /// What can be done with the recording that is on screen, beside looking at it: open it in the
    /// Smart Client's own playback, and save a clip of it. Used beside the Activity list and on an
    /// incident's Storyline. It knows nothing of XProtect: the page it is on supplies the ways to open
    /// playback, to ask where to save, and to save.
    ///
    /// Nothing here may throw into the page. Whatever goes wrong is said in words beside the buttons.
    /// </summary>
    public sealed class RecordingActionsViewModel : ObservableObject
    {
        private static readonly TimeSpan LooksEvery = TimeSpan.FromMilliseconds(300);

        private readonly ClipExportFlow _flow = new ClipExportFlow();
        private IReadOnlyList<CameraChoice> _cameras = Array.Empty<CameraChoice>();
        private DateTimeOffset? _at;
        private DateTimeOffset _now = DateTimeOffset.Now;
        private string _subject = string.Empty;
        private string _playbackProblem = string.Empty;
        private int _length;
        private int _format;
        private IClipExport? _export;
        private DispatcherTimer? _timer;

        public RecordingActionsViewModel()
        {
            OpenInPlayback = new RelayCommand(OpenPlayback);
            ChooseExport = new RelayCommand(() => Change(_flow.Choose));
            Save = new RelayCommand(Start);
            BackOut = new RelayCommand(() => Change(_flow.Close));
            Close = new RelayCommand(() => Change(_flow.Close));
            CancelExport = new RelayCommand(() => Change(_flow.CancelAsked));
            ShowInFolder = new RelayCommand(() =>
            {
                if (_flow.State != ClipExportState.Done) return;
                Try(() => FolderShower?.Invoke(_flow.Path));
            });
        }

        // ---- Supplied by the page ----

        /// <summary>Opens the Smart Client's own playback on these cameras at this moment. Throws with the reason when it cannot.</summary>
        public Action<IReadOnlyList<Guid>, DateTimeOffset>? PlaybackOpener { get; set; }

        /// <summary>Asks the operator where to save, offering a name. Null when they backed out.</summary>
        public Func<ClipFormat, string, string?>? PathAsker { get; set; }

        /// <summary>Starts saving a clip. Throws with the reason when it cannot begin.</summary>
        public Func<ClipRequest, IClipExport>? Exporter { get; set; }

        /// <summary>Puts a stretch of these cameras' recordings on the Smart Client's own export list.</summary>
        public Action<IReadOnlyList<Guid>, DateTimeOffset, DateTimeOffset>? ListAdder { get; set; }

        /// <summary>Shows a saved clip in its folder.</summary>
        public Action<string>? FolderShower { get; set; }

        /// <summary>Whether a file or folder is already there, so that nothing is written over unasked.</summary>
        public Func<string, bool> Exists { get; set; } = path => File.Exists(path) || Directory.Exists(path);

        public Func<DateTimeOffset> Clock { get; set; } = () => DateTimeOffset.Now;

        /// <summary>Told what went wrong in full, for a log. The page shows the short of it.</summary>
        public Action<string>? Log { get; set; }

        // ---- The buttons ----

        public ICommand OpenInPlayback { get; }

        /// <summary>Export Clip: shows the choices, or puts them away again.</summary>
        public ICommand ChooseExport { get; }

        /// <summary>Goes ahead with the choices made: asks where to save and starts, or adds to the export list.</summary>
        public ICommand Save { get; }

        public ICommand BackOut { get; }

        public ICommand CancelExport { get; }

        public ICommand Close { get; }

        public ICommand ShowInFolder { get; }

        // ---- What the page shows ----

        public IReadOnlyList<string> LengthChoices { get; } = ClipChoices.Lengths.Select(l => l.Name).ToList();

        public IReadOnlyList<string> FormatChoices => ClipChoices.FormatNames;

        public int SelectedLengthIndex
        {
            get => _length;
            set
            {
                int index = value < 0 || value >= ClipChoices.Lengths.Count ? 0 : value;
                if (Set(ref _length, index)) Raise(nameof(WindowText));
            }
        }

        public int SelectedFormatIndex
        {
            get => _format;
            set
            {
                int index = value < 0 || value >= ClipChoices.FormatNames.Count ? 0 : value;
                if (!Set(ref _format, index)) return;
                Raise(nameof(FormatHelp));
                Raise(nameof(SaveLabel));
            }
        }

        /// <summary>From when to when the clip runs, and of which cameras: "2:13:37 PM to 2:14:37 PM · Dock Camera".</summary>
        public string WindowText
        {
            get
            {
                if (_at == null) return string.Empty;
                KeyValuePair<DateTimeOffset, DateTimeOffset> window = ClipChoices.Window(_at.Value, Length, _now);
                string cameras = ClipChoices.CamerasText(_cameras.Select(c => c.Name).ToList());
                return ClipChoices.WindowText(window.Key, window.Value, _now) + (cameras.Length > 0 ? " · " + cameras : string.Empty);
            }
        }

        public string FormatHelp => ClipChoices.FormatHelp(Format);

        public string SaveLabel => ClipChoices.GoLabel(Format);

        public bool IsChoosing => _flow.State == ClipExportState.Choosing;

        public bool IsExporting => _flow.IsBusy;

        public bool IsOver => _flow.IsOver;

        public bool IsFailed => _flow.State == ClipExportState.Failed;

        public bool CanShowInFolder => _flow.State == ClipExportState.Done && FolderShower != null;

        public string StatusText => _flow.StatusText;

        /// <summary>How much of the bar under "Saving" is filled, and how much is not, as shares of its width.</summary>
        public System.Windows.GridLength Filled => new System.Windows.GridLength(Math.Max(0, _flow.Percent), System.Windows.GridUnitType.Star);

        public System.Windows.GridLength Unfilled => new System.Windows.GridLength(Math.Max(0, 100 - _flow.Percent), System.Windows.GridUnitType.Star);

        /// <summary>Why playback could not be opened. Empty when nothing went wrong.</summary>
        public string PlaybackProblem
        {
            get => _playbackProblem;
            private set
            {
                if (Set(ref _playbackProblem, value)) Raise(nameof(HasPlaybackProblem));
            }
        }

        public bool HasPlaybackProblem => _playbackProblem.Length > 0;

        /// <summary>
        /// Takes the recording that is now on screen: what it is of, its cameras and its moment. A clip
        /// that is being saved goes on, and goes on saying so, whatever is looked at meanwhile.
        /// </summary>
        public void SetTarget(string subject, IReadOnlyList<CameraChoice> cameras, DateTimeOffset? at, DateTimeOffset now)
        {
            bool other = at != _at || !(cameras ?? Array.Empty<CameraChoice>()).Select(c => c.Id).SequenceEqual(_cameras.Select(c => c.Id));
            _subject = subject ?? string.Empty;
            _cameras = cameras ?? Array.Empty<CameraChoice>();
            _at = _cameras.Count == 0 ? null : at;
            _now = now;
            if (!other) return;

            // Choices made for one recording are not carried over to the next. What has been saved stays said until it is closed.
            PlaybackProblem = string.Empty;
            if (_flow.State == ClipExportState.Choosing) _flow.Close();
            RaiseAll();
        }

        /// <summary>
        /// Looks at how the clip being saved is getting on. A timer does this a few times a second;
        /// it is also here to be called by hand where there is no timer.
        /// </summary>
        public void Poll()
        {
            IClipExport? export = _export;
            if (export == null) return;

            try
            {
                if (_flow.State == ClipExportState.Stopping)
                {
                    // Asked to stop: letting go of an unfinished clip stops it and takes away what it wrote.
                    LetGo();
                    _flow.Stopped();
                }
                else
                {
                    int percent = export.Progress;
                    bool stalled = _flow.Progressed(percent, export.Problem, Clock());
                    if (_flow.State == ClipExportState.Done) _flow.SavedTo(export.SavedTo);
                    if (stalled || _flow.State != ClipExportState.Exporting) LetGo();
                }
            }
            catch (Exception ex)
            {
                Log?.Invoke("Saving a clip went wrong. " + ex);
                LetGo();
                _flow.Failed("XProtect could not go on saving it.");
            }

            RaiseAll();
        }

        private ClipLength Length => ClipChoices.Lengths[_length];

        private ClipFormat Format => (ClipFormat)_format;

        private void OpenPlayback()
        {
            if (_at == null || _cameras.Count == 0) return;
            try
            {
                if (PlaybackOpener == null) throw new InvalidOperationException("Playback is not available here.");
                PlaybackOpener(_cameras.Select(c => c.Id).ToList(), _at.Value);
                PlaybackProblem = string.Empty;
            }
            catch (Exception ex)
            {
                Log?.Invoke("XProtect's playback could not be opened. " + ex);
                PlaybackProblem = "XProtect's playback could not be opened. " + Short(ex);
            }
        }

        private void Start()
        {
            if (_flow.State != ClipExportState.Choosing || _at == null || _cameras.Count == 0) return;

            try
            {
                List<Guid> cameras = _cameras.Select(c => c.Id).ToList();
                KeyValuePair<DateTimeOffset, DateTimeOffset> window = ClipChoices.Window(_at.Value, Length, Clock());

                if (Format == ClipFormat.ExportList)
                {
                    if (ListAdder == null) throw new InvalidOperationException("The export list is not available here.");
                    ListAdder(cameras, window.Key, window.Value);
                    _flow.Added();
                    RaiseAll();
                    return;
                }

                if (PathAsker == null || Exporter == null) throw new InvalidOperationException("Saving a clip is not available here.");

                // The operator may back out of the dialog. The choices then stay as they were.
                string? chosen = PathAsker(Format, ClipNaming.Suggest(_subject, _at.Value.ToOffset(_now.Offset)));
                if (string.IsNullOrWhiteSpace(chosen)) return;

                ClipPlan plan = ClipNaming.Plan(Format, chosen!, _cameras.Select(c => c.Name).ToList(), Exists);
                _export = Exporter(new ClipRequest(cameras, window.Key, window.Value, plan));
                _flow.Started(_subject, plan.Shown, Clock(), plan.Format == ClipFormat.Video ? plan.Files.Count : 1);
                Watch();
            }
            catch (Exception ex)
            {
                Log?.Invoke("A clip could not be saved. " + ex);
                LetGo();
                _flow.Failed(Short(ex));
            }

            RaiseAll();
        }

        /// <summary>Starts looking at the clip a few times a second, until it is over.</summary>
        private void Watch()
        {
            try
            {
                if (_timer == null)
                {
                    _timer = new DispatcherTimer { Interval = LooksEvery };
                    _timer.Tick += (s, e) => Poll();
                }

                _timer.Start();
            }
            catch (Exception ex)
            {
                // Without a timer the clip is still saved; the page just does not hear of it by itself.
                Log?.Invoke("The clip's progress cannot be followed. " + ex);
            }
        }

        private void LetGo()
        {
            _timer?.Stop();
            IClipExport? export = _export;
            _export = null;
            try
            {
                export?.Dispose();
            }
            catch (Exception ex)
            {
                Log?.Invoke("A clip could not be let go of. " + ex);
            }
        }

        private void Change(Action step)
        {
            Try(step);
            RaiseAll();
        }

        private void Try(Action step)
        {
            try
            {
                step();
            }
            catch (Exception ex)
            {
                Log?.Invoke("A recording action went wrong. " + ex);
            }
        }

        /// <summary>The reason as one line. What XProtect says can run to several, with details that mean nothing on a page.</summary>
        private static string Short(Exception ex)
        {
            string text = (ex.Message ?? string.Empty).Split('\r', '\n')[0].Trim();
            return text.Length == 0 ? "XProtect did not say why." : text;
        }

        private void RaiseAll()
        {
            foreach (string name in new[]
            {
                nameof(IsChoosing), nameof(IsExporting), nameof(IsOver), nameof(IsFailed), nameof(CanShowInFolder), nameof(StatusText),
                nameof(Filled), nameof(Unfilled), nameof(WindowText), nameof(FormatHelp), nameof(SaveLabel),
            })
            {
                Raise(name);
            }
        }
    }
}
