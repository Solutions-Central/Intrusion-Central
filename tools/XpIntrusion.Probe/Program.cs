using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using XpIntrusion.Core.Model;
using XpIntrusion.Drivers.Bosch;

namespace XpIntrusion.Probe
{
    /// <summary>
    /// Usage:
    ///   XpIntrusion.Probe 192.168.1.5 --identify     connect and ask the panel what it is (no passcode needed)
    ///   XpIntrusion.Probe 192.168.1.5 --supported    also print the bit mask of commands this firmware supports (no passcode needed)
    ///   XpIntrusion.Probe 192.168.1.5                sign in and print areas, points and what needs attention
    ///   --port 7700                               use another port
    ///   --raw                                     also print each message as hex (the passcode is never printed)
    ///   --watch                                   then stay connected and print each change as the panel announces it
    ///   --seconds 60                              with --watch, stop by itself after this long
    ///   --programming                             read the rest of what the panel has (outputs, doors, users, groups, authority
    ///                                             levels, schedules, devices) and print its shape: numbers and counts, never names
    ///   --programming --summary                   only the plugin's own read of it, start to finish, and what it makes of it
    ///   --history 40                              the newest lines of the panel's own log, as numbers: what, where, which user
    ///   --history 800 --events 61,67              only the lines for those kinds of event, among the newest 800
    ///   XpIntrusion.Probe 192.168.1.5 --save-passcode   sign in, and if the panel accepts the passcode, keep an
    ///                                             encrypted copy so later runs do not ask
    ///   XpIntrusion.Probe --forget-passcode       delete that copy
    ///
    /// The passcode is typed at a prompt and shown as stars. For unattended runs it can be supplied in the
    /// XPINTRUSION_PASSCODE environment variable instead. It is never accepted on the command line.
    /// Everything this tool does is read-only: it does not arm, disarm, bypass or change anything.
    /// </summary>
    internal static class Program
    {
        private static int Main(string[] args)
        {
            Console.OutputEncoding = Encoding.UTF8;
            if (args.Contains("--forget-passcode"))
            {
                XpIntrusion.Tools.PasscodePrompt.Forget();
                Console.WriteLine("No saved passcode remains.");
                return 0;
            }

            bool save = args.Contains("--save-passcode");
            if (args.Length == 0 || args[0].StartsWith("-", StringComparison.Ordinal))
            {
                if (save)
                {
                    Console.WriteLine("Add the panel's address, so the passcode can be checked with the panel before it is saved:");
                    Console.WriteLine("       XpIntrusion.Probe <panel address> --save-passcode");
                    return 1;
                }

                Console.WriteLine("Usage: XpIntrusion.Probe <panel address> [--identify] [--port 7700] [--raw] [--watch [--seconds 60]] [--programming [--summary]]");
                Console.WriteLine("       XpIntrusion.Probe <panel address> --save-passcode");
                Console.WriteLine("       XpIntrusion.Probe --forget-passcode");
                return 1;
            }

            string host = args[0];
            int port = int.Parse(Value(args, "--port") ?? "7700");
            supportedList = args.Contains("--supported") && !save;
            bool identifyOnly = args.Contains("--identify") && !save;
            bool raw = args.Contains("--raw");
            bool watch = args.Contains("--watch") && !save && !identifyOnly;
            int seconds = int.Parse(Value(args, "--seconds") ?? "0");

            programming = args.Contains("--programming") && !save && !identifyOnly;
            summaryOnly = args.Contains("--summary");
            history = save || identifyOnly ? 0 : int.Parse(Value(args, "--history") ?? "0");
            onlyEvents = new HashSet<int>((Value(args, "--events") ?? string.Empty).Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries).Select(int.Parse));
            try
            {
                return RunAsync(host, port, identifyOnly, raw, save, watch, seconds).GetAwaiter().GetResult();
            }
            catch (Exception ex) when (ex is Mode2Exception || ex is IOException || ex is SocketException)
            {
                Console.WriteLine();
                Console.WriteLine("Failed: " + ex.Message);
                return 2;
            }
        }

