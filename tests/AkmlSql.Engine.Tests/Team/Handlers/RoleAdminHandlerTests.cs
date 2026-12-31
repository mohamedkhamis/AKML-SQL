using AkmlSql.Core.Ipc;
using AkmlSql.Core.Ipc.Messages;
using AkmlSql.Core.Team;
using AkmlSql.Engine.Team.Accounts;
using AkmlSql.Engine.Team.Audit;
using AkmlSql.Engine.Tests.Pairing;
using Xunit;

namespace AkmlSql.Engine.Tests.Team.Handlers;

/// <summary>
/// Spec 048 (T100, T108, data-model §1.4, FR-020): <c>RoleAdmin</c> (251). An administrator with roles.manage creates, changes,
/// copies and deletes custom roles; the built-in roles are fixed but can be copied; a role still assigned cannot be deleted;
/// names are unique; a change from an older row version is a conflict; every change is audited as <c>role.*</c>.
/// </summary>
[Collection(BridgeConnectionCollection.Name)]
public sealed class RoleAdminHandlerTests : IDisposable
{
    private readonly TeamEngineHarness _h = new();

    public void Dispose() => _h.Dispose();

    private RoleAdminResponse Send(RoleAdminRequest request) =>
        _h.Send<RoleAdminRequest, RoleAdminResponse>(_h.OwnerSession, MessageTypes.RoleAdminRequest, request)!;

    private RoleDto Create(string name, params string[] permissions)
    {
        var reply = Send(new RoleAdminRequest { Action = RoleAdminActions.Create, Role = new RoleDto { Name = name, Permissions = permissions } });
        Assert.True(reply.Ok, reply.Message);
        return Assert.Single(reply.Roles);
    }

    [Fact]
    public void A_custom_role_is_created_changed_and_deleted_and_each_change_is_audited()
    {
        var role = Create("Reporting", TeamPermissions.RunRead, TeamPermissions.AiUse);
        Assert.False(role.IsBuiltIn);
        Assert.Equal(new[] { TeamPermissions.RunRead, TeamPermissions.AiUse }, role.Permissions);

        var updated = Send(new RoleAdminRequest
        {
            Action = RoleAdminActions.Update, RoleId = role.Id,
            Role = new RoleDto { Id = role.Id, Name = "Reporting plus", Permissions = new[] { TeamPermissions.RunRead, TeamPermissions.RunProcedures }, RowVersion = role.RowVersion },
        });
        Assert.True(updated.Ok, updated.Message);
        Assert.Equal("Reporting plus", updated.Roles.Single().Name);
        Assert.Equal(new[] { TeamPermissions.RunRead, TeamPermissions.RunProcedures }, updated.Roles.Single().Permissions);

        Assert.True(Send(new RoleAdminRequest { Action = RoleAdminActions.Delete, RoleId = role.Id }).Ok);
        Assert.DoesNotContain(Send(new RoleAdminRequest { Action = RoleAdminActions.List }).Roles, r => r.Id == role.Id);

        Assert.Single(_h.Audit.Of(AuditEvents.RoleCreated));
        var change = Assert.Single(_h.Audit.Of(AuditEvents.RoleUpdated));
        Assert.Contains("Reporting plus", change.Details);
        Assert.Contains("ai.use", change.Details);   // the before value
        Assert.Single(_h.Audit.Of(AuditEvents.RoleDeleted));
    }

    /// <summary>Code review of PR #262 (second round): a role sent with a nil permission list passed validation and then threw
    /// inside the transaction, and the caller got a generic engine error.</summary>
    [Fact]
    public void A_role_sent_without_a_permission_list_has_none()
    {
        var created = Send(new RoleAdminRequest { Action = RoleAdminActions.Create, Role = new RoleDto { Name = "Empty", Permissions = null! } });
        Assert.True(created.Ok, created.Message);
        var role = Assert.Single(created.Roles);
        Assert.Empty(role.Permissions);

        var updated = Send(new RoleAdminRequest
        {
            Action = RoleAdminActions.Update, RoleId = role.Id,
            Role = new RoleDto { Id = role.Id, Name = "Empty still", Permissions = null!, RowVersion = role.RowVersion },
        });
        Assert.True(updated.Ok, updated.Message);
        Assert.Empty(updated.Roles.Single().Permissions);
    }

    [Theory]
    [InlineData(RoleAdminActions.Update)]
    [InlineData(RoleAdminActions.Delete)]
    public void A_built_in_role_cannot_be_changed_or_deleted(string action)
    {
        var reply = Send(new RoleAdminRequest
        {
            Action = action, RoleId = BuiltInRoles.Analyst,
            Role = new RoleDto { Id = BuiltInRoles.Analyst, Name = "Analyst", Permissions = TeamPermissions.All.ToArray(), RowVersion = 1 },
        });

        Assert.False(reply.Ok);
        Assert.Equal(RoleTexts.BuiltIn, reply.Message);
        Assert.Equal("Built-in roles can't be changed or deleted. Copy one to make a custom role.", reply.Message);
        Assert.Equal(new[] { TeamPermissions.RunRead, TeamPermissions.AiUse },
            Send(new RoleAdminRequest { Action = RoleAdminActions.List }).Roles.Single(r => r.Id == BuiltInRoles.Analyst).Permissions);
        Assert.Single(_h.Audit.Of(action == RoleAdminActions.Update ? AuditEvents.RoleUpdated : AuditEvents.RoleDeleted), e => e.Outcome == AuditOutcomes.Refused);
    }

