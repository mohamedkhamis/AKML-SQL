using AkmlSql.Core.Ipc;
using AkmlSql.Core.Ipc.Messages;
using AkmlSql.Core.Team;
using AkmlSql.Engine.Pairing;
using AkmlSql.Engine.Team;
using AkmlSql.Engine.Team.Accounts;
using AkmlSql.Engine.Team.Audit;
using AkmlSql.Engine.Tests.Pairing;
using Xunit;

namespace AkmlSql.Engine.Tests.Team.Handlers;

/// <summary>
/// Spec 048 (T044, ipc-team.md §4.3, FR-006–FR-015): <c>UserAdmin</c>, every action, through the router and guard. Also
/// <c>RoleAdmin list</c> and <c>Directory</c>.
/// </summary>
[Collection(BridgeConnectionCollection.Name)]
public sealed class UserAdminHandlerTests : IDisposable
{
    private const string Temporary = "temporary violet harbor";
    private const string ConnStr = "Server=127.0.0.1,1;Database=Northwind;User ID=u;Password=p;Encrypt=True;TrustServerCertificate=True;Connect Timeout=1";
    private readonly TeamEngineHarness _h = new();

    public void Dispose() => _h.Dispose();

    private UserAdminResponse Admin(UserAdminRequest request) =>
        _h.Send<UserAdminRequest, UserAdminResponse>(_h.OwnerSession, MessageTypes.UserAdminRequest, request)!;

    private UserDto CreateUser(string username, params string[] roles)
    {
        var reply = Admin(new UserAdminRequest
        {
            Action = UserAdminActions.Create,
            User = new UserEditDto { Username = username, DisplayName = username.ToUpperInvariant(), RoleIds = roles.Length == 0 ? new[] { BuiltInRoles.Developer } : roles },
            TemporaryPassword = Temporary,
        });
        Assert.True(reply.Ok, string.Join(" ", reply.Problems));
        return Assert.Single(reply.Users);
    }

    [Fact]
    public void Users_need_users_manage()
    {
        var (_, analyst, _) = _h.SignedInUser("anna", BuiltInRoles.Analyst);

        var refused = Assert.Throws<TeamEngineHarness.RefusedException>(() =>
            _h.Send<UserAdminRequest, UserAdminResponse>(analyst, MessageTypes.UserAdminRequest, new UserAdminRequest { Action = UserAdminActions.List }));
        Assert.Equal("You don't have permission to manage users. Ask an administrator.", refused.Message);
    }

    [Fact]
    public void Create_list_and_get()
    {
        var created = CreateUser("bert");

        Assert.True(created.MustChangePassword);
        Assert.Equal(UserStatuses.Active, created.Status);
        Assert.Contains(Admin(new UserAdminRequest { Action = UserAdminActions.List }).Users, u => u.Id == created.Id);
        Assert.Equal("bert", Assert.Single(Admin(new UserAdminRequest { Action = UserAdminActions.Get, UserId = created.Id }).Users).Username);
        Assert.Contains(_h.Audit.Entries, e => e.Event == AuditEvents.UserCreated && e.UserId == TeamStore.OwnerUserId);
    }

    [Fact]
    public void A_create_with_problems_says_them()
    {
        var reply = Admin(new UserAdminRequest
        {
            Action = UserAdminActions.Create,
            User = new UserEditDto { Username = "x", DisplayName = "X", RoleIds = new[] { BuiltInRoles.Developer } },
            TemporaryPassword = "short",
        });

        Assert.False(reply.Ok);
        Assert.Contains(AccountTexts.UsernameRule, reply.Problems);
        Assert.Contains(PasswordPolicy.TooShortText(12), reply.Problems);
    }

