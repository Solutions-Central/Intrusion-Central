using System.Text;
using XpIntrusion.Core.Model;
using XpIntrusion.Drivers.Bosch;

namespace XpIntrusion.Core.Tests;

public class Mode2Tests
{
    /// <summary>Stands in for a panel: answers each command from a script and remembers what was sent.</summary>
    private sealed class FakePanel : IMode2Transport
    {
        private readonly Func<byte, byte[], Mode2Response> _answer;

        public FakePanel(Func<byte, byte[], Mode2Response> answer) => _answer = answer;

        public List<(byte Command, byte[] Data)> Sent { get; } = new();

        public Task<Mode2Response> SendAsync(byte command, byte[] data, CancellationToken cancellationToken)
        {
            Sent.Add((command, (byte[])data.Clone()));
            return Task.FromResult(_answer(command, data));
        }

        public void Dispose()
        {
        }
    }

    private static Mode2Response Data(params byte[] bytes) => new(Mode2ResponseKind.Data, bytes, 0);

    private static Mode2Response Refused(byte code) => new(Mode2ResponseKind.Nak, Array.Empty<byte>(), code);

    private static readonly CancellationToken None = CancellationToken.None;

    [Fact]
    public void A_command_is_framed_as_protocol_length_command_data()
    {
        Assert.Equal(new byte[] { 0x01, 0x01, 0x24 }, Mode2Frame.Encode(0x24, Array.Empty<byte>()));
        Assert.Equal(new byte[] { 0x01, 0x03, 0x36, 0x00, 0x02 }, Mode2Frame.Encode(0x36, new byte[] { 0x00, 0x02 }));
    }

    [Fact]
    public void Replies_are_told_apart_by_their_first_byte()
    {
        Assert.Equal(Mode2ResponseKind.Ack, Mode2Frame.Decode(new byte[] { 0xFC, 0x00 }).Kind);

        var refused = Mode2Frame.Decode(new byte[] { 0xFD, 0x06 });
        Assert.Equal(Mode2ResponseKind.Nak, refused.Kind);
        Assert.Equal(0x06, refused.Code);

        var data = Mode2Frame.Decode(new byte[] { 0xFE, 0x11, 0x22 });
        Assert.Equal(Mode2ResponseKind.Data, data.Kind);
        Assert.Equal(new byte[] { 0x11, 0x22 }, data.Data);

        Assert.Throws<Mode2Exception>(() => Mode2Frame.Decode(new byte[] { 0x42 }));
    }

    [Fact]
    public void A_bit_mask_counts_from_the_top_bit_of_the_first_byte()
    {
        Assert.Equal(new[] { 1 }, Mode2Frame.MaskToNumbers(new byte[] { 0x80 }));
        Assert.Equal(new[] { 9, 10 }, Mode2Frame.MaskToNumbers(new byte[] { 0x00, 0xC0 }));
        Assert.Equal(new[] { 8, 16 }, Mode2Frame.MaskToNumbers(new byte[] { 0x01, 0x01 }));
    }

    [Fact]
    public async Task Identify_reads_the_model_and_protocol_version()
    {
        var panel = new FakePanel((_, _) => Data(0xA7, 3, 11, 0, 0, 5, 239, 0, 0, 2, 22, 0, 0, 0x02));

        var id = await new Mode2Client(panel).IdentifyAsync(None);

        Assert.Equal("B9512G", id.ModelName);
        Assert.Equal(PanelModel.B9512G, id.Model);
        Assert.Equal(new Version(5, 239, 0), id.IntegrationProtocol);
        Assert.True(id.AutomationConnectionsInUse);
        Assert.Equal(0x01, panel.Sent[0].Command);
    }

    [Theory]
    [InlineData(0x01, LoginResult.Authorized)]
    [InlineData(0x00, LoginResult.WrongPasscode)]
    [InlineData(0x02, LoginResult.AllConnectionsInUse)]
    public async Task Sign_in_sends_the_automation_user_type_and_reads_the_result(byte reply, LoginResult expected)
    {
        var panel = new FakePanel((_, _) => Data(reply));

        var result = await new Mode2Client(panel).SignInAsync("letmein1", None);

        Assert.Equal(expected, result);
        Assert.Equal(0x06, panel.Sent[0].Command);
        Assert.Equal(new byte[] { 0x01 }.Concat(Encoding.ASCII.GetBytes("letmein1")).Append((byte)0).ToArray(), panel.Sent[0].Data);
    }