        private static async Task<int> RunAsync(string host, int port, bool identifyOnly, bool raw, bool save, bool watch, int seconds)
        {
            CancellationToken ct = CancellationToken.None;

            // The panel drops a connection that has not signed in within ten seconds, so ask first.
            // Saving always asks afresh, so a copy that is already saved is never simply saved again.
            string passcode = identifyOnly ? string.Empty : ReadPasscode(save);

            Console.WriteLine("Connecting to " + host + ":" + port + " ...");
            using (Mode2Connection connection = await Mode2Connection.ConnectAsync(host, new Mode2ConnectionOptions { Port = port }, ct))
            {
                Console.WriteLine("Connected. Encryption: " + connection.Protocol);
                Console.WriteLine("Panel certificate (SHA-256): " + connection.CertificateSha256);

                IMode2Transport transport = raw ? new LoggingTransport(connection) : (IMode2Transport)connection;
                var client = new Mode2Client(transport);

                PanelIdentity identity = await client.IdentifyAsync(ct);
                Console.WriteLine("Panel: " + identity.ModelName + " (type 0x" + identity.TypeCode.ToString("X2") + ")");
                Console.WriteLine("Integration protocol version: " + identity.IntegrationProtocol);
                Console.WriteLine("All automation connections in use: " + (identity.AutomationConnectionsInUse ? "Yes" : "No"));

                // Which commands and formats this firmware has. The protocol says to ask before signing in;
                // a panel that refuses then is asked again once signed in.
                bool supportedShown = supportedList && await ShowSupportedAsync(transport, "before signing in", ct);

                if (identifyOnly)
                {
                    await client.SignOutAsync(ct);
                    return 0;
                }

                LoginResult login = await client.SignInAsync(passcode, ct);
                if (login != LoginResult.Authorized)
                {
                    Console.WriteLine(login == LoginResult.WrongPasscode
                        ? "The panel did not accept the automation passcode."
                        : "All of the panel's automation connections are in use.");
                    if (save)
                    {
                        Console.WriteLine("Nothing was saved.");
                    }
                    else if (login == LoginResult.WrongPasscode
                        && XpIntrusion.Tools.PasscodePrompt.LastSource == XpIntrusion.Tools.PasscodeSource.Saved
                        && XpIntrusion.Tools.PasscodePrompt.Forget())
                    {
                        Console.WriteLine("The saved passcode was removed, so it is not sent to the panel again.");
                    }

                    return 3;
                }

                Console.WriteLine("Signed in as the automation user.");

                if (supportedList)
                {
                    if (!supportedShown) await ShowSupportedAsync(transport, "signed in", ct);

                    // One documented read of each kind the programming pages need, to see which this firmware answers.
                    // Read-only. Only the outcome and the reply's length are printed, never its content.
                    var reads = new (string What, byte Command, byte[] Data)[]
                    {
                        ("User group window 1 (0xD1)", 0xD1, new byte[] { 0x01, 0x01 }),
                        ("Open/close window 1 (0xD3)", 0xD3, new byte[] { 0x01, 0x01 }),
                        ("Holiday list 1 (0xD5)", 0xD5, new byte[] { 0x01, 0x01 }),
                        ("Output profile 1 name (0x86)", 0x86, new byte[] { 0x01, 0x01, 0x00 }),
                        ("Output 1 profile number (0x88)", 0x88, new byte[] { 0x01, 0x00, 0x01 }),
                        ("Custom function 128 text (0x6D)", 0x6D, new byte[] { 0x01, 0x80, 0x00 }),
                        ("User group 1 name (0xD7)", 0xD7, new byte[] { 0x01, 0x01, 0x00 }),
                    };
                    foreach (var read in reads)
                    {
                        try
                        {
                            Mode2Response r = await transport.SendAsync(read.Command, read.Data, ct);
                            Console.WriteLine("  " + read.What.PadRight(34) + (r.Kind == Mode2ResponseKind.Nak ? "refused, code 0x" + r.Code.ToString("X2") : "answered, " + r.Data.Length + " bytes"));
                        }
                        catch (Mode2Exception ex)
                        {
                            Console.WriteLine("  " + read.What.PadRight(34) + "no answer (" + ex.Message + ")");
                            break;
                        }
                    }

                    await client.SignOutAsync(ct);
                    return 0;
                }

                if (save)
                {
                    await client.SignOutAsync(ct);
                    XpIntrusion.Tools.PasscodePrompt.Store(passcode);
                    Console.WriteLine("The panel accepted the passcode. Saved, encrypted for this Windows account:");
                    Console.WriteLine("  " + XpIntrusion.Tools.PasscodePrompt.SavedLocation);
                    Console.WriteLine("Remove it at any time with --forget-passcode.");
                    return 0;
                }

                PanelCapacities caps = await client.GetCapacitiesAsync(ct);
                Console.WriteLine("Capacity: " + caps.Areas + " areas, " + caps.Points + " points, " + caps.Outputs + " outputs, " + caps.Users + " users, " + caps.Keypads + " keypads, " + caps.Doors + " doors");

                if (history > 0)
                {
                    await HistoryAsync(client, history, ct);
                    await client.SignOutAsync(ct);
                    return 0;
                }

                if (programming)
                {
                    if (!summaryOnly) await ProgrammingAsync(client, caps, ct);
                    await WholeReadAsync(client, ct);
                    await client.SignOutAsync(ct);
                    return 0;
                }

                var optional = new OptionalReads();
                PanelLayout layout = await BoschPanelReader.ReadLayoutAsync(client, ct, optional);
                var session = new BoschPanelSession(client, layout, new ChangeTracker(), optional);
                var inbox = new StatusInbox();
                if (watch)
                {
                    connection.StatusReceived += (s, message) =>
                    {
                        if (raw) Console.WriteLine("  < Status " + Hex(message));
                        inbox.Add(message);
                    };
                    connection.Closed += (s, e) => inbox.ReportConnectionLost();
                }

                await session.RefreshAsync(DateTimeOffset.Now, ct);
                IReadOnlyList<AreaState> areas = session.Areas;
                if (!watch) await client.SignOutAsync(ct);

                Console.WriteLine();
                Console.WriteLine("Configured areas: " + areas.Count + ", points in them: " + areas.Sum(a => a.PointCount));
                foreach (AreaState area in areas)
                {
                    Console.WriteLine();
                    Console.WriteLine("Area " + area.Number + " · " + area.Name + " · " + Words(area.ArmState) + " · " + area.PointCount + " points");
                    foreach (PointState point in area.Points)
                    {
                        Console.WriteLine("   " + point.Number.ToString().PadLeft(3) + "  " + point.Name.PadRight(34) + point.Status);
                    }
                }

                Console.WriteLine();
                Console.WriteLine("Outputs: " + (session.Outputs == null ? "not told" : session.Outputs.Count.ToString()) + ", doors: " + (session.Doors == null ? "not told" : session.Doors.Count.ToString()));
                foreach (OutputState output in session.Outputs ?? Array.Empty<OutputState>())
                {
                    Console.WriteLine("   Output " + output.Number.ToString().PadLeft(3) + "  " + output.Name.PadRight(34) + (output.IsOn ? "On" : "Off"));
                }

                foreach (DoorState door in session.Doors ?? Array.Empty<DoorState>())
                {
                    Console.WriteLine("   Door " + door.Number.ToString().PadLeft(3) + "    " + door.Name.PadRight(34) + door.Mode);
                }

                var panel = new PanelState(Guid.NewGuid(), host, identity.Model, ConnectionState.Online, areas);
                SiteSummary summary = SiteSummary.From(new SiteSnapshot(new[] { panel }, DateTimeOffset.Now, false));
                Console.WriteLine();
                Console.WriteLine("What the Home page would show: " + summary.AreasArmed + " of " + summary.AreaCount + " areas armed, "
                    + summary.Alarms.Count + " in alarm, " + summary.OtherAttention.Count + " other items needing attention.");
                foreach (AttentionItem item in summary.Alarms.Concat(summary.OtherAttention))
                {
                    Console.WriteLine("   " + item.Status + ": Point " + item.PointNumber + " · " + item.PointName + " · " + item.AreaName);
                }

                return watch ? await WatchAsync(client, session, inbox, identity, seconds, ct) : 0;
            }
        }

