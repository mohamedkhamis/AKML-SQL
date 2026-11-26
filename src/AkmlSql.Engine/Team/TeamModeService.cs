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
public sealed record TeamDisableArgs(string? CallerUserId, bool IsOnServer, string? Confirm, bool BySupport = false);

/// <summary>The outcome of a transition; turning on also gives the caller an owner session.</summary>
public sealed record TeamTransitionResult(
    bool Ok,
    IReadOnlyList<string> Problems,
    string? Message,
    string? SessionToken = null,
    string? SessionId = null,
    UserRecord? Account = null)
{
    public static TeamTransitionResult Refused(params string[] problems) => new(false, problems, problems.FirstOrDefault());

    public static TeamTransitionResult Refused(IReadOnlyList<string> problems) => new(false, problems, problems.FirstOrDefault());
}

/// <summary>The words of Team mode refusals, shown as they are.</summary>
public static class TeamModeTexts
{
    public const string NotWebMode = "Team mode needs the AKML SQL engine service that hosts the web edition.";
    public const string NotOnServer = "Turn Team mode on or off from a browser on the AKML server.";
    public const string AlreadyOn = "Team mode is already on.";
    public const string NotOn = "Team mode is not on.";
    public const string OwnerPasswordWrong = "The owner password is not correct.";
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
/// the tool wrote its own (SC-009).</para>
/// </summary>
public sealed class TeamModeService : IDisposable
{
    /// <summary>How the support tool is named in audit entries (SC-009).</summary>
    public const string SupportActor = "support";

    private readonly TeamStore _store;
    private readonly TeamServices? _team;
    private readonly object _lock = new();
    private readonly SemaphoreSlim _transition = new(1, 1);
    private Timer? _poll;
    private string _state = TeamStates.Never;
    private bool _activated;
    private long _epoch;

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

    /// <summary>Polls <c>store_epoch</c> (every 5 s in the engine).</summary>
    public void StartPolling(TimeSpan interval)
    {
        _poll?.Dispose();
        _poll = new Timer(_ => Poll(), null, interval, interval);
    }

    /// <summary>One poll: applies a change someone else made to the store.</summary>
    public void Poll()
    {
        try
        {
            var previous = State;
            if (!Refresh()) return;
            var current = State;
            ApplyOutsideChange(previous, current);
            Reloaded?.Invoke(previous, current);
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "TeamModeService: could not read the Team store's state");
        }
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
            Refresh();
            if (IsOn) return TeamTransitionResult.Refused(TeamModeTexts.AlreadyOn);
            var firstTime = State == TeamStates.Never;

            var refusal = firstTime ? SetUpOwner(team, args) : CheckOwnerPassword(team, args.OwnerPassword);
            if (refusal != null) return refusal;
            if (firstTime) await TeamActivation.RunPendingAsync(team, team.ActivationSteps).ConfigureAwait(false);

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
            Refresh();
            if (!IsOn) return TeamTransitionResult.Refused(TeamModeTexts.NotOn);
            if (!args.BySupport)
            {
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

    private static TeamTransitionResult? SetUpOwner(TeamServices team, TeamEnableArgs args)
    {
        var username = args.OwnerUsername?.Trim() ?? string.Empty;
        var problems = new List<string>(PasswordPolicy.Check(args.OwnerPassword ?? string.Empty, username, team.Policy.Get().PasswordMinLength));
        if (string.IsNullOrEmpty(args.BackupPassphrase) || args.BackupPassphrase.Length < BackupKeyStore.MinPassphraseLength)
            problems.Add(BackupKeyStore.TooShortText);
        if (problems.Count > 0) return TeamTransitionResult.Refused(problems);

        team.Store.EnsureCreated();
        var owner = team.Accounts.Get(TeamStore.OwnerUserId)!;
        var update = team.Accounts.Update(owner.Id, new UserEdit
        {
            Username = username,
            DisplayName = string.IsNullOrWhiteSpace(args.OwnerDisplayName) ? username : args.OwnerDisplayName!,
            Email = owner.Email,
            RoleIds = owner.RoleIds.Contains(BuiltInRoles.Administrator) ? owner.RoleIds : owner.RoleIds.Append(BuiltInRoles.Administrator).ToList(),
            RowVersion = owner.RowVersion,
        }, TeamStore.OwnerUserId);
        if (!update.Ok) return TeamTransitionResult.Refused(update.Problems);

        var password = team.Accounts.SetPasswordChecked(TeamStore.OwnerUserId, args.OwnerPassword!, mustChange: false);
        if (!password.Ok) return TeamTransitionResult.Refused(password.Problems);

        var backup = team.BackupKey.SetPassphrase(args.BackupPassphrase);
        return backup.Count > 0 ? TeamTransitionResult.Refused(backup) : null;
    }

    private static TeamTransitionResult? CheckOwnerPassword(TeamServices team, string? password)
    {
        var owner = team.Accounts.Get(TeamStore.OwnerUserId);
        return owner != null && team.Hasher.Verify(password ?? string.Empty, owner.PasswordHash) != PasswordVerification.Failed
            ? null
            : TeamTransitionResult.Refused(TeamModeTexts.OwnerPasswordWrong);
    }

    private void WriteState(string state)
    {
        using (var conn = _store.Open())
        {
            TeamStore.Exec(conn,
                "UPDATE team_state SET state = $s, activated_utc = COALESCE(activated_utc, CASE WHEN $s = 'on' THEN $t END), " +
                "store_epoch = store_epoch + 1 WHERE id = 1", null,
                ("$s", state), ("$t", TeamStore.Iso(_store.Now())));
        }
        NoteOwnWrite();
    }

    /// <summary>What every transition into <paramref name="state"/> does outside the store, in-app or from the support tool.</summary>
    private void ApplySideEffects(TeamServices team, string state, bool exceptCurrent)
    {
        var on = state == TeamStates.On;
        team.Permissions.InvalidateAll();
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
            team.Sessions.Reload(closeEnded: false);
            Log.Information("TeamModeService: the support tool changed Team mode {Previous} -> {Current}", previous, current);
        }
        else
        {
            team.Sessions.Reload();
            team.Permissions.InvalidateAll();
        }
    }

    public void Dispose() => _poll?.Dispose();
}
