using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using XpIntrusion.Core.Config;
using XpIntrusion.Core.Model;
using XpIntrusion.Core.Text;

namespace XpIntrusion.Core.Link
{
    /// <summary>
    /// Where a client gets the cameras and device types chosen for each thing, and sends a change. The
    /// Event Server keeps them; a client holds a copy that is brought up to date by itself.
    /// </summary>
    public interface ISettingsSource
    {
        ThingSettings Current { get; }

        /// <summary>Raised when <see cref="Current"/> has changed. May be raised on any thread.</summary>
        event EventHandler? Changed;

        /// <summary>
        /// Keeps a thing's cameras and device type. Whether a point's Faulted and Restored events are kept is
        /// not changed by it (see <see cref="ChangeManyAsync"/>). Answers empty when they were kept, or why not,
        /// in words for the operator.
        /// </summary>
        Task<string> ChangeAsync(string rowKey, ThingSetting setting, CancellationToken cancellationToken);

        /// <summary>
        /// Keeps several things' settings together, all or none, each exactly as given, Faulted and Restored
        /// events included (null = the default for the point's kind). Answers empty when they were kept, or why not.
        /// </summary>
        Task<string> ChangeManyAsync(IReadOnlyList<KeyValuePair<string, ThingSetting>> changes, CancellationToken cancellationToken);
    }

    /// <summary>Names of the messages settings travel in. None ends in "Command": XProtect does not deliver those to plugins.</summary>
    public static class SettingsLinkIds
    {
        /// <summary>Client to server: "send me the settings if they are not the version I have".</summary>
        public const string Request = "XpIntrusion.SettingsRequest";

        /// <summary>Server to clients: every thing's settings. Sent as an answer and to everyone whenever they change.</summary>
        public const string Settings = "XpIntrusion.Settings";

        /// <summary>Client to server: one thing's new settings.</summary>
        public const string Change = "XpIntrusion.SettingsChange";

        /// <summary>Server to the client that asked: whether they were kept, and if not, why.</summary>
        public const string ChangeReply = "XpIntrusion.SettingsChangeReply";
    }

    /// <summary>Settings messages as text.</summary>
    public static class SettingsLinkJson
    {
        public static string WriteRequest(long have) => Json.Obj().Set("have", have.ToString(CultureInfo.InvariantCulture)).ToString();

        public static long ReadRequest(string text) => long.TryParse(Json.Parse(text)["have"].TextOrScalar, NumberStyles.Integer, CultureInfo.InvariantCulture, out long have) ? have : -1;

        public static string WriteChange(string requestId, string rowKey, ThingSetting setting, string user)
        {
            Json cameras = Json.Arr();
            foreach (Guid camera in setting.Cameras) cameras.Add(Json.Str(camera.ToString("D")));
            Json j = Json.Obj().Set("requestId", requestId).Set("key", rowKey).Set("cameras", cameras).Set("user", user);
            if (setting.DeviceType != null) j.Set("deviceType", setting.DeviceType.Value.ToString());
            return j.ToString();
        }

        /// <summary>
        /// Several things' changes in one message, kept together. Each carries its Faulted and Restored events
        /// choice ("on", "off" or "default"); the one-thing form above carries none, and so leaves it as it is.
        /// </summary>
        public static string WriteChanges(string requestId, IReadOnlyList<KeyValuePair<string, ThingSetting>> changes, string user)
        {
            Json things = Json.Arr();
            foreach (KeyValuePair<string, ThingSetting> change in changes)
            {
                Json cameras = Json.Arr();
                foreach (Guid camera in change.Value.Cameras) cameras.Add(Json.Str(camera.ToString("D")));
                Json t = Json.Obj().Set("key", change.Key).Set("cameras", cameras)
                    .Set("faultEvents", change.Value.FaultEvents == null ? "default" : change.Value.FaultEvents.Value ? "on" : "off");
                if (change.Value.DeviceType != null) t.Set("deviceType", change.Value.DeviceType.Value.ToString());
                things.Add(t);
            }

            return Json.Obj().Set("requestId", requestId).Set("things", things).Set("user", user).ToString();
        }