    [Fact]
    public void A_stale_update_is_a_conflict_with_the_current_record()
    {
        var user = CreateUser("cara");
        Admin(new UserAdminRequest
        {
            Action = UserAdminActions.Update, UserId = user.Id,
            User = new UserEditDto { Username = "cara", DisplayName = "Cara One", RoleIds = user.RoleIds, RowVersion = user.RowVersion },
        });

        var stale = Admin(new UserAdminRequest
        {
            Action = UserAdminActions.Update, UserId = user.Id,
            User = new UserEditDto { Username = "cara", DisplayName = "Cara Two", RoleIds = user.RoleIds, RowVersion = user.RowVersion },
        });

        Assert.False(stale.Ok);
        Assert.True(stale.Conflict);
        Assert.Equal("Cara One", Assert.Single(stale.Users).DisplayName);
    }

    [Fact]
    public void A_role_change_takes_effect_on_the_next_request_and_tells_the_users_browsers()
    {
        var (userId, principal, _) = _h.SignedInUser("dora", BuiltInRoles.Analyst);
        var notices = new List<RpcMessage>();
        var user = Assert.Single(Admin(new UserAdminRequest { Action = UserAdminActions.Get, UserId = userId }).Users);

        using (BridgeConnection.Set("sock-dora"))
        {
            BridgeConnection.SetPrincipal(principal);
            BridgeConnection.SetNotifier(m => { lock (notices) notices.Add(m); return Task.CompletedTask; });
            Assert.False(_h.Team.Permissions.Get(userId)!.Permissions.Contains(TeamPermissions.UsersManage));

            var reply = _h.Send<UserAdminRequest, UserAdminResponse>(_h.OwnerSession, MessageTypes.UserAdminRequest, new UserAdminRequest
            {
                Action = UserAdminActions.Update, UserId = userId,
                User = new UserEditDto { Username = "dora", DisplayName = "Dora", RoleIds = new[] { BuiltInRoles.Administrator }, RowVersion = user.RowVersion },
            })!;

            Assert.True(reply.Ok, string.Join(" ", reply.Problems));
            Assert.True(_h.Team.Permissions.Get(userId)!.Permissions.Contains(TeamPermissions.UsersManage));
        }
        Assert.Contains(notices, m => m.MessageType == MessageTypes.AccountNotice);
    }

    // UI test 2026-12-29, AD-36: the status bar of the person kept the old name until a reload. An e-mail is shown nowhere there.
    [Theory]
    [InlineData("dora", "Dora", 0)]
    [InlineData("dora", "Dora New", 1)]
    [InlineData("dora.new", "Dora", 1)]
    public void A_new_name_tells_the_users_browsers(string username, string display, int told)
    {
        var (userId, principal, _) = _h.SignedInUser("dora", BuiltInRoles.Analyst);
        _h.Kit.Exec("UPDATE users SET display_name = 'Dora' WHERE id = $u", ("$u", userId));
        var notices = new List<RpcMessage>();

        using (BridgeConnection.Set("sock-dora"))
        {
            BridgeConnection.SetPrincipal(principal);
            BridgeConnection.SetNotifier(m => { lock (notices) notices.Add(m); return Task.CompletedTask; });
            var version = (int)_h.Team.Accounts.Get(userId)!.RowVersion;

            var reply = Admin(new UserAdminRequest
            {
                Action = UserAdminActions.Update, UserId = userId,
                User = new UserEditDto { Username = username, DisplayName = " " + display, Email = "dora@example.com", RoleIds = new[] { BuiltInRoles.Analyst }, RowVersion = version },
            });
            Assert.True(reply.Ok, string.Join(" ", reply.Problems));
        }

        Assert.Equal(told, notices.Count(m => m.MessageType == MessageTypes.AccountNotice));
        var account = _h.Send<AccountGetRequest, AccountGetResponse>(principal, MessageTypes.AccountGetRequest, new AccountGetRequest())!.Account!;
        Assert.Equal((username, display), (account.Username, account.DisplayName));
    }

