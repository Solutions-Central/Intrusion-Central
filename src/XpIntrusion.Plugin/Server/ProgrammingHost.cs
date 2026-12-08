using System;
using System.Globalization;
using System.IO;
using XpIntrusion.Core.Feed;
using XpIntrusion.Core.Link;
using XpIntrusion.Core.Programming;
using XpIntrusion.Drivers.Bosch;

namespace XpIntrusion.Plugin.Server
{
    /// <summary>
    /// Panel programming on the Event Server: the Workspace's programming tables are read from and written to
    /// the panels over the connections already open, for roles that allow Configure (as XProtect identifies
    /// the sender). Every edit is written down, with who made it, in %ProgramData%\XpIntrusion\logs\Programming.log
    /// (never a passcode). A new passcode for a panel user arrives encrypted for this server's key.
    /// </summary>
    internal static class ProgrammingHost
    {
        private static readonly object AuditGate = new object();
        private const long MaxAuditBytes = 4 * 1024 * 1024;

        public static string AuditFile => Path.Combine(DataFolder.Path, "logs", "Programming.log");

        public static ProgrammingLinkServer Start(IMessageChannel channel, PanelHub hub, SettingsLinkServer settings, SenderDirectory? senders, ServerKeyStore keys, Action<string, Exception?> log, PanelWriteGates? gates = null)
        {
            MipCommandAuthorizer? authorizer = senders == null ? null : new MipCommandAuthorizer(senders);
            if (authorizer == null) PluginLog.Info(nameof(ProgrammingHost), "Who changes panel programming cannot be checked here (the permission check did not start), so every change is carried out and logged.");

            var server = new ProgrammingLinkServer(
                channel,
                id => hub.ProgrammingOf(id) is IPanelProgramming panel ? new ProgrammingWithXProtect(panel, () => settings.Current) : null,
                authorizer == null ? (Func<LinkMessage, Core.Link.CommandVerdict>?)null : message => authorizer.MayConfigure(message),
                decrypt: keys.Decrypt,
                publicKey: () => keys.PublicKeyJson,
                xprotect: (panelId, edit, user) => System.Threading.Tasks.Task.FromResult(ProgrammingWithXProtect.Keep(edit, panelId, settings.Current, settings.Keep)),
                discovery: new BoschDiscovery((host, port) => Access.AccessPanels.At(host, port)),
                audit: Audit,
                log: log,
                gates: gates);
            server.Start();
            return server;
        }

        internal static void Audit(string line)
        {
            try
            {
                lock (AuditGate)
                {
                    string file = AuditFile;
                    Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                    var info = new FileInfo(file);
                    if (info.Exists && info.Length > MaxAuditBytes)
                    {
                        string earlier = file + ".1";
                        if (File.Exists(earlier)) File.Delete(earlier);
                        File.Move(file, earlier);
                    }

                    File.AppendAllText(file, DateTimeOffset.Now.ToString("yyyy-MM-dd HH:mm:ss zzz", CultureInfo.InvariantCulture) + "\t" + line + Environment.NewLine);
                }
            }
            catch (Exception ex)
            {
                PluginLog.Error(nameof(ProgrammingHost), ex);
            }
        }
    }
}
