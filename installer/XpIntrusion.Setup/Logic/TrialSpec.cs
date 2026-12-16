using System;
using System.Collections.Generic;
using System.Linq;

namespace XpIntrusion.Setup
{
    /// <summary>
    /// The made-up computer a trial run pretends to be on, written the way it is given on the command
    /// line: "eventserver=26.1 running; smartclient=26.1 open; managementclient=25.3; managementserver".
    /// </summary>
    public sealed class TrialSpec
    {
        /// <summary>What a trial pretends when it is not told: a PC with only the Smart Client, closed.</summary>
        public const string Default = "smartclient=26.1";

        private TrialSpec(IReadOnlyList<PartState> parts, IReadOnlyList<XProtectPart> staysOpen, bool managementServer)
        {
            Parts = parts;
            StaysOpen = staysOpen;
            ManagementServer = managementServer;
        }

        /// <summary>The computer has the Management Server, with its download pages.</summary>
        public bool ManagementServer { get; }

        public IReadOnlyList<PartState> Parts { get; }

        /// <summary>Clients that never get closed however long they are waited for. One that is merely "open" is closed after a moment.</summary>
        public IReadOnlyList<XProtectPart> StaysOpen { get; }

        /// <summary>Null with what was wrong in <paramref name="problem"/> when the text cannot be read.</summary>
        public static TrialSpec? Parse(string? text, out string problem)
        {
            problem = string.Empty;
            var parts = new List<PartState>();
            var staysOpen = new List<XProtectPart>();
            bool managementServer = false;

            foreach (string raw in (string.IsNullOrWhiteSpace(text) ? Default : text!).Split(';'))
            {
                string[] words = raw.Trim().Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
                if (words.Length == 0) continue;

                // "nothing" is a computer without XProtect on it.
                if (words.Length == 1 && words[0].Equals("nothing", StringComparison.OrdinalIgnoreCase)) continue;

                string[] named = words[0].Split('=');

                // The Management Server is not a part the plugin loads in; it only has the download pages.
                if (named[0].Equals("managementserver", StringComparison.OrdinalIgnoreCase))
                {
                    managementServer = true;
                    continue;
                }

                XProtectPart part;
                switch (named[0].ToLowerInvariant())
                {
                    case "eventserver": part = XProtectPart.EventServer; break;
                    case "managementclient": part = XProtectPart.ManagementClient; break;
                    case "smartclient": part = XProtectPart.SmartClient; break;
                    default:
                        problem = "\"" + named[0] + "\" is not a part of XProtect a trial knows. Use eventserver, managementclient, smartclient or managementserver.";
                        return null;
                }

                Version? version = null;
                if (named.Length > 1 && !Version.TryParse(named[1], out version))
                {
                    problem = "\"" + named[1] + "\" is not a version. Write it like 26.1 for XProtect 2026 R1.";
                    return null;
                }

                bool running = false;
                foreach (string word in words.Skip(1).Select(w => w.ToLowerInvariant()))
                {
                    if (word == "running" || word == "open") running = true;
                    else if (word == "stays-open")
                    {
                        running = true;
                        staysOpen.Add(part);
                    }
                    else
                    {
                        problem = "\"" + word + "\" is not something a trial knows about a part. Use running, open or stays-open.";
                        return null;
                    }
                }

                if (parts.Any(p => p.Part == part))
                {
                    problem = "The " + SetupText.Name(part) + " is named twice.";
                    return null;
                }

                parts.Add(new PartState(part, true, version, running));
            }

            // Always all three, in the same order, so the pages list them alike.
            var all = new[] { XProtectPart.EventServer, XProtectPart.ManagementClient, XProtectPart.SmartClient }
                .Select(p => parts.FirstOrDefault(x => x.Part == p) ?? new PartState(p, false, null, false)).ToList();
            return new TrialSpec(all, staysOpen, managementServer);
        }
    }
}
