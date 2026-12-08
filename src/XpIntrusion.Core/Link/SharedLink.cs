using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using XpIntrusion.Core.Feed;
using XpIntrusion.Core.Security;
using XpIntrusion.Core.Shared;
using XpIntrusion.Core.Text;

namespace XpIntrusion.Core.Link
{
    /// <summary>Names of the messages shared programming travels in. None ends in "Command": XProtect does not deliver those to plugins.</summary>
    public static class SharedLinkIds
    {
        public const string Get = "XpIntrusion.SharedGet";
        public const string GetReply = "XpIntrusion.SharedGetReply";
        public const string Save = "XpIntrusion.SharedSave";
        public const string SaveReply = "XpIntrusion.SharedSaveReply";
        public const string Preview = "XpIntrusion.SharedPreview";
        public const string PreviewReply = "XpIntrusion.SharedPreviewReply";
        public const string SyncRequest = "XpIntrusion.SharedSyncRequest";
        public const string SyncReply = "XpIntrusion.SharedSyncReply";
        public const string Answer = "XpIntrusion.SharedAnswer";
        public const string AnswerReply = "XpIntrusion.SharedAnswerReply";

        /// <summary>Server to clients: the shared programming or a panel's state changed. Ask again.</summary>
        public const string Changed = "XpIntrusion.SharedChanged";

        /// <summary>What the Event Server listens for.</summary>
        public static readonly IReadOnlyList<string> ToServer = new[] { Get, Save, Preview, SyncRequest, Answer };

        /// <summary>What clients listen for.</summary>
        public static readonly IReadOnlyList<string> ToClient = new[] { GetReply, SaveReply, PreviewReply, SyncReply, AnswerReply, Changed };
    }

    /// <summary>
    /// The Event Server's end of shared programming: hands it out, keeps changes (only for roles that allow
    /// Configure, as XProtect identifies the sender), says what a change would do, reports each panel's state,
    /// answers differences, and tells every client when anything changed (at most about once a second).
    /// </summary>
    public sealed class SharedLinkServer : IDisposable
    {
        private readonly IMessageChannel _channel;
        private readonly SharedEngine _engine;
        private readonly Func<LinkMessage, CommandVerdict>? _mayConfigure;
        private readonly Action<string, Exception?> _log;
        private readonly Timer _announce;
        private readonly object _pendingGate = new object();
        private int _changed;
        private bool _started;

        public SharedLinkServer(IMessageChannel channel, SharedEngine engine, Func<LinkMessage, CommandVerdict>? mayConfigure = null, Action<string, Exception?>? log = null,
            TimeSpan? announceEvery = null)
        {
            _channel = channel ?? throw new ArgumentNullException(nameof(channel));
            _engine = engine ?? throw new ArgumentNullException(nameof(engine));
            _mayConfigure = mayConfigure;
            _log = log ?? ((t, e) => { });
            TimeSpan every = announceEvery ?? TimeSpan.FromSeconds(1);
            _announce = new Timer(_ => Announce(), null, every, every);
        }

        internal Task Pending { get; private set; } = Task.CompletedTask;

        public void Start()
        {
            if (_started) return;
            _started = true;
            _channel.Received += OnReceived;
            _engine.Changed += OnChanged;
        }

        public void Dispose()
        {
            _channel.Received -= OnReceived;
            _engine.Changed -= OnChanged;
            _announce.Dispose();
        }

        private void OnChanged(object? sender, EventArgs e) => Interlocked.Exchange(ref _changed, 1);

        private void Announce()
        {
            if (Interlocked.Exchange(ref _changed, 0) == 0) return;
            try
            {
                _channel.Send(SharedLinkIds.Changed, Json.Obj().Set("version", _engine.Current.Version).ToString());
            }
            catch (Exception ex)
            {
                _log("Could not tell the clients that shared programming changed.", ex);
            }
        }

