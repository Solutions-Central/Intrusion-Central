using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using XpIntrusion.Core.Feed;
using XpIntrusion.Core.Link;
using XpIntrusion.Core.Programming;
using XpIntrusion.Core.Shared;

namespace XpIntrusion.Plugin.Server
{
    /// <summary>
    /// Shared programming on the Event Server: people, access profiles, panel groups, shared schedules and holiday
    /// calendars, kept in %ProgramData%\XpIntrusion and written to every panel they apply to (in the background,
    /// eight panels at a time, every write read back). Saving and answering differences need Configure; every
    /// change is written down in Programming.log with who caused it. People's passcodes are kept sealed for this
    /// server's key, and the file holding them is protected again by Windows for this machine.
    /// </summary>
    internal sealed class SharedProgrammingHost : IDisposable
    {
        private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("XpIntrusion.SharedPasscodes.v1");

        private readonly SharedEngine _engine;
        private readonly SharedLinkServer _server;

        private SharedProgrammingHost(SharedEngine engine, SharedLinkServer server)
        {
            _engine = engine;
            _server = server;
        }

        public static SharedProgrammingHost Start(IMessageChannel channel, PanelHub hub, SenderDirectory? senders, ServerKeyStore keys, PanelWriteGates gates, Action<string, Exception?> log)
        {
            var store = new SharedStore(DataFolder.Path,
                plain => ProtectedData.Protect(plain, Entropy, DataProtectionScope.LocalMachine),
                stored => ProtectedData.Unprotect(stored, Entropy, DataProtectionScope.LocalMachine));

            IReadOnlyList<IPanelProgramming> Panels() =>
                hub.Current.Panels.Select(p => hub.ProgrammingOf(p.Id)).Where(p => p != null).Select(p => p!).ToList();

            var engine = new SharedEngine(store, Panels, keys.Decrypt, gates, ProgrammingHost.Audit, log);
            MipCommandAuthorizer? authorizer = senders == null ? null : new MipCommandAuthorizer(senders);
            var server = new SharedLinkServer(channel, engine, authorizer == null ? (Func<LinkMessage, CommandVerdict>?)null : message => authorizer.MayConfigure(message), log);
            server.Start();

            // Every half minute: panels that came back, were read again, or are due to be read again are brought in step.
            engine.Start(TimeSpan.FromSeconds(30));
            return new SharedProgrammingHost(engine, server);
        }

        public void Dispose()
        {
            _server.Dispose();
            _engine.Dispose();
        }
    }
}
