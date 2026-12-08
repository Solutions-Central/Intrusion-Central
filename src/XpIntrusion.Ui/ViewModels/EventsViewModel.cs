using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Windows.Input;
using System.Windows.Media;
using XpIntrusion.Core.Events;
using XpIntrusion.Core.Model;
using XpIntrusion.Ui.Video;

namespace XpIntrusion.Ui.ViewModels
{
    /// <summary>One line of the Events list: an event that can be selected, or the heading for a day.</summary>
    public sealed class EventRowViewModel : ObservableObject
    {
        private static readonly Brush Clear = Frozen("#00000000");
        private static readonly Brush Chosen = Frozen("#202936");

        private bool _isSelected;

        public EventRowViewModel(EventRow row, EventsLayoutViewModel layout, Action<EventRowViewModel> select)
        {
            Row = row;
            Layout = layout;
            Select = new RelayCommand(() => select(this));
        }

        /// <summary>What this line shows. Two lines that show the same are the same line.</summary>
        public EventRow Row { get; }

        /// <summary>The column widths, shared with the heading and every other line.</summary>
        public EventsLayoutViewModel Layout { get; }

        public ICommand Select { get; }

        public long Number => Row.Number;

        public bool IsDay => Row.IsDay;

        public bool IsEvent => !Row.IsDay;

        public string DayText => Row.DayText;

        public string TimeText => Row.TimeText;

        public string Label => Row.Label;

        public Brush PillBackground => StatusPills.Background(Row.Tone);

        public Brush PillForeground => StatusPills.Foreground(Row.Tone);

        public string PointText => Row.PointText;

        public string Name => Row.Name;

        public string Area => Row.Area;

        public string Panel => Row.Panel;

        public string AccessibleName => Row.Label + ", " + Row.Name + ", " + Row.TimeText;

        public bool IsSelected
        {
            get => _isSelected;
            set
            {
                if (Set(ref _isSelected, value)) Raise(nameof(RowBackground));
            }
        }

        public Brush RowBackground => _isSelected ? Chosen : Clear;

