using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using XpIntrusion.Core.Reports;
using XpIntrusion.Core.Text;

namespace XpIntrusion.Core.Link
{
    /// <summary>Where the Reports page gets a report from: the Event Server, or made on the spot where there is none.</summary>
    public interface IReportSource
    {
        /// <exception cref="InvalidOperationException">The report could not be made. The message says why, in words for the operator.</exception>
        Task<Report> GetAsync(ReportQuery query, CancellationToken cancellationToken);
    }

    /// <summary>Names of the messages reports travel in. None ends in "Command": XProtect does not deliver those to plugins.</summary>
    public static class ReportLinkIds
    {
        /// <summary>Client to server: "work this report out".</summary>
        public const string Request = "XpIntrusion.ReportRequest";

        /// <summary>Server to the client that asked: the report, or why there is none.</summary>
        public const string Reply = "XpIntrusion.Report";
    }

    /// <summary>Reports and requests for them as message text.</summary>
    public static class ReportLinkJson
    {
        public static string WriteRequest(string requestId, ReportQuery query, DateTimeOffset now) => Json.Obj()
            .Set("requestId", requestId)
            .Set("kind", query.Kind.ToString())
            .Set("range", query.Range.ToString())
            .Set("panel", query.PanelId?.ToString("D"))

            // The reader's own clock, so "today" and each day of the report are the reader's days, not the server's.
            .Set("now", now.ToString("o", CultureInfo.InvariantCulture))
            .ToString();

        /// <exception cref="FormatException">The text does not ask for a report this version knows.</exception>
        public static void ReadRequest(string text, out string requestId, out ReportQuery query, out DateTimeOffset? now)
        {
            Json j = Json.Parse(text);
            requestId = j["requestId"].Text ?? string.Empty;
            if (requestId.Length == 0) throw new FormatException("The request has no id.");
            if (!Name(j["kind"].Text, out ReportKind kind)) throw new FormatException("The request asks for a report this version does not have.");
            if (!Name(j["range"].Text, out ReportRange range)) range = ReportRange.Last30Days;

            Guid? panel = Guid.TryParse(j["panel"].Text, out Guid id) ? id : (Guid?)null;
            query = new ReportQuery(kind, range, panel);
            now = Time(j["now"].Text);
        }

        public static string WriteReply(string requestId, Report? report, string problem)
        {
            Json j = Json.Obj().Set("requestId", requestId).Set("ok", report != null).Set("message", problem);
            if (report == null) return j.ToString();

            Json bars = Json.Arr();
            foreach (ReportBar bar in report.Bars)
            {
                bars.Add(Json.Obj().Set("label", bar.Label).Set("value", bar.Value).Set("text", bar.ValueText).Set("tip", bar.Tip));
            }

            Json r = Json.Obj();

            // Only there for a report that has the fuller table. An older client shows the bars alone.
            if (report.Detail != null)
            {
                Json headings = Json.Arr(), rows = Json.Arr();
                foreach (string heading in report.Detail.Headings) headings.Add(Json.Str(heading));
                foreach (IReadOnlyList<string> row in report.Detail.Rows)
                {
                    Json cells = Json.Arr();
                    foreach (string cell in row) cells.Add(Json.Str(cell));
                    rows.Add(cells);
                }

                r.Set("detail", Json.Obj().Set("headings", headings).Set("rows", rows));
            }

            return j.Set("report", r
                .Set("kind", report.Kind.ToString())
                .Set("name", report.Name)
                .Set("form", report.Form.ToString())
                .Set("hero", report.Hero)
                .Set("caption", report.Caption)
                .Set("summary", report.Summary)
                .Set("note", report.Note)
                .Set("labelHeading", report.LabelHeading)
                .Set("valueHeading", report.ValueHeading)
                .Set("from", report.From.ToString("o", CultureInfo.InvariantCulture))
                .Set("to", report.To.ToString("o", CultureInfo.InvariantCulture))
                .Set("bars", bars)).ToString();
        }

