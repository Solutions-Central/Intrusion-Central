using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using XpIntrusion.Core.Events;
using XpIntrusion.Core.Feed;
using XpIntrusion.Core.Model;
using XpIntrusion.Core.Text;

namespace XpIntrusion.Core.Link
{
    /// <summary>Names of the messages the Event Server and its clients exchange over XProtect's message bus.</summary>
    public static class LinkIds
    {
        /// <summary>Client to server: "send me the site if it is newer than what I have".</summary>
        public const string SnapshotRequest = "XpIntrusion.SnapshotRequest";

        /// <summary>Server to clients: the whole site, or "nothing changed". Sent as an answer to a client that asks.</summary>
        public const string Snapshot = "XpIntrusion.Snapshot";

        /// <summary>
        /// Server to clients: only the panels that changed since the version a client holds, sent whenever
        /// something changes. A client that does not hold that version asks for the whole site instead.
        /// </summary>
        public const string SitePanels = "XpIntrusion.SitePanels";

        /// <summary>Client to server: an operator's confirmed action.</summary>
        public const string CommandRequest = "XpIntrusion.CommandRequest";

        /// <summary>Server to the client that asked: what became of the action.</summary>
        public const string CommandReply = "XpIntrusion.CommandReply";

        /// <summary>Client to server: "send me the events newer than the last one I have".</summary>
        public const string EventsRequest = "XpIntrusion.EventsRequest";

        /// <summary>Server to clients: events. Sent as an answer and whenever something happens.</summary>
        public const string Events = "XpIntrusion.Events";

        /// <summary>Client to server: "send me the events from before the oldest one I have", a page at a time.</summary>
        public const string OlderEventsRequest = "XpIntrusion.OlderEventsRequest";

        /// <summary>Server to the client that asked: that page, from the history files, and whether there is more before it.</summary>
        public const string OlderEvents = "XpIntrusion.OlderEvents";

        /// <summary>Client to server: "find the events between these two moments", for dates the operator chose.</summary>
        public const string EventSearchRequest = "XpIntrusion.EventSearchRequest";

        /// <summary>Server to the client that asked: how many there are and the newest of them, or why it could not look.</summary>
        public const string EventSearchReply = "XpIntrusion.EventSearchReply";

        /// <summary>
        /// Server to clients: events they may already hold have been given the name of who did it.
        /// A panel says who armed an area only when the exit delay has run out, after the event was sent.
        /// </summary>
        public const string EventsNamed = "XpIntrusion.EventsNamed";
    }

    /// <summary>The name an event was given after it was recorded, by the event's number.</summary>
    public sealed record NamedEvent(long Number, string By);

    /// <summary>Events on their way to a client, with the number of the newest event the server has.</summary>
    public sealed class EventsMessage
    {
        /// <param name="named">Events that were given a name a little while ago, in case the client holds one of them without it.</param>
        public EventsMessage(long after, long last, IReadOnlyList<PanelEvent> events, IReadOnlyList<NamedEvent>? named = null)
        {
            After = after;
            Last = last;
            Events = events;
            Named = named ?? Array.Empty<NamedEvent>();
        }

        /// <summary>Events that were recently given the name of who did it. A client that holds one of them without the name takes it from here.</summary>
        public IReadOnlyList<NamedEvent> Named { get; }

        /// <summary>
        /// The message holds what came after this event number. For an answer it is the number the client
        /// asked about; for news it is the event just before the first one here. A client that holds
        /// less than this has missed something and asks again.
        /// </summary>
        public long After { get; }

        /// <summary>The newest event the server has. Lower than what a client holds means the history was started again.</summary>
        public long Last { get; }

        public IReadOnlyList<PanelEvent> Events { get; }
    }

    /// <summary>One message as the link logic sees it: plain text, already unpacked.</summary>
    public sealed class LinkMessage
    {
        public LinkMessage(string id, string text, object? from)
        {
            Id = id ?? throw new ArgumentNullException(nameof(id));
            Text = text ?? throw new ArgumentNullException(nameof(text));
            From = from;
        }

        public string Id { get; }

        public string Text { get; }

        /// <summary>Who sent it, so an answer can go to them alone. Only the channel knows what is inside.</summary>
        public object? From { get; }
    }

