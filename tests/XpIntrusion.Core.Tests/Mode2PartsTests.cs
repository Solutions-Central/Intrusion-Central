using System.Text;
using XpIntrusion.Core.Feed;
using XpIntrusion.Core.Model;
using XpIntrusion.Drivers.Bosch;

namespace XpIntrusion.Core.Tests;

/// <summary>What else is read from a panel: outputs, doors, users, groups, authority levels, schedules and the devices on its bus.</summary>
public class Mode2PartsTests
{
    private static readonly CancellationToken None = CancellationToken.None;
    private static readonly DateTimeOffset Start = new(2026, 11, 18, 9, 0, 0, TimeSpan.Zero);

    private static Mode2Response Ack() => new(Mode2ResponseKind.Ack, Array.Empty<byte>(), 0);

    private static Mode2Response Data(params byte[] bytes) => new(Mode2ResponseKind.Data, bytes, 0);

    private static Mode2Response Refused(byte code) => new(Mode2ResponseKind.Nak, Array.Empty<byte>(), code);

    private static byte[] Bytes(params object[] parts)
    {
        var bytes = new List<byte>();
        foreach (object part in parts)
        {
            if (part is string text) bytes.AddRange(Encoding.UTF8.GetBytes(text));
            else bytes.Add(Convert.ToByte(part));
        }

        return bytes.ToArray();
    }

    /// <summary>A panel that answers from a script. It takes the longer kind of command only when told to.</summary>
    private class ScriptedPanel : IMode2Transport
    {
        private readonly Func<byte, byte[], Mode2Response> _answer;

        public ScriptedPanel(Func<byte, byte[], Mode2Response> answer) => _answer = answer;

        public List<(byte Command, byte[] Data, bool Long)> Sent { get; } = new();

        public Task<Mode2Response> SendAsync(byte command, byte[] data, CancellationToken cancellationToken)
        {
            Sent.Add((command, (byte[])data.Clone(), false));
            return Task.FromResult(_answer(command, data));
        }

        protected Task<Mode2Response> Longer(byte command, byte[] data)
        {
            Sent.Add((command, (byte[])data.Clone(), true));
            return Task.FromResult(_answer(command, data));
        }

        public void Dispose()
        {
        }
    }

    private sealed class LongPanel : ScriptedPanel, IMode2LongTransport
    {
        public LongPanel(Func<byte, byte[], Mode2Response> answer) : base(answer)
        {
        }

        public Task<Mode2Response> SendLongAsync(byte command, byte[] data, CancellationToken cancellationToken) => Longer(command, data);
    }

    [Fact]
    public void The_longer_kind_of_command_carries_a_two_byte_length()
    {
        Assert.Equal(new byte[] { 0x04, 0x00, 0x04, 0xC9, 0x01, 0x00, 0x05 }, Mode2Frame.EncodeLong(0xC9, new byte[] { 0x01, 0x00, 0x05 }));
        Assert.Equal(new byte[] { 0x01, 0x04, 0xC9, 0x01, 0x00, 0x05 }, Mode2Frame.Encode(0xC9, new byte[] { 0x01, 0x00, 0x05 }));
    }

    [Fact]
    public async Task Outputs_are_read_as_which_exist_what_they_are_called_and_which_are_on()
    {
        var panel = new ScriptedPanel((command, data) => command switch
        {
            0x30 => Data(0x90),                                                   // outputs 1 and 4
            0x33 when data[1] == 0 => Data(Bytes(0, 1, "Bell", 0, 0, 4, "Yard Lights", 0)),
            0x33 => Data(),                                                       // nothing after output 4
            0x31 => Data(0x80),                                                   // output 1 is on
            _ => Refused(0x03),
        });
        var client = new Mode2Client(panel);

        Assert.Equal(new[] { 1, 4 }, await client.GetConfiguredOutputsAsync(None));
        IReadOnlyDictionary<int, string> names = await client.GetOutputNamesAsync(None);
        Assert.Equal(("Bell", "Yard Lights"), (names[1], names[4]));
        Assert.Equal(new[] { 1 }, await client.GetActiveOutputsAsync(None));
    }

    [Fact]
    public async Task Doors_are_read_as_which_exist_what_they_are_called_and_how_each_stands()
    {
        var panel = new ScriptedPanel((command, data) => command switch
        {
            0x2B => Data(0xC0),                                                   // doors 1 and 2
            0x2E => Data(Bytes(data[0] == 1 ? "Front Entrance" : "Server Room", 0)),
            0x2C => Data(1, 0x80, 2, 0x00),
            _ => Refused(0x03),
        });
        var client = new Mode2Client(panel);

        Assert.Equal(new[] { 1, 2 }, await client.GetConfiguredDoorsAsync(None));
        Assert.Equal("Server Room", await client.GetDoorNameAsync(2, None));
        IReadOnlyList<DoorReading> doors = await client.GetDoorReadingsAsync(new[] { 1, 2 }, None);
        Assert.Equal(new[] { DoorMode.Unlocked, DoorMode.Locked }, doors.Select(BoschPanelReader.ToDoorMode));
        Assert.Equal(new byte[] { 1, 2 }, panel.Sent.Last().Data);
    }

    [Theory]
    [InlineData(0x00, DoorMode.Locked)]
    [InlineData(0x80, DoorMode.Unlocked)]
    [InlineData(0x40, DoorMode.Secured)]
    [InlineData(0x02, DoorMode.Cycling)]
    [InlineData(0x82, DoorMode.Cycling)]       // letting someone through, even if also marked unlocked
    [InlineData(0x04, DoorMode.Trouble)]       // its controller is not answering
    [InlineData(0x84, DoorMode.Trouble)]
    [InlineData(0x08, DoorMode.Trouble)]       // not installed
    public void A_doors_flags_say_what_it_is_doing(byte flags, DoorMode expected)
    {
        Assert.Equal(expected, BoschPanelReader.ToDoorMode(new DoorReading(1, flags)));
    }

    [Fact]
    public async Task What_changes_an_output_a_door_the_bells_or_the_sensors_is_sent_as_the_panel_expects_it()
    {
        var panel = new ScriptedPanel((_, _) => Ack());
        var client = new Mode2Client(panel);

        await client.SetOutputAsync(300, true, None);
        await client.SetOutputAsync(4, false, None);
        await client.SetDoorAsync(3, DoorCommand.Unsecure, None);
        await client.SilenceBellsAsync(new[] { 2, 5 }, None);
        await client.ResetSensorsAsync(new[] { 3 }, None);

        Assert.Equal(new[] { "32:01-2C-01", "32:00-04-00", "2D:03-05", "19:00-02-00-05", "18:00-03" },
            panel.Sent.Select(s => s.Command.ToString("X2") + ":" + BitConverter.ToString(s.Data)));
    }

    [Theory]
    [InlineData(PanelAction.DoorCycle, 0x01)]
    [InlineData(PanelAction.DoorUnlock, 0x02)]
    [InlineData(PanelAction.DoorLock, 0x03)]
    [InlineData(PanelAction.DoorSecure, 0x04)]
    [InlineData(PanelAction.DoorUnsecure, 0x05)]
    public async Task An_operators_request_about_a_door_reaches_the_panel_as_that_doors_command(PanelAction action, byte expected)
    {
        var panel = new ScriptedPanel((_, _) => Ack());

        PanelReply reply = await BoschPanelCommands.SendAsync(new Mode2Client(panel), PanelRequest.ForDoor(Guid.NewGuid(), 2, action), None);

        Assert.True(reply.Succeeded);
        var sent = Assert.Single(panel.Sent);
        Assert.Equal((byte)0x2D, sent.Command);
        Assert.Equal(new byte[] { 2, expected }, sent.Data);
    }

