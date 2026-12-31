using AkmlSql.Engine.Pairing;
using AkmlSql.Engine.Team.Access;
using AkmlSql.Engine.Team.Accounts;
using AkmlSql.Engine.Team.Audit;
using AkmlSql.Engine.Team.Backup;
using AkmlSql.Engine.Team.Secrets;
using AkmlSql.Engine.Team.Sessions;
using Serilog;

namespace AkmlSql.Engine.Team;

/// <summary>
/// Spec 048 (T023, T057): the composition holder for everything Team mode and the saved-queries library need, built once per
/// engine and carried on <see cref="RpcContext.Team"/>. A web-mode engine (<c>--web</c>, normally the AkmlSqlWebEngine service)
/// has <see cref="WebMode"/> set and may turn Team mode on; an SSMS-started engine uses the store only for the owner's library.
/// Building an unactivated store creates nothing on disk; an activated web store also opens its audit and starts retention.
/// </summary>
public sealed class TeamServices : IDisposable
{
    /// <summary>Amendment A2: how long a running statement may go on after a Team transition before it is cancelled.</summary>
    public static readonly TimeSpan TransitionGrace = TimeSpan.FromSeconds(30);

    private static readonly TimeSpan GracePoll = TimeSpan.FromMilliseconds(100);
    private static readonly TimeSpan CloseWait = TimeSpan.FromSeconds(2);

    private readonly Func<DateTimeOffset> _clock;

    private TeamServices(TeamStoreLocation location, bool webMode, TeamStore store, TeamSecretVault secrets,
        BearerTokenStore? pairingTokens, PairingService? pairing, IKeyProtector backupProtector, int kdfIterations, Func<DateTimeOffset> clock)
    {
        _clock = clock;
        Location = location;
        WebMode = webMode;
        Store = store;
        Secrets = secrets;
        PairingTokens = pairingTokens;
        Pairing = pairing;

        var audit = new ForwardingAuditLog(() => Audit);
        Permissions = new TeamPermissionCache(store);
        Policy = new TeamPolicyStore(store);
        Hasher = new PasswordHasher(kdfIterations);
        Accounts = new AccountStore(store, Hasher, audit, Policy);
        Roles = new RoleStore(store);
        Throttle = new SignInThrottle(clock);
        SignIn = new SignInService(Accounts, Hasher, Throttle, audit, Policy, clock);
        Sessions = new TeamSessions(store, Policy, audit, new EngineSessionEnvironment(() => Context), clock);
        BackupKey = new BackupKeyStore(location.KeysFolder, backupProtector, kdfIterations);
        Backups = new BackupService(this);
        Notifier = new TeamNotifier();
        Library = new Library.LibraryStore(store, audit, () => WebMode && Mode.IsOn);
        Mode = new TeamModeService(store, this);
        SessionCheck = Sessions;
        History = new TeamHistory(this);
        Connections = new Connections.TeamConnections(this);
        Preferences = new Content.PreferenceStore(store);
        Content = new Content.UserContent(this);
        TeamContent = new Content.TeamContentService(this);
        ActivationSteps.Add(new CopyClassicHistoryStep());
        ActivationSteps.Add(new Content.CopyClassicContentStep());
        // An activated web store opens its audit at once. The activation steps it still owes are not run here: the support tool
        // builds these services too, under another Windows account. The hosting engine runs them when it starts polling
        // (TeamModeService.RunPendingActivationAsync; review R02).
        if (WebMode && Mode.IsActivated) _ = Audit;

        // Every account change is seen by the next request; a change of roles or status may take away a shared connection (FR-030).
        Accounts.Changed += userId =>
        {
            Permissions.Invalidate(userId);
            Connections.Recheck(userIds: new[] { userId });
        };
    }

    public TeamStoreLocation Location { get; }

    /// <summary>A web-mode engine: it advertises <c>team.v1</c> and may turn Team mode on.</summary>
    public bool WebMode { get; }

    public TeamStore Store { get; }

    public TeamSecretVault Secrets { get; }

    public TeamModeService Mode { get; }

    private readonly object _auditLock = new();
    private AuditLog? _auditStore;
    private IAuditLog? _auditOverride;

    /// <summary>The durable audit after activation, including while Team mode is off. Tests may supply a recorder.</summary>
    public IAuditLog Audit
    {
        get
        {
            lock (_auditLock)
            {
                if (_auditOverride != null) return _auditOverride;
                if (WebMode && Mode.IsActivated) return _auditStore ??= new AuditLog(Store, () => Policy.Get().AuditRetentionDays);
                return NullAuditLog.Instance;
            }
        }
        set { lock (_auditLock) _auditOverride = value; }
    }

