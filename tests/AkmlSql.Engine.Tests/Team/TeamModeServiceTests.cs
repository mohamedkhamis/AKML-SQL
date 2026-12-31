using System.Collections.Concurrent;
using System.Text.Json.Nodes;
using AkmlSql.Core.Ipc;
using AkmlSql.Core.Ipc.Messages;
using AkmlSql.Core.Team;
using AkmlSql.Engine.Pairing;
using AkmlSql.Engine.Team;
using AkmlSql.Engine.Team.Accounts;
using AkmlSql.Engine.Team.Audit;
using AkmlSql.Engine.Team.Backup;
using AkmlSql.Engine.Tests.Pairing;
using Xunit;

namespace AkmlSql.Engine.Tests.Team;

/// <summary>
/// Spec 048 (T043, research R4/R5/R22/R23, amendment A2, data-model §1.1): turning Team mode on and off. Only from a browser on
/// the server. The first time needs the owner's name, a password that meets the policy and a backup passphrase; later times
/// need the owner's password. Turning on revokes every pairing, publishes the Team text instead of a PIN, closes every other
/// connection ("team mode turned on") and clears the engine sessions — a running statement gets 30 s — in the background,
/// after the reply. Turning off ends every session, closes every connection ("team mode turned off") and mints a new PIN on
/// LAN. Each transition rewrites the page manifest's <c>teamMode</c>. A change the support tool makes is applied at the next
/// poll with the same side effects and no extra audit entry.
/// </summary>
[Collection(BridgeConnectionCollection.Name)]
public sealed class TeamModeServiceTests : IDisposable
{
    private const string OwnerPassword = "owner violet harbor lamp";
    private const string Passphrase = "backup passphrase long enough";
    private const string ConnStr = "Server=127.0.0.1,1;Database=Northwind;User ID=u;Password=p;Encrypt=True;TrustServerCertificate=True;Connect Timeout=1";

    private readonly TeamTestKit _kit = new(lan: true);
    private readonly TeamTestKit.CapturingAuditLog _audit = new();
    private readonly EngineComposition _engine;
    private readonly string _pinPath;
    private readonly string _manifestPath;

    public TeamModeServiceTests()
    {
        _kit.Services.Audit = _audit;
        _engine = EngineComposition.Build(team: _kit.Services);
        _pinPath = Path.Combine(_kit.Folder, "pairing-pin.txt");
        _kit.Services.PinFile = new PairingPinFile(_pinPath);
        _kit.Services.PinFile.Publish(_kit.Pairing!.CurrentPin);
        Directory.CreateDirectory(Path.Combine(_kit.Folder, "Web"));
        _manifestPath = Path.Combine(_kit.Folder, "Web", "akml-engine.json");
        _kit.Services.PageManifest = new PageManifest(_manifestPath);
    }

    public void Dispose() => _kit.Dispose();

    private TeamModeService Mode => _kit.Services.Mode;

    private static TeamEnableArgs FirstTime(bool onServer = true, string password = OwnerPassword, string passphrase = Passphrase) =>
        new("khamis", "Mohamed Khamis", password, passphrase, onServer);

    private async Task<TeamTransitionResult> TurnOnAsync()
    {
        var result = await Mode.EnableAsync(FirstTime());
        Assert.True(result.Ok, string.Join(" ", result.Problems));
        await Mode.LastClearing;
        return result;
    }

    // --- never -> on ----------------------------------------------------------------------------------

    [Fact]
    public async Task The_first_time_sets_up_the_owner_and_answers_with_an_owner_session()
    {
        var result = await Mode.EnableAsync(FirstTime());

        Assert.True(result.Ok, string.Join(" ", result.Problems));
        Assert.Equal(TeamStates.On, Mode.State);
        Assert.True(Mode.IsActivated);
        var owner = _kit.Services.Accounts.Get(TeamStore.OwnerUserId)!;
        Assert.Equal("khamis", owner.Username);
        Assert.Equal("Mohamed Khamis", owner.DisplayName);
        Assert.False(owner.MustChangePassword);
        Assert.Equal(PasswordVerification.Succeeded, _kit.Services.Hasher.Verify(OwnerPassword, owner.PasswordHash));
        Assert.True(_kit.Services.BackupKey.HasPassphrase);

        Assert.NotNull(result.SessionToken);
        Assert.Equal(result.SessionId, _kit.Services.Sessions.Validate(result.SessionToken)!.SessionId);
        Assert.Equal(TeamStore.OwnerUserId, result.Account!.Id);
        Assert.Single(_audit.Of(AuditEvents.TeamEnabled));
    }

