using System.Security.Authentication;
using System.Threading.Channels;
using XpIntrusion.Core.Model;
using XpIntrusion.Drivers.Bosch;

namespace XpIntrusion.Core.Tests;

/// <summary>Changes the panel announces by itself, and the commands that change the panel.</summary>
public class Mode2LiveTests
{
    private static readonly CancellationToken None = CancellationToken.None;

    private static Mode2Response Ack() => new(Mode2ResponseKind.Ack, Array.Empty<byte>(), 0);

    private static Mode2Response Data(params byte[] bytes) => new(Mode2ResponseKind.Data, bytes, 0);

    private static Mode2Response Refused(byte code) => new(Mode2ResponseKind.Nak, Array.Empty<byte>(), code);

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

    /// <summary>Stands in for the encrypted stream: the test decides what the panel sends and when.</summary>
    private sealed class PanelStream : Stream
    {
        private readonly Channel<byte[]> _toClient = Channel.CreateUnbounded<byte[]>();
        private byte[] _current = Array.Empty<byte>();
        private int _position;

        /// <summary>Given a frame the client wrote, the chunks the panel sends back.</summary>
        public Func<byte[], IEnumerable<byte[]>>? OnCommand { get; set; }

        public void Send(params byte[] bytes) => _toClient.Writer.TryWrite(bytes);

        public void HangUp() => _toClient.Writer.TryComplete();

        public override async Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        {
            if (_position >= _current.Length)
            {
                if (!await _toClient.Reader.WaitToReadAsync(cancellationToken)) return 0;
                _toClient.Reader.TryRead(out byte[]? next);
                _current = next ?? Array.Empty<byte>();
                _position = 0;
            }

            int n = Math.Min(count, _current.Length - _position);
            Buffer.BlockCopy(_current, _position, buffer, offset, n);
            _position += n;
            return n;
        }

        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        {
            byte[] frame = buffer.AsSpan(offset, count).ToArray();
            if (OnCommand != null)
            {
                foreach (byte[] chunk in OnCommand(frame)) Send(chunk);
            }

            return Task.CompletedTask;
        }

        protected override void Dispose(bool disposing)
        {
            HangUp();
            base.Dispose(disposing);
        }

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => true;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override void Flush()
        {
        }

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    private static Mode2Connection Connect(PanelStream stream, double timeoutSeconds = 5)
    {
        var connection = new Mode2Connection(stream, null, string.Empty, SslProtocols.Tls12, TimeSpan.FromSeconds(timeoutSeconds));
        connection.StartReading();
        return connection;
    }

    // ---- telling the panel's own messages apart from replies ----

    [Fact]
    public async Task A_message_from_the_panel_around_a_reply_is_not_mistaken_for_the_reply()
    {
        // What the panel does for its test command: a message, the reply, then another message.
        // Sent one byte at a time, as a slow network might deliver it.
        byte[] wire =
        {
            0x02, 0x00, 0x05, 0x04, 0x01, 0x00, 0x02, 0x01,
            0x01, 0x02, 0xFC, 0x00,
            0x02, 0x00, 0x02, 0x00, 0x00,
        };
        var stream = new PanelStream { OnCommand = _ => wire.Select(b => new[] { b }) };
        using var connection = Connect(stream);
        var messages = new List<byte[]>();
        var both = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        connection.StatusReceived += (_, message) =>
        {
            messages.Add(message);
            if (messages.Count == 2) both.TrySetResult();
        };

        Mode2Response reply = await connection.SendAsync(0xC5, Array.Empty<byte>(), None);
        await both.Task.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(Mode2ResponseKind.Ack, reply.Kind);
        Assert.Equal(new byte[] { 0x04, 0x01, 0x00, 0x02, 0x01 }, messages[0]);
        Assert.Equal(new byte[] { 0x00, 0x00 }, messages[1]);
    }

    [Fact]
    public async Task A_message_arrives_while_no_command_is_in_progress()
    {
        var stream = new PanelStream();
        using var connection = Connect(stream);
        var received = new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously);
        connection.StatusReceived += (_, message) => received.TrySetResult(message);

        stream.Send(0x02, 0x00, 0x05, 0x07, 0x01, 0x00, 0x0E, 0x02);

        Assert.Equal(new byte[] { 0x07, 0x01, 0x00, 0x0E, 0x02 }, await received.Task.WaitAsync(TimeSpan.FromSeconds(5)));
    }

