using System;
using System.Collections.Generic;
using System.Linq;

namespace XpIntrusion.Core.Model
{
    /// <summary>
    /// Keeps the list of a panel's keypads and modules up to date between readings. A panel lists only
    /// the devices that answer, so one that was there and is missing from a later reading has stopped
    /// answering: it stays on the list as Not Answering rather than quietly disappearing.
    /// </summary>
    public static class DeviceStatus
    {
        /// <summary>
        /// The devices as they now stand.
        /// </summary>
        /// <param name="before">The list as it stood, or null when the devices have not been read yet.</param>
        /// <param name="read">
        /// What the panel said this time. A device not in it has stopped answering when
        /// <paramref name="complete"/> is true; when it is false (only some were asked about, or the
        /// panel would not say about some), a device not in it keeps the status it had.
        /// </param>
        /// <param name="now">When the reading was made: the time a status that changed began.</param>
        public static IReadOnlyList<PanelDevice> Merge(IReadOnlyList<PanelDevice>? before, IReadOnlyList<PanelDevice> read, bool complete, DateTimeOffset now)
        {
            if (read is null) throw new ArgumentNullException(nameof(read));

            var was = (before ?? Array.Empty<PanelDevice>()).GroupBy(d => d.Number).ToDictionary(g => g.Key, g => g.First());
            var result = new List<PanelDevice>();

            foreach (PanelDevice device in read.GroupBy(d => d.Number).Select(g => g.First()))
            {
                if (!was.TryGetValue(device.Number, out PanelDevice? old))
                {
                    // Seen for the first time: how long it has been like this is not known.
                    result.Add(device with { LastChange = before == null ? null : (DateTimeOffset?)now });
                    continue;
                }

                // A check of the status does not ask for the firmware again, so what was known is kept.
                result.Add(device with
                {
                    Firmware = device.Firmware.Length > 0 ? device.Firmware : old.Firmware,
                    LastChange = old.SameStatus(device) ? old.LastChange : now,
                });
            }

            foreach (PanelDevice old in was.Values.Where(d => result.All(r => r.Number != d.Number)))
            {
                result.Add(!complete || !old.Answering ? old : old with { Answering = false, Millivolts = null, LastChange = now });
            }

            return result.OrderBy(d => KindOrder(d.Kind)).ThenBy(d => d.Address).ToList();
        }

        /// <summary>The order devices are listed in: keypads first, as the ones people deal with.</summary>
        public static int KindOrder(PanelDeviceKind kind)
        {
            switch (kind)
            {
                case PanelDeviceKind.Keypad: return 0;
                case PanelDeviceKind.DoorController: return 1;
                case PanelDeviceKind.InputModule: return 2;
                case PanelDeviceKind.OutputModule: return 3;
                case PanelDeviceKind.PowerSupply: return 4;
                case PanelDeviceKind.NetworkModule: return 5;
                default: return 6;
            }
        }

        /// <summary>
        /// The color of a device's status pill. A device with nothing wrong is at rest; one that has
        /// stopped answering, been tampered with or reports trouble asks to be looked at, in the
        /// trouble tone, never alarm red.
        /// </summary>
        public static StatusTone ToneFor(PanelDevice device) => device.HasProblem ? StatusTone.Trouble : StatusTone.Normal;
    }
}
