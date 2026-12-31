using AkmlSql.Core.Ipc.Messages;
using AkmlSql.Core.Team;
using AkmlSql.Engine.Team;
using AkmlSql.Engine.Team.Accounts;
using AkmlSql.Engine.Team.Audit;
using Xunit;

namespace AkmlSql.Engine.Tests.Team.Accounts;

/// <summary>
/// Spec 048 (T041, data-model §1.3–§1.4, FR-006–FR-015): Team accounts. Usernames are 3–64 characters of letters, digits and
/// <c>. _ - @</c>, unique without case among accounts that are not deleted (a deleted account's tombstone frees its name). A
/// new account and a reset get a temporary password and must change it. The last active administrator cannot be disabled,
/// deleted or lose the role. Every change is audited; a stale row version is a conflict.
/// </summary>
public sealed class AccountStoreTests : IDisposable
{
    private const string Temporary = "temporary violet harbor";
    private readonly TeamTestKit _kit = new();
    private readonly TeamTestKit.CapturingAuditLog _audit = new();
    private readonly AccountStore _accounts;

    public AccountStoreTests()
    {
        _accounts = new AccountStore(_kit.Store, new PasswordHasher(iterations: 1_000), _audit, new TeamPolicyStore(_kit.Store));
    }

    public void Dispose() => _kit.Dispose();

    private static UserEdit Edit(string username, params string[] roles) =>
        new() { Username = username, DisplayName = username.ToUpperInvariant(), RoleIds = roles.Length == 0 ? new[] { BuiltInRoles.Developer } : roles };

    private UserRecord Create(string username, params string[] roles)
    {
        var result = _accounts.Create(Edit(username, roles), Temporary, actorUserId: TeamStore.OwnerUserId);
        Assert.True(result.Ok, string.Join(" ", result.Problems));
        return result.User!;
    }

    [Theory]
    [InlineData("bob")]
    [InlineData("a.b_c-d@example.com")]
    [InlineData("Bob99")]
    public void A_valid_username_is_accepted(string username)
    {
        Assert.Equal(username, Create(username).Username);
    }

    [Theory]
    [InlineData("ab")]
    [InlineData("")]
    [InlineData("has space")]
    [InlineData("semi;colon")]
    [InlineData("ümlaut")]
    public void An_invalid_username_is_refused(string username)
    {
        var result = _accounts.Create(Edit(username), Temporary, TeamStore.OwnerUserId);

        Assert.False(result.Ok);
        Assert.Contains(AccountTexts.UsernameRule, result.Problems);
    }

    [Fact]
    public void A_username_of_65_characters_is_refused_and_64_is_accepted()
    {
        Assert.False(_accounts.Create(Edit(new string('u', 65)), Temporary, TeamStore.OwnerUserId).Ok);
        Assert.True(_accounts.Create(Edit(new string('u', 64)), Temporary, TeamStore.OwnerUserId).Ok);
    }

    [Fact]
    public void Usernames_are_unique_without_case()
    {
        Create("carol");

        var result = _accounts.Create(Edit("CAROL"), Temporary, TeamStore.OwnerUserId);

        Assert.False(result.Ok);
        Assert.Contains(AccountTexts.UsernameTaken, result.Problems);
    }

    [Fact]
    public void A_deleted_accounts_tombstone_frees_its_name_and_keeps_its_id()
    {
        var first = Create("dave");
        Assert.True(_accounts.Delete(first.Id, TeamStore.OwnerUserId).Ok);

        var second = Create("Dave");

        Assert.NotEqual(first.Id, second.Id);
        Assert.Equal(UserStatuses.Deleted, _accounts.Get(first.Id)!.Status);
        Assert.Equal("dave", _accounts.Get(first.Id)!.Username);
        Assert.Equal(second.Id, _accounts.FindByUsername("dave")!.Id);
    }

    [Fact]
    public void A_new_account_has_a_hashed_temporary_password_it_must_change()
    {
        var user = Create("erin");

        Assert.True(user.MustChangePassword);
        Assert.StartsWith("pbkdf2-sha256$", user.PasswordHash, StringComparison.Ordinal);
        Assert.Null(user.LastSignInUtc);
        Assert.Equal(new[] { BuiltInRoles.Developer }, user.RoleIds);
        Assert.Single(_audit.Of(AuditEvents.UserCreated));
        Assert.DoesNotContain(_audit.Entries, e => (e.Details ?? string.Empty).Contains(Temporary, StringComparison.Ordinal));
    }

    [Fact]
    public void A_temporary_password_must_meet_the_policy()
    {
        var result = _accounts.Create(Edit("frank"), "short", TeamStore.OwnerUserId);

        Assert.False(result.Ok);
        Assert.Contains(PasswordPolicy.TooShortText(12), result.Problems);
    }

