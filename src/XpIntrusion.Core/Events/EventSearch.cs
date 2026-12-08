using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace XpIntrusion.Core.Events
{
    /// <summary>What the Activity page asks for when the operator chooses the dates and times.</summary>
    /// <param name="PanelId">Only this panel, or null for every panel.</param>
    /// <param name="Max">The most events to hand back: the newest of those that match.</param>
    /// <param name="Find">Words the operator typed to narrow it by: a point, a name, an area, a person. Empty for none.</param>
    public sealed record EventQuery(DateTimeOffset From, DateTimeOffset To, EventTypeFilter Type, Guid? PanelId, int Max = EventList.MostShown, string Find = "");

    /// <param name="Total">How many events match in all.</param>
    /// <param name="Events">The newest of them, oldest first. Fewer than <paramref name="Total"/> when there were more than were asked for.</param>
    public sealed record EventSearchResult(int Total, IReadOnlyList<PanelEvent> Events);

    /// <summary>
    /// Finds events between two moments, as far back as the history is kept. The page holds a week
    /// of events itself; anything chosen by date goes through this, so it can reach further back.
    /// </summary>
    public interface IEventSearch
    {
        /// <exception cref="InvalidOperationException">The search could not be done. The message says why, in words for the operator.</exception>
        Task<EventSearchResult> SearchAsync(EventQuery query, CancellationToken cancellationToken);
    }

    public static class EventSearch
    {
        /// <summary>The events that a query asks for, out of the ones handed over.</summary>
        public static EventSearchResult Run(IEnumerable<PanelEvent> events, EventQuery query)
        {
            if (events is null) throw new ArgumentNullException(nameof(events));
            if (query is null) throw new ArgumentNullException(nameof(query));

            List<PanelEvent> found = events
                .Where(e => e.At >= query.From && e.At <= query.To
                    && (query.PanelId == null || e.PanelId == query.PanelId.Value)
                    && EventList.Matches(query.Type, e.Kind)
                    && EventList.Finds(e, query.Find))
                .OrderBy(e => e.At).ThenBy(e => e.Number)
                .ToList();
            int max = Math.Max(1, query.Max);
            return new EventSearchResult(found.Count, found.Count > max ? found.GetRange(found.Count - max, max) : found);
        }
    }

    /// <summary>Searches the events a feed holds, for where there is no Event Server to ask: the demo data and the preview tool.</summary>
    public sealed class LocalEventSearch : IEventSearch
    {
        private readonly IEventFeed _feed;

        public LocalEventSearch(IEventFeed feed)
        {
            _feed = feed ?? throw new ArgumentNullException(nameof(feed));
        }

        public Task<EventSearchResult> SearchAsync(EventQuery query, CancellationToken cancellationToken) =>
            Task.FromResult(EventSearch.Run(_feed.Events, query));
    }

    /// <summary>A time of day as an operator types it and as it is shown back: "8", "8:30", "8:30 pm", "0830", "20:30".</summary>
    public static class TimeOfDay
    {
        /// <summary>"8:30 AM".</summary>
        public static string Format(TimeSpan time) =>
            new DateTime(2000, 1, 1).Add(time).ToString("h:mm tt", CultureInfo.InvariantCulture);

        /// <summary>False for text that is not a time of day. Nothing is guessed: "25" and "8:75" are not times.</summary>
        public static bool TryParse(string? text, out TimeSpan time)
        {
            time = TimeSpan.Zero;
            string t = (text ?? string.Empty).Trim().ToLowerInvariant().Replace(".", string.Empty);
            if (t.Length == 0) return false;

            bool? pm = null;
            if (t.EndsWith("am", StringComparison.Ordinal) || t.EndsWith("a", StringComparison.Ordinal)) pm = false;
            else if (t.EndsWith("pm", StringComparison.Ordinal) || t.EndsWith("p", StringComparison.Ordinal)) pm = true;
            if (pm != null) t = t.TrimEnd('a', 'p', 'm').Trim();

            int hour, minute = 0;
            string[] parts = t.Split(':');
            if (parts.Length == 2)
            {
                if (!Whole(parts[0], out hour) || parts[1].Length != 2 || !Whole(parts[1], out minute)) return false;
            }
            else if (parts.Length == 1 && t.Length >= 3 && t.Length <= 4)
            {
                // "830" and "0830": the last two digits are the minutes.
                if (!Whole(t.Substring(0, t.Length - 2), out hour) || !Whole(t.Substring(t.Length - 2), out minute)) return false;
            }
            else if (parts.Length != 1 || !Whole(t, out hour))
            {
                return false;
            }

            if (minute > 59) return false;
            if (pm != null)
            {
                // Twelve-hour: 12 am is midnight, 12 pm is noon.
                if (hour < 1 || hour > 12) return false;
                hour = (hour % 12) + (pm.Value ? 12 : 0);
            }
            else if (hour > 23)
            {
                return false;
            }

            time = new TimeSpan(hour, minute, 0);
            return true;
        }

        private static bool Whole(string text, out int number)
        {
            number = 0;
            return text.Length > 0 && text.Length <= 2 && text.All(c => c >= '0' && c <= '9') && int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out number);
        }
    }
}
