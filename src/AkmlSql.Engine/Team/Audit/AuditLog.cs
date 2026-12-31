using System.Text;
using AkmlSql.Core.Ipc.Messages;
using AkmlSql.Engine.Pairing;
using Microsoft.Data.Sqlite;
using Serilog;

namespace AkmlSql.Engine.Team.Audit;

/// <summary>Engine-owned append-only audit. One idle connection keeps WAL open until the log is disposed.</summary>
public sealed class AuditLog : IAuditLog, IDisposable
{
    private readonly TeamStore _store;
    private readonly Func<int> _retention;
    private readonly string _connectionString;
    private readonly SqliteConnection _lifetime;
    private readonly object _sync = new();
    private readonly HashSet<long> _running = new();
    private readonly Timer _purge;

    internal AuditLog(TeamStore store, Func<int> retention, bool purgeAtStart = true)
    {
        _store = store;
        _retention = retention;
        _connectionString = new SqliteConnectionStringBuilder { DataSource = store.Location.AuditDbPath, Pooling = false, DefaultTimeout = 30 }.ToString();
        TeamStoreLocator.EnsureRoot(store.Location);
        // Closing the last SQLite connection checkpoints and deletes WAL. Keeping one open avoids doing that
        // after every event under query traffic; each write still commits synchronously before it returns.
        _lifetime = Open();
        try
        {
            using (var cmd = _lifetime.CreateCommand())
            {
                cmd.CommandText = """
                    PRAGMA journal_mode=WAL;
                    CREATE TABLE IF NOT EXISTS audit_events (
                      id INTEGER PRIMARY KEY AUTOINCREMENT, at_utc TEXT NOT NULL, event TEXT NOT NULL,
                      user_id TEXT, username TEXT, source_address TEXT, outcome TEXT NOT NULL, target TEXT, details TEXT,
                      connection_name TEXT, server TEXT, database_name TEXT, statement_text TEXT,
                      shortened INTEGER NOT NULL DEFAULT 0, rows_affected INTEGER, duration_ms INTEGER);
                    CREATE INDEX IF NOT EXISTS ix_audit_at ON audit_events(at_utc);
                    CREATE INDEX IF NOT EXISTS ix_audit_user_at ON audit_events(user_id,at_utc);
                    CREATE INDEX IF NOT EXISTS ix_audit_event_at ON audit_events(event,at_utc);
                    """;
                cmd.ExecuteNonQuery();
            }
            if (purgeAtStart) PurgeExpired();
            _purge = new Timer(_ => { try { PurgeExpired(); } catch (Exception ex) { Log.Warning("Audit retention failed: {Type}", ex.GetType().Name); } }, null, TimeSpan.FromDays(1), TimeSpan.FromDays(1));
        }
        catch { _lifetime.Dispose(); throw; }
    }

    /// <summary>How often the log was opened to write or read; for the tests.</summary>
    internal int Opens => Volatile.Read(ref _opens);
    private int _opens;

    private SqliteConnection Open()
    {
        Interlocked.Increment(ref _opens);
        var connection = new SqliteConnection(_connectionString);
        connection.Open();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = "PRAGMA busy_timeout=5000";
        cmd.ExecuteNonQuery();
        return connection;
    }
    private static string? Safe(string? value) => AuditSanitizer.Limit(AuditSanitizer.Text(value), 4096, out _);
    private string? Username(string? userId)
    {
        if (userId == null) return null;
        using var connection = _store.Open();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT username FROM users WHERE id=$id";
        cmd.Parameters.AddWithValue("$id", userId);
        return cmd.ExecuteScalar() as string ?? (userId == TeamModeService.SupportActor ? TeamModeService.SupportActor : null);
    }

    public long Write(AuditEvent auditEvent)
    {
        ArgumentNullException.ThrowIfNull(auditEvent);
        var details = AuditNameSnapshot.Details(auditEvent, _store);
        lock (_sync)
        {
            using var connection = Open();
            return Insert(connection, null, auditEvent, details);
        }
    }

    /// <summary>One commit for all of them: ending the sessions of 500 people took one each (UI test 2026-12-29, LE-1).</summary>
    public void WriteAll(IReadOnlyCollection<AuditEvent> auditEvents)
    {
        ArgumentNullException.ThrowIfNull(auditEvents);
        if (auditEvents.Count == 0) return;
        var entries = auditEvents.Select(e => (Event: e, Details: AuditNameSnapshot.Details(e, _store))).ToList();
        lock (_sync)
        {
            using var connection = Open();
            using var tx = connection.BeginTransaction();
            foreach (var entry in entries) Insert(connection, tx, entry.Event, entry.Details);
            tx.Commit();
        }
    }