    /// <summary>
    /// The message bus as the link logic needs it. The plugin implements this over XProtect; tests use a
    /// pair joined in memory.
    /// </summary>
    public interface IMessageChannel
    {
        /// <summary>Raised for each message that arrives. May be raised on any thread.</summary>
        event EventHandler<LinkMessage>? Received;

        /// <summary>Sends to the sender of an earlier message, or to everyone listening when <paramref name="to"/> is null.</summary>
        void Send(string id, string text, object? to = null);
    }

    /// <summary>
    /// Thrown by a channel when the other end was reached and refused the message. XProtect's Event
    /// Server does this to a client whose sign-in has expired and was not renewed: seen on a real
    /// system four hours after signing in, where it refused everything from that client, XProtect's
    /// own alarm functions included, until the client was signed in again. Unlike a server that
    /// cannot be reached, waiting does not clear it.
    /// </summary>
    public sealed class LinkRefusedException : Exception
    {
        public LinkRefusedException(string message, Exception? inner = null) : base(message, inner)
        {
        }
    }

    /// <summary>
    /// A channel whose connection can be replaced underneath it. XProtect closes a client's connection
    /// when it signs out, and a Management Client signs out and in again, without restarting, when it
    /// reloads. A channel left on the closed connection sends into nothing and hears nothing.
    /// </summary>
    public interface IRestorableChannel : IMessageChannel
    {
        /// <summary>
        /// Moves the channel to the current connection when it is no longer on it. Returns true when it
        /// moved. Called once a second, so it must be cheap when nothing is wrong.
        /// </summary>
        bool Restore();
    }

    /// <summary>
    /// A channel that can ask the server to send its answers to every client, marked for this one, instead of to this
    /// client's address. For when answers by address stop arriving while the server's messages to everyone still do:
    /// found on 2026-12-15 on an Event Server where another plugin (Alarm Tools 1.2.0) shared XProtect's message bus.
    /// Every request sent while it is on carries the mark, so every kind of answer comes back, not only the site.
    /// </summary>
    public interface IRepliesToAllChannel : IMessageChannel
    {
        bool RepliesToAll { get; set; }
    }

    /// <summary>The site as it is sent to clients, with the number that tells one state from the next.</summary>
    public sealed class SnapshotMessage
    {
        public SnapshotMessage(long version, SiteSnapshot? snapshot)
        {
            Version = version;
            Snapshot = snapshot;
        }

        public long Version { get; }

        /// <summary>Null means "what you have is current".</summary>
        public SiteSnapshot? Snapshot { get; }

        /// <summary>When the server sent it, by the server's clock. Null from a server that does not say.</summary>
        public DateTimeOffset? SentAt { get; init; }

        /// <summary>For an answer: when the client asked, by the client's clock, as the question said. Null for an update the server sent on its own.</summary>
        public DateTimeOffset? AskedAt { get; init; }
    }

    /// <summary>An operator's action on its way to the Event Server.</summary>
    public sealed class CommandMessage
    {
        public CommandMessage(string requestId, string user, PanelRequest request)
        {
            RequestId = requestId;
            User = user;
            Request = request;
        }

        /// <summary>Unique per action, so a message delivered twice is carried out once.</summary>
        public string RequestId { get; }

        /// <summary>Who asked, for the Event Server's log.</summary>
        public string User { get; }

        public PanelRequest Request { get; }
    }

    /// <summary>Turns the model into message text and back. Names, not numbers, so the two sides can be different versions.</summary>
    public static class LinkJson
    {
        /// <param name="askedAt">When the client asks, by its own clock. The answer says it back, which is how the client times the link.</param>
        public static string WriteSnapshotRequest(long haveVersion, DateTimeOffset? askedAt = null)
        {
            Json j = Json.Obj().Set("have", haveVersion);
            if (askedAt != null) j.Set("askedAt", Time(askedAt));
            return j.ToString();
        }

        public static long ReadSnapshotRequest(string text) => ReadSnapshotRequest(text, out _);

        public static long ReadSnapshotRequest(string text, out DateTimeOffset? askedAt)
        {
            Json j = Json.Parse(text);
            askedAt = Time(j["askedAt"]);
            return Exact(j["have"]) ?? 0;
        }

