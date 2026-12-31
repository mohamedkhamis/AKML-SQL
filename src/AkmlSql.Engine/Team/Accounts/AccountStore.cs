using System.Text.Json;
using System.Text.RegularExpressions;
using AkmlSql.Core.Ipc.Messages;
using AkmlSql.Core.Team;
using AkmlSql.Engine.Team.Audit;
using Microsoft.Data.Sqlite;

namespace AkmlSql.Engine.Team.Accounts;

/// <summary>What an administrator sets on an account (ipc-team.md §4.3 <c>UserEditDto</c>).</summary>
public sealed record UserEdit
{
    public string Username { get; init; } = string.Empty;
    public string DisplayName { get; init; } = string.Empty;
    public string? Email { get; init; }
    public IReadOnlyList<string> RoleIds { get; init; } = Array.Empty<string>();

    /// <summary>The row version the editor read; a stale one is a conflict.</summary>
    public long RowVersion { get; init; }
}

/// <summary>One account as stored (data-model §1.3). Never leaves the engine with its hash.</summary>
public sealed record UserRecord(
    string Id,
    string Username,
    string DisplayName,
    string? Email,
    string? PasswordHash,
    bool MustChangePassword,
    string Status,
    int FailedCount,
    DateTimeOffset? LockedUntilUtc,
    DateTimeOffset CreatedUtc,
    string? CreatedBy,
    DateTimeOffset? LastSignInUtc,
    long RowVersion,
    IReadOnlyList<string> RoleIds)
{
    public bool IsOwner => string.Equals(Id, TeamStore.OwnerUserId, StringComparison.Ordinal);

    public bool IsActive => Status == UserStatuses.Active;

    public bool IsLocked(DateTimeOffset now) => LockedUntilUtc is { } until && until > now;
}

/// <summary>The outcome of an account change.</summary>
public sealed record AccountResult(bool Ok, IReadOnlyList<string> Problems, string? Message, bool Conflict, UserRecord? User)
{
    public static AccountResult Success(UserRecord? user = null) => new(true, Array.Empty<string>(), null, false, user);

    public static AccountResult Refused(params string[] problems) =>
        new(false, problems, problems.Length > 0 ? problems[0] : null, false, null);

    public static AccountResult Refused(IReadOnlyList<string> problems) =>
        new(false, problems, problems.Count > 0 ? problems[0] : null, false, null);

    public static AccountResult ConflictResult() => new(false, new[] { AccountTexts.Conflict }, AccountTexts.Conflict, true, null);

    public static AccountResult NotFound() => Refused(AccountTexts.NotFound);
}

/// <summary>Spec 048: the words of account refusals, shown as they are.</summary>
public static class AccountTexts
{
    public const string UsernameRule = AccountFieldTexts.UsernameRule;
    public const string UsernameTaken = AccountFieldTexts.UsernameTaken;
    public const string DisplayNameRule = AccountFieldTexts.DisplayNameRule;
    public const string EmailRule = AccountFieldTexts.EmailRule;
    public const string RoleRequired = AccountFieldTexts.RoleRequired;
    public const string UnknownRole = "One of the roles does not exist.";
    public const string LastAdministrator =
        "This is the last active administrator. Give another active account the Administrator role first.";
    public const string Conflict = "Someone else changed this account. Reload it and try again.";
    public const string NotFound = "The account does not exist.";
    public const string Deleted = "The account is deleted.";
    public const string CurrentPasswordWrong = "The current password is not correct.";

    /// <summary>UI test 2026-12-29, SI-5: an empty box is asked for; it is not a wrong password.</summary>
    public const string CurrentPasswordMissing = "Enter your current password.";

    /// <summary>Review R08: turning Team mode on again checks the owner's password, which a deleted account no longer has.</summary>
    public const string OwnerCannotBeDeleted =
        "The owner account cannot be deleted: Team mode is turned on again with its password. Disable it or reset its password instead.";

    /// <summary>Review R24: a password change on an account locked by wrong passwords.</summary>
    public const string TooManyWrongPasswords = "Too many wrong passwords. Wait a few minutes and try again.";
}

