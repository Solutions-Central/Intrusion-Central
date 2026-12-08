using System;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows.Input;
using System.Windows.Media;

namespace XpIntrusion.Ui.ViewModels
{
    /// <summary>One day in the month a date is picked from.</summary>
    public sealed class DayViewModel
    {
        private static readonly Brush Clear = ChoiceViewModel.Frozen("#00000000");
        private static readonly Brush ChosenGround = ChoiceViewModel.Frozen("#2C6CB5");
        private static readonly Brush TodayEdge = ChoiceViewModel.Frozen("#4DA3FF");
        private static readonly Brush Words = ChoiceViewModel.Frozen("#E6EAF0");
        private static readonly Brush OtherMonthWords = ChoiceViewModel.Frozen("#5F6B7A");
        private static readonly Brush ChosenWords = ChoiceViewModel.Frozen("#FFFFFF");

        public DayViewModel(DateTime date, bool otherMonth, bool chosen, bool today, Action<DateTime> pick)
        {
            Date = date;
            Text = date.Day.ToString(CultureInfo.InvariantCulture);
            Background = chosen ? ChosenGround : Clear;
            BorderBrush = today && !chosen ? TodayEdge : Clear;
            Foreground = chosen ? ChosenWords : otherMonth ? OtherMonthWords : Words;
            AccessibleName = date.ToString("dddd, MMMM d, yyyy", CultureInfo.InvariantCulture) + (chosen ? ", Chosen" : string.Empty);
            Pick = new RelayCommand(() => pick(date));
        }

        public DateTime Date { get; }

        public string Text { get; }

        public Brush Background { get; }

        public Brush BorderBrush { get; }

        public Brush Foreground { get; }

        public string AccessibleName { get; }

        public ICommand Pick { get; }
    }

    /// <summary>
    /// A date chosen from a small calendar: a button that shows the date and opens a month to pick
    /// another from. Weeks start on Sunday.
    /// </summary>
    public sealed class DatePickViewModel : ObservableObject
    {
        private DateTime _date;
        private DateTime _month;
        private bool _isOpen;

        public DatePickViewModel(DateTime date)
        {
            _date = date.Date;
            _month = new DateTime(_date.Year, _date.Month, 1);
            Toggle = new RelayCommand(() => IsOpen = !IsOpen);
            Previous = new RelayCommand(() => ShowMonth(_month.AddMonths(-1)));
            Next = new RelayCommand(() => ShowMonth(_month.AddMonths(1)));
            Fill();
        }

        /// <summary>Says what day it is, so today can be marked. Replaceable so a fixed clock gives the same picture every time.</summary>
        public Func<DateTime> Today { get; set; } = () => DateTime.Today;

        /// <summary>Raised when another date has been chosen.</summary>
        public event EventHandler? Changed;

        public ICommand Toggle { get; }

        public ICommand Previous { get; }

        public ICommand Next { get; }

        /// <summary>The six weeks that show the month, days of the months either side included.</summary>
        public ObservableCollection<DayViewModel> Days { get; } = new ObservableCollection<DayViewModel>();

        public DateTime Date
        {
            get => _date;
            set
            {
                DateTime day = value.Date;
                if (day == _date) return;
                _date = day;
                _month = new DateTime(day.Year, day.Month, 1);
                Fill();
                Raise(string.Empty);
                Changed?.Invoke(this, EventArgs.Empty);
            }
        }

        /// <summary>"Nov 16, 2026".</summary>
        public string Text => _date.ToString("MMM d, yyyy", CultureInfo.InvariantCulture);

        /// <summary>"November 2026".</summary>
        public string MonthText => _month.ToString("MMMM yyyy", CultureInfo.InvariantCulture);

        public bool IsOpen
        {
            get => _isOpen;
            set
            {
                if (!Set(ref _isOpen, value) || !value) return;

                // It always opens on the month of the chosen date, wherever it was left.
                ShowMonth(new DateTime(_date.Year, _date.Month, 1));
            }
        }

        private void ShowMonth(DateTime month)
        {
            _month = month;
            Fill();
            Raise(nameof(MonthText));
        }

        private void Fill()
        {
            DateTime today = Today().Date;
            DateTime first = _month.AddDays(-(int)_month.DayOfWeek);
            Days.Clear();
            for (int i = 0; i < 42; i++)
            {
                DateTime day = first.AddDays(i);
                Days.Add(new DayViewModel(day, day.Month != _month.Month, day == _date, day == today, Choose));
            }
        }

        private void Choose(DateTime day)
        {
            IsOpen = false;
            Date = day;
        }
    }
}