        public static string Write(SnapshotMessage message)
        {
            Json j = Json.Obj().Set("version", message.Version);
            if (message.Snapshot != null) j.Set("site", Site(message.Snapshot, true));
            if (message.SentAt != null) j.Set("sentAt", Time(message.SentAt));
            if (message.AskedAt != null) j.Set("askedAt", Time(message.AskedAt));
            return j.ToString();
        }

        public static SnapshotMessage ReadSnapshot(string text)
        {
            Json j = Json.Parse(text);
            long version = Exact(j["version"]) ?? throw new FormatException("The message has no version.");
            return new SnapshotMessage(version, j["site"].Kind == JsonKind.Object ? Site(j["site"]) : null)
            {
                SentAt = Time(j["sentAt"]),
                AskedAt = Time(j["askedAt"]),
            };
        }

        /// <summary>
        /// Everything about the site except when it was read. Two snapshots with the same content give the
        /// same text, which is how the server knows there is nothing new to send.
        /// </summary>
        public static string Content(SiteSnapshot snapshot) => Site(snapshot, false).ToString();

        /// <summary>One panel's content: the same text for the same panel, so a server can tell which panels changed.</summary>
        public static string PanelContent(PanelState panel) => PanelJson(panel ?? throw new ArgumentNullException(nameof(panel))).ToString();

        public static string Write(SitePanelsMessage message)
        {
            if (message is null) throw new ArgumentNullException(nameof(message));
            Json panels = Json.Arr();
            foreach (PanelState panel in message.Panels) panels.Add(PanelJson(panel));
            Json removed = Json.Arr();
            foreach (Guid id in message.Removed) removed.Add(Json.Str(id.ToString("D")));

            Json j = Json.Obj()
                .Set("base", message.Base)
                .Set("version", message.Version)
                .Set("at", Time(message.At))
                .Set("demo", message.IsDemo)
                .Set("notice", NoticeJson(message.Notice))
                .Set("panels", panels)
                .Set("removed", removed);
            if (message.SentAt != null) j.Set("sentAt", Time(message.SentAt));
            if (message.Order != null)
            {
                Json order = Json.Arr();
                foreach (Guid id in message.Order) order.Add(Json.Str(id.ToString("D")));
                j.Set("order", order);
            }

            return j.ToString();
        }

        public static SitePanelsMessage ReadSitePanels(string text)
        {
            Json j = Json.Parse(text);
            long version = Exact(j["version"]) ?? throw new FormatException("The message has no version.");
            long baseVersion = Exact(j["base"]) ?? throw new FormatException("The message has no base version.");
            var panels = new List<PanelState>();
            foreach (Json p in j["panels"].Items)
            {
                PanelState? panel = ReadPanel(p);
                if (panel != null) panels.Add(panel);
            }

            List<Guid> Ids(Json list) => list.Items.Select(i => Guid.TryParse(i.Text, out Guid g) ? g : Guid.Empty).Where(g => g != Guid.Empty).ToList();
            return new SitePanelsMessage(baseVersion, version, Time(j["at"]) ?? DateTimeOffset.MinValue, j["demo"].Bool == true, ReadNotice(j["notice"]),
                panels, Ids(j["removed"]), j["order"].Kind == JsonKind.Array ? Ids(j["order"]) : null)
            {
                SentAt = Time(j["sentAt"]),
            };
        }

        public static string Write(CommandMessage message)
        {
            Json areas = Json.Arr(), points = Json.Arr();
            foreach (int a in message.Request.Areas) areas.Add(Json.Num(a));
            foreach (int p in message.Request.Points) points.Add(Json.Num(p));
            Json j = Json.Obj()
                .Set("requestId", message.RequestId)
                .Set("user", message.User)
                .Set("panel", message.Request.PanelId.ToString("D"))
                .Set("action", message.Request.Action.ToString())
                .Set("areas", areas)
                .Set("points", points);

            // Only there when asked for. An older server that does not know it arms the ordinary way, which is the safe reading.
            if (message.Request.BypassOpen) j.Set("bypassOpen", true);

            // Only there for an action on outputs or doors. An older server does not know those actions and refuses them.
            if (message.Request.OutputNumbers.Count > 0) j.Set("outputs", NumberList(message.Request.OutputNumbers));
            if (message.Request.DoorNumbers.Count > 0) j.Set("doors", NumberList(message.Request.DoorNumbers));
            return j.ToString();
        }