    [Fact]
    public async Task A_connection_the_panel_ends_is_reported_and_fails_the_next_command_with_the_reason()
    {
        var stream = new PanelStream();
        using var connection = Connect(stream);
        var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        connection.Closed += (_, _) => closed.TrySetResult();

        stream.HangUp();
        await closed.Task.WaitAsync(TimeSpan.FromSeconds(5));

        var ex = await Assert.ThrowsAsync<Mode2Exception>(() => connection.SendAsync(0x24, Array.Empty<byte>(), None));
        Assert.Contains("closed the connection", ex.Message);
    }

    [Fact]
    public async Task A_command_the_panel_never_answers_times_out()
    {
        using var connection = Connect(new PanelStream(), timeoutSeconds: 0.2);

        var ex = await Assert.ThrowsAsync<Mode2Exception>(() => connection.SendAsync(0x24, Array.Empty<byte>(), None));

        Assert.Contains("did not reply in time", ex.Message);
    }

    // ---- reading a change message ----

    [Fact]
    public void A_change_message_is_split_into_its_kinds_and_entries()
    {
        byte[] message =
        {
            0x04, 0x02, 0x00, 0x01, 0x01, 0x00, 0x03, 0x04, // two areas
            0x07, 0x01, 0x00, 0x0E, 0x02,                   // one point
            0x00, 0x00,                                     // "still here"
        };

        var items = Mode2Status.Parse(message, out bool complete);

        Assert.True(complete);
        Assert.Equal(new byte[] { Mode2StatusType.AreaOnOff, Mode2StatusType.Point, Mode2StatusType.Confidence }, items.Select(i => i.Type).ToArray());
        Assert.Equal(new byte[] { 0x00, 0x03, 0x04 }, items[0].Entries[1]);
        Assert.Equal(new byte[] { 0x00, 0x0E, 0x02 }, Assert.Single(items[1].Entries));
        Assert.Empty(items[2].Entries);
    }

    [Fact]
    public void A_log_entry_of_any_length_is_stepped_over_to_reach_what_follows()
    {
        var message = new List<byte> { 0x02, 0x01 };
        message.AddRange(new byte[23]);
        message.AddRange(new byte[] { 0x00, 0x03, (byte)'A', (byte)'B', (byte)'C' });
        message.AddRange(new byte[] { 0x04, 0x01, 0x00, 0x02, 0x04 });

        var items = Mode2Status.Parse(message.ToArray(), out bool complete);

        Assert.True(complete);
        Assert.Equal(28, items[0].Entries[0].Length);
        Assert.Equal(new byte[] { 0x00, 0x02, 0x04 }, Assert.Single(items[1].Entries));
    }

    [Theory]
    [InlineData(new byte[] { 0x07, 0x02, 0x00, 0x0E, 0x02, 0x00 })] // cut short
    [InlineData(new byte[] { 0x63, 0x01, 0xAA })]                   // a kind this version does not know
    [InlineData(new byte[] { 0x07 })]
    public void A_message_that_cannot_be_read_to_its_end_says_so(byte[] message)
    {
        Mode2Status.Parse(message, out bool complete);

        Assert.False(complete);
    }

    [Fact]
    public async Task The_inbox_wakes_a_waiting_loop_and_hands_over_what_arrived()
    {
        var inbox = new StatusInbox();
        Task wait = inbox.WaitAsync(TimeSpan.FromSeconds(5), None);

        inbox.Add(new byte[] { 1 });
        inbox.Add(new byte[] { 2 });
        await wait.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(2, inbox.Drain().Count);
        Assert.Empty(inbox.Drain());
        Assert.False(inbox.ConnectionLost);
    }

    // ---- asking the panel to announce changes ----

    [Fact]
    public async Task A_current_panel_is_asked_to_announce_area_point_output_and_door_changes()
    {
        var panel = new FakePanel((_, _) => Ack());

        bool live = await new Mode2Client(panel).SubscribeToChangesAsync(new Version(5, 239, 0), None);

        Assert.True(live);
        var sent = Assert.Single(panel.Sent);
        Assert.Equal(0x5F, sent.Command);
        // Area on and off, outputs, points, doors, and the fuller point state.
        Assert.Equal(new byte[] { 0x03, 0, 0, 0, 0, 1, 0, 1, 1, 1, 0, 0, 0, 1 }, sent.Data);
    }

