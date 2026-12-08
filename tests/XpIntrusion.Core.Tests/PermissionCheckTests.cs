using XpIntrusion.Core.Events;
using XpIntrusion.Core.Feed;
using XpIntrusion.Core.Link;
using XpIntrusion.Core.Model;

namespace XpIntrusion.Core.Tests;

/// <summary>
/// The Event Server checking for itself that whoever sent an action may do it: which permissions an
/// action needs, what each mode makes of the check's answer, and what that does to the action.
/// </summary>
public class PermissionCheckTests
{
    private static readonly DateTimeOffset T0 = new(2026, 11, 18, 14, 0, 0, TimeSpan.FromHours(-6));
    private static readonly Guid Panel = new("11111111-2222-3333-4444-555555555555");
    private static readonly int[] None = Array.Empty<int>();

    // ---- Which permissions an action needs ----

    [Theory]
    [InlineData(PanelAction.AllOnDelay, PanelPermissions.Arm)]
    [InlineData(PanelAction.AllOnInstant, PanelPermissions.Arm)]
    [InlineData(PanelAction.PartOnDelay, PanelPermissions.Arm)]
    [InlineData(PanelAction.PartOnInstant, PanelPermissions.Arm)]
    [InlineData(PanelAction.Disarm, PanelPermissions.Arm)]
    [InlineData(PanelAction.SilenceBells, PanelPermissions.Arm)]
    [InlineData(PanelAction.ResetSensors, PanelPermissions.Arm)]
    [InlineData(PanelAction.Bypass, PanelPermissions.Bypass)]
    [InlineData(PanelAction.Unbypass, PanelPermissions.Bypass)]
    [InlineData(PanelAction.OutputOn, PanelPermissions.Outputs)]
    [InlineData(PanelAction.OutputOff, PanelPermissions.Outputs)]
    [InlineData(PanelAction.DoorCycle, PanelPermissions.Doors)]
    [InlineData(PanelAction.DoorUnlock, PanelPermissions.Doors)]
    [InlineData(PanelAction.DoorLock, PanelPermissions.Doors)]
    [InlineData(PanelAction.DoorSecure, PanelPermissions.Doors)]
    [InlineData(PanelAction.DoorUnsecure, PanelPermissions.Doors)]
    public void Each_action_needs_the_one_permission_it_belongs_to(PanelAction action, string permission)
    {
        Assert.Equal(new[] { permission }, PanelPermissions.Needed(new PanelRequest(Panel, action, new[] { 1 }, new[] { 1 }, Outputs: new[] { 1 }, Doors: new[] { 1 })));
    }

    [Fact]
    public void Every_action_there_is_needs_some_permission()
    {
        foreach (PanelAction action in Enum.GetValues<PanelAction>())
        {
            Assert.NotEmpty(PanelPermissions.Needed(new PanelRequest(Panel, action, new[] { 1 }, new[] { 1 })));
        }
    }

    [Fact]
    public void Arming_over_open_points_needs_both_arming_and_bypassing_and_says_which_is_missing()
    {
        var over = new PanelRequest(Panel, PanelAction.AllOnDelay, new[] { 1 }, None, BypassOpen: true);

        Assert.Equal(new[] { PanelPermissions.Arm, PanelPermissions.Bypass }, PanelPermissions.Needed(over));
        Assert.StartsWith("Your XProtect role allows arming but not bypassing points.", PanelPermissions.Refusal(over, PanelPermissions.Bypass));
        Assert.StartsWith("Your XProtect role does not allow Arm and Disarm.", PanelPermissions.Refusal(over, PanelPermissions.Arm));

        // The word means nothing on a request that is not arming.
        Assert.Equal(new[] { PanelPermissions.Arm }, PanelPermissions.Needed(new PanelRequest(Panel, PanelAction.Disarm, new[] { 1 }, None, BypassOpen: true)));
        Assert.EndsWith("Nothing was sent.", PanelPermissions.Refusal(new PanelRequest(Panel, PanelAction.DoorUnlock, None, None, Doors: new[] { 1 }), PanelPermissions.Doors));
    }