    [Fact]
    public void An_account_needs_a_known_role()
    {
        Assert.Contains(AccountTexts.RoleRequired, _accounts.Create(Edit("gina", Array.Empty<string>()) with { RoleIds = Array.Empty<string>() },
            Temporary, TeamStore.OwnerUserId).Problems);
        Assert.Contains(AccountTexts.UnknownRole, _accounts.Create(Edit("gina", "no-such-role"), Temporary, TeamStore.OwnerUserId).Problems);
    }

    [Fact]
    public void A_reset_sets_a_new_temporary_password_and_requires_a_change()
    {
        var user = Create("hana");
        _kit.Exec("UPDATE users SET must_change_password = 0 WHERE id = $u", ("$u", user.Id));

        var result = _accounts.ResetPassword(user.Id, "another temporary one", TeamStore.OwnerUserId);

        Assert.True(result.Ok);
        var after = _accounts.Get(user.Id)!;
        Assert.True(after.MustChangePassword);
        Assert.NotEqual(user.PasswordHash, after.PasswordHash);
        Assert.Single(_audit.Of(AuditEvents.PasswordReset));
    }

    [Fact]
    public void An_update_with_a_stale_row_version_is_a_conflict()
    {
        var user = Create("ivan");
        Assert.True(_accounts.Update(user.Id, Edit("ivan") with { DisplayName = "Ivan I", RowVersion = user.RowVersion }, TeamStore.OwnerUserId).Ok);

        var stale = _accounts.Update(user.Id, Edit("ivan") with { DisplayName = "Ivan II", RowVersion = user.RowVersion }, TeamStore.OwnerUserId);

        Assert.False(stale.Ok);
        Assert.True(stale.Conflict);
        Assert.Equal("Ivan I", _accounts.Get(user.Id)!.DisplayName);
    }

    [Fact]
    public void Disable_and_enable_move_the_status_and_are_audited()
    {
        var user = Create("jane");

        Assert.True(_accounts.Disable(user.Id, TeamStore.OwnerUserId).Ok);
        Assert.Equal(UserStatuses.Disabled, _accounts.Get(user.Id)!.Status);
        Assert.True(_accounts.Enable(user.Id, TeamStore.OwnerUserId).Ok);
        Assert.Equal(UserStatuses.Active, _accounts.Get(user.Id)!.Status);
        Assert.Single(_audit.Of(AuditEvents.UserDisabled));
        Assert.Single(_audit.Of(AuditEvents.UserEnabled));
    }

    [Fact]
    public void A_deleted_account_cannot_be_enabled_or_changed()
    {
        var user = Create("kate");
        _accounts.Delete(user.Id, TeamStore.OwnerUserId);

        Assert.False(_accounts.Enable(user.Id, TeamStore.OwnerUserId).Ok);
        Assert.False(_accounts.ResetPassword(user.Id, Temporary, TeamStore.OwnerUserId).Ok);
    }

    [Fact]
    public void The_last_active_administrator_cannot_be_disabled_deleted_or_lose_the_role()
    {
        // The owner is the only administrator of a new store.
        Assert.Equal(AccountTexts.LastAdministrator, _accounts.Disable(TeamStore.OwnerUserId, TeamStore.OwnerUserId).Message);
        Assert.Equal(AccountTexts.LastAdministrator, _accounts.Delete(TeamStore.OwnerUserId, TeamStore.OwnerUserId).Message);
        var owner = _accounts.Get(TeamStore.OwnerUserId)!;
        var demote = _accounts.Update(owner.Id, new UserEdit
        {
            Username = owner.Username, DisplayName = owner.DisplayName, RoleIds = new[] { BuiltInRoles.Developer }, RowVersion = owner.RowVersion,
        }, TeamStore.OwnerUserId);
        Assert.False(demote.Ok);
        Assert.Contains(AccountTexts.LastAdministrator, demote.Problems);
        Assert.Equal(UserStatuses.Active, _accounts.Get(TeamStore.OwnerUserId)!.Status);
    }

    [Fact]
    public void With_another_active_administrator_one_may_be_disabled()
    {
        var second = Create("lena", BuiltInRoles.Administrator);

        Assert.True(_accounts.Disable(TeamStore.OwnerUserId, second.Id).Ok);
        Assert.Equal(AccountTexts.LastAdministrator, _accounts.Disable(second.Id, second.Id).Message);
    }

