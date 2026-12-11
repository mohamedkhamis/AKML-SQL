using AkmlSql.Core.Ipc;
using AkmlSql.Core.Ipc.Messages;
using AkmlSql.Core.Team;
using AkmlSql.Engine.Team;
using AkmlSql.Engine.Team.Accounts;
using AkmlSql.Engine.Team.Audit;
using AkmlSql.Engine.Team.Sessions;
using AkmlSql.Engine.Tests.Pairing;
using Xunit;

namespace AkmlSql.Engine.Tests.Team.Handlers;

/// <summary>
/// Spec 048 live QA cycle 2 (C1–C3, specs/048-web-user-management/live-playwright-qa-2026-12-02-cycle2.md): a delegated
/// administrator can't hand out, or act on, more than they hold. Each test replays a takeover the live run made, through the
/// router and the access guard, and checks the account or role is unchanged and the refusal is audited.
/// </summary>
[Collection(BridgeConnectionCollection.Name)]
public sealed class DelegationGuardTests : IDisposable
{
    private const string Temporary = "temporary violet harbor";
    private readonly TeamEngineHarness _h = new();

    public void Dispose() => _h.Dispose();

    private string Role(string name, params string[] permissions)
    {
        var created = _h.Team.Roles.Create(name, permissions);
        Assert.True(created.Ok, created.Message);
        return created.Role!.Id;
    }

    private UserAdminResponse Users(TeamPrincipal actor, UserAdminRequest request) =>
        _h.Send<UserAdminRequest, UserAdminResponse>(actor, MessageTypes.UserAdminRequest, request)!;

    private RoleAdminResponse Roles(TeamPrincipal actor, RoleAdminRequest request) =>
        _h.Send<RoleAdminRequest, RoleAdminResponse>(actor, MessageTypes.RoleAdminRequest, request)!;

    private UserAdminResponse SetRoles(TeamPrincipal actor, string userId, params string[] roles)
    {
        var user = _h.Team.Accounts.Get(userId)!;
        return Users(actor, new UserAdminRequest
        {
            Action = UserAdminActions.Update, UserId = userId,
            User = new UserEditDto { Username = user.Username, DisplayName = user.DisplayName, RoleIds = roles, RowVersion = (int)user.RowVersion },
        });
    }

    // --- C1: a users.manage delegate can't promote anyone above themselves ------------------------------------------------

    [Fact]
    public void A_user_delegate_cannot_give_themselves_the_administrator_role()
    {
        var helpdesk = Role("Helpdesk", TeamPermissions.UsersManage);
        var (me, principal, _) = _h.SignedInUser("hal", helpdesk);

        var reply = SetRoles(principal, me, helpdesk, BuiltInRoles.Administrator);

        Assert.False(reply.Ok);
        Assert.Equal(DelegationTexts.OwnRoles, reply.Message);
        Assert.Equal(new[] { helpdesk }, _h.Team.Accounts.Get(me)!.RoleIds);
        Assert.False(_h.Team.Permissions.Get(me)!.Permissions.Contains(TeamPermissions.TeamManage));
        Assert.Contains(_h.Audit.Entries, e => e.Event == AuditEvents.UserUpdated && e.Outcome == AuditOutcomes.Refused && e.UserId == me);
    }

