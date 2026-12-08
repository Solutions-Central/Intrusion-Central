using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Windows.Input;
using System.Windows.Media;
using XpIntrusion.Core.Events;
using XpIntrusion.Core.Feed;
using XpIntrusion.Core.Model;

namespace XpIntrusion.Ui.ViewModels
{
    /// <summary>One point that is not at rest in an area a panel would not arm.</summary>
    public sealed class OpenPointViewModel
    {
        public OpenPointViewModel(OpenPoint point, bool sayArea)
        {
            Point = point;
            Label = sayArea ? point.Label + " · " + UnitNames.Area(point.AreaNumber, point.AreaName) : point.Label;
            StatusTone tone = point.Status == PointStatus.Alarm ? StatusTone.Alarm
                : point.Status == PointStatus.Trouble ? StatusTone.Trouble
                : point.Status == PointStatus.Bypassed ? StatusTone.Bypassed
                : StatusTone.Faulted;
            PillBackground = StatusPills.Background(tone);
            PillForeground = StatusPills.Foreground(tone);
        }

        public OpenPoint Point { get; }

        public string Label { get; }

        public string StatusText => Point.StatusText;

        public Brush PillBackground { get; }

        public Brush PillForeground { get; }
    }

    /// <summary>
    /// The question asked before anything is sent to a panel. Nothing reaches a panel without the
    /// operator pressing the confirm button here. If the panel refuses, the reason stays on screen.
    /// When it refuses to arm because the area is not ready, the points that are not at rest are
    /// named, and the operator can have the panel bypass what is in the way and arm.
    /// </summary>
    public sealed class ConfirmViewModel : ObservableObject
    {
        /// <summary>More points than this are not all listed: the first ones and how many more there are.</summary>
        private const int MostListed = 8;

        private RowAction? _action;
        private SiteSnapshot _site = SiteSnapshot.Empty;
        private bool _isBusy;
        private bool _notReady;
        private bool _saidBefore;
        private int _notListed;
        private string _error = string.Empty;

        public ConfirmViewModel()
        {
            Confirm = new RelayCommand(() => Send(false));
            BypassAndArm = new RelayCommand(() => Send(true));
            Cancel = new RelayCommand(Close);
        }

        /// <summary>Where confirmed requests go. Null when the current data source cannot change anything.</summary>
        public IPanelCommands? Commands { get; set; }

        public ICommand Confirm { get; }

        /// <summary>Arms over what is open: the panel bypasses the points in the way. Only offered after the panel has refused the ordinary way.</summary>
        public ICommand BypassAndArm { get; }

        public ICommand Cancel { get; }

        public bool IsOpen => _action != null;

        public string Question => _action?.Question ?? string.Empty;

        public string Detail => _action?.Detail ?? string.Empty;

        public string ConfirmLabel => _isBusy ? "Sending…" : HasError ? "Try Again" : _action?.ConfirmLabel ?? string.Empty;

        public string CancelLabel => HasError ? "Close" : "Cancel";

        public string Error => _error;

        public bool HasError => _error.Length > 0;

        /// <summary>False while a request is on its way, so it cannot be sent twice.</summary>
        public bool IsIdle => !_isBusy;

        // ---- After a panel would not arm ----

        /// <summary>True after a panel refused to arm because of the state its points are in.</summary>
        public bool IsNotReady => _notReady && _action != null;

        /// <summary>The points that are not at rest in the areas that were to arm, as they are right now.</summary>
        public ObservableCollection<OpenPointViewModel> OpenPoints { get; } = new ObservableCollection<OpenPointViewModel>();

        public bool HasOpenPoints => IsNotReady && OpenPoints.Count > 0;

        /// <summary>"And 3 More", when there are more points than are listed.</summary>
        public string NotListedText => _notListed > 0 ? "And " + _notListed + " More" : string.Empty;

        public bool HasNotListed => IsNotReady && _notListed > 0;

        /// <summary>What to do about them.</summary>
        public string Advice { get; private set; } = string.Empty;