    // UI test 2026-12-29, AD-2: the guard refuses everything from this moment, so the open pages have to be told.
    [Fact]
    public void Requiring_a_password_change_tells_the_users_browsers()
    {
        var (userId, principal, _) = _h.SignedInUser("dora", BuiltInRoles.Analyst);
        var notices = new List<RpcMessage>();

        using (BridgeConnection.Set("sock-dora"))
        {
            BridgeConnection.SetPrincipal(principal);
            BridgeConnection.SetNotifier(m => { lock (notices) notices.Add(m); return Task.CompletedTask; });

            Assert.True(Admin(new UserAdminRequest { Action = UserAdminActions.RequirePasswordChange, UserId = userId }).Ok);
        }

        var notice = Assert.Single(notices, m => m.MessageType == MessageTypes.AccountNotice);
        Assert.Equal(AccountNoticeKinds.PermissionsChanged, MessagePack.MessagePackSerializer.Deserialize<AccountNoticeMessage>(notice.Payload!).Kind);
        // What the page asks then is still answered, and says why.
        Assert.True(_h.Send<AccountGetRequest, AccountGetResponse>(principal, MessageTypes.AccountGetRequest, new AccountGetRequest())!.Account!.MustChangePassword);
    }

    // AD-2, second tab: tabs of one browser share the session, which the change keeps. The one that did not make the change went
    // on asking for a new password, and refused the current one it knew.
    [Fact]
    public void Changing_ones_own_password_tells_the_other_pages_of_the_session()
    {
        var (_, principal, _) = _h.SignedInUser("dora", BuiltInRoles.Analyst);
        var notices = new List<RpcMessage>();

        using (BridgeConnection.Set("sock-second-tab"))
        {
            BridgeConnection.SetPrincipal(principal);
            BridgeConnection.SetNotifier(m => { lock (notices) notices.Add(m); return Task.CompletedTask; });

            Assert.True(_h.Send<PasswordChangeRequest, PasswordChangeResponse>(principal, MessageTypes.PasswordChangeRequest,
                new PasswordChangeRequest { CurrentPassword = TeamEngineHarness.UserPassword, NewPassword = "another quiet harbor 91" })!.Ok);
        }

        Assert.Single(notices, m => m.MessageType == MessageTypes.AccountNotice);
    }

    [Fact]
    public void The_owner_cannot_disable_delete_or_demote_themselves()
    {
        // Live QA cycle 2 (C2): self-actions are refused before the last-administrator rule (AccountStoreTests keeps that one).
        var owner = Assert.Single(Admin(new UserAdminRequest { Action = UserAdminActions.Get, UserId = TeamStore.OwnerUserId }).Users);

        Assert.Equal(DelegationTexts.DisableSelf, Admin(new UserAdminRequest { Action = UserAdminActions.Disable, UserId = owner.Id }).Message);
        Assert.Equal(DelegationTexts.DeleteSelf, Admin(new UserAdminRequest { Action = UserAdminActions.Delete, UserId = owner.Id }).Message);
        var demote = Admin(new UserAdminRequest
        {
            Action = UserAdminActions.Update, UserId = owner.Id,
            User = new UserEditDto { Username = owner.Username, DisplayName = owner.DisplayName, RoleIds = new[] { BuiltInRoles.Developer }, RowVersion = owner.RowVersion },
        });
        Assert.Contains(DelegationTexts.OwnRoles, demote.Problems);
        Assert.Equal(new[] { BuiltInRoles.Administrator }, _h.Team.Accounts.Get(owner.Id)!.RoleIds);
    }

    [Fact]
    public void Disabling_ends_the_sessions_and_cancels_a_running_query_within_the_call()
    {
        var (userId, principal, _) = _h.SignedInUser("eli", BuiltInRoles.Developer);
        using var cts = Running(principal, "tab-eli");

        var reply = Admin(new UserAdminRequest { Action = UserAdminActions.Disable, UserId = userId });

        Assert.True(reply.Ok);
        Assert.Equal(UserStatuses.Disabled, Assert.Single(reply.Users).Status);
        Assert.False(_h.Team.Sessions.Check(principal.SessionId!, userId).IsValid);
        Assert.True(cts.IsCancellationRequested);

        Assert.True(Admin(new UserAdminRequest { Action = UserAdminActions.Enable, UserId = userId }).Ok);
        Assert.Equal(UserStatuses.Active, _h.Team.Accounts.Get(userId)!.Status);
    }