        /// <summary>One thing's change as read, and whether it said anything about Faulted and Restored events.</summary>
        public sealed class ReadThing
        {
            public ReadThing(string rowKey, ThingSetting setting, bool givesFaultEvents)
            {
                RowKey = rowKey;
                Setting = setting;
                GivesFaultEvents = givesFaultEvents;
            }

            public string RowKey { get; }

            public ThingSetting Setting { get; }

            /// <summary>False for the one-thing form, which leaves the point's choice as it is.</summary>
            public bool GivesFaultEvents { get; }
        }

        /// <summary>Reads a change in either form: one thing, or several ("things").</summary>
        /// <exception cref="FormatException">The text is not a change this version understands.</exception>
        public static IReadOnlyList<ReadThing> ReadChanges(string text, out string requestId, out string user)
        {
            Json j = Json.Parse(text);
            requestId = j["requestId"].Text ?? string.Empty;
            if (requestId.Length == 0) throw new FormatException("The change has no id.");
            user = j["user"].Text ?? string.Empty;
            if (j["things"].Kind != JsonKind.Array)
            {
                ReadChange(text, out _, out string rowKey, out ThingSetting setting, out _);
                return new[] { new ReadThing(rowKey, setting, false) };
            }

            var read = new List<ReadThing>();
            foreach (Json thing in j["things"].Items)
            {
                var cameras = new List<Guid>();
                foreach (Json camera in thing["cameras"].Items)
                {
                    if (Guid.TryParse(camera.Text, out Guid id) && id != Guid.Empty) cameras.Add(id);
                }

                string? fault = thing["faultEvents"].Text;
                PointKind? kind = PointKinds.TryParse(thing["deviceType"].Text, out PointKind k) ? k : (PointKind?)null;
                read.Add(new ReadThing(thing["key"].Text ?? string.Empty, new ThingSetting(cameras, kind, ThingSettings.OnOff(fault)), fault != null));
            }

            if (read.Count == 0) throw new FormatException("The change names no thing.");
            return read;
        }

        /// <exception cref="FormatException">The text is not a change this version understands.</exception>
        public static void ReadChange(string text, out string requestId, out string rowKey, out ThingSetting setting, out string user)
        {
            Json j = Json.Parse(text);
            requestId = j["requestId"].Text ?? string.Empty;
            if (requestId.Length == 0) throw new FormatException("The change has no id.");
            rowKey = j["key"].Text ?? string.Empty;
            user = j["user"].Text ?? string.Empty;
            var cameras = new List<Guid>();
            foreach (Json camera in j["cameras"].Items)
            {
                if (Guid.TryParse(camera.Text, out Guid id) && id != Guid.Empty) cameras.Add(id);
            }

            // A device type this version does not know is not a reason to drop the cameras: it is left to the guess.
            setting = new ThingSetting(cameras, PointKinds.TryParse(j["deviceType"].Text, out PointKind kind) ? kind : (PointKind?)null);
        }

        public static string WriteReply(string requestId, string refusal) =>
            Json.Obj().Set("requestId", requestId).Set("ok", refusal.Length == 0).Set("message", refusal).ToString();

        public static string ReadReply(string text, out string requestId)
        {
            Json j = Json.Parse(text);
            requestId = j["requestId"].Text ?? string.Empty;
            if (j["ok"].Bool == true) return string.Empty;
            string message = j["message"].Text ?? string.Empty;
            return message.Length > 0 ? message : "The Event Server did not keep the settings, and did not say why.";
        }
    }

