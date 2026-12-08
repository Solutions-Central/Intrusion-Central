using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace XpIntrusion.Core.Config
{
    /// <summary>
    /// How wide an operator has made the columns of one list. Widths are in the screen's own units and
    /// are kept within each column's limits, so a damaged saved arrangement can never leave a column
    /// too narrow to grab or wider than a screen.
    /// </summary>
    public sealed class ColumnLayout
    {
        private readonly Column[] _columns;
        private readonly Dictionary<string, double> _widths;

        /// <summary>The columns the operator has chosen not to see. A hidden column keeps its width for when it is shown again.</summary>
        private readonly HashSet<string> _hidden = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        public ColumnLayout(params Column[] columns)
        {
            if (columns is null || columns.Length == 0) throw new ArgumentException("At least one column is needed.", nameof(columns));
            _columns = columns;
            _widths = columns.ToDictionary(c => c.Name, c => c.Default, StringComparer.OrdinalIgnoreCase);
        }

        /// <summary>A column an operator can resize: the width it starts with and how far it can go either way.</summary>
        public sealed class Column
        {
            public Column(string name, double @default, double narrowest, double widest)
            {
                if (string.IsNullOrWhiteSpace(name) || name.IndexOfAny(new[] { '=', ';', ':' }) >= 0) throw new ArgumentException("A plain column name is needed.", nameof(name));
                if (narrowest > @default || @default > widest) throw new ArgumentException("The starting width must lie within the limits.", nameof(@default));
                Name = name;
                Default = @default;
                Narrowest = narrowest;
                Widest = widest;
            }

            public string Name { get; }

            public double Default { get; }

            public double Narrowest { get; }

            public double Widest { get; }
        }

        public double this[string name] => _widths[name];

        /// <summary>The width the column has until the operator changes it.</summary>
        public double Default(string name) => Find(name)?.Default ?? throw new KeyNotFoundException(name);

        /// <summary>Sets a width, kept within the column's limits.</summary>
        /// <returns>True when the width changed.</returns>
        public bool Set(string name, double width)
        {
            Column? column = Find(name);
            if (column == null || double.IsNaN(width) || double.IsInfinity(width)) return false;
            double kept = Math.Round(Math.Max(column.Narrowest, Math.Min(column.Widest, width)));
            if (kept == _widths[column.Name]) return false;
            _widths[column.Name] = kept;
            return true;
        }

        /// <summary>Whether the operator sees the column. A column this list does not have is not shown.</summary>
        public bool IsShown(string name)
        {
            Column? column = Find(name);
            return column != null && !_hidden.Contains(column.Name);
        }

        /// <summary>Shows or hides a column.</summary>
        /// <returns>True when that changed anything.</returns>
        public bool Show(string name, bool shown)
        {
            Column? column = Find(name);
            if (column == null) return false;
            return shown ? _hidden.Remove(column.Name) : _hidden.Add(column.Name);
        }

        /// <summary>The arrangement as one line of text, for keeping between sessions. A hidden column says so after its width.</summary>
        public string ToText() =>
            string.Join("; ", _columns.Select(c => c.Name + "=" + _widths[c.Name].ToString("0", CultureInfo.InvariantCulture) + (_hidden.Contains(c.Name) ? " Hidden" : string.Empty)));

        /// <summary>
        /// Takes an arrangement written by <see cref="ToText"/>. Anything in it that cannot be read is
        /// passed over, and that column keeps the width it had.
        /// </summary>
        public void Apply(string? text)
        {
            if (string.IsNullOrWhiteSpace(text)) return;
            foreach (string part in text!.Split(';'))
            {
                int equals = part.IndexOf('=');
                if (equals <= 0) continue;
                // A width, and after it the word Hidden for a column the operator has put away.
                string[] words = part.Substring(equals + 1).Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
                if (words.Length == 0 || !double.TryParse(words[0], NumberStyles.Float, CultureInfo.InvariantCulture, out double width)) continue;
                string name = part.Substring(0, equals).Trim();
                Set(name, width);
                Show(name, !words.Skip(1).Any(w => string.Equals(w, "Hidden", StringComparison.OrdinalIgnoreCase)));
            }
        }

        private Column? Find(string name) => _columns.FirstOrDefault(c => string.Equals(c.Name, name, StringComparison.OrdinalIgnoreCase));
    }
}