    [Fact]
    public async Task An_operators_request_about_an_output_or_the_bells_reaches_the_panel_and_a_refusal_is_put_in_plain_words()
    {
        var panel = new ScriptedPanel((_, _) => Ack());
        var client = new Mode2Client(panel);
        Guid id = Guid.NewGuid();

        Assert.True((await BoschPanelCommands.SendAsync(client, PanelRequest.ForOutput(id, 4, true), None)).Succeeded);
        Assert.True((await BoschPanelCommands.SendAsync(client, new PanelRequest(id, PanelAction.SilenceBells, new[] { 2 }, Array.Empty<int>()), None)).Succeeded);
        Assert.True((await BoschPanelCommands.SendAsync(client, new PanelRequest(id, PanelAction.ResetSensors, new[] { 2 }, Array.Empty<int>()), None)).Succeeded);
        Assert.Equal(new byte[] { 0x32, 0x19, 0x18 }, panel.Sent.Select(s => s.Command));

        var refusing = new Mode2Client(new ScriptedPanel((_, _) => Refused(0x06)));
        PanelReply output = await BoschPanelCommands.SendAsync(refusing, PanelRequest.ForOutput(id, 4, true), None);
        PanelReply door = await BoschPanelCommands.SendAsync(refusing, PanelRequest.ForDoor(id, 1, PanelAction.DoorUnlock), None);
        Assert.Equal("The panel's automation user is not allowed to control outputs. That is set on the panel.", output.Message);
        Assert.Equal("The panel's automation user is not allowed to control doors. That is set on the panel.", door.Message);
        Assert.False(output.NotReady);

        // A request that names nothing is not sent at all.
        var silent = new ScriptedPanel((_, _) => Ack());
        Assert.False((await BoschPanelCommands.SendAsync(new Mode2Client(silent), new PanelRequest(id, PanelAction.OutputOn, Array.Empty<int>(), Array.Empty<int>()), None)).Succeeded);
        Assert.Empty(silent.Sent);
    }

    [Fact]
    public async Task A_users_passcode_is_wiped_from_the_reply_and_is_in_nothing_that_is_handed_back()
    {
        // User 5, group 3, four passcode bytes, the name, then a level for each of four areas.
        byte[] reply = Bytes(0, 5, 3, 0x12, 0x34, 0x56, 0xFF, "Sam", 0, 1, 1, 0, 2);
        var panel = new ScriptedPanel((command, _) => command == 0x40 ? new Mode2Response(Mode2ResponseKind.Data, reply, 0) : Refused(0x03));

        UserReading? user = await new Mode2Client(panel).GetUserAsync(5, None);

        Assert.NotNull(user);
        Assert.Equal((5, "Sam", 3), (user!.Number, user.Name, user.Group));
        Assert.Equal(new byte[] { 1, 1, 0, 2 }, user.Levels);
        Assert.Equal(new[] { (1, 1), (2, 1), (4, 2) }, user.Authority.OrderBy(a => a.Key).Select(a => (a.Key, a.Value)));
        Assert.Equal(new byte[] { 0x00, 0x05 }, panel.Sent.Single().Data);

        // The very bytes the panel sent no longer hold the passcode.
        Assert.Equal(new byte[] { 0, 0, 0, 0 }, reply.Skip(3).Take(4));
        Assert.DoesNotContain("18", user.ToString());      // 0x12
        Assert.DoesNotContain("52", user.ToString());      // 0x34
    }

    [Fact]
    public async Task A_user_the_panel_does_not_have_is_no_user_not_an_error()
    {
        var panel = new ScriptedPanel((_, _) => Refused(0x05));

        Assert.Null(await new Mode2Client(panel).GetUserAsync(900, None));
    }

    [Theory]
    [InlineData(true)]      // the panel counts the number asked from in
    [InlineData(false)]     // the panel starts after the number asked from
    public async Task Every_users_name_is_read_whichever_way_the_panel_counts_from_the_number_asked(bool inclusive)
    {
        var users = new SortedDictionary<int, string> { [0] = "Service", [1] = "Ana", [2] = "Ben", [7] = "Cy", [50] = "Dee" };
        var panel = new LongPanel((command, data) =>
        {
            if (command != 0xC9) return Refused(0x03);
            int from = (data[1] << 8) | data[2];

            // Two names a time, so it takes several questions.
            var page = users.Where(u => inclusive ? u.Key >= from : u.Key > from).Take(2).ToList();
            var reply = new List<byte> { 0, (byte)page.Count };
            foreach (var user in page) reply.AddRange(Bytes(user.Key >> 8, user.Key & 0xFF, user.Value, 0));
            return Data(reply.ToArray());
        });

        IReadOnlyDictionary<int, string> names = await new Mode2Client(panel).GetUserNamesAsync(None);

        // Where the panel starts after the number asked from, user 0 is never offered. Every other user is there either way.
        Assert.Equal(inclusive ? new[] { 0, 1, 2, 7, 50 } : new[] { 1, 2, 7, 50 }, names.Keys.OrderBy(k => k));
        Assert.Equal("Dee", names[50]);
        Assert.All(panel.Sent, s => Assert.True(s.Long));
        Assert.All(panel.Sent, s => Assert.Equal(0x01, s.Data[0]));
    }

    [Fact]
    public async Task The_longer_commands_are_only_used_when_the_connection_can_carry_them_and_the_panel_says_it_takes_them()
    {
        Assert.False(await new Mode2Client(new ScriptedPanel((_, _) => Data(0xFF))).SupportsLongCommandsAsync(None));
        Assert.False(await new Mode2Client(new LongPanel((_, _) => Data(0xE0))).SupportsLongCommandsAsync(None));
        Assert.False(await new Mode2Client(new LongPanel((_, _) => Refused(0x0E))).SupportsLongCommandsAsync(None));

        var panel = new LongPanel((_, _) => Data(0xF8));
        Assert.True(await new Mode2Client(panel).SupportsLongCommandsAsync(None));
        Assert.Equal(((byte)0x01, false), (panel.Sent[0].Command, panel.Sent[0].Long));
        Assert.Equal(new byte[] { 0x04 }, panel.Sent[0].Data);

        // Without them, asking for the users is an error the caller hears about, not a guess.
        await Assert.ThrowsAsync<Mode2Exception>(() => new Mode2Client(new ScriptedPanel((_, _) => Data())).GetUserNamesAsync(None));
    }

    [Fact]
    public async Task Groups_levels_and_schedules_are_read_one_at_a_time_and_a_number_the_panel_does_not_have_is_no_answer()
    {
        var panel = new ScriptedPanel((command, data) => command switch
        {
            0xD7 => data[1] <= 2 ? Data(Bytes(data[1] == 1 ? "Day Shift" : string.Empty, 0)) : Refused(0x05),
            0x8A => data[2] == 1 ? Data(Bytes(0, 1, "Manager", 0)) : Refused(0x05),
            0x44 => data[0] == 1 ? Data(0xEF, 0xFF, 0xFD, 0xFF, 0xA7, 0x7F, 0x1F, 0xFF, 0xFF, 0xE6) : Refused(0x05),
            0x5C => data[0] == 1 ? Data(1, 0x3E, 0, 0, 0, 22, 30, 1, 0, 0, 0, 0, 0, 0) : Refused(0x05),
            _ => Refused(0x03),
        });
        var client = new Mode2Client(panel);

        Assert.Equal("Day Shift", await client.GetUserGroupNameAsync(1, None));
        Assert.Equal(string.Empty, await client.GetUserGroupNameAsync(2, None));
        Assert.Null(await client.GetUserGroupNameAsync(3, None));
        Assert.Equal(new byte[] { 0x01, 0x03, 0x00 }, panel.Sent.Last().Data);

        Assert.Equal("Manager", await client.GetAuthorityNameAsync(1, None));
        Assert.Null(await client.GetAuthorityNameAsync(2, None));
        Assert.Equal(10, (await client.GetAuthorityMapAsync(1, None))!.Length);
        Assert.Null(await client.GetAuthorityMapAsync(2, None));

        SkedReading? sked = await client.GetSkedAsync(1, None);
        Assert.Equal((true, (byte)0x3E, 22, 30, true, true), (sked!.Enabled, sked.Days, sked.Hour, sked.Minute, sked.Editable, sked.IsSet));
        Assert.Null(await client.GetSkedAsync(2, None));
    }