        private void OnReceived(object? sender, LinkMessage message)
        {
            Func<Task>? work = message.Id switch
            {
                SharedLinkIds.Get => () => Reply(message, SharedLinkIds.GetReply, j => j.Set("ok", true).Set("shared", SharedJson.Write(_engine.Current))),
                SharedLinkIds.SyncRequest => () => Reply(message, SharedLinkIds.SyncReply, j =>
                {
                    Json list = Json.Arr();
                    foreach (PanelSync s in _engine.Sync()) list.Add(SharedJson.Sync(s));
                    return j.Set("ok", true).Set("panels", list);
                }),
                SharedLinkIds.Preview => () => Reply(message, SharedLinkIds.PreviewReply, j =>
                {
                    SharedProgramming changed = SharedJson.Read(Json.Parse(message.Text)["shared"]);
                    Json list = Json.Arr();
                    foreach (PanelPlanSummary s in _engine.Preview(changed)) list.Add(SharedJson.Summary(s));
                    return j.Set("ok", true).Set("panels", list);
                }),
                SharedLinkIds.Save => () => SaveAsync(message),
                SharedLinkIds.Answer => () => AnswerAsync(message),
                _ => null,
            };
            if (work == null) return;

            Task task = Task.Run(async () =>
            {
                try
                {
                    await work().ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    _log("A shared programming message could not be handled.", ex);
                }
            });
            lock (_pendingGate) Pending = Task.WhenAll(Pending, task);
        }

        private Task Reply(LinkMessage message, string replyId, Func<Json, Json> answer)
        {
            string requestId = Json.Parse(message.Text)["requestId"].Text ?? string.Empty;
            Json reply = Json.Obj().Set("requestId", requestId);
            try
            {
                reply = answer(reply);
            }
            catch (FormatException ex)
            {
                reply.Set("ok", false).Set("message", "The Event Server could not read that: " + ex.Message);
            }

            _channel.Send(replyId, reply.ToString(), message.From);
            return Task.CompletedTask;
        }

        private string? Refusal(LinkMessage message, out string user)
        {
            Json j = Json.Parse(message.Text);
            string named = j["user"].Text ?? string.Empty;
            CommandVerdict verdict = _mayConfigure?.Invoke(message) ?? CommandVerdict.Allowed(named);
            user = verdict.User.Length > 0 ? verdict.User : named;
            return verdict.Kind switch
            {
                CommandVerdictKind.Allowed => null,
                CommandVerdictKind.Denied => verdict.Reason.Length > 0 ? verdict.Reason : PanelPermissions.ConfigureRefusal,
                _ => "The Event Server could not tell whether your role allows changing shared programming, so nothing was changed. Try again in a moment.",
            };
        }

        private Task SaveAsync(LinkMessage message)
        {
            Json j = Json.Parse(message.Text);
            string requestId = j["requestId"].Text ?? string.Empty;
            Json reply = Json.Obj().Set("requestId", requestId);
            string? refused = Refusal(message, out string user);
            if (refused != null)
            {
                _channel.Send(SharedLinkIds.SaveReply, reply.Set("version", _engine.Current.Version).Set("problem", refused).Set("affected", 0).ToString(), message.From);
                return Task.CompletedTask;
            }

            SharedSaveResult result;
            try
            {
                SharedProgramming changed = SharedJson.Read(j["shared"]);
                var passcodes = new Dictionary<Guid, string>();
                foreach (KeyValuePair<string, Json> p in j["passcodes"].Properties)
                {
                    // Only ever sealed for this server: a passcode in the clear is refused, not kept.
                    if (!Guid.TryParse(p.Key, out Guid id) || !SecretBox.IsEncrypted(p.Value.Text)) throw new FormatException("A passcode did not arrive sealed for this Event Server.");
                    passcodes[id] = p.Value.Text!;
                }

                result = _engine.Save(changed, passcodes, user);
            }
            catch (FormatException ex)
            {
                result = new SharedSaveResult(_engine.Current.Version, "Nothing was saved: " + ex.Message, 0);
            }

            _log("Shared programming: save by " + user + (result.Problem == null ? ", version " + result.Version + ", " + result.PanelsAffected + " panel(s) to change." : " refused: " + result.Problem), null);
            _channel.Send(SharedLinkIds.SaveReply, reply.Set("version", result.Version).Set("problem", result.Problem).Set("affected", result.PanelsAffected).ToString(), message.From);
            return Task.CompletedTask;
        }

