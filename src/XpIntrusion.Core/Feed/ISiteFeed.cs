using System;
using XpIntrusion.Core.Model;

namespace XpIntrusion.Core.Feed
{
    /// <summary>
    /// Where the screens get panel state from. The screens only know this interface, so the demo feed
    /// can be swapped for the Event Server link without touching them.
    /// </summary>
    public interface ISiteFeed : IDisposable
    {
        /// <summary>The latest snapshot. Never null; <see cref="SiteSnapshot.Empty"/> until the first one arrives.</summary>
        SiteSnapshot Current { get; }

        /// <summary>Raised with each new snapshot. May be raised on any thread.</summary>
        event EventHandler<SiteSnapshot>? Changed;

        void Start();
    }
}
