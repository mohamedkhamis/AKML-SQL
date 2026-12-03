using System.Collections.Concurrent;
using AkmlSql.Core.Config;
using AkmlSql.Core.Ipc.Messages;
using AkmlSql.Core.Team;
using AkmlSql.Engine.History;
using AkmlSql.Engine.Team.Audit;
using AkmlSql.Engine.Team.Sessions;
using Microsoft.Data.Sqlite;
using Serilog;

namespace AkmlSql.Engine.Team;

/// <summary>
/// Spec 048 (T091, T092, research R16, data-model §3): history once Team mode has been turned on. The Team store's own
/// <c>history.db</c> (schema v5, per user) serves every browser request from then on: the signed-in user's rows while Team
/// mode is on, the owner's while it is off. The named pipe (SSMS), and every request before the first activation, keep the
/// classic database. The first activation copies the classic web history in as the owner's.
/// </summary>
public sealed class TeamHistory : IHistoryScopes, IDisposable
{
    /// <summary>A reviewer's browsing of one user's history is audited once per this window.</summary>
    public static readonly TimeSpan ReviewAuditWindow = TimeSpan.FromMinutes(10);

    /// <summary>The marker in the Team history database once the classic history has been copied in.</summary>
    internal const string CopiedMarker = "copied_classic_history";

    private readonly TeamServices _team;
    private readonly object _initLock = new();
    private readonly ConcurrentDictionary<(string Reviewer, string Target), DateTimeOffset> _reviewed = new();
    private Task? _init;
    private HistoryRetentionService? _retention;
    private int _retentionStarted;

    public TeamHistory(TeamServices team)
    {
        _team = team ?? throw new ArgumentNullException(nameof(team));
        Database = new HistoryDatabase(Path.Combine(team.Location.Root, "history.db"), perUser: true);
    }

    /// <summary>The Team store's history database (per user).</summary>
    public HistoryDatabase Database { get; }

    /// <summary>The engine's history settings (set by the composition); retention starts with the first use once activated.</summary>
    public Func<HistorySettings>? RetentionSettings { get; set; }

    /// <summary>Team mode has been turned on at least once: browser history lives in the Team store from then on.</summary>
    public bool IsActivated => _team.Mode.State != TeamStates.Never;

    /// <summary>Creates or upgrades the database once (again after a failure).</summary>
    public Task EnsureInitializedAsync()
    {
        lock (_initLock)
        {
            if (_init == null || _init.IsFaulted || _init.IsCanceled)
            {
                TeamStoreLocator.EnsureRoot(_team.Location);
                _init = Database.InitializeAsync();
            }
            return _init;
        }
    }

    public async Task<HistoryCallerScope?> ResolveAsync()
    {
        if (!IsActivated) return null;
        if (TeamPrincipal.Current is not { } principal) return null;   // the named pipe: SSMS keeps the classic database
        await EnsureInitializedAsync().ConfigureAwait(false);
        if (RetentionSettings is { } settings && Interlocked.Exchange(ref _retentionStarted, 1) == 0)
            _ = StartRetentionSafelyAsync(settings());
        var canReview = _team.Mode.IsOn
            && _team.Permissions.Get(principal.UserId)?.Permissions.Contains(TeamPermissions.ActivityReview) == true;
        return new HistoryCallerScope(Database, principal.UserId, canReview);
    }

    public void AuditReview(string reviewerUserId, string targetUserId)
    {
        var now = _team.Store.Now();
        var key = (reviewerUserId, targetUserId);
        if (_reviewed.TryGetValue(key, out var last) && now - last < ReviewAuditWindow) return;
        _reviewed[key] = now;
        _team.Audit.Write(new AuditEvent
        {
            Event = AuditEvents.ReviewHistory,
            Outcome = AuditOutcomes.Succeeded,
            UserId = reviewerUserId,
            Target = "user:" + targetUserId,
        });
    }