    /// <summary>
    /// Review R08: the owner account cannot be deleted, even with another administrator: turning Team mode on again after it
    /// was turned off checks the owner's password, and a tombstone has none.
    /// </summary>
    [Fact]
    public void The_owner_account_cannot_be_deleted()
    {
        Create("olga", BuiltInRoles.Administrator);
        var hash = _accounts.Get(TeamStore.OwnerUserId)!.PasswordHash;

        var result = _accounts.Delete(TeamStore.OwnerUserId, TeamStore.OwnerUserId);

        Assert.False(result.Ok);
        Assert.Equal(AccountTexts.OwnerCannotBeDeleted, result.Message);
        var owner = _accounts.Get(TeamStore.OwnerUserId)!;
        Assert.Equal(UserStatuses.Active, owner.Status);
        Assert.Equal(hash, owner.PasswordHash);
        Assert.Empty(_audit.Of(AuditEvents.UserDeleted));
    }

    /// <summary>
    /// Review R23: the last-administrator check and the change are one transaction. While another writer holds the store and
    /// disables the second administrator, disabling the owner waits for it, then sees that no other administrator is left.
    /// </summary>
    [Fact]
    public async Task The_last_administrator_check_is_atomic_with_a_status_change()
    {
        var second = Create("pavel", BuiltInRoles.Administrator);
        var disable = await RaceWith("UPDATE users SET status = 'disabled' WHERE id = $u", second.Id,
            () => _accounts.Disable(TeamStore.OwnerUserId, second.Id));

        Assert.Equal(AccountTexts.LastAdministrator, disable.Message);
        Assert.Equal(UserStatuses.Active, _accounts.Get(TeamStore.OwnerUserId)!.Status);
    }

    /// <summary>Review R23: the same for removing the Administrator role.</summary>
    [Fact]
    public async Task The_last_administrator_check_is_atomic_with_a_role_change()
    {
        var second = Create("petra", BuiltInRoles.Administrator);
        var owner = _accounts.Get(TeamStore.OwnerUserId)!;
        var demote = await RaceWith("DELETE FROM user_roles WHERE user_id = $u", second.Id,
            () => _accounts.Update(owner.Id, new UserEdit
            {
                Username = owner.Username, DisplayName = owner.DisplayName, RoleIds = new[] { BuiltInRoles.Developer }, RowVersion = owner.RowVersion,
            }, second.Id));

        Assert.Contains(AccountTexts.LastAdministrator, demote.Problems);
        Assert.Contains(BuiltInRoles.Administrator, _accounts.Get(TeamStore.OwnerUserId)!.RoleIds);
    }

    /// <summary>Runs <paramref name="change"/> while another connection holds a write transaction that applies <paramref name="sql"/>.</summary>
    private async Task<AccountResult> RaceWith(string sql, string userId, Func<AccountResult> change)
    {
        using var other = _kit.Store.Open();
        using var tx = other.BeginTransaction();
        using (var cmd = other.CreateCommand())
        {
            cmd.Transaction = tx;
            cmd.CommandText = sql;
            cmd.Parameters.AddWithValue("$u", userId);
            cmd.ExecuteNonQuery();
        }
        var running = Task.Run(change);
        await Task.Delay(400);
        tx.Commit();
        return await running;
    }

    /// <summary>
    /// Review R24: a wrong current password in a password change counts like a failed sign-in: the policy's threshold locks
    /// the account, a locked account's change is refused before any check, and each refusal is audited as failed.
    /// </summary>
    [Fact]
    public void Wrong_current_passwords_in_a_change_lock_the_account_and_are_audited()
    {
        var user = Create("quentin");

        for (var i = 0; i < 5; i++)
            Assert.Equal(AccountTexts.CurrentPasswordWrong, _accounts.ChangeOwnPassword(user.Id, "guess number " + i, "new violet harbor one").Message);

        Assert.NotNull(_accounts.Get(user.Id)!.LockedUntilUtc);
        var locked = _accounts.ChangeOwnPassword(user.Id, Temporary, "new violet harbor one");
        Assert.False(locked.Ok);
        Assert.Equal(AccountTexts.TooManyWrongPasswords, locked.Message);
        Assert.Equal(user.PasswordHash, _accounts.Get(user.Id)!.PasswordHash);
        Assert.Equal(6, _audit.Of(AuditEvents.PasswordChanged).Count(e => e.Outcome == AuditOutcomes.Failed));
        Assert.Single(_audit.Of(AuditEvents.AccountLocked));
    }

    /// <summary>UI test 2026-12-29, SI-5: Enter pressed five times with the box left empty locked a new account for 15 minutes.</summary>
    [Theory]
    [InlineData("")]
    [InlineData(null)]
    public void A_missing_current_password_is_asked_for_and_is_not_a_failed_attempt(string? missing)
    {
        var user = Create("priya");

        for (var i = 0; i < 6; i++)
            Assert.Equal(AccountTexts.CurrentPasswordMissing, Assert.Single(_accounts.ChangeOwnPassword(user.Id, missing!, "new violet harbor one").Problems));

        var after = _accounts.Get(user.Id)!;
        Assert.Equal(0, after.FailedCount);
        Assert.Null(after.LockedUntilUtc);
        Assert.Empty(_audit.Of(AuditEvents.PasswordChanged));
        Assert.True(_accounts.ChangeOwnPassword(user.Id, Temporary, "new violet harbor one").Ok);
    }