    private long Insert(SqliteConnection connection, SqliteTransaction? tx, AuditEvent auditEvent, string? details)
    {
        var now = _store.Now();
        var userId = Safe(auditEvent.UserId);
        var target = Safe(auditEvent.Target);
        if (auditEvent.Event is AuditEvents.ReviewHistory or AuditEvents.ReviewLibrary)
        {
            using var check = connection.CreateCommand();
            check.Transaction = tx;
            check.CommandText = "SELECT 1 FROM audit_events WHERE event=$event AND user_id IS $user AND target IS $target AND at_utc>$since LIMIT 1";
            check.Parameters.AddWithValue("$event", auditEvent.Event);
            check.Parameters.AddWithValue("$user", (object?)userId ?? DBNull.Value);
            check.Parameters.AddWithValue("$target", (object?)target ?? DBNull.Value);
            check.Parameters.AddWithValue("$since", TeamStore.Iso(now - TimeSpan.FromMinutes(10)));
            if (check.ExecuteScalar() != null) return 0;
        }
        var sql = AuditSanitizer.Limit(AuditSanitizer.Statement(auditEvent.StatementText, auditEvent.StatementKind == AkmlSql.Core.DatabaseKind.PostgreSql), 65_536, out var shortened);
        using var cmd = connection.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            INSERT INTO audit_events(at_utc,event,user_id,username,source_address,outcome,target,details,connection_name,server,database_name,statement_text,shortened,rows_affected,duration_ms)
            VALUES($at,$event,$user,$name,$source,$outcome,$target,$details,$connection,$server,$database,$sql,$short,$rows,$duration);
            SELECT last_insert_rowid();
            """;
        Add(cmd, "$at", TeamStore.Iso(now)); Add(cmd, "$event", Safe(auditEvent.Event)); Add(cmd, "$user", userId);
        Add(cmd, "$name", Safe(auditEvent.Username ?? Username(userId))); Add(cmd, "$source", Safe(auditEvent.SourceAddress ?? BridgeSourceIp.Current?.ToString()));
        Add(cmd, "$outcome", Safe(auditEvent.Outcome)); Add(cmd, "$target", target); Add(cmd, "$details", details);
        Add(cmd, "$connection", Safe(auditEvent.ConnectionName)); Add(cmd, "$server", Safe(auditEvent.Server)); Add(cmd, "$database", Safe(auditEvent.Database));
        Add(cmd, "$sql", sql); Add(cmd, "$short", shortened ? 1 : 0); Add(cmd, "$rows", auditEvent.RowsAffected); Add(cmd, "$duration", auditEvent.DurationMs);
        var id = (long)cmd.ExecuteScalar()!;
        // A statement run and a grid Apply are written before they run and completed once (review of PR #262, GA1).
        if (auditEvent.Outcome == AuditOutcomes.Started && auditEvent.Event is AuditEvents.StatementRun or AuditEvents.GridApplied) _running.Add(id);
        return id;
    }

    public void Complete(long id, string outcome, long? rowsAffected, long? durationMs, string? details)
    {
        if (outcome is not (AuditOutcomes.Succeeded or AuditOutcomes.Failed or AuditOutcomes.Cancelled or AuditOutcomes.TimedOut or AuditOutcomes.Unknown))
            throw new ArgumentException("A final audit outcome is required.", nameof(outcome));
        lock (_sync)
        {
            using var connection = Open();
            using var cmd = connection.CreateCommand();
            cmd.CommandText = "UPDATE audit_events SET outcome=$outcome,rows_affected=$rows,duration_ms=$duration,details=COALESCE($details,details) WHERE id=$id AND event IN ('statement.run','grid.applied') AND outcome='started'";
            Add(cmd, "$outcome", outcome); Add(cmd, "$rows", rowsAffected); Add(cmd, "$duration", durationMs); Add(cmd, "$details", AuditSanitizer.Details(details)); Add(cmd, "$id", id);
            if (cmd.ExecuteNonQuery() == 0) Log.Debug("Ignored completion of audit entry {AuditId}", id);
            _running.Remove(id);
        }
    }

    /// <summary>
    /// Reads one page from its own connection. WAL lets a reader work beside the writer, so only the start is serialized with
    /// writes: the first read fixes the snapshot, and the copy of the runs in flight must describe that same moment (a
    /// <c>started</c> row is this engine's only while its id is in the set). The filtered count and the page, which a text
    /// filter or an export turns into a scan of the whole log, are then read without holding up the entry every statement
    /// writes before it runs (review R29). The transaction is deferred: the default one would take SQLite's write lock.
    /// </summary>
    public AuditSearchResponse Search(AuditSearchRequest request)
    {
        using var connection = Open();
        using var tx = connection.BeginTransaction(deferred: true);
        using var cmd = connection.CreateCommand(); cmd.Transaction = tx;
        cmd.CommandText = "SELECT COALESCE(MAX(id),0) FROM audit_events";
        long max;
        HashSet<long> running;
        lock (_sync)
        {
            max = (long)cmd.ExecuteScalar()!;
            running = new HashSet<long>(_running);
        }
        var snapshot = request.SnapshotId.HasValue ? Math.Clamp(request.SnapshotId.Value, 0, max) : max;
        var where = new StringBuilder("id<=$snapshot"); Add(cmd, "$snapshot", snapshot);
        void Filter(string clause, string key, object? value) { if (value == null) return; where.Append(" AND " + clause); Add(cmd, key, value); }
        // Part of a text, in any case. SQLite's lower() knows only A to Z; what it does not know is compared by .NET, row by row.
        void Contains(string column, string key, string? value) => Filter(value == null || System.Text.Ascii.IsValid(value)
            ? $"instr(lower(COALESCE({column},'')),lower({key}))>0" : $"akml_contains({column},{key})", key, value);
        connection.CreateFunction("akml_contains", (string? text, string part) => text != null && text.Contains(part, StringComparison.OrdinalIgnoreCase), isDeterministic: true);
        Filter("user_id=$user", "$user", request.UserId);
        Contains("connection_name", "$connection", request.ConnectionName);   // UI test 2026-12-29, AD-20
        Filter("at_utc>=$from", "$from", request.FromUtc.HasValue ? TeamStore.Iso(request.FromUtc.Value) : null);
        Filter("at_utc<=$to", "$to", request.ToUtc.HasValue ? TeamStore.Iso(request.ToUtc.Value) : null);
        Contains("statement_text", "$text", request.Text);
        if (request.FailedOnly) where.Append(" AND outcome IN ('failed','refused')");
        if (request.Events is { Length: > 0 })
        {
            var events = request.Events.Take(100).ToArray();
            where.Append(" AND event IN (" + string.Join(",", events.Select((_, i) => "$e" + i)) + ")");
            for (var i = 0; i < events.Length; i++) Add(cmd, "$e" + i, events[i]);
        }
        cmd.CommandText = "SELECT COUNT(*) FROM audit_events WHERE " + where;
        var total = Convert.ToInt32(cmd.ExecuteScalar());
        cmd.CommandText = "SELECT id,at_utc,event,user_id,username,source_address,outcome,target,details,connection_name,server,database_name,statement_text,shortened,rows_affected,duration_ms FROM audit_events WHERE " + where + " ORDER BY at_utc DESC,id DESC LIMIT $limit OFFSET $offset";
        Add(cmd, "$limit", Math.Clamp(request.Limit, 1, 1000)); Add(cmd, "$offset", Math.Max(request.Offset, 0));
        var entries = new List<AuditEntryDto>(); var bytes = 0;
        using (var reader = cmd.ExecuteReader())
            while (reader.Read())
            {
                string? Str(int i) => reader.IsDBNull(i) ? null : reader.GetString(i);
                var entry = new AuditEntryDto { Id = reader.GetInt64(0), AtUtc = TeamStore.ParseIso(Str(1))!.Value, Event = reader.GetString(2), UserId = Str(3), Username = Str(4), SourceAddress = Str(5), Outcome = reader.GetString(6), Target = Str(7), Details = Str(8), ConnectionName = Str(9), Server = Str(10), Database = Str(11), StatementText = Str(12), Shortened = reader.GetBoolean(13), RowsAffected = reader.IsDBNull(14) ? null : reader.GetInt64(14), DurationMs = reader.IsDBNull(15) ? null : reader.GetInt64(15) };
                if (entry.Outcome == AuditOutcomes.Started && !running.Contains(entry.Id)) entry.Outcome = AuditOutcomes.Unknown;
                var size = Encoding.UTF8.GetByteCount(entry.StatementText ?? "") + Encoding.UTF8.GetByteCount(entry.Details ?? "") + 48_000;
                if (entries.Count > 0 && bytes + size > 12_000_000) break;
                entries.Add(entry); bytes += size;
            }
        tx.Commit();
        return new() { Entries = entries.ToArray(), Total = total, SnapshotId = snapshot, FailedOnly = request.FailedOnly };
    }

    public void PurgeExpired()
    {
        lock (_sync)
        {
            using var connection = Open(); using var cmd = connection.CreateCommand();
            cmd.CommandText = "DELETE FROM audit_events WHERE at_utc<$before";
            if (_running.Count > 0)
            {
                cmd.CommandText += " AND id NOT IN (" + string.Join(",", _running.Select((_, i) => "$r" + i)) + ")";
                var index = 0; foreach (var id in _running) Add(cmd, "$r" + index++, id);
            }
            Add(cmd, "$before", TeamStore.Iso(_store.Now().AddDays(-Math.Clamp(_retention(), 30, 3650))));
            cmd.ExecuteNonQuery();
        }
    }
    private static void Add(SqliteCommand cmd, string name, object? value) => cmd.Parameters.AddWithValue(name, value ?? DBNull.Value);
    public void Dispose()
    {
        _purge.Dispose();
        lock (_sync) _lifetime.Dispose();
    }
}