    // UI test 2026-12-29, SI-9: three presses told three problems, and none of them said which box it was about.
    [Fact]
    public async Task A_first_turn_on_names_every_problem_with_its_field_and_writes_nothing()
    {
        var result = await Mode.EnableAsync(FirstTime() with { OwnerUsername = "my boss", OwnerPassword = "plum tree", BackupPassphrase = "abc" });

        Assert.False(result.Ok);
        Assert.Equal(new[] { AccountTexts.UsernameRule, PasswordPolicy.TooShortText(12), BackupKeyStore.TooShortText }, result.Problems);
        Assert.Equal(new[] { TeamEnableFields.Username, TeamEnableFields.Password, TeamEnableFields.Passphrase }, result.ProblemFields);
        Assert.Equal(TeamStates.Never, Mode.State);
        Assert.False(_kit.Services.BackupKey.HasPassphrase);
        Assert.Empty(_audit.Of(AuditEvents.TeamEnabled));
    }

    [Fact]
    public async Task A_display_name_that_is_too_long_is_named_too()
    {
        var result = await Mode.EnableAsync(FirstTime() with { OwnerUsername = "", OwnerDisplayName = new string('x', 101) });

        Assert.Equal(new[] { AccountTexts.UsernameRule, AccountTexts.DisplayNameRule }, result.Problems);
        Assert.Equal(new[] { TeamEnableFields.Username, TeamEnableFields.DisplayName }, result.ProblemFields);
    }

    // A poll that ran between the write of the new state and the engine's own note of it closed the enabler's connection too.
    [Fact]
    public async Task A_poll_during_a_turn_on_does_not_close_the_callers_connection()
    {
        await TurnOnAsync();
        for (var i = 0; i < 15; i++)
        {
            Assert.True((await Mode.DisableAsync(new TeamDisableArgs(TeamStore.OwnerUserId, true, TeamDisableRequest.ConfirmText))).Ok);
            string? closed = null;
            using var stop = new CancellationTokenSource();
            var polls = Enumerable.Range(0, 4).Select(_ => Task.Run(async () => { while (!stop.IsCancellationRequested) await Mode.PollAsync(); })).ToArray();
            using (BridgeConnection.Set("sock-enabler"))
            {
                BridgeConnection.SetCloser(reason => { closed = reason; return Task.CompletedTask; });
                Assert.True((await Mode.EnableAsync(new TeamEnableArgs(null, null, OwnerPassword, null, true))).Ok);
            }
            stop.Cancel();
            await Task.WhenAll(polls);
            Assert.Null(closed);
        }
    }

    [Fact]
    public async Task Turning_on_revokes_every_pairing_and_publishes_the_team_text()
    {
        _kit.PairingTokens!.Mint("Edge");
        _kit.PairingTokens.Mint("Firefox");

        await TurnOnAsync();

        Assert.Empty(_kit.PairingTokens.List());
        Assert.Equal(PairingPinFile.TeamModeText, File.ReadAllText(_pinPath));
    }

    [Fact]
    public async Task Turning_on_closes_every_other_connection_and_spares_the_callers()
    {
        var reasons = new ConcurrentDictionary<string, string>();
        using var other = new HeldConnection("sock-other", reasons);

        using (BridgeConnection.Set("sock-enabler"))
        {
            BridgeConnection.SetCloser(reason => { reasons["sock-enabler"] = reason; return Task.CompletedTask; });
            await TurnOnAsync();
        }

        Assert.Equal("team mode turned on", reasons["sock-other"]);
        Assert.False(reasons.ContainsKey("sock-enabler"));
    }

