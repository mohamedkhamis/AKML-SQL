using AkmlSql.Core.Ipc;
using AkmlSql.Core.Ipc.Messages;
using AkmlSql.Core.Team;
using AkmlSql.Engine.Pairing;
using AkmlSql.Engine.Server;
using AkmlSql.Engine.Team;
using AkmlSql.Engine.Team.Accounts;
using AkmlSql.Engine.Team.Audit;
using AkmlSql.Engine.Team.Connections;
using AkmlSql.Engine.Team.Sessions;
using AkmlSql.Engine.Tests.Pairing;
using AkmlSql.Engine.Tests.Team.Handlers;
using MessagePack;
using Xunit;

namespace AkmlSql.Engine.Tests.Team.Connections;

/// <summary>
/// Spec 048 (T117, FR-030, authorization.md §7, SC-006): removing a grant, deleting a connection or taking away the role that
/// held the grant disconnects the engine sessions of the users who lost it — within the call — and tells them why
/// (<c>connectionRevoked</c> with their session ids); everyone else's sessions are untouched. The changes are audited without
/// the password.
/// </summary>
[Collection(BridgeConnectionCollection.Name)]
public sealed class GrantRevokeTests : IDisposable
{
    private const string Secret = "Shared-Password-7d1f";

    private readonly TeamEngineHarness _h = new();
    private readonly string _sales;
    private readonly (string Id, TeamPrincipal Principal) _ana;
    private readonly (string Id, TeamPrincipal Principal) _rita;
    private readonly List<RpcMessage> _anaNotices = new();
    private readonly List<RpcMessage> _ritaNotices = new();

    public GrantRevokeTests()
    {
        var dto = SharedConnectionStoreTests.Sales();
        dto.Server = "nowhere.invalid";
        _sales = Connections.Shared.Create(dto, Secret).Connection!.Id;
        var ana = _h.SignedInUser("ana", BuiltInRoles.Analyst);
        var rita = _h.SignedInUser("rita", BuiltInRoles.Analyst);
        _ana = (ana.UserId, ana.Principal);
        _rita = (rita.UserId, rita.Principal);
        SetGrants(Grant(PrincipalTypes.Role, BuiltInRoles.Analyst, GrantLevels.Read), Grant(PrincipalTypes.User, _rita.Id, GrantLevels.Read));
        Connect(_ana.Principal, "ana-tab");
        Connect(_rita.Principal, "rita-tab");
    }

    public void Dispose() => _h.Dispose();

    private TeamConnections Connections => _h.Team.Connections;

    private static ConnectionGrantDto Grant(string type, string id, string level) => new() { PrincipalType = type, PrincipalId = id, Level = level };

    private SessionState Session(string id) => _h.Engine.Context.Sessions.AllSessionsForEngine().Single(s => s.SessionId == id);

    private void Connect(TeamPrincipal principal, string sessionId)
    {
        _h.SendRaw(principal, MessageTypes.ConnectionChanged, new ConnectionInfo { SessionId = sessionId, SharedConnectionId = _sales });
        Assert.True(Session(sessionId).IsConnected);
    }

    private SharedConnectionAdminResponse SetGrants(params ConnectionGrantDto[] grants) =>
        _h.Send<SharedConnectionAdminRequest, SharedConnectionAdminResponse>(_h.OwnerSession, MessageTypes.SharedConnectionAdminRequest,
            new SharedConnectionAdminRequest { Action = SharedConnectionAdminActions.SetGrants, ConnectionId = _sales, Grants = grants })!;

    /// <summary>Runs <paramref name="act"/> while ana's and rita's browsers are open, capturing what each is sent.</summary>
    private void WhileOpen(Action act)
    {
        using (BridgeConnection.Set("sock-ana"))
        {
            BridgeConnection.SetPrincipal(_ana.Principal);
            BridgeConnection.SetNotifier(m => { lock (_anaNotices) _anaNotices.Add(m); return Task.CompletedTask; });
            using (BridgeConnection.Set("sock-rita"))
            {
                BridgeConnection.SetPrincipal(_rita.Principal);
                BridgeConnection.SetNotifier(m => { lock (_ritaNotices) _ritaNotices.Add(m); return Task.CompletedTask; });
                act();
            }
        }
    }

    private static IEnumerable<AccountNoticeMessage> Notices(List<RpcMessage> messages, string kind) =>
        messages.Where(m => m.MessageType == MessageTypes.AccountNotice)
            .Select(m => MessagePackSerializer.Deserialize<AccountNoticeMessage>(m.Payload!))
            .Where(n => n.Kind == kind);