    /// <summary>
    /// The Event Server's end. It holds the settings, keeps each change in its file, and sends the whole
    /// set to every client when it changes. Who may change settings is decided by <c>mayConfigure</c>.
    /// </summary>
    public sealed class SettingsLinkServer : IDisposable
    {
        private readonly SettingsStore _store;
        private readonly IMessageChannel _channel;
        private readonly Func<LinkMessage, string, bool>? _mayConfigure;
        private readonly Action<string, Exception?> _log;
        private readonly object _gate = new object();
        private readonly HashSet<Guid> _linkedPanels = new HashSet<Guid>();
        private ThingSettings _current;
        private bool _started;

        /// <param name="current">The settings as loaded at start.</param>
        /// <param name="mayConfigure">
        /// Whether the sender of a change may make it, given the message and the user name the client
        /// gave. Null keeps every change and logs that nothing checked it.
        /// </param>
        public SettingsLinkServer(SettingsStore store, ThingSettings current, IMessageChannel channel, Func<LinkMessage, string, bool>? mayConfigure = null, Action<string, Exception?>? log = null)
        {
            _store = store ?? throw new ArgumentNullException(nameof(store));
            _current = current ?? ThingSettings.Empty;
            _channel = channel ?? throw new ArgumentNullException(nameof(channel));
            _mayConfigure = mayConfigure;
            _log = log ?? ((text, ex) => { });
        }

        public ThingSettings Current
        {
            get
            {
                lock (_gate) return _current;
            }
        }

        /// <summary>Raised after a change was kept. May be raised on any thread.</summary>
        public event EventHandler<ThingSettings>? Changed;

        public void Start()
        {
            if (_started) return;
            _started = true;
            _channel.Received += OnReceived;
        }

        public void Dispose() => _channel.Received -= OnReceived;

        private void OnReceived(object? sender, LinkMessage message)
        {
            try
            {
                if (message.Id == SettingsLinkIds.Request)
                {
                    long have = SettingsLinkJson.ReadRequest(message.Text);
                    ThingSettings current = Current;
                    if (have != current.Version) _channel.Send(SettingsLinkIds.Settings, current.ToJson(), message.From);
                }
                else if (message.Id == SettingsLinkIds.Change)
                {
                    Change(message);
                }
            }
            catch (Exception ex)
            {
                _log("A settings message could not be handled.", ex);
            }
        }

        private void Change(LinkMessage message)
        {
            IReadOnlyList<SettingsLinkJson.ReadThing> things = SettingsLinkJson.ReadChanges(message.Text, out string requestId, out string user);

            string refusal = string.Empty;
            foreach (SettingsLinkJson.ReadThing thing in things)
            {
                refusal = ThingSettings.Problem(thing.RowKey, thing.Setting);
                if (refusal.Length > 0) break;
            }

            if (refusal.Length == 0 && _mayConfigure != null && !_mayConfigure(message, user))
            {
                refusal = "Only an XProtect administrator can change these settings.";
            }

            if (refusal.Length > 0)
            {
                _channel.Send(SettingsLinkIds.ChangeReply, SettingsLinkJson.WriteReply(requestId, refusal), message.From);
                return;
            }

            refusal = KeepMany(things, checkedBy: _mayConfigure != null, reply: () => _channel.Send(SettingsLinkIds.ChangeReply, SettingsLinkJson.WriteReply(requestId, string.Empty), message.From));
            if (refusal.Length > 0) _channel.Send(SettingsLinkIds.ChangeReply, SettingsLinkJson.WriteReply(requestId, refusal), message.From);
        }

