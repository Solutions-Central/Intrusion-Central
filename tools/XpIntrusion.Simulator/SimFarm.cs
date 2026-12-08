using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Threading.Channels;
using XpIntrusion.Drivers.Bosch;

namespace XpIntrusion.Simulator;

/// <summary>How the farm is set up: how many panels, where they listen, and what each one has.</summary>
public sealed class SimFarmOptions
{
    public int Panels { get; set; } = 1;

    /// <summary>The first panel listens here, the next one on the port after, and so on. Zero: any free port each (for tests).</summary>
    public int BasePort { get; set; } = 17700;

    public IPAddress Bind { get; set; } = IPAddress.Loopback;

    public SimLayout Layout { get; set; } = new SimLayout();

    /// <summary>
    /// Added before each reply, to stand in for a real panel's own time to answer. Zero answers at once.
    /// Real panels take tens of milliseconds a command; reads of hundreds of questions feel that.
    /// </summary>
    public TimeSpan ReplyDelay { get; set; }

    /// <summary>
    /// Added before the encrypted handshake completes. A real B9512G takes about ten seconds, which is what
    /// makes many panels reconnecting at once slow; set it to see that here.
    /// </summary>
    public TimeSpan HandshakeDelay { get; set; }
}

/// <summary>Counters for the whole farm, safe to read while it runs.</summary>
public sealed class SimStats
{
    private long _connections, _signedIn, _handshakes, _handshakeFailures, _commands, _naks, _pushes, _bytesOut, _rejectedSignIns;

    public long OpenConnections => Interlocked.Read(ref _connections);

    public long SignedIn => Interlocked.Read(ref _signedIn);

    public long Handshakes => Interlocked.Read(ref _handshakes);

    public long HandshakeFailures => Interlocked.Read(ref _handshakeFailures);

    public long Commands => Interlocked.Read(ref _commands);

    public long Naks => Interlocked.Read(ref _naks);

    /// <summary>Change messages sent to subscribed connections.</summary>
    public long Pushes => Interlocked.Read(ref _pushes);

    public long BytesOut => Interlocked.Read(ref _bytesOut);

    /// <summary>Sign-ins turned away: wrong passcode, or every automation connection already in use.</summary>
    public long RejectedSignIns => Interlocked.Read(ref _rejectedSignIns);

    internal void Opened() => Interlocked.Increment(ref _connections);

    internal void Closed() => Interlocked.Decrement(ref _connections);

    internal void SignIn(bool ok)
    {
        if (ok) Interlocked.Increment(ref _signedIn);
        else Interlocked.Increment(ref _rejectedSignIns);
    }

    internal void SignOut() => Interlocked.Decrement(ref _signedIn);

    internal void Handshake(bool ok)
    {
        if (ok) Interlocked.Increment(ref _handshakes);
        else Interlocked.Increment(ref _handshakeFailures);
    }

    internal void Command(bool nak)
    {
        Interlocked.Increment(ref _commands);
        if (nak) Interlocked.Increment(ref _naks);
    }

    internal void Push() => Interlocked.Increment(ref _pushes);

    internal void Sent(int bytes) => Interlocked.Add(ref _bytesOut, bytes);
}

/// <summary>
/// Simulated panels, each listening on its own port for the encrypted Mode 2 connection. All of them present
/// the same self-signed certificate, made when the farm starts.
/// </summary>
public sealed class SimFarm : IDisposable
{
    private readonly List<TcpListener> _listeners = new();
    private readonly CancellationTokenSource _stop = new();
    private readonly List<SimSession> _sessions = new();
    private readonly object _gate = new();
    private readonly X509Certificate2 _certificate;

    private SimFarm(SimFarmOptions options)
    {
        Options = options;
        _certificate = MakeCertificate();
        CertificateSha256 = Convert.ToHexString(SHA256.HashData(_certificate.RawData));
        Panels = Enumerable.Range(1, options.Panels).Select(i => new SimPanel(i, options.Layout)).ToList();
    }