    [Fact]
    public void The_permissions_are_named_as_the_management_client_lists_them_and_their_ids_never_change()
    {
        // Roles store these ids. A change here would take every granted permission away.
        Assert.Equal(("ARM_DISARM", "BYPASS_POINTS", "CONTROL_OUTPUTS", "CONTROL_DOORS"),
            (PanelPermissions.Arm, PanelPermissions.Bypass, PanelPermissions.Outputs, PanelPermissions.Doors));
        Assert.Equal(new[] { "Arm and Disarm", "Bypass Points", "Control Outputs", "Control Doors" },
            new[] { PanelPermissions.Arm, PanelPermissions.Bypass, PanelPermissions.Outputs, PanelPermissions.Doors }.Select(PanelPermissions.Name));
    }

    [Fact]
    public void Intrusions_own_permissions_are_declared_in_an_order_that_may_only_grow_at_the_end()
    {
        // XProtect refuses a change to the order of a permission list it already holds. This list is
        // what is registered: if it ever changes, it may only gain entries after the last one.
        Assert.Equal(new[]
        {
            ("ARM_DISARM", "Arm and Disarm"), ("BYPASS_POINTS", "Bypass Points"), ("CONTROL_OUTPUTS", "Control Outputs"), ("CONTROL_DOORS", "Control Doors"),
            ("CONFIGURE", "Configure"), ("GENERIC_READ", "Read"), ("GENERIC_WRITE", "Edit"), ("ADMIN_SECURITY", "Manage security"),
        }, PanelPermissions.Declared.Select(p => (p.Key, p.Value)));
        Assert.Equal("CONFIGURE", PanelPermissions.Configure);
        Assert.Equal("Configure", PanelPermissions.Name(PanelPermissions.Configure));

        // Every permission a request can need is one that is declared.
        foreach (PanelAction action in Enum.GetValues<PanelAction>())
        {
            Assert.All(PanelPermissions.Needed(new PanelRequest(Panel, action, new[] { 1 }, new[] { 1 }, BypassOpen: true)),
                needed => Assert.Contains(PanelPermissions.Declared, p => p.Key == needed));
        }
    }

    /// <summary>Answers the Configure question as it is told to.</summary>
    private sealed class ToldConfigure : ICommandAuthorizer, IConfigureAuthorizer
    {
        private readonly CommandVerdict _answer;

        public ToldConfigure(CommandVerdict answer) => _answer = answer;

        public int Asked { get; private set; }

        public CommandVerdict Check(LinkMessage message, PanelRequest request) => throw new InvalidOperationException("Not a panel action.");

        public string Identify(LinkMessage message) => string.Empty;

        public CommandVerdict MayConfigure(LinkMessage message)
        {
            Asked++;
            return _answer;
        }
    }

    [Theory]
    [InlineData(PermissionCheckMode.Observe)]
    [InlineData(PermissionCheckMode.Enforce)]
    [InlineData(PermissionCheckMode.Strict)]
    public void A_settings_change_is_made_only_when_the_role_allows_configure_whatever_the_mode(PermissionCheckMode mode)
    {
        var log = new List<string>();
        CommandDecision Ask(CommandVerdict verdict) =>
            new PermissionGate(new ToldConfigure(verdict), () => mode, (text, ex) => log.Add(text)).DecideConfigure(AnyMessage, "LAB\\alex", "cameras of point 14");

        CommandDecision allowed = Ask(CommandVerdict.Allowed("XP\\Alex Smith"));
        Assert.Equal((true, "XP\\Alex Smith"), (allowed.CarryOut, allowed.User));

        CommandDecision denied = Ask(CommandVerdict.Denied(PanelPermissions.ConfigureRefusal, "XP\\Alex Smith"));
        Assert.Equal((false, PanelPermissions.ConfigureRefusal), (denied.CarryOut, denied.Refusal));

        CommandDecision unknown = Ask(CommandVerdict.Unknown("The sender is not in XProtect's list of who is connected."));
        Assert.False(unknown.CarryOut);
        Assert.StartsWith("The Event Server could not check that your XProtect role allows changing Intrusion's settings", unknown.Refusal);

        Assert.Equal(3, log.Count);
        Assert.All(log, line => Assert.StartsWith("Settings check (" + mode.ToString().ToLowerInvariant() + "): cameras of point 14: ", line));
        Assert.DoesNotContain(log, line => line.Contains("Alex"));
    }

