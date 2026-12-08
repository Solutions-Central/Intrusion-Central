using System;
using System.Windows;
using XpIntrusion.Core.Events;

namespace XpIntrusion.Ui.ViewModels
{
    /// <summary>
    /// How wide the columns of the Activity list are. One of these is shared by the heading and every
    /// line of the list, so they always agree, and a line has its widths from the moment it is made.
    /// The list is as wide as its columns; the recording beside it takes the rest of the page.
    /// </summary>
    public sealed class EventsLayoutViewModel : ObservableObject
    {
        private readonly EventsPageLayout _layout = new EventsPageLayout();
        private bool _showPanel;

        /// <summary>However little room there is, Name is not squeezed below this before Point gives way.</summary>
        public const double SqueezedName = 140;

        // What the room on screen allows (Fit): which columns are drawn, and the most Name is drawn at.
        // Only what is drawn changes; the widths the operator chose are kept, and come back with the room.
        private double _room = double.PositiveInfinity;
        private bool _fitsPanel = true;
        private bool _fitsArea = true;
        private bool _fitsPoint = true;
        private double _nameCap = double.PositiveInfinity;

        /// <summary>Raised when the operator changes a width. Not raised when a saved arrangement is taken.</summary>
        public event EventHandler? Changed;

        public GridLength Time => Pixels(EventsColumn.Time);

        public GridLength Event => Pixels(EventsColumn.Event);

        public GridLength Point => _fitsPoint ? Pixels(EventsColumn.Point) : new GridLength(0);

        public GridLength Name => new GridLength(Math.Min(_layout[EventsColumn.Name], _nameCap));

        public GridLength Area => _fitsArea ? Pixels(EventsColumn.Area) : new GridLength(0);

        /// <summary>No width at all while there is one panel: the column would say the same thing on every line.</summary>
        public GridLength Panel => _showPanel && _fitsPanel ? Pixels(EventsColumn.Panel) : new GridLength(0);

        public bool ShowPanel
        {
            get => _showPanel;
            set
            {
                if (!Set(ref _showPanel, value)) return;
                Raise(nameof(Panel));
                Raise(nameof(PanelDrawn));
                Fit(_room);
            }
        }

        /// <summary>The Panel column is on screen: there is more than one panel, and room for it.</summary>
        public bool PanelDrawn => _showPanel && _fitsPanel;

        /// <summary>The Area column is on screen. It gives way when the page is too narrow for it and the recording.</summary>
        public bool AreaDrawn => _fitsArea;

        /// <summary>The Point column is on screen. It is the last to give way.</summary>
        public bool PointDrawn => _fitsPoint;

        /// <summary>
        /// Takes how wide the list may be, its columns together, so the recording beside it keeps its room
        /// on a narrow page (a cell of a Smart Client view). Panel gives way first, then Area; then Name is
        /// drawn narrower, down to <see cref="SqueezedName"/>; then Point gives way. The widths the operator
        /// chose are not changed.
        /// </summary>
        public void Fit(double room)
        {
            _room = room;
            double time = _layout[EventsColumn.Time], kind = _layout[EventsColumn.Event], point = _layout[EventsColumn.Point];
            double name = _layout[EventsColumn.Name], area = _layout[EventsColumn.Area], panel = _showPanel ? _layout[EventsColumn.Panel] : 0;
            double sum = time + kind + point + name + area + panel;
            bool fitsPanel = true, fitsArea = true, fitsPoint = true;
            double cap = double.PositiveInfinity;
            if (sum > room && panel > 0)
            {
                fitsPanel = false;
                sum -= panel;
            }

            if (sum > room)
            {
                fitsArea = false;
                sum -= area;
            }

            if (sum > room && name > SqueezedName)
            {
                cap = Math.Max(SqueezedName, name - (sum - room));
                sum -= name - cap;
            }

            if (sum > room) fitsPoint = false;

            bool changed = fitsPanel != _fitsPanel || fitsArea != _fitsArea || fitsPoint != _fitsPoint || !cap.Equals(_nameCap);
            _fitsPanel = fitsPanel;
            _fitsArea = fitsArea;
            _fitsPoint = fitsPoint;
            _nameCap = cap;
            if (!changed) return;
            Raise(nameof(Panel));
            Raise(nameof(Area));
            Raise(nameof(Point));
            Raise(nameof(Name));
            Raise(nameof(PanelDrawn));
            Raise(nameof(AreaDrawn));
            Raise(nameof(PointDrawn));
        }

        /// <summary>The arrangement as one line of text, for keeping between sessions.</summary>
        public string Text
        {
            get => _layout.ToText();
            set
            {
                _layout.Apply(value);
                foreach (EventsColumn column in Enum.GetValues(typeof(EventsColumn))) Raise(column.ToString());
                Fit(_room);
            }
        }

        public double Width(EventsColumn column) => _layout[column];

        /// <summary>The operator dragged a divider.</summary>
        public void Resize(EventsColumn column, double width)
        {
            if (!_layout.Set(column, width)) return;
            Raise(column.ToString());
            Fit(_room);
            Changed?.Invoke(this, EventArgs.Empty);
        }

        /// <summary>Back to the width the column was designed with.</summary>
        public void Reset(EventsColumn column) => Resize(column, EventsPageLayout.Default(column));

        private GridLength Pixels(EventsColumn column) => new GridLength(_layout[column]);
    }
}