    [Fact]
    public async Task A_panel_that_refuses_the_longer_request_is_asked_with_the_shorter_one()
    {
        var panel = new FakePanel((_, data) => data[0] == 0x03 ? Refused(0x0E) : Ack());

        bool live = await new Mode2Client(panel).SubscribeToChangesAsync(new Version(5, 239, 0), None);

        Assert.True(live);
        Assert.Equal(new byte[] { 0x01, 0, 0, 0, 0, 1, 0, 1, 1, 1, 0 }, panel.Sent[1].Data);
    }

    [Fact]
    public async Task An_older_panel_is_only_asked_with_the_shorter_request()
    {
        var panel = new FakePanel((_, _) => Ack());

        await new Mode2Client(panel).SubscribeToChangesAsync(new Version(5, 100, 0), None);

        Assert.Equal(0x01, Assert.Single(panel.Sent).Data[0]);
    }

    [Fact]
    public async Task A_panel_that_will_not_announce_changes_is_reported_not_treated_as_an_error()
    {
        var panel = new FakePanel((_, _) => Refused(0x06));

        Assert.False(await new Mode2Client(panel).SubscribeToChangesAsync(new Version(5, 100, 0), None));
    }

    // ---- keeping a panel's state current from change messages ----

    /// <summary>A panel with areas 1 (points 11, 12) and 2 (point 21), whose point states the test can change.</summary>
    private sealed class LivePanel
    {
        public Dictionary<int, (byte Circuit, byte Condition)> Points { get; } = new()
        {
            [11] = (0x03, 0x00),
            [12] = (0x03, 0x00),
            [21] = (0x03, 0x00),
        };

        public FakePanel Transport { get; }

        /// <summary>The mask of areas the panel calls not ready to arm, or null for a panel that does not know the question.</summary>
        public byte[]? NotReady { get; set; } = { 0x00 };

        public PanelLayout Layout { get; } = new(
            new[] { 1, 2 },
            new Dictionary<int, string> { [1] = "Office", [2] = "Warehouse" },
            new Dictionary<int, IReadOnlyList<int>> { [1] = new[] { 11, 12 }, [2] = new[] { 21 } },
            new Dictionary<int, string> { [11] = "Front Door", [12] = "Lobby Motion", [21] = "Dock Door" });

        public LivePanel()
        {
            Transport = new FakePanel((command, data) =>
            {
                if (command == 0x26) return Data(0x00, 0x01, 0x04, 0x00, 0x02, 0x04);
                if (command == 0x28) return NotReady == null ? Refused(0x03) : Data(NotReady);

                // This panel does not give its log, so nothing here is asked for it a second time.
                if (command == 0x63 || command == 0x20) return Refused(0x03);

                // 0x59: a format byte, then the point numbers asked for.
                var reply = new List<byte>();
                for (int i = 1; i + 1 < data.Length; i += 2)
                {
                    int number = (data[i] << 8) | data[i + 1];
                    var state = Points[number];
                    reply.AddRange(new byte[] { data[i], data[i + 1], state.Circuit, (byte)(number < 20 ? 0 : 1), 0x05, state.Condition });
                }

                return Data(reply.ToArray());
            });
        }
    }

    private static readonly DateTimeOffset Start = new(2026, 11, 13, 9, 0, 0, TimeSpan.Zero);

    private static async Task<(LivePanel Panel, BoschPanelSession Session)> SignedInAsync()
    {
        var panel = new LivePanel();
        var session = new BoschPanelSession(new Mode2Client(panel.Transport), panel.Layout, new ChangeTracker());
        await session.RefreshAsync(Start, None);
        panel.Transport.Sent.Clear();
        return (panel, session);
    }

    [Fact]
    public async Task An_announced_arming_change_is_taken_as_sent_without_asking_the_panel_again()
    {
        var (panel, session) = await SignedInAsync();

        bool changed = await session.ApplyAsync(new[] { new byte[] { 0x04, 0x01, 0x00, 0x02, 0x01 } }, Start.AddSeconds(40), None);

        Assert.True(changed);
        Assert.Equal(ArmState.Disarmed, session.Areas[0].ArmState);
        Assert.Equal(ArmState.AllOn, session.Areas[1].ArmState);
        Assert.Equal(Start.AddSeconds(40), session.Areas[1].LastChange);

        // Nothing is read again but which areas are ready to arm, which an area arming can change.
        Assert.Equal((byte)0x28, Assert.Single(panel.Transport.Sent).Command);
    }