        private static bool programming;
        private static bool summaryOnly;
        private static bool supportedList;

        /// <summary>Prints the panel's supported-items bit mask (Request Supported Command List). Read-only.</summary>
        private static async Task<bool> ShowSupportedAsync(IMode2Transport transport, string when, CancellationToken ct)
        {
            // What Are You, format 3: the identity followed by the supported-items bit mask (protocol 5.80 on).
            // The B9512G answers "invalid command" to Request Supported Command List itself.
            Mode2Response supported = await transport.SendAsync(0x01, new byte[] { 0x03 }, ct);
            if (supported.Data.Length == 0)
            {
                Console.WriteLine("Supported command list " + when + ": refused (" + supported.Kind + " 0x" + supported.Code.ToString("X2") + ").");
                return false;
            }

            Console.WriteLine("Supported items bit mask " + when + " (" + supported.Data.Length + " bytes):");
            Console.WriteLine(BitConverter.ToString(supported.Data).Replace("-", " "));
            return true;
        }
        private static int history;
        private static HashSet<int> onlyEvents = new HashSet<int>();

        /// <summary>
        /// The newest lines of the panel's own log, as numbers: what happened, where, and which user
        /// number. The log's text, which can hold names, is not asked for. Read-only.
        /// </summary>
        private static async Task HistoryAsync(Mode2Client client, int lines, CancellationToken ct)
        {
            LogPage end = await client.GetLogAsync(uint.MaxValue, 1, ct);
            Console.WriteLine();
            Console.WriteLine("The panel's log: the next line will be number " + end.Next + ".");
            long from = Math.Max(1, end.Next - lines);
            int shown = 0;
            while (from < end.Next && shown < lines)
            {
                LogPage page = await client.GetLogAsync(from, 7, ct);
                if (page.Lines.Count == 0) break;
                foreach (LogReading line in page.Lines)
                {
                    shown++;
                    if (onlyEvents.Count > 0 && !onlyEvents.Contains(line.Event)) continue;
                    Console.WriteLine("  " + line.Number.ToString().PadLeft(7) + "  event " + line.Event.ToString().PadLeft(3) + "  area " + line.Area.ToString().PadLeft(2)
                        + "  item " + line.Item.ToString().PadLeft(5) + "  user " + line.User.ToString().PadLeft(5) + "  other " + line.Other.ToString().PadLeft(5)
                        + "  " + (line.At == null ? "(no time)" : line.At.Value.ToString("yyyy-MM-dd HH:mm:ss")));
                }

                from = page.Next;
            }
        }