    [Fact]
    public void A_schedule_says_when_it_runs_in_plain_words()
    {
        PanelSchedule weekdays = BoschProgrammingReader.ToSchedule(new SkedReading(1, true, 0x3E, 0, 0, 0, 22, 30, false));
        PanelSchedule weekend = BoschProgrammingReader.ToSchedule(new SkedReading(3, false, 0xC1, 0, 0, 0, 0, 0, true));
        PanelSchedule yearly = BoschProgrammingReader.ToSchedule(new SkedReading(4, true, 0x00, 0, 12, 31, 16, 5, false));
        PanelSchedule every = BoschProgrammingReader.ToSchedule(new SkedReading(5, true, 0x7F, 0, 0, 0, 6, 0, false));
        PanelSchedule scattered = BoschProgrammingReader.ToSchedule(new SkedReading(6, true, 0x2A, 0, 0, 0, 12, 0, false));

        Assert.Equal("Mon to Fri · 10:30 PM", weekdays.Summary);
        Assert.False(weekdays.SkipsHolidays);
        Assert.Equal("Off · Sat, Sun · 12:00 AM", weekend.Summary);
        Assert.True(weekend.SkipsHolidays);
        Assert.True(weekend.EditableAtKeypad);
        Assert.Equal("December 31 · 4:05 PM", yearly.Summary);
        Assert.Equal("Every Day · 6:00 AM", every.Summary);
        Assert.Equal("Mon, Wed, Fri · 12:00 PM", scattered.Summary);

        // One nobody has set up: not enabled and no day or date to run on.
        Assert.False(new SkedReading(9, false, 0x80, 0, 0, 0, 0, 0, false).IsSet);
        Assert.True(new SkedReading(9, false, 0x3E, 0, 0, 0, 0, 0, false).IsSet);
    }

    [Fact]
    public void What_an_authority_level_allows_is_summed_up_in_a_few_words()
    {
        // Nothing at all, then: arming only; then arm, disarm, bypass, outputs and doors.
        Assert.Empty(AuthorityWords.For(new byte[10]));
        Assert.Equal(new[] { "Arm" }, AuthorityWords.For(new byte[] { 0x00, 0x80, 0, 0, 0, 0, 0, 0, 0, 0 }));

        var map = new byte[10];
        map[0] = 0x80 | 0x04;       // 1 arm, 6 disarm
        map[2] = 0x40 | 0x04;       // 18 bypass, 22 outputs
        map[8] = 0x08;              // 69 unlock door
        Assert.Equal(new[] { "Arm", "Disarm", "Bypass Points", "Control Outputs", "Control Doors" }, AuthorityWords.For(map));

        // A shorter list than a level can have is read as far as it goes.
        Assert.Equal(new[] { "Arm" }, AuthorityWords.For(new byte[] { 0x80 }));
    }

    [Fact]
    public async Task The_devices_on_the_bus_are_read_and_a_position_with_nothing_on_it_reads_as_missing()
    {
        var panel = new ScriptedPanel((command, data) =>
        {
            if (command == 0x64)
            {
                // Fourteen bytes each. Only keypad 1 answers; it reports 13.65 volts.
                var reply = new List<byte>();
                for (int i = 2; i < data.Length; i++)
                {
                    bool there = data[1] == 7 && data[i] == 1;
                    reply.AddRange(new byte[] { (byte)(there ? 0x03 : 0x08), 0x05, 0, 0, (byte)(there ? 0x35 : 0), (byte)(there ? 0x52 : 0), 0, 0, 0, 0, 0, 0, 0, 0 });
                }

                return Data(reply.ToArray());
            }

            if (command == 0x4A)
            {
                var reply = new byte[22];
                if (data[0] == 7 && data[1] == 1)
                {
                    reply[5] = 0x2A;
                    reply[18] = 1;
                    reply[19] = 1;
                    reply[21] = 22;
                }

                return Data(reply);
            }

            return Refused(0x03);
        });
        var client = new Mode2Client(panel);

        IReadOnlyList<ModuleReading> keypads = await client.GetModuleReadingsAsync(7, Enumerable.Range(1, 10).ToList(), None);

        Assert.Equal(10, keypads.Count);
        Assert.Equal(new[] { 1 }, keypads.Where(k => !k.Missing).Select(k => k.Index));
        Assert.Equal((true, 13650, false, false), (keypads[0].HasVoltage, keypads[0].Millivolts, keypads[0].Tampered, keypads[0].InTrouble));

        // Eight positions to a question.
        Assert.Equal(new[] { 10, 4 }, panel.Sent.Select(s => s.Data.Length));
        Assert.Equal(new Version(1, 1, 22), (await client.GetModuleVersionAsync(7, 1, None))!.Firmware);
    }

    /// <summary>A whole panel for the read of its set-up: one keypad, three groups, three users, two levels, two schedules that are set up.</summary>
    private static LongPanel WholePanel(Func<byte, bool>? failing = null) => new((command, data) =>
    {
        if (failing != null && failing(command)) throw new Mode2Exception("The panel closed the connection.");
        switch (command)
        {
            case 0x01: return Data(0xF8);
            case 0x4A:
                var version = new byte[22];
                bool panelItself = data[0] == 0, keypad = data[0] == 7 && data[1] == 1;
                if (panelItself || keypad)
                {
                    version[18] = (byte)(panelItself ? 3 : 1);
                    version[19] = (byte)(panelItself ? 15 : 1);
                    version[21] = (byte)(panelItself ? 24 : 22);
                }

                return Data(version);
            case 0x64:
                var modules = new List<byte>();
                for (int i = 2; i < data.Length; i++)
                {
                    bool there = data[1] == 7 && data[i] == 1;
                    modules.AddRange(new byte[] { (byte)(there ? 0x03 : 0x08), 0x05, 0, 0, 0x35, 0x52, 0, 0, 0, 0, 0, 0, 0, 0 });
                }

                return Data(modules.ToArray());
            case 0xD7: return data[1] <= 3 ? Data(Bytes(data[1] == 3 ? "Cleaners" : string.Empty, 0)) : Refused(0x05);
            case 0xC9:
                int from = (data[1] << 8) | data[2];
                return from == 0 ? Data(Bytes(0, 3, 0, 1, "Ana", 0, 0, 2, "Ben", 0, 0, 9, "Cy", 0)) : Data(0, 0);
            case 0x40:
                int user = (data[0] << 8) | data[1];
                return Data(Bytes(0, user, user == 9 ? 3 : 0, 0x11, 0x22, 0x33, 0x44, user == 1 ? "Ana" : user == 2 ? "Ben" : "Cy", 0, user == 9 ? 0 : 1, user == 1 ? 1 : 0, 2, 2));
            case 0x44: return data[0] <= 2 ? Data(data[0] == 1 ? (byte)0x84 : (byte)0x80, 0, 0, 0, 0, 0, 0, 0, 0, 0) : Refused(0x05);
            case 0x8A: return data[2] <= 2 ? Data(Bytes(0, data[2], data[2] == 1 ? "Manager" : "Arm Only", 0)) : Refused(0x05);
            case 0x5C:
                if (data[0] > 6) return Refused(0x05);
                return data[0] <= 2 ? Data(1, 0x3E, 0, 0, 0, (byte)(data[0] == 1 ? 22 : 6), 0, 0, 0, 0, 0, 0, 0, 0) : Data(new byte[14]);
            default: return Refused(0x03);
        }
    });