    [Fact]
    public async Task A_passcode_of_the_wrong_length_is_never_sent()
    {
        var panel = new FakePanel((_, _) => Data(0x01));

        await Assert.ThrowsAsync<ArgumentException>(() => new Mode2Client(panel).SignInAsync("short", None));

        Assert.Empty(panel.Sent);
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData("", false)]
    [InlineData("12345", false)]
    [InlineData("123456", true)]
    [InlineData("pass code with spaces", true)]
    [InlineData("123456789012345678901234", true)]
    [InlineData("1234567890123456789012345", false)]
    public void A_passcode_is_usable_only_at_six_to_twenty_four_characters(string? passcode, bool expected)
    {
        Assert.Equal(expected, Mode2Client.IsValidPasscode(passcode));
    }

    [Fact]
    public async Task A_full_length_passcode_is_sent_without_a_terminator()
    {
        var panel = new FakePanel((_, _) => Data(0x01));
        string passcode = new string('x', 24);

        await new Mode2Client(panel).SignInAsync(passcode, None);

        Assert.Equal(new byte[] { 0x01 }.Concat(Encoding.ASCII.GetBytes(passcode)).ToArray(), panel.Sent[0].Data);
    }

    [Fact]
    public async Task A_feed_given_an_unusable_passcode_stops_without_contacting_the_panel()
    {
        // 192.0.2.1 is a documentation-only address: if the feed tried to connect, this would not finish in time.
        var settings = new BoschPanelSettings { Name = "Test", Host = "192.0.2.1" };
        using var feed = new BoschSiteFeed(settings, () => "1234");
        var stopped = new TaskCompletionSource<SiteSnapshot>(TaskCreationOptions.RunContinuationsAsynchronously);
        feed.Changed += (_, snapshot) => stopped.TrySetResult(snapshot);

        feed.Start();
        var snapshot = await stopped.Task.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(ConnectionState.Offline, snapshot.Panels[0].Connection);
        Assert.True(feed.PasscodeRejected);
        Assert.Contains("6 to 24", feed.LastError);
    }

    [Fact]
    public async Task A_refusal_from_the_panel_becomes_an_error_that_names_the_reason()
    {
        var panel = new FakePanel((_, _) => Refused(0x06));

        var ex = await Assert.ThrowsAsync<Mode2RefusedException>(() => new Mode2Client(panel).GetConfiguredAreasAsync(None));

        Assert.Equal(0x24, ex.Command);
        Assert.Contains("no authority", ex.Message);
    }

    [Fact]
    public async Task Area_status_is_read_as_number_and_code_pairs()
    {
        var panel = new FakePanel((_, _) => Data(0x00, 0x01, 0x04, 0x00, 0x02, 0x03));

        var status = await new Mode2Client(panel).GetAreaStatusAsync(new[] { 1, 2 }, None);

        Assert.Equal(0x04, status[1]);
        Assert.Equal(0x03, status[2]);
        Assert.Equal(new byte[] { 0x00, 0x01, 0x00, 0x02 }, panel.Sent[0].Data);
    }

    [Fact]
    public async Task Names_are_read_in_batches_until_the_panel_has_no_more()
    {
        byte[] Batch(params (int Number, string Text)[] items) =>
            items.SelectMany(i => new[] { (byte)(i.Number >> 8), (byte)i.Number }.Concat(Encoding.UTF8.GetBytes(i.Text)).Append((byte)0)).ToArray();

        var panel = new FakePanel((_, data) =>
        {
            int from = (data[0] << 8) | data[1];
            return from == 0 ? Data(Batch((1, "Lobby"), (2, "Warehouse"))) : from == 2 ? Data(Batch((3, "Server Room"))) : Data();
        });

        var names = await new Mode2Client(panel).GetAreaNamesAsync(None);

        Assert.Equal(3, names.Count);
        Assert.Equal("Warehouse", names[2]);
        Assert.Equal("Server Room", names[3]);
        Assert.Equal(3, panel.Sent.Count);
    }

    [Fact]
    public async Task Point_readings_carry_area_and_alarm_trouble_bypass_flags()
    {
        // Point 14 open and in alarm in area 2; point 15 normal circuit but bypassed; point 16 at rest.
        var panel = new FakePanel((_, _) => Data(
            0x00, 14, 0x02, 0x01, 0x05, 0x40,
            0x00, 15, 0x03, 0x01, 0x05, 0x02,
            0x00, 16, 0x03, 0x81, 0x07, 0x00));

        var readings = await new Mode2Client(panel).GetPointReadingsAsync(new[] { 14, 15, 16 }, None);

        Assert.Equal(new[] { PointStatus.Alarm, PointStatus.Bypassed, PointStatus.Normal }, readings.Select(BoschPanelReader.ToPointStatus).ToArray());
        Assert.All(readings, r => Assert.Equal(2, r.Area));
        Assert.Equal(0x59, panel.Sent[0].Command);
    }