        /// <summary>The report in a reply, or null with the reason when the server could not make it.</summary>
        public static Report? ReadReply(string text, out string requestId, out string problem)
        {
            Json j = Json.Parse(text);
            requestId = j["requestId"].Text ?? string.Empty;
            problem = j["message"].Text ?? string.Empty;
            Json r = j["report"];
            if (j["ok"].Bool != true || r.Kind != JsonKind.Object || !Name(r["kind"].Text, out ReportKind kind))
            {
                if (problem.Length == 0) problem = "The Event Server did not say why.";
                return null;
            }

            var bars = new List<ReportBar>();
            foreach (Json b in r["bars"].Items)
            {
                bars.Add(new ReportBar(b["label"].Text ?? string.Empty, b["value"].Number ?? 0, b["text"].Text ?? string.Empty, b["tip"].Text ?? string.Empty));
            }

            // The fuller table, when the report has one. A row is made as long as the headings, so a table always lines up.
            ReportTable? detail = null;
            Json d = r["detail"];
            if (d.Kind == JsonKind.Object)
            {
                var headings = new List<string>();
                foreach (Json heading in d["headings"].Items) headings.Add(heading.Text ?? string.Empty);
                var rows = new List<IReadOnlyList<string>>();
                foreach (Json row in d["rows"].Items)
                {
                    var cells = new List<string>();
                    foreach (Json cell in row.Items) cells.Add(cell.Text ?? string.Empty);
                    while (cells.Count < headings.Count) cells.Add(string.Empty);
                    if (cells.Count > headings.Count) cells.RemoveRange(headings.Count, cells.Count - headings.Count);
                    rows.Add(cells);
                }

                if (headings.Count > 0) detail = new ReportTable(headings, rows);
            }

            Name(r["form"].Text, out ReportForm form);
            return new Report(kind, r["name"].Text ?? string.Empty, form, r["hero"].Text ?? string.Empty, r["caption"].Text ?? string.Empty,
                r["summary"].Text ?? string.Empty, r["note"].Text ?? string.Empty, r["labelHeading"].Text ?? string.Empty, r["valueHeading"].Text ?? string.Empty,
                bars, Time(r["from"].Text) ?? DateTimeOffset.MinValue, Time(r["to"].Text) ?? DateTimeOffset.MinValue) { Detail = detail };
        }

        /// <summary>Accepts only a name the type defines, spelled exactly. A number is not a name.</summary>
        private static bool Name<T>(string? text, out T value)
            where T : struct
        {
            value = default;
            return text != null && Array.IndexOf(Enum.GetNames(typeof(T)), text) >= 0 && Enum.TryParse(text, out value);
        }

        private static DateTimeOffset? Time(string? text) =>
            DateTimeOffset.TryParseExact(text, "o", CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out DateTimeOffset at) ? at : (DateTimeOffset?)null;
    }

    /// <summary>
    /// The Event Server's end: it works out the report a client asks for and sends it to that client
    /// alone. A report reads months of history, so it is made on a worker thread, never on the one
    /// messages arrive on.
    /// </summary>
    public sealed class ReportLinkServer : IDisposable
    {
        /// <summary>A client's clock is believed only this close to the server's. Further off, the server's own is used.</summary>
        private static readonly TimeSpan ClockTrust = TimeSpan.FromHours(26);

        private readonly Func<ReportQuery, DateTimeOffset, Report> _build;
        private readonly IMessageChannel _channel;
        private readonly Func<DateTimeOffset> _clock;
        private readonly Action<string, Exception?> _log;
        private bool _started;

        /// <param name="build">Makes a report as of the given moment. May take a while; called on a worker thread.</param>
        public ReportLinkServer(Func<ReportQuery, DateTimeOffset, Report> build, IMessageChannel channel, Func<DateTimeOffset>? clock = null, Action<string, Exception?>? log = null)
        {
            _build = build ?? throw new ArgumentNullException(nameof(build));
            _channel = channel ?? throw new ArgumentNullException(nameof(channel));
            _clock = clock ?? (() => DateTimeOffset.Now);
            _log = log ?? ((text, ex) => { });
        }

        /// <summary>Set by tests to make the report on the calling thread, so there is nothing to wait for.</summary>
        public bool Inline { get; set; }

        public void Start()
        {
            if (_started) return;
            _started = true;
            _channel.Received += OnReceived;
        }

        public void Dispose() => _channel.Received -= OnReceived;

