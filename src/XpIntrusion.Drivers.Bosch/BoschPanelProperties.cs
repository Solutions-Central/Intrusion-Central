using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using XpIntrusion.Core.Feed;

namespace XpIntrusion.Drivers.Bosch
{
    /// <summary>
    /// A panel's settings as they are stored on its XProtect item: plain strings, with the automation
    /// passcode encrypted for the Event Server (see <see cref="Core.Security.SecretBox"/>).
    /// </summary>
    public static class BoschPanelProperties
    {
        public const string Address = "Address";
        public const string Port = "Port";
        public const string Passcode = "Passcode";
        public const string Certificate = "Certificate";

        public const int DefaultPort = 7700;

        /// <summary>Settings a new panel starts with.</summary>
        public static void ApplyDefaults(IDictionary<string, string> properties)
        {
            if (properties is null) throw new ArgumentNullException(nameof(properties));
            properties[Port] = DefaultPort.ToString(CultureInfo.InvariantCulture);
        }

        /// <summary>
        /// Turns one item's settings into what the hub needs to watch the panel. Settings that cannot work
        /// do not stop the others: the panel is still listed, with a sentence telling the administrator what to do.
        /// </summary>
        /// <param name="decrypt">Turns the stored passcode into text. Throws <see cref="CryptographicException"/> when it was made for another Event Server.</param>
        /// <param name="createFeed">Makes the feed for a panel. Replaced in tests; the default connects to the panel.</param>
        public static PanelSource Read(
            Guid id,
            string? name,
            IReadOnlyDictionary<string, string> properties,
            Func<string, string> decrypt,
            Func<BoschPanelSettings, string, ISiteFeed>? createFeed = null)
        {
            if (properties is null) throw new ArgumentNullException(nameof(properties));
            if (decrypt is null) throw new ArgumentNullException(nameof(decrypt));

            string host = (Get(properties, Address) ?? string.Empty).Trim();
            string? certificate = Get(properties, Certificate);
            string shownName = string.IsNullOrWhiteSpace(name) ? (host.Length > 0 ? host : "Panel") : name!.Trim();
            string problem = string.Empty;

            int port = DefaultPort;
            string? portText = Get(properties, Port);
            if (!string.IsNullOrWhiteSpace(portText)
                && (!int.TryParse(portText, NumberStyles.Integer, CultureInfo.InvariantCulture, out port) || port < 1 || port > 65535))
            {
                problem = "The port must be a number from 1 to 65535. Correct it in the Management Client.";
                port = DefaultPort;
            }

            if (problem.Length == 0 && host.Length == 0) problem = "Enter the panel's address in the Management Client.";

            string passcode = string.Empty;
            string? stored = Get(properties, Passcode);
            if (problem.Length == 0 && string.IsNullOrEmpty(stored))
            {
                problem = "Enter the panel's automation passcode in the Management Client.";
            }
            else if (problem.Length == 0)
            {
                try
                {
                    passcode = decrypt(stored!);
                }
                catch (CryptographicException)
                {
                    problem = "The saved passcode was encrypted for a different Event Server. Enter it again in the Management Client.";
                }

                if (problem.Length == 0 && !Mode2Client.IsValidPasscode(passcode))
                {
                    problem = "The automation passcode must be 6 to 24 characters. Enter it again in the Management Client.";
                }
            }

            // Anything here changing means the panel has to be connected to again. The passcode goes in as a hash.
            string key = string.Join("|", host, port.ToString(CultureInfo.InvariantCulture), certificate ?? string.Empty, Fingerprint(passcode));

            var settings = new BoschPanelSettings { Id = id, Name = shownName, Host = host, Port = port, PinnedCertificateSha256 = string.IsNullOrWhiteSpace(certificate) ? null : certificate };
            Func<BoschPanelSettings, string, ISiteFeed> make = createFeed ?? ((s, code) => new BoschSiteFeed(s, () => code));
            return new PanelSource(id, shownName, key, problem, () => make(settings, passcode));
        }

        private static string Fingerprint(string secret)
        {
            if (secret.Length == 0) return string.Empty;
            using SHA256 sha = SHA256.Create();
            return string.Concat(sha.ComputeHash(Encoding.UTF8.GetBytes(secret)).Take(8).Select(b => b.ToString("x2", CultureInfo.InvariantCulture)));
        }

        private static string? Get(IReadOnlyDictionary<string, string> properties, string key) => properties.TryGetValue(key, out string? value) ? value : null;
    }
}