    [Fact]
    public void Sign_out_everywhere_ends_the_sessions_and_cancels_a_running_query()
    {
        var (userId, principal, _) = _h.SignedInUser("fay", BuiltInRoles.Developer);
        _h.Team.Sessions.Create(userId, null, null);
        using var cts = Running(principal, "tab-fay");

        var reply = Admin(new UserAdminRequest { Action = UserAdminActions.SignOutEverywhere, UserId = userId });

        Assert.True(reply.Ok);
        Assert.Equal(0, _h.Team.Sessions.CountOf(userId));
        Assert.True(cts.IsCancellationRequested);
    }

    // UI test 2026-12-29, CC-9: the page shows this sentence after "Signed out ... everywhere."
    [Theory]
    [InlineData(0, "No session was open.")]
    [InlineData(1, "1 session ended.")]
    [InlineData(2, "2 sessions ended.")]
    public void Sign_out_everywhere_counts_the_sessions_in_words(int sessions, string expected)
    {
        var user = CreateUser("counted");
        for (var i = 0; i < sessions; i++) _h.Team.Sessions.Create(user.Id, null, null);

        var reply = Admin(new UserAdminRequest { Action = UserAdminActions.SignOutEverywhere, UserId = user.Id });

        Assert.Equal(expected, reply.Message);
    }

    // UI test 2026-12-29, AD-12: a page that still showed the row said "Signed out ... everywhere. 0 session(s) ended.", and the
    // audit log recorded a success, on an account a colleague had deleted. Every other action on it was refused already.
    [Theory]
    [InlineData(UserAdminActions.SignOutEverywhere)]
    [InlineData(UserAdminActions.Enable)]
    [InlineData(UserAdminActions.Disable)]
    [InlineData(UserAdminActions.Unlock)]
    [InlineData(UserAdminActions.ResetPassword)]
    [InlineData(UserAdminActions.RequirePasswordChange)]
    public void An_action_on_a_deleted_account_is_refused_and_not_recorded(string action)
    {
        var user = CreateUser("gone");
        Assert.True(Admin(new UserAdminRequest { Action = UserAdminActions.Delete, UserId = user.Id, DeletePrivateQueries = true }).Ok);
        var recorded = _h.Audit.Entries.Count();

        var reply = Admin(new UserAdminRequest { Action = action, UserId = user.Id, TemporaryPassword = Temporary });

        Assert.False(reply.Ok);
        Assert.Equal(AccountTexts.Deleted, reply.Message);
        Assert.Equal(recorded, _h.Audit.Entries.Count());
    }

    [Fact]
    public void A_reset_requires_a_change_and_ends_the_sessions()
    {
        var (userId, principal, token) = _h.SignedInUser("gus", BuiltInRoles.Developer);

        var reply = Admin(new UserAdminRequest { Action = UserAdminActions.ResetPassword, UserId = userId, TemporaryPassword = "another temporary phrase" });

        Assert.True(reply.Ok);
        Assert.True(Assert.Single(reply.Users).MustChangePassword);
        Assert.False(_h.Team.Sessions.Check(principal.SessionId!, userId).IsValid);
        // UI test 2026-12-29, SI-13: not the reason of the person's own change, whose usual password works.
        Assert.Equal("password_reset", _h.Team.Sessions.WhyNotValid(token));
    }

    [Fact]
    public void Unlock_and_require_password_change()
    {
        var user = CreateUser("hale");
        _h.Kit.Exec("UPDATE users SET must_change_password = 0, failed_count = 5, locked_until_utc = $t WHERE id = $u",
            ("$t", TeamStore.Iso(_h.Kit.Now.AddMinutes(10))), ("$u", user.Id));
        Assert.NotNull(Assert.Single(Admin(new UserAdminRequest { Action = UserAdminActions.Get, UserId = user.Id }).Users).LockedUntilUtc);

        Assert.Null(Assert.Single(Admin(new UserAdminRequest { Action = UserAdminActions.Unlock, UserId = user.Id }).Users).LockedUntilUtc);
        Assert.True(Assert.Single(Admin(new UserAdminRequest { Action = UserAdminActions.RequirePasswordChange, UserId = user.Id }).Users).MustChangePassword);
    }