        /// <summary>
        /// Reads the rest of what the panel has (outputs, doors, users, groups, authority levels,
        /// schedules, modules) and prints its shape: numbers and counts. Names are never printed, only
        /// how long they are, and no passcode is ever read out of a reply. Read-only.
        /// </summary>
        private static async Task ProgrammingAsync(Mode2Client client, PanelCapacities caps, CancellationToken ct)
        {
            Console.WriteLine();
            await StepAsync("Outputs configured", async () =>
            {
                IReadOnlyList<int> outputs = await client.GetConfiguredOutputsAsync(ct);
                return outputs.Count + ": " + Numbers(outputs);
            });
            await StepAsync("Output names", async () =>
            {
                IReadOnlyDictionary<int, string> names = await client.GetOutputNamesAsync(ct);
                return names.Count + ": " + string.Join(", ", names.OrderBy(p => p.Key).Select(p => p.Key + "(" + p.Value.Length + " chars)"));
            });
            await StepAsync("Outputs on", async () => Numbers(await client.GetActiveOutputsAsync(ct)));

            IReadOnlyList<int> doors = Array.Empty<int>();
            await StepAsync("Doors configured", async () =>
            {
                doors = await client.GetConfiguredDoorsAsync(ct);
                return doors.Count + ": " + Numbers(doors);
            });
            if (doors.Count > 0)
            {
                await StepAsync("Door names", async () =>
                {
                    var parts = new List<string>();
                    foreach (int door in doors) parts.Add(door + "(" + (await client.GetDoorNameAsync(door, ct)).Length + " chars)");
                    return string.Join(", ", parts);
                });
                await StepAsync("Door status", async () =>
                    string.Join(", ", (await client.GetDoorReadingsAsync(doors, ct)).Select(d => d.Number + "=0x" + d.Flags.ToString("X2"))));
            }

            bool longer = false;
            await StepAsync("Longer commands", async () =>
            {
                longer = await client.SupportsLongCommandsAsync(ct);
                return longer ? "supported" : "not supported";
            });

            IReadOnlyDictionary<int, string> users = new Dictionary<int, string>();
            if (longer)
            {
                await StepAsync("User names", async () =>
                {
                    users = await client.GetUserNamesAsync(ct);
                    return users.Count + ": " + string.Join(", ", users.OrderBy(p => p.Key).Select(p => p.Key + "(" + p.Value.Length + " chars)"));
                });
            }

            foreach (int number in users.Keys.OrderBy(n => n).Take(40))
            {
                await StepAsync("User " + number, async () =>
                {
                    UserReading? user = await client.GetUserAsync(number, ct);
                    return user == null
                        ? "no such user"
                        : "number " + user.Number + ", group " + user.Group + ", name " + user.Name.Length + " chars (" + (user.Name == users[number] ? "same as listed" : "differs from listed")
                            + "), authority " + (user.Authority.Count == 0 ? "none" : string.Join(" ", user.Authority.OrderBy(p => p.Key).Select(p => "a" + p.Key + "=L" + p.Value)))
                            + " [" + user.Levels.Count + " area bytes, first 6: " + Hex(user.Levels.Take(6).ToArray()) + "]";
                });
            }

            await StepAsync("User groups", async () =>
            {
                var parts = new List<string>();
                for (int group = 1; group <= 32; group++)
                {
                    string? name = await client.GetUserGroupNameAsync(group, ct);
                    if (name == null)
                    {
                        parts.Add("stops at " + group);
                        break;
                    }

                    if (name.Length > 0) parts.Add(group + "(" + name.Length + " chars)");
                }

                return parts.Count == 0 ? "32 groups, none named" : string.Join(", ", parts);
            });

            await StepAsync("Authority levels", async () =>
            {
                var parts = new List<string>();
                for (int level = 1; level <= 15; level++)
                {
                    string? name = await client.GetAuthorityNameAsync(level, ct);
                    byte[]? map = await client.GetAuthorityMapAsync(level, ct);
                    parts.Add(level + "(" + (name == null ? "no name" : name.Length + " chars") + ", " + (map == null ? "no map" : map.Length + " bytes " + Hex(map)) + ")");
                }

                return string.Join("; ", parts);
            });

            await StepAsync("Schedules", async () =>
            {
                var parts = new List<string>();
                int count = 0;
                for (int sked = 1; sked <= 100; sked++)
                {
                    SkedReading? reading = await client.GetSkedAsync(sked, ct);
                    if (reading == null) break;
                    count++;
                    if (reading.IsSet)
                    {
                        parts.Add(sked + "(" + (reading.Enabled ? "on" : "off") + " days 0x" + reading.Days.ToString("X2") + " " + reading.Month + "/" + reading.Day + " "
                            + reading.Hour.ToString("00") + ":" + reading.Minute.ToString("00") + ")");
                    }
                }

                return count + " in all; set up: " + (parts.Count == 0 ? "none" : string.Join(", ", parts));
            });

            await StepAsync("Panel itself", async () =>
            {
                SystemReading system = await client.GetSystemStatusAsync(ct);
                return "firmware " + system.Firmware + ", option 0x" + system.Option.ToString("X2") + ", status 0x" + system.Status.ToString("X4")
                    + " (mains " + (system.AcFailed ? "FAILED" : "ok") + ", battery " + (system.BatteryMissing ? "MISSING" : system.BatteryLow ? "LOW" : "ok")
                    + ", phone line " + (system.PhoneLineFailed ? "FAILED" : "ok") + ")";
            });
            await StepAsync("Panel firmware", async () =>
            {
                ModuleVersion? version = await client.GetModuleVersionAsync(0, 0, ct);
                return version == null ? "not told" : version.Firmware.ToString();
            });

            foreach ((byte type, string what, int most) in new[]
            {
                ((byte)7, "Keypads", Math.Min(32, Math.Max(8, (int)caps.Keypads))), ((byte)8, "Door controllers", 8), ((byte)1, "Eight-input modules", 16),
                ((byte)4, "Eight-output modules", 16), ((byte)3, "Power supplies", 8), ((byte)5, "Network modules", 2), ((byte)2, "Wireless receiver", 1),
            })
            {
                await StepAsync(what + " (diagnostics)", async () =>
                {
                    IReadOnlyList<ModuleReading> modules = await client.GetModuleReadingsAsync(type, Enumerable.Range(1, most).ToList(), ct);
                    return modules.Count + " answers: " + string.Join(", ", modules.Select(m => m.Index + "=" + m.Status1.ToString("X2") + "/" + m.Status2.ToString("X2") + (m.HasVoltage ? " " + m.Millivolts + "mV" : string.Empty)));
                });
                await StepAsync(what + " (versions)", async () =>
                {
                    var parts = new List<string>();
                    for (int index = 1; index <= Math.Min(most, 8); index++)
                    {
                        ModuleVersion? version = await client.GetModuleVersionAsync(type, index, ct);
                        parts.Add(index + "=" + (version == null ? "none" : version.Firmware + (version.Serial.Trim('0').Length == 0 ? " no serial" : " has serial")));
                    }

                    return string.Join(", ", parts);
                });
            }
        }