        /// <summary>
        /// Keeps several things' settings together, for changes already allowed: all of them or none, in one
        /// write and one message to every client. A thing given without its Faulted and Restored events choice
        /// keeps the one it has.
        /// </summary>
        private string KeepMany(IReadOnlyList<SettingsLinkJson.ReadThing> things, bool checkedBy, Action? reply)
        {
            ThingSettings? kept = null;
            lock (_gate)
            {
                try
                {
                    ThingSettings next = _current;
                    foreach (SettingsLinkJson.ReadThing thing in things)
                    {
                        string problem = ThingSettings.Problem(thing.RowKey, thing.Setting);
                        if (problem.Length > 0) return problem;

                        ThingSetting setting = thing.Setting;
                        ThingSetting was = next.Get(thing.RowKey);
                        if (!thing.GivesFaultEvents) setting = setting with { FaultEvents = was.FaultEvents };

                        // Cameras that come from XProtect Access stay as it associates them.
                        if (ThingSettings.PanelOf(thing.RowKey) is Guid panel && _linkedPanels.Contains(panel)) setting = setting with { Cameras = was.Cameras };
                        next = next.With(thing.RowKey, setting);
                    }

                    // One version step for the whole change, however many things it holds.
                    next = next.AtVersion(_current.Version + 1);
                    _store.Save(next);
                    _current = next;
                    kept = next;
                }
                catch (Exception ex)
                {
                    _log("The settings could not be kept.", ex);
                    return "The Event Server could not keep the settings. Its log says why.";
                }
            }

            // By kind of thing only: the keys hold no names, but who changed what is not the log's business.
            string what = things.Count == 1
                ? "a " + ThingSettings.KindOf(things[0].RowKey)?.ToString().ToLowerInvariant()
                : things.Count + " things";
            _log("Settings changed for " + what + (checkedBy ? "." : " (not checked: no permission check is set up)."), null);
            reply?.Invoke();
            _channel.Send(SettingsLinkIds.Settings, kept.ToJson());
            Changed?.Invoke(this, kept);
            return string.Empty;
        }

        /// <summary>
        /// Keeps one thing's settings, for a change that was already allowed (the programming pages check
        /// Configure themselves). Sends the new set to every client. Empty when kept, else why not.
        /// </summary>
        public string Keep(string rowKey, ThingSetting setting) => Keep(rowKey, setting, checkedBy: true, reply: null);

        /// <summary>
        /// Takes the cameras XProtect Access associates with the things of these panels (Management Client,
        /// Access Control, the integration's Associated Cameras), in place of any these things had. From then
        /// on their cameras are changed there only: a change sent from a client keeps them as they are.
        /// Sends the new set to every client when anything changed. True when it did.
        /// </summary>
        public bool TakeLinkedCameras(IReadOnlyCollection<Guid> panels, IReadOnlyDictionary<string, IReadOnlyList<Guid>> linked)
        {
            if (panels is null) throw new ArgumentNullException(nameof(panels));
            if (linked is null) throw new ArgumentNullException(nameof(linked));

            ThingSettings kept;
            lock (_gate)
            {
                foreach (Guid panel in panels) _linkedPanels.Add(panel);
                ThingSettings next = _current.WithLinkedCameras(panels, linked);
                if (ReferenceEquals(next, _current)) return false;
                try
                {
                    _store.Save(next);
                }
                catch (Exception ex)
                {
                    // Still used until the Event Server restarts; taken again from XProtect Access after that.
                    _log("The cameras from Access Control could not be kept on disk.", ex);
                }

                _current = next;
                kept = next;
            }

            _log("Cameras taken from Access Control: " + kept.Things.Count(t => t.Value.Cameras.Count > 0) + " thing(s) with cameras.", null);
            _channel.Send(SettingsLinkIds.Settings, kept.ToJson());
            Changed?.Invoke(this, kept);
            return true;
        }

        /// <summary>Whether a thing's cameras come from XProtect Access, and so are not changed from here.</summary>
        public bool CamerasAreLinked(string rowKey)
        {
            lock (_gate)
            {
                return ThingSettings.PanelOf(rowKey) is Guid panel && _linkedPanels.Contains(panel);
            }
        }