    [Fact]
    public async Task Idle_engine_sessions_are_cleared_at_once()
    {
        _engine.Context.Sessions.UpdateSession(new ConnectionInfo { SessionId = "tab-idle", ConnectionString = ConnStr, DatabaseName = "Northwind" });
        _engine.Context.SessionConnections!.GetOrCreate("tab-idle", ConnStr);

        await TurnOnAsync();

        Assert.Equal(0, _engine.Context.Sessions.SessionCount);
        Assert.Null(_engine.Context.SessionConnections.TryGet("tab-idle"));
    }

    [Fact]
    public async Task A_statement_that_ends_within_the_grace_is_not_cancelled()
    {
        var running = Running("tab-busy", out var cts, out var conn);
        // The fake delay moves the clock; the statement ends 10 s into the grace.
        var start = _kit.Now;
        _kit.Services.Delay = d =>
        {
            _kit.Advance(d);
            if (_kit.Now - start >= TimeSpan.FromSeconds(10)) conn.CompleteQuery("q1");
            return Task.CompletedTask;
        };

        await TurnOnAsync();

        Assert.False(cts.IsCancellationRequested);
        Assert.True(_kit.Now - start < TimeSpan.FromSeconds(30));
        Assert.Null(_engine.Context.SessionConnections!.TryGet(running));
    }

    [Fact]
    public async Task A_statement_still_running_after_30_seconds_is_cancelled()
    {
        Running("tab-long", out var cts, out _);
        var start = _kit.Now;
        _kit.Services.Delay = d => { _kit.Advance(d); return Task.CompletedTask; };

        await TurnOnAsync();

        Assert.True(cts.IsCancellationRequested);
        Assert.True(_kit.Now - start >= TimeSpan.FromSeconds(30));
    }

    [Fact]
    public async Task The_reply_comes_before_the_grace_ends()
    {
        Running("tab-long", out var cts, out _);
        var release = new TaskCompletionSource();
        _kit.Services.Delay = _ => release.Task;   // the grace never moves on its own

        var result = await Mode.EnableAsync(FirstTime());

        Assert.True(result.Ok);
        Assert.False(Mode.LastClearing.IsCompleted);
        Assert.False(cts.IsCancellationRequested);

        _kit.Services.Delay = d => { _kit.Advance(d); return Task.CompletedTask; };
        release.SetResult();
        await Mode.LastClearing.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.True(cts.IsCancellationRequested);
    }

    [Fact]
    public async Task The_activation_steps_run_once()
    {
        var step = new CountingStep();
        _kit.Services.ActivationSteps.Add(step);

        await TurnOnAsync();
        Assert.True((await Mode.DisableAsync(new TeamDisableArgs(TeamStore.OwnerUserId, true, TeamDisableRequest.ConfirmText))).Ok);
        Assert.True((await Mode.EnableAsync(new TeamEnableArgs(null, null, OwnerPassword, null, true))).Ok);

        Assert.Equal(1, step.Runs);
    }

    /// <summary>Code review of PR #262: the in-app turn-on ran every step with one await, so a failing step (a corrupt or locked
    /// classic history.db) escaped the turn-on after the owner's account was written, and every retry failed the same way. Now the
    /// turn-on goes ahead, the other steps run, and the failed one stays owed for the poll.</summary>
    [Fact]
    public async Task A_failing_activation_step_does_not_stop_the_first_turn_on()
    {
        var after = new CountingStep();
        _kit.Services.ActivationSteps.Insert(0, new FailingStep());
        _kit.Services.ActivationSteps.Add(after);

        var result = await Mode.EnableAsync(FirstTime());

        Assert.True(result.Ok, string.Join(" ", result.Problems));
        Assert.True(Mode.IsOn);
        Assert.Equal(1, after.Runs);
        Assert.False(await Mode.RunPendingActivationAsync());   // still owed: the poll tries it again
    }

    private sealed class FailingStep : ITeamActivationStep
    {
        public string Name => "test.failing";

        public void Run(TeamServices team) => throw new IOException("history.db is locked");
    }

