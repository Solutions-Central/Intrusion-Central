using System.Collections.Generic;
using System.Linq;
using XpIntrusion.Core.Programming;

namespace XpIntrusion.Ui.ViewModels
{
    /// <summary>
    /// A choice in a drop-down: its value and the words shown. The theme's drop-down shows the chosen item as
    /// text, so the words are what it gives as text.
    /// </summary>
    public sealed class ChoiceItem
    {
        public ChoiceItem(string value, string label)
        {
            Value = value;
            Label = label;
        }

        public string Value { get; }

        public string Label { get; }

        public override string ToString() => Label;

        public static IReadOnlyList<ChoiceItem> From(IEnumerable<ProgrammingChoice> choices) => choices.Select(c => new ChoiceItem(c.Value, c.Label)).ToList();
    }
}