        private string Keep(string rowKey, ThingSetting setting, bool checkedBy, Action? reply)
        {
            string refusal = ThingSettings.Problem(rowKey, setting);
            if (refusal.Length > 0) return refusal;

            ThingSettings? kept = null;
            lock (_gate)
            {
                try
                {
                    // Cameras that come from XProtect Access stay as it associates them.
                    if (ThingSettings.PanelOf(rowKey) is Guid panel && _linkedPanels.Contains(panel)) setting = setting with { Cameras = _current.Get(rowKey).Cameras };
                    ThingSettings next = _current.With(rowKey, setting);
                    _store.Save(next);
                    _current = next;
                    kept = next;
                }
                catch (Exception ex)
                {
                    _log("The settings could not be kept.", ex);
                    return "The Event Server could not keep the settings. Its log says why.";
                }
            }

            // By kind of thing only: the key holds no name, but who changed what is not the log's business.
            _log("Settings changed for a " + ThingSettings.KindOf(rowKey)?.ToString().ToLowerInvariant() + (checkedBy ? "." : " (not checked: no permission check is set up)."), null);

            reply?.Invoke();
            _channel.Send(SettingsLinkIds.Settings, kept.ToJson());
            Changed?.Invoke(this, kept);
            return string.Empty;
        }
    }

    /// <summary>A client's end: a copy of the settings, kept current, and changes sent to the Event Server.</summary>
    public sealed class RemoteSettings : ISettingsSource, IDisposable
    {
        private readonly IMessageChannel _channel;
        private readonly TimeSpan _timeout;
        private readonly Func<string> _user;
        private readonly Timer _timer;
        private readonly ConcurrentDictionary<string, TaskCompletionSource<string>> _pending = new ConcurrentDictionary<string, TaskCompletionSource<string>>();
        private ThingSettings _current = ThingSettings.Empty;
        private bool _answered;

        /// <param name="user">Who is signed in, sent with a change for the Event Server's check and log.</param>
        /// <param name="every">How often to ask whether the settings changed, in case a change was missed. Until the first answer, every two seconds.</param>
        public RemoteSettings(IMessageChannel channel, Func<string>? user = null, TimeSpan? every = null, TimeSpan? timeout = null)
        {
            _channel = channel ?? throw new ArgumentNullException(nameof(channel));
            _user = user ?? (() => string.Empty);
            _timeout = timeout ?? TimeSpan.FromSeconds(20);
            TimeSpan period = every ?? TimeSpan.FromSeconds(60);
            _channel.Received += OnReceived;
            _timer = new Timer(_ => OnTick(), null, TimeSpan.Zero, TimeSpan.FromSeconds(2));
            _period = period;
        }

        // One question at a time from the timer: a tick while the last is still running is skipped (see TickGate).
        private readonly TickGate _tick = new TickGate();

        private void OnTick()
        {
            if (!_tick.TryEnter()) return;
            try
            {
                Ask();
            }
            finally
            {
                _tick.Exit();
            }
        }

        private readonly TimeSpan _period;

        public ThingSettings Current => Volatile.Read(ref _current);

        public event EventHandler? Changed;

        public void Ask()
        {
            try
            {
                _channel.Send(SettingsLinkIds.Request, SettingsLinkJson.WriteRequest(Current.Version));
            }
            catch (Exception)
            {
                // Asked again shortly.
            }
        }

        public Task<string> ChangeAsync(string rowKey, ThingSetting setting, CancellationToken cancellationToken)
        {
            string problem = ThingSettings.Problem(rowKey, setting);
            if (problem.Length > 0) return Task.FromResult(problem);
            return SendAsync(id => SettingsLinkJson.WriteChange(id, rowKey, setting, _user()), cancellationToken);
        }

        public Task<string> ChangeManyAsync(IReadOnlyList<KeyValuePair<string, ThingSetting>> changes, CancellationToken cancellationToken)
        {
            if (changes is null) throw new ArgumentNullException(nameof(changes));
            if (changes.Count == 0) return Task.FromResult(string.Empty);
            foreach (KeyValuePair<string, ThingSetting> change in changes)
            {
                string problem = ThingSettings.Problem(change.Key, change.Value);
                if (problem.Length > 0) return Task.FromResult(problem);
            }

            return SendAsync(id => SettingsLinkJson.WriteChanges(id, changes, _user()), cancellationToken);
        }