        private static Brush Frozen(string color)
        {
            var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(color));
            brush.Freeze();
            return brush;
        }
    }

    /// <summary>
    /// The Events page: what happened, newest first, with three filters, and beside it the recording
    /// for the event that is selected. The recording shows both of the event's cameras at the same
    /// moment. Moving through it is left to whoever supplies the video: in the Smart Client that is
    /// XProtect's own timeline.
    /// </summary>
    public sealed class EventsViewModel : ObservableObject
    {
        private IReadOnlyList<PanelEvent> _events = Array.Empty<PanelEvent>();
        private List<KeyValuePair<Guid, string>> _panels = new List<KeyValuePair<Guid, string>>();
        private IReadOnlyList<string> _panelChoices = new[] { "All Panels" };
        private IReadOnlyList<CameraChoice> _cameras = Array.Empty<CameraChoice>();
        private DateTimeOffset _now = DateTimeOffset.Now;
        private PanelEvent? _selected;
        private int _type;
        private int _panel;
        private int _range;
        private string _summary = "No Events";
        private string _olderNote = string.Empty;
        private string _footer = string.Empty;
        private bool _isEmpty = true;

        // The custom range: dates and times the operator chose, and what was found between them.
        private IReadOnlyList<PanelEvent> _found = Array.Empty<PanelEvent>();
        private int _foundTotal;
        private int _searches;
        private bool _isSearching;
        private bool _customChosen;
        private TimeSpan _fromTime = TimeSpan.Zero;
        private TimeSpan _toTime = new TimeSpan(23, 59, 0);
        private string _fromTimeText = TimeOfDay.Format(TimeSpan.Zero);
        private string _toTimeText = TimeOfDay.Format(new TimeSpan(23, 59, 0));
        private string _customProblem = string.Empty;
        private DateTimeOffset _searchedAt = DateTimeOffset.MinValue;

        private bool _isCompact;

        /// <summary>
        /// Shown in a cell of a Smart Client view rather than filling the Intrusion tab: a smaller title and
        /// tighter margins, so the list and the recording have the room.
        /// </summary>
        public bool IsCompact
        {
            get => _isCompact;
            set
            {
                if (!Set(ref _isCompact, value)) return;
                Raise(nameof(ShowsPanelFilter));
            }
        }

        private bool _isNarrow;

        /// <summary>The cell the page is in, for its maximize button. One that cannot maximize shows no button (the tab).</summary>
        public CellFrameViewModel Cell { get; set; } = new CellFrameViewModel();

        /// <summary>
        /// Too narrow for the list and the recording side by side (a small cell of a view): the list fills the page,
        /// and an event's recording takes its place until Back to List.
        /// </summary>
        public bool IsNarrow
        {
            get => _isNarrow;
            set
            {
                if (!Set(ref _isNarrow, value)) return;
                RaiseNarrow();
            }
        }

        /// <summary>The list is on screen: always, except while a narrow page shows an event's recording in its place.</summary>
        public bool ShowsList => !_isNarrow || _selected == null;

        /// <summary>The recording's card is on screen: always beside the list, or in its place on a narrow page once an event is picked.</summary>
        public bool ShowsRecording => !_isNarrow || _selected != null;

        /// <summary>The way back from an event's recording to the list, on a narrow page.</summary>
        public bool ShowsBack => _isNarrow && _selected != null;

        /// <summary>Lets go of the event and shows the list again.</summary>
        public ICommand BackToList => _backToList ??= new RelayCommand(() => Choose(null));

        private ICommand? _backToList;

        /// <summary>
        /// The Panel filter, except in a cell of a view with only one panel, where it could only ever say
        /// "All Panels" or that one panel, and the row needs the room.
        /// </summary>
        public bool ShowsPanelFilter => !_isCompact || _panels.Count > 1;

        private void RaiseNarrow()
        {
            Raise(nameof(ShowsList));
            Raise(nameof(ShowsRecording));
            Raise(nameof(ShowsBack));
        }

        public EventsViewModel()
        {
            From = new DatePickViewModel(DateTime.Today);
            To = new DatePickViewModel(DateTime.Today);
            From.Changed += (s, e) => RunSearch();
            To.Changed += (s, e) => RunSearch();
            JumpToEvent = new RelayCommand(() =>
            {
                if (_selected != null && _cameras.Count > 0) SeekRequested?.Invoke(_selected.At);
            });
        }

        public ObservableCollection<EventRowViewModel> Rows { get; } = new ObservableCollection<EventRowViewModel>();

        /// <summary>How wide the columns and the recording are. The operator can change them.</summary>
        public EventsLayoutViewModel Layout { get; } = new EventsLayoutViewModel();

        /// <summary>Says which cameras go with an event. Set by whoever hosts the screens; without it there are none.</summary>
        public CameraLookup? CameraLookup { get; set; }

        /// <summary>Raised to show these cameras' recordings, standing still at the moment of the event.</summary>
        public event Action<IReadOnlyList<Guid>, DateTimeOffset>? RecordingRequested;

        /// <summary>Raised to bring the recording back to a moment and leave it standing still.</summary>
        public event Action<DateTimeOffset>? SeekRequested;

        /// <summary>Raised when there is no longer a recording to show.</summary>
        public event EventHandler? RecordingCleared;

        /// <summary>Back to the moment of the event, from wherever the timeline was taken.</summary>
        public ICommand JumpToEvent { get; }

        /// <summary>Open in Playback and Export Clip, for the selected event's recording.</summary>
        public RecordingActionsViewModel Recording { get; } = new RecordingActionsViewModel();

        public IReadOnlyList<string> RangeChoices => EventList.RangeChoices;

        public IReadOnlyList<string> TypeChoices => EventList.TypeChoices;

        public IReadOnlyList<string> PanelChoices
        {
            get => _panelChoices;
            private set => Set(ref _panelChoices, value);
        }

        public int SelectedRangeIndex
        {
            get => _range;
            set
            {
                if (value < 0 || !Set(ref _range, value)) return;
                Raise(nameof(IsCustom));
                if (!IsCustom)
                {
                    Refresh();
                    return;
                }

                // The first time, it starts as the whole of today.
                if (!_customChosen)
                {
                    _customChosen = true;
                    From.Today = To.Today = () => _now.Date;
                    From.Date = _now.Date;
                    To.Date = _now.Date;
                }

                RunSearch();
            }
        }

        public int SelectedTypeIndex
        {
            get => _type;
            set
            {
                if (value >= 0 && Set(ref _type, value)) Refresh();
            }
        }

        public int SelectedPanelIndex
        {
            get => _panel;
            set
            {
                if (value >= 0 && Set(ref _panel, value)) Refresh();
            }
        }

        // ---- Finding by what was typed ----

        private string _find = string.Empty;
        private System.Windows.Threading.DispatcherTimer? _findTimer;

        /// <summary>
        /// Words the operator typed to narrow the list by: a point number, a name, an area, a panel, a
        /// person, or what happened. The list follows as it is typed. A custom range is searched on the
        /// Event Server, so that waits until the typing has paused.
        /// </summary>
        public string FindText
        {
            get => _find;
            set
            {
                if (!Set(ref _find, value ?? string.Empty)) return;
                Raise(nameof(HasFindText));
                if (!Searched)
                {
                    Rebuild();
                    return;
                }

                if (_findTimer == null)
                {
                    _findTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
                    _findTimer.Tick += (s, e) =>
                    {
                        _findTimer.Stop();
                        RunSearch();
                    };
                }

                _findTimer.Stop();
                _findTimer.Start();
            }
        }

        public bool HasFindText => _find.Length > 0;

        // ---- Saving the list as a file ----

        /// <summary>The events the filters ask for right now, newest first: every one that is held, not only the ones the page has room to list.</summary>
        private List<PanelEvent> Listed()
        {
            if (Searched) return _shown.OrderByDescending(e => e.At).ThenByDescending(e => e.Number).ToList();
            Guid? panel = _panel > 0 && _panel <= _panels.Count ? _panels[_panel - 1].Key : (Guid?)null;
            return EventList.Select(_events, (EventTypeFilter)_type, panel, (EventRange)_range, _now, _find);
        }

        public bool CanExport => Rows.Count > 0;

        /// <summary>The list as a file a spreadsheet opens.</summary>
        public string CsvText => EventList.ToCsv(Listed(), _now.Offset);

        public string CsvFileName => "Activity " + _now.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture) + ".csv";

        // ---- The custom range ----

        /// <summary>
        /// Finds events by date and time, as far back as the history is kept. Set by whoever hosts
        /// the screens; without it the events held here are searched, which reach back a week.
        /// </summary>
        public IEventSearch? Search { get; set; }

        /// <summary>
        /// True when <see cref="Search"/> asks the Event Server, which holds the whole history. Then every
        /// range is searched there, filters and all, and what happens after is added here as it comes:
        /// with hundreds of panels a day is hundreds of thousands of events, far more than a client holds.
        /// </summary>
        public bool SearchesHistory { get; set; }

        /// <summary>True while the time range is the operator's own dates and times.</summary>
        public bool IsCustom => _range == (int)EventRange.Custom;

        /// <summary>True while the list is the answer to a search, not taken from the events held here.</summary>
        private bool Searched => IsCustom || (SearchesHistory && Search != null && !_searchFailed);

        // A fixed range searched on the Event Server: the events held here newer than this were not yet in its answer.
        private long _searchedAfter;
        private string _foundFor = string.Empty;
        private bool _searchFailed;
        private IReadOnlyList<PanelEvent> _shown = Array.Empty<PanelEvent>();

        /// <summary>How the search page re-asks for a fixed range, to drop what has fallen out of it and count afresh.</summary>
        private static readonly TimeSpan FixedRangeRefresh = TimeSpan.FromSeconds(60);

        private TimeSpan FixedSpan => (EventRange)_range == EventRange.LastHour ? TimeSpan.FromHours(1)
            : (EventRange)_range == EventRange.Last7Days ? TimeSpan.FromDays(7) : TimeSpan.FromHours(24);

        /// <summary>The day the range starts on.</summary>
        public DatePickViewModel From { get; }

        /// <summary>The day the range ends on.</summary>
        public DatePickViewModel To { get; }

        /// <summary>The time of day the range starts at, as typed: "8", "8:30 pm", "0830". Shown back as "8:30 PM".</summary>
        public string FromTimeText
        {
            get => _fromTimeText;
            set => SetTime(value, ref _fromTime, ref _fromTimeText, "From");
        }

        /// <summary>The time of day the range ends at. The whole of that minute is included.</summary>
        public string ToTimeText
        {
            get => _toTimeText;
            set => SetTime(value, ref _toTime, ref _toTimeText, "To");
        }

        /// <summary>Why the range cannot be searched, or why the search failed. Empty when all is well.</summary>
        public string CustomProblem
        {
            get => _customProblem;
            private set
            {
                if (Set(ref _customProblem, value)) Raise(nameof(HasCustomProblem));
            }
        }

        public bool HasCustomProblem => IsCustom && _customProblem.Length > 0;

        private void SetTime(string? typed, ref TimeSpan time, ref string text, string which)
        {
            if (!TimeOfDay.TryParse(typed, out TimeSpan parsed))
            {
                // What was typed stays, so it can be put right, and nothing is searched with a time that was not meant.
                text = typed ?? string.Empty;
                _found = Array.Empty<PanelEvent>();
                _foundTotal = 0;
                _searches++;
                _isSearching = false;
                CustomProblem = which + " needs a time of day, such as 8:30 AM or 20:30.";
                Raise(nameof(FromTimeText));
                Raise(nameof(ToTimeText));
                Rebuild();
                return;
            }

            time = parsed;
            text = TimeOfDay.Format(parsed);
            Raise(nameof(FromTimeText));
            Raise(nameof(ToTimeText));
            RunSearch();
        }

        /// <summary>The moments the custom range runs between, in the operator's own time, or why there are none.</summary>
        private bool TryWindow(out DateTimeOffset from, out DateTimeOffset to, out string problem)
        {
            from = to = default;
            problem = string.Empty;
            if (!TimeOfDay.TryParse(_fromTimeText, out _)) problem = "From needs a time of day, such as 8:30 AM or 20:30.";
            else if (!TimeOfDay.TryParse(_toTimeText, out _)) problem = "To needs a time of day, such as 8:30 AM or 20:30.";
            if (problem.Length > 0) return false;

            // The dates are days on the operator's calendar, with no time zone of their own: they are read in the
            // same time zone the page shows its times in.
            DateTime At(DateTime day, TimeSpan time) => DateTime.SpecifyKind(day.Date + time, DateTimeKind.Unspecified);
            from = new DateTimeOffset(At(From.Date, _fromTime), _now.Offset);

            // The whole of the last minute: "to 5:00 PM" includes what happened at 5:00:30.
            to = new DateTimeOffset(At(To.Date, _toTime), _now.Offset).AddSeconds(59.999);
            if (to < from)
            {
                problem = "From is after To.";
                return false;
            }

            return true;
        }

        /// <summary>The list as the filters now ask for it: searched for a custom range, taken from what is held otherwise.</summary>
        private void Refresh()
        {
            // A search that failed is tried again whenever the filters change.
            _searchFailed = false;
            if (Searched) RunSearch();
            else Rebuild();
        }

        /// <summary>Searches the custom range. The answer to an earlier search is dropped when a newer one has been asked.</summary>
        private async void RunSearch()
        {
            // An async void handler must not let anything escape, from any part of it: it would take the host application down.
            try
            {
                await SearchCustomRange();
            }
            catch (Exception ex)
            {
                _isSearching = false;
                _found = Array.Empty<PanelEvent>();
                _foundTotal = 0;
                _customProblem = "The search could not be done. " + ex.Message;
                Raise(string.Empty);
            }
        }

        private async System.Threading.Tasks.Task SearchCustomRange()
        {
            if (!Searched) return;

            int asked = ++_searches;
            DateTimeOffset from, to;
            string problem = string.Empty;
            bool custom = IsCustom;
            if (!custom)
            {
                // Up to a day past now: whatever comes while the answer is on its way is added here.
                from = _now - FixedSpan;
                to = _now.AddDays(1);
            }
            else if (!TryWindow(out from, out to, out problem))
            {
                _found = Array.Empty<PanelEvent>();
                _foundTotal = 0;
                _isSearching = false;
                CustomProblem = problem;
                Rebuild();
                return;
            }

            Guid? panel = _panel > 0 && _panel <= _panels.Count ? _panels[_panel - 1].Key : (Guid?)null;
            var query = new EventQuery(from, to, (EventTypeFilter)_type, panel, Find: _find.Trim());
            _isSearching = true;
            CustomProblem = string.Empty;
            long after = _events.Count > 0 ? _events[_events.Count - 1].Number : 0;

            // Another range or other filters: what was found for the last ones is not shown while the answer comes.
            // The same ones asked for afresh keep their list on screen until then.
            string asking = _range + "|" + _type + "|" + panel + "|" + query.Find;
            if ((!custom && asking != _foundFor) || (custom && _foundFor.Length > 0))
            {
                _found = Array.Empty<PanelEvent>();
                _foundTotal = 0;
                _searchedAfter = after;
            }

            _foundFor = custom ? string.Empty : asking;
            Rebuild();

            EventSearchResult? result = null;
            try
            {
                result = Search == null ? EventSearch.Run(_events, query) : await Search.SearchAsync(query, CancellationToken.None);
            }
            catch (Exception ex)
            {
                problem = ex is InvalidOperationException && ex.Message.Length > 0 ? ex.Message : "The search could not be done. " + ex.Message;
            }

            if (asked != _searches) return;
            _isSearching = false;
            _found = result?.Events ?? Array.Empty<PanelEvent>();
            _foundTotal = result?.Total ?? 0;
            _searchedAfter = Math.Max(after, _found.Count == 0 ? 0 : _found.Max(e => e.Number));
            _searchedAt = _now;

            // A fixed range the Event Server could not search (one too old to know how) lists what is held here, as it always did.
            if (!custom && result == null) _searchFailed = true;
            else CustomProblem = problem;
            Rebuild();
        }

        public string Summary
        {
            get => _summary;
            private set => Set(ref _summary, value);
        }

        /// <summary>
        /// Said beside the count while what is listed may not be everything: older events are still on
        /// their way from the Event Server, or there were more than are held here. Empty otherwise.
        /// Set by whoever hands over the history.
        /// </summary>
        public string OlderNote
        {
            get => _olderNote;
            set
            {
                if (Set(ref _olderNote, value ?? string.Empty)) Rebuild();
            }
        }

        public bool IsEmpty
        {
            get => _isEmpty;
            private set => Set(ref _isEmpty, value);
        }

        /// <summary>Said in place of the list when nothing is in it: nothing has happened, or the filters leave nothing.</summary>
        public string EmptyText => IsCustom ? (_isSearching ? "Searching" : "Nothing Matches These Dates and Filters")
            : Searched && _isSearching ? "Searching"
            : _events.Count == 0 && _foundTotal == 0 ? "Nothing Has Happened Yet" : "Nothing Matches These Filters";

        /// <summary>A quiet line under the list when it does not show everything that matches.</summary>
        public string FooterText
        {
            get => _footer;
            private set
            {
                if (Set(ref _footer, value)) Raise(nameof(HasFooter));
            }
        }

        public bool HasFooter => _footer.Length > 0;

        // ---- The selected event and its recording ----

        public bool HasSelection => _selected != null;

        public bool HasNoSelection => _selected == null;

        public string DetailTitle => _selected?.Subject ?? string.Empty;

        public string DetailWhen => _selected == null ? string.Empty
            : EventList.Label(_selected.Kind) + " · " + When(_selected.At, _now) + (_selected.By.Length > 0 ? " · By " + _selected.By : string.Empty);

        public bool HasCameras => _selected != null && _cameras.Count > 0;

        /// <summary>True when an event is selected and nothing is linked to show for it.</summary>
        public bool HasNoCameras => _selected != null && _cameras.Count == 0;

        public bool HasTwoCameras => _cameras.Count > 1;

        public string Camera1Name => _cameras.Count > 0 ? _cameras[0].Name : string.Empty;

        public string Camera2Name => _cameras.Count > 1 ? _cameras[1].Name : string.Empty;

        /// <summary>Takes the history as it now is.</summary>
        public void Apply(IReadOnlyList<PanelEvent> events, DateTimeOffset now)
        {
            _events = events ?? Array.Empty<PanelEvent>();
            _now = now;
            if (!IsCustom)
            {
                // What has just happened is added to the answer at once; the range is asked for afresh every so often.
                Rebuild();
                if (Searched && !_isSearching && now - _searchedAt >= FixedRangeRefresh) RunSearch();
            }
            else if (!_isSearching && now - _searchedAt >= TimeSpan.FromSeconds(10)
                && TryWindow(out _, out DateTimeOffset to, out _) && to >= now.AddMinutes(-1))
            {
                // A range that runs up to the present takes in what has just happened, without asking for every single event.
                RunSearch();
            }

            Raise(nameof(DetailWhen));
        }

        /// <summary>Takes the panels there are, for the panel filter. A panel that only appears in old events is listed too.</summary>
        public void SetPanels(SiteSnapshot snapshot)
        {
            // A panel the site no longer has keeps its place in the list while its events are held. Looked up
            // by id in a set: with hundreds of panels and twenty thousand events a list search took a fifth of a second.
            var panels = snapshot.Panels.Select(p => new KeyValuePair<Guid, string>(p.Id, p.Name)).ToList();
            var listed = new HashSet<Guid>(panels.Select(p => p.Key));
            foreach (PanelEvent e in _events)
            {
                if (listed.Add(e.PanelId)) panels.Add(new KeyValuePair<Guid, string>(e.PanelId, e.PanelName));
            }

            if (panels.SequenceEqual(_panels)) return;

            Guid? chosen = _panel > 0 && _panel <= _panels.Count ? _panels[_panel - 1].Key : (Guid?)null;
            _panels = panels;
            PanelChoices = new[] { "All Panels" }.Concat(panels.Select(p => p.Value)).ToList();

            // The Panel column is only worth its width when there is more than one panel.
            Layout.ShowPanel = panels.Count > 1;
            Raise(nameof(ShowsPanelFilter));

            // Keep the same panel chosen when the list around it changes; fall back to all of them when it has gone.
            int index = chosen == null ? 0 : panels.FindIndex(p => p.Key == chosen.Value) + 1;
            bool other = index != _panel;
            _panel = index;
            Raise(nameof(SelectedPanelIndex));
            if (!Searched) Rebuild();
            else if (other) RunSearch();
        }

        /// <summary>Shows the selected event's recording again, at the moment of the event. Does nothing when there is none.</summary>
        public void ShowSelectedRecording()
        {
            if (_selected == null || _cameras.Count == 0) return;
            RecordingRequested?.Invoke(_cameras.Select(c => c.Id).ToList(), _selected.At);
        }

        private void Rebuild()
        {
            Guid? panel = _panel > 0 && _panel <= _panels.Count ? _panels[_panel - 1].Key : (Guid?)null;

            // The selected event may have been given the name of who did it since it was chosen: a panel
            // says who armed an area only when the exit delay has run out.
            // A custom range lists what the search found, already filtered. A fixed range searched on the
            // Event Server lists what it found and what has happened since that matches. Any other lists what is held here.
            EventListResult result;
            if (IsCustom)
            {
                _shown = _found;
                result = EventList.Build(_found, EventTypeFilter.All, null, DateTimeOffset.MinValue, DateTimeOffset.MaxValue, _now, _foundTotal);
            }
            else if (Searched)
            {
                DateTimeOffset from = _now - FixedSpan;
                List<PanelEvent> since = EventList.Select(_events, (EventTypeFilter)_type, panel, from, DateTimeOffset.MaxValue, _find)
                    .Where(e => e.Number > _searchedAfter).ToList();
                var numbers = new HashSet<long>(_found.Select(e => e.Number));
                List<PanelEvent> merged = _found.Where(e => e.At >= from).Concat(since.Where(e => !numbers.Contains(e.Number))).ToList();

                // The same event can have been given its name since the search: the newer copy is shown.
                var newer = new Dictionary<long, PanelEvent>();
                foreach (PanelEvent e in _events)
                {
                    if (numbers.Contains(e.Number)) newer[e.Number] = e;
                }

                for (int i = 0; i < merged.Count; i++)
                {
                    if (newer.TryGetValue(merged[i].Number, out PanelEvent? copy)) merged[i] = copy;
                }

                _shown = merged;
                int dropped = _found.Count(e => e.At < from);
                int total = Math.Max(merged.Count, _foundTotal - dropped + since.Count(e => !numbers.Contains(e.Number)));
                result = EventList.Build(merged, EventTypeFilter.All, null, DateTimeOffset.MinValue, DateTimeOffset.MaxValue, _now, total);
            }
            else
            {
                _shown = _events;
                result = EventList.Build(_events, (EventTypeFilter)_type, panel, (EventRange)_range, _now, _find);
            }

            // The selected event may have been given the name of who did it since it was chosen: a panel
            // says who armed an area only when the exit delay has run out.
            if (_selected != null)
            {
                PanelEvent? current = _shown.FirstOrDefault(e => e.Number == _selected.Number) ?? _events.FirstOrDefault(e => e.Number == _selected.Number);
                if (current != null && current.By != _selected.By)
                {
                    _selected = current;
                    Raise(nameof(DetailWhen));
                }
            }

            // Only the lines that differ are put in or taken out. The rest stay as they are on screen.
            ListSync.Apply(Rows, result.Rows, (line, row) => line.Row.Equals(row),
                row => new EventRowViewModel(row, Layout, Pick) { IsSelected = !row.IsDay && _selected != null && row.Number == _selected.Number });

            string note = Searched ? (_isSearching ? "Searching" : string.Empty) : _olderNote;
            Summary = EventList.Summary(result) + (note.Length > 0 ? " · " + note : string.Empty);
            Raise(nameof(HasCustomProblem));
            IsEmpty = result.Matching == 0;
            Raise(nameof(EmptyText));
            FooterText = result.Shown < result.Matching
                ? "Showing the newest " + result.Shown + ". Narrow the filters to see the others."
                : string.Empty;
        }

        /// <summary>The operator chose a line. Choosing the selected one again lets go of it.</summary>
        private void Pick(EventRowViewModel row)
        {
            PanelEvent? picked = _shown.FirstOrDefault(e => e.Number == row.Number);
            if (picked == null) return;
            if (_selected != null && _selected.Number == picked.Number) picked = null;
            Choose(picked);
        }

        /// <summary>Shows this event's recording, or none.</summary>
        private void Choose(PanelEvent? picked)
        {
            _selected = picked;
            RaiseNarrow();
            foreach (EventRowViewModel r in Rows) r.IsSelected = picked != null && r.IsEvent && r.Number == picked.Number;

            IReadOnlyList<CameraChoice>? cameras = null;
            if (picked != null)
            {
                try
                {
                    cameras = CameraLookup?.Invoke(picked.PanelId, picked.AreaNumber, picked.PointNumber, CameraSubjects.Of(picked.Kind));
                }
                catch (Exception)
                {
                    // Not being able to find the cameras shows as there being none.
                }
            }

            // Two at most: that is how many an item can have, and how many the page has room for.
            _cameras = (cameras ?? Array.Empty<CameraChoice>()).Take(2).ToList();
            Recording.SetTarget(picked?.Subject ?? string.Empty, _cameras, picked?.At, _now);
            foreach (string name in new[]
            {
                nameof(HasSelection), nameof(HasNoSelection), nameof(DetailTitle), nameof(DetailWhen), nameof(HasCameras), nameof(HasNoCameras),
                nameof(HasTwoCameras), nameof(Camera1Name), nameof(Camera2Name),
            })
            {
                Raise(name);
            }

            if (_cameras.Count > 0) ShowSelectedRecording();
            else RecordingCleared?.Invoke(this, EventArgs.Empty);
        }

        private static string When(DateTimeOffset at, DateTimeOffset now)
        {
            DateTimeOffset local = at.ToOffset(now.Offset);
            string day = local.Date == now.Date ? "Today"
                : local.Date == now.Date.AddDays(-1) ? "Yesterday"
                : local.ToString("dddd, MMMM d", CultureInfo.InvariantCulture);
            return day + " at " + local.ToString("h:mm:ss tt", CultureInfo.InvariantCulture);
        }
    }
}