    [Fact]
    public async Task How_a_panel_is_set_up_is_read_part_by_part()
    {
        LongPanel panel = WholePanel();

        PanelProgramming read = await BoschProgrammingReader.ReadAsync(new Mode2Client(panel), new OptionalReads(), new[] { 1, 2 }, () => true);

        Assert.Equal("3.15.24", read.Firmware);
        PanelDevice keypad = Assert.Single(read.Devices!);
        Assert.Equal(("Keypad 1", "1.1.22", "Normal", 7001, 13650), (keypad.Name, keypad.Firmware, keypad.StatusText, keypad.Number, keypad.Millivolts ?? 0));
        Assert.Equal(new[] { "", "", "Cleaners" }, read.UserGroups!.Select(g => g.Name));

        // A user's authority is listed for the panel's own areas only, here areas 1 and 2 of the four the reply covers.
        Assert.Equal(new[] { "Ana", "Ben", "Cy" }, read.Users!.Select(u => u.Name));
        Assert.Equal(new[] { 0, 0, 3 }, read.Users!.Select(u => u.Group));
        Assert.Equal(new[] { (1, 1), (2, 1) }, read.Users![0].Authority.Select(a => (a.Key, a.Value)));
        Assert.Equal(new[] { (1, 1) }, read.Users![1].Authority.Select(a => (a.Key, a.Value)));
        Assert.Empty(read.Users![2].Authority);

        Assert.Equal(new[] { "Manager", "Arm Only" }, read.AuthorityLevels!.Select(l => l.Name));
        Assert.Equal(new[] { "Arm", "Disarm" }, read.AuthorityLevels![0].Allows);
        Assert.Equal(new[] { "Arm" }, read.AuthorityLevels![1].Allows);

        // Six schedules on the panel, two of them set up.
        Assert.Equal(new[] { "Mon to Fri · 10:00 PM", "Mon to Fri · 6:00 AM" }, read.Schedules!.Select(s => s.Summary));
        Assert.Equal(new[] { "User Group 3 · Cleaners", "No User Group" }, read.ListedGroups().Select(PanelProgramming.GroupName));
    }

    [Fact]
    public async Task A_part_the_panel_will_not_give_is_left_as_not_known_and_the_rest_is_still_read()
    {
        // This panel does not take the longer commands, and knows nothing of user groups or schedules.
        var panel = new ScriptedPanel((command, data) => command switch
        {
            0x64 => Data(Enumerable.Repeat(new byte[] { 0x08, 0x05, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0 }, data.Length - 2).SelectMany(b => b).ToArray()),
            0x44 => data[0] == 1 ? Data(new byte[10]) : Refused(0x05),
            0x8A => Refused(0x07),
            _ => Refused(0x03),
        });

        PanelProgramming read = await BoschProgrammingReader.ReadAsync(new Mode2Client(panel), new OptionalReads(), new[] { 1 }, () => true);

        Assert.Empty(read.Devices!);
        Assert.Null(read.Users);
        Assert.Empty(read.UserGroups!);
        Assert.Empty(read.Schedules!);
        PanelAuthorityLevel level = Assert.Single(read.AuthorityLevels!);
        Assert.Equal((1, string.Empty), (level.Number, level.Name));
        Assert.Empty(level.Allows);
        Assert.Equal(string.Empty, read.Firmware);

        // No user was asked for one by one.
        Assert.DoesNotContain(panel.Sent, s => s.Command == 0x40);
    }

    [Fact]
    public async Task The_read_stops_between_two_questions_when_told_to()
    {
        LongPanel panel = WholePanel();
        int asked = 0;

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            BoschProgrammingReader.ReadAsync(new Mode2Client(panel), new OptionalReads(), new[] { 1 }, () => ++asked < 3));

