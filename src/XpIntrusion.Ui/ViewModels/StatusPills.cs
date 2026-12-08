using System.Collections.Generic;
using System.Windows.Media;
using XpIntrusion.Core.Model;

namespace XpIntrusion.Ui.ViewModels
{
    /// <summary>The colors of a status pill, the same on every page. One loud color, alarm red; everything else is a quiet dark tint.</summary>
    public static class StatusPills
    {
        private static readonly Dictionary<StatusTone, KeyValuePair<Brush, Brush>> Pills = new Dictionary<StatusTone, KeyValuePair<Brush, Brush>>
        {
            [StatusTone.Alarm] = Pair("#D3343A", "#FFFFFF"),
            [StatusTone.Faulted] = Pair("#4A3610", "#FFDD99"),
            [StatusTone.Trouble] = Pair("#3A2D12", "#FFE1A3"),
            [StatusTone.Bypassed] = Pair("#2B2447", "#D9CCFB"),
            [StatusTone.Armed] = Pair("#15304F", "#CFE4FB"),
            [StatusTone.Quiet] = Pair("#252C36", "#C9D2DD"),
            [StatusTone.Normal] = Pair("#14301F", "#A6E8C5"),
        };

        public static Brush Background(StatusTone tone) => Pills[tone].Key;

        public static Brush Foreground(StatusTone tone) => Pills[tone].Value;

        private static KeyValuePair<Brush, Brush> Pair(string background, string foreground)
        {
            return new KeyValuePair<Brush, Brush>(Frozen(background), Frozen(foreground));
        }

        private static Brush Frozen(string color)
        {
            var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(color));
            brush.Freeze();
            return brush;
        }
    }
}
