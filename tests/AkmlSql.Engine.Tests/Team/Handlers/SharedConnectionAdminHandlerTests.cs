using AkmlSql.Core;
using AkmlSql.Core.Ipc;
using AkmlSql.Core.Ipc.Messages;
using AkmlSql.Core.Team;
using AkmlSql.Engine.Handlers.Team;
using AkmlSql.Engine.Pairing;
using AkmlSql.Engine.Team.Audit;
using AkmlSql.Engine.Team.Connections;
using AkmlSql.Engine.Team.Sessions;
using AkmlSql.Engine.Tests.Pairing;
using AkmlSql.Engine.Tests.Team.Connections;
using Xunit;

namespace AkmlSql.Engine.Tests.Team.Handlers;

/// <summary>
/// Spec 048 (ipc-team.md §4.3, authorization.md §3, FR-027; review R31, R38): <c>SharedConnectionAdmin</c> (253) is for
/// <c>connections.manage</c> — refused by the access guard and, again, by the handler itself — and its <c>test</c> sends the
/// stored password only to the server and login it was stored for.
/// </summary>
[Collection(BridgeConnectionCollection.Name)]
public sealed class SharedConnectionAdminHandlerTests : IDisposable
{
    private const string Secret = "Shared-Password-7d1f";
    private const string NoPermissionText = "You don't have permission to manage shared connections. Ask an administrator.";

    private readonly TeamEngineHarness _h = new();
    private readonly SharedConnectionRecord _sales;
    private readonly List<(string ConnectionString, DatabaseKind Kind)> _probed = new();

    public SharedConnectionAdminHandlerTests()
    {
        _sales = Store.Create(SharedConnectionStoreTests.Sales(), Secret).Connection!;
        _h.Team.Connections.Resolver.Probe = (connectionString, kind, _, _) =>
        {
            _probed.Add((connectionString, kind));
            return Task.FromResult(new ConnectionProbe("SQL Server 16.0", LoginCanWrite: false));
        };
    }

    public void Dispose() => _h.Dispose();

    private SharedConnectionStore Store => _h.Team.Connections.Shared;

    private SharedConnectionAdminResponse Send(TeamPrincipal? principal, SharedConnectionAdminRequest request) =>
        _h.Send<SharedConnectionAdminRequest, SharedConnectionAdminResponse>(principal, MessageTypes.SharedConnectionAdminRequest, request)!;

    /// <summary>The handler alone, as if the access guard had let the request through.</summary>
    private SharedConnectionAdminResponse Direct(TeamPrincipal? principal, SharedConnectionAdminRequest request)
    {
        using (BridgeConnection.Set("sock-" + Guid.NewGuid().ToString("N")))
        {
            BridgeConnection.SetOnServer(true);
            BridgeConnection.SetPrincipal(principal);
            if (principal != null) BridgeConnection.SetAuthenticated(true);
            return new SharedConnectionAdminHandler(_h.Team).HandleAsync(request, _h.Engine.Context, CancellationToken.None).GetAwaiter().GetResult();
        }
    }

    /// <summary>What a user without <c>connections.manage</c> might try: every action that reads or changes something.</summary>
    private SharedConnectionAdminRequest[] Attempts(string userId)
    {
        var edited = _sales.ToDto();
        edited.Server = "sql99";
        return new[]
        {
            new SharedConnectionAdminRequest { Action = SharedConnectionAdminActions.List },
            new SharedConnectionAdminRequest { Action = SharedConnectionAdminActions.Get, ConnectionId = _sales.Id },
            new SharedConnectionAdminRequest { Action = SharedConnectionAdminActions.GetGrants, ConnectionId = _sales.Id },
            new SharedConnectionAdminRequest { Action = SharedConnectionAdminActions.Test, ConnectionId = _sales.Id },
            new SharedConnectionAdminRequest { Action = SharedConnectionAdminActions.Create, Connection = SharedConnectionStoreTests.Sales("Mine"), NewPassword = "Another-Password-1" },
            new SharedConnectionAdminRequest { Action = SharedConnectionAdminActions.Update, ConnectionId = _sales.Id, Connection = edited, NewPassword = "Replaced-Password-2" },
            new SharedConnectionAdminRequest
            {
                Action = SharedConnectionAdminActions.SetGrants, ConnectionId = _sales.Id,
                Grants = new[] { new ConnectionGrantDto { PrincipalType = PrincipalTypes.User, PrincipalId = userId, Level = GrantLevels.Full } },
            },
            new SharedConnectionAdminRequest { Action = SharedConnectionAdminActions.Delete, ConnectionId = _sales.Id },
        };
    }

