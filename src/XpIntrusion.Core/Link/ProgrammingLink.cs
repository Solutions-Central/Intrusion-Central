using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using XpIntrusion.Core.Programming;
using XpIntrusion.Core.Security;
using XpIntrusion.Core.Text;

namespace XpIntrusion.Core.Link
{
    /// <summary>Names of the messages panel programming travels in. None ends in "Command": XProtect does not deliver those to plugins.</summary>
    public static class ProgrammingLinkIds
    {
        /// <summary>Client to server: "send me this panel's programming" (read again from the panel when asked to).</summary>
        public const string SheetRequest = "XpIntrusion.ProgrammingSheetRequest";

        /// <summary>Server to the client that asked: the programming, or why it could not be had.</summary>
        public const string Sheet = "XpIntrusion.ProgrammingSheet";

        /// <summary>Server to clients: a panel's programming changed (after a change, or read again). Ask for it again.</summary>
        public const string SheetChanged = "XpIntrusion.ProgrammingSheetChanged";

        /// <summary>Client to server: edits after Review and Send.</summary>
        public const string Change = "XpIntrusion.ProgrammingChange";

        /// <summary>Server to the client that asked: what became of each edit.</summary>
        public const string ChangeReply = "XpIntrusion.ProgrammingChangeReply";

        /// <summary>Client to server: look for panels on a range of addresses.</summary>
        public const string Discover = "XpIntrusion.ProgrammingDiscover";

        /// <summary>Server to the client that asked: the panels found.</summary>
        public const string Discovered = "XpIntrusion.ProgrammingDiscovered";

        /// <summary>Client to server: the Event Server's public key, to encrypt a user's new passcode for it.</summary>
        public const string KeyRequest = "XpIntrusion.KeyRequest";

        /// <summary>Server to the client that asked: the public key.</summary>
        public const string KeyReply = "XpIntrusion.KeyReply";
    }

    /// <summary>Looks for panels on the network by asking each address what it is. Nothing is signed in to or changed.</summary>
    public interface IPanelDiscovery
    {
        Task<IReadOnlyList<DiscoveredPanel>> DiscoverAsync(string fromAddress, string toAddress, int port, CancellationToken cancellationToken);
    }

    /// <summary>Programming as text, for the link.</summary>
    public static class ProgrammingJson
    {
        public static Json Sheet(ProgrammingSheet sheet)
        {
            Json tables = Json.Obj();
            foreach (KeyValuePair<ProgrammingTable, IReadOnlyList<ProgrammingRow>> table in sheet.Tables)
            {
                Json rows = Json.Arr();
                foreach (ProgrammingRow row in table.Value)
                {
                    Json cells = Json.Obj();
                    foreach (KeyValuePair<string, string> cell in row.Cells) cells.Set(cell.Key, cell.Value);
                    rows.Add(Json.Obj().Set("n", row.Number).Set("c", cells));
                }

                tables.Set(table.Key.ToString(), rows);
            }

            return Json.Obj().Set("panelId", sheet.PanelId.ToString("D"))
                .Set("readAt", sheet.ReadAt?.ToString("o", CultureInfo.InvariantCulture))
                .Set("tables", tables);
        }

        public static ProgrammingSheet ReadSheet(Json j)
        {
            Guid.TryParse(j["panelId"].Text, out Guid panel);
            DateTimeOffset? readAt = DateTimeOffset.TryParse(j["readAt"].Text, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out DateTimeOffset at) ? at : (DateTimeOffset?)null;
            var tables = new Dictionary<ProgrammingTable, IReadOnlyList<ProgrammingRow>>();
            foreach (KeyValuePair<string, Json> table in j["tables"].Properties)
            {
                // A table this version does not know is left out; the rest is still shown.
                if (!Enum.TryParse(table.Key, false, out ProgrammingTable kind)) continue;
                var rows = new List<ProgrammingRow>();
                foreach (Json row in table.Value.Items)
                {
                    var cells = new Dictionary<string, string>(StringComparer.Ordinal);
                    foreach (KeyValuePair<string, Json> cell in row["c"].Properties) cells[cell.Key] = cell.Value.Text ?? string.Empty;
                    rows.Add(new ProgrammingRow(row["n"].Int ?? 0, cells));
                }

                tables[kind] = rows;
            }

            return new ProgrammingSheet(panel, readAt, tables);
        }

