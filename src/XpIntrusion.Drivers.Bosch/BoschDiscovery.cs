using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using XpIntrusion.Core.Link;
using XpIntrusion.Core.Programming;

namespace XpIntrusion.Drivers.Bosch
{
    /// <summary>
    /// Finds Bosch panels on a range of addresses by connecting to each and asking what it is (What Are
    /// You), the one question a panel answers before anyone signs in, then saying goodbye. No passcode is
    /// sent and nothing is changed. A few addresses are asked at once, each with a short time limit.
    /// </summary>
    public sealed class BoschDiscovery : IPanelDiscovery
    {
        public const int MostAddresses = 254;

        private readonly Func<string, int, Guid?> _known;
        private readonly int _parallel;
        private readonly TimeSpan _connectTimeout;
        private readonly TimeSpan _answerTimeout;

        /// <param name="known">The panel XProtect already has at an address and port, if any.</param>
        public BoschDiscovery(Func<string, int, Guid?>? known = null, int parallel = 16, TimeSpan? connectTimeout = null, TimeSpan? answerTimeout = null)
        {
            _known = known ?? ((a, p) => null);
            _parallel = Math.Max(1, parallel);
            _connectTimeout = connectTimeout ?? TimeSpan.FromSeconds(2);
            _answerTimeout = answerTimeout ?? TimeSpan.FromSeconds(12);
        }

        /// <exception cref="ArgumentException">The range is not IPv4 addresses on one /24, or not in order.</exception>
        public async Task<IReadOnlyList<DiscoveredPanel>> DiscoverAsync(string fromAddress, string toAddress, int port, CancellationToken cancellationToken)
        {
            IReadOnlyList<string> addresses = Range(fromAddress, toAddress);
            if (port < 1 || port > 65535) throw new ArgumentException("The port must be 1 to 65535.");

            var found = new ConcurrentBag<DiscoveredPanel>();
            using var slots = new SemaphoreSlim(_parallel, _parallel);
            var tasks = addresses.Select(async address =>
            {
                await slots.WaitAsync(cancellationToken).ConfigureAwait(false);
                try
                {
                    DiscoveredPanel? panel = await AskAsync(address, port, cancellationToken).ConfigureAwait(false);
                    if (panel != null) found.Add(panel);
                }
                finally
                {
                    slots.Release();
                }
            }).ToList();
            await Task.WhenAll(tasks).ConfigureAwait(false);

            return found.OrderBy(p => IPAddress.Parse(p.Address).GetAddressBytes()[3]).ToList();
        }

        private async Task<DiscoveredPanel?> AskAsync(string address, int port, CancellationToken ct)
        {
            try
            {
                var options = new Mode2ConnectionOptions { Port = port, ConnectTimeout = _connectTimeout, HandshakeTimeout = _answerTimeout, ResponseTimeout = _answerTimeout };
                using Mode2Connection connection = await Mode2Connection.ConnectAsync(address, options, ct).ConfigureAwait(false);
                var client = new Mode2Client(connection);
                PanelIdentity identity = await client.IdentifyAsync(ct).ConfigureAwait(false);
                await client.SignOutAsync(ct).ConfigureAwait(false);

                // Answering What Are You on its automation port is what lets it be added with its passcode.
                // Its firmware is only told after signing in, so it is not known here.
                return new DiscoveredPanel(address, port, identity.ModelName, string.Empty, true, _known(address, port));
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception)
            {
                // Nothing there, or not a panel: not listed.
                return null;
            }
        }

        /// <summary>Every address from one to the other, on one /24.</summary>
        public static IReadOnlyList<string> Range(string fromAddress, string toAddress)
        {
            if (!IPAddress.TryParse((fromAddress ?? string.Empty).Trim(), out IPAddress? from) || from.AddressFamily != System.Net.Sockets.AddressFamily.InterNetwork
                || !IPAddress.TryParse((toAddress ?? string.Empty).Trim(), out IPAddress? to) || to.AddressFamily != System.Net.Sockets.AddressFamily.InterNetwork)
            {
                throw new ArgumentException("Give the range as two IPv4 addresses, for example 192.168.1.1 to 192.168.1.254.");
            }

            byte[] a = from.GetAddressBytes(), b = to.GetAddressBytes();
            if (a[0] != b[0] || a[1] != b[1] || a[2] != b[2]) throw new ArgumentException("Both addresses must be on the same network (the same first three numbers).");
            if (a[3] > b[3]) throw new ArgumentException("The first address must come before the last.");
            if (a[3] == 0 || b[3] == 255) throw new ArgumentException("Leave out .0 and .255: they are not panel addresses.");

            return Enumerable.Range(a[3], b[3] - a[3] + 1).Select(n => a[0] + "." + a[1] + "." + a[2] + "." + n).ToList();
        }
    }
}