        private async Task<string> SendAsync(Func<string, string> write, CancellationToken cancellationToken)
        {
            string requestId = Guid.NewGuid().ToString("N");
            var waiter = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            _pending[requestId] = waiter;
            try
            {
                try
                {
                    _channel.Send(SettingsLinkIds.Change, write(requestId));
                }
                catch (LinkRefusedException)
                {
                    return "XProtect is refusing this client. Sign out of XProtect and sign in again.";
                }
                catch (Exception ex)
                {
                    return "The change could not be sent to the Event Server. " + ex.Message;
                }

                Task finished = await Task.WhenAny(waiter.Task, Task.Delay(_timeout, cancellationToken)).ConfigureAwait(false);
                if (finished == waiter.Task) return await waiter.Task.ConfigureAwait(false);
                cancellationToken.ThrowIfCancellationRequested();
                return "The Event Server did not answer.";
            }
            finally
            {
                _pending.TryRemove(requestId, out _);
            }
        }

        public void Dispose()
        {
            _timer.Dispose();
            _channel.Received -= OnReceived;
        }

        private void OnReceived(object? sender, LinkMessage message)
        {
            try
            {
                if (message.Id == SettingsLinkIds.Settings)
                {
                    ThingSettings settings = ThingSettings.FromJson(message.Text);
                    if (!_answered)
                    {
                        _answered = true;
                        _timer.Change(_period, _period);
                    }

                    ThingSettings was = Interlocked.Exchange(ref _current, settings);
                    if (was.Version != settings.Version || was.Count != settings.Count) Changed?.Invoke(this, EventArgs.Empty);
                }
                else if (message.Id == SettingsLinkIds.ChangeReply)
                {
                    string refusal = SettingsLinkJson.ReadReply(message.Text, out string requestId);
                    if (_pending.TryGetValue(requestId, out TaskCompletionSource<string>? waiter)) waiter.TrySetResult(refusal);
                }
            }
            catch (Exception)
            {
                // Text this version does not understand changes nothing.
            }
        }
    }

    /// <summary>Settings held in memory, for where there is no Event Server: the demo data and the preview tool.</summary>
    public sealed class LocalSettings : ISettingsSource
    {
        private ThingSettings _current;

        public LocalSettings(ThingSettings? start = null)
        {
            _current = start ?? ThingSettings.Empty;
        }

        public ThingSettings Current => Volatile.Read(ref _current);

        public event EventHandler? Changed;

        public Task<string> ChangeAsync(string rowKey, ThingSetting setting, CancellationToken cancellationToken)
        {
            string problem = ThingSettings.Problem(rowKey, setting);
            if (problem.Length > 0) return Task.FromResult(problem);

            // As on the Event Server: a one-thing change leaves the point's Faulted and Restored events choice as it is.
            Volatile.Write(ref _current, Current.With(rowKey, setting with { FaultEvents = Current.Get(rowKey).FaultEvents }));
            Changed?.Invoke(this, EventArgs.Empty);
            return Task.FromResult(string.Empty);
        }

        public Task<string> ChangeManyAsync(IReadOnlyList<KeyValuePair<string, ThingSetting>> changes, CancellationToken cancellationToken)
        {
            if (changes is null) throw new ArgumentNullException(nameof(changes));
            ThingSettings next = Current;
            foreach (KeyValuePair<string, ThingSetting> change in changes)
            {
                string problem = ThingSettings.Problem(change.Key, change.Value);
                if (problem.Length > 0) return Task.FromResult(problem);
                next = next.With(change.Key, change.Value);
            }

            Volatile.Write(ref _current, next.AtVersion(Current.Version + 1));
            Changed?.Invoke(this, EventArgs.Empty);
            return Task.FromResult(string.Empty);
        }
    }
}