        public static Json Edit(ProgrammingEdit e) =>
            Json.Obj().Set("t", e.Table.ToString()).Set("r", e.Row).Set("c", e.Column).Set("b", e.Before).Set("a", e.After);

        /// <exception cref="FormatException">Not an edit this version understands.</exception>
        public static ProgrammingEdit ReadEdit(Json j)
        {
            if (!Enum.TryParse(j["t"].Text, false, out ProgrammingTable table)) throw new FormatException("Unknown table.");
            return new ProgrammingEdit(table, j["r"].Int ?? throw new FormatException("No row."), j["c"].Text, j["b"].Text, j["a"].Text);
        }

        public static Json Reply(ProgrammingChangeReply reply)
        {
            Json results = Json.Arr();
            foreach (ProgrammingEditResult r in reply.Results)
            {
                // A passcode goes to the server once; it never comes back.
                ProgrammingEdit shown = r.Edit.Column == "passcode" ? r.Edit with { Before = null, After = null } : r.Edit;
                results.Add(Edit(shown).Set("done", r.Done).Set("why", r.Refusal));
            }

            return Json.Obj().Set("requestId", reply.RequestId).Set("results", results);
        }

        public static ProgrammingChangeReply ReadReply(Json j)
        {
            var results = new List<ProgrammingEditResult>();
            foreach (Json r in j["results"].Items)
            {
                results.Add(new ProgrammingEditResult(ReadEdit(r), r["done"].Bool == true, r["why"].Text));
            }

            return new ProgrammingChangeReply(j["requestId"].Text ?? string.Empty, results);
        }

        public static Json Discovered(DiscoveredPanel p) =>
            Json.Obj().Set("address", p.Address).Set("port", p.Port).Set("model", p.Model).Set("firmware", p.Firmware)
                .Set("ready", p.AutomationReady).Set("known", p.KnownPanelId?.ToString("D"));

        public static DiscoveredPanel ReadDiscovered(Json j) =>
            new DiscoveredPanel(j["address"].Text ?? string.Empty, j["port"].Int ?? 0, j["model"].Text ?? string.Empty, j["firmware"].Text ?? string.Empty,
                j["ready"].Bool == true, Guid.TryParse(j["known"].Text, out Guid known) ? known : (Guid?)null);
    }

    /// <summary>
    /// The Event Server's end of the programming pages: hands out each panel's programming, carries out
    /// changes (only for roles that allow Configure, as XProtect identifies the sender), looks for panels on
    /// the network, and tells every client when a panel's programming changed.
    /// </summary>
    public sealed class ProgrammingLinkServer : IDisposable
    {
        private readonly IMessageChannel _channel;
        private readonly Func<Guid, IPanelProgramming?> _panels;
        private readonly Func<LinkMessage, CommandVerdict>? _mayConfigure;
        private readonly Func<string, string>? _decrypt;
        private readonly Func<string>? _publicKey;
        private readonly Func<Guid, ProgrammingEdit, string, Task<string?>>? _xprotect;
        private readonly IPanelDiscovery? _discovery;
        private readonly Action<string>? _audit;
        private readonly Action<string, Exception?> _log;
        private readonly PanelWriteGates _gates;
        private readonly object _pendingGate = new object();
        private bool _started;

        /// <param name="mayConfigure">Whether the sender may change programming and look for panels. Null allows everything and logs that nothing checked it.</param>
        /// <param name="decrypt">Opens a passcode the client encrypted with <paramref name="publicKey"/>. Null refuses passcode changes.</param>
        /// <param name="xprotect">Keeps a change to one of XProtect's own columns (device type, cameras), given the panel and the user's name. Null to refuse them.</param>
        /// <param name="audit">One line for each edit carried out or refused, with who asked. Never holds a passcode.</param>
        public ProgrammingLinkServer(IMessageChannel channel, Func<Guid, IPanelProgramming?> panels, Func<LinkMessage, CommandVerdict>? mayConfigure = null,
            Func<string, string>? decrypt = null, Func<string>? publicKey = null, Func<Guid, ProgrammingEdit, string, Task<string?>>? xprotect = null,
            IPanelDiscovery? discovery = null, Action<string>? audit = null, Action<string, Exception?>? log = null, PanelWriteGates? gates = null)
        {
            _channel = channel ?? throw new ArgumentNullException(nameof(channel));
            _panels = panels ?? throw new ArgumentNullException(nameof(panels));
            _mayConfigure = mayConfigure;
            _decrypt = decrypt;
            _publicKey = publicKey;
            _xprotect = xprotect;
            _discovery = discovery;
            _audit = audit;
            _log = log ?? ((text, ex) => { });
            _gates = gates ?? new PanelWriteGates();
        }