        Assert.True(panel.Sent.Count < 12);
    }

    [Fact]
    public async Task A_read_under_way_each_of_three_times_the_connection_was_lost_is_left_out_from_then_on()
    {
        var optional = new OptionalReads();
        Task<string?> Lost() => optional.ReadAsync<string>("schedules", () => throw new Mode2Exception("The panel closed the connection."));

        // Lost while it was being read, twice. It is still asked for.
        await Assert.ThrowsAsync<Mode2Exception>(Lost);
        Assert.Empty(optional.ConnectionEnded());
        await Assert.ThrowsAsync<Mode2Exception>(Lost);
        Assert.Empty(optional.ConnectionEnded());
        Assert.Empty(optional.LeftOut);

        // The third time running, it is left out, and after that not asked for at all.
        await Assert.ThrowsAsync<Mode2Exception>(Lost);
        Assert.Equal(new[] { "schedules" }, optional.ConnectionEnded());
        Assert.Equal(new[] { "schedules" }, optional.LeftOut);
        Assert.Null(await Lost());

        // Other reads are not touched by it.
        Assert.Equal("ok", await optional.ReadAsync("users", () => Task.FromResult("ok")));
    }

    [Fact]
    public async Task A_read_that_worked_in_between_or_was_only_refused_or_was_not_under_way_is_not_blamed()
    {
        var optional = new OptionalReads();
        Task<string?> Lost() => optional.ReadAsync<string>("doors", () => throw new Mode2Exception("The panel closed the connection."));

        await Assert.ThrowsAsync<Mode2Exception>(Lost);
        optional.ConnectionEnded();
        await Assert.ThrowsAsync<Mode2Exception>(Lost);
        optional.ConnectionEnded();

        // It worked once: the count starts again.
        Assert.Equal("ok", await optional.ReadAsync("doors", () => Task.FromResult("ok")));
        await Assert.ThrowsAsync<Mode2Exception>(Lost);
        Assert.Empty(optional.ConnectionEnded());

        // A plain refusal is an answer. It is no answer, and nothing is held against the read.
        Assert.Null(await optional.ReadAsync<string>("outputs", () => throw new Mode2RefusedException(0x30, 0x06)));
        Assert.Null(await optional.ReadAsync<string>("outputs", () => throw new Mode2RefusedException(0x30, 0x06)));
        Assert.Null(await optional.ReadAsync<string>("outputs", () => throw new Mode2RefusedException(0x30, 0x06)));

        // A connection that ends while nothing extra is being read blames nothing.
        Assert.Empty(optional.ConnectionEnded());
        Assert.Empty(optional.ConnectionEnded());
        Assert.Empty(optional.LeftOut);
    }

    /// <summary>A panel with one area and one point, one output and two doors, whose states the test can change.</summary>
    private sealed class PartsPanel
    {
        public byte OutputsOn { get; set; } = 0x00;

        public byte Door1 { get; set; } = 0x00;

        public bool RefuseDoors { get; set; }

        public ScriptedPanel Transport { get; }

        public PanelLayout Layout { get; } = new(
            new[] { 1 },
            new Dictionary<int, string> { [1] = "Office" },
            new Dictionary<int, IReadOnlyList<int>> { [1] = new[] { 11 } },
            new Dictionary<int, string> { [11] = "Front Door" },
            new Dictionary<int, string> { [1] = "Bell" },
            new Dictionary<int, string> { [1] = "Front Entrance", [2] = string.Empty });

        public PartsPanel()
        {
            Transport = new ScriptedPanel((command, data) => command switch
            {
                0x26 => Data(0x00, 0x01, 0x04),
                0x28 => Data(0x00),
                0x59 => Data(0x00, 0x0B, 0x03, 0x00, 0x05, 0x00),
                0x31 => Data(OutputsOn),
                0x2C => RefuseDoors ? Refused(0x06) : Data(1, Door1, 2, 0x40),
                _ => Refused(0x03),
            });
        }
    }

    [Fact]
    public async Task A_full_read_also_reads_how_the_outputs_and_doors_stand()
    {
        var panel = new PartsPanel { OutputsOn = 0x80, Door1 = 0x80 };
        var session = new BoschPanelSession(new Mode2Client(panel.Transport), panel.Layout, new ChangeTracker());

        await session.RefreshAsync(Start, None);

        OutputState bell = Assert.Single(session.Outputs!);
        Assert.Equal((1, "Bell", true), (bell.Number, bell.Name, bell.IsOn));
        Assert.Equal(new[] { ("Front Entrance", DoorMode.Unlocked), ("Door 2", DoorMode.Secured) }, session.Doors!.Select(d => (d.Name, d.Mode)));

        // The panel is seen for the first time, so when they last changed is not known.
        Assert.Null(bell.LastChange);
        Assert.All(session.Doors!, d => Assert.Null(d.LastChange));
    }

    [Fact]
    public async Task An_announced_door_or_output_change_is_taken_as_sent_without_asking_the_panel_again()
    {
        var panel = new PartsPanel();
        var session = new BoschPanelSession(new Mode2Client(panel.Transport), panel.Layout, new ChangeTracker());
        await session.RefreshAsync(Start, None);
        panel.Transport.Sent.Clear();

        // Door 1 is letting someone through; output 1 came on. Door 7 and output 9 are not this panel's.
        bool changed = await session.ApplyAsync(new[]
        {
            new byte[] { 0x08, 0x02, 0x00, 0x01, 0x02, 0x00, 0x07, 0x80 },
            new byte[] { 0x06, 0x02, 0x00, 0x01, 0x01, 0x00, 0x09, 0x01 },
        }, Start.AddSeconds(5), None);

        Assert.True(changed);
        Assert.Empty(panel.Transport.Sent);
        Assert.Equal((DoorMode.Cycling, Start.AddSeconds(5)), (session.Doors![0].Mode, session.Doors![0].LastChange!.Value));
        Assert.Equal(DoorMode.Secured, session.Doors![1].Mode);
        Assert.True(session.Outputs![0].IsOn);

        // The same again changes nothing, and says so.
        Assert.False(await session.ApplyAsync(new[] { new byte[] { 0x08, 0x01, 0x00, 0x01, 0x02 } }, Start.AddSeconds(6), None));

        // The door locks again, the output goes off.
        Assert.True(await session.ApplyAsync(new[] { new byte[] { 0x08, 0x01, 0x00, 0x01, 0x00, 0x06, 0x01, 0x00, 0x01, 0x00 } }, Start.AddSeconds(9), None));
        Assert.Equal(DoorMode.Locked, session.Doors![0].Mode);
        Assert.False(session.Outputs![0].IsOn);
    }

    [Fact]
    public async Task Doors_the_panel_will_not_report_on_are_not_known_rather_than_shown_as_they_were()
    {
        var panel = new PartsPanel { RefuseDoors = true };
        var session = new BoschPanelSession(new Mode2Client(panel.Transport), panel.Layout, new ChangeTracker());

        await session.RefreshAsync(Start, None);

        Assert.Null(session.Doors);
        Assert.NotNull(session.Outputs);
        Assert.Single(session.Areas);
    }

    [Fact]
    public async Task A_panel_with_no_outputs_or_doors_is_not_asked_how_they_stand_and_has_none()
    {
        var panel = new PartsPanel();
        var none = new PanelLayout(panel.Layout.Areas, panel.Layout.AreaNames, panel.Layout.PointsByArea, panel.Layout.PointNames,
            new Dictionary<int, string>(), new Dictionary<int, string>());
        var session = new BoschPanelSession(new Mode2Client(panel.Transport), none, new ChangeTracker());

        await session.RefreshAsync(Start, None);

        Assert.Empty(session.Outputs!);
        Assert.Empty(session.Doors!);
        Assert.DoesNotContain(panel.Transport.Sent, s => s.Command == 0x31 || s.Command == 0x2C);

        // And a panel that was never asked which it has is not known to have any or none.
        var unasked = new BoschPanelSession(new Mode2Client(panel.Transport), new PanelLayout(none.Areas, none.AreaNames, none.PointsByArea, none.PointNames), new ChangeTracker());
        await unasked.RefreshAsync(Start, None);
        Assert.Null(unasked.Outputs);
        Assert.Null(unasked.Doors);
    }

    [Fact]
    public async Task The_layout_read_takes_in_outputs_and_doors_and_goes_without_them_when_the_panel_refuses()
    {
        var panel = new ScriptedPanel((command, data) => command switch
        {
            0x24 => Data(0x80),
            0x29 => data[1] == 0 ? Data(Bytes(0, 1, "Office", 0)) : Data(),
            0x3C => data[1] == 0 ? Data(Bytes(0, 11, "Front Door", 0)) : Data(),
            0x36 => Data(0x00, 0x20),
            0x30 => Refused(0x06),
            0x2B => Data(0x80),
            0x2E => Data(Bytes("Front Entrance", 0)),
            _ => Refused(0x03),
        });

        PanelLayout layout = await BoschPanelReader.ReadLayoutAsync(new Mode2Client(panel), None, new OptionalReads());

        Assert.Equal(new[] { 1 }, layout.Areas);
        Assert.Null(layout.Outputs);
        Assert.Equal("Front Entrance", layout.Doors![1]);

        // Asked the old way, outputs and doors are not read at all.
        panel.Sent.Clear();
        PanelLayout plain = await BoschPanelReader.ReadLayoutAsync(new Mode2Client(panel), None);
        Assert.Null(plain.Doors);
        Assert.DoesNotContain(panel.Sent, s => s.Command == 0x30 || s.Command == 0x2B);
    }

    /// <summary>
    /// A panel with areas 1 and 2, a point in each, and one door, that keeps a log the way a panel
    /// does: lines are numbered, and a line is 32 bytes with what happened, where, and which user.
    /// </summary>
    private sealed class LoggingPanel
    {
        private readonly List<byte[]> _lines = new();
        private const int First = 1900;

        public Dictionary<int, byte> Arm { get; } = new() { [1] = 0x04, [2] = 0x04 };

        public Dictionary<int, byte> Condition { get; } = new() { [11] = 0x00, [21] = 0x00 };

        public bool RefuseLog { get; set; }

        public ScriptedPanel Transport { get; }

        public PanelLayout Layout { get; } = new(
            new[] { 1, 2 },
            new Dictionary<int, string> { [1] = "Office", [2] = "Warehouse" },
            new Dictionary<int, IReadOnlyList<int>> { [1] = new[] { 11 }, [2] = new[] { 21 } },
            new Dictionary<int, string> { [11] = "Front Door", [21] = "Dock Door" },
            new Dictionary<int, string>(),
            new Dictionary<int, string> { [1] = "Front Entrance" });

        public LoggingPanel()
        {
            // Lines from before this connection: user 9 disarmed area 2.
            Write(61, 2, 0, 9);
            Write(67, 2, 0, 9);
            Transport = new ScriptedPanel((command, data) =>
            {
                switch (command)
                {
                    case 0x26: return Data(0x00, 0x01, Arm[1], 0x00, 0x02, Arm[2]);
                    case 0x28: return Data(0x00);
                    case 0x2C: return Data(1, 0x00);
                    case 0x59:
                        var reply = new List<byte>();
                        for (int i = 1; i + 1 < data.Length; i += 2)
                        {
                            int number = (data[i] << 8) | data[i + 1];
                            reply.AddRange(new byte[] { data[i], data[i + 1], 0x03, (byte)(number < 20 ? 0 : 1), 0x05, Condition[number] });
                        }

                        return Data(reply.ToArray());
                    case 0x63:
                        if (RefuseLog) return Refused(0x06);
                        long from = ((long)data[1] << 24) | ((long)data[2] << 16) | ((long)data[3] << 8) | data[4];
                        long next = First + _lines.Count;
                        if (from >= next) return Data(0, (byte)(next >> 24), (byte)(next >> 16), (byte)(next >> 8), (byte)next);
                        long start = Math.Max(from, First);
                        var page = _lines.Skip((int)(start - First)).Take(Math.Min((int)data[0], 7)).ToList();
                        var bytes = new List<byte> { (byte)page.Count, (byte)(start >> 24), (byte)(start >> 16), (byte)(start >> 8), (byte)start };
                        foreach (byte[] line in page) bytes.AddRange(line);
                        return Data(bytes.ToArray());
                    default: return Refused(0x03);
                }
            });
        }

        /// <param name="area">Counted from 1, as people count. The log itself counts from zero.</param>
        /// <param name="item">As the log has it: a point is its number less one.</param>
        public void Write(int what, int area, int item, int user)
        {
            var line = new byte[32];
            line[0] = (byte)(what >> 8);
            line[1] = (byte)what;
            line[3] = (byte)(area - 1);
            line[4] = (byte)(item >> 8);
            line[5] = (byte)item;
            line[6] = (byte)(user >> 8);
            line[7] = (byte)user;

            // 2026-11-18 10:20:17, packed the way the panel packs it.
            uint at = (16u << 26) | (11u << 22) | (18u << 17) | (10u << 12) | (20u << 6) | 17u;
            line[10] = (byte)(at >> 24);
            line[11] = (byte)(at >> 16);
            line[12] = (byte)(at >> 8);
            line[13] = (byte)at;
            _lines.Add(line);
        }

        public int LogRequests => Transport.Sent.Count(s => s.Command == 0x63);
    }

    private static readonly Dictionary<int, string> Names = new() { [1] = "Ana", [3] = " Sam " };

    private static async Task<(LoggingPanel Panel, BoschPanelSession Session)> LoggedInAsync()
    {
        var panel = new LoggingPanel();
        var session = new BoschPanelSession(new Mode2Client(panel.Transport), panel.Layout, new ChangeTracker(), null,
            number => Names.TryGetValue(number, out string? name) ? name : null) { LogRetryDelay = TimeSpan.Zero };
        await session.RefreshAsync(Start, None);
        panel.Transport.Sent.Clear();
        return (panel, session);
    }

    private static byte[] AreaNow(int area, byte code) => new byte[] { 0x04, 0x01, 0x00, (byte)area, code };

    [Fact]
    public async Task A_stretch_of_the_panels_log_is_read_as_what_happened_where_and_which_user()
    {
        var panel = new LoggingPanel();
        panel.Write(9, 2, 163, 1);
        var client = new Mode2Client(panel.Transport);

        // Asking from past the end only says where the log stands.
        LogPage end = await client.GetLogAsync(uint.MaxValue, 1, None);
        Assert.Equal((1903L, 0), (end.Next, end.Lines.Count));
        Assert.Equal(new byte[] { 0x01, 0xFF, 0xFF, 0xFF, 0xFF }, panel.Transport.Sent.Last().Data);

        LogPage page = await client.GetLogAsync(1901, 7, None);
        Assert.Equal(1903L, page.Next);
        Assert.Equal(new[] { (1901L, 67, 2, 0, 9), (1902L, 9, 2, 163, 1) }, page.Lines.Select(l => (l.Number, l.Event, l.Area, l.Item, l.User)));
        Assert.Equal(new DateTime(2026, 11, 18, 10, 20, 17), page.Lines[0].At);

        // A shorter line, as a smaller panel sends it, reads the same; a reply that does not divide into lines is not guessed at.
        var small = new Mode2Client(new ScriptedPanel((_, _) => Data(new byte[] { 2, 0, 0, 0, 5 }.Concat(new byte[48]).ToArray())));
        Assert.Equal(new[] { 5L, 6L }, (await small.GetLogAsync(5, 7, None)).Lines.Select(l => l.Number));
        var odd = new Mode2Client(new ScriptedPanel((_, _) => Data(new byte[] { 2, 0, 0, 0, 5 }.Concat(new byte[47]).ToArray())));
        await Assert.ThrowsAsync<Mode2Exception>(() => odd.GetLogAsync(5, 7, None));
        Assert.Null(Mode2Client.LogTime(new byte[4], 0));
    }

    [Fact]
    public async Task What_was_in_the_log_before_this_connection_names_nothing()
    {
        var (panel, session) = await LoggedInAsync();

        Assert.All(session.Areas, a => Assert.Equal(string.Empty, a.ChangedBy));

        // Every full read looks once, to keep up with where the log stands.
        await session.RefreshAsync(Start.AddSeconds(30), None);
        Assert.Equal(1, panel.LogRequests);
        Assert.All(session.Areas, a => Assert.Equal(string.Empty, a.ChangedBy));
    }

    [Fact]
    public async Task An_area_disarmed_at_a_keypad_carries_the_name_of_the_panels_user_who_did_it()
    {
        var (panel, session) = await LoggedInAsync();
        panel.Arm[2] = 0x01;
        await session.ApplyAsync(new[] { AreaNow(2, 0x01) }, Start.AddSeconds(5), None);

        // User 3 disarms area 2 at a keypad. The panel announces the change and writes the line.
        panel.Write(61, 2, 0, 3);
        await session.ApplyAsync(new[] { AreaNow(2, 0x04) }, Start.AddSeconds(60), None);

        Assert.Equal((ArmState.Disarmed, "Sam"), (session.Areas[1].ArmState, session.Areas[1].ChangedBy));
        Assert.Equal(string.Empty, session.Areas[0].ChangedBy);

        // A user whose name is not known is named by number, and a line about another area names nothing here.
        panel.Write(67, 1, 0, 7);
        await session.ApplyAsync(new[] { AreaNow(1, 0x01) }, Start.AddSeconds(90), None);
        panel.Write(61, 2, 0, 1);
        panel.Write(61, 1, 0, 7);
        await session.ApplyAsync(new[] { AreaNow(1, 0x04) }, Start.AddSeconds(120), None);
        Assert.Equal("User 7", session.Areas[0].ChangedBy);
        Assert.Equal("Sam", session.Areas[1].ChangedBy);
    }

    [Theory]
    [InlineData(5003, "Automation")]
    [InlineData(5004, "Keyswitch")]
    [InlineData(5002, "Remote Programming")]
    [InlineData(5001, "")]
    [InlineData(65535, "")]
    [InlineData(1, "Ana")]
    public async Task What_is_not_one_of_the_panels_users_is_named_for_what_it_is(int user, string expected)
    {
        var (panel, session) = await LoggedInAsync();

        panel.Write(122, 1, 0, user);
        await session.ApplyAsync(new[] { AreaNow(1, 0x02) }, Start.AddSeconds(5), None);

        Assert.Equal((ArmState.PartOn, expected), (session.Areas[0].ArmState, session.Areas[0].ChangedBy));
    }

    [Fact]
    public async Task A_change_the_log_has_no_line_for_is_nobodys_and_an_older_name_does_not_stay_on_it()
    {
        var (panel, session) = await LoggedInAsync();
        panel.Write(122, 2, 0, 3);
        await session.ApplyAsync(new[] { AreaNow(2, 0x02) }, Start.AddSeconds(5), None);
        Assert.Equal("Sam", session.Areas[1].ChangedBy);

        // Disarmed, and nothing in the log says by whom.
        await session.ApplyAsync(new[] { AreaNow(2, 0x04) }, Start.AddSeconds(50), None);
        Assert.Equal((ArmState.Disarmed, string.Empty), (session.Areas[1].ArmState, session.Areas[1].ChangedBy));
    }

    [Fact]
    public async Task A_line_that_comes_after_its_change_was_reported_is_not_put_to_the_next_change()
    {
        var (panel, session) = await LoggedInAsync();

        // Armed with an exit delay: the panel announces it at once and writes who a minute later, when the delay ends.
        await session.ApplyAsync(new[] { AreaNow(2, 0x07) }, Start.AddSeconds(5), None);
        Assert.Equal((ArmState.AllOn, string.Empty), (session.Areas[1].ArmState, session.Areas[1].ChangedBy));
        panel.Write(67, 2, 0, 3);
        await session.RefreshAsync(Start.AddSeconds(65), None);
        Assert.Equal(string.Empty, session.Areas[1].ChangedBy);

        // Later the area is disarmed and armed again, and this time nothing is written yet. The old line is not used.
        await session.ApplyAsync(new[] { AreaNow(2, 0x04) }, Start.AddSeconds(80), None);
        await session.ApplyAsync(new[] { AreaNow(2, 0x07) }, Start.AddSeconds(85), None);
        Assert.Equal((ArmState.AllOn, string.Empty), (session.Areas[1].ArmState, session.Areas[1].ChangedBy));
    }

    [Fact]
    public async Task The_log_is_looked_at_a_second_time_a_moment_later_when_a_change_has_no_name_yet()
    {
        var (panel, session) = await LoggedInAsync();
        session.LogRetryDelay = TimeSpan.FromMilliseconds(1);

        await session.ApplyAsync(new[] { AreaNow(2, 0x01) }, Start.AddSeconds(5), None);

        Assert.Equal(2, panel.LogRequests);

        // A point opening is nobody's doing: the log is not asked at all.
        panel.Transport.Sent.Clear();
        await session.ApplyAsync(new[] { new byte[] { 0x07, 0x01, 0x00, 0x15, 0x02 } }, Start.AddSeconds(9), None);
        Assert.Equal(0, panel.LogRequests);
    }

    [Fact]
    public async Task A_point_bypassed_at_a_keypad_and_a_door_worked_by_a_user_carry_that_users_name()
    {
        var (panel, session) = await LoggedInAsync();

        // The log counts points from zero: point 21 is 20 there. The line about point 11 is not this point's.
        panel.Condition[21] = 0x01;
        panel.Write(9, 1, 10, 1);
        panel.Write(9, 2, 20, 3);
        await session.ApplyAsync(new[] { new byte[] { 0x07, 0x01, 0x00, 0x15, 0x03 } }, Start.AddSeconds(5), None);
        PointState dock = session.Areas[1].Points.Single();
        Assert.Equal((PointStatus.Bypassed, "Sam"), (dock.Status, dock.ChangedBy));

        // Back in service: that is not the doing of whoever bypassed it.
        panel.Condition[21] = 0x00;
        await session.ApplyAsync(new[] { new byte[] { 0x07, 0x01, 0x00, 0x15, 0x03 } }, Start.AddSeconds(40), None);
        Assert.Equal((PointStatus.Normal, string.Empty), (session.Areas[1].Points.Single().Status, session.Areas[1].Points.Single().ChangedBy));

        // A door's line carries the door's own point, so it goes to the door that changed that way.
        panel.Write(134, 2, 14, 1);
        await session.ApplyAsync(new[] { new byte[] { 0x08, 0x01, 0x00, 0x01, 0x80 } }, Start.AddSeconds(60), None);
        Assert.Equal((DoorMode.Unlocked, "Ana"), (session.Doors![0].Mode, session.Doors![0].ChangedBy));

        // Locked again with nothing written: nobody's.
        await session.ApplyAsync(new[] { new byte[] { 0x08, 0x01, 0x00, 0x01, 0x00 } }, Start.AddSeconds(90), None);
        Assert.Equal((DoorMode.Locked, string.Empty), (session.Doors![0].Mode, session.Doors![0].ChangedBy));
    }

    [Fact]
    public async Task A_panel_that_will_not_give_its_log_is_not_asked_again_and_nothing_is_named()
    {
        var panel = new LoggingPanel { RefuseLog = true };
        var session = new BoschPanelSession(new Mode2Client(panel.Transport), panel.Layout, new ChangeTracker()) { LogRetryDelay = TimeSpan.Zero };

        await session.RefreshAsync(Start, None);
        await session.RefreshAsync(Start.AddSeconds(30), None);
        await session.ApplyAsync(new[] { AreaNow(2, 0x01) }, Start.AddSeconds(40), None);

        Assert.Equal(1, panel.LogRequests);
        Assert.Equal((ArmState.AllOn, string.Empty), (session.Areas[1].ArmState, session.Areas[1].ChangedBy));
    }

    [Fact]
    public async Task The_panel_says_how_it_stands_itself_and_only_what_is_wrong_right_now_is_a_trouble()
    {
        // Firmware 3.15, a B9512G, and in its status: mains failed, battery low, and a flag from long ago that is not a trouble now.
        var panel = new ScriptedPanel((command, _) => command == 0x20 ? Data(0x03, 0x00, 0x0F, 0xA7, 0x00, 0x00, 0xA8, 0, 0, 0, 0, 0, 0) : Refused(0x03));

        SystemReading system = await new Mode2Client(panel).GetSystemStatusAsync(None);

        Assert.Equal(new Version(3, 15), system.Firmware);
        Assert.Equal((true, true, false, false), (system.AcFailed, system.BatteryLow, system.BatteryMissing, system.PhoneLineFailed));
        Assert.Equal(new[] { "Mains Power Failure", "Battery Low" }, BoschPanelReader.ToTroubles(system));
        Assert.Empty(BoschPanelReader.ToTroubles(new SystemReading(new Version(3, 15), 0, 0x0080 | 0x0100 | 0x2000)));
        Assert.Equal(new[] { "Battery Missing", "Phone Line Failure", "Programming Check Failed" }, BoschPanelReader.ToTroubles(new SystemReading(new Version(3, 15), 0, 0x0010 | 0x0008 | 0x0002 | 0x0004)));
    }

    [Fact]
    public async Task A_full_read_takes_in_the_panels_troubles_and_an_armed_areas_delay()
    {
        var panel = new LoggingPanel();
        int status = 0x0020;
        var transport = new ScriptedPanel((command, data) => command == 0x20
            ? Data(0x03, 0x00, 0x0F, 0xA7, 0x00, (byte)(status >> 8), (byte)status)
            : panel.Transport.SendAsync(command, data, None).Result);
        var session = new BoschPanelSession(new Mode2Client(transport), panel.Layout, new ChangeTracker()) { LogRetryDelay = TimeSpan.Zero };

        panel.Arm[1] = 0x07;      // all on, exit delay running
        panel.Arm[2] = 0x06;      // part on, entry delay running
        await session.RefreshAsync(Start, None);

        Assert.Equal(new[] { "Mains Power Failure" }, session.Troubles);
        Assert.Equal("3.15", session.Firmware);
        Assert.Equal(new[] { (ArmState.AllOn, AreaDelay.Exit), (ArmState.PartOn, AreaDelay.Entry) }, session.Areas.Select(a => (a.ArmState, a.Delay)));

        // The power comes back, and the delays run out.
        status = 0;
        panel.Arm[1] = 0x01;
        panel.Arm[2] = 0x03;
        await session.RefreshAsync(Start.AddSeconds(30), None);
        Assert.Empty(session.Troubles!);
        Assert.All(session.Areas, a => Assert.Equal(AreaDelay.None, a.Delay));

        // A panel that will not say is asked once, and nothing is said about it.
        var silent = new BoschPanelSession(new Mode2Client(panel.Transport), panel.Layout, new ChangeTracker()) { LogRetryDelay = TimeSpan.Zero };
        await silent.RefreshAsync(Start, None);
        await silent.RefreshAsync(Start.AddSeconds(30), None);
        Assert.Null(silent.Troubles);
        Assert.Equal(1, panel.Transport.Sent.Count(s => s.Command == 0x20));
    }

    [Fact]
    public async Task An_alarm_the_panel_still_remembers_after_the_area_is_disarmed_no_longer_shows_as_an_alarm()
    {
        var (panel, session) = await LoggedInAsync();

        // Area 2 is armed and its dock door trips: an alarm.
        panel.Arm[2] = 0x01;
        await session.ApplyAsync(new[] { AreaNow(2, 0x01) }, Start.AddSeconds(5), None);
        panel.Condition[21] = 0x40;
        await session.ApplyAsync(new[] { new byte[] { 0x07, 0x01, 0x00, 0x15, 0x03 } }, Start.AddSeconds(10), None);
        Assert.Equal(PointStatus.Alarm, session.Areas[1].Points.Single().Status);

        // Disarmed. The panel keeps the alarm flag until the area is armed again (as a B9512G does). It is dealt with.
        panel.Arm[2] = 0x04;
        await session.ApplyAsync(new[] { AreaNow(2, 0x04) }, Start.AddSeconds(30), None);
        Assert.Equal(PointStatus.Normal, session.Areas[1].Points.Single().Status);
        await session.RefreshAsync(Start.AddSeconds(60), None);
        Assert.Equal(PointStatus.Normal, session.Areas[1].Points.Single().Status);

        // Armed again: the panel clears its memory. A new alarm while armed shows.
        panel.Arm[2] = 0x01;
        panel.Condition[21] = 0x00;
        await session.ApplyAsync(new[] { AreaNow(2, 0x01) }, Start.AddSeconds(90), None);
        panel.Condition[21] = 0x40;
        await session.ApplyAsync(new[] { new byte[] { 0x07, 0x01, 0x00, 0x15, 0x03 } }, Start.AddSeconds(95), None);
        Assert.Equal(PointStatus.Alarm, session.Areas[1].Points.Single().Status);
    }

    [Fact]
    public async Task An_alarm_that_starts_while_the_area_is_disarmed_and_a_fire_alarm_always_show()
    {
        var (panel, session) = await LoggedInAsync();

        // A panic button in a disarmed area.
        panel.Condition[11] = 0x40;
        await session.ApplyAsync(new[] { new byte[] { 0x07, 0x01, 0x00, 0x0B, 0x03 } }, Start.AddSeconds(5), None);
        Assert.Equal(PointStatus.Alarm, session.Areas[0].Points.Single().Status);

        // A fire alarm in an area that was just disarmed.
        panel.Arm[2] = 0x01;
        await session.ApplyAsync(new[] { AreaNow(2, 0x01) }, Start.AddSeconds(10), None);
        panel.Condition[21] = 0x80 | 0x40;
        panel.Arm[2] = 0x04;
        await session.ApplyAsync(new[] { AreaNow(2, 0x04), new byte[] { 0x07, 0x01, 0x00, 0x15, 0x03 } }, Start.AddSeconds(20), None);
        Assert.Equal(PointStatus.Alarm, session.Areas[1].Points.Single().Status);
    }

    [Fact]
    public async Task On_connecting_an_alarm_flag_in_a_disarmed_area_is_taken_as_memory()
    {
        var panel = new LoggingPanel();
        panel.Condition[21] = 0x40;
        var session = new BoschPanelSession(new Mode2Client(panel.Transport), panel.Layout, new ChangeTracker()) { LogRetryDelay = TimeSpan.Zero };

        await session.RefreshAsync(Start, None);

        Assert.Equal(PointStatus.Normal, session.Areas[1].Points.Single().Status);

        // In an armed area it is an alarm.
        var armed = new LoggingPanel();
        armed.Arm[2] = 0x01;
        armed.Condition[21] = 0x40;
        var other = new BoschPanelSession(new Mode2Client(armed.Transport), armed.Layout, new ChangeTracker()) { LogRetryDelay = TimeSpan.Zero };
        await other.RefreshAsync(Start, None);
        Assert.Equal(PointStatus.Alarm, other.Areas[1].Points.Single().Status);
    }

    [Fact]
    public async Task The_points_the_panel_still_remembers_are_listed_on_their_area_and_clearing_them_is_the_panels_clear_bells()
    {
        var (panel, session) = await LoggedInAsync();
        panel.Arm[2] = 0x01;
        await session.ApplyAsync(new[] { AreaNow(2, 0x01) }, Start.AddSeconds(5), None);
        panel.Condition[21] = 0x40;
        await session.ApplyAsync(new[] { new byte[] { 0x07, 0x01, 0x00, 0x15, 0x03 } }, Start.AddSeconds(10), None);
        Assert.False(session.Areas[1].HasAlarmMemory);

        panel.Arm[2] = 0x04;
        await session.ApplyAsync(new[] { AreaNow(2, 0x04) }, Start.AddSeconds(30), None);
        Assert.Equal(new[] { 21 }, session.Areas[1].AlarmMemoryPoints);
        Assert.False(session.Areas[0].HasAlarmMemory);

        // Cleared at the panel: the flag goes, and so does the memory.
        panel.Condition[21] = 0x00;
        await session.ApplyAsync(new[] { new byte[] { 0x07, 0x01, 0x00, 0x15, 0x03 } }, Start.AddSeconds(40), None);
        Assert.False(session.Areas[1].HasAlarmMemory);

        var sent = new ScriptedPanel((_, _) => Ack());
        PanelReply reply = await BoschPanelCommands.SendAsync(new Mode2Client(sent), new PanelRequest(Guid.NewGuid(), PanelAction.ClearAlarmMemory, new[] { 2, 3 }, Array.Empty<int>()), None);
        Assert.True(reply.Succeeded);
        Assert.Equal("7E:01-00-02-00-03", sent.Sent.Select(s => s.Command.ToString("X2") + ":" + BitConverter.ToString(s.Data)).Single());
    }
}