        /// <exception cref="FormatException">The text is not a request this version understands. Nothing must be done with it.</exception>
        public static CommandMessage ReadCommand(string text)
        {
            Json j = Json.Parse(text);
            string requestId = j["requestId"].Text ?? string.Empty;
            if (requestId.Length == 0) throw new FormatException("The request has no id.");
            if (!Guid.TryParse(j["panel"].Text, out Guid panel)) throw new FormatException("The request does not name a panel.");

            // An action this version does not know must be refused, never guessed at.
            if (!TryName(j["action"].Text, out PanelAction action)) throw new FormatException("The request asks for something this version cannot do.");

            var request = new PanelRequest(panel, action, Numbers(j["areas"]), Numbers(j["points"]));

            // Bypassing open points is only ever part of arming. On anything else the word means nothing and is dropped.
            if (j["bypassOpen"].Bool == true && request.IsArming) request = request with { BypassOpen = true };

            // Outputs and doors are only read for an action that is about them, and such an action must name one.
            if (request.IsAboutOutputs)
            {
                request = request with { Outputs = Numbers(j["outputs"]) };
                if (request.OutputNumbers.Count == 0) throw new FormatException("The request does not name an output.");
            }
            else if (request.IsAboutDoors)
            {
                request = request with { Doors = Numbers(j["doors"]) };
                if (request.DoorNumbers.Count == 0) throw new FormatException("The request does not name a door.");
            }

            return new CommandMessage(requestId, j["user"].Text ?? string.Empty, request);
        }

        public static string WriteReply(string requestId, PanelReply reply)
        {
            Json j = Json.Obj().Set("requestId", requestId).Set("ok", reply.Succeeded).Set("message", reply.Message);
            if (reply.NotReady) j.Set("notReady", true);
            return j.ToString();
        }

        public static KeyValuePair<string, PanelReply> ReadReply(string text)
        {
            Json j = Json.Parse(text);
            string requestId = j["requestId"].Text ?? string.Empty;
            string message = j["message"].Text ?? string.Empty;
            PanelReply reply = j["ok"].Bool == true ? PanelReply.Done
                : new PanelReply(false, message.Length > 0 ? message : "The Event Server did not say why.", j["notReady"].Bool == true);
            return new KeyValuePair<string, PanelReply>(requestId, reply);
        }

        /// <summary>One event as one line of text. Also the format of the history files.</summary>
        public static string WriteEvent(PanelEvent e) => Event(e).ToString();

        /// <summary>False for text that is not an event this version understands, including a kind it does not know.</summary>
        public static bool TryReadEvent(string text, out PanelEvent? e)
        {
            e = null;
            try
            {
                e = Event(Json.Parse(text));
            }
            catch (Exception)
            {
                // Not JSON at all.
            }

            return e != null;
        }

        public static string WriteEventsRequest(long after, int max) => Json.Obj().Set("after", after).Set("max", max).ToString();

        public static KeyValuePair<long, int> ReadEventsRequest(string text)
        {
            Json j = Json.Parse(text);
            int max = j["max"].Int ?? 0;
            return new KeyValuePair<long, int>(Exact(j["after"]) ?? 0, max < 1 ? 1 : max > 2000 ? 2000 : max);
        }

        /// <param name="before">The oldest event the client holds: what is wanted came before it.</param>
        /// <param name="from">How far back the client wants to go.</param>
        public static string WriteOlderEventsRequest(long before, DateTimeOffset from, int max) =>
            Json.Obj().Set("before", before).Set("from", Time(from)).Set("max", max).ToString();

        public static void ReadOlderEventsRequest(string text, out long before, out DateTimeOffset? from, out int max)
        {
            Json j = Json.Parse(text);
            before = Exact(j["before"]) ?? 0;
            from = Time(j["from"]);
            int asked = j["max"].Int ?? 0;
            max = asked < 1 ? 1 : asked > 2000 ? 2000 : asked;
        }

