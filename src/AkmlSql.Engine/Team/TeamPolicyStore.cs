using AkmlSql.Core.Ipc.Messages;

namespace AkmlSql.Engine.Team;

/// <summary>
/// Spec 048 (data-model §1.2): the one policy row — password length, lockout, session timeouts, audit retention. Reading it
/// before the store exists gives the defaults. Changes go through <c>TeamPolicy</c> (T061).
/// </summary>
public sealed class TeamPolicyStore
{
    private readonly TeamStore _store;

    public TeamPolicyStore(TeamStore store) => _store = store ?? throw new ArgumentNullException(nameof(store));

    /// <summary>How long <see cref="Current"/> serves the policy it read before reading it again.</summary>
    public static readonly TimeSpan CurrentFor = TimeSpan.FromSeconds(5);

    private sealed record Cached(TeamPolicyDto Policy, long ReadAtMs);
    private volatile Cached? _cached;

    /// <summary>
    /// Code review of PR #262: the policy for the checks every bridge request makes (<c>TeamSessions.Check</c> and
    /// <c>Validate</c>), which opened SQLite and ran a SELECT each time. Read at most every <see cref="CurrentFor"/>, and at
    /// once after <see cref="Set"/> or <see cref="Invalidate"/>; a change the support tool made reaches these checks within that
    /// time and the session sweep, sign-in and the admin pages at once, as they read <see cref="Get"/>.
    /// </summary>
    public TeamPolicyDto Current()
    {
        var now = Environment.TickCount64;
        if (_cached is { } cached && now - cached.ReadAtMs < (long)CurrentFor.TotalMilliseconds) return cached.Policy;
        var policy = Get();
        _cached = new Cached(policy, now);
        return policy;
    }

    /// <summary>The next <see cref="Current"/> reads the store (it was changed outside <see cref="Set"/>, or replaced).</summary>
    public void Invalidate() => _cached = null;

    /// <summary>The allowed range of each field (data-model §1.2) and the label its problem text uses.</summary>
    public static readonly IReadOnlyList<(string Label, int Min, int Max, Func<TeamPolicyDto, int> Value)> Ranges = new (string, int, int, Func<TeamPolicyDto, int>)[]
    {
        ("Minimum password length", 8, 128, p => p.PasswordMinLength),
        ("Failed sign-ins before lockout", 3, 20, p => p.LockoutThreshold),
        ("Lockout minutes", 1, 1440, p => p.LockoutMinutes),
        ("Idle minutes", 5, 1440, p => p.IdleMinutes),
        ("Maximum session hours", 1, 168, p => p.MaxSessionHours),
        ("Audit retention days", 30, 3650, p => p.AuditRetentionDays),
    };

    public static string RangeText(string label, int min, int max) => $"{label} must be between {min} and {max}.";

    /// <summary>
    /// Writes the policy when every field is in range and <see cref="TeamPolicyDto.RowVersion"/> is the stored one; returns the
    /// problems, whether it was a conflict, and the policy now stored (a page shows it after a conflict, UI test 2026-12-29 AD-11).
    /// Password and lockout rules apply from then on; the session limits at the next sweep.
    /// </summary>
    public (bool Ok, IReadOnlyList<string> Problems, bool Conflict, TeamPolicyDto Policy) Set(TeamPolicyDto policy)
    {
        ArgumentNullException.ThrowIfNull(policy);
        var problems = Ranges.Where(r => r.Value(policy) < r.Min || r.Value(policy) > r.Max)
            .Select(r => RangeText(r.Label, r.Min, r.Max)).ToList();
        if (problems.Count > 0) return (false, problems, false, Get());

        using var conn = _store.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText =
            "UPDATE policy SET password_min_length = $a, lockout_threshold = $b, lockout_minutes = $c, idle_minutes = $d, " +
            "max_session_hours = $e, audit_retention_days = $f, row_version = row_version + 1 WHERE id = 1 AND row_version = $rv";
        cmd.Parameters.AddWithValue("$a", policy.PasswordMinLength);
        cmd.Parameters.AddWithValue("$b", policy.LockoutThreshold);
        cmd.Parameters.AddWithValue("$c", policy.LockoutMinutes);
        cmd.Parameters.AddWithValue("$d", policy.IdleMinutes);
        cmd.Parameters.AddWithValue("$e", policy.MaxSessionHours);
        cmd.Parameters.AddWithValue("$f", policy.AuditRetentionDays);
        cmd.Parameters.AddWithValue("$rv", policy.RowVersion);
        var changed = cmd.ExecuteNonQuery();
        Invalidate();
        return changed == 0
            ? (false, new[] { "Someone else changed the policy. Check the values, then save again." }, true, Get())
            : (true, Array.Empty<string>(), false, Get());
    }

    public TeamPolicyDto Get()
    {
        using var conn = _store.OpenIfExists();
        if (conn == null) return new TeamPolicyDto();
        using var cmd = conn.CreateCommand();
        cmd.CommandText =
            "SELECT password_min_length, lockout_threshold, lockout_minutes, idle_minutes, max_session_hours, audit_retention_days, row_version " +
            "FROM policy WHERE id = 1";
        using var reader = cmd.ExecuteReader();
        if (!reader.Read()) return new TeamPolicyDto();
        return new TeamPolicyDto
        {
            PasswordMinLength = reader.GetInt32(0),
            LockoutThreshold = reader.GetInt32(1),
            LockoutMinutes = reader.GetInt32(2),
            IdleMinutes = reader.GetInt32(3),
            MaxSessionHours = reader.GetInt32(4),
            AuditRetentionDays = reader.GetInt32(5),
            RowVersion = reader.GetInt32(6),
        };
    }
}
