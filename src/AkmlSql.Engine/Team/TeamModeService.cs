using System.Text.Json;
using AkmlSql.Core.Ipc.Messages;
using AkmlSql.Core.Team;
using AkmlSql.Engine.Pairing;
using AkmlSql.Engine.Team.Accounts;
using AkmlSql.Engine.Team.Audit;
using AkmlSql.Engine.Team.Backup;
using Serilog;

namespace AkmlSql.Engine.Team;

/// <summary>
/// What turning Team mode on is given (ipc-team.md §4.2 <c>TeamEnable</c>, plus where the caller is). <c>BySupport</c>: the
/// support tool, which gets no session and is audited as <c>support</c> (storage-and-backup.md §4).
/// </summary>
/// <param name="OwnerUsername">The first time only: the owner's sign-in name.</param>
/// <param name="OwnerDisplayName">The first time only.</param>
/// <param name="OwnerPassword">The first time: the owner's new password; later: the owner's password.</param>
/// <param name="BackupPassphrase">The first time only: at least 12 characters (storage-and-backup.md §2).</param>
/// <param name="IsOnServer">The caller's browser runs on the AKML server (research R23).</param>
public sealed record TeamEnableArgs(
    string? OwnerUsername,
    string? OwnerDisplayName,
    string? OwnerPassword,
    string? BackupPassphrase,
    bool IsOnServer,
    string? SourceAddress = null,
    string? BrowserLabel = null,
    bool BySupport = false);

/// <summary>What turning Team mode off is given; <c>BySupport</c>, the support tool (an elevated administrator on the server).</summary>
/// <param name="CallerUserId">Who asks; needs <c>team.manage</c>.</param>
/// <param name="Confirm">Must be <c>TURN OFF</c>.</param>
/// <param name="CallerSessionId">The caller's sign-in session, checked again: the store may have been changed since the request came in.</param>
public sealed record TeamDisableArgs(string? CallerUserId, bool IsOnServer, string? Confirm, bool BySupport = false, string? CallerSessionId = null);

/// <summary>The outcome of a transition; turning on also gives the caller an owner session. <c>ProblemFields</c>: beside each
/// problem of a first turn-on, the <see cref="TeamEnableFields"/> it is about.</summary>
public sealed record TeamTransitionResult(
    bool Ok,
    IReadOnlyList<string> Problems,
    string? Message,
    string? SessionToken = null,
    string? SessionId = null,
    UserRecord? Account = null,
    IReadOnlyList<string>? ProblemFields = null)
{
    public static TeamTransitionResult Refused(params string[] problems) => new(false, problems, problems.FirstOrDefault());

    public static TeamTransitionResult Refused(string field, IEnumerable<string> problems) => Refused(problems.Select(p => (field, p)).ToList());

    public static TeamTransitionResult Refused(IReadOnlyList<(string Field, string Text)> problems) =>
        new(false, problems.Select(p => p.Text).ToList(), problems.Select(p => p.Text).FirstOrDefault(), ProblemFields: problems.Select(p => p.Field).ToList());
}

/// <summary>The words of Team mode refusals, shown as they are.</summary>
public static class TeamModeTexts
{
    public const string NotWebMode = "Team mode needs the AKML SQL engine service that hosts the web edition.";
    public const string NotOnServer = "Turn Team mode on or off from a browser on the AKML server.";
    public const string AlreadyOn = "Team mode is already on.";
    public const string NotOn = "Team mode is not on.";
    public const string OwnerPasswordWrong = "The owner password is not correct.";

    /// <summary>Review R24: the owner is locked after too many wrong passwords (at sign-in or here).</summary>
    public const string OwnerLocked =
        "The owner account is locked after too many wrong passwords. Wait a few minutes, or unlock it with the support tool.";
    public const string NeedsTeamManage = "You don't have permission to turn off Team mode. Ask an administrator.";
    public const string ConfirmRequired = "Type TURN OFF to confirm.";
    public const string GraceNote = "Running statements get 30 seconds to finish.";
}