    [Fact]
    public void A_user_delegate_cannot_create_or_promote_an_account_to_a_role_they_do_not_hold()
    {
        var helpdesk = Role("Helpdesk", TeamPermissions.UsersManage, TeamPermissions.RunRead, TeamPermissions.AiUse);
        var (_, principal, _) = _h.SignedInUser("hal", helpdesk);

        var create = Users(principal, new UserAdminRequest
        {
            Action = UserAdminActions.Create, TemporaryPassword = Temporary,
            User = new UserEditDto { Username = "second", DisplayName = "Second account", RoleIds = new[] { BuiltInRoles.Administrator } },
        });
        Assert.False(create.Ok);
        Assert.StartsWith("You can't give the role Administrator: it has permissions you don't have (Manage roles,", create.Message);
        Assert.Null(_h.Team.Accounts.List().FirstOrDefault(u => u.Username == "second"));

        // An analyst's permissions are all held by this delegate, so that account is theirs to manage, but not to promote.
        var analyst = Users(principal, new UserAdminRequest
        {
            Action = UserAdminActions.Create, TemporaryPassword = Temporary,
            User = new UserEditDto { Username = "ana", DisplayName = "Ana", RoleIds = new[] { BuiltInRoles.Analyst } },
        });
        Assert.True(analyst.Ok, analyst.Message);
        var promote = SetRoles(principal, analyst.Users[0].Id, BuiltInRoles.Analyst, BuiltInRoles.Developer);
        Assert.False(promote.Ok);
        Assert.StartsWith("You can't give the role Developer", promote.Message);
        Assert.Equal(new[] { BuiltInRoles.Analyst }, _h.Team.Accounts.Get(analyst.Users[0].Id)!.RoleIds);
    }

    [Fact]
    public void A_user_delegate_without_an_analysts_permissions_is_told_which_ones_are_missing()
    {
        var helpdesk = Role("Helpdesk", TeamPermissions.UsersManage);
        var (_, principal, _) = _h.SignedInUser("hal", helpdesk);

        var reply = Users(principal, new UserAdminRequest
        {
            Action = UserAdminActions.Create, TemporaryPassword = Temporary,
            User = new UserEditDto { Username = "ana", DisplayName = "Ana", RoleIds = new[] { BuiltInRoles.Analyst } },
        });

        Assert.Equal("You can't give the role Analyst: it has permissions you don't have (Run read statements, Use AI assistance).", reply.Message);
        Assert.Contains(reply.Message, reply.Problems);
    }

    // --- C2: a delegate can't take over, lock out or sign out an account above them -----------------------------------------

    [Theory]
    [InlineData(UserAdminActions.ResetPassword)]
    [InlineData(UserAdminActions.Disable)]
    [InlineData(UserAdminActions.Delete)]
    [InlineData(UserAdminActions.RequirePasswordChange)]
    [InlineData(UserAdminActions.SignOutEverywhere)]
    public void A_user_delegate_cannot_act_on_an_administrator(string action)
    {
        var helpdesk = Role("Helpdesk", TeamPermissions.UsersManage);
        var (_, principal, _) = _h.SignedInUser("hal", helpdesk);
        var (admin, adminPrincipal, _) = _h.SignedInUser("ada", BuiltInRoles.Administrator);

        var reply = Users(principal, new UserAdminRequest { Action = action, UserId = admin, TemporaryPassword = Temporary, DeletePrivateQueries = true });

        Assert.False(reply.Ok);
        Assert.Equal(DelegationTexts.AccountAbove("ada"), reply.Message);
        var after = _h.Team.Accounts.Get(admin)!;
        Assert.Equal(UserStatuses.Active, after.Status);
        Assert.False(after.MustChangePassword);
        Assert.True(_h.Team.Sessions.Check(adminPrincipal.SessionId!, admin).IsValid);
        Assert.Contains(_h.Audit.Entries, e => e.Outcome == AuditOutcomes.Refused && e.Target == "user:" + admin);
    }

    [Fact]
    public void Ending_an_administrators_sessions_through_session_end_is_refused_too()
    {
        var helpdesk = Role("Helpdesk", TeamPermissions.UsersManage);
        var (_, principal, _) = _h.SignedInUser("hal", helpdesk);
        var (admin, adminPrincipal, _) = _h.SignedInUser("ada", BuiltInRoles.Administrator);

        var reply = _h.Send<SessionEndRequest, SessionEndResponse>(principal, MessageTypes.SessionEndRequest, new SessionEndRequest { UserId = admin })!;

        Assert.False(reply.Ok);
        Assert.Equal(DelegationTexts.AccountAbove("ada"), reply.Message);
        Assert.True(_h.Team.Sessions.Check(adminPrincipal.SessionId!, admin).IsValid);
    }