    [Theory]
    [InlineData("short", Passphrase)]
    [InlineData("khamis khamis khamis", Passphrase)]
    [InlineData(OwnerPassword, "too short")]
    public async Task A_weak_password_or_short_passphrase_is_refused_and_changes_nothing(string password, string passphrase)
    {
        _kit.PairingTokens!.Mint("Edge");

        var result = await Mode.EnableAsync(FirstTime(password: password, passphrase: passphrase));

        Assert.False(result.Ok);
        Assert.NotEmpty(result.Problems);
        Assert.Equal(TeamStates.Never, Mode.State);
        Assert.Single(_kit.PairingTokens.List());
        Assert.Empty(_audit.Of(AuditEvents.TeamEnabled));
    }

    [Fact]
    public async Task A_remote_caller_is_refused()
    {
        var result = await Mode.EnableAsync(FirstTime(onServer: false));

        Assert.False(result.Ok);
        Assert.Equal(TeamModeTexts.NotOnServer, result.Message);
        Assert.Equal(TeamStates.Never, Mode.State);
    }

    [Fact]
    public async Task Turning_on_when_on_is_refused()
    {
        await TurnOnAsync();

        var again = await Mode.EnableAsync(FirstTime());

        Assert.False(again.Ok);
        Assert.Equal(TeamModeTexts.AlreadyOn, again.Message);
    }

    [Fact]
    public async Task A_desktop_engine_cannot_turn_team_mode_on()
    {
        using var desktop = new TeamTestKit(webMode: false);

        var result = await desktop.Services.Mode.EnableAsync(FirstTime());

        Assert.False(result.Ok);
        Assert.Equal(TeamModeTexts.NotWebMode, result.Message);
    }

    // --- on -> off -> on -------------------------------------------------------------------------------

    [Fact]
    public async Task Turning_off_ends_every_session_closes_every_connection_and_mints_a_new_pin()
    {
        var on = await TurnOnAsync();
        var user = _kit.AddUser("dana", BuiltInRoles.Developer);
        var (userSession, _) = _kit.Services.Sessions.Create(user, null, null);
        var oldPin = _kit.Pairing!.CurrentPin;
        var reasons = new ConcurrentDictionary<string, string>();
        using var other = new HeldConnection("sock-dana", reasons);

        var off = await Mode.DisableAsync(new TeamDisableArgs(TeamStore.OwnerUserId, true, TeamDisableRequest.ConfirmText));
        await Mode.LastClearing;

        Assert.True(off.Ok, off.Message);
        Assert.Equal(TeamStates.Off, Mode.State);
        Assert.False(_kit.Services.Sessions.Check(on.SessionId!, TeamStore.OwnerUserId).IsValid);
        Assert.False(_kit.Services.Sessions.Check(userSession, user).IsValid);
        Assert.Equal("team mode turned off", reasons["sock-dana"]);
        Assert.NotEqual(oldPin, _kit.Pairing.CurrentPin);
        Assert.Equal(_kit.Pairing.CurrentPin, File.ReadAllText(_pinPath));
        Assert.Single(_audit.Of(AuditEvents.TeamDisabled));
    }

    [Fact]
    public async Task Turning_off_needs_team_manage_the_server_and_the_confirmation()
    {
        await TurnOnAsync();
        var analyst = _kit.AddUser("eve", BuiltInRoles.Analyst);

        Assert.Equal(TeamModeTexts.NeedsTeamManage,
            (await Mode.DisableAsync(new TeamDisableArgs(analyst, true, TeamDisableRequest.ConfirmText))).Message);
        Assert.Equal(TeamModeTexts.NotOnServer,
            (await Mode.DisableAsync(new TeamDisableArgs(TeamStore.OwnerUserId, false, TeamDisableRequest.ConfirmText))).Message);
        Assert.Equal(TeamModeTexts.ConfirmRequired,
            (await Mode.DisableAsync(new TeamDisableArgs(TeamStore.OwnerUserId, true, "turn off"))).Message);
        Assert.Equal(TeamStates.On, Mode.State);
    }

    [Fact]
    public async Task Turning_on_again_needs_the_owners_password()
    {
        await TurnOnAsync();
        await Mode.DisableAsync(new TeamDisableArgs(TeamStore.OwnerUserId, true, TeamDisableRequest.ConfirmText));

        var wrong = await Mode.EnableAsync(new TeamEnableArgs(null, null, "not the owner password", null, true));
        Assert.False(wrong.Ok);
        Assert.Equal(TeamModeTexts.OwnerPasswordWrong, wrong.Message);
        Assert.Equal(TeamStates.Off, Mode.State);

        var right = await Mode.EnableAsync(new TeamEnableArgs(null, null, OwnerPassword, null, true));
        Assert.True(right.Ok);
        Assert.Equal(TeamStates.On, Mode.State);
        Assert.Equal("khamis", _kit.Services.Accounts.Get(TeamStore.OwnerUserId)!.Username);
    }