    public SimFarmOptions Options { get; }

    public IReadOnlyList<SimPanel> Panels { get; }

    /// <summary>The port each panel listens on, in panel order.</summary>
    public IReadOnlyList<int> Ports { get; private set; } = Array.Empty<int>();

    public SimStats Stats { get; } = new SimStats();

    /// <summary>The certificate's fingerprint, as our driver reads it (for pinning in a test).</summary>
    public string CertificateSha256 { get; }

    public static SimFarm Start(SimFarmOptions options)
    {
        if (options is null) throw new ArgumentNullException(nameof(options));
        if (options.Panels < 1) throw new ArgumentOutOfRangeException(nameof(options), "At least one panel is needed.");
        var farm = new SimFarm(options);
        try
        {
            var ports = new List<int>();
            for (int i = 0; i < options.Panels; i++)
            {
                var listener = new TcpListener(options.Bind, options.BasePort == 0 ? 0 : options.BasePort + i);
                listener.Start(512);
                farm._listeners.Add(listener);
                ports.Add(((IPEndPoint)listener.LocalEndpoint).Port);
                SimPanel panel = farm.Panels[i];
                _ = Task.Run(() => farm.AcceptAsync(listener, panel));
            }

            farm.Ports = ports;
            return farm;
        }
        catch
        {
            farm.Dispose();
            throw;
        }
    }

    public SimPanel Panel(int number) => Panels[number - 1];

    public void Dispose()
    {
        _stop.Cancel();
        foreach (TcpListener listener in _listeners)
        {
            try
            {
                listener.Stop();
            }
            catch (SocketException)
            {
            }
        }

        List<SimSession> sessions;
        lock (_gate) sessions = _sessions.ToList();
        foreach (SimSession session in sessions) session.Dispose();
        _certificate.Dispose();
    }

    /// <summary>Hangs up every connection to one panel, as a network drop or a panel restart would.</summary>
    public int Drop(SimPanel panel)
    {
        List<SimSession> sessions;
        lock (_gate) sessions = _sessions.Where(s => s.Panel == panel).ToList();
        foreach (SimSession session in sessions) session.Dispose();
        return sessions.Count;
    }

    private async Task AcceptAsync(TcpListener listener, SimPanel panel)
    {
        while (!_stop.IsCancellationRequested)
        {
            TcpClient tcp;
            try
            {
                tcp = await listener.AcceptTcpClientAsync(_stop.Token).ConfigureAwait(false);
            }
            catch (Exception) when (_stop.IsCancellationRequested)
            {
                return;
            }
            catch (SocketException)
            {
                continue;
            }

            tcp.NoDelay = true;
            var session = new SimSession(this, panel, tcp);
            lock (_gate) _sessions.Add(session);
            _ = Task.Run(async () =>
            {
                try
                {
                    await session.RunAsync(_certificate, _stop.Token).ConfigureAwait(false);
                }
                finally
                {
                    session.Dispose();
                    lock (_gate) _sessions.Remove(session);
                }
            });
        }
    }

    private static X509Certificate2 MakeCertificate()
    {
        using RSA rsa = RSA.Create(2048);
        var request = new CertificateRequest("CN=Simulated Bosch Panel", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyEncipherment, false));
        using X509Certificate2 made = request.CreateSelfSigned(DateTimeOffset.Now.AddDays(-1), DateTimeOffset.Now.AddYears(5));

        // Windows only lets a server use a key that came in through a key store, so the new one goes out and back in.
        return X509CertificateLoader.LoadPkcs12(made.Export(X509ContentType.Pkcs12), null);
    }
}