    [Fact]
    public void Delete_leaves_a_tombstone_and_ends_the_sessions()
    {
        var (userId, principal, _) = _h.SignedInUser("ines", BuiltInRoles.Developer);

        var reply = Admin(new UserAdminRequest { Action = UserAdminActions.Delete, UserId = userId, DeletePrivateQueries = true });

        Assert.True(reply.Ok);
        var tombstone = _h.Team.Accounts.Get(userId)!;
        Assert.Equal(UserStatuses.Deleted, tombstone.Status);
        Assert.Empty(tombstone.RoleIds);
        Assert.False(_h.Team.Sessions.Check(principal.SessionId!, userId).IsValid);
        Assert.DoesNotContain(Admin(new UserAdminRequest { Action = UserAdminActions.List }).Users, u => u.Id == userId);
    }

    private long Count(string sql, params (string Name, object? Value)[] args)
    {
        using var conn = _h.Kit.Store.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        foreach (var (name, value) in args) cmd.Parameters.AddWithValue(name, value ?? DBNull.Value);
        return Convert.ToInt64(cmd.ExecuteScalar());
    }

    /// <summary>
    /// Review R36 (data-model §1.3 "Delete"): the private library goes to another account that exists and is not deleted.
    /// Any other recipient refuses the deletion before the tombstone, so nothing has changed and the library is not left
    /// under a root nobody can open.
    /// </summary>
    [Theory]
    [InlineData("missing")]
    [InlineData("deleted")]
    [InlineData("itself")]
    [InlineData("itself in upper case")]   // ids compare exactly, so this is no account at all
    public void Delete_is_refused_whole_when_the_recipient_of_the_private_queries_is_not_another_live_account(string kind)
    {
        var (userId, principal, _) = _h.SignedInUser("ines", BuiltInRoles.Developer);
        var saved = _h.Send<LibraryActionRequest, LibraryActionResponse>(principal, MessageTypes.LibraryActionRequest,
            new() { Action = LibraryActions.SaveAs, Name = "Mine", SqlText = "SELECT 1;" })!;
        Assert.True(saved.Ok, saved.Message);
        var gone = CreateUser("karl");
        Assert.True(Admin(new UserAdminRequest { Action = UserAdminActions.Delete, UserId = gone.Id, DeletePrivateQueries = true }).Ok);
        var recipient = kind switch
        {
            "missing" => "no-such-account",
            "deleted" => gone.Id,
            "itself in upper case" => userId.ToUpperInvariant(),
            _ => userId,
        };

        var reply = Admin(new UserAdminRequest { Action = UserAdminActions.Delete, UserId = userId, TransferQueriesToUserId = recipient });

        Assert.False(reply.Ok);
        Assert.Equal(TeamUserDeletion.RecipientUnavailable, reply.Message);
        Assert.Equal(UserStatuses.Active, _h.Team.Accounts.Get(userId)!.Status);
        Assert.True(_h.Team.Sessions.Check(principal.SessionId!, userId).IsValid);
        // No root was made for a recipient that is not there, and the query is still in its owner's own root.
        Assert.Equal(0, Count("SELECT COUNT(*) FROM folders WHERE owner_user_id = $u AND $u <> $me", ("$u", recipient), ("$me", userId)));
        Assert.Equal(1, Count("SELECT COUNT(*) FROM queries q JOIN folders f ON f.id = q.folder_id " +
                              "WHERE q.id = $q AND f.owner_user_id = $me AND f.parent_id IS NULL", ("$q", saved.Query!.Id), ("$me", userId)));
    }