    [Fact]
    public void A_point_record_carries_its_area_bypassable_flag_and_profile()
    {
        // Same layout a real B9512G returned: the area byte is zero based and its top bit means "cannot be bypassed".
        var readings = Mode2Client.ParseExtendedReadings(new byte[] { 0x00, 11, 0x03, 0x00, 0x08, 0x00, 0x00, 81, 0x03, 0x80, 0x04, 0x00, 0x00, 15, 0x02, 0x03, 0x1E, 0x00 }, new[] { 11, 81, 15 });

        Assert.Equal((1, true, 8), (readings[0].Area, readings[0].Bypassable, (int)readings[0].ProfileCode));
        Assert.Equal((1, false, 4), (readings[1].Area, readings[1].Bypassable, (int)readings[1].ProfileCode));
        Assert.Equal(4, readings[2].Area);
        Assert.Equal(new[] { PointStatus.Normal, PointStatus.Normal, PointStatus.Faulted }, readings.Select(BoschPanelReader.ToPointStatus).ToArray());
    }

    [Fact]
    public void A_point_reply_of_an_unexpected_size_is_rejected_rather_than_guessed_at()
    {
        Assert.Throws<Mode2Exception>(() => Mode2Client.ParseExtendedReadings(new byte[] { 0x00, 14, 0x02, 0x01, 0x40 }, new[] { 14 }));
    }

    [Fact]
    public async Task Older_panels_fall_back_to_circuit_state_only()
    {
        var panel = new FakePanel((command, _) => command == 0x59 ? Refused(0x07) : Data(0x00, 14, 0x02, 0x00, 15, 0x03));

        var readings = await new Mode2Client(panel).GetPointReadingsAsync(new[] { 14, 15 }, None);

        Assert.Equal(new byte[] { 0x59, 0x38 }, panel.Sent.Select(s => s.Command).ToArray());
        Assert.Equal(new[] { PointStatus.Faulted, PointStatus.Normal }, readings.Select(BoschPanelReader.ToPointStatus).ToArray());
    }

    [Theory]
    [InlineData(0x01, ArmState.AllOn)]
    [InlineData(0x07, ArmState.AllOn)]
    [InlineData(0x09, ArmState.AllOn)]
    [InlineData(0x03, ArmState.PartOn)]
    [InlineData(0x08, ArmState.PartOn)]
    [InlineData(0x04, ArmState.Disarmed)]
    [InlineData(0x00, ArmState.Disarmed)]
    public void Arming_codes_map_to_the_three_states_the_screens_show(byte code, ArmState expected)
    {
        Assert.Equal(expected, BoschPanelReader.ToArmState(code));
    }

    [Fact]
    public void A_missing_or_troubled_point_reads_as_trouble()
    {
        Assert.Equal(PointStatus.Trouble, BoschPanelReader.ToPointStatus(new PointReading(1, 4, 1, true, 0, true, 0)));
        Assert.Equal(PointStatus.Trouble, BoschPanelReader.ToPointStatus(new PointReading(1, 3, 1, true, 0, true, 0x10)));
    }

    [Fact]
    public void The_time_of_a_change_is_unknown_until_a_change_is_seen()
    {
        var tracker = new ChangeTracker();
        var t1 = new DateTimeOffset(2026, 11, 13, 9, 0, 0, TimeSpan.Zero);

        Assert.Null(tracker.Since("p14", 0, t1));
        Assert.Null(tracker.Since("p14", 0, t1.AddSeconds(3)));
        Assert.Equal(t1.AddSeconds(6), tracker.Since("p14", 4, t1.AddSeconds(6)));
        Assert.Equal(t1.AddSeconds(6), tracker.Since("p14", 4, t1.AddSeconds(9)));
    }

    [Fact]
    public void An_open_point_only_needs_attention_while_its_area_is_armed()
    {
        var now = DateTimeOffset.Now;
        AreaState Area(int number, ArmState arm) => new(number, "Area " + number, arm, 1,
            new[] { new PointState(number, "Door " + number, PointKind.DoorContact, PointStatus.Faulted, null) }, null);

        var panel = new PanelState(Guid.NewGuid(), "Panel", PanelModel.B9512G, ConnectionState.Online, new[] { Area(1, ArmState.Disarmed), Area(2, ArmState.AllOn) });
        var summary = SiteSummary.From(new SiteSnapshot(new[] { panel }, now, false));

        var item = Assert.Single(summary.OtherAttention);
        Assert.Equal("Door 2", item.PointName);
        Assert.Null(item.Since);
    }
}