        /// <summary>The work under way, for tests to wait on.</summary>
        internal Task Pending { get; private set; } = Task.CompletedTask;

        public void Start()
        {
            if (_started) return;
            _started = true;
            _channel.Received += OnReceived;
        }

        public void Dispose() => _channel.Received -= OnReceived;

        /// <summary>Tells every client that a panel's programming changed, so open pages ask for it again.</summary>
        public void Announce(Guid panelId, DateTimeOffset? readAt)
        {
            try
            {
                _channel.Send(ProgrammingLinkIds.SheetChanged, Json.Obj().Set("panelId", panelId.ToString("D")).Set("readAt", readAt?.ToString("o", CultureInfo.InvariantCulture)).ToString());
            }
            catch (Exception ex)
            {
                _log("Could not tell the clients that a panel's programming changed.", ex);
            }
        }

        private void OnReceived(object? sender, LinkMessage message)
        {
            Func<Task>? work = message.Id switch
            {
                ProgrammingLinkIds.SheetRequest => () => SheetAsync(message),
                ProgrammingLinkIds.Change => () => ChangeAsync(message),
                ProgrammingLinkIds.Discover => () => DiscoverAsync(message),
                ProgrammingLinkIds.KeyRequest => () => KeyAsync(message),
                _ => null,
            };
            if (work == null) return;

            // Checks ask XProtect and panels take seconds: never on the thread that receives messages.
            Task task = Task.Run(async () =>
            {
                try
                {
                    await work().ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    _log("A programming message could not be handled.", ex);
                }
            });
            lock (_pendingGate) Pending = Task.WhenAll(Pending, task);
        }

        private Task KeyAsync(LinkMessage message)
        {
            string requestId = Json.Parse(message.Text)["requestId"].Text ?? string.Empty;
            string? key = null;
            try
            {
                key = _publicKey?.Invoke();
            }
            catch (Exception ex)
            {
                _log("The Event Server's key for passcodes could not be had.", ex);
            }

            _channel.Send(ProgrammingLinkIds.KeyReply, Json.Obj().Set("requestId", requestId).Set("key", key).ToString(), message.From);
            return Task.CompletedTask;
        }

        private async Task SheetAsync(LinkMessage message)
        {
            Json j = Json.Parse(message.Text);
            string requestId = j["requestId"].Text ?? string.Empty;
            Guid.TryParse(j["panelId"].Text, out Guid panelId);
            Json reply = Json.Obj().Set("requestId", requestId).Set("panelId", panelId.ToString("D"));

            IPanelProgramming? panel = _panels(panelId);
            if (panel == null)
            {
                _channel.Send(ProgrammingLinkIds.Sheet, reply.Set("ok", false).Set("message", "The panel is not connected.").ToString(), message.From);
                return;
            }

            try
            {
                ProgrammingSheet? sheet = panel.Sheet;
                if (sheet == null || j["fresh"].Bool == true)
                {
                    SemaphoreSlim gate = _gates.For(panelId);
                    await gate.WaitAsync().ConfigureAwait(false);
                    try
                    {
                        // Another client may have had it read while this one waited.
                        sheet = j["fresh"].Bool == true || panel.Sheet == null ? await panel.ReadSheetAsync(CancellationToken.None).ConfigureAwait(false) : panel.Sheet;
                    }
                    finally
                    {
                        gate.Release();
                    }
                }

                _channel.Send(ProgrammingLinkIds.Sheet, reply.Set("ok", true).Set("sheet", ProgrammingJson.Sheet(sheet)).ToString(), message.From);
            }
            catch (Exception ex) when (!(ex is OutOfMemoryException))
            {
                _log("Reading a panel's programming failed.", ex);
                _channel.Send(ProgrammingLinkIds.Sheet, reply.Set("ok", false).Set("message", "The panel's programming could not be read. " + ex.Message).ToString(), message.From);
            }
        }

