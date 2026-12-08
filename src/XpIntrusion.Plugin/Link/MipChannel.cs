using System;
using System.Collections.Generic;
using VideoOS.Platform;
using VideoOS.Platform.Messaging;
using XpIntrusion.Core.Link;

namespace XpIntrusion.Plugin.Link
{
    /// <summary>
    /// XProtect's message bus, as the link logic uses it. The same class serves the Event Server and the
    /// clients; each side says which messages it listens for. Text is compressed on the way out.
    ///
    /// XProtect keeps one connection per program and closes it when the program signs out. A Management
    /// Client signs out and in again without restarting when it reloads (saving a renamed item does it),
    /// and the connection it then makes is a new object. <see cref="Restore"/> follows it.
    /// </summary>
    internal sealed class MipChannel : IRestorableChannel, IDisposable
    {
        private readonly string[] _listenFor;
        private readonly List<object> _filters = new List<object>();
        private readonly object _gate = new object();
        private MessageCommunication? _messages;
        private bool _wanted;

        public MipChannel(params string[] listenFor)
        {
            _listenFor = listenFor;
        }

        public event EventHandler<LinkMessage>? Received;

        /// <summary>Connects to the bus. Throws when XProtect cannot provide it; <see cref="Restore"/> then keeps trying.</summary>
        public void Start()
        {
            lock (_gate)
            {
                _wanted = true;
                if (_messages != null) return;
                ServerId serverId = EnvironmentManager.Instance.MasterSite.ServerId;
                MessageCommunicationManager.Start(serverId);
                Attach(MessageCommunicationManager.Get(serverId) ?? throw new InvalidOperationException("The XProtect message bus is not available."));
            }
        }

        public bool Restore()
        {
            lock (_gate)
            {
                if (!_wanted) return false;

                ServerId serverId = EnvironmentManager.Instance.MasterSite.ServerId;
                MessageCommunication? current = MessageCommunicationManager.Get(serverId);
                if (current != null && ReferenceEquals(current, _messages)) return false;

                if (current == null)
                {
                    // Signed out, or about to be: there is nothing to attach to until XProtect is signed in again.
                    if (!EnvironmentManager.Instance.ApplicationLoggedOn) return false;
                    MessageCommunicationManager.Start(serverId);
                    current = MessageCommunicationManager.Get(serverId);
                    if (current == null) return false;
                }

                bool hadOne = _messages != null;
                Detach();
                Attach(current);
                PluginLog.Info(nameof(MipChannel), hadOne
                    ? "XProtect replaced its connection to the Event Server. Listening on the new one."
                    : "Connected to XProtect's message bus.");
                return true;
            }
        }

        public void Send(string id, string text, object? to = null)
        {
            MessageCommunication messages = _messages ?? throw new InvalidOperationException("The XProtect message bus is not available.");
            try
            {
                messages.TransmitMessage(new Message(id, Wire.Pack(text)), to as FQID, null, null);
            }
            catch (Exception ex) when (IsRefusal(ex))
            {
                throw new LinkRefusedException("XProtect's Event Server refused the message.", ex);
            }
        }

        /// <summary>
        /// A fault is an answer: the Event Server was reached and said no. XProtect reports it as
        /// "Unable to Transmit" with the fault inside. The fault's type is matched by name, so the
        /// plugin does not have to be built against the library it comes from.
        /// </summary>
        private static bool IsRefusal(Exception? ex)
        {
            for (; ex != null; ex = ex.InnerException)
            {
                for (Type? type = ex.GetType(); type != null; type = type.BaseType)
                {
                    if (type.FullName == "System.ServiceModel.FaultException") return true;
                }
            }

            return false;
        }

        public void Dispose()
        {
            lock (_gate)
            {
                _wanted = false;
                Detach();
            }
        }

        /// <summary>Call while holding the lock.</summary>
        private void Attach(MessageCommunication messages)
        {
            foreach (string id in _listenFor) _filters.Add(messages.RegisterCommunicationFilter(OnMessage, new CommunicationIdFilter(id)));
            _messages = messages;
        }

        /// <summary>Call while holding the lock.</summary>
        private void Detach()
        {
            MessageCommunication? messages = _messages;
            _messages = null;
            if (messages != null)
            {
                foreach (object filter in _filters)
                {
                    try
                    {
                        messages.UnRegisterCommunicationFilter(filter);
                    }
                    catch (Exception)
                    {
                        // Expected when XProtect has already closed that connection.
                    }
                }
            }

            _filters.Clear();
        }

        private object? OnMessage(Message message, FQID destination, FQID sender)
        {
            try
            {
                // Answers go back to the endpoint the message came from, which is not always the sender's own id.
                FQID? from = message.ExternalMessageSourceEndPoint ?? sender;
                Received?.Invoke(this, new LinkMessage(message.MessageId, Wire.Unpack(message.Data), from));
            }
            catch (Exception ex)
            {
                PluginLog.Error(nameof(MipChannel) + "." + message.MessageId, ex);
            }

            return null;
        }
    }
}