        /// <summary>
        /// The same read the plugin does in the Event Server, start to finish, and what it makes of it.
        /// Names of users, groups and levels are not printed: only how many there are and what does not name anyone.
        /// </summary>
        private static async Task WholeReadAsync(Mode2Client client, CancellationToken ct)
        {
            Console.WriteLine();
            Console.WriteLine("The plugin's own read of the panel's set-up:");
            var optional = new OptionalReads();
            PanelLayout layout = await BoschPanelReader.ReadLayoutAsync(client, ct, optional);
            var watch = System.Diagnostics.Stopwatch.StartNew();
            PanelProgramming read = await BoschProgrammingReader.ReadAsync(client, optional, layout.Areas, () => true);
            Console.WriteLine("  Took " + watch.Elapsed.TotalSeconds.ToString("0.0") + " seconds. Firmware " + (read.Firmware.Length > 0 ? read.Firmware : "not told") + ".");
            Console.WriteLine("  Devices: " + (read.Devices == null ? "not told" : string.Join(", ", read.Devices.Select(d => d.Name + " (" + d.StatusText + (d.Firmware.Length > 0 ? ", " + d.Firmware : string.Empty) + ")"))));
            Console.WriteLine("  User groups: " + (read.UserGroups == null ? "not told" : read.UserGroups.Count + ", " + read.UserGroups.Count(g => g.Name.Length > 0) + " named"));
            Console.WriteLine("  Users: " + (read.Users == null ? "not told" : read.Users.Count + ": " + string.Join(", ", read.Users.Select(u => u.Number + " (group " + u.Group + ", "
                + (u.Authority.Count == 0 ? "no authority" : string.Join(" ", u.Authority.GroupBy(a => a.Value).Select(g => "L" + g.Key + "×" + g.Count()))) + ")"))));
            Console.WriteLine("  Groups listed: " + string.Join(", ", read.ListedGroups().Select(g => g.Number == 0 ? "No User Group" : "Group " + g.Number)));
            Console.WriteLine("  Authority levels: " + (read.AuthorityLevels == null ? "not told" : read.AuthorityLevels.Count.ToString()));
            foreach (PanelAuthorityLevel level in read.AuthorityLevels ?? Array.Empty<PanelAuthorityLevel>())
            {
                Console.WriteLine("     Level " + level.Number + ": " + (level.Allows.Count == 0 ? "Nothing" : string.Join(", ", level.Allows)));
            }

            Console.WriteLine("  Schedules set up: " + (read.Schedules == null ? "not told" : read.Schedules.Count == 0 ? "none" : string.Join("; ", read.Schedules.Select(s => s.Number + " = " + s.Summary))));
            Console.WriteLine("  Outputs: " + (layout.Outputs == null ? "not told" : layout.Outputs.Count.ToString()) + ", doors: " + (layout.Doors == null ? "not told" : layout.Doors.Count.ToString()));
            Console.WriteLine("  Left out: " + (optional.LeftOut.Count == 0 ? "nothing" : string.Join(", ", optional.LeftOut)));
        }

