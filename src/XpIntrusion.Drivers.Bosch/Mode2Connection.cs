using System;
using System.IO;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;

namespace XpIntrusion.Drivers.Bosch
{
    public sealed class Mode2ConnectionOptions
    {
        public int Port { get; set; } = 7700;

        public TimeSpan ConnectTimeout { get; set; } = TimeSpan.FromSeconds(8);

        /// <summary>
        /// How long to wait for encryption to be set up. Generous on purpose: measured against a real
        /// B9512G, the panel takes about ten seconds to complete it.
        /// </summary>
        public TimeSpan HandshakeTimeout { get; set; } = TimeSpan.FromSeconds(45);

        public TimeSpan ResponseTimeout { get; set; } = TimeSpan.FromSeconds(8);

        /// <summary>
        /// The panel presents a self-signed certificate, so it cannot be checked against a certificate
        /// authority. When this is set, the connection is refused unless the panel's certificate has
        /// exactly this SHA-256 fingerprint. Leave empty to accept any certificate and read the
        /// fingerprint afterwards from <see cref="Mode2Connection.CertificateSha256"/>.
        /// </summary>
        public string? PinnedCertificateSha256 { get; set; }
    }

    /// <summary>
    /// The encrypted connection to one panel. Commands go one at a time, each answered before the next.
    /// A reader runs in the background the whole time, because the panel may also send a message by
    /// itself at any moment, even between a command and its reply.
    /// </summary>
    public sealed class Mode2Connection : IMode2Transport, IMode2LongTransport, IMode2StatusSource
    {
        private readonly Stream _stream;
        private readonly IDisposable? _socket;
        private readonly TimeSpan _responseTimeout;
        private readonly SemaphoreSlim _gate = new SemaphoreSlim(1, 1);
        private readonly object _sync = new object();
        private TaskCompletionSource<Mode2Response>? _waiting;
        private Exception? _failure;
        private bool _disposed;

        internal Mode2Connection(Stream stream, IDisposable? socket, string certificateSha256, SslProtocols protocol, TimeSpan responseTimeout)
        {
            _stream = stream;
            _socket = socket;
            CertificateSha256 = certificateSha256;
            Protocol = protocol;
            _responseTimeout = responseTimeout;
        }

        /// <summary>A message the panel sent by itself. Raised on the reader's thread, so handlers must be quick.</summary>
        public event EventHandler<byte[]>? StatusReceived;

        /// <summary>The connection ended without being closed from this side.</summary>
        public event EventHandler? Closed;

        /// <summary>The fingerprint of the certificate the panel presented.</summary>
        public string CertificateSha256 { get; }

        public SslProtocols Protocol { get; }

        public static async Task<Mode2Connection> ConnectAsync(string host, Mode2ConnectionOptions options, CancellationToken cancellationToken)
        {
            if (string.IsNullOrWhiteSpace(host)) throw new ArgumentException("A panel address is required.", nameof(host));
            if (options is null) throw new ArgumentNullException(nameof(options));

            var tcp = new TcpClient { NoDelay = true };
            SslStream? ssl = null;
            try
            {
                await WithTimeout(tcp.ConnectAsync(host, options.Port), options.ConnectTimeout, cancellationToken,
                    "The panel at " + host + ":" + options.Port + " did not answer.").ConfigureAwait(false);

                tcp.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.KeepAlive, true);

                string seen = string.Empty;
                ssl = new SslStream(tcp.GetStream(), false, (sender, certificate, chain, errors) =>
                {
                    if (certificate is null) return false;
                    using (var sha = SHA256.Create())
                    {
                        seen = BitConverter.ToString(sha.ComputeHash(certificate.GetRawCertData())).Replace("-", string.Empty);
                    }

                    return string.IsNullOrEmpty(options.PinnedCertificateSha256)
                        || string.Equals(seen, options.PinnedCertificateSha256, StringComparison.OrdinalIgnoreCase);
                });

                try
                {
                    await WithTimeout(ssl.AuthenticateAsClientAsync(host, null, SslProtocols.Tls12, false), options.HandshakeTimeout, cancellationToken,
                        "The panel did not finish setting up encryption within " + (int)options.HandshakeTimeout.TotalSeconds + " seconds.").ConfigureAwait(false);
                }
                catch (AuthenticationException ex)
                {
                    throw new Mode2Exception(
                        string.IsNullOrEmpty(options.PinnedCertificateSha256)
                            ? "The encrypted handshake with the panel failed. Panel firmware older than 3.04 only supports TLS 1.0, which this plugin does not use."
                            : "The panel's certificate is not the one that was saved for it.", ex);
                }

                var connection = new Mode2Connection(ssl, tcp, seen, ssl.SslProtocol, options.ResponseTimeout);
                connection.StartReading();
                return connection;
            }
            catch
            {
                ssl?.Dispose();
                tcp.Dispose();
                throw;
            }
        }

        /// <summary>Starts the background reader. Called once, as soon as the connection is ready.</summary>
        internal void StartReading()
        {
            _ = Task.Run(ReadLoopAsync);
        }

        public Task<Mode2Response> SendAsync(byte command, byte[] data, CancellationToken cancellationToken) =>
            SendFrameAsync(Mode2Frame.Encode(command, data), cancellationToken);

        public Task<Mode2Response> SendLongAsync(byte command, byte[] data, CancellationToken cancellationToken) =>
            SendFrameAsync(Mode2Frame.EncodeLong(command, data), cancellationToken);