    [Fact]
    public void With_the_check_off_a_settings_change_goes_ahead_and_without_a_way_to_check_it_is_refused()
    {
        var off = new ToldConfigure(CommandVerdict.Denied("no"));
        Assert.True(new PermissionGate(off, () => PermissionCheckMode.Off).DecideConfigure(AnyMessage, "LAB\\alex", "x").CarryOut);
        Assert.Equal(0, off.Asked);

        // An authorizer that only checks panel actions cannot answer for settings: refused.
        CommandDecision cannot = new PermissionGate(new Told(CommandVerdict.Allowed()), () => PermissionCheckMode.Enforce).DecideConfigure(AnyMessage, "LAB\\alex", "x");
        Assert.False(cannot.CarryOut);
        Assert.Contains("cannot check the Configure permission", cannot.Refusal);
    }

    // ---- The mode ----

    [Theory]
    [InlineData("off", PermissionCheckMode.Off)]
    [InlineData("observe", PermissionCheckMode.Observe)]
    [InlineData("enforce", PermissionCheckMode.Enforce)]
    [InlineData("strict", PermissionCheckMode.Strict)]
    [InlineData("  Enforce \r\n", PermissionCheckMode.Enforce)]
    [InlineData("STRICT  until the audit", PermissionCheckMode.Strict)]
    [InlineData("", PermissionCheckMode.Observe)]
    [InlineData(null, PermissionCheckMode.Observe)]
    [InlineData("yes", PermissionCheckMode.Observe)]
    [InlineData("enforced", PermissionCheckMode.Observe)]
    public void The_mode_is_one_word_and_anything_else_is_only_observing(string? text, PermissionCheckMode expected)
    {
        Assert.Equal(expected, PermissionGate.ParseMode(text));
    }

    /// <summary>Answers what it is told to, and remembers that it was asked.</summary>
    private sealed class Told : ICommandAuthorizer
    {
        private readonly Func<LinkMessage, PanelRequest, CommandVerdict> _answer;

        public Told(Func<LinkMessage, PanelRequest, CommandVerdict> answer) => _answer = answer;

        public Told(CommandVerdict answer) : this((_, _) => answer)
        {
        }

        public int Asked { get; private set; }

        /// <summary>What <see cref="Identify"/> answers. Empty for a sender XProtect has no name for.</summary>
        public string Known { get; set; } = string.Empty;

        public CommandVerdict Check(LinkMessage message, PanelRequest request)
        {
            Asked++;
            return _answer(message, request);
        }

        public string Identify(LinkMessage message) => Known;
    }

    private static readonly LinkMessage AnyMessage = new(LinkIds.CommandRequest, "{}", null);
    private static readonly PanelRequest Disarm = new(Panel, PanelAction.Disarm, new[] { 2 }, None);

    private static (CommandDecision Decision, List<string> Log, Told Authorizer) Decide(PermissionCheckMode mode, CommandVerdict verdict, PanelRequest? request = null)
    {
        var log = new List<string>();
        var authorizer = new Told(verdict);
        var gate = new PermissionGate(authorizer, () => mode, (text, ex) => log.Add(text));
        return (gate.Decide(AnyMessage, request ?? Disarm, "LAB\\alex"), log, authorizer);
    }

    [Fact]
    public void Switched_off_nothing_is_asked_and_everything_is_carried_out_under_the_clients_name()
    {
        var (decision, log, authorizer) = Decide(PermissionCheckMode.Off, CommandVerdict.Denied("No."));

        Assert.True(decision.CarryOut);
        Assert.Equal("LAB\\alex", decision.User);
        Assert.Equal(0, authorizer.Asked);
        Assert.Empty(log);
    }

