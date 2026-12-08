using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace XpIntrusion.Core.Programming
{
    /// <summary>A panel found on the network by asking each address what it is (no passcode, nothing changed).</summary>
    /// <param name="AutomationReady">The panel answers on its automation port, so it can be added with its passcode.</param>
    /// <param name="KnownPanelId">The panel XProtect already has at this address, if any.</param>
    public sealed record DiscoveredPanel(string Address, int Port, string Model, string Firmware, bool AutomationReady, Guid? KnownPanelId);

    /// <summary>
    /// What the Workspace's programming pages need from the Event Server. The Smart Client implements it over
    /// its link to the Event Server; the preview implements it with made-up data.
    /// </summary>
    public interface IProgrammingService
    {
        /// <summary>The signed-in user's role may change programming (the Configure permission).</summary>
        bool MayConfigure { get; }

        /// <summary>The panel's programming as last read, or null when the Event Server has not read it yet.</summary>
        Task<ProgrammingSheet?> GetSheetAsync(Guid panelId, CancellationToken cancellationToken);

        /// <summary>Sends the edits; the reply says, edit by edit, what the panel took (read back) and what it refused.</summary>
        Task<ProgrammingChangeReply> SendAsync(ProgrammingChangeRequest request, CancellationToken cancellationToken);

        /// <summary>Asks every address from <paramref name="fromAddress"/> to <paramref name="toAddress"/> (IPv4, same /24) what it is.</summary>
        Task<IReadOnlyList<DiscoveredPanel>> DiscoverAsync(string fromAddress, string toAddress, int port, CancellationToken cancellationToken);

        /// <summary>A panel's programming was read again (after a change here or at the panel).</summary>
        event EventHandler<Guid>? SheetChanged;
    }
}
