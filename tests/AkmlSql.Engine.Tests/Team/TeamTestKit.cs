using System.Security.Cryptography;
using AkmlSql.Engine.Team;
using AkmlSql.Engine.Team.Secrets;
using Microsoft.Data.Sqlite;

namespace AkmlSql.Engine.Tests.Team;

/// <summary>
/// Spec 048: a Team store in a temporary folder — never <c>%ProgramData%</c> — with a reversible stand-in for DPAPI, and small
/// helpers to put users, roles and sign-in sessions into it. Dispose deletes the folder.
/// </summary>
public sealed class TeamTestKit : IDisposable
{
    private DateTimeOffset _now = new(2026, 11, 26, 9, 0, 0, TimeSpan.Zero);

    /// <param name="lan">Gives the services a pairing token store and a PIN service, as a LAN engine has.</param>
    public TeamTestKit(bool webMode = true, bool create = true, bool lan = false)
    {
        Folder = Directory.CreateTempSubdirectory("akml-team-test-").FullName;
        Location = TeamStoreLocator.Resolve(Path.Combine(Folder, "engine-config.json"));
        if (lan)
        {
            PairingTokens = new AkmlSql.Engine.Pairing.BearerTokenStore(Path.Combine(Folder, "tokens.json"), clock: () => _now);
            Pairing = new AkmlSql.Engine.Pairing.PairingService(() => _now, null);
        }
        Services = TeamServices.Create(Location, webMode, PairingTokens, Pairing, keyProtector: new TestKeyProtector(), clock: () => _now,
            kdfIterations: 1_000);
        // Spec 048 (US3): the first activation copies the classic history from this kit's own file (none until a test makes it),
        // never the shared test AppData one other tests write to.
        ClassicHistoryPath = Path.Combine(Folder, "classic-history.db");
        Services.ActivationSteps.RemoveAll(s => s is CopyClassicHistoryStep);
        Services.ActivationSteps.Add(new CopyClassicHistoryStep(() => ClassicHistoryPath));
        if (create) Services.Store.EnsureCreated();
    }

    /// <summary>The classic history database the first activation copies (absent unless a test creates it).</summary>
    public string ClassicHistoryPath { get; }

    public AkmlSql.Engine.Pairing.BearerTokenStore? PairingTokens { get; }

    public AkmlSql.Engine.Pairing.PairingService? Pairing { get; }

    public string Folder { get; }

    public TeamStoreLocation Location { get; }

    public TeamServices Services { get; }

    public TeamStore Store => Services.Store;

    public DateTimeOffset Now
    {
        get => _now;
        set => _now = value;
    }

    public void Advance(TimeSpan by) => _now += by;

    /// <summary>Sets <c>team_state.state</c> (and <c>activated_utc</c> for <c>on</c>) and refreshes the mode service.</summary>
    public void SetState(string state)
    {
        Exec("UPDATE team_state SET state = $s, activated_utc = COALESCE(activated_utc, CASE WHEN $s = 'on' THEN $t END), " +
             "store_epoch = store_epoch + 1 WHERE id = 1", ("$s", state), ("$t", TeamStore.Iso(_now)));
        Services.Mode.NoteOwnWrite();
    }

    /// <summary>Adds an active user holding <paramref name="roleIds"/>; returns its id.</summary>
    public string AddUser(string username, params string[] roleIds)
    {
        var id = Guid.NewGuid().ToString("N");
        Exec("INSERT INTO users (id, username, username_key, display_name, created_utc) VALUES ($id, $u, $k, $u, $t)",
            ("$id", id), ("$u", username), ("$k", username.ToUpperInvariant()), ("$t", TeamStore.Iso(_now)));
        foreach (var role in roleIds)
            Exec("INSERT INTO user_roles (user_id, role_id) VALUES ($id, $r)", ("$id", id), ("$r", role));
        return id;
    }

    /// <summary>Adds a custom role with <paramref name="permissions"/>; returns its id.</summary>
    public string AddRole(string name, params string[] permissions)
    {
        var id = Guid.NewGuid().ToString("N");
        Exec("INSERT INTO roles (id, name, name_key) VALUES ($id, $n, $k)", ("$id", id), ("$n", name), ("$k", name.ToUpperInvariant()));
        foreach (var p in permissions)
            Exec("INSERT INTO role_permissions (role_id, permission) VALUES ($id, $p)", ("$id", id), ("$p", p));
        return id;
    }

    /// <summary>Adds a valid sign-in session for <paramref name="userId"/>; returns its id.</summary>
    public string AddSession(string userId, TimeSpan? idle = null, TimeSpan? absolute = null)
    {
        var id = Guid.NewGuid().ToString("N");
        Exec("INSERT INTO sessions (id, token_hash, user_id, created_utc, last_activity_utc, idle_expires_utc, absolute_expires_utc) " +
             "VALUES ($id, $h, $u, $t, $t, $i, $a)",
            ("$id", id), ("$h", Guid.NewGuid().ToString("N")), ("$u", userId), ("$t", TeamStore.Iso(_now)),
            ("$i", TeamStore.Iso(_now + (idle ?? TimeSpan.FromMinutes(120)))),
            ("$a", TeamStore.Iso(_now + (absolute ?? TimeSpan.FromHours(12)))));
        return id;
    }

    public void EndSession(string sessionId, string reason) =>
        Exec("UPDATE sessions SET ended_utc = $t, end_reason = $r WHERE id = $id",
            ("$t", TeamStore.Iso(_now)), ("$r", reason), ("$id", sessionId));

    public void Exec(string sql, params (string Name, object? Value)[] args)
    {
        using var conn = Store.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        foreach (var (name, value) in args) cmd.Parameters.AddWithValue(name, value ?? DBNull.Value);
        cmd.ExecuteNonQuery();
    }

    public void Dispose()
    {
        Services.Dispose();
        SqliteConnection.ClearAllPools();
        try { Directory.Delete(Folder, recursive: true); } catch { /* best effort */ }
    }

    /// <summary>An audit log that keeps every entry in memory.</summary>
    public sealed class CapturingAuditLog : AkmlSql.Engine.Team.Audit.IAuditLog
    {
        private long _next;

        public List<AkmlSql.Engine.Team.Audit.AuditEvent> Entries { get; } = new();

        public IEnumerable<AkmlSql.Engine.Team.Audit.AuditEvent> Of(string eventName) => Entries.Where(e => e.Event == eventName);

        public long Write(AkmlSql.Engine.Team.Audit.AuditEvent auditEvent)
        {
            lock (Entries) Entries.Add(auditEvent);
            return Interlocked.Increment(ref _next);
        }

        public void Complete(long id, string outcome, long? rowsAffected, long? durationMs, string? details)
        {
        }
    }

    /// <summary>A reversible stand-in for DPAPI.</summary>
    public sealed class TestKeyProtector : IKeyProtector
    {
        private static readonly byte[] Mark = "TEST-PROTECTED:"u8.ToArray();

        public byte[] Protect(byte[] data) => Mark.Concat(data.Select(b => (byte)(b ^ 0x5A))).ToArray();

        public byte[] Unprotect(byte[] data)
        {
            if (!data.AsSpan().StartsWith(Mark)) throw new CryptographicException("Not protected by this protector.");
            return data.Skip(Mark.Length).Select(b => (byte)(b ^ 0x5A)).ToArray();
        }
    }
}
