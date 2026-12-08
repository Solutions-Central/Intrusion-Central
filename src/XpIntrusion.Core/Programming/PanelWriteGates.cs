using System;
using System.Collections.Concurrent;
using System.Threading;

namespace XpIntrusion.Core.Programming
{
    /// <summary>
    /// One gate per panel, shared by everything on the Event Server that reads or writes a panel's programming
    /// (the programming pages and the shared programming), so two never talk to the same panel at once.
    /// </summary>
    public sealed class PanelWriteGates
    {
        private readonly ConcurrentDictionary<Guid, SemaphoreSlim> _gates = new ConcurrentDictionary<Guid, SemaphoreSlim>();

        public SemaphoreSlim For(Guid panelId) => _gates.GetOrAdd(panelId, _ => new SemaphoreSlim(1, 1));
    }
}