    [Fact]
    public void Removing_a_grant_disconnects_its_users_and_tells_them_why_within_the_call()
    {
        SharedConnectionAdminResponse reply = null!;
        WhileOpen(() =>
        {
            reply = SetGrants(Grant(PrincipalTypes.User, _rita.Id, GrantLevels.Read));   // the Analyst role's grant goes

            // Within the call: no wait, no poll.
            Assert.False(Session("ana-tab").IsConnected);
        });

        Assert.True(reply.Ok, reply.Message);
        Assert.Equal(string.Empty, Session("ana-tab").ConnectionString);
        var revoked = Assert.Single(Notices(_anaNotices, AccountNoticeKinds.ConnectionRevoked));
        Assert.Equal("Your access to Sales (prod) was removed.", revoked.Text);
        Assert.Equal(new[] { "ana-tab" }, revoked.SessionIds);

        Assert.True(Session("rita-tab").IsConnected);                       // her own grant stays
        Assert.Empty(Notices(_ritaNotices, AccountNoticeKinds.ConnectionRevoked));
    }

    /// <summary>UI test 2026-12-29, AD-17: what runs is stopped with the same reason its user is told.</summary>
    [Fact]
    public void A_running_query_is_stopped_with_the_reason()
    {
        var connection = _h.Engine.Context.SessionConnections!.GetOrCreate("ana-tab", "Server=nowhere.invalid");
        using var running = new CancellationTokenSource();
        connection.RegisterQuery("q", running);

        WhileOpen(() => SetGrants(Grant(PrincipalTypes.User, _rita.Id, GrantLevels.Read)));

        Assert.True(running.IsCancellationRequested);
        Assert.Equal("Your access to Sales (prod) was removed.", connection.StoppedReasonOf("q"));
    }

    [Fact]
    public void Editing_the_allowed_databases_disconnects_only_sessions_using_a_removed_database()
    {
        Session("ana-tab").DatabaseName = "SalesArchive";
        var edit = Connections.Shared.Get(_sales)!.ToDto();
        edit.AllowedDatabases = new[] { "Sales" };
        WhileOpen(() =>
        {
            var reply = _h.Send<SharedConnectionAdminRequest, SharedConnectionAdminResponse>(_h.OwnerSession, MessageTypes.SharedConnectionAdminRequest,
                new SharedConnectionAdminRequest { Action = SharedConnectionAdminActions.Update, Connection = edit })!;
            Assert.True(reply.Ok, reply.Message);
        });
        Assert.False(Session("ana-tab").IsConnected);
        Assert.True(Session("rita-tab").IsConnected);
        Assert.Contains("SalesArchive", Assert.Single(Notices(_anaNotices, AccountNoticeKinds.ConnectionRevoked)).Text);
        Assert.Empty(Notices(_ritaNotices, AccountNoticeKinds.ConnectionRevoked));
    }

    /// <summary>Code review of PR #262 (second round): sessions kept the string of the definition they were opened with, so after
    /// an administrator moved the connection to another login (a compromised credential) every open tab still ran as the old
    /// one. A change of where or as whom it signs in disconnects them; a rename does not.</summary>
    [Fact]
    public void Changing_the_login_disconnects_the_sessions_opened_with_the_old_one()
    {
        var renamed = Connections.Shared.Get(_sales)!.ToDto();
        renamed.Name = "Sales (production)";
        WhileOpen(() => Assert.True(Update(renamed, null).Ok));
        Assert.True(Session("ana-tab").IsConnected);
        Assert.True(Session("rita-tab").IsConnected);

        var moved = Connections.Shared.Get(_sales)!.ToDto();
        moved.Login = "app_reader";
        WhileOpen(() => Assert.True(Update(moved, "Reader-Password-2b9c").Ok));

        Assert.False(Session("ana-tab").IsConnected);
        Assert.False(Session("rita-tab").IsConnected);
        Assert.Equal("An administrator changed Sales (production). Connect again to use it.",
            Assert.Single(Notices(_anaNotices, AccountNoticeKinds.ConnectionRevoked)).Text);
    }

    /// <summary>Code review of PR #262 (second round): a disconnect kept the session's shared connection, so every later recheck
    /// closed it again and told its user again.</summary>
    [Fact]
    public void A_revoked_session_is_not_revoked_again_by_a_later_change()
    {
        WhileOpen(() => SetGrants(Grant(PrincipalTypes.User, _rita.Id, GrantLevels.Read)));
        WhileOpen(() => SetGrants(Grant(PrincipalTypes.User, _rita.Id, GrantLevels.Full)));

        Assert.Single(Notices(_anaNotices, AccountNoticeKinds.ConnectionRevoked));
        Assert.Null(Session("ana-tab").SharedConnectionId);
        Assert.Null(Session("ana-tab").GrantLevel);
    }

    private SharedConnectionAdminResponse Update(SharedConnectionDto connection, string? password) =>
        _h.Send<SharedConnectionAdminRequest, SharedConnectionAdminResponse>(_h.OwnerSession, MessageTypes.SharedConnectionAdminRequest,
            new SharedConnectionAdminRequest { Action = SharedConnectionAdminActions.Update, Connection = connection, NewPassword = password })!;