    [Fact]
    public void A_disabled_administrator_does_not_count_as_another()
    {
        var second = Create("mona", BuiltInRoles.Administrator);
        Assert.True(_accounts.Disable(second.Id, TeamStore.OwnerUserId).Ok);

        Assert.False(_accounts.Disable(TeamStore.OwnerUserId, TeamStore.OwnerUserId).Ok);
    }

    [Fact]
    public void Unlock_clears_the_lock_and_the_count()
    {
        var user = Create("nina");
        _kit.Exec("UPDATE users SET failed_count = 5, locked_until_utc = $t WHERE id = $u",
            ("$t", TeamStore.Iso(_kit.Now.AddMinutes(10))), ("$u", user.Id));

        Assert.True(_accounts.Unlock(user.Id, TeamStore.OwnerUserId).Ok);

        var after = _accounts.Get(user.Id)!;
        Assert.Null(after.LockedUntilUtc);
        Assert.Equal(0, after.FailedCount);
        Assert.Single(_audit.Of(AuditEvents.AccountUnlocked));
    }

    [Fact]
    public void Require_password_change_sets_the_flag()
    {
        var user = Create("omar");
        _kit.Exec("UPDATE users SET must_change_password = 0 WHERE id = $u", ("$u", user.Id));

        Assert.True(_accounts.RequirePasswordChange(user.Id, TeamStore.OwnerUserId).Ok);

        Assert.True(_accounts.Get(user.Id)!.MustChangePassword);
        Assert.Single(_audit.Of(AuditEvents.PasswordChangeRequired));
    }

    [Fact]
    public void A_list_leaves_out_tombstones_unless_asked()
    {
        var gone = Create("pete");
        Create("quinn");
        _accounts.Delete(gone.Id, TeamStore.OwnerUserId);

        Assert.DoesNotContain(_accounts.List(), u => u.Id == gone.Id);
        Assert.Contains(_accounts.List(includeDeleted: true), u => u.Id == gone.Id);
        Assert.Contains(_accounts.List(), u => u.Id == TeamStore.OwnerUserId);
    }

    [Fact]
    public void A_users_own_password_change_checks_the_current_one_and_the_policy()
    {
        var user = Create("rita");

        Assert.Equal(AccountTexts.CurrentPasswordWrong, Assert.Single(_accounts.ChangeOwnPassword(user.Id, "not it", "new violet harbor one").Problems));
        Assert.Contains(PasswordPolicy.ContainsUsernameText, _accounts.ChangeOwnPassword(user.Id, Temporary, "rita rita rita rita").Problems);
        Assert.Contains(PasswordPolicy.SameAsCurrentText, _accounts.ChangeOwnPassword(user.Id, Temporary, Temporary).Problems);

        var ok = _accounts.ChangeOwnPassword(user.Id, Temporary, "new violet harbor one");

        Assert.True(ok.Ok);
        Assert.False(_accounts.Get(user.Id)!.MustChangePassword);
        // Review R24: the refused attempts above are audited as failed changes.
        Assert.Single(_audit.Of(AuditEvents.PasswordChanged), e => e.Outcome == AuditOutcomes.Succeeded);
    }
}

/// <summary>Spec 048 (T053): roles are listed built-in first, each with its permissions and how many accounts hold it.</summary>
public sealed class RoleStoreTests : IDisposable
{
    private readonly TeamTestKit _kit = new();

    public void Dispose() => _kit.Dispose();

    [Fact]
    public void The_built_in_roles_come_first_with_their_permissions_and_holders()
    {
        _kit.AddRole("Auditors", TeamPermissions.ActivityReview);
        _kit.AddUser("ada", BuiltInRoles.Developer);

        var roles = new RoleStore(_kit.Store).List();

        Assert.Equal(new[] { "administrator", "developer", "analyst" }, roles.Take(3).Select(r => r.Id));
        Assert.Equal("Auditors", roles[3].Name);
        Assert.False(roles[3].IsBuiltIn);
        Assert.Equal(TeamPermissions.All.Count, roles[0].Permissions.Count);
        Assert.Equal(new[] { TeamPermissions.RunRead, TeamPermissions.AiUse }.OrderBy(p => p), roles[2].Permissions.OrderBy(p => p));
        Assert.Equal(1, roles[0].UserCount);   // the owner
        Assert.Equal(1, roles[1].UserCount);
    }
}
