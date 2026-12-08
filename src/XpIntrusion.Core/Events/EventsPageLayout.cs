using System;
using System.Linq;
using XpIntrusion.Core.Config;

namespace XpIntrusion.Core.Events
{
    /// <summary>
    /// The columns of the Activity list an operator can make wider or narrower. Together they make the
    /// list as wide as it is; the recording beside it takes the rest of the page, so on a wide screen
    /// the video gets the room. The divider between the list and the recording resizes Name.
    /// </summary>
    public enum EventsColumn
    {
        Time = 0,
        Event,
        Point,
        Name,
        Area,
        Panel,
    }

    /// <summary>How wide an operator has made the columns of the Activity list. An arrangement saved before Name could be resized says Recording, which is passed over.</summary>
    public sealed class EventsPageLayout
    {
        private static readonly EventsColumn[] All = (EventsColumn[])Enum.GetValues(typeof(EventsColumn));
        private readonly ColumnLayout _columns = new ColumnLayout(All.Select(c => new ColumnLayout.Column(c.ToString(), Default(c), Narrowest(c), Widest(c))).ToArray());

        public double this[EventsColumn column] => _columns[column.ToString()];

        /// <summary>The width a column has until the operator changes it.</summary>
        public static double Default(EventsColumn column)
        {
            switch (column)
            {
                case EventsColumn.Time: return 120;
                case EventsColumn.Event: return 130;
                case EventsColumn.Point: return 60;
                case EventsColumn.Area: return 190;
                case EventsColumn.Panel: return 170;
                default: return 260;
            }
        }

        public static double Narrowest(EventsColumn column) => column == EventsColumn.Name ? 80 : 44;

        public static double Widest(EventsColumn column) => column == EventsColumn.Name ? 1600 : 600;

        /// <summary>Sets a width, kept within the column's limits.</summary>
        /// <returns>True when the width changed.</returns>
        public bool Set(EventsColumn column, double width) => _columns.Set(column.ToString(), width);

        /// <summary>The arrangement as one line of text, for keeping between sessions.</summary>
        public string ToText() => _columns.ToText();

        /// <summary>Takes an arrangement written by <see cref="ToText"/>. What cannot be read is passed over.</summary>
        public void Apply(string? text) => _columns.Apply(text);
    }
}