    [Theory]
    [InlineData(UserAdminActions.ResetPassword)]
    [InlineData(UserAdminActions.Disable)]
    [InlineData(UserAdminActions.Delete)]
    [InlineData(UserAdminActions.RequirePasswordChange)]
    [InlineData(UserAdminActions.SignOutEverywhere)]
    [InlineData(UserAdminActions.Update)]
    public void Only_the_owner_acts_on_the_owners_account(string action)
    {
        var (_, admin, _) = _h.SignedInUser("ada", BuiltInRoles.Administrator);
        var owner = _h.Team.Accounts.Get(TeamStore.OwnerUserId)!;

        var reply = action == UserAdminActions.Update
            ? SetRoles(admin, owner.Id, BuiltInRoles.Analyst)
            : Users(admin, new UserAdminRequest { Action = action, UserId = owner.Id, TemporaryPassword = Temporary, DeletePrivateQueries = true });

        Assert.False(reply.Ok);
        Assert.Equal(DelegationTexts.OwnerOnly, reply.Message);
        var after = _h.Team.Accounts.Get(owner.Id)!;
        Assert.Equal(owner.RoleIds, after.RoleIds);
        Assert.Equal(UserStatuses.Active, after.Status);
        Assert.False(after.MustChangePassword);
    }

    [Theory]
    [InlineData(UserAdminActions.Disable, DelegationTexts.DisableSelf)]
    [InlineData(UserAdminActions.Delete, DelegationTexts.DeleteSelf)]
    [InlineData(UserAdminActions.ResetPassword, DelegationTexts.ResetSelf)]
    public void Nobody_disables_deletes_or_resets_themselves_here(string action, string text)
    {
        var (me, principal, _) = _h.SignedInUser("ada", BuiltInRoles.Administrator);

        var reply = Users(principal, new UserAdminRequest { Action = action, UserId = me, TemporaryPassword = Temporary, DeletePrivateQueries = true });

        Assert.Equal(text, reply.Message);
        Assert.Equal(UserStatuses.Active, _h.Team.Accounts.Get(me)!.Status);
    }

    [Fact]
    public void An_administrator_still_manages_accounts_and_can_rename_themselves()
    {
        var (me, principal, _) = _h.SignedInUser("ada", BuiltInRoles.Administrator);
        var (dev, _, _) = _h.SignedInUser("dev", BuiltInRoles.Developer);

        Assert.True(Users(principal, new UserAdminRequest { Action = UserAdminActions.ResetPassword, UserId = dev, TemporaryPassword = Temporary }).Ok);
        Assert.True(SetRoles(principal, dev, BuiltInRoles.Administrator).Ok);

        var self = _h.Team.Accounts.Get(me)!;
        var rename = Users(principal, new UserAdminRequest
        {
            Action = UserAdminActions.Update, UserId = me,
            User = new UserEditDto { Username = self.Username, DisplayName = "Ada Lovelace", RoleIds = self.RoleIds.ToArray(), RowVersion = (int)self.RowVersion },
        });
        Assert.True(rename.Ok, rename.Message);
    }