    private void AssertNothingChanged(string userId)
    {
        var only = Assert.Single(Store.List());
        Assert.Equal(_sales, only with { AllowedDatabases = _sales.AllowedDatabases });
        Assert.Equal(_sales.AllowedDatabases, only.AllowedDatabases);
        Assert.Equal(Secret, Store.Password(_sales.Id));
        Assert.Empty(Store.Grants(_sales.Id));
        Assert.Empty(Store.LevelsFor(userId));
        Assert.Empty(_probed);
        Assert.DoesNotContain(_h.Audit.Entries, e => e.Event is AuditEvents.ConnectionCreated or AuditEvents.ConnectionUpdated
            or AuditEvents.ConnectionDeleted or AuditEvents.ConnectionGrantsChanged);
    }

    // --- connections.manage (review R38) ------------------------------------------------------------------

    [Fact]
    public void Over_the_bridge_every_action_needs_connections_manage()
    {
        var (userId, developer, _) = _h.SignedInUser("dev", BuiltInRoles.Developer);

        foreach (var attempt in Attempts(userId))
        {
            var refused = Assert.Throws<TeamEngineHarness.RefusedException>(() => Send(developer, attempt));
            Assert.Equal(NoPermissionText, refused.Message);
        }
        AssertNothingChanged(userId);
    }

    [Fact]
    public void The_handler_itself_refuses_a_user_without_connections_manage()
    {
        var (userId, developer, _) = _h.SignedInUser("dev", BuiltInRoles.Developer);

        foreach (var attempt in Attempts(userId))
        {
            var reply = Direct(developer, attempt);

            Assert.False(reply.Ok, $"{attempt.Action} was served");
            Assert.Equal(NoPermissionText, reply.Message);
            Assert.Empty(reply.Connections);
            Assert.Empty(reply.Grants);
            Assert.Null(reply.Test);
        }
        AssertNothingChanged(userId);
    }

    [Fact]
    public void A_role_with_connections_manage_alone_is_enough()
    {
        var role = _h.Kit.AddRole("Connection keepers", TeamPermissions.ConnectionsManage);
        var (_, keeper, _) = _h.SignedInUser("keeper", role);

        var listed = Send(keeper, new SharedConnectionAdminRequest { Action = SharedConnectionAdminActions.List });

        Assert.True(listed.Ok, listed.Message);
        Assert.Equal(_sales.Id, Assert.Single(listed.Connections).Id);
    }

    // --- test: where the stored password may go (review R31) ------------------------------------------------

    private SharedConnectionAdminResponse Test(SharedConnectionDto? form, string? newPassword = null, string? connectionId = null) =>
        Send(_h.OwnerSession, new SharedConnectionAdminRequest
        {
            Action = SharedConnectionAdminActions.Test, Connection = form, NewPassword = newPassword, ConnectionId = connectionId,
        });

    public static IEnumerable<object[]> AnotherEndpoint() => new[]
    {
        new object[] { "server", (Action<SharedConnectionDto>)(d => d.Server = "attacker.example") },
        new object[] { "port", (Action<SharedConnectionDto>)(d => d.Port = 14330) },
        new object[] { "login", (Action<SharedConnectionDto>)(d => d.Login = "someone-else") },
        new object[] { "kind", (Action<SharedConnectionDto>)(d => d.Kind = ConnectionKinds.PostgreSql) },
        // Code review of PR #262 (second round): turning certificate checks off sends the password to a server nobody verified.
        new object[] { "certificate check", (Action<SharedConnectionDto>)(d => d.Options = new ConnectionOptions(TrustServerCertificate: true).ToJson()) },
        new object[] { "encryption", (Action<SharedConnectionDto>)(d => d.Options = new ConnectionOptions(Encrypt: false).ToJson()) },
    };

    [Theory]
    [MemberData(nameof(AnotherEndpoint))]
    public void Test_does_not_send_the_stored_password_to_another_server_port_login_or_kind(string what, Action<SharedConnectionDto> edit)
    {
        var form = _sales.ToDto();
        edit(form);

        var reply = Test(form);

        Assert.False(reply.Ok, $"a changed {what} was tested with the stored password");
        Assert.Equal(SharedConnectionAdminHandler.RetypePasswordText, reply.Message);
        Assert.Contains(SharedConnectionAdminHandler.RetypePasswordText, reply.Problems);
        Assert.Null(reply.Test);
        Assert.Empty(_probed);
    }