    /// <summary>
    /// Starts retention on the Team history database (once it is in use), with the engine's history settings. The age limit
    /// applies to every user's rows; the entry cap counts each user's rows, never the team's total (review R35,
    /// <see cref="HistoryDatabase.PurgeExpiredEntriesAsync"/>).
    /// </summary>
    public async Task StartRetentionAsync(HistorySettings settings)
    {
        if (!IsActivated || _retention != null || settings is not { Enabled: true }) return;
        await EnsureInitializedAsync().ConfigureAwait(false);
        _retention = new HistoryRetentionService(Database, settings);
        await _retention.StartAsync().ConfigureAwait(false);
    }

    private async Task StartRetentionSafelyAsync(HistorySettings settings)
    {
        try { await StartRetentionAsync(settings).ConfigureAwait(false); }
        catch (Exception ex) { Log.Warning(ex, "TeamHistory: retention did not start"); }
    }

    /// <summary>
    /// Spec 048 (T092): copies the classic history at <paramref name="classicPath"/> into the Team database as the owner's —
    /// its query sessions, runs and versions, with their ids moved past any already there. The classic database is only
    /// read. Runs once: a later call (or a missing classic database) adds nothing. Returns the number of runs copied.
    /// </summary>
    public async Task<int> CopyClassicAsync(string classicPath)
    {
        await EnsureInitializedAsync().ConfigureAwait(false);
        await using var conn = new SqliteConnection(ConnectionString);
        await conn.OpenAsync().ConfigureAwait(false);
        if (await MarkerAsync(conn).ConfigureAwait(false)) return 0;
        if (!File.Exists(classicPath))
        {
            await WriteMarkerAsync(conn, null).ConfigureAwait(false);
            return 0;
        }

        // The classic database is brought to the current schema first (it may be an older engine's), then attached.
        await new HistoryDatabase(classicPath).InitializeAsync().ConfigureAwait(false);
        await using (var attach = new SqliteCommand("ATTACH DATABASE @path AS classic;", conn))
        {
            attach.Parameters.AddWithValue("@path", classicPath);
            await attach.ExecuteNonQueryAsync().ConfigureAwait(false);
        }
        try
        {
            await using var tx = conn.BeginTransaction(deferred: false);
            var sessionOffset = await ScalarLongAsync(conn, tx, "SELECT COALESCE(MAX(id), 0) FROM main.query_sessions;").ConfigureAwait(false);
            var historyOffset = await ScalarLongAsync(conn, tx, "SELECT COALESCE(MAX(id), 0) FROM main.history;").ConfigureAwait(false);

            var sessionColumns = await SharedColumnsAsync(conn, tx, "query_sessions", "id", "user_id").ConfigureAwait(false);
            await ExecAsync(conn, tx,
                $"INSERT INTO main.query_sessions (id, {Join(sessionColumns)}, user_id) " +
                $"SELECT id + {sessionOffset}, {Join(sessionColumns)}, '{TeamStore.OwnerUserId}' FROM classic.query_sessions;").ConfigureAwait(false);

            var historyColumns = await SharedColumnsAsync(conn, tx, "history", "id", "session_id", "user_id").ConfigureAwait(false);
            var copied = await ExecAsync(conn, tx,
                $"INSERT INTO main.history (id, session_id, {Join(historyColumns)}, user_id) " +
                $"SELECT id + {historyOffset}, CASE WHEN session_id IS NULL THEN NULL ELSE session_id + {sessionOffset} END, " +
                $"{Join(historyColumns)}, '{TeamStore.OwnerUserId}' FROM classic.history;").ConfigureAwait(false);

            var versionColumns = await SharedColumnsAsync(conn, tx, "history_versions", "id", "history_id").ConfigureAwait(false);
            await ExecAsync(conn, tx,
                $"INSERT INTO main.history_versions (history_id, {Join(versionColumns)}) " +
                $"SELECT history_id + {historyOffset}, {Join(versionColumns)} FROM classic.history_versions " +
                "WHERE history_id IN (SELECT id FROM classic.history);").ConfigureAwait(false);

            await WriteMarkerAsync(conn, tx).ConfigureAwait(false);
            await tx.CommitAsync().ConfigureAwait(false);
            Log.Information("TeamHistory: copied {Count} classic history entries into the Team store as the owner's", copied);
            return copied;
        }
        finally
        {
            await using var detach = new SqliteCommand("DETACH DATABASE classic;", conn);
            await detach.ExecuteNonQueryAsync().ConfigureAwait(false);
        }
    }