    /// <summary>Code review of PR #262: Enable and Unlock were not checked, so a helpdesk delegate could re-enable an administrator
    /// the owner had disabled (say, because it was compromised) or unlock the owner after a brute-force lockout.</summary>
    [Fact]
    public void A_delegate_cannot_enable_or_unlock_an_account_above_them_or_the_owner()
    {
        var helpdesk = Role("Helpdesk", TeamPermissions.UsersManage);
        var (_, principal, _) = _h.SignedInUser("hal", helpdesk);
        var (admin, _, _) = _h.SignedInUser("ada", BuiltInRoles.Administrator);
        _h.Kit.Exec("UPDATE users SET status = $s WHERE id = $u", ("$s", UserStatuses.Disabled), ("$u", admin));
        _h.Kit.Exec("UPDATE users SET failed_count = 5, locked_until_utc = $t WHERE id = $u",
            ("$t", TeamStore.Iso(_h.Kit.Now.AddMinutes(10))), ("$u", TeamStore.OwnerUserId));

        var enable = Users(principal, new UserAdminRequest { Action = UserAdminActions.Enable, UserId = admin });
        var unlock = Users(principal, new UserAdminRequest { Action = UserAdminActions.Unlock, UserId = TeamStore.OwnerUserId });

        Assert.Equal(DelegationTexts.AccountAbove("ada"), enable.Message);
        Assert.Equal(DelegationTexts.OwnerOnly, unlock.Message);
        Assert.Equal(UserStatuses.Disabled, _h.Team.Accounts.Get(admin)!.Status);
        Assert.NotNull(_h.Team.Accounts.Get(TeamStore.OwnerUserId)!.LockedUntilUtc);
    }

    [Fact]
    public void A_delegate_enables_and_unlocks_an_account_within_their_permissions()
    {
        var helpdesk = Role("Helpdesk", TeamPermissions.UsersManage, TeamPermissions.RunRead, TeamPermissions.AiUse);
        var (_, principal, _) = _h.SignedInUser("hal", helpdesk);
        var (ana, _, _) = _h.SignedInUser("ana", BuiltInRoles.Analyst);
        _h.Kit.Exec("UPDATE users SET status = $s, failed_count = 5, locked_until_utc = $t WHERE id = $u",
            ("$s", UserStatuses.Disabled), ("$t", TeamStore.Iso(_h.Kit.Now.AddMinutes(10))), ("$u", ana));

        Assert.True(Users(principal, new UserAdminRequest { Action = UserAdminActions.Enable, UserId = ana }).Ok);
        Assert.True(Users(principal, new UserAdminRequest { Action = UserAdminActions.Unlock, UserId = ana }).Ok);
    }

    // --- C3: a roles.manage delegate can't widen a role past their own permissions -----------------------------------------

    [Fact]
    public void A_role_delegate_cannot_add_permissions_they_do_not_hold_to_their_own_role()
    {
        var roleAdmin = Role("Role admin", TeamPermissions.RolesManage);
        var (me, principal, _) = _h.SignedInUser("rob", roleAdmin);
        var record = _h.Team.Roles.Get(roleAdmin)!;

        var reply = Roles(principal, new RoleAdminRequest
        {
            Action = RoleAdminActions.Update, RoleId = roleAdmin,
            Role = new RoleDto { Id = roleAdmin, Name = record.Name, Permissions = TeamPermissions.All.ToArray(), RowVersion = (int)record.RowVersion },
        });

        Assert.False(reply.Ok);
        Assert.StartsWith("You can only give a role permissions you have yourself. You don't have: Manage users, Manage shared connections", reply.Message);
        Assert.Equal(new[] { TeamPermissions.RolesManage }, _h.Team.Roles.Get(roleAdmin)!.Permissions);
        Assert.False(_h.Team.Permissions.Get(me)!.Permissions.Contains(TeamPermissions.TeamManage));
        Assert.Contains(_h.Audit.Entries, e => e.Event == AuditEvents.RoleUpdated && e.Outcome == AuditOutcomes.Refused);
    }

