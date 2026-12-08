using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Media;
using XpIntrusion.Core.Events;
using XpIntrusion.Core.Feed;
using XpIntrusion.Core.Model;
using XpIntrusion.Ui.Video;

namespace XpIntrusion.Ui.ViewModels
{
    /// <summary>
    /// An Intrusion Point Video cell: waiting, or showing one point live with the cameras linked to it, chosen by
    /// <see cref="PointVideoChooser"/> from what happens after the cell starts.
    /// </summary>
    public sealed class PointVideoViewModel : ObservableObject
    {
        /// <summary>
        /// Events already in the history when the cell first sees it are passed over, except ones this recent: a
        /// history that was empty, or arrives just after the cell starts, may already hold what has just happened.
        /// </summary>
        private static readonly TimeSpan JustBefore = TimeSpan.FromMinutes(1);

        private readonly PointVideoChooser _chooser = new PointVideoChooser(PointVideoSettings.Default);
        private Dictionary<Guid, string> _panelNames = new Dictionary<Guid, string>();
        private IReadOnlyList<CameraChoice> _cameras = Array.Empty<CameraChoice>();
        private long _seen = -1;
        private DateTimeOffset _now = DateTimeOffset.Now;
        private DateTimeOffset _startedAt = DateTimeOffset.Now;

        /// <summary>Which cameras go with a point. Without it no point has any.</summary>
        public CameraLookup? CameraLookup { get; set; }

        /// <summary>
        /// A camera's name, or null when it cannot be shown (gone, or not this operator's to see): for the camera shown
        /// while waiting. Without it the waiting screen is shown instead.
        /// </summary>
        public Func<Guid, string?>? CameraName { get; set; }

        /// <summary>
        /// These cameras are to be shown live, now. The flag is true for something new on screen (a zoom left from
        /// before goes), false when the same is asked for again (the cell came back into view).
        /// </summary>
        public event Action<IReadOnlyList<Guid>, bool>? VideoWanted;

        /// <summary>No video is to be shown: the cell is waiting, or the point has no camera.</summary>
        public event EventHandler? VideoCleared;

        /// <summary>What the cell shows video for, and for how long. Kept with the view by whoever hosts the cell.</summary>
        public PointVideoSettings Settings
        {
            get => _chooser.Settings;
            set
            {
                if (value == null) return;
                Guid waitingBefore = _chooser.Settings.WaitingCamera;
                if (_chooser.Use(value) || (_chooser.Current == null && value.WaitingCamera != waitingBefore)) Shown();
                else RaiseWaiting();
            }
        }

        /// <summary>Starts watching from this moment: what happened before is not shown.</summary>
        public void Start(DateTimeOffset now)
        {
            _now = now;
            _startedAt = now;
            _seen = -1;
        }

        /// <summary>Takes the panels' names, for the waiting lines.</summary>
        public void SetPanels(SiteSnapshot snapshot)
        {
            var names = snapshot.Panels.GroupBy(p => p.Id).ToDictionary(g => g.Key, g => g.First().Name);
            if (names.Count == _panelNames.Count && names.All(n => _panelNames.TryGetValue(n.Key, out string? old) && old == n.Value)) return;
            _panelNames = names;
            RaiseWaiting();
        }

        /// <summary>Takes the history as it now is; only what is new since last time counts.</summary>
        public void TakeEvents(IReadOnlyList<PanelEvent> all, DateTimeOffset now)
        {
            _now = now;
            if (all == null || all.Count == 0) return;
            long newest = all.Max(e => e.Number);
            List<PanelEvent> fresh;
            if (_seen < 0)
            {
                fresh = all.Where(e => e.Number > 0 && e.At >= _startedAt - JustBefore).OrderBy(e => e.Number).ToList();
            }
            else
            {
                fresh = all.Where(e => e.Number > _seen).OrderBy(e => e.Number).ToList();
            }

            _seen = Math.Max(_seen, newest);
            if (fresh.Count > 0 && _chooser.Take(fresh, now)) Shown();
        }

        /// <summary>The clock moved on: the age changes, and the cell may go back to waiting.</summary>
        public void Tick(DateTimeOffset now)
        {
            _now = now;
            if (_chooser.Tick(now)) Shown();
            else if (_chooser.Current != null) Raise(nameof(WhenText));
            else if (_chooser.LastShown != null) Raise(nameof(LastShownText));
        }

        /// <summary>Asks again for the video of what is on screen: the cell was hidden, and is in view again.</summary>
        public void ShowAgain()
        {
            if (ShowsVideo && _cameras.Count > 0) VideoWanted?.Invoke(_cameras.Select(c => c.Id).ToList(), false);
        }

        public bool IsWaiting => _chooser.Current == null;

        public bool IsShowing => _chooser.Current != null;