    /// <summary>
    /// Review R24: a wrong owner password at turn-on counts like a failed sign-in of the owner and is audited as a failed
    /// turn-on; at the policy's threshold the owner is locked and even the right password is refused until the lock ends.
    /// </summary>
    [Fact]
    public async Task Wrong_owner_passwords_at_turn_on_are_counted_audited_and_lock_the_owner()
    {
        await TurnOnAsync();
        await Mode.DisableAsync(new TeamDisableArgs(TeamStore.OwnerUserId, true, TeamDisableRequest.ConfirmText));

        for (var i = 0; i < 5; i++)
            Assert.Equal(TeamModeTexts.OwnerPasswordWrong,
                (await Mode.EnableAsync(new TeamEnableArgs(null, null, "guess number " + i, null, true, SourceAddress: "10.0.0.5"))).Message);

        Assert.NotNull(_kit.Services.Accounts.Get(TeamStore.OwnerUserId)!.LockedUntilUtc);
        Assert.Equal(5, _audit.Of(AuditEvents.TeamEnabled).Count(e => e.Outcome == AuditOutcomes.Failed));
        var right = await Mode.EnableAsync(new TeamEnableArgs(null, null, OwnerPassword, null, true, SourceAddress: "10.0.0.5"));
        Assert.False(right.Ok);
        Assert.Equal(TeamModeTexts.OwnerLocked, right.Message);
        Assert.Equal(TeamStates.Off, Mode.State);

        _kit.Advance(TimeSpan.FromMinutes(16));
        Assert.True((await Mode.EnableAsync(new TeamEnableArgs(null, null, OwnerPassword, null, true, SourceAddress: "10.0.0.6"))).Ok);
    }

    /// <summary>
    /// Review R06: once Team mode is off, a connection that still carries a Team sign-in is refused everything — the
    /// administration request it may have been polling with and the classic requests alike — until the engine closes it.
    /// </summary>
    [Fact]
    public async Task After_turning_off_a_connection_with_a_team_sign_in_gets_nothing()
    {
        using var h = new AkmlSql.Engine.Tests.Team.Handlers.TeamEngineHarness(on: true, captureAudit: false);
        var analyst = h.SignedInUser("anna", BuiltInRoles.Analyst);
        Assert.True((await h.Team.Mode.DisableAsync(new TeamDisableArgs(TeamStore.OwnerUserId, true, TeamDisableRequest.ConfirmText))).Ok);
        var users = h.Team.Accounts.List(includeDeleted: true).Count;

        var create = h.SendRaw(analyst.Principal, MessageTypes.UserAdminRequest, new UserAdminRequest
        {
            Action = UserAdminActions.Create, TemporaryPassword = "temporary amber falcon",
            User = new UserEditDto { Username = "mallory", DisplayName = "Mallory", RoleIds = new[] { BuiltInRoles.Administrator } },
        });
        var ping = h.SendRaw(analyst.Principal, MessageTypes.Ping, new EngineStatusInfo());

        Assert.Equal(MessageTypes.Error, create!.MessageType);
        Assert.Equal(users, h.Team.Accounts.List(includeDeleted: true).Count);
        Assert.NotNull(ping);
        Assert.Equal(MessageTypes.Error, ping!.MessageType);
        Assert.Equal(AkmlSql.Engine.Team.Access.AccessGuard.SessionEndedText,
            MessagePack.MessagePackSerializer.Deserialize<ErrorInfo>(ping.Payload!).Message);
    }

    // --- page manifest ---------------------------------------------------------------------------------

