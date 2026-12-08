using System;
using System.Windows.Input;
using System.Windows.Media;

namespace XpIntrusion.Ui.ViewModels
{
    /// <summary>One of a few choices shown as rounded buttons side by side, one of them chosen.</summary>
    public sealed class ChoiceViewModel : ObservableObject
    {
        private static readonly Brush Clear = Frozen("#00000000");
        private static readonly Brush ChosenGround = Frozen("#232A34");
        private static readonly Brush Edge = Frozen("#333D4A");
        private static readonly Brush ChosenEdge = Frozen("#4DA3FF");
        private static readonly Brush Words = Frozen("#C9D2DD");
        private static readonly Brush ChosenWords = Frozen("#E6EAF0");

        private bool _isChosen;

        public ChoiceViewModel(string label, Action pick)
        {
            Label = label;
            Pick = new RelayCommand(pick);
        }

        public string Label { get; }

        public ICommand Pick { get; }

        public bool IsChosen
        {
            get => _isChosen;
            set
            {
                if (Set(ref _isChosen, value)) Raise(string.Empty);
            }
        }

        public Brush Background => _isChosen ? ChosenGround : Clear;

        public Brush BorderBrush => _isChosen ? ChosenEdge : Edge;

        public Brush Foreground => _isChosen ? ChosenWords : Words;

        internal static Brush Frozen(string color)
        {
            var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(color));
            brush.Freeze();
            return brush;
        }
    }
}