    [Fact]
    public async Task The_panel_is_asked_which_areas_are_not_ready_to_arm_and_its_word_is_taken()
    {
        var panel = new LivePanel { NotReady = new byte[] { 0x40 } };      // area 2
        var session = new BoschPanelSession(new Mode2Client(panel.Transport), panel.Layout, new ChangeTracker());

        await session.RefreshAsync(Start, None);

        Assert.Equal((true, false), (session.Areas[0].ReadyToArm, session.Areas[1].ReadyToArm));

        // The door is closed: the panel says so when a point changes, and the area is ready.
        panel.NotReady = new byte[] { 0x00 };
        await session.ApplyAsync(new[] { new byte[] { 0x07, 0x01, 0x00, 0x15, 0x03 } }, Start.AddSeconds(5), None);
        Assert.Equal(true, session.Areas[1].ReadyToArm);

        // An area that is armed is not said to be ready or not: the question is about arming it.
        await session.ApplyAsync(new[] { new byte[] { 0x04, 0x01, 0x00, 0x02, 0x01 } }, Start.AddSeconds(9), None);
        Assert.Null(session.Areas[1].ReadyToArm);
        Assert.Equal(true, session.Areas[0].ReadyToArm);
    }

    [Fact]
    public async Task A_panel_that_does_not_know_the_question_is_not_asked_again_and_nothing_is_said_about_readiness()
    {
        var panel = new LivePanel { NotReady = null };
        var session = new BoschPanelSession(new Mode2Client(panel.Transport), panel.Layout, new ChangeTracker());

        await session.RefreshAsync(Start, None);
        await session.RefreshAsync(Start.AddSeconds(30), None);
        await session.ApplyAsync(new[] { new byte[] { 0x04, 0x01, 0x00, 0x02, 0x01 } }, Start.AddSeconds(40), None);

        Assert.All(session.Areas, a => Assert.Null(a.ReadyToArm));
        Assert.Single(panel.Transport.Sent, s => s.Command == 0x28);
        Assert.Equal(ArmState.AllOn, session.Areas[1].ArmState);
    }

    [Fact]
    public async Task An_announced_point_change_makes_only_that_point_be_read_again()
    {
        var (panel, session) = await SignedInAsync();
        panel.Points[21] = (0x02, 0x40);

        // Announced twice, in both the short and the long form, as a current panel does.
        var messages = new[]
        {
            new byte[] { 0x07, 0x01, 0x00, 0x15, 0x02 },
            new byte[] { 0x0C, 0x01, 0x00, 0x15, 0x02, 0x00, 0x02, 0x01, 0x05, 0x00, 0x40, 0x00 },
        };
        bool changed = await session.ApplyAsync(messages, Start.AddSeconds(5), None);

        Assert.True(changed);
        var sent = Assert.Single(panel.Transport.Sent, s => s.Command != 0x28);
        Assert.Equal(0x59, sent.Command);
        Assert.Equal(new byte[] { 0x02, 0x00, 0x15 }, sent.Data);

        PointState dock = Assert.Single(session.Areas[1].Points);
        Assert.Equal(PointStatus.Alarm, dock.Status);
        Assert.Equal(Start.AddSeconds(5), dock.LastChange);
        Assert.All(session.Areas[0].Points, p => Assert.Equal(PointStatus.Normal, p.Status));
    }

    [Fact]
    public async Task Messages_about_things_this_plugin_does_not_show_change_nothing()
    {
        var (panel, session) = await SignedInAsync();

        // A point in no configured area, an output, and a "still here" message.
        var messages = new[] { new byte[] { 0x07, 0x01, 0x01, 0x00, 0x02 }, new byte[] { 0x06, 0x01, 0x00, 0x03, 0x01 }, new byte[] { 0x00, 0x00 } };

        Assert.False(await session.ApplyAsync(messages, Start.AddSeconds(5), None));
        Assert.Empty(panel.Transport.Sent);
    }

    [Fact]
    public async Task A_message_that_cannot_be_fully_read_makes_everything_be_read_again()
    {
        var (panel, session) = await SignedInAsync();
        panel.Points[11] = (0x02, 0x00);

        bool changed = await session.ApplyAsync(new[] { new byte[] { 0x63, 0x01, 0xAA } }, Start.AddSeconds(5), None);

        Assert.True(changed);
        Assert.Contains(panel.Transport.Sent, s => s.Command == 0x26);
        Assert.Equal(PointStatus.Faulted, session.Areas[0].Points[0].Status);
    }