    [Fact]
    public async Task Every_transition_rewrites_team_mode_in_the_page_manifest_and_keeps_its_other_fields()
    {
        File.WriteAllText(_manifestPath, """{"manifestVersion":1,"bridgePort":47391,"scheme":"wss"}""");

        await TurnOnAsync();
        var on = JsonNode.Parse(File.ReadAllText(_manifestPath))!;
        Assert.True(on["teamMode"]!.GetValue<bool>());
        Assert.Equal(1, on["manifestVersion"]!.GetValue<int>());
        Assert.Equal(47391, on["bridgePort"]!.GetValue<int>());
        Assert.Equal("wss", on["scheme"]!.GetValue<string>());

        await Mode.DisableAsync(new TeamDisableArgs(TeamStore.OwnerUserId, true, TeamDisableRequest.ConfirmText));
        Assert.False(JsonNode.Parse(File.ReadAllText(_manifestPath))!["teamMode"]!.GetValue<bool>());
        Assert.False(File.Exists(_manifestPath + ".tmp"));
    }

    [Fact]
    public async Task No_page_manifest_is_created_when_there_is_none()
    {
        await TurnOnAsync();

        Assert.False(File.Exists(_manifestPath));
    }

    // --- support-tool changes --------------------------------------------------------------------------

    [Fact]
    public async Task A_state_the_support_tool_turned_off_is_applied_at_the_next_poll_without_an_audit_entry()
    {
        await TurnOnAsync();
        var auditBefore = _audit.Entries.Count;
        var reasons = new ConcurrentDictionary<string, string>();
        using var other = new HeldConnection("sock-x", reasons);

        // The tool: state off, every session ended, epoch bumped.
        _kit.Exec("UPDATE sessions SET ended_utc = $t, end_reason = 'team_off' WHERE ended_utc IS NULL", ("$t", TeamStore.Iso(_kit.Now)));
        _kit.Exec("UPDATE team_state SET state = 'off', store_epoch = store_epoch + 1 WHERE id = 1");
        await Mode.PollAsync();
        await Mode.LastClearing;

        Assert.Equal(TeamStates.Off, Mode.State);
        Assert.Equal("team mode turned off", reasons["sock-x"]);
        Assert.Equal(_kit.Pairing!.CurrentPin, File.ReadAllText(_pinPath));
        Assert.Equal(auditBefore, _audit.Entries.Count);
    }

    [Fact]
    public async Task A_session_the_support_tool_ended_is_refused_and_closed_at_the_next_poll()
    {
        var on = await TurnOnAsync();
        var user = _kit.AddUser("finn", BuiltInRoles.Developer);
        var (session, _) = _kit.Services.Sessions.Create(user, null, null);
        var reasons = new ConcurrentDictionary<string, string>();
        using var held = new HeldConnection("sock-finn", reasons, new AkmlSql.Engine.Team.Sessions.TeamPrincipal(user, session));

        _kit.Exec("UPDATE sessions SET ended_utc = $t, end_reason = 'password_changed' WHERE id = $id", ("$t", TeamStore.Iso(_kit.Now)), ("$id", session));
        _kit.Exec("UPDATE team_state SET store_epoch = store_epoch + 1 WHERE id = 1");
        await Mode.PollAsync();

        Assert.False(_kit.Services.Sessions.Check(session, user).IsValid);
        Assert.True(_kit.Services.Sessions.Check(on.SessionId!, TeamStore.OwnerUserId).IsValid);
        await WaitForAsync(() => reasons.ContainsKey("sock-finn"));
        Assert.Equal("session ended: password_changed", reasons["sock-finn"]);
        Assert.Equal(TeamStates.On, Mode.State);
    }

    // Merge of the UI test fixes, LE-7: a transition reads the state first, and took a change of the support tool over without a word.
    // The next poll then saw nothing new: open connections, pairings and ended sessions stayed.