/// <summary>
/// Spec 048 (T053, data-model §1.3, FR-006–FR-015): Team accounts and their role assignments. Usernames are 3–64 characters of
/// letters, digits and <c>. _ - @</c>, unique without case among accounts that are not deleted; deleting leaves a tombstone
/// (its id stays in audit and history, its name is free again). A new account and a reset get a temporary password that
/// must meet the policy and must be changed. The last active administrator cannot be disabled, deleted or lose the role
/// (FR-015). Every change is audited and raises <see cref="Changed"/>, so caches and sessions follow.
/// </summary>
public sealed class AccountStore
{
    private static readonly Regex UsernamePattern = new("^[A-Za-z0-9._@-]{3,64}$", RegexOptions.CultureInvariant);

    private readonly TeamStore _store;
    private readonly PasswordHasher _hasher;
    private readonly IAuditLog _audit;
    private readonly TeamPolicyStore _policy;

    public AccountStore(TeamStore store, PasswordHasher hasher, IAuditLog audit, TeamPolicyStore policy)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _hasher = hasher ?? throw new ArgumentNullException(nameof(hasher));
        _audit = audit ?? throw new ArgumentNullException(nameof(audit));
        _policy = policy ?? throw new ArgumentNullException(nameof(policy));
    }

    /// <summary>Raised with the user id after any change to an account, its roles, status or password.</summary>
    public event Action<string>? Changed;

    public PasswordHasher Hasher => _hasher;

    // ---------------------------------------------------------------- reads

    public UserRecord? Get(string id)
    {
        if (string.IsNullOrEmpty(id)) return null;
        using var conn = _store.Open();
        return Read(conn, "u.id = $v", id).FirstOrDefault();
    }

    /// <summary>The account that is not deleted and has this name (without case), or null.</summary>
    public UserRecord? FindByUsername(string username)
    {
        if (string.IsNullOrEmpty(username)) return null;
        using var conn = _store.Open();
        return Read(conn, "u.username_key = $v AND u.status <> 'deleted'", Key(username)).FirstOrDefault();
    }

    public IReadOnlyList<UserRecord> List(bool includeDeleted = false)
    {
        using var conn = _store.Open();
        return Read(conn, includeDeleted ? "1 = 1" : "u.status <> 'deleted'", null)
            .OrderBy(u => u.Username, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    // ---------------------------------------------------------------- administration

    public AccountResult Create(UserEdit edit, string temporaryPassword, string actorUserId)
    {
        ArgumentNullException.ThrowIfNull(edit);
        using var conn = _store.Open();
        var problems = Validate(conn, edit, exceptUserId: null);
        problems.AddRange(PasswordPolicy.Check(temporaryPassword, edit.Username, _policy.Get().PasswordMinLength));
        if (problems.Count > 0) return AccountResult.Refused(problems);

        var id = Guid.NewGuid().ToString("N");
        var now = TeamStore.Iso(_store.Now());
        using (var tx = conn.BeginTransaction())
        {
            TeamStore.Exec(conn,
                "INSERT INTO users (id, username, username_key, display_name, email, password_hash, must_change_password, created_utc, created_by) " +
                "VALUES ($id, $u, $k, $d, $e, $h, 1, $t, $by)", tx,
                ("$id", id), ("$u", edit.Username), ("$k", Key(edit.Username)), ("$d", edit.DisplayName.Trim()),
                ("$e", NullIfEmpty(edit.Email)), ("$h", _hasher.Hash(temporaryPassword)), ("$t", now), ("$by", actorUserId));
            SetRoles(conn, tx, id, edit.RoleIds);
            tx.Commit();
        }

        Audit(AuditEvents.UserCreated, actorUserId, id, new { username = edit.Username, roles = edit.RoleIds });
        return Done(id);
    }

    public AccountResult Update(string id, UserEdit edit, string actorUserId)
    {
        ArgumentNullException.ThrowIfNull(edit);
        using var conn = _store.Open();
        var before = Read(conn, "u.id = $v", id).FirstOrDefault();
        if (before == null) return AccountResult.NotFound();
        if (before.Status == UserStatuses.Deleted) return AccountResult.Refused(AccountTexts.Deleted);

        var problems = Validate(conn, edit, exceptUserId: id);
        if (before.IsActive && before.RoleIds.Contains(BuiltInRoles.Administrator)
            && !edit.RoleIds.Contains(BuiltInRoles.Administrator) && OtherActiveAdministrators(conn, id) == 0)
            problems.Add(AccountTexts.LastAdministrator);
        if (problems.Count > 0) return AccountResult.Refused(problems);

        // Review R23: BEGIN IMMEDIATE, so the last-administrator check below and the change are one step; two administrators
        // taking the role from each other at once cannot both pass it.
        using (var tx = conn.BeginTransaction())
        {
            if (LosesLastAdministrator(conn, tx, id, edit.RoleIds)) return AccountResult.Refused(AccountTexts.LastAdministrator);
            var changed = Execute(conn, tx,
                "UPDATE users SET username = $u, username_key = $k, display_name = $d, email = $e, row_version = row_version + 1 " +
                "WHERE id = $id AND row_version = $rv",
                ("$u", edit.Username), ("$k", Key(edit.Username)), ("$d", edit.DisplayName.Trim()), ("$e", NullIfEmpty(edit.Email)),
                ("$id", id), ("$rv", edit.RowVersion));
            if (changed == 0) return AccountResult.ConflictResult();
            SetRoles(conn, tx, id, edit.RoleIds);
            tx.Commit();
        }

        Audit(AuditEvents.UserUpdated, actorUserId, id, new
        {
            before = new { before.Username, before.DisplayName, roles = before.RoleIds },
            after = new { edit.Username, edit.DisplayName, roles = edit.RoleIds },
        });
        return Done(id);
    }

    public AccountResult Disable(string id, string actorUserId) => ChangeStatus(id, UserStatuses.Disabled, AuditEvents.UserDisabled, actorUserId);

    public AccountResult Enable(string id, string actorUserId) => ChangeStatus(id, UserStatuses.Active, AuditEvents.UserEnabled, actorUserId);

    /// <summary>Makes the account a tombstone. What happens to its library and folders is the caller's (US2 onwards).</summary>
    public AccountResult Delete(string id, string actorUserId)
    {
        using var conn = _store.Open();
        var user = Read(conn, "u.id = $v", id).FirstOrDefault();
        if (user == null) return AccountResult.NotFound();
        if (user.Status == UserStatuses.Deleted) return AccountResult.Success(user);
        if (IsLastAdministrator(conn, user)) return AccountResult.Refused(AccountTexts.LastAdministrator);
        // Review R08: turning Team mode on again checks the owner's password, and a tombstone has none.
        if (user.IsOwner) return AccountResult.Refused(AccountTexts.OwnerCannotBeDeleted);

        using (var tx = conn.BeginTransaction())
        {
            // Review R23: checked again inside the (immediate) transaction that writes the tombstone.
            if (Read(conn, "u.id = $v", id, tx).FirstOrDefault() is { } current && IsLastAdministrator(conn, current, tx))
                return AccountResult.Refused(AccountTexts.LastAdministrator);
            TeamStore.Exec(conn,
                "UPDATE users SET status = 'deleted', password_hash = NULL, must_change_password = 0, failed_count = 0, " +
                "locked_until_utc = NULL, row_version = row_version + 1 WHERE id = $id", tx, ("$id", id));
            TeamStore.Exec(conn, "DELETE FROM user_roles WHERE user_id = $id", tx, ("$id", id));
            // Spec 048 (US5): its own shared-connection grants go with it.
            TeamStore.Exec(conn, "DELETE FROM connection_grants WHERE principal_type = 'user' AND principal_id = $id", tx, ("$id", id));
            // Review R34: and its shared-folder grants, or the folder's next grants save is refused for an account that is gone.
            TeamStore.Exec(conn, "DELETE FROM folder_grants WHERE principal_type = 'user' AND principal_id = $id", tx, ("$id", id));
            tx.Commit();
        }

        Audit(AuditEvents.UserDeleted, actorUserId, id, new { username = user.Username });
        return Done(id);
    }

    public AccountResult Unlock(string id, string actorUserId)
    {
        var result = Modify(id, "UPDATE users SET failed_count = 0, locked_until_utc = NULL, row_version = row_version + 1 WHERE id = $id");
        if (result.Ok) Audit(AuditEvents.AccountUnlocked, actorUserId, id, null);
        return result;
    }

    public AccountResult RequirePasswordChange(string id, string actorUserId)
    {
        var result = Modify(id, "UPDATE users SET must_change_password = 1, row_version = row_version + 1 WHERE id = $id");
        if (result.Ok) Audit(AuditEvents.PasswordChangeRequired, actorUserId, id, null);
        return result;
    }

    public AccountResult ResetPassword(string id, string temporaryPassword, string actorUserId)
    {
        var user = Get(id);
        if (user == null) return AccountResult.NotFound();
        if (user.Status == UserStatuses.Deleted) return AccountResult.Refused(AccountTexts.Deleted);
        var problems = PasswordPolicy.Check(temporaryPassword, user.Username, _policy.Get().PasswordMinLength);
        if (problems.Count > 0) return AccountResult.Refused(problems);

        var result = Modify(id,
            "UPDATE users SET password_hash = $h, must_change_password = 1, failed_count = 0, locked_until_utc = NULL, " +
            "row_version = row_version + 1 WHERE id = $id", ("$h", _hasher.Hash(temporaryPassword)));
        if (result.Ok) Audit(AuditEvents.PasswordReset, actorUserId, id, null);
        return result;
    }

    /// <summary>
    /// The user's own change (<c>PasswordChange</c>): the current password must be right and the new one meet the policy and
    /// differ from it. Clears <c>must_change_password</c>.
    /// </summary>
    /// <remarks>
    /// Review R24: the check of the current password is not an unlimited oracle. A locked account is refused before any
    /// check; a wrong password counts towards the lock like a failed sign-in; both are audited as a failed
    /// <c>password.changed</c>. The caller counts the source address (<see cref="SignInThrottle"/>).
    /// </remarks>
    public AccountResult ChangeOwnPassword(string id, string currentPassword, string newPassword, string? sourceAddress = null)
    {
        var user = Get(id);
        if (user == null || !user.IsActive) return AccountResult.NotFound();
        if (user.IsLocked(_store.Now()))
        {
            AuditFailedChange(user, sourceAddress, "locked");
            return AccountResult.Refused(AccountTexts.TooManyWrongPasswords);
        }
        // UI test 2026-12-29, SI-5: nothing was guessed, so nothing is counted or audited.
        if (string.IsNullOrEmpty(currentPassword)) return AccountResult.Refused(AccountTexts.CurrentPasswordMissing);
        if (_hasher.Verify(currentPassword, user.PasswordHash) == PasswordVerification.Failed)
        {
            CountWrongPassword(user, sourceAddress);
            AuditFailedChange(user, sourceAddress, "wrong_password");
            return AccountResult.Refused(AccountTexts.CurrentPasswordWrong);
        }
        var problems = PasswordPolicy.Check(newPassword, user.Username, _policy.Get().PasswordMinLength, currentPassword);
        if (problems.Count > 0) return AccountResult.Refused(problems);

        var result = SetPassword(id, _hasher.Hash(newPassword), mustChange: false);
        if (result.Ok) Audit(AuditEvents.PasswordChanged, id, id, null);
        return result;
    }

    /// <summary>
    /// Sets the owner's password (Team mode turned on for the first time, the support tool): checked against the policy and
    /// stored with <paramref name="mustChange"/>.
    /// </summary>
    public AccountResult SetPasswordChecked(string id, string password, bool mustChange)
    {
        var user = Get(id);
        if (user == null) return AccountResult.NotFound();
        var problems = PasswordPolicy.Check(password, user.Username, _policy.Get().PasswordMinLength);
        if (problems.Count > 0) return AccountResult.Refused(problems);
        return SetPassword(id, _hasher.Hash(password), mustChange);
    }

    // ---------------------------------------------------------------- sign-in support (SignInService)

    internal AccountResult SetPassword(string id, string hash, bool mustChange) =>
        Modify(id, "UPDATE users SET password_hash = $h, must_change_password = $m, row_version = row_version + 1 WHERE id = $id",
            ("$h", hash), ("$m", mustChange ? 1 : 0));

    /// <summary>Counts a failed sign-in; locks the account when the count reaches <paramref name="threshold"/>. True when it locked now.</summary>
    /// <remarks>
    /// Review R07: the read and the write are one immediate transaction, so concurrent failures are all counted, and a failure
    /// counted while the account is locked keeps the lock (it used to write the lock away).
    /// </remarks>
    internal bool RecordFailure(string id, int threshold, TimeSpan lockFor)
    {
        using var conn = _store.Open();
        using var tx = conn.BeginTransaction();
        var now = _store.Now();
        var user = Read(conn, "u.id = $v", id, tx).FirstOrDefault();
        if (user == null || user.IsLocked(now)) return false;

        // An expired lock starts the count again.
        var count = (user.LockedUntilUtc is { } until && until <= now ? 0 : user.FailedCount) + 1;
        var locks = count >= threshold;
        TeamStore.Exec(conn, "UPDATE users SET failed_count = $c, locked_until_utc = $l WHERE id = $id", tx,
            ("$c", locks ? 0 : count), ("$l", locks ? TeamStore.Iso(now + lockFor) : null), ("$id", id));
        tx.Commit();
        return locks;
    }

    /// <summary>
    /// Review R07: a successful sign-in, recorded only while the account is still active, unlocked and holds the password that
    /// was checked (<paramref name="checkedHash"/>). False when the row changed meanwhile; then nothing is written.
    /// </summary>
    internal bool TryRecordSuccess(string id, string? checkedHash, string? rehash, out bool first)
    {
        first = false;
        using var conn = _store.Open();
        using var tx = conn.BeginTransaction();
        var user = Read(conn, "u.id = $v", id, tx).FirstOrDefault();
        if (user == null || !user.IsActive || user.IsLocked(_store.Now()) || !string.Equals(user.PasswordHash, checkedHash, StringComparison.Ordinal))
            return false;
        first = user.LastSignInUtc == null;
        TeamStore.Exec(conn,
            "UPDATE users SET failed_count = 0, locked_until_utc = NULL, last_sign_in_utc = $t" +
            (rehash != null ? ", password_hash = $h" : string.Empty) + " WHERE id = $id", tx,
            ("$t", TeamStore.Iso(_store.Now())), ("$h", rehash), ("$id", id));
        tx.Commit();
        return true;
    }

    /// <summary>
    /// Review R24: a password check outside sign-in (a password change, turning Team mode on) that failed counts like a failed
    /// sign-in and writes <c>account.locked</c> when it locks the account. True when it locked now.
    /// </summary>
    internal bool CountWrongPassword(UserRecord user, string? sourceAddress)
    {
        var policy = _policy.Get();
        var minutes = Math.Max(1, policy.LockoutMinutes);
        if (!RecordFailure(user.Id, Math.Max(1, policy.LockoutThreshold), TimeSpan.FromMinutes(minutes))) return false;
        _audit.Write(new AuditEvent
        {
            Event = AuditEvents.AccountLocked,
            Outcome = AuditOutcomes.Succeeded,
            UserId = user.Id,
            Username = user.Username,
            SourceAddress = sourceAddress,
            Target = "user:" + user.Id,
            Details = JsonSerializer.Serialize(new { minutes = policy.LockoutMinutes }),
        });
        return true;
    }

    /// <summary>A successful sign-in: resets the count and the lock, and records the time. True when it was the first.</summary>
    internal bool RecordSuccess(string id, string? rehash)
    {
        using var conn = _store.Open();
        var first = false;
        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = "SELECT last_sign_in_utc IS NULL FROM users WHERE id = $id";
            cmd.Parameters.AddWithValue("$id", id);
            first = Convert.ToInt64(cmd.ExecuteScalar() ?? 0L) == 1;
        }
        TeamStore.Exec(conn,
            "UPDATE users SET failed_count = 0, locked_until_utc = NULL, last_sign_in_utc = $t" +
            (rehash != null ? ", password_hash = $h" : string.Empty) + " WHERE id = $id", null,
            ("$t", TeamStore.Iso(_store.Now())), ("$h", rehash), ("$id", id));
        return first;
    }

    // ---------------------------------------------------------------- helpers

    private AccountResult ChangeStatus(string id, string status, string auditEvent, string actorUserId)
    {
        using var conn = _store.Open();
        var user = Read(conn, "u.id = $v", id).FirstOrDefault();
        if (user == null) return AccountResult.NotFound();
        if (user.Status == UserStatuses.Deleted) return AccountResult.Refused(AccountTexts.Deleted);
        if (user.Status == status) return AccountResult.Success(user);
        if (status != UserStatuses.Active && IsLastAdministrator(conn, user)) return AccountResult.Refused(AccountTexts.LastAdministrator);

        // Review R23: the check and the write in one immediate transaction.
        using (var tx = conn.BeginTransaction())
        {
            var current = Read(conn, "u.id = $v", id, tx).FirstOrDefault();
            if (current == null || current.Status == UserStatuses.Deleted) return AccountResult.Refused(AccountTexts.Deleted);
            if (status != UserStatuses.Active && IsLastAdministrator(conn, current, tx)) return AccountResult.Refused(AccountTexts.LastAdministrator);
            TeamStore.Exec(conn, "UPDATE users SET status = $s, row_version = row_version + 1 WHERE id = $id", tx, ("$s", status), ("$id", id));
            tx.Commit();
        }
        Audit(auditEvent, actorUserId, id, null);
        return Done(id);
    }

    private AccountResult Modify(string id, string sql, params (string Name, object? Value)[] args)
    {
        using var conn = _store.Open();
        var user = Read(conn, "u.id = $v", id).FirstOrDefault();
        if (user == null) return AccountResult.NotFound();
        if (user.Status == UserStatuses.Deleted) return AccountResult.Refused(AccountTexts.Deleted);
        TeamStore.Exec(conn, sql, null, args.Append(("$id", (object?)id)).ToArray());
        return Done(id);
    }

    private AccountResult Done(string id)
    {
        Changed?.Invoke(id);
        return AccountResult.Success(Get(id));
    }

    /// <summary>Whether a sign-in name has the form of <see cref="AccountTexts.UsernameRule"/>.</summary>
    public static bool IsUsername(string? name) => !string.IsNullOrEmpty(name) && UsernamePattern.IsMatch(name);

    public static bool IsDisplayName(string? name) => name?.Trim().Length is >= 1 and <= 100;

    private List<string> Validate(SqliteConnection conn, UserEdit edit, string? exceptUserId)
    {
        var problems = new List<string>();
        if (!IsUsername(edit.Username))
            problems.Add(AccountTexts.UsernameRule);
        else if (UsernameTaken(conn, edit.Username, exceptUserId))
            problems.Add(AccountTexts.UsernameTaken);

        if (!IsDisplayName(edit.DisplayName)) problems.Add(AccountTexts.DisplayNameRule);
        if (edit.Email is { Length: > 254 }) problems.Add(AccountTexts.EmailRule);

        if (edit.RoleIds == null || edit.RoleIds.Count == 0) problems.Add(AccountTexts.RoleRequired);
        else if (edit.RoleIds.Any(r => !RoleExists(conn, r))) problems.Add(AccountTexts.UnknownRole);
        return problems;
    }

    private static bool UsernameTaken(SqliteConnection conn, string username, string? exceptUserId)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT COUNT(*) FROM users WHERE username_key = $k AND status <> 'deleted' AND id <> $id";
        cmd.Parameters.AddWithValue("$k", Key(username));
        cmd.Parameters.AddWithValue("$id", exceptUserId ?? string.Empty);
        return Convert.ToInt64(cmd.ExecuteScalar()) > 0;
    }

    private static bool RoleExists(SqliteConnection conn, string roleId)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT COUNT(*) FROM roles WHERE id = $id";
        cmd.Parameters.AddWithValue("$id", roleId ?? string.Empty);
        return Convert.ToInt64(cmd.ExecuteScalar()) > 0;
    }

    private static bool IsLastAdministrator(SqliteConnection conn, UserRecord user, SqliteTransaction? tx = null) =>
        user.IsActive && user.RoleIds.Contains(BuiltInRoles.Administrator) && OtherActiveAdministrators(conn, user.Id, tx) == 0;

    /// <summary>Review R23: whether giving <paramref name="id"/> these roles takes the role from the last active administrator, read in <paramref name="tx"/>.</summary>
    private static bool LosesLastAdministrator(SqliteConnection conn, SqliteTransaction tx, string id, IReadOnlyList<string> roleIds) =>
        !roleIds.Contains(BuiltInRoles.Administrator)
        && Read(conn, "u.id = $v", id, tx).FirstOrDefault() is { } current
        && IsLastAdministrator(conn, current, tx);

    private static long OtherActiveAdministrators(SqliteConnection conn, string exceptUserId, SqliteTransaction? tx = null)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText =
            "SELECT COUNT(*) FROM users u JOIN user_roles ur ON ur.user_id = u.id " +
            "WHERE ur.role_id = $admin AND u.status = 'active' AND u.id <> $id";
        cmd.Parameters.AddWithValue("$admin", BuiltInRoles.Administrator);
        cmd.Parameters.AddWithValue("$id", exceptUserId);
        return Convert.ToInt64(cmd.ExecuteScalar());
    }

    private static void SetRoles(SqliteConnection conn, SqliteTransaction tx, string userId, IEnumerable<string> roleIds)
    {
        TeamStore.Exec(conn, "DELETE FROM user_roles WHERE user_id = $u", tx, ("$u", userId));
        foreach (var role in roleIds.Distinct(StringComparer.Ordinal))
            TeamStore.Exec(conn, "INSERT INTO user_roles (user_id, role_id) VALUES ($u, $r)", tx, ("$u", userId), ("$r", role));
    }

    private static int Execute(SqliteConnection conn, SqliteTransaction tx, string sql, params (string Name, object? Value)[] args)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = sql;
        foreach (var (name, value) in args) cmd.Parameters.AddWithValue(name, value ?? DBNull.Value);
        return cmd.ExecuteNonQuery();
    }

    private static List<UserRecord> Read(SqliteConnection conn, string where, string? value, SqliteTransaction? tx = null)
    {
        var users = new List<UserRecord>();
        using (var cmd = conn.CreateCommand())
        {
            cmd.Transaction = tx;
            cmd.CommandText =
                "SELECT u.id, u.username, u.display_name, u.email, u.password_hash, u.must_change_password, u.status, u.failed_count, " +
                "u.locked_until_utc, u.created_utc, u.created_by, u.last_sign_in_utc, u.row_version FROM users u WHERE " + where;
            if (value != null) cmd.Parameters.AddWithValue("$v", value);
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                users.Add(new UserRecord(
                    reader.GetString(0), reader.GetString(1), reader.GetString(2),
                    reader.IsDBNull(3) ? null : reader.GetString(3),
                    reader.IsDBNull(4) ? null : reader.GetString(4),
                    reader.GetInt64(5) != 0, reader.GetString(6), reader.GetInt32(7),
                    TeamStore.ParseIso(reader.GetValue(8)),
                    TeamStore.ParseIso(reader.GetValue(9)) ?? DateTimeOffset.MinValue,
                    reader.IsDBNull(10) ? null : reader.GetString(10),
                    TeamStore.ParseIso(reader.GetValue(11)),
                    reader.GetInt64(12),
                    Array.Empty<string>()));
            }
        }

        if (users.Count == 0) return users;
        // One query for a list, not one per account (UI test 2026-12-29, LE-1).
        var roles = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        using (var cmd = conn.CreateCommand())
        {
            cmd.Transaction = tx;
            cmd.CommandText = "SELECT user_id, role_id FROM user_roles" + (users.Count == 1 ? " WHERE user_id = $u" : string.Empty) + " ORDER BY user_id, role_id";
            if (users.Count == 1) cmd.Parameters.AddWithValue("$u", users[0].Id);
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                if (!roles.TryGetValue(reader.GetString(0), out var held)) roles[reader.GetString(0)] = held = new List<string>();
                held.Add(reader.GetString(1));
            }
        }
        for (var i = 0; i < users.Count; i++)
            if (roles.TryGetValue(users[i].Id, out var held)) users[i] = users[i] with { RoleIds = held };
        return users;
    }

    private void AuditFailedChange(UserRecord user, string? sourceAddress, string reason) =>
        _audit.Write(new AuditEvent
        {
            Event = AuditEvents.PasswordChanged,
            Outcome = AuditOutcomes.Failed,
            UserId = user.Id,
            Username = user.Username,
            SourceAddress = sourceAddress,
            Target = "user:" + user.Id,
            Details = JsonSerializer.Serialize(new { reason }),
        });

    private void Audit(string auditEvent, string? actorUserId, string targetUserId, object? details) =>
        _audit.Write(new AuditEvent
        {
            Event = auditEvent,
            Outcome = AuditOutcomes.Succeeded,
            UserId = actorUserId,
            Target = "user:" + targetUserId,
            Details = details == null ? null : JsonSerializer.Serialize(details),
        });

    private static string Key(string username) => username.ToUpperInvariant();

    private static string? NullIfEmpty(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