        private static async Task StepAsync(string what, Func<Task<string>> step)
        {
            try
            {
                Console.WriteLine(what + ": " + await step());
            }
            catch (Mode2RefusedException ex)
            {
                Console.WriteLine(what + ": refused (" + ex.Message + ")");
            }
        }

        private static string Numbers(IReadOnlyList<int> numbers) => numbers.Count == 0 ? "none" : string.Join(" ", numbers);

        /// <summary>
        /// Stays signed in and prints each change as the panel announces it. Read-only: asking the panel
        /// to announce changes affects this connection only and ends with it.
        /// </summary>
        private static async Task<int> WatchAsync(Mode2Client client, BoschPanelSession session, StatusInbox inbox, PanelIdentity identity, int seconds, CancellationToken ct)
        {
            Console.WriteLine();
            if (!await client.SubscribeToChangesAsync(identity.IntegrationProtocol, ct))
            {
                Console.WriteLine("The panel will not announce changes by itself. The plugin would read it every few seconds instead.");
                await client.SignOutAsync(ct);
                return 4;
            }

            // A panel answers the request by announcing its whole current state. Comparing that with what
            // was just read shows that its messages are being received and understood.
            await inbox.WaitAsync(TimeSpan.FromSeconds(3), ct);
            await Task.Delay(500, ct);
            List<byte[]> first = inbox.Drain();
            int announcedAreas = 0, announcedPoints = 0, announcedDoors = 0, announcedOutputs = 0;
            bool readable = true;
            foreach (byte[] message in first)
            {
                IReadOnlyList<Mode2StatusItem> items = Mode2Status.Parse(message, out bool complete);
                readable &= complete;
                foreach (Mode2StatusItem item in items)
                {
                    if (item.Type == Mode2StatusType.AreaOnOff) announcedAreas += item.Entries.Count;
                    if (item.Type == Mode2StatusType.Point) announcedPoints += item.Entries.Count;
                    if (item.Type == Mode2StatusType.Door) announcedDoors += item.Entries.Count;
                    if (item.Type == Mode2StatusType.Output) announcedOutputs += item.Entries.Count;
                }
            }

            int areaCount = session.Areas.Count, pointCount = session.Areas.Sum(a => a.Points.Count);
            if (first.Count == 0)
            {
                Console.WriteLine("Message check: the panel agreed to announce changes but has sent nothing yet.");
            }
            else if (readable && announcedAreas == areaCount && announcedPoints == pointCount)
            {
                Console.WriteLine("Message check passed: the panel announced its current state (" + announcedAreas + " areas, " + announcedPoints + " points) and it matches what was read.");
            }
            else
            {
                Console.WriteLine("Message check: the panel announced " + announcedAreas + " areas and " + announcedPoints + " points; "
                    + areaCount + " and " + pointCount + " were read." + (readable ? string.Empty : " Part of a message could not be understood."));
            }

            Console.WriteLine("It also announced " + announcedDoors + " door(s) and " + announcedOutputs + " output(s), in " + first.Count + " message(s).");
            await session.ApplyAsync(first, DateTimeOffset.Now, ct);

            Console.WriteLine("Watching for changes" + (seconds > 0 ? " for " + seconds + " seconds" : string.Empty)
                + ". Open or close a door to see it here. Press Ctrl+C to stop.");

            using (var stop = new CancellationTokenSource())
            {
                Console.CancelKeyPress += (s, e) =>
                {
                    e.Cancel = true;
                    stop.Cancel();
                };
                if (seconds > 0) stop.CancelAfter(TimeSpan.FromSeconds(seconds));

                var sinceFullRead = System.Diagnostics.Stopwatch.StartNew();
                while (!stop.IsCancellationRequested)
                {
                    try
                    {
                        await inbox.WaitAsync(TimeSpan.FromSeconds(1), stop.Token);
                    }
                    catch (OperationCanceledException)
                    {
                        break;
                    }

                    if (inbox.ConnectionLost)
                    {
                        Console.WriteLine("The panel closed the connection.");
                        return 2;
                    }

                    IReadOnlyList<AreaState> before = session.Areas;
                    IReadOnlyList<DoorState> doorsBefore = session.Doors ?? Array.Empty<DoorState>();
                    IReadOnlyList<OutputState> outputsBefore = session.Outputs ?? Array.Empty<OutputState>();
                    List<byte[]> messages = inbox.Drain();
                    if (messages.Count > 0 && await session.ApplyAsync(messages, DateTimeOffset.Now, ct))
                    {
                        PrintChanges(before, session.Areas, string.Empty);
                        PrintOthers(doorsBefore, outputsBefore, session, string.Empty);
                    }
                    else if (sinceFullRead.Elapsed >= TimeSpan.FromSeconds(30))
                    {
                        // The same safety net the plugin uses. Anything found here was not announced.
                        await session.RefreshAsync(DateTimeOffset.Now, ct);
                        sinceFullRead.Restart();
                        PrintChanges(before, session.Areas, "  (found by the half-minute read, not announced)");
                        PrintOthers(doorsBefore, outputsBefore, session, "  (found by the half-minute read, not announced)");
                    }
                }
            }

            await client.SignOutAsync(ct);
            Console.WriteLine("Stopped watching.");
            return 0;
        }

