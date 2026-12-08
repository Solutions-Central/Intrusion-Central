using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace XpIntrusion.Core.Link
{
    /// <summary>
    /// Keeps count of how long one step of getting a change on screen takes, for the log: a line at once
    /// when one is slow, and every so often a line that says how long it usually takes. Nothing is
    /// written while nothing happens. Safe to call from any thread.
    /// </summary>
    public sealed class DelayTally
    {
        private readonly string _label;
        private readonly double _slowMs;
        private readonly TimeSpan _every;
        private readonly Func<DateTimeOffset> _clock;
        private readonly object _gate = new object();
        private readonly List<double> _samples = new List<double>();
        private DateTimeOffset _since;

        /// <param name="label">What is measured, as the log should name it: "Changes from the panel to the clients".</param>
        /// <param name="slowMs">From how many milliseconds one is worth a line of its own.</param>
        /// <param name="every">How often to say how long it usually takes.</param>
        public DelayTally(string label, double slowMs, TimeSpan? every = null, Func<DateTimeOffset>? clock = null)
        {
            _label = string.IsNullOrWhiteSpace(label) ? throw new ArgumentException("A label is needed.", nameof(label)) : label;
            _slowMs = slowMs;
            _every = every ?? TimeSpan.FromMinutes(15);
            _clock = clock ?? (() => DateTimeOffset.Now);
            _since = _clock();
        }

        /// <summary>Takes one measurement. Returns the lines to log because of it: none, one, or two.</summary>
        /// <param name="detail">Where the time went, for the line about a slow one: "it waited 1.1 s for a full read".</param>
        public IReadOnlyList<string> Add(double milliseconds, string? detail = null)
        {
            if (double.IsNaN(milliseconds) || double.IsInfinity(milliseconds)) return Array.Empty<string>();
            double ms = Math.Max(0, milliseconds);
            var lines = new List<string>(2);
            lock (_gate)
            {
                DateTimeOffset now = _clock();
                if (_samples.Count == 0 && now - _since >= _every) _since = now;
                _samples.Add(ms);
                if (ms >= _slowMs) lines.Add(_label + ": one took " + Text(ms) + (string.IsNullOrWhiteSpace(detail) ? "." : " (" + detail!.Trim() + ")."));

                if (now - _since >= _every)
                {
                    lines.Add(Summary(now));
                    _samples.Clear();
                    _since = now;
                }
            }

            return lines;
        }

        /// <summary>Call while holding the lock.</summary>
        private string Summary(DateTimeOffset now)
        {
            var sorted = _samples.OrderBy(s => s).ToList();
            double median = sorted.Count % 2 == 1 ? sorted[sorted.Count / 2] : (sorted[sorted.Count / 2 - 1] + sorted[sorted.Count / 2]) / 2;
            int minutes = Math.Max(1, (int)Math.Round((now - _since).TotalMinutes));
            return _label + ": " + sorted.Count.ToString(CultureInfo.InvariantCulture) + " in the last " + minutes.ToString(CultureInfo.InvariantCulture)
                + (minutes == 1 ? " minute" : " minutes") + ", usually " + Text(median) + ", the slowest " + Text(sorted[sorted.Count - 1]) + ".";
        }

        /// <summary>A length of time as a person reads it in a log: "180 ms", "1.4 s".</summary>
        public static string Text(double milliseconds) =>
            milliseconds < 1000
                ? Math.Round(milliseconds).ToString("0", CultureInfo.InvariantCulture) + " ms"
                : (milliseconds / 1000).ToString("0.0", CultureInfo.InvariantCulture) + " s";
    }

    /// <summary>
    /// How long the Event Server's updates take to reach this client. The server stamps each message
    /// with the time it sent it, by its own clock. The two clocks are matched from the questions this
    /// client asks every few seconds: an answer was sent between the question and its arrival, so the
    /// quickest answer gives the difference between the clocks to within half its round trip.
    /// </summary>
    public sealed class LinkTiming
    {
        /// <summary>A clock match older than this gives way to the next one, so the clocks drifting apart is followed.</summary>
        private static readonly TimeSpan MatchLasts = TimeSpan.FromMinutes(10);

        private readonly object _gate = new object();
        private readonly DelayTally _updates;
        private double? _offsetMs;
        private double _matchRoundTripMs = double.MaxValue;
        private DateTimeOffset _matchedAt = DateTimeOffset.MinValue;

        public LinkTiming(TimeSpan? every = null, Func<DateTimeOffset>? clock = null, double slowMs = 1000)
        {
            _updates = new DelayTally("Timing: updates from the Event Server to this client", slowMs, every, clock);
        }

        /// <summary>How far the server's clock is ahead of this one, in milliseconds, once known.</summary>
        public double? ServerAheadMs
        {
            get
            {
                lock (_gate) return _offsetMs;
            }
        }

        /// <summary>An answer to a question this client asked at <paramref name="askedAt"/>, sent by the server at <paramref name="sentAt"/>, here at <paramref name="now"/>.</summary>
        public void Answered(DateTimeOffset askedAt, DateTimeOffset sentAt, DateTimeOffset now)
        {
            double roundTrip = (now - askedAt).TotalMilliseconds;
            if (roundTrip < 0 || roundTrip > 60000) return;
            double offset = (sentAt - askedAt).TotalMilliseconds - roundTrip / 2;
            lock (_gate)
            {
                if (_offsetMs == null || roundTrip <= _matchRoundTripMs || now - _matchedAt > MatchLasts)
                {
                    _offsetMs = offset;
                    _matchRoundTripMs = roundTrip;
                    _matchedAt = now;
                }
            }
        }

        /// <summary>An update the server sent on its own at <paramref name="sentAt"/>, here at <paramref name="now"/>. Returns the lines to log.</summary>
        public IReadOnlyList<string> Pushed(DateTimeOffset sentAt, DateTimeOffset now)
        {
            double offset;
            double within;
            lock (_gate)
            {
                if (_offsetMs == null) return Array.Empty<string>();
                offset = _offsetMs.Value;
                within = _matchRoundTripMs / 2;
            }

            double onTheWay = (now - sentAt).TotalMilliseconds + offset;
            return _updates.Add(onTheWay, "clocks matched to within " + DelayTally.Text(within));
        }
    }
}