        /// <summary>Offered while there is something for the panel to bypass or to arm past.</summary>
        public bool CanBypassAndArm => IsNotReady && OpenPoints.Count > 0 && !_isBusy;

        public bool ShowBypassAndArm => IsNotReady && OpenPoints.Count > 0;

        /// <summary>Opens the question for an action picked from a menu.</summary>
        public void Ask(RowAction action)
        {
            _action = action ?? throw new ArgumentNullException(nameof(action));
            _error = string.Empty;
            _isBusy = false;

            // When the panel has already said the area is not ready, the operator is told before anything is sent.
            _notReady = ArmReadiness.SaidNotReady(_site, action.Request);
            _saidBefore = _notReady;
            ListOpenPoints();
            Raise(string.Empty);
        }

        /// <summary>Said over the points when the panel had already called the area not ready, before anything was asked of it.</summary>
        public string ReadyNotice => IsNotReady && _saidBefore && !HasError ? "The panel says this is not ready to arm." : string.Empty;

        public bool HasReadyNotice => ReadyNotice.Length > 0;

        /// <summary>
        /// Takes the site as it now is. While a refusal to arm is on screen, the points listed are the
        /// ones not at rest now: a door that is closed meanwhile leaves the list by itself.
        /// </summary>
        public void Apply(SiteSnapshot snapshot)
        {
            _site = snapshot ?? SiteSnapshot.Empty;
            if (_action == null || _isBusy) return;

            // What the panel says about readiness can change while the question is open: a door is closed, or one is opened.
            // A refusal that has already been given stays on screen either way.
            if (!HasError) _notReady = _saidBefore = ArmReadiness.SaidNotReady(_site, _action.Request);
            else if (!_notReady) return;
            ListOpenPoints();
            Raise(string.Empty);
        }

        private void Close()
        {
            if (_isBusy) return;
            _action = null;
            _error = string.Empty;
            _notReady = false;
            _saidBefore = false;
            ListOpenPoints();
            Raise(string.Empty);
        }

        private void ListOpenPoints()
        {
            IReadOnlyList<OpenPoint> points = _notReady && _action != null ? ArmReadiness.NotAtRest(_site, _action.Request) : Array.Empty<OpenPoint>();
            bool sayArea = points.Select(p => p.AreaNumber).Distinct().Skip(1).Any();
            List<OpenPoint> listed = points.Take(MostListed).ToList();
            _notListed = points.Count - listed.Count;
            ListSync.Apply(OpenPoints, listed, (row, point) => row.Point.Equals(point), point => new OpenPointViewModel(point, sayArea));
            Advice = _notReady ? ArmReadiness.Advice(points, Commands != null) : string.Empty;
        }

        private async void Send(bool bypassOpen)
        {
            RowAction? action = _action;
            if (action is null || _isBusy) return;

            // Bypassing what is open is only ever sent after the panel has refused the ordinary way and the points are on screen.
            if (bypassOpen && (!IsNotReady || !action.Request.IsArming)) return;

            _isBusy = true;
            _error = string.Empty;
            Raise(string.Empty);

            PanelReply reply;
            try
            {
                reply = Commands is null
                    ? PanelReply.Failed("Nothing is connected that this could be sent to.")
                    : await Commands.SendAsync(bypassOpen ? action.Request with { BypassOpen = true } : action.Request, CancellationToken.None);
            }
            catch (Exception ex)
            {
                // An async void handler must not let anything escape: it would take the host application down.
                reply = PanelReply.Failed(ex.Message);
            }

            _isBusy = false;
            if (reply.Succeeded)
            {
                _action = null;
                _notReady = false;
            }
            else
            {
                _error = reply.Message.Length > 0 ? reply.Message : "The panel did not do that.";

                // Once the panel has said the area is not ready, the points stay on screen through any later refusal.
                _notReady = _notReady || (reply.NotReady && action.Request.IsArming);
            }

            ListOpenPoints();
            Raise(string.Empty);
        }
    }
}