    [Fact]
    public async Task A_turn_on_that_comes_after_the_support_tools_applies_the_tools_change_first()
    {
        await TurnOnAsync();
        Assert.True((await Mode.DisableAsync(new TeamDisableArgs(TeamStore.OwnerUserId, true, TeamDisableRequest.ConfirmText))).Ok);
        await Mode.LastClearing;
        _kit.PairingTokens!.Mint("Edge");
        var auditBefore = _audit.Entries.Count;
        var reasons = new ConcurrentDictionary<string, string>();
        using var other = new HeldConnection("sock-other", reasons);
        var reloads = new List<(string, string)>();
        Mode.Reloaded += (from, to) => reloads.Add((from, to));

        _kit.Exec("UPDATE team_state SET state = 'on', store_epoch = store_epoch + 1 WHERE id = 1");
        var answer = await Mode.EnableAsync(new TeamEnableArgs(null, null, OwnerPassword, null, true));

        Assert.Equal(TeamModeTexts.AlreadyOn, answer.Message);
        Assert.Equal("team mode turned on", reasons["sock-other"]);
        Assert.Empty(_kit.PairingTokens.List());
        Assert.Equal(PairingPinFile.TeamModeText, File.ReadAllText(_pinPath));
        Assert.Equal(auditBefore, _audit.Entries.Count);   // the tool wrote its own
        await Mode.PollAsync();
        Assert.Equal((TeamStates.Off, TeamStates.On), Assert.Single(reloads));
    }

    [Fact]
    public async Task A_turn_off_that_comes_after_the_support_tools_applies_the_tools_change_first()
    {
        await TurnOnAsync();
        var oldPin = _kit.Pairing!.CurrentPin;
        var reasons = new ConcurrentDictionary<string, string>();
        using var other = new HeldConnection("sock-other", reasons);

        _kit.Exec("UPDATE sessions SET ended_utc = $t, end_reason = 'team_off' WHERE ended_utc IS NULL", ("$t", TeamStore.Iso(_kit.Now)));
        _kit.Exec("UPDATE team_state SET state = 'off', store_epoch = store_epoch + 1 WHERE id = 1");
        var answer = await Mode.DisableAsync(new TeamDisableArgs(TeamStore.OwnerUserId, true, TeamDisableRequest.ConfirmText));

        Assert.Equal(TeamModeTexts.NotOn, answer.Message);
        Assert.Equal("team mode turned off", reasons["sock-other"]);
        Assert.NotEqual(oldPin, _kit.Pairing.CurrentPin);
        Assert.Equal(_kit.Pairing.CurrentPin, File.ReadAllText(_pinPath));
    }

    [Fact]
    public async Task A_refused_turn_off_still_ends_the_session_the_support_tool_ended()
    {
        var on = await TurnOnAsync();
        var user = _kit.AddUser("finn", BuiltInRoles.Developer);
        var (session, _) = _kit.Services.Sessions.Create(user, null, null);
        var reasons = new ConcurrentDictionary<string, string>();
        using var held = new HeldConnection("sock-finn", reasons, new AkmlSql.Engine.Team.Sessions.TeamPrincipal(user, session));

        EndByTheTool(session);
        var answer = await Mode.DisableAsync(new TeamDisableArgs(TeamStore.OwnerUserId, true, "turn off", CallerSessionId: on.SessionId));

        Assert.Equal(TeamModeTexts.ConfirmRequired, answer.Message);
        Assert.Equal("session ended: password_changed", reasons["sock-finn"]);
        Assert.False(_kit.Services.Sessions.Check(session, user).IsValid);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]   // the poll was first, while the request waited for its turn
    public async Task Somebody_whose_session_the_support_tool_just_ended_cannot_turn_team_mode_off(bool polledMeanwhile)
    {
        var on = await TurnOnAsync();

        EndByTheTool(on.SessionId!);
        if (polledMeanwhile) await Mode.PollAsync();
        var answer = await Mode.DisableAsync(new TeamDisableArgs(TeamStore.OwnerUserId, true, TeamDisableRequest.ConfirmText, CallerSessionId: on.SessionId));

        Assert.False(answer.Ok);
        Assert.Equal(AkmlSql.Engine.Team.Access.AccessGuard.SessionEndedText, answer.Message);
        Assert.Equal(TeamStates.On, Mode.State);
    }

    /// <summary>The owner's password is checked, or a history copied, between reading the state and writing the new one.</summary>
    [Fact]
    public async Task A_change_the_support_tool_makes_during_a_turn_on_is_not_lost()
    {
        _kit.Services.ActivationSteps.Add(new ToolChange(() =>
        {
            Assert.Equal(120, _kit.Services.Policy.Current().IdleMinutes);   // read, and kept for 5 seconds
            _kit.Exec("UPDATE policy SET idle_minutes = 7 WHERE id = 1");
            _kit.Exec("UPDATE team_state SET store_epoch = store_epoch + 1 WHERE id = 1");
        }));

        await TurnOnAsync();

        Assert.Equal(7, _kit.Services.Policy.Current().IdleMinutes);
        Assert.True(Mode.IsOn);
    }

