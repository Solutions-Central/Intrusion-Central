using System;
using System.Collections.Generic;
using System.Threading;
using VideoOS.Platform;
using VideoOS.Platform.Messaging;
using XpIntrusion.Core.Access;
using XpIntrusion.Core.Model;

namespace XpIntrusion.Plugin.Server
{
    /// <summary>
    /// Event Server: tells Alarm Tools (Solutions Central's Alarm Manager plugin, part of Intrusion Central for XProtect) in every
    /// Smart Client what it cannot find out itself about Intrusion units:
    ///   - the cameras associated with each unit in the Management Client (<see cref="SourceCamerasText"/>), so a
    ///     selected Intrusion event shows them in the Alarm Manager's preview and gets them on the export list, in
    ///     evidence locks and incidents;
    ///   - the Panel and Area columns of the Alarm Manager's lists (<see cref="SourceColumnsText"/>).
    ///
    /// Plain text on XProtect's message bus, outside this plugin's own link (whose messages are packed): Alarm Tools'
    /// "AlarmTools.SourceCameras" and "AlarmTools.SourceColumns" messages, sent 20 s after start, whenever one changes
    /// (checked every minute), every 10 minutes, and when a Smart Client asks ("AlarmTools.SourceCamerasRequest" or
    /// "AlarmTools.SourceColumnsRequest"; each answered at most every 5 s). Holds ids, panel and area names only.
    /// </summary>
    internal sealed class AlarmToolsPublisher : IDisposable
    {
        public const string CamerasMessage = "AlarmTools.SourceCameras";
        public const string CamerasRequest = "AlarmTools.SourceCamerasRequest";
        public const string ColumnsMessage = "AlarmTools.SourceColumns";
        public const string ColumnsRequest = "AlarmTools.SourceColumnsRequest";

        private static readonly TimeSpan Resend = TimeSpan.FromMinutes(10);
        private static readonly TimeSpan AnswerGap = TimeSpan.FromSeconds(5);

        /// <summary>One message kept up to date: what it says now, and what was sent last and when.</summary>
        private sealed class Kept
        {
            public Kept(string id, Func<string> text)
            {
                Id = id;
                Text = text;
            }

            public string Id { get; }

            public Func<string> Text { get; }

            public string Sent = string.Empty;

            public DateTime SentAt = DateTime.MinValue;

            public bool Asked;
        }

        private readonly object _gate = new object();
        private readonly Timer _timer;
        private readonly Kept _cameras;
        private readonly Kept _columns;
        private MessageCommunication? _messages;
        private readonly List<object> _filters = new List<object>();
        private bool _disposed;

        public AlarmToolsPublisher(Func<IReadOnlyList<AccessIntegration>> integrations, Func<SiteSnapshot?> site, Guid publisher)
        {
            _cameras = new Kept(CamerasMessage, () => SourceCamerasText.Write(publisher, integrations()));
            _columns = new Kept(ColumnsMessage, () => SourceColumnsText.Write(publisher, site(), integrations()));
            _timer = new Timer(_ => Tick(), null, TimeSpan.FromSeconds(20), TimeSpan.FromMinutes(1));
        }

        public void Dispose()
        {
            lock (_gate)
            {
                _disposed = true;
                _timer.Dispose();
                Detach();
            }
        }

        private void Tick()
        {
            try
            {
                lock (_gate)
                {
                    if (_disposed || !Attach()) return;
                    foreach (Kept kept in new[] { _cameras, _columns })
                    {
                        string text = kept.Text();
                        if (text != kept.Sent || DateTime.UtcNow - kept.SentAt >= Resend) Send(kept, text);
                    }
                }
            }
            catch (Exception ex)
            {
                PluginLog.Error(nameof(AlarmToolsPublisher), ex);
            }
        }

        private object? OnCamerasRequest(VideoOS.Platform.Messaging.Message message, FQID destination, FQID sender) => Answer(_cameras);

        private object? OnColumnsRequest(VideoOS.Platform.Messaging.Message message, FQID destination, FQID sender) => Answer(_columns);

        private object? Answer(Kept kept)
        {
            try
            {
                lock (_gate)
                {
                    if (!kept.Asked) PluginLog.Info(nameof(AlarmToolsPublisher), "A Smart Client asked for " + kept.Id + ".");
                    kept.Asked = true;
                    if (_disposed || _messages == null || DateTime.UtcNow - kept.SentAt < AnswerGap) return null;
                    Send(kept, kept.Text());
                }
            }
            catch (Exception ex)
            {
                PluginLog.Error(nameof(AlarmToolsPublisher), ex);
            }

            return null;
        }

        private void Send(Kept kept, string text)
        {
            bool first = kept.SentAt == DateTime.MinValue;
            _messages!.TransmitMessage(new VideoOS.Platform.Messaging.Message(kept.Id, text), null, null, null);
            kept.Sent = text;
            kept.SentAt = DateTime.UtcNow;
            if (first) PluginLog.Info(nameof(AlarmToolsPublisher), "Sent " + kept.Id + " for " + Math.Max(0, text.Split('\n').Length - (kept == _columns ? 4 : 3)) + " Intrusion unit(s).");
        }

        /// <summary>The bus, and the request filters on it; true when ready. Follows XProtect if it replaces its connection.</summary>
        private bool Attach()
        {
            ServerId server = EnvironmentManager.Instance.MasterSite.ServerId;
            MessageCommunication? current = MessageCommunicationManager.Get(server);
            if (current == null)
            {
                MessageCommunicationManager.Start(server);
                current = MessageCommunicationManager.Get(server);
                if (current == null) return false;
            }

            if (ReferenceEquals(current, _messages)) return true;
            Detach();
            _filters.Add(current.RegisterCommunicationFilter(OnCamerasRequest, new CommunicationIdFilter(CamerasRequest)));
            _filters.Add(current.RegisterCommunicationFilter(OnColumnsRequest, new CommunicationIdFilter(ColumnsRequest)));
            _messages = current;
            return true;
        }

        private void Detach()
        {
            MessageCommunication? messages = _messages;
            _messages = null;
            if (messages != null)
            {
                foreach (object filter in _filters)
                {
                    try { messages.UnRegisterCommunicationFilter(filter); }
                    catch { /* XProtect may already have closed that connection. */ }
                }
            }

            _filters.Clear();
        }
    }
}