/// <summary>
/// Spec 048 (T023, T057, data-model §1.1, research R4/R5/R22/R23, amendment A2): the Team state — <c>never</c>, <c>on</c> or
/// <c>off</c> — read from <c>team_state</c>, and the transitions between them. Reading never creates the store: a missing
/// <c>team.db</c> is state <c>never</c>.
///
/// <para>Turning on (from a browser on the server, on a web-mode engine): the first time sets up the owner's account and the
/// backup key and runs the activation steps; later times check the owner's password. Then every pairing is revoked, the PIN
/// file says sign-in is required, every other connection closes with "team mode turned on", the page manifest says
/// <c>teamMode: true</c>, the caller gets an owner session, and the engine sessions are cleared in the background — a running
/// statement gets 30 s. Turning off (<c>team.manage</c>, on the server, "TURN OFF") ends every session, closes every connection
/// with "team mode turned off", mints a new PIN on LAN and clears the engine sessions the same way.</para>
///
/// <para>The support tool changes the store from outside the engine and bumps <c>store_epoch</c>; <see cref="Poll"/> notices,
/// reloads sessions and permissions, and when the state changed runs the same side effects — writing no audit entry, because
/// the tool wrote its own (SC-009). The tool never runs the activation steps: they copy the engine account's classic data, so
/// the engine runs the ones still owed itself (<see cref="RunPendingActivationAsync"/>).</para>
/// </summary>
public sealed class TeamModeService : IDisposable
{
    /// <summary>How the support tool is named in audit entries (SC-009).</summary>
    public const string SupportActor = "support";

    /// <summary>
    /// The longest an owed activation step waits for its next try. A step that failed is tried again at the next poll; after
    /// that the wait doubles from 10 seconds up to this.
    /// </summary>
    public static readonly TimeSpan ActivationRetryLimit = TimeSpan.FromMinutes(10);

    private readonly TeamStore _store;
    private readonly TeamServices? _team;
    private readonly object _lock = new();
    // A poll that read a turn-on of this engine before the engine had noted it took it for the support tool's, and closed the
    // connection of the browser that had just turned Team mode on (found with the UI test of 2026-12-29).
    private readonly object _ownWrite = new();
    private readonly SemaphoreSlim _transition = new(1, 1);
    private Timer? _poll;
    private string _state = TeamStates.Never;
    private bool _activated;
    private long _epoch;
    private int _activationSettled;   // 1 once this process has seen every activation step recorded
    // Under _transition: the tries in a row that left a step owed, when the last one was and when the next is due (store clock).
    private int _activationFailures;
    private DateTimeOffset _activationTried;
    private DateTimeOffset _activationDue;