        private async Task ChangeAsync(LinkMessage message)
        {
            Json j = Json.Parse(message.Text);
            string requestId = j["requestId"].Text ?? string.Empty;
            Guid.TryParse(j["panelId"].Text, out Guid panelId);
            string named = j["user"].Text ?? string.Empty;

            var edits = new List<ProgrammingEdit>();
            foreach (Json e in j["edits"].Items) edits.Add(ProgrammingJson.ReadEdit(e));

            ProgrammingChangeReply Everything(string why) =>
                new ProgrammingChangeReply(requestId, edits.Select(e => new ProgrammingEditResult(e, false, why)).ToList());

            CommandVerdict verdict = _mayConfigure?.Invoke(message) ?? CommandVerdict.Allowed(named);
            string user = verdict.User.Length > 0 ? verdict.User : named;
            ProgrammingChangeReply reply;
            IPanelProgramming? panel = _panels(panelId);
            if (verdict.Kind == CommandVerdictKind.Denied)
            {
                reply = Everything(verdict.Reason.Length > 0 ? verdict.Reason : PanelPermissions.ConfigureRefusal);
            }
            else if (verdict.Kind == CommandVerdictKind.Unknown)
            {
                _log("Programming change refused: " + verdict.Reason, null);
                reply = Everything("The Event Server could not tell whether your role allows changing panel programming, so nothing was sent. Try again in a moment.");
            }
            else if (panel == null)
            {
                reply = Everything("The panel is not connected.");
            }
            else
            {
                // A new passcode was encrypted for this server by the client; it is opened only here, for the panel.
                var opened = new List<ProgrammingEdit>();
                var refusedAtOnce = new Dictionary<int, string>();
                for (int i = 0; i < edits.Count; i++)
                {
                    ProgrammingEdit e = edits[i];
                    if (e.Column == "passcode" && !string.IsNullOrEmpty(e.After))
                    {
                        string? plain = null;
                        try
                        {
                            if (_decrypt != null && SecretBox.IsEncrypted(e.After)) plain = _decrypt(e.After!);
                        }
                        catch (Exception)
                        {
                            // Said below, without the details: they could be about the secret.
                        }

                        if (plain == null)
                        {
                            refusedAtOnce[i] = "The passcode did not arrive in a form this Event Server can open, so it was not sent. Close the page and try again.";
                            opened.Add(e with { After = null });
                            continue;
                        }

                        opened.Add(e with { After = plain });
                    }
                    else
                    {
                        opened.Add(e);
                    }
                }

                var request = new ProgrammingChangeRequest(requestId, panelId, opened.Where((e, i) => !refusedAtOnce.ContainsKey(i)).ToList());
                SemaphoreSlim gate = _gates.For(panelId);
                await gate.WaitAsync().ConfigureAwait(false);
                ProgrammingChangeReply done;
                try
                {
                    done = await ProgrammingChanges.ApplyAsync(request, panel, _xprotect == null ? null : e => _xprotect(panelId, e, user), CancellationToken.None).ConfigureAwait(false);
                }
                finally
                {
                    gate.Release();
                }

                // Back in the order sent, with the passcodes as they arrived (never the opened ones).
                var results = new List<ProgrammingEditResult>();
                int k = 0;
                for (int i = 0; i < edits.Count; i++)
                {
                    results.Add(refusedAtOnce.TryGetValue(i, out string? why)
                        ? new ProgrammingEditResult(edits[i], false, why)
                        : done.Results[k++] with { Edit = edits[i] });
                }

                reply = new ProgrammingChangeReply(requestId, results);
            }

            ProgrammingTableInfo? Info(ProgrammingTable t) => ProgrammingSchema.Tables(panel?.Limits ?? ProgrammingSchema.Limits.B9512G).FirstOrDefault(x => x.Table == t);
            foreach (ProgrammingEditResult r in reply.Results)
            {
                _audit?.Invoke(panelId.ToString("D") + "\t" + user + "\t" + (r.Done ? "Done" : "Refused") + "\t" + r.Edit.ForLog(r.Edit.Column == null ? null : Info(r.Edit.Table)?.Column(r.Edit.Column))
                    + (r.Done ? string.Empty : "\t" + r.Refusal));
            }

            int doneCount = reply.Results.Count(r => r.Done);
            _log("Programming: " + reply.Results.Count + " change(s) to panel " + panelId.ToString("D") + ", " + doneCount + " done, " + (reply.Results.Count - doneCount) + " refused"
                + (_mayConfigure == null ? " (not checked: no permission check is set up)." : "."), null);

            _channel.Send(ProgrammingLinkIds.ChangeReply, ProgrammingJson.Reply(reply).ToString(), message.From);
            if (doneCount > 0 && panel != null) Announce(panelId, panel.Sheet?.ReadAt);
        }