    [Theory]
    [InlineData(CommandVerdictKind.Allowed)]
    [InlineData(CommandVerdictKind.Denied)]
    [InlineData(CommandVerdictKind.Unknown)]
    public void Only_observing_everything_is_carried_out_as_before_and_the_verdict_is_written_down(CommandVerdictKind kind)
    {
        CommandVerdict verdict = kind == CommandVerdictKind.Allowed ? CommandVerdict.Allowed("XP\\Alex Smith")
            : kind == CommandVerdictKind.Denied ? CommandVerdict.Denied("Your role does not allow this.", "XP\\Alex Smith")
            : CommandVerdict.Unknown("The sender is not in XProtect's list of who is connected.");

        var (decision, log, authorizer) = Decide(PermissionCheckMode.Observe, verdict);

        // Carried out, and under the name the client gave: observing changes nothing.
        Assert.True(decision.CarryOut);
        Assert.Equal("LAB\\alex", decision.User);
        Assert.Equal(1, authorizer.Asked);

        string line = Assert.Single(log);
        Assert.StartsWith("Permission check (observe): Disarm on panel 11111111-2222-3333-4444-555555555555: ", line);
        Assert.Contains(kind == CommandVerdictKind.Allowed ? "allowed." : kind == CommandVerdictKind.Denied ? "denied. Carried out all the same" : "unknown. Carried out.", line);
        if (kind == CommandVerdictKind.Denied) Assert.Contains("Needs Arm and Disarm.", line);
        if (kind == CommandVerdictKind.Unknown) Assert.EndsWith("The sender is not in XProtect's list of who is connected.", line);

        // Nobody's name is in the log, only whether the two names are the same.
        Assert.DoesNotContain("alex", line, StringComparison.OrdinalIgnoreCase);
        if (kind != CommandVerdictKind.Unknown) Assert.EndsWith("The name the client gave is not the sender's own.", line);
    }

    [Fact]
    public void Enforcing_a_denial_is_refused_with_the_reason_and_what_is_allowed_goes_under_the_senders_own_name()
    {
        var (denied, deniedLog, _) = Decide(PermissionCheckMode.Enforce, CommandVerdict.Denied("Your XProtect role does not allow this on this panel.", "XP\\Alex Smith"));
        var (allowed, allowedLog, _) = Decide(PermissionCheckMode.Enforce, CommandVerdict.Allowed("XP\\Alex Smith"));
        var (unnamed, _, _) = Decide(PermissionCheckMode.Enforce, CommandVerdict.Allowed());

        Assert.False(denied.CarryOut);
        Assert.Equal("Your XProtect role does not allow this on this panel.", denied.Refusal);
        Assert.Equal("XP\\Alex Smith", denied.User);
        Assert.Contains("denied, and refused. Needs Arm and Disarm.", Assert.Single(deniedLog));

        Assert.True(allowed.CarryOut);
        Assert.Equal(string.Empty, allowed.Refusal);
        Assert.Equal("XP\\Alex Smith", allowed.User);
        Assert.Contains("Permission check (enforce): Disarm", Assert.Single(allowedLog));

        // Where XProtect has no name for the sender, the client's stands.
        Assert.Equal("LAB\\alex", unnamed.User);
    }

    [Fact]
    public void What_cannot_be_decided_is_carried_out_when_enforcing_and_refused_when_strict()
    {
        CommandVerdict unknown = CommandVerdict.Unknown("XProtect's security service does not know an account by the sender's name.");

        var (enforce, enforceLog, _) = Decide(PermissionCheckMode.Enforce, unknown);
        var (strict, strictLog, _) = Decide(PermissionCheckMode.Strict, unknown);
        var (strictDenied, _, _) = Decide(PermissionCheckMode.Strict, CommandVerdict.Denied("No."));
        var (strictAllowed, _, _) = Decide(PermissionCheckMode.Strict, CommandVerdict.Allowed());

        Assert.True(enforce.CarryOut);
        Assert.Contains("unknown. Carried out.", Assert.Single(enforceLog));

        Assert.False(strict.CarryOut);
        Assert.Equal("The Event Server could not check that your XProtect role allows this, so nothing was sent. "
            + "XProtect's security service does not know an account by the sender's name.", strict.Refusal);
        Assert.Contains("unknown, and refused.", Assert.Single(strictLog));

        Assert.False(strictDenied.CarryOut);
        Assert.True(strictAllowed.CarryOut);
    }