        /// <param name="more">True when there are still older events, within how far back was asked, than the ones here.</param>
        public static string WriteOlderEvents(long before, bool more, IReadOnlyList<PanelEvent> events)
        {
            Json list = Json.Arr();
            foreach (PanelEvent e in events) list.Add(Event(e));
            return Json.Obj().Set("before", before).Set("more", more).Set("events", list).ToString();
        }

        public static IReadOnlyList<PanelEvent> ReadOlderEvents(string text, out long before, out bool more)
        {
            Json j = Json.Parse(text);
            before = Exact(j["before"]) ?? throw new FormatException("The message does not say which events it comes before.");
            more = j["more"].Bool == true;
            var events = new List<PanelEvent>();
            foreach (Json item in j["events"].Items)
            {
                PanelEvent? e = Event(item);
                if (e != null) events.Add(e);
            }

            return events;
        }

        public static string WriteEventSearchRequest(string requestId, EventQuery query) => Json.Obj()
            .Set("requestId", requestId)
            .Set("from", Time(query.From))
            .Set("to", Time(query.To))
            .Set("type", query.Type.ToString())
            .Set("panel", query.PanelId?.ToString("D"))
            .Set("max", query.Max)
            .Set("find", query.Find.Length > 0 ? query.Find : null)
            .ToString();

        /// <exception cref="FormatException">The text is not a search this version understands.</exception>
        public static EventQuery ReadEventSearchRequest(string text, out string requestId)
        {
            Json j = Json.Parse(text);
            requestId = j["requestId"].Text ?? string.Empty;
            if (requestId.Length == 0) throw new FormatException("The request has no id.");
            DateTimeOffset from = Time(j["from"]) ?? throw new FormatException("The search does not say where it starts.");
            DateTimeOffset to = Time(j["to"]) ?? throw new FormatException("The search does not say where it ends.");

            // A kind of event this version does not know to filter by is refused, not answered with everything.
            if (!TryName(j["type"].Text, out EventTypeFilter type)) throw new FormatException("The search asks for a kind of event this version does not know.");
            int max = j["max"].Int ?? EventList.MostShown;
            Guid? panel = Guid.TryParse(j["panel"].Text, out Guid id) ? id : (Guid?)null;
            return new EventQuery(from, to, type, panel, max < 1 ? 1 : max > 2000 ? 2000 : max, j["find"].Text ?? string.Empty);
        }

        public static string WriteEventSearchReply(string requestId, EventSearchResult? result, string problem)
        {
            Json j = Json.Obj().Set("requestId", requestId).Set("ok", result != null).Set("message", problem);
            if (result == null) return j.ToString();

            Json list = Json.Arr();
            foreach (PanelEvent e in result.Events) list.Add(Event(e));
            return j.Set("total", result.Total).Set("events", list).ToString();
        }

        /// <summary>What was found, or null with the reason when the server could not look.</summary>
        public static EventSearchResult? ReadEventSearchReply(string text, out string requestId, out string problem)
        {
            Json j = Json.Parse(text);
            requestId = j["requestId"].Text ?? string.Empty;
            problem = j["message"].Text ?? string.Empty;
            if (j["ok"].Bool != true)
            {
                if (problem.Length == 0) problem = "The Event Server did not say why.";
                return null;
            }

            var events = new List<PanelEvent>();
            foreach (Json item in j["events"].Items)
            {
                PanelEvent? e = Event(item);
                if (e != null) events.Add(e);
            }

            return new EventSearchResult(Math.Max(j["total"].Int ?? 0, events.Count), events);
        }

        public static string Write(EventsMessage message)
        {
            Json events = Json.Arr();
            foreach (PanelEvent e in message.Events) events.Add(Event(e));
            Json j = Json.Obj().Set("after", message.After).Set("last", message.Last).Set("events", events);

            // Only there when an event was named lately, so most messages are as short as they were.
            if (message.Named.Count > 0) j.Set("named", Named(message.Named));
            return j.ToString();
        }

        /// <summary>The line kept in a day's history file for an event that was given its name after it was written.</summary>
        public static string WriteEventName(long number, string by) => Json.Obj().Set("amend", number).Set("by", by).ToString();