    // ---- commands that change the panel ----

    [Fact]
    public async Task Arming_sends_the_arming_type_and_a_mask_of_the_areas()
    {
        var panel = new FakePanel((_, _) => Ack());

        await new Mode2Client(panel).ArmAreasAsync(ArmCommand.AllOnDelay, new[] { 2 }, force: false, None);

        var sent = Assert.Single(panel.Sent);
        Assert.Equal(0x27, sent.Command);
        Assert.Equal(new byte[] { 0x03, 0x40 }, sent.Data);
    }

    [Fact]
    public async Task Areas_beyond_the_first_eight_extend_the_mask()
    {
        var panel = new FakePanel((_, _) => Ack());

        await new Mode2Client(panel).ArmAreasAsync(ArmCommand.Disarm, new[] { 1, 9 }, force: false, None);

        Assert.Equal(new byte[] { 0x01, 0x80, 0x80 }, panel.Sent[0].Data);
    }

    [Theory]
    [InlineData(ArmCommand.Disarm, false, 0x01)]
    [InlineData(ArmCommand.Disarm, true, 0x01)]
    [InlineData(ArmCommand.AllOnInstant, false, 0x02)]
    [InlineData(ArmCommand.AllOnDelay, false, 0x03)]
    [InlineData(ArmCommand.PartOnInstant, false, 0x04)]
    [InlineData(ArmCommand.PartOnDelay, false, 0x05)]
    [InlineData(ArmCommand.AllOnDelay, true, 0x06)]
    [InlineData(ArmCommand.AllOnInstant, true, 0x07)]
    [InlineData(ArmCommand.PartOnDelay, true, 0x08)]
    [InlineData(ArmCommand.PartOnInstant, true, 0x09)]
    public void Each_arming_choice_has_its_own_code(ArmCommand command, bool force, byte expected)
    {
        Assert.Equal(expected, Mode2Client.ArmingType(command, force));
    }

    [Fact]
    public async Task A_refusal_to_arm_says_why()
    {
        var panel = new FakePanel((_, _) => Refused(0x08));

        var ex = await Assert.ThrowsAsync<Mode2RefusedException>(() => new Mode2Client(panel).ArmAreasAsync(ArmCommand.AllOnDelay, new[] { 1 }, force: false, None));

        Assert.Contains("cannot arm", ex.Message);
    }

    [Fact]
    public async Task A_panel_that_cannot_arm_is_reported_as_not_ready_so_the_points_can_be_shown()
    {
        var panel = new FakePanel((_, _) => Refused(0x08));
        var request = new XpIntrusion.Core.Feed.PanelRequest(Guid.NewGuid(), XpIntrusion.Core.Feed.PanelAction.AllOnDelay, new[] { 2 }, Array.Empty<int>());

        XpIntrusion.Core.Feed.PanelReply reply = await BoschPanelCommands.SendAsync(new Mode2Client(panel), request, None);

        Assert.Equal((false, true, "The panel would not arm. A point in the area is open or bypassed."), (reply.Succeeded, reply.NotReady, reply.Message));

        // The ordinary way of arming was asked for: nothing is bypassed unless an operator asks.
        Assert.Equal(new byte[] { 0x03, 0x40 }, Assert.Single(panel.Sent).Data);
    }

    [Theory]
    [InlineData(XpIntrusion.Core.Feed.PanelAction.AllOnDelay, 0x06)]
    [InlineData(XpIntrusion.Core.Feed.PanelAction.AllOnInstant, 0x07)]
    [InlineData(XpIntrusion.Core.Feed.PanelAction.PartOnDelay, 0x08)]
    [InlineData(XpIntrusion.Core.Feed.PanelAction.PartOnInstant, 0x09)]
    public async Task Bypass_and_arm_uses_the_panels_own_way_of_arming_over_open_points(XpIntrusion.Core.Feed.PanelAction action, byte armingType)
    {
        var panel = new FakePanel((_, _) => Ack());
        var request = new XpIntrusion.Core.Feed.PanelRequest(Guid.NewGuid(), action, new[] { 2 }, Array.Empty<int>(), BypassOpen: true);

        XpIntrusion.Core.Feed.PanelReply reply = await BoschPanelCommands.SendAsync(new Mode2Client(panel), request, None);

        Assert.True(reply.Succeeded, reply.Message);
        var sent = Assert.Single(panel.Sent);
        Assert.Equal((byte)0x27, sent.Command);
        Assert.Equal(new byte[] { armingType, 0x40 }, sent.Data);
    }