    /// <summary>Each user's effective permissions (T030); invalidated by every change to roles, grants or users.</summary>
    public TeamPermissionCache Permissions { get; }

    /// <summary>Whether a sign-in session is valid: <see cref="Sessions"/>.</summary>
    public ISignInSessionCheck SessionCheck { get; set; }

    public TeamPolicyStore Policy { get; }

    public PasswordHasher Hasher { get; }

    public AccountStore Accounts { get; }

    public RoleStore Roles { get; }

    public SignInThrottle Throttle { get; }

    public SignInService SignIn { get; }

    public TeamSessions Sessions { get; }

    public BackupKeyStore BackupKey { get; }
    public BackupService Backups { get; }

    public TeamNotifier Notifier { get; }

    /// <summary>Spec 048 (US2): the saved-queries library — the owner's without Team mode, each user's with it.</summary>
    public Library.LibraryStore Library { get; }

    private Timer? _libraryPurge;

    /// <summary>Spec 048 (US3): the Team store's per-user history, used by browsers once Team mode has been turned on.</summary>
    public TeamHistory History { get; }

    /// <summary>Spec 048 (US5): shared connections and their grants, personal connections, and the gate every Team connect goes through.</summary>
    public Connections.TeamConnections Connections { get; }

    public Content.PreferenceStore Preferences { get; }
    public Content.UserContent Content { get; }
    public Content.TeamContentService TeamContent { get; }