        /// <summary>False for a line that is not such a naming, which is nearly every line.</summary>
        public static bool TryReadEventName(string text, out long number, out string by)
        {
            number = 0;
            by = string.Empty;
            if (text == null || text.IndexOf("\"amend\"", StringComparison.Ordinal) < 0) return false;
            try
            {
                Json j = Json.Parse(text);
                number = Exact(j["amend"]) ?? 0;
                by = (j["by"].Text ?? string.Empty).Trim();
            }
            catch (Exception)
            {
                // Not JSON at all.
            }

            return number > 0 && by.Length > 0;
        }

        public static string WriteEventsNamed(IReadOnlyList<NamedEvent> named) => Json.Obj().Set("named", Named(named)).ToString();

        public static IReadOnlyList<NamedEvent> ReadEventsNamed(string text) => Named(Json.Parse(text)["named"]);

        private static Json Named(IReadOnlyList<NamedEvent> named)
        {
            Json list = Json.Arr();
            foreach (NamedEvent name in named) list.Add(Json.Obj().Set("n", name.Number).Set("by", name.By));
            return list;
        }

        private static IReadOnlyList<NamedEvent> Named(Json list)
        {
            var named = new List<NamedEvent>();
            foreach (Json item in list.Items)
            {
                long number = Exact(item["n"]) ?? 0;
                string by = (item["by"].Text ?? string.Empty).Trim();
                if (number > 0 && by.Length > 0) named.Add(new NamedEvent(number, by));
            }

            return named;
        }

        public static EventsMessage ReadEvents(string text)
        {
            Json j = Json.Parse(text);
            long last = Exact(j["last"]) ?? throw new FormatException("The message does not say which event is the newest.");
            var events = new List<PanelEvent>();
            foreach (Json item in j["events"].Items)
            {
                // An event of a kind this version does not know is left out: it cannot be described.
                PanelEvent? e = Event(item);
                if (e != null) events.Add(e);
            }

            return new EventsMessage(Exact(j["after"]) ?? 0, last, events, Named(j["named"]));
        }

        private static Json Event(PanelEvent e)
        {
            Json j = Json.Obj()
                .Set("n", e.Number)
                .Set("at", Time(e.At))
                .Set("kind", e.Kind.ToString())
                .Set("panel", e.PanelId.ToString("D"))
                .Set("panelName", e.PanelName)
                .Set("area", e.AreaNumber)
                .Set("areaName", e.AreaName)
                .Set("point", e.PointNumber)
                .Set("pointName", e.PointName);

            // Only there when an operator asked for it, so most lines of the history stay as short as they were.
            if (e.By.Length > 0) j.Set("by", e.By);
            return j;
        }

        private static PanelEvent? Event(Json j)
        {
            if (!TryName(j["kind"].Text, out PanelEventKind kind)) return null;
            if (!Guid.TryParse(j["panel"].Text, out Guid panel)) return null;
            DateTimeOffset? at = Time(j["at"]);
            if (at == null) return null;
            return new PanelEvent(Exact(j["n"]) ?? 0, at.Value, kind, panel, j["panelName"].Text ?? string.Empty,
                j["area"].Int ?? 0, j["areaName"].Text ?? string.Empty, j["point"].Int ?? 0, j["pointName"].Text ?? string.Empty,
                j["by"].Text ?? string.Empty);
        }

        private static Json Site(SiteSnapshot snapshot, bool withTime)
        {
            Json panels = Json.Arr();
            foreach (PanelState panel in snapshot.Panels) panels.Add(PanelJson(panel));

            Json site = Json.Obj();
            if (withTime) site.Set("at", Time(snapshot.TakenAt));
            return site.Set("demo", snapshot.IsDemo).Set("notice", NoticeJson(snapshot.Notice)).Set("panels", panels);
        }

        private static Json NoticeJson(SiteNotice? notice) =>
            notice == null ? Json.Null : Json.Obj().Set("title", notice.Title).Set("detail", notice.Detail);

        private static SiteNotice? ReadNotice(Json n) =>
            n.Kind == JsonKind.Object ? new SiteNotice(n["title"].Text ?? string.Empty, n["detail"].Text ?? string.Empty) : null;