    [Fact]
    public void A_built_in_role_can_be_copied_into_a_custom_one()
    {
        var reply = Send(new RoleAdminRequest { Action = RoleAdminActions.Copy, CopyFromRoleId = BuiltInRoles.Developer });

        var copy = Assert.Single(reply.Roles);
        Assert.Equal("Copy of Developer", copy.Name);
        Assert.False(copy.IsBuiltIn);
        Assert.Equal(TeamPermissions.Work, copy.Permissions);
        Assert.Equal("Copy of Developer (2)", Send(new RoleAdminRequest { Action = RoleAdminActions.Copy, CopyFromRoleId = BuiltInRoles.Developer }).Roles.Single().Name);
        Assert.Equal("Night shift", Send(new RoleAdminRequest
        {
            Action = RoleAdminActions.Copy, CopyFromRoleId = BuiltInRoles.Analyst, Role = new RoleDto { Name = "Night shift" },
        }).Roles.Single().Name);
    }

    /// <summary>UI test 2026-12-29 (seen with AD-33): the end of a long name was cut off with its number, so the second copy got the
    /// name of the first and was refused as taken.</summary>
    [Fact]
    public void A_role_with_a_long_name_can_be_copied_more_than_once()
    {
        var role = Create(new string('n', 55) + "\U0001F600" + new string('n', 7), TeamPermissions.RunRead);

        var names = Enumerable.Range(0, 11).Select(_ =>
        {
            var reply = Send(new RoleAdminRequest { Action = RoleAdminActions.Copy, CopyFromRoleId = role.Id });
            Assert.True(reply.Ok, reply.Message);
            return Assert.Single(reply.Roles).Name;
        }).ToList();

        Assert.All(names, n => Assert.InRange(n.Length, 60, 64));
        Assert.Equal(names, names.Distinct());
        Assert.EndsWith(" (11)", names[^1]);
        Assert.All(names, n => Assert.False(char.IsHighSurrogate(n[^1]) || n.Contains("\uD83D ", StringComparison.Ordinal), n));   // no half of a character
    }

    [Fact]
    public void A_role_still_assigned_cannot_be_deleted()
    {
        var role = Create("Reporting", TeamPermissions.RunRead);
        _h.SignedInUser("ana", role.Id);
        _h.SignedInUser("ben", role.Id);

        var reply = Send(new RoleAdminRequest { Action = RoleAdminActions.Delete, RoleId = role.Id });

        Assert.False(reply.Ok);
        Assert.Equal("Remove it from 2 users first.", reply.Message);
        Assert.Equal("Remove it from 1 user first.", RoleTexts.InUse(1));
    }

    [Fact]
    public void Names_are_unique_whatever_their_case_and_have_a_length()
    {
        Create("Reporting", TeamPermissions.RunRead);

        Assert.Equal(RoleTexts.NameTaken, Send(new RoleAdminRequest { Action = RoleAdminActions.Create, Role = new RoleDto { Name = "reporting" } }).Message);
        Assert.Equal(RoleTexts.NameTaken, Send(new RoleAdminRequest { Action = RoleAdminActions.Create, Role = new RoleDto { Name = "developer" } }).Message);
        Assert.Equal(RoleTexts.NameRule, Send(new RoleAdminRequest { Action = RoleAdminActions.Create, Role = new RoleDto { Name = "  " } }).Message);
        Assert.Equal(RoleTexts.NameRule, Send(new RoleAdminRequest { Action = RoleAdminActions.Create, Role = new RoleDto { Name = new string('r', 65) } }).Message);
        Assert.Equal("Unknown permission: run.everything.", Send(new RoleAdminRequest
        {
            Action = RoleAdminActions.Create, Role = new RoleDto { Name = "Odd", Permissions = new[] { "run.everything" } },
        }).Message);
    }

    [Fact]
    public void A_change_from_an_older_version_is_a_conflict()
    {
        var role = Create("Reporting", TeamPermissions.RunRead);
        Assert.True(Send(new RoleAdminRequest
        {
            Action = RoleAdminActions.Update, RoleId = role.Id, Role = new RoleDto { Name = "Reporting", Permissions = new[] { TeamPermissions.AiUse }, RowVersion = role.RowVersion },
        }).Ok);

        var stale = Send(new RoleAdminRequest
        {
            Action = RoleAdminActions.Update, RoleId = role.Id, Role = new RoleDto { Name = "Mine", Permissions = Array.Empty<string>(), RowVersion = role.RowVersion },
        });

        Assert.False(stale.Ok);
        Assert.True(stale.Conflict);
        Assert.Equal(RoleTexts.Conflict, stale.Message);
    }

    [Fact]
    public void Changing_roles_needs_roles_manage_and_listing_does_not()
    {
        var (_, analyst, _) = _h.SignedInUser("una", BuiltInRoles.Analyst);

        Assert.Throws<TeamEngineHarness.RefusedException>(() =>
            _h.Send<RoleAdminRequest, RoleAdminResponse>(analyst, MessageTypes.RoleAdminRequest, new RoleAdminRequest { Action = RoleAdminActions.List }));
        var custom = _h.Team.Roles.Create("Directory readers", new[] { TeamPermissions.UsersManage }).Role!;
        var (_, lister, _) = _h.SignedInUser("lia", custom.Id);
        Assert.True(_h.Send<RoleAdminRequest, RoleAdminResponse>(lister, MessageTypes.RoleAdminRequest, new RoleAdminRequest { Action = RoleAdminActions.List })!.Ok);
        var refused = _h.Send<RoleAdminRequest, RoleAdminResponse>(lister, MessageTypes.RoleAdminRequest,
            new RoleAdminRequest { Action = RoleAdminActions.Create, Role = new RoleDto { Name = "Sneaky", Permissions = TeamPermissions.All.ToArray() } })!;
        Assert.False(refused.Ok);
        Assert.Equal("You don't have permission to manage roles. Ask an administrator.", refused.Message);
    }
}
