using AkmlSql.Core;
using AkmlSql.Core.Ipc;
using AkmlSql.Core.Ipc.Messages;
using AkmlSql.Core.Team;
using AkmlSql.Engine.Pairing;
using AkmlSql.Engine.Team.Statements;
using AkmlSql.Engine.Tests.Pairing;
using AkmlSql.Engine.Tests.Team.Handlers;
using MessagePack;
using Xunit;

namespace AkmlSql.Engine.Tests.Team;

/// <summary>
/// Spec 048 (T100, FR-021): a change to a role applies to the next request of everyone holding it — on a connection that was
/// already open — and their browsers are told (<c>permissionsChanged</c>). Nobody signs in again.
/// </summary>
[Collection(BridgeConnectionCollection.Name)]
public sealed class PermissionChangeTests : IDisposable
{
    private readonly TeamEngineHarness _h = new();

    public void Dispose() => _h.Dispose();

    [Fact]
    public void Editing_a_role_applies_to_the_holders_next_request_and_pushes_permissions_changed()
    {
        var role = _h.Team.Roles.Create("Reporting", new[] { TeamPermissions.RunRead }).Role!;
        var (userId, principal, _) = _h.SignedInUser("rita", role.Id);
        var (_, other, _) = _h.SignedInUser("otto", BuiltInRoles.Analyst);
        var guard = new StatementGuard(_h.Team, _ => null);
        var notices = new List<RpcMessage>();
        var otherNotices = new List<RpcMessage>();

        using (BridgeConnection.Set("sock-rita"))
        {
            BridgeConnection.SetPrincipal(principal);
            BridgeConnection.SetAuthenticated(true);
            BridgeConnection.SetNotifier(m => { lock (notices) notices.Add(m); return Task.CompletedTask; });
            using (BridgeConnection.Set("sock-otto"))
            {
                BridgeConnection.SetPrincipal(other);
                BridgeConnection.SetNotifier(m => { lock (otherNotices) otherNotices.Add(m); return Task.CompletedTask; });
            }
            BridgeConnection.SetPrincipal(principal);
            Assert.Single(guard.Check("s1", "EXEC dbo.MonthlyReport;", DatabaseKind.SqlServer)!);

            var reply = _h.Send<RoleAdminRequest, RoleAdminResponse>(_h.OwnerSession, MessageTypes.RoleAdminRequest, new RoleAdminRequest
            {
                Action = RoleAdminActions.Update, RoleId = role.Id,
                Role = new RoleDto { Name = "Reporting", Permissions = new[] { TeamPermissions.RunRead, TeamPermissions.RunProcedures }, RowVersion = (int)role.RowVersion },
            })!;
            Assert.True(reply.Ok, reply.Message);

            // The same open connection, the very next request: the procedure runs.
            Assert.Empty(guard.Check("s1", "EXEC dbo.MonthlyReport;", DatabaseKind.SqlServer)!);
        }

        var notice = Assert.Single(notices, m => m.MessageType == MessageTypes.AccountNotice);
        Assert.Equal(AccountNoticeKinds.PermissionsChanged, MessagePackSerializer.Deserialize<AccountNoticeMessage>(notice.Payload!).Kind);
        Assert.DoesNotContain(otherNotices, m => m.MessageType == MessageTypes.AccountNotice);   // not a holder of the role
        Assert.Contains(TeamPermissions.RunProcedures, _h.Team.Permissions.Get(userId)!.Permissions);
    }
}