        /// <summary>One panel as it is sent: the same whether it goes in a whole site or alone in a change.</summary>
        private static Json PanelJson(PanelState panel)
        {
            Json areas = Json.Arr();
            foreach (AreaState area in panel.Areas)
            {
                Json points = Json.Arr();
                foreach (PointState point in area.Points)
                {
                    points.Add(Json.Obj()
                        .Set("n", point.Number)
                        .Set("name", point.Name)
                        .Set("kind", point.Kind.ToString())
                        .Set("status", point.Status.ToString())
                        .Set("since", Time(point.LastChange))
                        .Set("profile", point.Profile));
                }

                Json a = Json.Obj()
                    .Set("n", area.Number)
                    .Set("name", area.Name)
                    .Set("arm", area.ArmState.ToString())
                    .Set("pointCount", area.PointCount)
                    .Set("since", Time(area.LastChange))
                    .Set("points", points);

                // Only there when the panel has said. Left out, it reads as "not known".
                if (area.ReadyToArm != null) a.Set("ready", area.ReadyToArm.Value);
                if (area.Delay != AreaDelay.None) a.Set("delay", area.Delay.ToString());
                if (area.HasAlarmMemory) a.Set("memory", NumberList(area.AlarmMemoryPoints));
                areas.Add(a);
            }

            Json p = Json.Obj()
                .Set("id", panel.Id.ToString("D"))
                .Set("name", panel.Name)
                .Set("model", panel.Model.ToString())
                .Set("connection", panel.Connection.ToString())
                .Set("problem", panel.Problem)
                .Set("areas", areas);

            // Only there once they have been read. Left out, they read as "not known", which is not the same as none.
            // How the panel is programmed (its users and the rest) is never sent: it stays on the Event Server.
            if (panel.Firmware.Length > 0) p.Set("firmware", panel.Firmware);
            if (panel.Troubles != null)
            {
                Json troubles = Json.Arr();
                foreach (string trouble in panel.Troubles) troubles.Add(Json.Str(trouble));
                p.Set("troubles", troubles);
            }

            if (panel.Outputs != null)
            {
                Json outputs = Json.Arr();
                foreach (OutputState output in panel.Outputs)
                {
                    outputs.Add(Json.Obj().Set("n", output.Number).Set("name", output.Name).Set("on", output.IsOn).Set("since", Time(output.LastChange)));
                }

                p.Set("outputs", outputs);
            }

            if (panel.Doors != null)
            {
                Json doors = Json.Arr();
                foreach (DoorState door in panel.Doors)
                {
                    doors.Add(Json.Obj().Set("n", door.Number).Set("name", door.Name).Set("mode", door.Mode.ToString()).Set("since", Time(door.LastChange)));
                }

                p.Set("doors", doors);
            }

            if (panel.Devices != null)
            {
                Json devices = Json.Arr();
                foreach (PanelDevice device in panel.Devices)
                {
                    Json d = Json.Obj().Set("kind", device.Kind.ToString()).Set("addr", device.Address).Set("fw", device.Firmware)
                        .Set("ok", device.Answering).Set("tamper", device.Tampered).Set("trouble", device.Trouble).Set("since", Time(device.LastChange));
                    if (device.Millivolts != null) d.Set("mv", device.Millivolts.Value);
                    devices.Add(d);
                }

                p.Set("devices", devices);
            }

            return p;
        }

        private static SiteSnapshot Site(Json j)
        {
            var panels = new List<PanelState>();
            foreach (Json p in j["panels"].Items)
            {
                PanelState? panel = ReadPanel(p);
                if (panel != null) panels.Add(panel);
            }

            return new SiteSnapshot(panels, Time(j["at"]) ?? DateTimeOffset.MinValue, j["demo"].Bool == true, ReadNotice(j["notice"]));
        }