        private void OnReceived(object? sender, LinkMessage message)
        {
            if (message.Id != ReportLinkIds.Request) return;

            string requestId;
            ReportQuery query;
            DateTimeOffset? asked;
            try
            {
                ReportLinkJson.ReadRequest(message.Text, out requestId, out query, out asked);
            }
            catch (Exception ex)
            {
                _log("Could not read a request for a report.", ex);
                return;
            }

            // The reader's days are used, in the reader's time zone, unless its clock is far from this one.
            DateTimeOffset here = _clock();
            DateTimeOffset now = asked != null && (asked.Value - here).Duration() <= ClockTrust ? here.ToOffset(asked.Value.Offset) : here;

            void Answer()
            {
                Report? report = null;
                string problem = string.Empty;
                try
                {
                    report = _build(query, now);
                }
                catch (Exception ex)
                {
                    _log("Could not make the " + query.Kind + " report.", ex);
                    problem = "The Event Server could not make this report. Its log says why.";
                }

                try
                {
                    _channel.Send(ReportLinkIds.Reply, ReportLinkJson.WriteReply(requestId, report, problem), message.From);
                }
                catch (Exception ex)
                {
                    _log("Could not send the " + query.Kind + " report.", ex);
                }
            }

            if (Inline) Answer();
            else Task.Run(Answer);
        }
    }

    /// <summary>A client's end: asks the Event Server for a report and waits for it.</summary>
    public sealed class RemoteReports : IReportSource, IDisposable
    {
        private readonly IMessageChannel _channel;
        private readonly TimeSpan _timeout;
        private readonly Func<DateTimeOffset> _clock;
        private readonly ConcurrentDictionary<string, TaskCompletionSource<Report>> _pending = new ConcurrentDictionary<string, TaskCompletionSource<Report>>();

        public RemoteReports(IMessageChannel channel, TimeSpan? timeout = null, Func<DateTimeOffset>? clock = null)
        {
            _channel = channel ?? throw new ArgumentNullException(nameof(channel));
            _timeout = timeout ?? TimeSpan.FromSeconds(30);
            _clock = clock ?? (() => DateTimeOffset.Now);
            _channel.Received += OnReceived;
        }

        public async Task<Report> GetAsync(ReportQuery query, CancellationToken cancellationToken)
        {
            if (query is null) throw new ArgumentNullException(nameof(query));

            string requestId = Guid.NewGuid().ToString("N");
            var waiter = new TaskCompletionSource<Report>(TaskCreationOptions.RunContinuationsAsynchronously);
            _pending[requestId] = waiter;
            try
            {
                try
                {
                    _channel.Send(ReportLinkIds.Request, ReportLinkJson.WriteRequest(requestId, query, _clock()));
                }
                catch (LinkRefusedException ex)
                {
                    throw new InvalidOperationException("XProtect is refusing this client. Sign out of XProtect and sign in again.", ex);
                }
                catch (Exception ex)
                {
                    throw new InvalidOperationException("The request could not be sent to the Event Server. " + ex.Message, ex);
                }

                Task finished = await Task.WhenAny(waiter.Task, Task.Delay(_timeout, cancellationToken)).ConfigureAwait(false);
                if (finished == waiter.Task) return await waiter.Task.ConfigureAwait(false);
                cancellationToken.ThrowIfCancellationRequested();
                throw new InvalidOperationException("The Event Server did not answer.");
            }
            finally
            {
                _pending.TryRemove(requestId, out _);
            }
        }

        public void Dispose() => _channel.Received -= OnReceived;

        private void OnReceived(object? sender, LinkMessage message)
        {
            if (message.Id != ReportLinkIds.Reply) return;
            try
            {
                Report? report = ReportLinkJson.ReadReply(message.Text, out string requestId, out string problem);
                if (!_pending.TryGetValue(requestId, out TaskCompletionSource<Report>? waiter)) return;
                if (report != null) waiter.TrySetResult(report);
                else waiter.TrySetException(new InvalidOperationException(problem));
            }
            catch (Exception)
            {
                // Text that is not a reply this version understands answers nothing. The request times out.
            }
        }
    }

    /// <summary>Reports made on the spot, for where there is no Event Server: the demo data and the preview tool.</summary>
    public sealed class LocalReports : IReportSource
    {
        private readonly Func<ReportQuery, Report> _build;

        public LocalReports(Func<ReportQuery, Report> build)
        {
            _build = build ?? throw new ArgumentNullException(nameof(build));
        }

        public Task<Report> GetAsync(ReportQuery query, CancellationToken cancellationToken)
        {
            try
            {
                return Task.FromResult(_build(query));
            }
            catch (Exception ex)
            {
                return Task.FromException<Report>(new InvalidOperationException("This report could not be made. " + ex.Message, ex));
            }
        }
    }
}