    private string ConnectionString => $"Data Source={Path.Combine(_team.Location.Root, "history.db")}";

    private static string Join(IEnumerable<string> columns) => string.Join(", ", columns);

    /// <summary>The columns both databases' <paramref name="table"/> have, except <paramref name="except"/> (copied explicitly).</summary>
    private static async Task<List<string>> SharedColumnsAsync(SqliteConnection conn, SqliteTransaction tx, string table, params string[] except)
    {
        async Task<HashSet<string>> ColumnsAsync(string schema)
        {
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            await using var cmd = new SqliteCommand($"PRAGMA {schema}.table_info({table});", conn, tx);
            await using var r = await cmd.ExecuteReaderAsync().ConfigureAwait(false);
            while (await r.ReadAsync().ConfigureAwait(false)) names.Add(r.GetString(1));
            return names;
        }
        var main = await ColumnsAsync("main").ConfigureAwait(false);
        var classic = await ColumnsAsync("classic").ConfigureAwait(false);
        return main.Where(c => classic.Contains(c) && !except.Contains(c, StringComparer.OrdinalIgnoreCase))
            .Select(c => "\"" + c.Replace("\"", "\"\"") + "\"")
            .ToList();
    }

    private static async Task<bool> MarkerAsync(SqliteConnection conn)
    {
        await using var cmd = new SqliteCommand("SELECT COUNT(*) FROM metadata WHERE key = @k;", conn);
        cmd.Parameters.AddWithValue("@k", CopiedMarker);
        return Convert.ToInt32(await cmd.ExecuteScalarAsync().ConfigureAwait(false)) > 0;
    }

    private static async Task WriteMarkerAsync(SqliteConnection conn, SqliteTransaction? tx)
    {
        await using var cmd = new SqliteCommand(
            "INSERT INTO metadata (key, value) VALUES (@k, @v) ON CONFLICT(key) DO UPDATE SET value = excluded.value;", conn, tx);
        cmd.Parameters.AddWithValue("@k", CopiedMarker);
        cmd.Parameters.AddWithValue("@v", DateTimeOffset.UtcNow.ToString("o", System.Globalization.CultureInfo.InvariantCulture));
        await cmd.ExecuteNonQueryAsync().ConfigureAwait(false);
    }

    private static async Task<long> ScalarLongAsync(SqliteConnection conn, SqliteTransaction tx, string sql)
    {
        await using var cmd = new SqliteCommand(sql, conn, tx);
        return Convert.ToInt64(await cmd.ExecuteScalarAsync().ConfigureAwait(false));
    }

    private static async Task<int> ExecAsync(SqliteConnection conn, SqliteTransaction tx, string sql)
    {
        await using var cmd = new SqliteCommand(sql, conn, tx);
        return await cmd.ExecuteNonQueryAsync().ConfigureAwait(false);
    }

    public void Dispose() => _retention?.Dispose();
}

/// <summary>Spec 048 (T092): the first activation copies the classic web history into the Team store, as the owner's.</summary>
public sealed class CopyClassicHistoryStep(Func<string>? classicPath = null) : ITeamActivationStep
{
    public string Name => "copy-classic-history";

    /// <summary>The classic database the engine's browsers used: <c>{AppData}\history\sqlhistory.db</c>.</summary>
    public static string DefaultClassicPath() => Path.Combine(AkmlSql.Core.Constants.AppDataPath, "history", "sqlhistory.db");

    /// <summary>Not used: the step copies asynchronously (<see cref="RunAsync"/>).</summary>
    public void Run(TeamServices team) => throw new NotSupportedException("The history copy runs through RunAsync.");

    public async Task RunAsync(TeamServices team)
    {
        ArgumentNullException.ThrowIfNull(team);
        await team.History.CopyClassicAsync((classicPath ?? DefaultClassicPath)()).ConfigureAwait(false);
    }
}