/// <summary>One encrypted connection to one simulated panel: reads commands, answers them, and sends the panel's change messages once asked to.</summary>
internal sealed class SimSession : IDisposable
{
    private readonly SimFarm _farm;
    private readonly TcpClient _tcp;
    private readonly Channel<byte[]> _out = Channel.CreateUnbounded<byte[]>(new UnboundedChannelOptions { SingleReader = true });
    private readonly List<Action> _afterReply = new();
    private SslStream? _ssl;
    private bool _subscribed;
    private int _disposed;

    public SimSession(SimFarm farm, SimPanel panel, TcpClient tcp)
    {
        _farm = farm;
        Panel = panel;
        _tcp = tcp;
    }

    public SimPanel Panel { get; }

    public bool SignedIn { get; private set; }

    /// <summary>Asked for the extended point entries in change messages.</summary>
    public bool Extended { get; private set; }

    public async Task RunAsync(X509Certificate2 certificate, CancellationToken stop)
    {
        _farm.Stats.Opened();
        try
        {
            _ssl = new SslStream(_tcp.GetStream(), false);
            try
            {
                if (_farm.Options.HandshakeDelay > TimeSpan.Zero) await Task.Delay(_farm.Options.HandshakeDelay, stop).ConfigureAwait(false);
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stop);
                timeout.CancelAfter(TimeSpan.FromSeconds(30));
                await _ssl.AuthenticateAsServerAsync(new SslServerAuthenticationOptions
                {
                    ServerCertificate = certificate,
                    EnabledSslProtocols = SslProtocols.Tls12,
                    ClientCertificateRequired = false,
                }, timeout.Token).ConfigureAwait(false);
                _farm.Stats.Handshake(true);
            }
            catch (Exception)
            {
                _farm.Stats.Handshake(false);
                return;
            }

            Task writer = WriteLoopAsync(stop);
            try
            {
                await ReadLoopAsync(stop).ConfigureAwait(false);
            }
            finally
            {
                _out.Writer.TryComplete();
                await writer.ConfigureAwait(false);
            }
        }
        catch (Exception)
        {
            // The client went away or sent something that makes no sense; either way this connection is over.
        }
        finally
        {
            _farm.Stats.Closed();
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        if (_subscribed) Panel.Pushed -= OnPushed;
        SignOut();
        _out.Writer.TryComplete();
        _ssl?.Dispose();
        _tcp.Dispose();
    }

    internal byte SignIn(string passcode)
    {
        if (SignedIn) return 0x01;
        byte answer = Panel.SignIn(passcode);
        SignedIn = answer == 0x01;
        _farm.Stats.SignIn(SignedIn);
        return answer;
    }

    internal void SignOut()
    {
        if (!SignedIn) return;
        SignedIn = false;
        Panel.SignedOut();
        _farm.Stats.SignOut();
    }

    internal void Subscribe(bool extended)
    {
        Extended = extended;
        if (_subscribed) return;
        _subscribed = true;
        Panel.Pushed += OnPushed;
    }

    /// <summary>Something to do once the reply now being built has been queued: so a change message never goes before the reply that caused it.</summary>
    internal void AfterReply(Action action) => _afterReply.Add(action);

    internal void Send(IReadOnlyList<byte[]> items)
    {
        // Items go together into messages no longer than a panel sends.
        var message = new List<byte>();
        foreach (byte[] item in items)
        {
            if (message.Count > 0 && message.Count + item.Length > Mode2Frame.MaxStatusLength)
            {
                Queue(message);
                message = new List<byte>();
            }

            message.AddRange(item);
        }

        if (message.Count > 0) Queue(message);
    }

    private void Queue(List<byte> message)
    {
        var frame = new byte[message.Count + 3];
        frame[0] = Mode2Frame.StatusProtocol;
        frame[1] = (byte)(message.Count >> 8);
        frame[2] = (byte)message.Count;
        message.CopyTo(frame, 3);
        if (_out.Writer.TryWrite(frame)) _farm.Stats.Push();
    }