    [Fact]
    public async Task A_change_that_could_not_be_read_is_read_at_the_next_poll()
    {
        await TurnOnAsync();
        var user = _kit.AddUser("finn", BuiltInRoles.Developer);
        var (session, _) = _kit.Services.Sessions.Create(user, null, null);

        EndByTheTool(session);
        _kit.Exec("ALTER TABLE sessions RENAME TO sessions_away");
        await Mode.PollAsync();
        _kit.Exec("ALTER TABLE sessions_away RENAME TO sessions");
        Assert.True(_kit.Services.Sessions.Check(session, user).IsValid);
        await Mode.PollAsync();

        Assert.False(_kit.Services.Sessions.Check(session, user).IsValid);
    }

    private sealed class ToolChange(Action change) : ITeamActivationStep
    {
        public string Name => "test.tool-change";

        public void Run(TeamServices team) => change();
    }

    private void EndByTheTool(string session)
    {
        _kit.Exec("UPDATE sessions SET ended_utc = $t, end_reason = 'password_changed' WHERE id = $id", ("$t", TeamStore.Iso(_kit.Now)), ("$id", session));
        _kit.Exec("UPDATE team_state SET store_epoch = store_epoch + 1 WHERE id = 1");
    }

    [Fact]
    public void A_start_up_in_state_on_publishes_the_team_text_never_a_pin()
    {
        _kit.SetState(TeamStates.On);

        _kit.Services.PublishPairingFile();

        Assert.Equal(PairingPinFile.TeamModeText, File.ReadAllText(_pinPath));
    }

    [Fact]
    public void A_start_up_not_in_state_on_publishes_the_pin()
    {
        File.WriteAllText(_pinPath, "stale");

        _kit.Services.PublishPairingFile();

        Assert.Equal(_kit.Pairing!.CurrentPin, File.ReadAllText(_pinPath));
    }

    // --- helpers ---------------------------------------------------------------------------------------

    private string Running(string sessionId, out CancellationTokenSource cts, out AkmlSql.Engine.Execution.SessionConnection conn)
    {
        _engine.Context.Sessions.UpdateSession(new ConnectionInfo { SessionId = sessionId, ConnectionString = ConnStr, DatabaseName = "Northwind" });
        conn = _engine.Context.SessionConnections!.GetOrCreate(sessionId, ConnStr);
        cts = new CancellationTokenSource();
        conn.RegisterQuery("q1", cts);
        Assert.True(conn.IsRunning);
        return sessionId;
    }

    private static async Task WaitForAsync(Func<bool> condition)
    {
        for (var i = 0; i < 300 && !condition(); i++) await Task.Delay(10);
        Assert.True(condition());
    }

    private sealed class CountingStep : ITeamActivationStep
    {
        public int Runs { get; private set; }

        public string Name => "test.counting";

        public void Run(TeamServices team) => Runs++;
    }

    /// <summary>A bridge connection held open on another flow, recording the reason it was closed with.</summary>
    private sealed class HeldConnection : IDisposable
    {
        private readonly TaskCompletionSource _release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly Task _flow;

        public HeldConnection(string socketId, ConcurrentDictionary<string, string> reasons,
            AkmlSql.Engine.Team.Sessions.TeamPrincipal? principal = null)
        {
            var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _flow = Task.Run(async () =>
            {
                using (BridgeConnection.Set(socketId))
                {
                    BridgeConnection.SetPrincipal(principal);
                    BridgeConnection.SetCloser(reason => { reasons.TryAdd(socketId, reason); return Task.CompletedTask; });
                    ready.SetResult();
                    await _release.Task;
                }
            });
            ready.Task.Wait(TimeSpan.FromSeconds(5));
        }

        public void Dispose()
        {
            _release.TrySetResult();
            _flow.Wait(TimeSpan.FromSeconds(5));
        }
    }
}