        private async Task<Mode2Response> SendFrameAsync(byte[] frame, CancellationToken cancellationToken)
        {
            lock (_sync)
            {
                // Say why the connection ended, which is more useful than "it is closed".
                if (_failure != null) throw new Mode2Exception(_failure.Message, _failure);
            }

            if (_disposed) throw new ObjectDisposedException(nameof(Mode2Connection));

            await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                var waiting = new TaskCompletionSource<Mode2Response>(TaskCreationOptions.RunContinuationsAsynchronously);
                lock (_sync)
                {
                    if (_failure != null) throw new Mode2Exception(_failure.Message, _failure);
                    _waiting = waiting;
                }

                await WithTimeout(_stream.WriteAsync(frame, 0, frame.Length), _responseTimeout, cancellationToken, "Sending to the panel timed out.").ConfigureAwait(false);
                return await WithTimeout(waiting.Task, _responseTimeout, cancellationToken, "The panel did not reply in time.").ConfigureAwait(false);
            }
            catch
            {
                // After a failed exchange the two sides may disagree about where a message starts.
                Dispose();
                throw;
            }
            finally
            {
                _gate.Release();
            }
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _stream.Dispose();
            _socket?.Dispose();
        }

        private async Task ReadLoopAsync()
        {
            try
            {
                while (true)
                {
                    byte kind = (await ReadExactAsync(1).ConfigureAwait(false))[0];
                    if (kind == Mode2Frame.CommandProtocol || kind == Mode2Frame.LongProtocol)
                    {
                        // A reply to the longer kind of command carries a two-byte length; otherwise it reads the same.
                        int length = kind == Mode2Frame.CommandProtocol
                            ? (await ReadExactAsync(1).ConfigureAwait(false))[0]
                            : Mode2Frame.ReadUInt16(await ReadExactAsync(2).ConfigureAwait(false), 0);
                        if (length > Mode2Frame.MaxLongLength)
                        {
                            throw new Mode2Exception("The panel sent a reply with a length this version does not understand (" + length + ").");
                        }

                        byte[] packet = await ReadExactAsync(length).ConfigureAwait(false);

                        TaskCompletionSource<Mode2Response>? waiting;
                        lock (_sync)
                        {
                            waiting = _waiting;
                            _waiting = null;
                        }

                        if (waiting is null) throw new Mode2Exception("The panel sent a reply that no command was waiting for.");

                        try
                        {
                            waiting.TrySetResult(Mode2Frame.Decode(packet));
                        }
                        catch (Mode2Exception ex)
                        {
                            waiting.TrySetException(ex);
                            throw;
                        }
                        finally
                        {
                            // The reply was copied out. A few replies carry things that must not linger
                            // (a user's passcode), so the buffer it arrived in is never left holding it.
                            Array.Clear(packet, 0, packet.Length);
                        }
                    }
                    else if (kind == Mode2Frame.StatusProtocol)
                    {
                        int length = Mode2Frame.ReadUInt16(await ReadExactAsync(2).ConfigureAwait(false), 0);
                        if (length > Mode2Frame.MaxStatusLength)
                        {
                            throw new Mode2Exception("The panel sent a status message with a length this version does not understand (" + length + ").");
                        }

                        byte[] items = await ReadExactAsync(length).ConfigureAwait(false);
                        StatusReceived?.Invoke(this, items);
                    }
                    else
                    {
                        throw new Mode2Exception("The panel sent an unexpected kind of message (0x" + kind.ToString("X2") + ").");
                    }
                }
            }
            catch (Exception ex)
            {
                // Nothing more can be read: the stream ended, was closed, or no longer makes sense.
                Fail(ex is Mode2Exception ? ex : new Mode2Exception("The connection to the panel was lost.", ex));
            }
        }

        private void Fail(Exception reason)
        {
            TaskCompletionSource<Mode2Response>? waiting;
            lock (_sync)
            {
                if (_failure != null) return;
                _failure = reason;
                waiting = _waiting;
                _waiting = null;
            }

            waiting?.TrySetException(reason);

            bool closedHere = _disposed;
            Dispose();
            if (!closedHere) Closed?.Invoke(this, EventArgs.Empty);
        }

        private async Task<byte[]> ReadExactAsync(int count)
        {
            var buffer = new byte[count];
            int read = 0;
            while (read < count)
            {
                int n = await _stream.ReadAsync(buffer, read, count - read).ConfigureAwait(false);
                if (n == 0) throw new Mode2Exception("The panel closed the connection.");
                read += n;
            }

            return buffer;
        }

        private static async Task WithTimeout(Task task, TimeSpan timeout, CancellationToken cancellationToken, string message)
        {
            using (var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
            {
                Task finished = await Task.WhenAny(task, Task.Delay(timeout, linked.Token)).ConfigureAwait(false);
                if (finished != task)
                {
                    // Let the abandoned operation fail quietly when the socket is closed under it.
                    _ = task.ContinueWith(t => _ = t.Exception, TaskContinuationOptions.OnlyOnFaulted);
                    cancellationToken.ThrowIfCancellationRequested();
                    throw new Mode2Exception(message);
                }

                linked.Cancel();
                await task.ConfigureAwait(false);
            }
        }

        private static async Task<T> WithTimeout<T>(Task<T> task, TimeSpan timeout, CancellationToken cancellationToken, string message)
        {
            await WithTimeout((Task)task, timeout, cancellationToken, message).ConfigureAwait(false);
            return await task.ConfigureAwait(false);
        }
    }
}