        private async Task AnswerAsync(LinkMessage message)
        {
            Json j = Json.Parse(message.Text);
            Json reply = Json.Obj().Set("requestId", j["requestId"].Text ?? string.Empty);
            string? problem = Refusal(message, out string user);
            if (problem == null)
            {
                problem = Enum.TryParse(j["answer"].Text, false, out DifferenceAnswer answer)
                    ? await _engine.AnswerAsync(j["key"].Text ?? string.Empty, answer, user).ConfigureAwait(false)
                    : "That is not an answer this version knows.";
            }

            _channel.Send(SharedLinkIds.AnswerReply, reply.Set("problem", problem).ToString(), message.From);
        }
    }

    /// <summary>
    /// A client's end of shared programming (<see cref="ISharedProgrammingService"/>) over the link. New
    /// passcodes are sealed for the Event Server's key before they leave the client.
    /// </summary>
    public sealed class RemoteSharedProgramming : ISharedProgrammingService, IDisposable
    {
        private readonly IMessageChannel _channel;
        private readonly Func<string> _user;
        private readonly Func<bool> _mayConfigure;
        private readonly TimeSpan _timeout;
        private readonly ConcurrentDictionary<string, TaskCompletionSource<Json>> _pending = new ConcurrentDictionary<string, TaskCompletionSource<Json>>();

        public RemoteSharedProgramming(IMessageChannel channel, Func<string>? user = null, Func<bool>? mayConfigure = null, TimeSpan? timeout = null)
        {
            _channel = channel ?? throw new ArgumentNullException(nameof(channel));
            _user = user ?? (() => string.Empty);
            _mayConfigure = mayConfigure ?? (() => false);
            _timeout = timeout ?? TimeSpan.FromSeconds(60);
            _channel.Received += OnReceived;
        }

        public bool MayConfigure
        {
            get
            {
                try
                {
                    return _mayConfigure();
                }
                catch (Exception)
                {
                    return false;
                }
            }
        }

        public event EventHandler? Changed;

        // Whether the Event Server was answering at the last look: -1 not known yet, 0 no, 1 yes.
        private int _answering = -1;

        /// <summary>
        /// Follows the link to the Event Server. When the server answers again after it was away (restarted,
        /// say), everything showing shared programming reads it again. The server starts with nothing to say
        /// about the panels, so a client would otherwise go on showing how they stood before, "1 not ready" say.
        /// </summary>
        public void Follow(ISiteFeed feed)
        {
            if (feed is null) throw new ArgumentNullException(nameof(feed));
            feed.Changed += (s, site) => LinkAnswering(RemoteSiteFeed.IsAnswering(site.Notice));
        }

        /// <summary>Whether the Event Server is answering now. Returns true when it has come back, and has everything read again.</summary>
        public bool LinkAnswering(bool answering)
        {
            int was = Interlocked.Exchange(ref _answering, answering ? 1 : 0);
            if (!answering || was != 0) return false;
            Changed?.Invoke(this, EventArgs.Empty);
            return true;
        }

        public async Task<SharedProgramming> GetAsync(CancellationToken cancellationToken)
        {
            Json reply = await AskOrThrowAsync(SharedLinkIds.Get, j => j, cancellationToken).ConfigureAwait(false);
            return SharedJson.Read(reply["shared"]);
        }

        public async Task<SharedSaveResult> SaveAsync(SharedProgramming changed, IReadOnlyDictionary<Guid, string>? passcodes, CancellationToken cancellationToken)
        {
            if (changed is null) throw new ArgumentNullException(nameof(changed));
            Json sealedCodes = Json.Obj();
            if (passcodes != null && passcodes.Count > 0)
            {
                string? key = await KeyAsync(cancellationToken).ConfigureAwait(false);
                if (key == null) return new SharedSaveResult(changed.Version, "The Event Server's key for passcodes could not be had, so nothing was saved.", 0);
                foreach (KeyValuePair<Guid, string> p in passcodes) sealedCodes.Set(p.Key.ToString("D"), SecretBox.Encrypt(p.Value, key));
            }

            Json? reply = await AskAsync(SharedLinkIds.Save, j => j.Set("user", _user()).Set("shared", SharedJson.Write(changed)).Set("passcodes", sealedCodes), cancellationToken).ConfigureAwait(false);
            if (reply == null) return new SharedSaveResult(changed.Version, "The Event Server did not answer, so it is not known whether this was saved. Look again.", 0);
            return new SharedSaveResult(reply["version"].Long ?? changed.Version, reply["problem"].Text, reply["affected"].Int ?? 0);
        }

