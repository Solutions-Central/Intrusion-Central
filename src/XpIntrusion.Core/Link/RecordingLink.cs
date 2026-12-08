using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using XpIntrusion.Core.Recording;
using XpIntrusion.Core.Text;

namespace XpIntrusion.Core.Link
{
    /// <summary>
    /// The Management Client's Recording Rules tab asking the Event Server where rules can come from: the rule
    /// group of every Intrusion Access Control system and of each unit. Only the Event Server can tell which of
    /// XProtect's Access Control systems and units are this plugin's. Asking also has the Event Server read the
    /// rules again, so a save is reflected in what the plugin records for itself at once.
    /// </summary>
    public static class RecordingLinkIds
    {
        public const string Request = "XpIntrusion.RecordingSourcesRequest";
        public const string Sources = "XpIntrusion.RecordingSources";
    }

    public static class RecordingLinkJson
    {
        public static string WriteRequest(string requestId) => Json.Obj().Set("requestId", requestId).ToString();

        public static string ReadRequest(string text) => Json.Parse(text)["requestId"].Text ?? string.Empty;

        public static string WriteSources(string requestId, RecordingSources sources, string problem)
        {
            Json systems = Json.Arr();
            foreach (string system in sources.Systems) systems.Add(Json.Str(system));
            Json units = Json.Obj();
            foreach (KeyValuePair<string, string> unit in sources.Units) units.Set(unit.Key, unit.Value);
            return Json.Obj().Set("requestId", requestId).Set("problem", problem ?? string.Empty).Set("systems", systems).Set("units", units).ToString();
        }

        public static RecordingSources ReadSources(string text, out string requestId, out string problem)
        {
            Json j = Json.Parse(text);
            requestId = j["requestId"].Text ?? string.Empty;
            problem = j["problem"].Text ?? string.Empty;
            var systems = new List<string>();
            foreach (Json system in j["systems"].Items)
            {
                if (system.Text is string s && s.Length > 0) systems.Add(s);
            }

            var units = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (KeyValuePair<string, Json> unit in j["units"].Properties)
            {
                if (unit.Value.Text is string group && group.Length > 0) units[unit.Key] = group;
            }

            return new RecordingSources(systems, units);
        }
    }

    /// <summary>The Event Server's end: answers with the sources as last worked out, after reading them again.</summary>
    public sealed class RecordingLinkServer : IDisposable
    {
        private readonly IMessageChannel _channel;
        private readonly Func<(RecordingSources Sources, string Problem)> _sources;
        private readonly Action<string, Exception?> _log;

        /// <param name="sources">Reads the sources again and says them, with what stood in the way. Called on a worker thread.</param>
        public RecordingLinkServer(IMessageChannel channel, Func<(RecordingSources Sources, string Problem)> sources, Action<string, Exception?>? log = null)
        {
            _channel = channel ?? throw new ArgumentNullException(nameof(channel));
            _sources = sources ?? throw new ArgumentNullException(nameof(sources));
            _log = log ?? ((text, ex) => { });
            _channel.Received += OnReceived;
        }

        public void Dispose() => _channel.Received -= OnReceived;

        private void OnReceived(object? sender, LinkMessage message)
        {
            if (message.Id != RecordingLinkIds.Request) return;

            // Reading XProtect's REST API takes a moment: never on the thread that delivers messages.
            Task.Run(() =>
            {
                try
                {
                    string requestId = RecordingLinkJson.ReadRequest(message.Text);
                    (RecordingSources sources, string problem) = _sources();
                    _channel.Send(RecordingLinkIds.Sources, RecordingLinkJson.WriteSources(requestId, sources, problem), message.From);
                }
                catch (Exception ex)
                {
                    _log("A request for the recording rules' sources could not be answered.", ex);
                }
            });
        }
    }

    /// <summary>The Management Client's end: asks and waits for the answer.</summary>
    public sealed class RemoteRecordingSources : IDisposable
    {
        private readonly IMessageChannel _channel;
        private readonly ConcurrentDictionary<string, TaskCompletionSource<(RecordingSources, string)>> _pending =
            new ConcurrentDictionary<string, TaskCompletionSource<(RecordingSources, string)>>();

        public RemoteRecordingSources(IMessageChannel channel)
        {
            _channel = channel ?? throw new ArgumentNullException(nameof(channel));
            _channel.Received += OnReceived;
        }

        /// <summary>The sources, or none with the reason when the Event Server did not answer in time.</summary>
        public async Task<(RecordingSources Sources, string Problem)> AskAsync(TimeSpan timeout, CancellationToken cancellationToken)
        {
            string requestId = Guid.NewGuid().ToString("N");
            var waiter = new TaskCompletionSource<(RecordingSources, string)>(TaskCreationOptions.RunContinuationsAsynchronously);
            _pending[requestId] = waiter;
            try
            {
                try
                {
                    _channel.Send(RecordingLinkIds.Request, RecordingLinkJson.WriteRequest(requestId));
                }
                catch (Exception ex)
                {
                    return (RecordingSources.None, "The Event Server could not be asked. " + ex.Message);
                }

                Task finished = await Task.WhenAny(waiter.Task, Task.Delay(timeout, cancellationToken)).ConfigureAwait(false);
                if (finished == waiter.Task) return await waiter.Task.ConfigureAwait(false);
                return (RecordingSources.None, "The Event Server did not answer. Is this version of the Intrusion plugin installed on it?");
            }
            finally
            {
                _pending.TryRemove(requestId, out _);
            }
        }

        public void Dispose() => _channel.Received -= OnReceived;

        private void OnReceived(object? sender, LinkMessage message)
        {
            if (message.Id != RecordingLinkIds.Sources) return;
            try
            {
                RecordingSources sources = RecordingLinkJson.ReadSources(message.Text, out string requestId, out string problem);
                if (_pending.TryGetValue(requestId, out TaskCompletionSource<(RecordingSources, string)>? waiter)) waiter.TrySetResult((sources, problem));
            }
            catch (Exception)
            {
                // Text this version does not understand changes nothing.
            }
        }
    }
}