    /// <summary>Code review of PR #262: the check read the role from RoleId only while the update wrote to RoleId ?? Role.Id, so
    /// an update naming its role only in Role.Id skipped the check and gave a role delegate every permission.</summary>
    [Fact]
    public void An_update_that_names_its_role_only_in_the_role_body_is_checked_too()
    {
        var roleAdmin = Role("Role admin", TeamPermissions.RolesManage);
        var (me, principal, _) = _h.SignedInUser("rob", roleAdmin);
        var powerful = Role("Powerful", TeamPermissions.RunRead, TeamPermissions.RunAdmin);
        var own = _h.Team.Roles.Get(roleAdmin)!;
        var above = _h.Team.Roles.Get(powerful)!;

        var widen = Roles(principal, new RoleAdminRequest
        {
            Action = RoleAdminActions.Update, RoleId = null,
            Role = new RoleDto { Id = roleAdmin, Name = own.Name, Permissions = TeamPermissions.All.ToArray(), RowVersion = (int)own.RowVersion },
        });
        var change = Roles(principal, new RoleAdminRequest
        {
            Action = RoleAdminActions.Update, RoleId = "",
            Role = new RoleDto { Id = powerful, Name = "Powerful", Permissions = new[] { TeamPermissions.RolesManage }, RowVersion = (int)above.RowVersion },
        });

        Assert.False(widen.Ok);
        Assert.StartsWith("You can only give a role permissions you have yourself.", widen.Message);
        Assert.Equal(DelegationTexts.RoleAbove, change.Message);
        Assert.Equal(new[] { TeamPermissions.RolesManage }, _h.Team.Roles.Get(roleAdmin)!.Permissions);
        Assert.Equal(above.Permissions, _h.Team.Roles.Get(powerful)!.Permissions);
        Assert.False(_h.Team.Permissions.Get(me)!.Permissions.Contains(TeamPermissions.TeamManage));
    }

    [Fact]
    public void A_role_delegate_cannot_create_copy_change_or_delete_a_role_above_them()
    {
        var roleAdmin = Role("Role admin", TeamPermissions.RolesManage, TeamPermissions.RunRead);
        var (_, principal, _) = _h.SignedInUser("rob", roleAdmin);
        var powerful = Role("Powerful", TeamPermissions.RunRead, TeamPermissions.RunAdmin);
        var record = _h.Team.Roles.Get(powerful)!;

        Assert.False(Roles(principal, new RoleAdminRequest
        {
            Action = RoleAdminActions.Create, Role = new RoleDto { Name = "Mine", Permissions = new[] { TeamPermissions.UsersManage } },
        }).Ok);
        Assert.False(Roles(principal, new RoleAdminRequest
        {
            Action = RoleAdminActions.Copy, CopyFromRoleId = BuiltInRoles.Administrator, Role = new RoleDto { Name = "Admin copy" },
        }).Ok);
        Assert.Equal(DelegationTexts.RoleAbove, Roles(principal, new RoleAdminRequest
        {
            Action = RoleAdminActions.Update, RoleId = powerful,
            Role = new RoleDto { Id = powerful, Name = "Powerful", Permissions = new[] { TeamPermissions.RunRead }, RowVersion = (int)record.RowVersion },
        }).Message);
        Assert.Equal(DelegationTexts.RoleAbove, Roles(principal, new RoleAdminRequest { Action = RoleAdminActions.Delete, RoleId = powerful }).Message);
        Assert.NotNull(_h.Team.Roles.Get(powerful));
    }

    [Fact]
    public void A_role_delegate_manages_roles_within_their_permissions()
    {
        var roleAdmin = Role("Role admin", TeamPermissions.RolesManage, TeamPermissions.RunRead, TeamPermissions.AiUse);
        var (_, principal, _) = _h.SignedInUser("rob", roleAdmin);

        var created = Roles(principal, new RoleAdminRequest
        {
            Action = RoleAdminActions.Create, Role = new RoleDto { Name = "Readers", Permissions = new[] { TeamPermissions.RunRead } },
        });
        Assert.True(created.Ok, created.Message);
        var copy = Roles(principal, new RoleAdminRequest
        {
            Action = RoleAdminActions.Copy, CopyFromRoleId = BuiltInRoles.Analyst, Role = new RoleDto { Name = "Analyst copy" },
        });
        Assert.True(copy.Ok, copy.Message);
        Assert.True(Roles(principal, new RoleAdminRequest { Action = RoleAdminActions.Delete, RoleId = created.Roles[0].Id }).Ok);
    }
}