    /// <summary>Spec 048 (T078): removes what has been in Recently deleted for more than 30 days, at start and then daily.</summary>
    public void StartLibraryPurge(TimeSpan every)
    {
        _libraryPurge?.Dispose();
        _libraryPurge = new Timer(_ =>
        {
            try
            {
                var purged = Library.PurgeExpired();
                if (purged > 0) Log.Information("Library: removed {Count} item(s) deleted more than 30 days ago", purged);
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "Library: the Recently deleted purge failed");
            }
        }, null, TimeSpan.FromMinutes(1), every);
    }

    /// <summary>The bridge's pairing tokens (LAN mode); revoked when Team mode turns on.</summary>
    public BearerTokenStore? PairingTokens { get; }

    /// <summary>The bridge's PIN service (LAN mode); a new PIN is minted when Team mode turns off.</summary>
    public PairingService? Pairing { get; }

    /// <summary>The published PIN file (LAN mode); it holds the Team text while Team mode is on.</summary>
    public PairingPinFile? PinFile { get; set; }

    /// <summary>The install's page manifest (<see cref="Team.PageManifest.ForThisEngine"/> in the engine; tests set their own).</summary>
    public PageManifest? PageManifest { get; set; }

    /// <summary>The steps run once, the first time Team mode is turned on (R4). Later stories add theirs.</summary>
    public List<ITeamActivationStep> ActivationSteps { get; } = new();

    /// <summary>How the grace waits (tests replace it to drive a fake clock).</summary>
    public Func<TimeSpan, Task> Delay { get; set; } = Task.Delay;

    /// <summary>The engine's shared state, set by <see cref="EngineComposition.Build"/>; null until then.</summary>
    public RpcContext? Context { get; private set; }

    internal void Attach(RpcContext context) => Context = context ?? throw new ArgumentNullException(nameof(context));

    /// <param name="keyProtector">Protects the master key (DPAPI in the engine); tests pass a stand-in, used for the backup key too.</param>
    /// <param name="kdfIterations">PBKDF2 iterations for passwords and the backup key: 600,000 in the engine; tests lower it.</param>
    public static TeamServices Create(
        TeamStoreLocation location,
        bool webMode,
        BearerTokenStore? pairingTokens = null,
        PairingService? pairing = null,
        IKeyProtector? keyProtector = null,
        Func<DateTimeOffset>? clock = null,
        IKeyProtector? backupKeyProtector = null,
        int kdfIterations = PasswordHasher.Iterations)
    {
        ArgumentNullException.ThrowIfNull(location);
        var now = clock ?? (() => DateTimeOffset.UtcNow);
        var store = new TeamStore(location, now);
        var protector = keyProtector ?? DefaultProtector(TeamSecretVault.MasterKeyEntropy);
        var backup = backupKeyProtector ?? keyProtector ?? DefaultProtector(BackupKeyStore.Entropy);
        var secrets = new TeamSecretVault(location.KeysFolder, protector);
        return new TeamServices(location, webMode, store, secrets, pairingTokens, pairing, backup, kdfIterations, now);
    }

    /// <summary>
    /// Spec 048 (research R5): what the PIN file says — the Team text while Team mode is on (never a PIN then), otherwise the
    /// current PIN. Called at start-up and on every transition; nothing without a PIN file.
    /// </summary>
    public void PublishPairingFile()
    {
        if (PinFile == null) return;
        if (Mode.IsOn) PinFile.PublishTeamText();
        else if (Pairing != null) PinFile.Publish(Pairing.CurrentPin);
    }

    /// <summary>
    /// Spec 048 (T032): forgets every engine session — the sessions, their persistent connections and their schema caches —
    /// whoever owns them, at once.
    /// </summary>
    public async Task ClearEngineSessionsAsync()
    {
        if (Context is not { } ctx) return;
        foreach (var sessionId in ctx.Sessions.AllSessionIds()) ctx.SchemaCache.RemoveSession(sessionId);
        ctx.Sessions.ClearAll();
        if (ctx.SessionConnections is { } connections) await connections.DisposeAllAsync().ConfigureAwait(false);
    }

    /// <summary>
    /// Spec 048 (T057, amendment A2): the clearing a Team transition runs in the background. Idle engine sessions are cleared at
    /// once; one with a running statement gets up to <paramref name="grace"/> for it to finish, and is then closed with
    /// <c>SessionConnectionRegistry.CloseAsync(id, 2 s)</c>, which cancels whatever still runs. Returns how many statements
    /// were still running when their grace ended.
    /// </summary>
    public async Task<int> ClearEngineSessionsWithGraceAsync(TimeSpan grace)
    {
        if (Context is not { } ctx) return 0;
        var ids = ctx.Sessions.AllSessionIds();
        foreach (var id in ids) ctx.SchemaCache.RemoveSession(id);
        ctx.Sessions.ClearAll();
        if (ctx.SessionConnections is not { } connections) return 0;

        var cancelled = 0;
        var waits = new List<Task>();
        foreach (var id in ids)
        {
            var conn = connections.TryGet(id);
            if (conn == null) continue;
            if (!conn.IsRunning)
            {
                waits.Add(SafeCloseAsync(connections, id));
                continue;
            }
            waits.Add(Task.Run(async () =>
            {
                var start = _clock();
                while (conn.IsRunning && _clock() - start < grace) await Delay(GracePoll).ConfigureAwait(false);
                if (conn.IsRunning)
                {
                    Interlocked.Increment(ref cancelled);
                    Log.Information("Team transition: a statement on engine session {Session} was still running after {Grace}; cancelling it", id, grace);
                }
                await SafeCloseAsync(connections, id).ConfigureAwait(false);
            }));
        }
        await Task.WhenAll(waits).ConfigureAwait(false);
        // A connection the loop did not see (opened while it ran) goes too.
        await connections.DisposeAllAsync().ConfigureAwait(false);
        return cancelled;
    }

    private static async Task SafeCloseAsync(Execution.SessionConnectionRegistry connections, string id)
    {
        try
        {
            await connections.CloseAsync(id, CloseWait, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            // A command that ignores its cancel past the wait: the entry is gone and the connection closes when it ends.
            Log.Warning(ex, "Team transition: engine session {Session} did not close cleanly", id);
        }
    }

    private static IKeyProtector DefaultProtector(string entropy) =>
        OperatingSystem.IsWindows()
            ? new DpapiMachineKeyProtector(entropy)
            : throw new PlatformNotSupportedException("The Team store protects its keys with Windows DPAPI.");

    public void Dispose()
    {
        Backups.Dispose();
        _auditStore?.Dispose();
        _libraryPurge?.Dispose();
        History.Dispose();
        Mode.Dispose();
        Sessions.Dispose();
    }

    /// <summary>Writes through to whatever <see cref="Audit"/> is now, so services built first still reach the real log.</summary>
    private sealed class ForwardingAuditLog(Func<IAuditLog> current) : IAuditLog
    {
        public long Write(AuditEvent auditEvent) => current().Write(auditEvent);

        public void WriteAll(IReadOnlyCollection<AuditEvent> auditEvents) => current().WriteAll(auditEvents);

        public void Complete(long id, string outcome, long? rowsAffected, long? durationMs, string? details) =>
            current().Complete(id, outcome, rowsAffected, durationMs, details);
    }
}