        /// <summary>Waiting, with the camera chosen for that shown live.</summary>
        public bool IsWaitingOnCamera => _chooser.Current == null && _cameras.Count > 0;

        /// <summary>Waiting, with the waiting screen: no camera chosen for waiting, or it cannot be shown.</summary>
        public bool ShowsWaitingScreen => _chooser.Current == null && _cameras.Count == 0;

        /// <summary>Pictures are on screen: a point's, or the camera shown while waiting.</summary>
        public bool ShowsVideo => IsShowing || IsWaitingOnCamera;

        /// <summary>The line over the camera shown while waiting: "Waiting for Alarm, Open or Bypassed · On 6 points · Headquarters".</summary>
        public string WaitingLine => WaitingTitle + " · " + WaitingDetail;

        public string WaitingTitle => PointVideoText.Waiting(Settings);

        public string WaitingDetail => PointVideoText.Watching(Settings, _panelNames);

        public bool HasLastShown => _chooser.LastShown != null;

        public string LastShownText => _chooser.LastShown == null ? string.Empty : PointVideoText.LastShown(_chooser.LastShown, _now);

        private PointVideoKinds Kind => _chooser.Current == null ? PointVideoKinds.None : PointVideoSettings.KindOf(_chooser.Current);

        public string PillText => PointVideoText.Label(Kind);

        public Brush PillBackground => StatusPills.Background(Tone);

        public Brush PillForeground => StatusPills.Foreground(Tone);

        private StatusTone Tone => Kind == PointVideoKinds.Alarm ? StatusTone.Alarm
            : Kind == PointVideoKinds.Open ? StatusTone.Faulted
            : Kind == PointVideoKinds.Bypassed ? StatusTone.Bypassed
            : StatusTone.Normal;

        /// <summary>"P14 - Loading Dock Door".</summary>
        public string Title => _chooser.Current == null ? string.Empty : UnitNames.Of(_chooser.Current);

        /// <summary>"A2 - Warehouse · Headquarters".</summary>
        public string Where => _chooser.Current == null ? string.Empty : PointVideoText.Where(_chooser.Current);

        public string WhenText => _chooser.Current == null ? string.Empty : PointVideoText.When(_chooser.Current, _now);

        public bool HasCameras => ShowsVideo && _cameras.Count > 0;

        public bool HasNoCameras => IsShowing && _cameras.Count == 0;

        public bool HasTwoCameras => IsShowing && _cameras.Count > 1;

        public string Camera1Name => _cameras.Count > 0 ? _cameras[0].Name : string.Empty;

        public string Camera2Name => _cameras.Count > 1 ? _cameras[1].Name : string.Empty;

        /// <summary>Something else is on screen now, or nothing: the cameras are looked up and the video asked for.</summary>
        private void Shown()
        {
            PanelEvent? current = _chooser.Current;
            IReadOnlyList<CameraChoice>? cameras = null;
            if (current != null)
            {
                try
                {
                    cameras = CameraLookup?.Invoke(current.PanelId, current.AreaNumber, current.PointNumber, CameraSubject.Point);
                }
                catch (Exception)
                {
                    // Not being able to find the cameras shows as there being none.
                }
            }

            // Waiting: the camera chosen for that, when there is one and it can be shown.
            if (current == null && Settings.WaitingCamera != Guid.Empty)
            {
                string? name = null;
                try
                {
                    name = CameraName?.Invoke(Settings.WaitingCamera);
                }
                catch (Exception)
                {
                    // A camera that cannot be looked up is not shown; the waiting screen is.
                }

                if (name != null) cameras = new[] { new CameraChoice(Settings.WaitingCamera, name) };
            }

            // Two at most: that is how many a point can have, and how many the cell has room for.
            _cameras = (cameras ?? Array.Empty<CameraChoice>()).Take(2).ToList();
            foreach (string name in new[]
            {
                nameof(IsWaiting), nameof(IsShowing), nameof(IsWaitingOnCamera), nameof(ShowsWaitingScreen), nameof(ShowsVideo), nameof(PillText), nameof(PillBackground),
                nameof(PillForeground), nameof(Title), nameof(Where), nameof(WhenText), nameof(HasCameras), nameof(HasNoCameras), nameof(HasTwoCameras), nameof(Camera1Name),
                nameof(Camera2Name),
            })
            {
                Raise(name);
            }

            RaiseWaiting();
            if (_cameras.Count > 0) VideoWanted?.Invoke(_cameras.Select(c => c.Id).ToList(), true);
            else VideoCleared?.Invoke(this, EventArgs.Empty);
        }

        private void RaiseWaiting()
        {
            Raise(nameof(WaitingTitle));
            Raise(nameof(WaitingDetail));
            Raise(nameof(WaitingLine));
            Raise(nameof(HasLastShown));
            Raise(nameof(LastShownText));
        }
    }
}