    [Fact]
    public void A_check_that_fails_is_a_check_that_does_not_know_and_what_it_said_is_not_logged()
    {
        var log = new List<string>();
        var failing = new Told((_, _) => throw new InvalidOperationException("No account LAB\\alex in the directory."));

        CommandDecision observing = new PermissionGate(failing, () => PermissionCheckMode.Observe, (text, ex) => log.Add(text)).Decide(AnyMessage, Disarm, "LAB\\alex");
        CommandDecision strict = new PermissionGate(failing, () => PermissionCheckMode.Strict).Decide(AnyMessage, Disarm, "LAB\\alex");
        CommandDecision silent = new PermissionGate(new Told((_, _) => null!), () => PermissionCheckMode.Enforce).Decide(AnyMessage, Disarm, "LAB\\alex");

        Assert.True(observing.CarryOut);
        Assert.EndsWith("unknown. Carried out. The check itself failed (InvalidOperationException).", Assert.Single(log));
        Assert.False(strict.CarryOut);
        Assert.True(silent.CarryOut);
    }

    [Fact]
    public void A_mode_that_cannot_be_read_is_only_observing()
    {
        var gate = new PermissionGate(new Told(CommandVerdict.Denied("No.")), () => throw new IOException("The file is locked."));

        Assert.Equal(PermissionCheckMode.Observe, gate.Mode);
        Assert.True(gate.Decide(AnyMessage, Disarm, "LAB\\alex").CarryOut);
    }

    [Fact]
    public void The_log_says_which_permissions_an_action_over_open_points_needs()
    {
        var (_, log, _) = Decide(PermissionCheckMode.Observe, CommandVerdict.Denied("No."), new PanelRequest(Panel, PanelAction.AllOnDelay, new[] { 1 }, None, BypassOpen: true));

        Assert.Contains("Needs Arm and Disarm and Bypass Points.", Assert.Single(log));
    }

    [Theory]
    [InlineData(PermissionCheckMode.Off, "XP\\Alex Smith", "LAB\\alex")]
    [InlineData(PermissionCheckMode.Observe, "XP\\Alex Smith", "LAB\\alex")]
    [InlineData(PermissionCheckMode.Enforce, "XP\\Alex Smith", "XP\\Alex Smith")]
    [InlineData(PermissionCheckMode.Strict, "XP\\Alex Smith", "XP\\Alex Smith")]
    [InlineData(PermissionCheckMode.Enforce, "", "LAB\\alex")]
    [InlineData(PermissionCheckMode.Enforce, "   ", "LAB\\alex")]
    public void What_needs_no_permission_goes_under_the_senders_own_name_once_enforcing_and_when_it_is_known(PermissionCheckMode mode, string known, string expected)
    {
        var gate = new PermissionGate(new Told(CommandVerdict.Allowed()) { Known = known }, () => mode);

        Assert.Equal(expected, gate.NameFor(AnyMessage, "LAB\\alex"));
    }

    // ---- The link, with the check in it ----

    /// <summary>The message bus in memory. Every client is its own sender, as it is on the real bus.</summary>
    private sealed class Wire
    {
        private readonly List<End> _clients = new();

        public Wire()
        {
            Server = new End(this, true);
        }

        public End Server { get; }

        public End AddClient()
        {
            var client = new End(this, false);
            lock (_clients) _clients.Add(client);
            return client;
        }

        public sealed class End : IMessageChannel
        {
            private readonly Wire _wire;
            private readonly bool _isServer;

            public End(Wire wire, bool isServer)
            {
                _wire = wire;
                _isServer = isServer;
            }

            public event EventHandler<LinkMessage>? Received;

            public void Send(string id, string text, object? to = null)
            {
                if (!_isServer)
                {
                    _wire.Server.Received?.Invoke(_wire.Server, new LinkMessage(id, text, this));
                    return;
                }

                List<End> targets;
                lock (_wire._clients) targets = to is End one ? new List<End> { one } : _wire._clients.ToList();
                foreach (End target in targets) target.Received?.Invoke(target, new LinkMessage(id, text, null));
            }
        }
    }

    /// <summary>Counts what reaches the panel.</summary>
    private sealed class Counting : IPanelCommands
    {
        private int _sent;

        public int Sent => _sent;