        private static void PrintChanges(IReadOnlyList<AreaState> before, IReadOnlyList<AreaState> after, string note)
        {
            string time = DateTime.Now.ToString("HH:mm:ss");
            foreach (AreaState area in after)
            {
                AreaState? was = before.FirstOrDefault(a => a.Number == area.Number);
                if (was is null) continue;

                if (was.ArmState != area.ArmState)
                {
                    Console.WriteLine(time + "  Area " + area.Number + " · " + area.Name + " · " + Words(was.ArmState) + " → " + Words(area.ArmState)
                        + (area.ChangedBy.Length > 0 ? " · By " + area.ChangedBy : " · The Panel Did Not Say by Whom") + note);
                }

                foreach (PointState point in area.Points)
                {
                    PointState? old = was.Points.FirstOrDefault(p => p.Number == point.Number);
                    if (old != null && old.Status != point.Status)
                    {
                        Console.WriteLine(time + "  Point " + point.Number + " · " + point.Name + " · " + old.Status + " → " + point.Status + note);
                    }
                }
            }
        }

        private static void PrintOthers(IReadOnlyList<DoorState> doorsBefore, IReadOnlyList<OutputState> outputsBefore, BoschPanelSession session, string note)
        {
            string time = DateTime.Now.ToString("HH:mm:ss");
            foreach (DoorState door in session.Doors ?? Array.Empty<DoorState>())
            {
                DoorState? old = doorsBefore.FirstOrDefault(d => d.Number == door.Number);
                if (old != null && old.Mode != door.Mode) Console.WriteLine(time + "  Door " + door.Number + " · " + door.Name + " · " + old.Mode + " → " + door.Mode + note);
            }

            foreach (OutputState output in session.Outputs ?? Array.Empty<OutputState>())
            {
                OutputState? old = outputsBefore.FirstOrDefault(o => o.Number == output.Number);
                if (old != null && old.IsOn != output.IsOn) Console.WriteLine(time + "  Output " + output.Number + " · " + output.Name + " · " + (output.IsOn ? "On" : "Off") + note);
            }
        }