    [Fact]
    public async Task Disarming_is_never_sent_as_bypassing_whatever_the_request_says()
    {
        var panel = new FakePanel((_, _) => Ack());
        var request = new XpIntrusion.Core.Feed.PanelRequest(Guid.NewGuid(), XpIntrusion.Core.Feed.PanelAction.Disarm, new[] { 2 }, Array.Empty<int>(), BypassOpen: true);

        await BoschPanelCommands.SendAsync(new Mode2Client(panel), request, None);

        Assert.Equal(new byte[] { 0x01, 0x40 }, Assert.Single(panel.Sent).Data);
    }

    [Fact]
    public async Task A_panel_that_will_not_arm_even_over_open_points_says_what_may_be_why()
    {
        var request = new XpIntrusion.Core.Feed.PanelRequest(Guid.NewGuid(), XpIntrusion.Core.Feed.PanelAction.AllOnDelay, new[] { 2 }, Array.Empty<int>(), BypassOpen: true);

        XpIntrusion.Core.Feed.PanelReply cannot = await BoschPanelCommands.SendAsync(new Mode2Client(new FakePanel((_, _) => Refused(0x08))), request, None);
        XpIntrusion.Core.Feed.PanelReply noAuthority = await BoschPanelCommands.SendAsync(new Mode2Client(new FakePanel((_, _) => Refused(0x06))), request, None);

        Assert.True(cannot.NotReady);
        Assert.StartsWith("The panel would not arm, even bypassing what is open.", cannot.Message);
        Assert.Contains("cannot be bypassed", cannot.Message);
        Assert.False(noAuthority.NotReady);
        Assert.Equal("The panel's automation user is not allowed to bypass points while arming. That is set on the panel.", noAuthority.Message);
    }

    [Fact]
    public async Task A_refusal_to_bypass_a_point_is_not_a_matter_of_the_area_being_ready()
    {
        var panel = new FakePanel((_, _) => Refused(0x08));
        var request = new XpIntrusion.Core.Feed.PanelRequest(Guid.NewGuid(), XpIntrusion.Core.Feed.PanelAction.Bypass, Array.Empty<int>(), new[] { 14 });

        XpIntrusion.Core.Feed.PanelReply reply = await BoschPanelCommands.SendAsync(new Mode2Client(panel), request, None);

        Assert.Equal((false, false), (reply.Succeeded, reply.NotReady));
    }

    [Fact]
    public async Task Arming_no_areas_or_an_impossible_area_is_refused_before_anything_is_sent()
    {
        var panel = new FakePanel((_, _) => Ack());
        var client = new Mode2Client(panel);

        await Assert.ThrowsAsync<ArgumentException>(() => client.ArmAreasAsync(ArmCommand.Disarm, Array.Empty<int>(), false, None));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => client.ArmAreasAsync(ArmCommand.Disarm, new[] { 0 }, false, None));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => client.ArmAreasAsync(ArmCommand.Disarm, new[] { 129 }, false, None));

        Assert.Empty(panel.Sent);
    }

    [Fact]
    public async Task Bypass_and_unbypass_send_the_point_numbers()
    {
        var panel = new FakePanel((_, _) => Ack());
        var client = new Mode2Client(panel);

        await client.BypassPointsAsync(new[] { 2, 300 }, None);
        await client.UnbypassPointsAsync(new[] { 2 }, None);

        Assert.Equal((byte)0x3A, panel.Sent[0].Command);
        Assert.Equal(new byte[] { 0x00, 0x02, 0x01, 0x2C }, panel.Sent[0].Data);
        Assert.Equal((byte)0x3B, panel.Sent[1].Command);
        Assert.Equal(new byte[] { 0x00, 0x02 }, panel.Sent[1].Data);
    }

    [Fact]
    public void A_mask_built_from_numbers_reads_back_as_the_same_numbers()
    {
        var numbers = new[] { 1, 8, 9, 32, 128 };

        Assert.Equal(numbers, Mode2Frame.MaskToNumbers(Mode2Frame.NumbersToMask(numbers)));
    }
}