    public TeamModeService(TeamStore store, TeamServices? team = null)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _team = team;
        Refresh();
    }

    /// <summary>Raised with (previous, current) state when the store was changed by someone other than this engine.</summary>
    public event Action<string, string>? Reloaded;

    public string State
    {
        get { lock (_lock) return _state; }
    }

    public bool IsOn => State == TeamStates.On;

    /// <summary>Team mode has been turned on at least once; per-user data then lives in the Team store (research R4).</summary>
    public bool IsActivated
    {
        get { lock (_lock) return _activated; }
    }

    public long StoreEpoch
    {
        get { lock (_lock) return _epoch; }
    }

    /// <summary>The background clearing of the last transition (amendment A2); completed when there is none.</summary>
    public Task LastClearing { get; private set; } = Task.CompletedTask;

    /// <summary>Re-reads <c>team_state</c>. Returns true when <c>store_epoch</c> changed since the last read.</summary>
    public bool Refresh()
    {
        string state = TeamStates.Never;
        bool activated = false;
        long epoch = 0;
        using (var conn = _store.OpenIfExists())
        {
            if (conn != null)
            {
                using var cmd = conn.CreateCommand();
                cmd.CommandText = "SELECT state, activated_utc, store_epoch FROM team_state WHERE id = 1";
                using var reader = cmd.ExecuteReader();
                if (reader.Read())
                {
                    state = reader.GetString(0);
                    activated = !reader.IsDBNull(1);
                    epoch = reader.GetInt64(2);
                }
            }
        }

        lock (_lock)
        {
            var changed = epoch != _epoch;
            _state = state;
            _activated = activated;
            _epoch = epoch;
            return changed;
        }
    }

    /// <summary>The engine changed the store itself: take the new values without raising <see cref="Reloaded"/>.</summary>
    public void NoteOwnWrite() => Refresh();

    /// <summary>
    /// Polls <c>store_epoch</c> (every 5 s in the engine). Only the engine that hosts the store polls it, so this is also where
    /// that engine first runs the activation steps it still owes — before it serves a request, unless a step fails.
    /// </summary>
    /// <remarks>Code review of PR #262 (second round): async all the way — the steps copy history asynchronously, and the poll
    /// no longer blocks a thread-pool thread on them (CLAUDE.md, Async patterns).</remarks>
    public async Task StartPollingAsync(TimeSpan interval)
    {
        _poll?.Dispose();
        await RunPendingActivationAsync().ConfigureAwait(false);
        _poll = new Timer(_ => _ = PollAsync(), null, interval, interval);
    }

    /// <summary>One poll: applies a change someone else made to the store, then runs the activation steps still owed. Never
    /// throws: the timer does not observe it.</summary>
    public async Task PollAsync()
    {
        try
        {
            TakeOutsideChange();
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "TeamModeService: could not read the Team store's state");
        }

        // After the transition's side effects, so a slow or failing copy never delays closing the connections.
        try
        {
            await RunPendingActivationAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "TeamModeService: running the owed activation steps failed");
        }
    }

    /// <summary>
    /// Spec 048 (research R4, storage-and-backup.md §1): runs the activation steps not yet recorded, in this process — so with
    /// this process's Windows account, whose classic history, styles and snippets they copy. Only the engine that hosts the
    /// store calls it, when it starts polling and at each poll until every step is recorded. The support tool never does: it
    /// runs as whoever started it, and its first <c>team on</c> leaves the steps to the engine (review R02).
    ///
    /// <para>A step that fails does not hold back the others: the copies do not depend on each other. It is tried again at
    /// the next poll, and after that less and less often (<see cref="ActivationRetryWait"/>), so a classic database that
    /// cannot be read costs one try and one warning every ten minutes, not every poll. Returns false while a step is still
    /// owed: a transition is running, a step failed, or the next try is not due yet.</para>
    /// </summary>
    public async Task<bool> RunPendingActivationAsync()
    {
        if (_team is not { WebMode: true } team || !IsActivated) return false;
        if (Volatile.Read(ref _activationSettled) == 1) return true;
        // One at a time: timer ticks may overlap a long copy, and an in-app turn-on runs the steps itself.
        if (!await _transition.WaitAsync(0).ConfigureAwait(false)) return false;
        try
        {
            var now = _store.Now();
            // Waiting after a failure. A clock that was set back does not make the wait longer.
            if (_activationFailures > 0 && now >= _activationTried && now < _activationDue) return false;

            var owed = await RunEachActivationStepAsync(team).ConfigureAwait(false);
            if (owed == 0)
            {
                _activationFailures = 0;
                Volatile.Write(ref _activationSettled, 1);
                return true;
            }

            var wait = ActivationRetryWait(++_activationFailures);
            _activationTried = now;
            _activationDue = now + wait;
            Log.Warning("TeamModeService: {Owed} activation step(s) still owed; the next try is {When}", owed,
                wait == TimeSpan.Zero ? "at the next poll" : $"in {wait.TotalSeconds:0} s");
            return false;
        }
        finally
        {
            _transition.Release();
        }
    }

    /// <summary>
    /// Runs every activation step not yet recorded, each on its own: a failure is logged and leaves that step owed, without
    /// holding back the others. Returns how many are still owed. Code review of PR #262: the in-app turn-on ran them all with
    /// one await, so the first failure (a corrupt or locked classic history.db) escaped the turn-on after the owner's account
    /// and passphrase were written, Team mode stayed "never" and every retry failed the same way.
    /// </summary>
    private static async Task<int> RunEachActivationStepAsync(TeamServices team)
    {
        var owed = 0;
        foreach (var step in team.ActivationSteps.ToArray())
        {
            try
            {
                await TeamActivation.RunPendingAsync(team, new[] { step }).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                owed++;
                Log.Warning(ex, "TeamModeService: the activation step {Step} failed", step.Name);
            }
        }
        return owed;
    }

    /// <summary>
    /// How long an owed step waits after <paramref name="failures"/> tries in a row failed: nothing after the first (the next
    /// poll), then 10 s, 20 s, 40 s … up to <see cref="ActivationRetryLimit"/>.
    /// </summary>
    internal static TimeSpan ActivationRetryWait(int failures)
    {
        if (failures <= 1) return TimeSpan.Zero;
        var seconds = 5d * Math.Pow(2, Math.Min(failures - 1, 30));
        return seconds >= ActivationRetryLimit.TotalSeconds ? ActivationRetryLimit : TimeSpan.FromSeconds(seconds);
    }

    // ---------------------------------------------------------------- transitions

    public async Task<TeamTransitionResult> EnableAsync(TeamEnableArgs args)
    {
        ArgumentNullException.ThrowIfNull(args);
        var team = _team ?? throw new InvalidOperationException("Team transitions need the Team services.");
        if (!team.WebMode) return TeamTransitionResult.Refused(TeamModeTexts.NotWebMode);
        if (!args.IsOnServer) return TeamTransitionResult.Refused(TeamModeTexts.NotOnServer);

        await _transition.WaitAsync().ConfigureAwait(false);
        try
        {
            TakeOutsideChange();
            if (IsOn) return TeamTransitionResult.Refused(TeamModeTexts.AlreadyOn);
            var firstTime = State == TeamStates.Never;

            var refusal = firstTime ? SetUpOwner(team, args) : CheckOwnerPassword(team, args);
            if (refusal != null) return refusal;
            // The steps copy the classic data of the engine account (storage-and-backup.md §1). The support tool runs as
            // whoever started it, so it leaves them owed: the engine runs them at its next poll, or when it starts (review R02).
            // A step that fails stays owed and the poll tries it again (RunPendingActivationAsync); the turn-on itself goes ahead.
            if (firstTime && !args.BySupport)
            {
                var owed = await RunEachActivationStepAsync(team).ConfigureAwait(false);
                if (owed == 0) Volatile.Write(ref _activationSettled, 1);
                else Log.Warning("TeamModeService: Team mode turned on with {Owed} activation step(s) still owed; the poll tries them again", owed);
            }

            WriteState(TeamStates.On);
            team.Audit.Write(new AuditEvent
            {
                Event = AuditEvents.TeamEnabled,
                Outcome = AuditOutcomes.Succeeded,
                UserId = args.BySupport ? null : TeamStore.OwnerUserId,
                Username = args.BySupport ? SupportActor : null,
                SourceAddress = args.SourceAddress,
                Details = JsonSerializer.Serialize(new { first = firstTime }),
            });

            if (args.BySupport)
            {
                // The tool has no browser to sign in; a running engine applies the rest at its next poll.
                ApplySideEffects(team, TeamStates.On, exceptCurrent: false);
                return new TeamTransitionResult(true, Array.Empty<string>(), TeamModeTexts.GraceNote, Account: team.Accounts.Get(TeamStore.OwnerUserId));
            }

            team.Accounts.RecordSuccess(TeamStore.OwnerUserId, rehash: null);
            var (sessionId, token) = team.Sessions.Create(TeamStore.OwnerUserId, args.SourceAddress, args.BrowserLabel);
            ApplySideEffects(team, TeamStates.On, exceptCurrent: true);
            Log.Information("Team mode turned on ({First})", firstTime ? "first time" : "again");
            return new TeamTransitionResult(true, Array.Empty<string>(), TeamModeTexts.GraceNote, token, sessionId,
                team.Accounts.Get(TeamStore.OwnerUserId));
        }
        finally
        {
            _transition.Release();
        }
    }

    public async Task<TeamTransitionResult> DisableAsync(TeamDisableArgs args)
    {
        ArgumentNullException.ThrowIfNull(args);
        var team = _team ?? throw new InvalidOperationException("Team transitions need the Team services.");

        await _transition.WaitAsync().ConfigureAwait(false);
        try
        {
            var changed = TakeOutsideChange();
            if (!IsOn) return TeamTransitionResult.Refused(TeamModeTexts.NotOn);
            if (!args.BySupport)
            {
                // The request was let in before the change, which the poll may have applied meanwhile: the session it came with may be
                // one the tool has ended.
                var valid = args.CallerSessionId is { } session ? team.Sessions.Check(session, args.CallerUserId ?? string.Empty).IsValid : !changed;
                if (!valid)
                    return TeamTransitionResult.Refused(Access.AccessGuard.SessionEndedText);
                var access = string.IsNullOrEmpty(args.CallerUserId) ? null : team.Permissions.Get(args.CallerUserId!);
                if (access == null || !access.Permissions.Contains(TeamPermissions.TeamManage))
                    return TeamTransitionResult.Refused(TeamModeTexts.NeedsTeamManage);
                if (!args.IsOnServer) return TeamTransitionResult.Refused(TeamModeTexts.NotOnServer);
                if (!string.Equals(args.Confirm, TeamDisableRequest.ConfirmText, StringComparison.Ordinal))
                    return TeamTransitionResult.Refused(TeamModeTexts.ConfirmRequired);
            }

            WriteState(TeamStates.Off);
            team.Audit.Write(new AuditEvent
            {
                Event = AuditEvents.TeamDisabled,
                Outcome = AuditOutcomes.Succeeded,
                UserId = args.BySupport ? null : args.CallerUserId,
                Username = args.BySupport ? SupportActor : null,
            });
            team.Sessions.EndAll("team_off", closeOutside: false);
            ApplySideEffects(team, TeamStates.Off, exceptCurrent: false);
            Log.Information("Team mode turned off by {User}", args.CallerUserId);
            return new TeamTransitionResult(true, Array.Empty<string>(), TeamModeTexts.GraceNote);
        }
        finally
        {
            _transition.Release();
        }
    }

    // ---------------------------------------------------------------- helpers

    /// <summary>
    /// Reads the state and applies what somebody else changed in the store (the support tool). The poll and both transitions come
    /// through here: a transition that only read the new state took the change over without a word, and the next poll saw nothing
    /// new. True when there was such a change.
    /// </summary>
    private bool TakeOutsideChange()
    {
        string previous, current;
        lock (_ownWrite)
        {
            previous = State;
            var epoch = StoreEpoch;
            if (!Refresh()) return false;
            current = State;
            try
            {
                ApplyOutsideChange(previous, current);   // all of it before a transition can write the next state
            }
            catch
            {
                lock (_lock) _epoch = epoch;   // the next poll reads the sessions again
                throw;
            }
        }
        Reloaded?.Invoke(previous, current);
        return true;
    }

    private static TeamTransitionResult? SetUpOwner(TeamServices team, TeamEnableArgs args)
    {
        // UI test 2026-12-29, SI-9: everything is checked before anything is written, and one answer names every problem.
        var username = args.OwnerUsername?.Trim() ?? string.Empty;
        var display = string.IsNullOrWhiteSpace(args.OwnerDisplayName) ? username : args.OwnerDisplayName!;
        var problems = new List<(string Field, string Text)>();
        if (!AccountStore.IsUsername(username)) problems.Add((TeamEnableFields.Username, AccountTexts.UsernameRule));
        if (!string.IsNullOrWhiteSpace(args.OwnerDisplayName) && !AccountStore.IsDisplayName(display)) problems.Add((TeamEnableFields.DisplayName, AccountTexts.DisplayNameRule));
        problems.AddRange(PasswordPolicy.Check(args.OwnerPassword ?? string.Empty, username, team.Policy.Get().PasswordMinLength)
            .Select(text => (TeamEnableFields.Password, text)));
        if (string.IsNullOrEmpty(args.BackupPassphrase) || args.BackupPassphrase.Length < BackupKeyStore.MinPassphraseLength)
            problems.Add((TeamEnableFields.Passphrase, BackupKeyStore.TooShortText));
        if (problems.Count > 0) return TeamTransitionResult.Refused(problems);

        team.Store.EnsureCreated();
        var owner = team.Accounts.Get(TeamStore.OwnerUserId)!;
        var update = team.Accounts.Update(owner.Id, new UserEdit
        {
            Username = username,
            DisplayName = display,
            Email = owner.Email,
            RoleIds = owner.RoleIds.Contains(BuiltInRoles.Administrator) ? owner.RoleIds : owner.RoleIds.Append(BuiltInRoles.Administrator).ToList(),
            RowVersion = owner.RowVersion,
        }, TeamStore.OwnerUserId);
        if (!update.Ok) return TeamTransitionResult.Refused(TeamEnableFields.Username, update.Problems);

        var password = team.Accounts.SetPasswordChecked(TeamStore.OwnerUserId, args.OwnerPassword!, mustChange: false);
        if (!password.Ok) return TeamTransitionResult.Refused(TeamEnableFields.Password, password.Problems);

        var backup = team.BackupKey.SetPassphrase(args.BackupPassphrase);
        return backup.Count > 0 ? TeamTransitionResult.Refused(TeamEnableFields.Passphrase, backup) : null;
    }

    /// <summary>
    /// Turning on again needs the owner's password. Review R24: under the sign-in throttle of the caller's address, refused
    /// while the owner is locked, and a wrong password counts towards the owner's lock like a failed sign-in; every refusal
    /// is audited as a failed <c>team.enabled</c>.
    /// </summary>
    private static TeamTransitionResult? CheckOwnerPassword(TeamServices team, TeamEnableArgs args)
    {
        if (team.Throttle.IsThrottled(args.SourceAddress))
            return RefusedTurnOn(team, args, "throttled", Accounts.SignInService.ThrottledText);
        var owner = team.Accounts.Get(TeamStore.OwnerUserId);
        if (owner != null && owner.IsLocked(team.Store.Now()))
        {
            team.Throttle.RecordFailure(args.SourceAddress);
            return RefusedTurnOn(team, args, "locked", TeamModeTexts.OwnerLocked);
        }
        if (owner != null && team.Hasher.Verify(args.OwnerPassword ?? string.Empty, owner.PasswordHash) != PasswordVerification.Failed)
            return null;

        team.Throttle.RecordFailure(args.SourceAddress);
        if (owner != null) team.Accounts.CountWrongPassword(owner, args.SourceAddress);
        return RefusedTurnOn(team, args, "wrong_owner_password", TeamModeTexts.OwnerPasswordWrong, TeamEnableFields.Password);
    }

    private static TeamTransitionResult RefusedTurnOn(TeamServices team, TeamEnableArgs args, string reason, string text, string field = "")
    {
        team.Audit.Write(new AuditEvent
        {
            Event = AuditEvents.TeamEnabled,
            Outcome = AuditOutcomes.Failed,
            UserId = args.BySupport ? null : TeamStore.OwnerUserId,
            Username = args.BySupport ? SupportActor : null,
            SourceAddress = args.SourceAddress,
            Details = JsonSerializer.Serialize(new { reason }),
        });
        return TeamTransitionResult.Refused(field, new[] { text });
    }

    private void WriteState(string state)
    {
        bool changedMeanwhile;
        lock (_ownWrite)
        {
            var epoch = StoreEpoch;
            using (var conn = _store.Open())
            {
                TeamStore.Exec(conn,
                    "UPDATE team_state SET state = $s, activated_utc = COALESCE(activated_utc, CASE WHEN $s = 'on' THEN $t END), " +
                    "store_epoch = store_epoch + 1 WHERE id = 1", null,
                    ("$s", state), ("$t", TeamStore.Iso(_store.Now())));
            }
            NoteOwnWrite();
            changedMeanwhile = StoreEpoch != epoch + 1;
        }
        // The support tool wrote too since this transition read the state. The transition closes the connections itself.
        if (changedMeanwhile && _team is { } team) ReadAgain(team, closeEnded: false);
    }

    /// <summary>Forgets what this process remembers of the store, which somebody else changed.</summary>
    private static void ReadAgain(TeamServices team, bool closeEnded)
    {
        team.Policy.Invalidate();
        team.Connections.Shared.Invalidate();
        team.Permissions.InvalidateAll();
        team.Sessions.Reload(closeEnded);
    }

    /// <summary>What every transition into <paramref name="state"/> does outside the store, in-app or from the support tool.</summary>
    private void ApplySideEffects(TeamServices team, string state, bool exceptCurrent)
    {
        var on = state == TeamStates.On;
        team.Permissions.InvalidateAll();
        // Code review of PR #262: the engine-account strings go with the sessions a transition clears.
        AkmlSql.Engine.Team.Connections.EngineAccountConnections.Clear();
        // Research R5: no pairing outlives a turn-on, however it was made (in the browser or by the support tool).
        if (on) team.PairingTokens?.RevokeAll();
        BridgeConnection.CloseAll(on ? "team mode turned on" : "team mode turned off", exceptCurrent);
        if (!on) team.Pairing?.RegeneratePin();
        team.PublishPairingFile();
        team.PageManifest?.Update(on);

        // Amendment A2: the clearing runs after the reply, in the background, and logs its outcome.
        LastClearing = Task.Run(async () =>
        {
            try
            {
                var cancelled = await team.ClearEngineSessionsWithGraceAsync(TeamServices.TransitionGrace).ConfigureAwait(false);
                Log.Information("Team transition ({State}): engine sessions cleared, {Cancelled} statement(s) cancelled after the grace", state, cancelled);
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "Team transition ({State}): clearing the engine sessions failed", state);
            }
        });
    }

    private void ApplyOutsideChange(string previous, string current)
    {
        if (_team is not { } team) return;
        var stateChanged = previous != current;
        if (stateChanged && (current == TeamStates.On || previous == TeamStates.On))
        {
            // The connections close with the transition's reason; the sessions the tool ended are then only reloaded.
            ApplySideEffects(team, current, exceptCurrent: false);
            ReadAgain(team, closeEnded: false);
            Log.Information("TeamModeService: the support tool changed Team mode {Previous} -> {Current}", previous, current);
        }
        else
        {
            ReadAgain(team, closeEnded: true);
        }
    }

    public void Dispose() => _poll?.Dispose();
}