        /// <summary>One panel as sent, or null for one without an id: it could not be acted on or told apart.</summary>
        private static PanelState? ReadPanel(Json p)
        {
            // A panel without an id cannot be acted on or told apart, so it is left out.
            if (!Guid.TryParse(p["id"].Text, out Guid id)) return null;

            var areas = new List<AreaState>();
            foreach (Json a in p["areas"].Items)
            {
                var points = new List<PointState>();
                foreach (Json pt in a["points"].Items)
                {
                    points.Add(new PointState(pt["n"].Int ?? 0, pt["name"].Text ?? string.Empty,
                        Named(pt["kind"], PointKind.Other), Named(pt["status"], PointStatus.Trouble), Time(pt["since"]), Profile: pt["profile"].Int ?? 0));
                }

                areas.Add(new AreaState(a["n"].Int ?? 0, a["name"].Text ?? string.Empty, Named(a["arm"], ArmState.Disarmed),
                    a["pointCount"].Int ?? points.Count, points, Time(a["since"]), a["ready"].Bool, Delay: Named(a["delay"], AreaDelay.None),
                    AlarmMemory: a["memory"].Kind == JsonKind.Array ? Numbers(a["memory"]) : null));
            }

            List<OutputState>? outputs = null;
            if (p["outputs"].Kind == JsonKind.Array)
            {
                outputs = new List<OutputState>();
                foreach (Json o in p["outputs"].Items)
                {
                    outputs.Add(new OutputState(o["n"].Int ?? 0, o["name"].Text ?? string.Empty, o["on"].Bool == true, Time(o["since"])));
                }
            }

            List<DoorState>? doors = null;
            if (p["doors"].Kind == JsonKind.Array)
            {
                doors = new List<DoorState>();
                foreach (Json d in p["doors"].Items)
                {
                    // A mode this version does not know is shown as trouble: something is not as usual.
                    doors.Add(new DoorState(d["n"].Int ?? 0, d["name"].Text ?? string.Empty, Named(d["mode"], DoorMode.Trouble), Time(d["since"])));
                }
            }

            List<PanelDevice>? devices = null;
            if (p["devices"].Kind == JsonKind.Array)
            {
                devices = new List<PanelDevice>();
                foreach (Json d in p["devices"].Items)
                {
                    // A kind of device this version does not know cannot be named, so it is left out.
                    if (!TryName(d["kind"].Text, out PanelDeviceKind kind) || (d["addr"].Int ?? 0) <= 0) continue;
                    devices.Add(new PanelDevice(kind, d["addr"].Int ?? 0, d["fw"].Text ?? string.Empty, d["ok"].Bool != false, d["tamper"].Bool == true,
                        d["trouble"].Bool == true, d["mv"].Int, Time(d["since"])));
                }
            }

            return new PanelState(id, p["name"].Text ?? string.Empty, Named(p["model"], PanelModel.Unknown),
                Named(p["connection"], ConnectionState.Offline), areas, p["problem"].Text ?? string.Empty, outputs, doors,
                Troubles: p["troubles"].Kind == JsonKind.Array ? p["troubles"].Items.Select(t => t.Text ?? string.Empty).Where(t => t.Length > 0).ToList() : null,
                Firmware: p["firmware"].Text ?? string.Empty, Devices: devices);
        }

        /// <summary>A name this version does not know becomes the fallback, so a newer server does not break an older client.</summary>
        private static T Named<T>(Json value, T fallback)
            where T : struct
        {
            return TryName(value.Text, out T parsed) ? parsed : fallback;
        }

        /// <summary>Accepts only a name the type defines, spelled exactly. A number is not a name.</summary>
        private static bool TryName<T>(string? text, out T value)
            where T : struct
        {
            value = default;
            return text != null && Array.IndexOf(Enum.GetNames(typeof(T)), text) >= 0 && Enum.TryParse(text, out value);
        }

        /// <summary>
        /// A whole number read digit for digit. Version numbers are too large to pass through a
        /// floating-point value unharmed: two that differ by one would come out the same.
        /// </summary>
        private static long? Exact(Json value)
        {
            return long.TryParse(value.TextOrScalar, NumberStyles.Integer, CultureInfo.InvariantCulture, out long number) ? number : (long?)null;
        }

        private static IReadOnlyList<int> Numbers(Json array) => array.Items.Select(i => i.Int ?? 0).Where(n => n > 0).ToList();

        private static Json NumberList(IReadOnlyList<int> numbers)
        {
            Json list = Json.Arr();
            foreach (int n in numbers) list.Add(Json.Num(n));
            return list;
        }

        private static string? Time(DateTimeOffset? at) => at?.ToString("o", CultureInfo.InvariantCulture);

        private static DateTimeOffset? Time(Json value)
        {
            return DateTimeOffset.TryParseExact(value.Text, "o", CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out DateTimeOffset at) ? at : (DateTimeOffset?)null;
        }
    }
}
