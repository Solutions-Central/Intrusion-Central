using System;
using System.Windows;
using XpIntrusion.Core.Config;

namespace XpIntrusion.Ui.ViewModels
{
    /// <summary>
    /// The widths of a list's columns, shared by the heading and every line of the list so they always
    /// agree. A width is bound by name, as in <c>{Binding Layout[Status]}</c>. A column the operator has
    /// hidden has no width, and what stands in it is taken away with <c>{Binding Layout.Shown[Status]}</c>.
    /// </summary>
    public sealed class ColumnsViewModel : ObservableObject
    {
        /// <summary>The name WPF listens for when what an indexer returns has changed.</summary>
        private const string Indexer = "Item[]";

        private readonly ColumnLayout _layout;

        /// <summary>Columns the operator shows that are not drawn for now, because the page is too narrow for them (see <see cref="Fit"/>).</summary>
        private readonly System.Collections.Generic.HashSet<string> _givenWay = new System.Collections.Generic.HashSet<string>();

        public ColumnsViewModel(ColumnLayout layout)
        {
            _layout = layout ?? throw new ArgumentNullException(nameof(layout));
            Shown = new ShownColumns(IsDrawn);
        }

        /// <summary>
        /// The column is on screen: the operator shows it, and the page has room for it. What the Columns menu offers
        /// follows <see cref="IsShown"/>, the operator's own choice, which a narrow page does not change.
        /// </summary>
        public bool IsDrawn(string name) => _layout.IsShown(name) && !_givenWay.Contains(name);

        /// <summary>
        /// Takes how much the named columns may take together on screen. Shown columns give way in the order given,
        /// for now, until the rest fit; with more room they come back. The operator's choices are not changed.
        /// </summary>
        public void Fit(double room, params string[] order)
        {
            double sum = 0;
            foreach (string name in order) if (_layout.IsShown(name)) sum += _layout[name];
            var giving = new System.Collections.Generic.HashSet<string>();
            foreach (string name in order)
            {
                if (sum <= room) break;
                if (!_layout.IsShown(name)) continue;
                giving.Add(name);
                sum -= _layout[name];
            }

            if (giving.SetEquals(_givenWay)) return;
            _givenWay.Clear();
            _givenWay.UnionWith(giving);
            Raise(Indexer);
            Shown.Refresh();
        }

        /// <summary>Raised when the operator changes a width, or shows or hides a column. Not raised when a saved arrangement is taken.</summary>
        public event EventHandler? Changed;

        public GridLength this[string name] => new GridLength(IsDrawn(name) ? _layout[name] : 0);

        /// <summary>Whether each column is to be seen, by name, as what a view binds Visibility to.</summary>
        public ShownColumns Shown { get; }

        public double Width(string name) => _layout[name];

        public bool IsShown(string name) => _layout.IsShown(name);

        /// <summary>The arrangement as one line of text, for keeping between sessions.</summary>
        public string Text
        {
            get => _layout.ToText();
            set
            {
                _layout.Apply(value);
                Raise(Indexer);
                Shown.Refresh();
            }
        }

        /// <summary>The operator dragged a divider.</summary>
        public void Resize(string name, double width)
        {
            if (!_layout.Set(name, width)) return;
            Raise(Indexer);
            Changed?.Invoke(this, EventArgs.Empty);
        }

        /// <summary>Back to the width the column was designed with.</summary>
        public void Reset(string name) => Resize(name, _layout.Default(name));

        /// <summary>The operator showed or hid a column.</summary>
        public void Show(string name, bool shown)
        {
            if (!_layout.Show(name, shown)) return;
            Raise(Indexer);
            Shown.Refresh();
            Changed?.Invoke(this, EventArgs.Empty);
        }

        /// <summary>Whether each column is to be seen, by name.</summary>
        public sealed class ShownColumns : ObservableObject
        {
            private readonly Func<string, bool> _drawn;

            internal ShownColumns(Func<string, bool> drawn)
            {
                _drawn = drawn;
            }

            public Visibility this[string name] => _drawn(name) ? Visibility.Visible : Visibility.Collapsed;

            internal void Refresh() => Raise(Indexer);
        }
    }
}