        public async Task<IReadOnlyList<PanelPlanSummary>> PreviewAsync(SharedProgramming changed, CancellationToken cancellationToken)
        {
            Json reply = await AskOrThrowAsync(SharedLinkIds.Preview, j => j.Set("shared", SharedJson.Write(changed)), cancellationToken).ConfigureAwait(false);
            return reply["panels"].Items.Select(SharedJson.ReadSummary).ToList();
        }

        public async Task<IReadOnlyList<PanelSync>> GetSyncAsync(CancellationToken cancellationToken)
        {
            Json reply = await AskOrThrowAsync(SharedLinkIds.SyncRequest, j => j, cancellationToken).ConfigureAwait(false);
            return reply["panels"].Items.Select(SharedJson.ReadSync).ToList();
        }

        public async Task AnswerAsync(string differenceKey, DifferenceAnswer answer, CancellationToken cancellationToken)
        {
            Json? reply = await AskAsync(SharedLinkIds.Answer, j => j.Set("user", _user()).Set("key", differenceKey).Set("answer", answer.ToString()), cancellationToken).ConfigureAwait(false);
            if (reply == null) throw new InvalidOperationException("The Event Server did not answer.");
            if (reply["problem"].Text is string problem) throw new InvalidOperationException(problem);
        }

        public void Dispose() => _channel.Received -= OnReceived;

        private async Task<Json> AskOrThrowAsync(string id, Func<Json, Json> message, CancellationToken cancellationToken)
        {
            Json? reply = await AskAsync(id, message, cancellationToken).ConfigureAwait(false);
            if (reply == null) throw new InvalidOperationException("The Event Server did not answer.");
            if (reply["ok"].Bool != true) throw new InvalidOperationException(reply["message"].Text ?? "The Event Server could not do that.");
            return reply;
        }

        private async Task<string?> KeyAsync(CancellationToken cancellationToken)
        {
            string requestId = Guid.NewGuid().ToString("N");
            Json? reply = await AskAsync(ProgrammingLinkIds.KeyRequest, j => j, cancellationToken, requestId, TimeSpan.FromSeconds(10)).ConfigureAwait(false);
            string? key = reply?["key"].Text;
            return string.IsNullOrEmpty(key) ? null : key;
        }

        private async Task<Json?> AskAsync(string id, Func<Json, Json> message, CancellationToken cancellationToken, string? requestId = null, TimeSpan? timeout = null)
        {
            requestId ??= Guid.NewGuid().ToString("N");
            var waiter = new TaskCompletionSource<Json>(TaskCreationOptions.RunContinuationsAsynchronously);
            _pending[requestId] = waiter;
            try
            {
                _channel.Send(id, message(Json.Obj().Set("requestId", requestId)).ToString());
                Task finished = await Task.WhenAny(waiter.Task, Task.Delay(timeout ?? _timeout, cancellationToken)).ConfigureAwait(false);
                cancellationToken.ThrowIfCancellationRequested();
                return finished == waiter.Task ? await waiter.Task.ConfigureAwait(false) : null;
            }
            finally
            {
                _pending.TryRemove(requestId, out _);
            }
        }

        private void OnReceived(object? sender, LinkMessage message)
        {
            try
            {
                if (message.Id == SharedLinkIds.Changed)
                {
                    Changed?.Invoke(this, EventArgs.Empty);
                    return;
                }

                if (!SharedLinkIds.ToClient.Contains(message.Id) && message.Id != ProgrammingLinkIds.KeyReply) return;
                Json j = Json.Parse(message.Text);
                string? requestId = j["requestId"].Text;
                if (requestId != null && _pending.TryGetValue(requestId, out TaskCompletionSource<Json>? waiter)) waiter.TrySetResult(j);
            }
            catch (Exception)
            {
                // Text this version does not understand changes nothing.
            }
        }
    }
}