        private async Task DiscoverAsync(LinkMessage message)
        {
            Json j = Json.Parse(message.Text);
            string requestId = j["requestId"].Text ?? string.Empty;
            Json reply = Json.Obj().Set("requestId", requestId);

            CommandVerdict verdict = _mayConfigure?.Invoke(message) ?? CommandVerdict.Allowed();
            if (verdict.Kind != CommandVerdictKind.Allowed)
            {
                _channel.Send(ProgrammingLinkIds.Discovered, reply.Set("ok", false).Set("message", verdict.Kind == CommandVerdictKind.Denied ? PanelPermissions.ConfigureRefusal : "The Event Server could not tell whether your role allows this. Try again in a moment.").ToString(), message.From);
                return;
            }

            if (_discovery == null)
            {
                _channel.Send(ProgrammingLinkIds.Discovered, reply.Set("ok", false).Set("message", "This Event Server cannot look for panels.").ToString(), message.From);
                return;
            }

            try
            {
                IReadOnlyList<DiscoveredPanel> found = await _discovery.DiscoverAsync(j["from"].Text ?? string.Empty, j["to"].Text ?? string.Empty, j["port"].Int ?? 7700, CancellationToken.None).ConfigureAwait(false);
                Json list = Json.Arr();
                foreach (DiscoveredPanel p in found) list.Add(ProgrammingJson.Discovered(p));
                _channel.Send(ProgrammingLinkIds.Discovered, reply.Set("ok", true).Set("panels", list).ToString(), message.From);
            }
            catch (ArgumentException ex)
            {
                _channel.Send(ProgrammingLinkIds.Discovered, reply.Set("ok", false).Set("message", ex.Message).ToString(), message.From);
            }
        }
    }

    /// <summary>
    /// A client's end of the programming pages (<see cref="IProgrammingService"/>) over the link. A new
    /// passcode is encrypted for the Event Server before it leaves the client, so it is never readable on
    /// XProtect's message bus.
    /// </summary>
    public sealed class RemoteProgramming : IProgrammingService, IDisposable
    {
        private readonly IMessageChannel _channel;
        private readonly Func<string> _user;
        private readonly Func<bool> _mayConfigure;
        private readonly TimeSpan _timeout;
        private readonly TimeSpan _readTimeout;
        private readonly ConcurrentDictionary<string, TaskCompletionSource<Json>> _pending = new ConcurrentDictionary<string, TaskCompletionSource<Json>>();

