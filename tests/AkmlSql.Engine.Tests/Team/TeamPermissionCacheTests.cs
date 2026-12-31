using AkmlSql.Core.Team;
using AkmlSql.Engine.Team.Access;
using Xunit;

namespace AkmlSql.Engine.Tests.Team;

/// <summary>
/// Spec 048 (T030): the access guard's two store-backed sources. Effective permissions are the union over a user's roles
/// and stay cached until invalidated; a sign-in session is valid while it has not ended, neither expiry has passed and its
/// user is active and not locked (data-model §1.5).
/// </summary>
public sealed class TeamPermissionCacheTests : IDisposable
{
    private readonly TeamTestKit _kit = new();
    private readonly StoreSessionCheck _storeCheck;

    public TeamPermissionCacheTests() => _storeCheck = new StoreSessionCheck(_kit.Store);

    public void Dispose() => _kit.Dispose();

    [Fact]
    public void Effective_permissions_are_the_union_over_the_users_roles()
    {
        var custom = _kit.AddRole("Reviewers", TeamPermissions.ActivityReview, "not.a.permission");
        var user = _kit.AddUser("dana", BuiltInRoles.Analyst, custom);

        var access = _kit.Services.Permissions.Get(user);

        Assert.NotNull(access);
        var expected = BuiltInRoles.PermissionsOf(BuiltInRoles.Analyst).Append(TeamPermissions.ActivityReview).Distinct().OrderBy(p => p);
        Assert.Equal(expected, access!.Permissions.OrderBy(p => p));
        Assert.False(access.MustChangePassword);
    }

    /// <summary>Code review of PR #262: an administrator removed Bob's role while a request was loading his permissions; the
    /// invalidation ran between the load's check and its add, removed nothing, and the old permissions stayed cached.</summary>
    [Fact]
    public void An_invalidation_between_a_loads_check_and_its_add_is_not_lost()
    {
        var bob = _kit.AddUser("bob", BuiltInRoles.Developer);
        var cache = _kit.Services.Permissions;
        cache.BeforeAddForTests = user =>
        {
            cache.BeforeAddForTests = null;
            _kit.Exec("DELETE FROM user_roles WHERE user_id = $u", ("$u", user));
            cache.Invalidate(user);
        };

        Assert.Contains(TeamPermissions.RunData, cache.Get(bob)!.Permissions);   // this request read the old roles

        Assert.Empty(cache.Get(bob)!.Permissions);                                  // the next one sees the change
    }

    [Fact]
    public void The_seeded_owner_is_an_administrator()
    {
        var access = _kit.Services.Permissions.Get("owner");

        Assert.Equal(TeamPermissions.All.OrderBy(p => p), access!.Permissions.OrderBy(p => p));
    }

    [Fact]
    public void A_change_is_seen_only_after_invalidation()
    {
        var user = _kit.AddUser("erin", BuiltInRoles.Analyst);
        var cache = _kit.Services.Permissions;
        Assert.DoesNotContain(TeamPermissions.UsersManage, cache.Get(user)!.Permissions);

        _kit.Exec("INSERT INTO user_roles (user_id, role_id) VALUES ($u, 'administrator')", ("$u", user));
        Assert.DoesNotContain(TeamPermissions.UsersManage, cache.Get(user)!.Permissions);

        cache.Invalidate(user);
        Assert.Contains(TeamPermissions.UsersManage, cache.Get(user)!.Permissions);

        _kit.Exec("UPDATE users SET must_change_password = 1 WHERE id = $u", ("$u", user));
        cache.InvalidateAll();
        Assert.True(cache.Get(user)!.MustChangePassword);
    }

    [Theory]
    [InlineData("disabled")]
    [InlineData("deleted")]
    public void A_user_who_is_not_active_has_no_access(string status)
    {
        var user = _kit.AddUser("fay", BuiltInRoles.Developer);
        _kit.Exec("UPDATE users SET status = $s WHERE id = $u", ("$s", status), ("$u", user));

        Assert.Null(_kit.Services.Permissions.Get(user));
        Assert.Null(_kit.Services.Permissions.Get("no-such-user"));
    }

    [Fact]
    public void A_new_session_is_valid()
    {
        var user = _kit.AddUser("gil", BuiltInRoles.Developer);
        var session = _kit.AddSession(user);

        Assert.True(_storeCheck.Check(session, user).IsValid);
    }

    [Fact]
    public void A_session_of_another_user_or_unknown_is_not_valid()
    {
        var user = _kit.AddUser("hal", BuiltInRoles.Developer);
        var session = _kit.AddSession(user);

        Assert.False(_storeCheck.Check(session, "owner").IsValid);
        Assert.False(_storeCheck.Check("no-such-session", user).IsValid);
    }

    [Fact]
    public void An_ended_session_reports_its_reason()
    {
        var user = _kit.AddUser("ida", BuiltInRoles.Developer);
        var session = _kit.AddSession(user);
        _kit.EndSession(session, "ended_by_admin");

        Assert.Equal(SignInSessionCheck.Ended("ended_by_admin"), _storeCheck.Check(session, user));
    }

    [Fact]
    public void Idle_and_absolute_expiry_end_a_session()
    {
        var user = _kit.AddUser("jan", BuiltInRoles.Developer);
        var idle = _kit.AddSession(user, idle: TimeSpan.FromMinutes(10));
        var absolute = _kit.AddSession(user, absolute: TimeSpan.FromMinutes(5));

        _kit.Advance(TimeSpan.FromMinutes(6));
        Assert.True(_storeCheck.Check(idle, user).IsValid);
        Assert.Equal("max_age", _storeCheck.Check(absolute, user).EndReason);

        _kit.Advance(TimeSpan.FromMinutes(5));
        Assert.Equal("idle", _storeCheck.Check(idle, user).EndReason);
    }

    [Fact]
    public void A_disabled_user_has_no_valid_session_and_a_lockout_ends_none()
    {
        var user = _kit.AddUser("kim", BuiltInRoles.Developer);
        var session = _kit.AddSession(user);

        // A lockout refuses new sign-ins only: someone guessing the password must not sign the real user out (research R7).
        _kit.Exec("UPDATE users SET locked_until_utc = $t WHERE id = $u",
            ("$t", AkmlSql.Engine.Team.TeamStore.Iso(_kit.Now.AddMinutes(15))), ("$u", user));
        Assert.True(_storeCheck.Check(session, user).IsValid);

        _kit.Exec("UPDATE users SET status = 'disabled' WHERE id = $u", ("$u", user));
        Assert.Equal("disabled", _storeCheck.Check(session, user).EndReason);
    }
}
