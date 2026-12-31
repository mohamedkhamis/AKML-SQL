using AkmlSql.Core.Ipc;
using AkmlSql.Core.Ipc.Messages;
using AkmlSql.Core.Team;
using AkmlSql.Engine.Team;
using AkmlSql.Engine.Team.Audit;
using AkmlSql.Engine.Tests.Pairing;
using Xunit;

namespace AkmlSql.Engine.Tests.Team.Handlers;

/// <summary>
/// Spec 048 (T044, data-model §1.2): <c>TeamPolicy</c> — <c>get</c> for any administrator permission, <c>set</c> for
/// <c>team.manage</c>, every field within its range, a stale row version a conflict, and a shorter timeout applied at once.
/// </summary>
[Collection(BridgeConnectionCollection.Name)]
public sealed class TeamPolicyHandlerTests : IDisposable
{
    private readonly TeamEngineHarness _h = new();

    public void Dispose() => _h.Dispose();

    private TeamPolicyResponse Policy(AkmlSql.Engine.Team.Sessions.TeamPrincipal? who, TeamPolicyRequest request) =>
        _h.Send<TeamPolicyRequest, TeamPolicyResponse>(who, MessageTypes.TeamPolicyRequest, request)!;

    [Fact]
    public void Get_gives_the_defaults()
    {
        var policy = Policy(_h.OwnerSession, new TeamPolicyRequest()).Policy!;

        Assert.Equal(12, policy.PasswordMinLength);
        Assert.Equal(5, policy.LockoutThreshold);
        Assert.Equal(15, policy.LockoutMinutes);
        Assert.Equal(120, policy.IdleMinutes);
        Assert.Equal(12, policy.MaxSessionHours);
        Assert.Equal(365, policy.AuditRetentionDays);
    }

    [Fact]
    public void A_set_in_range_is_stored_and_audited()
    {
        var current = Policy(_h.OwnerSession, new TeamPolicyRequest()).Policy!;
        current.PasswordMinLength = 14;
        current.IdleMinutes = 60;

        var reply = Policy(_h.OwnerSession, new TeamPolicyRequest { Action = "set", Policy = current });

        Assert.True(reply.Ok, string.Join(" ", reply.Problems));
        Assert.Equal(14, _h.Team.Policy.Get().PasswordMinLength);
        Assert.Equal(60, reply.Policy!.IdleMinutes);
        Assert.Single(_h.Audit.Of(AuditEvents.PolicyChanged));
    }

    [Theory]
    [InlineData(7, 5, 15, 120, 12, 365, "Minimum password length must be between 8 and 128.")]
    [InlineData(12, 2, 15, 120, 12, 365, "Failed sign-ins before lockout must be between 3 and 20.")]
    [InlineData(12, 5, 0, 120, 12, 365, "Lockout minutes must be between 1 and 1440.")]
    [InlineData(12, 5, 15, 4, 12, 365, "Idle minutes must be between 5 and 1440.")]
    [InlineData(12, 5, 15, 120, 169, 365, "Maximum session hours must be between 1 and 168.")]
    [InlineData(12, 5, 15, 120, 12, 29, "Audit retention days must be between 30 and 3650.")]
    public void A_value_out_of_range_is_refused(int min, int threshold, int lockMinutes, int idle, int hours, int retention, string problem)
    {
        var current = Policy(_h.OwnerSession, new TeamPolicyRequest()).Policy!;

        var reply = Policy(_h.OwnerSession, new TeamPolicyRequest
        {
            Action = "set",
            Policy = new TeamPolicyDto
            {
                PasswordMinLength = min, LockoutThreshold = threshold, LockoutMinutes = lockMinutes, IdleMinutes = idle,
                MaxSessionHours = hours, AuditRetentionDays = retention, RowVersion = current.RowVersion,
            },
        });

        Assert.False(reply.Ok);
        Assert.Equal(new[] { problem }, reply.Problems);
        Assert.Equal(12, _h.Team.Policy.Get().PasswordMinLength);
    }

    [Fact]
    public void A_stale_row_version_is_a_conflict()
    {
        var current = Policy(_h.OwnerSession, new TeamPolicyRequest()).Policy!;
        Policy(_h.OwnerSession, new TeamPolicyRequest { Action = "set", Policy = current });

        var stale = Policy(_h.OwnerSession, new TeamPolicyRequest { Action = "set", Policy = current });

        Assert.False(stale.Ok);
        Assert.True(stale.Conflict);
        Assert.NotEqual(current.RowVersion, stale.Policy!.RowVersion);
        Assert.Equal("Someone else changed the policy. Check the values, then save again.", Assert.Single(stale.Problems));
    }

    [Fact]
    public void Set_needs_team_manage_and_get_any_administrator_permission()
    {
        var reviewer = _h.Kit.AddRole("Reviewers", TeamPermissions.ActivityReview);
        var (_, principal, _) = _h.SignedInUser("rev", reviewer);
        var (_, analyst, _) = _h.SignedInUser("ana", BuiltInRoles.Analyst);

        Assert.True(Policy(principal, new TeamPolicyRequest()).Ok);
        var set = Policy(principal, new TeamPolicyRequest { Action = "set", Policy = _h.Team.Policy.Get() });
        Assert.False(set.Ok);
        Assert.Equal("You don't have permission to change the Team policy. Ask an administrator.", Assert.Single(set.Problems));
        Assert.Throws<TeamEngineHarness.RefusedException>(() => Policy(analyst, new TeamPolicyRequest()));
    }

    [Fact]
    public void A_shorter_idle_time_ends_idle_sessions_at_once()
    {
        var (userId, principal, _) = _h.SignedInUser("sid", BuiltInRoles.Developer);
        _h.Kit.Advance(TimeSpan.FromMinutes(30));
        // The owner's own request counts as the owner's activity; the other user has been idle for 30 minutes.
        var current = Policy(_h.OwnerSession, new TeamPolicyRequest()).Policy!;
        current.IdleMinutes = 10;

        Assert.True(Policy(_h.OwnerSession, new TeamPolicyRequest { Action = "set", Policy = current }).Ok);

        Assert.False(_h.Team.Sessions.Check(principal.SessionId!, userId).IsValid);
        Assert.True(_h.Team.Sessions.Check(_h.OwnerSession!.SessionId!, TeamStore.OwnerUserId).IsValid);
    }

    /// <summary>UI test 2026-12-29 (AD-16): the page says that this applies now, to everyone signed in longer, also the administrator.</summary>
    [Fact]
    public void A_shorter_maximum_session_time_ends_older_sessions_at_once()
    {
        var (userId, principal, _) = _h.SignedInUser("sid", BuiltInRoles.Developer);
        var current = Policy(_h.OwnerSession, new TeamPolicyRequest()).Policy!;
        _h.Kit.Advance(TimeSpan.FromMinutes(90));
        current.MaxSessionHours = 1;

        Assert.True(Policy(_h.OwnerSession, new TeamPolicyRequest { Action = "set", Policy = current }).Ok);

        Assert.False(_h.Team.Sessions.Check(principal.SessionId!, userId).IsValid);
        Assert.False(_h.Team.Sessions.Check(_h.OwnerSession!.SessionId!, TeamStore.OwnerUserId).IsValid);
    }
}