    [Fact]
    public void Delete_transfers_the_private_queries_to_a_disabled_account_and_ignores_a_recipient_when_they_are_deleted()
    {
        var (first, firstPrincipal, _) = _h.SignedInUser("ines", BuiltInRoles.Developer);
        var (second, secondPrincipal, _) = _h.SignedInUser("omar", BuiltInRoles.Developer);
        foreach (var principal in new[] { firstPrincipal, secondPrincipal })
            Assert.True(_h.Send<LibraryActionRequest, LibraryActionResponse>(principal, MessageTypes.LibraryActionRequest,
                new() { Action = LibraryActions.SaveAs, Name = "Mine", SqlText = "SELECT 1;" })!.Ok);
        var resting = CreateUser("rest");
        Assert.True(Admin(new UserAdminRequest { Action = UserAdminActions.Disable, UserId = resting.Id }).Ok);

        // A disabled account can be enabled again, so it may receive a library (the dialog offers it too).
        Assert.True(Admin(new UserAdminRequest { Action = UserAdminActions.Delete, UserId = first, TransferQueriesToUserId = resting.Id }).Ok);
        Assert.Equal(1, Count("SELECT COUNT(*) FROM folders WHERE owner_user_id = $u AND name = 'From ines'", ("$u", resting.Id)));

        // "Delete them" wins over a recipient sent with it: nothing is validated or moved.
        Assert.True(Admin(new UserAdminRequest
        {
            Action = UserAdminActions.Delete, UserId = second, DeletePrivateQueries = true, TransferQueriesToUserId = "no-such-account",
        }).Ok);
        Assert.Equal(0, Count("SELECT COUNT(*) FROM folders WHERE owner_user_id IN ($u, 'no-such-account')", ("$u", second)));
    }

    // --- RoleAdmin list and Directory -------------------------------------------------------------------

    [Fact]
    public void Role_list_is_open_to_users_manage_and_changes_wait_for_roles_manage()
    {
        var reply = _h.Send<RoleAdminRequest, RoleAdminResponse>(_h.OwnerSession, MessageTypes.RoleAdminRequest, new RoleAdminRequest())!;

        Assert.True(reply.Ok);
        Assert.Equal(new[] { "administrator", "developer", "analyst" }, reply.Roles.Select(r => r.Id));
        Assert.All(reply.Roles, r => Assert.True(r.IsBuiltIn));
    }

    [Fact]
    public void The_directory_lists_accounts_without_email_and_tombstones_only_for_activity_review()
    {
        var (_, sharer, _) = _h.SignedInUser("jade", BuiltInRoles.Developer);   // developers hold folders.share
        var gone = CreateUser("karl");
        Admin(new UserAdminRequest { Action = UserAdminActions.Delete, UserId = gone.Id });

        var plain = _h.Send<DirectoryRequest, DirectoryResponse>(sharer, MessageTypes.DirectoryRequest, new DirectoryRequest { IncludeDeleted = true })!;
        Assert.DoesNotContain(plain.Users, u => u.Id == gone.Id);
        Assert.All(plain.Users, u => Assert.False(u.IsDeleted));
        Assert.Contains(plain.Roles, r => r.Id == BuiltInRoles.Analyst && r.Name == "Analyst");

        var review = _h.Send<DirectoryRequest, DirectoryResponse>(_h.OwnerSession, MessageTypes.DirectoryRequest, new DirectoryRequest { IncludeDeleted = true })!;
        Assert.True(Assert.Single(review.Users, u => u.Id == gone.Id).IsDeleted);
    }

    [Fact]
    public void An_analyst_has_no_directory()
    {
        var (_, analyst, _) = _h.SignedInUser("lara", BuiltInRoles.Analyst);

        Assert.Throws<TeamEngineHarness.RefusedException>(() =>
            _h.Send<DirectoryRequest, DirectoryResponse>(analyst, MessageTypes.DirectoryRequest, new DirectoryRequest()));
    }

    /// <summary>An engine session of <paramref name="principal"/> with a query registered as running.</summary>
    private CancellationTokenSource Running(AkmlSql.Engine.Team.Sessions.TeamPrincipal principal, string tab)
    {
        using (BridgeConnection.Set("sock-" + tab))
        {
            BridgeConnection.SetPrincipal(principal);
            _h.Engine.Context.Sessions.UpdateSession(new ConnectionInfo { SessionId = tab, ConnectionString = ConnStr, DatabaseName = "Northwind" });
        }
        var cts = new CancellationTokenSource();
        _h.Engine.Context.SessionConnections!.GetOrCreate(tab, ConnStr).RegisterQuery("q", cts);
        return cts;
    }
}