        private static string Hex(byte[] bytes) => bytes.Length == 0 ? "(no data)" : BitConverter.ToString(bytes).Replace("-", " ");

        private static string Words(ArmState state) => state == ArmState.AllOn ? "All On" : state == ArmState.PartOn ? "Part On" : "Disarmed";

        private static string ReadPasscode(bool askAfresh)
        {
            try
            {
                return askAfresh ? XpIntrusion.Tools.PasscodePrompt.Ask() : XpIntrusion.Tools.PasscodePrompt.Read();
            }
            catch (InvalidOperationException ex)
            {
                throw new Mode2Exception(ex.Message);
            }
        }

        private static string? Value(string[] args, string name)
        {
            int i = Array.IndexOf(args, name);
            return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
        }

        /// <summary>Prints each exchange as hex. The sign-in command is hidden because it carries the passcode.</summary>
        private sealed class LoggingTransport : IMode2Transport
        {
            private readonly IMode2Transport _inner;

            public LoggingTransport(IMode2Transport inner)
            {
                _inner = inner;
            }

            public async Task<Mode2Response> SendAsync(byte command, byte[] data, CancellationToken cancellationToken)
            {
                Console.WriteLine("  > 0x" + command.ToString("X2") + " " + (command == 0x06 ? "(hidden)" : Hex(data)));
                Mode2Response response = await _inner.SendAsync(command, data, cancellationToken);

                // A user's record carries that user's passcode, so its reply is never printed.
                bool hidden = command == 0x40 && response.Kind == Mode2ResponseKind.Data;
                Console.WriteLine("  < " + response.Kind + (hidden ? " (hidden, " + response.Data.Length + " bytes)"
                    : response.Kind == Mode2ResponseKind.Data ? " " + Hex(response.Data) : " code 0x" + response.Code.ToString("X2")));
                return response;
            }

            public void Dispose() => _inner.Dispose();
        }
    }
}