    private void OnPushed(IReadOnlyList<byte[]> items)
    {
        if (!Extended)
        {
            // Without the extended entries asked for, a point's change goes as the plain kind: number and circuit.
            items = items.Select(i => i[0] == Mode2StatusType.PointExtended ? Plain(i) : i).ToList();
        }

        Send(items);
    }

    private static byte[] Plain(byte[] item)
    {
        int count = item[1];
        var plain = new byte[2 + count * 3];
        plain[0] = Mode2StatusType.Point;
        plain[1] = (byte)count;
        for (int n = 0; n < count; n++) Buffer.BlockCopy(item, 2 + n * 10, plain, 2 + n * 3, 3);
        return plain;
    }

    private async Task ReadLoopAsync(CancellationToken stop)
    {
        while (!stop.IsCancellationRequested)
        {
            byte[]? head = await ReadExactAsync(1, stop).ConfigureAwait(false);
            if (head == null) return;

            bool longer;
            int length;
            if (head[0] == Mode2Frame.CommandProtocol)
            {
                longer = false;
                byte[]? l = await ReadExactAsync(1, stop).ConfigureAwait(false);
                if (l == null) return;
                length = l[0];
            }
            else if (head[0] == Mode2Frame.LongProtocol)
            {
                longer = true;
                byte[]? l = await ReadExactAsync(2, stop).ConfigureAwait(false);
                if (l == null) return;
                length = (l[0] << 8) | l[1];
            }
            else
            {
                // Not a command: a panel would drop such a connection.
                return;
            }

            if (length < 1 || length > Mode2Frame.MaxLongLength) return;
            byte[]? packet = await ReadExactAsync(length, stop).ConfigureAwait(false);
            if (packet == null) return;

            byte command = packet[0];
            byte[] data = packet.AsSpan(1).ToArray();
            if (_farm.Options.ReplyDelay > TimeSpan.Zero) await Task.Delay(_farm.Options.ReplyDelay, stop).ConfigureAwait(false);

            _afterReply.Clear();
            byte[] reply = Panel.Handle(this, command, data);
            Array.Clear(packet);
            _farm.Stats.Command(reply[0] == 0xFD);

            byte[] frame;
            if (longer)
            {
                frame = new byte[reply.Length + 3];
                frame[0] = Mode2Frame.LongProtocol;
                frame[1] = (byte)(reply.Length >> 8);
                frame[2] = (byte)reply.Length;
                Buffer.BlockCopy(reply, 0, frame, 3, reply.Length);
            }
            else
            {
                if (reply.Length > 255) throw new InvalidOperationException("Reply to 0x" + command.ToString("X2") + " is too long for its kind (" + reply.Length + " bytes).");
                frame = new byte[reply.Length + 2];
                frame[0] = Mode2Frame.CommandProtocol;
                frame[1] = (byte)reply.Length;
                Buffer.BlockCopy(reply, 0, frame, 2, reply.Length);
            }

            _out.Writer.TryWrite(frame);
            foreach (Action action in _afterReply.ToList()) action();
            _afterReply.Clear();

            // Signed out: the panel ends the connection.
            if (command == 0x05) return;
        }
    }

    private async Task WriteLoopAsync(CancellationToken stop)
    {
        try
        {
            await foreach (byte[] frame in _out.Reader.ReadAllAsync(stop).ConfigureAwait(false))
            {
                await _ssl!.WriteAsync(frame, stop).ConfigureAwait(false);
                _farm.Stats.Sent(frame.Length);
            }
        }
        catch (Exception)
        {
            // The connection ended.
        }
    }

    private async Task<byte[]?> ReadExactAsync(int count, CancellationToken stop)
    {
        var buffer = new byte[count];
        int read = 0;
        while (read < count)
        {
            int n = await _ssl!.ReadAsync(buffer.AsMemory(read, count - read), stop).ConfigureAwait(false);
            if (n == 0) return null;
            read += n;
        }

        return buffer;
    }
}