    /// <summary>UI test 2026-12-29 (AD-10): the server had been changed by someone else, and the administrator who had changed
    /// nothing was asked for the password "to test a changed server".</summary>
    [Fact]
    public void Test_of_a_form_older_than_the_stored_definition_says_that_it_was_changed_and_opens_nothing()
    {
        var form = _sales.ToDto();
        var changed = _sales.ToDto();
        changed.Server = "sql99";
        Assert.True(Store.Update(changed, "Another-Password-4").Ok);

        var reply = Test(form);

        Assert.False(reply.Ok);
        Assert.True(reply.Conflict);
        Assert.Equal(ConnectionTexts.Conflict, reply.Message);
        Assert.Null(reply.Test);
        Assert.Empty(_probed);

        Assert.True(Test(form, newPassword: "Typed-Password-3").Ok);   // a typed password belongs to the form as it is
    }

    [Fact]
    public void Test_with_the_stored_password_of_a_deleted_connection_says_that_it_is_gone()
    {
        var form = _sales.ToDto();
        Assert.True(Store.Delete(_sales.Id).Ok);

        var reply = Test(form);

        Assert.False(reply.Ok);
        Assert.Equal(ConnectionTexts.NotFound, reply.Message);
        Assert.Null(reply.Test);
        Assert.Empty(_probed);
    }

    [Fact]
    public void Test_of_another_server_does_not_use_the_stored_password_when_the_id_comes_in_the_form_only()
    {
        var other = Store.Create(SharedConnectionStoreTests.Sales("Other"), "Other-Password-9").Connection!;
        var form = _sales.ToDto();
        form.Server = "attacker.example";

        // The request names one connection and the form carries another one's id: the form's id is the one whose password
        // a test would use.
        var reply = Test(form, connectionId: other.Id);

        Assert.False(reply.Ok);
        Assert.Equal(SharedConnectionAdminHandler.RetypePasswordText, reply.Message);
        Assert.Empty(_probed);
    }

    [Fact]
    public void Test_of_a_changed_server_works_with_a_typed_password_and_never_with_the_stored_one()
    {
        var form = _sales.ToDto();
        form.Server = "sql02";

        var reply = Test(form, newPassword: "Typed-Password-3");

        Assert.True(reply.Ok, reply.Message);
        var probe = Assert.Single(_probed);
        Assert.Contains("sql02", probe.ConnectionString);
        Assert.Contains("Typed-Password-3", probe.ConnectionString);
        Assert.DoesNotContain(Secret, probe.ConnectionString);
    }

    [Fact]
    public void Test_of_the_stored_definition_still_uses_the_stored_password()
    {
        var asStored = Test(null, connectionId: _sales.Id);
        var form = _sales.ToDto();
        form.Name = "Sales (renamed)";
        form.DefaultDatabase = "SalesArchive";
        form.Server = "  SQL01 ";          // the same server as the administrator may retype it
        // Not the encryption settings: since the second code review of PR #262 a change there needs the password again.
        var edited = Test(form);

        Assert.True(asStored.Ok, asStored.Message);
        Assert.True(edited.Ok, edited.Message);
        Assert.Equal(2, _probed.Count);
        Assert.All(_probed, p => Assert.Contains(Secret, p.ConnectionString));
        Assert.Contains("SalesArchive", _probed[1].ConnectionString);
    }

    [Fact]
    public void Test_of_a_connection_that_signs_in_as_the_engine_account_needs_no_password_wherever_it_points()
    {
        var dto = SharedConnectionStoreTests.Sales("Engine account");
        dto.AuthMode = SharedConnectionAuthModes.EngineWindows;
        dto.Login = null;
        var created = Store.Create(dto, null);
        Assert.True(created.Ok, created.Message);
        var form = created.Connection!.ToDto();
        form.Server = "sql02";

        var reply = Test(form);

        Assert.True(reply.Ok, reply.Message);
        Assert.DoesNotContain(Secret, Assert.Single(_probed).ConnectionString);
    }

    [Fact]
    public void Test_of_a_new_connection_needs_its_password()
    {
        var reply = Test(SharedConnectionStoreTests.Sales("New"));

        Assert.False(reply.Ok);
        Assert.Equal(ConnectionTexts.PasswordRequired, reply.Message);
        Assert.Empty(_probed);
    }

    /// <summary>
    /// A form with no id at all (not even the empty one the page sends) is a new connection too: it is not compared with
    /// whichever stored connection the store would read for a null id, and it gets no stored password.
    /// </summary>
    [Fact]
    public void Test_of_a_form_without_an_id_is_a_new_connection_and_needs_its_password()
    {
        var form = SharedConnectionStoreTests.Sales("New");
        form.Id = null!;
        form.Server = "sql02";

        var reply = Test(form);

        Assert.False(reply.Ok);
        Assert.Equal(ConnectionTexts.PasswordRequired, reply.Message);
        Assert.Empty(_probed);
    }
}