    /// <summary>Code review of PR #262: a revoked session kept its schema cache, so SchemaPhaseA/B and completion still served
    /// the connection's table and column names.</summary>
    [Fact]
    public void A_revoked_session_keeps_no_schema()
    {
        var schema = _h.Engine.Context.SchemaCache;
        schema.GetOrCreateCache("ana-tab", "Sales");
        schema.GetOrCreateCache("rita-tab", "Sales");

        WhileOpen(() => SetGrants(Grant(PrincipalTypes.User, _rita.Id, GrantLevels.Read)));

        Assert.Null(schema.GetCache("ana-tab", "Sales"));
        Assert.NotNull(schema.GetCache("rita-tab", "Sales"));
    }

    /// <summary>Code review of PR #262: a session with no database yet is in none the list excludes (as the statement check
    /// reads it); a change to the list disconnected it as "not allowed".</summary>
    [Fact]
    public void A_session_with_no_database_yet_is_kept_when_the_list_changes()
    {
        Session("ana-tab").DatabaseName = string.Empty;
        var edit = Connections.Shared.Get(_sales)!.ToDto();
        edit.AllowedDatabases = new[] { "Sales" };

        WhileOpen(() => Assert.True(_h.Send<SharedConnectionAdminRequest, SharedConnectionAdminResponse>(_h.OwnerSession,
            MessageTypes.SharedConnectionAdminRequest, new SharedConnectionAdminRequest { Action = SharedConnectionAdminActions.Update, Connection = edit })!.Ok));

        Assert.True(Session("ana-tab").IsConnected);
        Assert.Empty(Notices(_anaNotices, AccountNoticeKinds.ConnectionRevoked));
    }

    [Fact]
    public void Deleting_the_connection_disconnects_everyone_on_it()
    {
        WhileOpen(() =>
        {
            var reply = _h.Send<SharedConnectionAdminRequest, SharedConnectionAdminResponse>(_h.OwnerSession, MessageTypes.SharedConnectionAdminRequest,
                new SharedConnectionAdminRequest { Action = SharedConnectionAdminActions.Delete, ConnectionId = _sales })!;
            Assert.True(reply.Ok, reply.Message);
        });

        Assert.False(Session("ana-tab").IsConnected);
        Assert.False(Session("rita-tab").IsConnected);
        Assert.Single(Notices(_anaNotices, AccountNoticeKinds.ConnectionRevoked));
        Assert.Single(Notices(_ritaNotices, AccountNoticeKinds.ConnectionRevoked));
    }

    [Fact]
    public void Losing_the_role_that_held_the_grant_disconnects_the_session()
    {
        var other = _h.Team.Roles.Create("Readers", new[] { TeamPermissions.RunRead }).Role!;

        WhileOpen(() =>
        {
            var user = _h.Team.Accounts.Get(_ana.Id)!;
            var changed = _h.Team.Accounts.Update(_ana.Id,
                new UserEdit { Username = user.Username, DisplayName = user.DisplayName, RoleIds = new[] { other.Id }, RowVersion = user.RowVersion },
                TeamStore.OwnerUserId);
            Assert.True(changed.Ok, string.Join(" ", changed.Problems));
        });

        Assert.False(Session("ana-tab").IsConnected);
        Assert.Single(Notices(_anaNotices, AccountNoticeKinds.ConnectionRevoked));
        Assert.True(Session("rita-tab").IsConnected);
    }

    [Fact]
    public void A_changed_level_is_taken_at_once_without_a_disconnect()
    {
        WhileOpen(() => SetGrants(Grant(PrincipalTypes.Role, BuiltInRoles.Analyst, GrantLevels.Full), Grant(PrincipalTypes.User, _rita.Id, GrantLevels.Read)));

        Assert.True(Session("ana-tab").IsConnected);
        Assert.Equal(GrantLevels.Full, Session("ana-tab").GrantLevel);
        Assert.Empty(Notices(_anaNotices, AccountNoticeKinds.ConnectionRevoked));
        Assert.Single(Notices(_anaNotices, AccountNoticeKinds.PermissionsChanged));
    }

    [Fact]
    public void The_changes_are_audited_and_no_entry_holds_the_password()
    {
        SetGrants(Grant(PrincipalTypes.User, _rita.Id, GrantLevels.Read));
        var dto = Connections.Shared.Get(_sales)!.ToDto();
        dto.DefaultDatabase = "SalesArchive";
        _h.Send<SharedConnectionAdminRequest, SharedConnectionAdminResponse>(_h.OwnerSession, MessageTypes.SharedConnectionAdminRequest,
            new SharedConnectionAdminRequest { Action = SharedConnectionAdminActions.Update, Connection = dto, NewPassword = "Replaced-Password-2" });

        Assert.NotEmpty(_h.Audit.Of(AuditEvents.ConnectionGrantsChanged));
        var updated = Assert.Single(_h.Audit.Of(AuditEvents.ConnectionUpdated));
        Assert.Contains("\"credentialsReplaced\":true", updated.Details);
        Assert.All(_h.Audit.Entries, e =>
        {
            var text = System.Text.Json.JsonSerializer.Serialize(e);
            Assert.DoesNotContain(Secret, text);
            Assert.DoesNotContain("Replaced-Password-2", text);
        });
    }
}