        /// <param name="mayConfigure">Whether the signed-in user's role allows Configure (the Event Server checks again).</param>
        /// <param name="timeout">How long to wait for a change or a search for panels.</param>
        /// <param name="readTimeout">How long to wait for programming read afresh from a panel (it takes tens of seconds).</param>
        public RemoteProgramming(IMessageChannel channel, Func<string>? user = null, Func<bool>? mayConfigure = null, TimeSpan? timeout = null, TimeSpan? readTimeout = null)
        {
            _channel = channel ?? throw new ArgumentNullException(nameof(channel));
            _user = user ?? (() => string.Empty);
            _mayConfigure = mayConfigure ?? (() => false);
            _timeout = timeout ?? TimeSpan.FromSeconds(120);
            _readTimeout = readTimeout ?? TimeSpan.FromSeconds(180);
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

        public event EventHandler<Guid>? SheetChanged;

        /// <summary>The panel's programming. Null when the panel is not connected or could not be read.</summary>
        public Task<ProgrammingSheet?> GetSheetAsync(Guid panelId, CancellationToken cancellationToken) => GetSheetAsync(panelId, false, cancellationToken);

        /// <param name="fresh">Read it again from the panel now, rather than as the Event Server last read it.</param>
        public async Task<ProgrammingSheet?> GetSheetAsync(Guid panelId, bool fresh, CancellationToken cancellationToken)
        {
            Json? reply = await AskAsync(ProgrammingLinkIds.SheetRequest, id => Json.Obj().Set("requestId", id).Set("panelId", panelId.ToString("D")).Set("fresh", fresh), _readTimeout, cancellationToken).ConfigureAwait(false);
            if (reply == null || reply["ok"].Bool != true) return null;
            return ProgrammingJson.ReadSheet(reply["sheet"]);
        }

        public async Task<ProgrammingChangeReply> SendAsync(ProgrammingChangeRequest request, CancellationToken cancellationToken)
        {
            if (request is null) throw new ArgumentNullException(nameof(request));
            ProgrammingChangeReply Everything(string why) =>
                new ProgrammingChangeReply(request.RequestId, request.Edits.Select(e => new ProgrammingEditResult(e with { Before = e.Column == "passcode" ? null : e.Before, After = e.Column == "passcode" ? null : e.After }, false, why)).ToList());

            // A passcode leaves this client only encrypted for the Event Server.
            var edits = new List<ProgrammingEdit>();
            string? key = null;
            foreach (ProgrammingEdit e in request.Edits)
            {
                if (e.Column == "passcode" && !string.IsNullOrEmpty(e.After))
                {
                    key ??= await KeyAsync(cancellationToken).ConfigureAwait(false);
                    if (key == null) return Everything("The Event Server's key for passcodes could not be had, so nothing was sent.");
                    edits.Add(e with { Before = null, After = SecretBox.Encrypt(e.After!, key) });
                }
                else
                {
                    edits.Add(e);
                }
            }

            Json list = Json.Arr();
            foreach (ProgrammingEdit e in edits) list.Add(ProgrammingJson.Edit(e));
            Json? reply = await AskAsync(ProgrammingLinkIds.Change, id => Json.Obj().Set("requestId", id).Set("panelId", request.PanelId.ToString("D")).Set("user", _user()).Set("edits", list),
                _timeout, cancellationToken, request.RequestId).ConfigureAwait(false);
            if (reply == null) return Everything("The Event Server did not answer, so it is not known what was done. Look again before sending.");

            ProgrammingChangeReply answer = ProgrammingJson.ReadReply(reply);

            // In the order sent, with the edits as the caller made them (never with a passcode in them).
            var results = new List<ProgrammingEditResult>();
            for (int i = 0; i < request.Edits.Count; i++)
            {
                ProgrammingEdit mine = request.Edits[i].Column == "passcode" ? request.Edits[i] with { Before = null, After = null } : request.Edits[i];
                results.Add(i < answer.Results.Count ? answer.Results[i] with { Edit = mine } : new ProgrammingEditResult(mine, false, "The Event Server did not say what became of this."));
            }

            return new ProgrammingChangeReply(request.RequestId, results);
        }

        public async Task<IReadOnlyList<DiscoveredPanel>> DiscoverAsync(string fromAddress, string toAddress, int port, CancellationToken cancellationToken)
        {
            Json? reply = await AskAsync(ProgrammingLinkIds.Discover, id => Json.Obj().Set("requestId", id).Set("from", fromAddress).Set("to", toAddress).Set("port", port), _timeout, cancellationToken).ConfigureAwait(false);
            if (reply == null) throw new InvalidOperationException("The Event Server did not answer.");
            if (reply["ok"].Bool != true) throw new InvalidOperationException(reply["message"].Text ?? "The Event Server could not look for panels.");
            return reply["panels"].Items.Select(ProgrammingJson.ReadDiscovered).ToList();
        }

        public void Dispose() => _channel.Received -= OnReceived;

        private async Task<string?> KeyAsync(CancellationToken cancellationToken)
        {
            Json? reply = await AskAsync(ProgrammingLinkIds.KeyRequest, id => Json.Obj().Set("requestId", id), TimeSpan.FromSeconds(10), cancellationToken).ConfigureAwait(false);
            string? key = reply?["key"].Text;
            return string.IsNullOrEmpty(key) ? null : key;
        }

        private async Task<Json?> AskAsync(string id, Func<string, Json> message, TimeSpan timeout, CancellationToken cancellationToken, string? requestId = null)
        {
            requestId ??= Guid.NewGuid().ToString("N");
            var waiter = new TaskCompletionSource<Json>(TaskCreationOptions.RunContinuationsAsynchronously);
            _pending[requestId] = waiter;
            try
            {
                _channel.Send(id, message(requestId).ToString());
                Task finished = await Task.WhenAny(waiter.Task, Task.Delay(timeout, cancellationToken)).ConfigureAwait(false);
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
                if (message.Id == ProgrammingLinkIds.SheetChanged)
                {
                    if (Guid.TryParse(Json.Parse(message.Text)["panelId"].Text, out Guid panel)) SheetChanged?.Invoke(this, panel);
                    return;
                }

                if (message.Id != ProgrammingLinkIds.Sheet && message.Id != ProgrammingLinkIds.ChangeReply && message.Id != ProgrammingLinkIds.Discovered && message.Id != ProgrammingLinkIds.KeyReply) return;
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