        public Task<PanelReply> SendAsync(PanelRequest request, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _sent);
            return Task.FromResult(PanelReply.Done);
        }
    }

    private sealed class Setup : IDisposable
    {
        public Setup(PermissionCheckMode mode, Func<LinkMessage, PanelRequest, CommandVerdict> verdict, bool demoCommands = false)
        {
            Demo.Start();
            Authorizer = new Told(verdict);
            Gate = new PermissionGate(Authorizer, () => mode, (text, ex) => { lock (Log) Log.Add(text); });
            Server = new SiteLinkServer(Demo, demoCommands ? Demo : Commands, Wire.Server, (text, ex) => { lock (Log) Log.Add(text); }, Ledger, () => T0, Gate);
            Server.NotDone += (command, reply) => { lock (NotDone) NotDone.Add((command.User, reply.Message)); };
            Server.Start();
            Client = new RemoteSiteFeed(Wire.AddClient(), "LAB\\alex", clock: () => T0);
            Client.Start(false);
        }

        public Wire Wire { get; } = new();

        public DemoSiteFeed Demo { get; } = new(() => T0);

        public Counting Commands { get; } = new();

        public ActionLedger Ledger { get; } = new();

        public List<string> Log { get; } = new();

        public List<(string User, string Why)> NotDone { get; } = new();

        public Told Authorizer { get; }

        public PermissionGate Gate { get; }

        public SiteLinkServer Server { get; }

        public RemoteSiteFeed Client { get; }

        public Guid PanelId => Client.Current.Panels[0].Id;

        public string[] Lines()
        {
            lock (Log) return Log.ToArray();
        }

        /// <summary>Who the ledger would name for area 2 being disarmed right now. Empty when it was told of nobody.</summary>
        public string NamedForDisarm() =>
            Ledger.Name(new PanelEvent(0, T0, PanelEventKind.AreaDisarmed, PanelId, "Headquarters", 2, "Warehouse", 0, string.Empty)).By;

        public void Dispose()
        {
            Client.Dispose();
            Server.Dispose();
            Demo.Dispose();
        }
    }

    [Fact]
    public async Task While_only_observing_a_denied_action_is_still_done_and_keeps_the_clients_name()
    {
        using var s = new Setup(PermissionCheckMode.Observe, (_, _) => CommandVerdict.Denied("Your role does not allow this.", "XP\\Alex Smith"));

        PanelReply reply = await s.Client.SendAsync(new PanelRequest(s.PanelId, PanelAction.Disarm, new[] { 2 }, None), CancellationToken.None);

        Assert.True(reply.Succeeded, reply.Message);
        Assert.Equal(1, s.Commands.Sent);
        Assert.Empty(s.NotDone);
        Assert.Equal("LAB\\alex", s.NamedForDisarm());
        Assert.Contains(s.Lines(), l => l.Contains("requested by LAB\\alex"));

        // The check runs beside the action, so its line may come a moment after the answer.
        for (int i = 0; i < 300 && !s.Lines().Any(l => l.StartsWith("Permission check")); i++) await Task.Delay(10);
        Assert.Equal(1, s.Authorizer.Asked);
        Assert.Contains(s.Lines(), l => l.StartsWith("Permission check (observe): Disarm on panel") && l.Contains("denied. Carried out all the same"));
    }

    [Fact]
    public async Task While_only_observing_a_check_that_hangs_does_not_hold_the_action_up()
    {
        using var release = new ManualResetEventSlim(false);
        using var s = new Setup(PermissionCheckMode.Observe, (_, _) =>
        {
            release.Wait(TimeSpan.FromSeconds(20));
            return CommandVerdict.Allowed();
        });
        var watch = System.Diagnostics.Stopwatch.StartNew();

        PanelReply reply = await s.Client.SendAsync(new PanelRequest(s.PanelId, PanelAction.Disarm, new[] { 2 }, None), CancellationToken.None);

        Assert.True(reply.Succeeded, reply.Message);
        Assert.Equal(1, s.Commands.Sent);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(5), "The action waited for the check.");
        release.Set();
    }

    [Fact]
    public void A_check_that_takes_too_long_is_a_check_that_does_not_know()
    {
        using var release = new ManualResetEventSlim(false);
        var log = new List<string>();
        var slow = new Told((_, _) =>
        {
            release.Wait(TimeSpan.FromSeconds(20));
            return CommandVerdict.Denied("No.");
        });
        var watch = System.Diagnostics.Stopwatch.StartNew();

        CommandDecision enforce = new PermissionGate(slow, () => PermissionCheckMode.Enforce, (text, ex) => log.Add(text), TimeSpan.FromMilliseconds(50)).Decide(AnyMessage, Disarm, "LAB\\alex");
        CommandDecision strict = new PermissionGate(slow, () => PermissionCheckMode.Strict, null, TimeSpan.FromMilliseconds(50)).Decide(AnyMessage, Disarm, "LAB\\alex");
        release.Set();

        // Carried out when enforcing, refused when strict, and neither waited for the answer.
        Assert.True(enforce.CarryOut);
        Assert.False(strict.CarryOut);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(5));
        Assert.EndsWith("unknown. Carried out. The check took longer than 1 seconds.", Assert.Single(log));
    }

    [Fact]
    public void A_request_is_judged_under_the_mode_its_caller_read()
    {
        var gate = new PermissionGate(new Told(CommandVerdict.Denied("No.")), () => PermissionCheckMode.Enforce);

        Assert.True(gate.Decide(AnyMessage, Disarm, "LAB\\alex", PermissionCheckMode.Observe).CarryOut);
        Assert.False(gate.Decide(AnyMessage, Disarm, "LAB\\alex").CarryOut);
    }

    [Fact]
    public async Task When_enforcing_a_denied_action_never_reaches_the_panel_and_the_operator_is_told_why()
    {
        using var s = new Setup(PermissionCheckMode.Enforce,
            (_, request) => CommandVerdict.Denied(PanelPermissions.Refusal(request, PanelPermissions.Arm), "XP\\Alex Smith"));

        PanelReply reply = await s.Client.SendAsync(new PanelRequest(s.PanelId, PanelAction.Disarm, new[] { 2 }, None), CancellationToken.None);

        Assert.False(reply.Succeeded);
        Assert.False(reply.NotReady);
        Assert.StartsWith("Your XProtect role does not allow Arm and Disarm.", reply.Message);
        Assert.Equal(0, s.Commands.Sent);

        // What was tried is told, under the name XProtect knows the sender by, and the ledger never hears of it:
        // if the area is disarmed a moment later, that was somebody else.
        Assert.Equal(("XP\\Alex Smith", reply.Message), Assert.Single(s.NotDone));
        Assert.Equal(string.Empty, s.NamedForDisarm());
        Assert.Contains(s.Lines(), l => l.Contains("was not sent to the panel"));
        Assert.DoesNotContain(s.Lines(), l => l.Contains("requested by"));
    }

    [Fact]
    public async Task When_enforcing_an_allowed_action_is_done_under_the_name_xprotect_knows_the_sender_by()
    {
        using var s = new Setup(PermissionCheckMode.Enforce, (_, _) => CommandVerdict.Allowed("XP\\Alex Smith"), demoCommands: true);
        var history = new EventHistory();
        using var events = new EventLinkServer(s.Demo, history, s.Wire.Server, () => T0, ledger: s.Ledger);
        events.Start();
        AreaState armed = s.Client.Current.Panels[0].Areas.First(a => a.ArmState == ArmState.AllOn && a.WorstStatus != PointStatus.Alarm);

        PanelReply reply = await s.Client.SendAsync(new PanelRequest(s.PanelId, PanelAction.Disarm, new[] { armed.Number }, None), CancellationToken.None);

        Assert.True(reply.Succeeded, reply.Message);
        Assert.Contains(s.Lines(), l => l.Contains("requested by XP\\Alex Smith"));
        PanelEvent disarmed = history.After(0, 100).Single(e => e.Kind == PanelEventKind.AreaDisarmed);
        Assert.Equal((armed.Number, "XP\\Alex Smith"), (disarmed.AreaNumber, disarmed.By));
    }

    [Theory]
    [InlineData(PermissionCheckMode.Enforce, true)]
    [InlineData(PermissionCheckMode.Strict, false)]
    public async Task What_the_check_cannot_decide_is_done_when_enforcing_and_refused_when_strict(PermissionCheckMode mode, bool done)
    {
        using var s = new Setup(mode, (_, _) => CommandVerdict.Unknown("The sender is not in XProtect's list of who is connected."));

        PanelReply reply = await s.Client.SendAsync(new PanelRequest(s.PanelId, PanelAction.Disarm, new[] { 2 }, None), CancellationToken.None);

        Assert.Equal(done, reply.Succeeded);
        Assert.Equal(done ? 1 : 0, s.Commands.Sent);
        if (!done) Assert.StartsWith("The Event Server could not check that your XProtect role allows this, so nothing was sent.", reply.Message);
    }

    [Fact]
    public async Task The_check_sees_who_sent_the_message_and_what_it_asks_and_each_sender_is_judged_alone()
    {
        Wire.End? allowedSender = null;
        var seen = new List<(object? From, PanelAction Action)>();
        using var s = new Setup(PermissionCheckMode.Enforce, (message, request) =>
        {
            lock (seen) seen.Add((message.From, request.Action));
            return ReferenceEquals(message.From, allowedSender) ? CommandVerdict.Allowed() : CommandVerdict.Denied("No.");
        });
        allowedSender = s.Wire.AddClient();
        using var other = new RemoteSiteFeed(allowedSender, "LAB\\sam", clock: () => T0);
        other.Start(false);
        var unlock = PanelRequest.ForDoor(s.PanelId, 2, PanelAction.DoorUnlock);

        PanelReply refused = await s.Client.SendAsync(unlock, CancellationToken.None);
        PanelReply done = await other.SendAsync(unlock, CancellationToken.None);

        Assert.False(refused.Succeeded);
        Assert.True(done.Succeeded, done.Message);
        Assert.Equal(1, s.Commands.Sent);
        lock (seen)
        {
            Assert.Equal(2, seen.Count);
            Assert.All(seen, x => Assert.Equal(PanelAction.DoorUnlock, x.Action));
            Assert.All(seen, x => Assert.IsType<Wire.End>(x.From));
            Assert.NotSame(seen[0].From, seen[1].From);
        }
    }

    [Fact]
    public async Task A_message_the_bus_delivers_twice_is_checked_and_carried_out_once()
    {
        using var s = new Setup(PermissionCheckMode.Enforce, (_, _) => CommandVerdict.Allowed());
        Wire.End sender = s.Wire.AddClient();
        var answers = 0;
        sender.Received += (_, m) =>
        {
            if (m.Id == LinkIds.CommandReply) Interlocked.Increment(ref answers);
        };
        string text = LinkJson.Write(new CommandMessage("one-request", "LAB\\alex", new PanelRequest(s.PanelId, PanelAction.Disarm, new[] { 2 }, None)));

        sender.Send(LinkIds.CommandRequest, text);
        sender.Send(LinkIds.CommandRequest, text);
        for (int i = 0; i < 200 && Volatile.Read(ref answers) == 0; i++) await Task.Delay(10);
        await Task.Delay(50);

        Assert.Equal(1, s.Commands.Sent);
        Assert.Equal(1, s.Authorizer.Asked);
        Assert.Equal(1, Volatile.Read(ref answers));
    }

    [Fact]
    public async Task Without_a_check_everything_is_as_it_was()
    {
        var wire = new Wire();
        using var demo = new DemoSiteFeed(() => T0);
        demo.Start();
        var commands = new Counting();
        var log = new List<string>();
        using var server = new SiteLinkServer(demo, commands, wire.Server, (text, ex) => { lock (log) log.Add(text); });
        server.Start();
        using var client = new RemoteSiteFeed(wire.AddClient(), "LAB\\alex", clock: () => T0);
        client.Start(false);

        PanelReply reply = await client.SendAsync(new PanelRequest(client.Current.Panels[0].Id, PanelAction.Disarm, new[] { 2 }, None), CancellationToken.None);

        Assert.True(reply.Succeeded);
        Assert.Equal(1, commands.Sent);
        lock (log)
        {
            Assert.DoesNotContain(log, l => l.StartsWith("Permission check"));
            Assert.Contains(log, l => l.Contains("requested by LAB\\alex"));
        }
    }

}
