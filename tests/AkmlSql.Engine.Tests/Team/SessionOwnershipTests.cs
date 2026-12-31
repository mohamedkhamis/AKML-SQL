using AkmlSql.Core.Ipc;
using AkmlSql.Core.Ipc.Messages;
using AkmlSql.Engine.Pairing;
using AkmlSql.Engine.Team.Access;
using AkmlSql.Engine.Team.Sessions;
using AkmlSql.Engine.Tests.Pairing;
using MessagePack;
using Xunit;

namespace AkmlSql.Engine.Tests.Team;

/// <summary>
/// Spec 048 (T031, contracts/authorization.md §5, SC-003): an engine session belongs to the user who created it. For anyone
/// else it is absent — never named or confirmed: reads return nothing, updates are ignored, typed requests that name it are
/// refused, and the raw paths answer exactly as they do for a session that does not exist. A request with no principal (the
/// named pipe) is unaffected.
/// </summary>
[Collection(BridgeConnectionCollection.Name)]
public sealed class SessionOwnershipTests
{
    private static readonly TeamPrincipal A = new("user-a", "sign-in-a");
    private static readonly TeamPrincipal B = new("user-b", "sign-in-b");
    private const string ASession = "tab-of-user-a-0001";
    private const string Absent = "tab-that-does-not-exist";

    // A server nobody listens on: a connect's background schema load fails at once and changes nothing.
    private const string ConnStr =
        "Server=127.0.0.1,1;Database=Northwind;User ID=u;Password=p;Encrypt=True;TrustServerCertificate=True;Connect Timeout=1";

    private readonly EngineComposition _engine = EngineComposition.Build();

    private T As<T>(TeamPrincipal? principal, Func<T> action)
    {
        if (principal == null) return action();   // the named pipe: no bridge connection at all
        using (BridgeConnection.Set("sock-" + principal.UserId))
        {
            BridgeConnection.SetPrincipal(principal);
            return action();
        }
    }

    private void As(TeamPrincipal? principal, Action action) => As<object?>(principal, () => { action(); return null; });

    private RpcMessage? Route(TeamPrincipal? principal, int type, object? payload, int requestId = 11) =>
        As(principal, () => _engine.Router.RouteAsync(
            new RpcMessage
            {
                MessageType = type,
                RequestId = requestId,
                Payload = payload == null ? null : MessagePackSerializer.Serialize(payload.GetType(), payload),
            },
            _engine.Context, CancellationToken.None).GetAwaiter().GetResult());

    private void ConnectAsA()
    {
        Route(A, MessageTypes.ConnectionChanged, new ConnectionInfo
        {
            SessionId = ASession, ConnectionString = ConnStr, DatabaseName = "Northwind", ServerVersion = 16,
        }, requestId: 0);
        Assert.NotNull(As(A, () => _engine.Context.Sessions.GetSession(ASession)));
    }

    [Fact]
    public void A_session_created_by_a_principal_is_stamped_with_its_user_and_sign_in_session()
    {
        ConnectAsA();

        var session = As(A, () => _engine.Context.Sessions.GetSession(ASession))!;
        Assert.Equal("user-a", session.OwnerUserId);
        Assert.Equal("sign-in-a", session.SignInSessionId);
        Assert.Single(_engine.Context.Sessions.SessionsOf("user-a"));
        Assert.Empty(_engine.Context.Sessions.SessionsOf("user-b"));
    }

    [Fact]
    public void For_another_user_the_session_is_absent()
    {
        ConnectAsA();

        Assert.Null(As(B, () => _engine.Context.Sessions.GetSession(ASession)));
        Assert.False(As(B, () => SessionAccess.Allows(_engine.Context.Sessions, ASession)));
        Assert.True(As(B, () => SessionAccess.Allows(_engine.Context.Sessions, Absent)));
        Assert.True(As(A, () => SessionAccess.Allows(_engine.Context.Sessions, ASession)));
    }

    [Fact]
    public void Another_users_updates_disconnects_and_removals_are_ignored()
    {
        ConnectAsA();
        var sessions = _engine.Context.Sessions;

        As(B, () =>
        {
            sessions.UpdateSession(new ConnectionInfo { SessionId = ASession, ConnectionString = "Server=evil;Database=x", DatabaseName = "x" });
            sessions.UpdateDocument(new DocumentChange { SessionId = ASession, ChangeType = 0, FullText = "SELECT 'B was here'" });
            sessions.SetDatabase(ASession, "master", "Server=evil;Database=master");
            sessions.Disconnect(ASession);
            sessions.RemoveSession(ASession);
        });

        var session = As(A, () => sessions.GetSession(ASession))!;
        Assert.Equal(ConnStr, session.ConnectionString);
        Assert.Equal("Northwind", session.DatabaseName);
        Assert.True(session.IsConnected);
        Assert.NotEqual("SELECT 'B was here'", session.DocumentText);
        Assert.Equal("user-a", session.OwnerUserId);
    }

    [Fact]
    public void The_owner_can_update_disconnect_and_remove_their_own_session()
    {
        ConnectAsA();
        var sessions = _engine.Context.Sessions;

        As(A, () => sessions.Disconnect(ASession));
        Assert.False(As(A, () => sessions.GetSession(ASession))!.IsConnected);

        As(A, () => sessions.RemoveSession(ASession));
        Assert.Null(As(A, () => sessions.GetSession(ASession)));
    }

    [Fact]
    public void A_typed_request_naming_another_users_session_is_refused_without_confirming_it()
    {
        ConnectAsA();

        var reply = Route(B, MessageTypes.RequestCompletion, new CompletionRequest { SessionId = ASession, CursorOffset = 0 });

        Assert.NotNull(reply);
        Assert.Equal(MessageTypes.Error, reply!.MessageType);
        Assert.Equal(SessionAccess.NotAvailableText, MessagePackSerializer.Deserialize<ErrorInfo>(reply.Payload!).Message);
    }

    [Fact]
    public void A_connection_change_naming_another_users_session_does_not_take_it_over()
    {
        ConnectAsA();

        Route(B, MessageTypes.ConnectionChanged, new ConnectionInfo
        {
            SessionId = ASession, ConnectionString = "Server=127.0.0.1,2;Database=master;User ID=b;Password=b;Connect Timeout=1",
            DatabaseName = "master",
        }, requestId: 0);

        var session = As(A, () => _engine.Context.Sessions.GetSession(ASession))!;
        Assert.Equal("user-a", session.OwnerUserId);
        Assert.Equal(ConnStr, session.ConnectionString);
    }

    public static TheoryData<int, object> RawPaths() => new()
    {
        { MessageTypes.ExecuteQuery, new ExecuteQueryRequest { SessionId = ASession, QueryId = "q1", Sql = "SELECT 1" } },
        { MessageTypes.ExecuteParse, new ExecuteQueryRequest { SessionId = ASession, QueryId = "q1", Sql = "SELECT 1" } },
        { MessageTypes.ApplyChanges, new ApplyChangesRequest { SessionId = ASession } },
        { MessageTypes.CrudGeneration, new CrudGenerationRequest { SessionId = ASession } },
        { MessageTypes.ScriptAs, new ScriptAsRequest { SessionId = ASession } },
        { MessageTypes.FindInvalidObjects, new FindInvalidObjectsRequest { SessionId = ASession } },
        { MessageTypes.GetObjectDefinition, new GetObjectDefinitionRequest { SessionId = ASession } },
        { MessageTypes.FindReferences, new FindReferencesRequest { SessionId = ASession } },
    };

    [Theory]
    [MemberData(nameof(RawPaths))]
    public void A_raw_path_answers_another_users_session_exactly_as_an_absent_one(int type, object request)
    {
        ConnectAsA();

        var foreign = Route(B, type, request);
        var absent = Route(B, type, WithSession(request, Absent));

        Assert.Equal(absent?.MessageType, foreign?.MessageType);
        Assert.Equal(absent?.Payload, foreign?.Payload);
    }

    [Fact]
    public void Another_user_cannot_cancel_the_owners_query()
    {
        ConnectAsA();
        var registry = _engine.Context.SessionConnections!;
        using var running = new CancellationTokenSource();
        registry.GetOrCreate(ASession, ConnStr).RegisterQuery("q1", running);

        Route(B, MessageTypes.ExecuteCancel, new ExecuteCancelRequest { SessionId = ASession, QueryId = "q1" }, requestId: 0);
        Assert.False(running.IsCancellationRequested);

        Route(A, MessageTypes.ExecuteCancel, new ExecuteCancelRequest { SessionId = ASession, QueryId = "q1" }, requestId: 0);
        Assert.True(running.IsCancellationRequested);
    }

    [Fact]
    public void Another_user_cannot_copy_the_owners_password()
    {
        ConnectAsA();
        var source = As(A, () => _engine.Context.Sessions.GetSession(ASession))!;

        // Same page, same connection: everything the spec 043 rule asks for, except the owner.
        source.BridgeOrigin = "socket:sock-user-b";
        Assert.False(As(B, () => SessionPasswordCopy.MayCopyFrom(source)));

        source.BridgeOrigin = "socket:sock-user-a";
        Assert.True(As(A, () => SessionPasswordCopy.MayCopyFrom(source)));
    }

    // Review of PR #262 (R04): a session on a shared connection holds the password the engine stored for it. It is given to
    // no other session, the owner's own included, whatever the kind of server — the one check both copy paths go through.
    [Theory]
    [InlineData(AkmlSql.Core.DatabaseKind.SqlServer)]
    [InlineData(AkmlSql.Core.DatabaseKind.PostgreSql)]
    public void The_password_of_a_session_on_a_shared_connection_is_copied_nowhere(AkmlSql.Core.DatabaseKind kind)
    {
        const string sourceId = "tab-on-a-shared-connection";
        bool pg = kind == AkmlSql.Core.DatabaseKind.PostgreSql;
        var withPassword = pg
            ? "Host=db1.example.com;Port=5432;Username=reporting;Password=Stored-Secret-1;Database=sales;SSL Mode=VerifyFull"
            : "Server=db1.example.com;Database=Sales;User ID=reporting;Password=Stored-Secret-1;Encrypt=True;TrustServerCertificate=False";
        var request = pg
            ? "Host=db1.example.com;Port=5432;Username=reporting;Database=hr;SSL Mode=VerifyFull"
            : "Server=db1.example.com;Database=HR;User ID=reporting;Encrypt=True;TrustServerCertificate=False";
        var sessions = _engine.Context.Sessions;
        As(A, () => sessions.UpdateSession(new ConnectionInfo { SessionId = sourceId, ConnectionString = withPassword, Kind = (int)kind }));
        var source = As(A, () => sessions.GetSession(sourceId))!;
        source.BridgeOrigin = "socket:sock-user-a";

        string Copied() => As(A, () => pg
            ? AkmlSql.Engine.Handlers.Control.ConnectionChangedHandler.CopyPassword(request, (int)kind, sourceId, _engine.Context)
            : BridgeSqlPassword.Supply(request, sourceId, _engine.Context, fromBridge: true, engineRemembered: false).ConnectionString);

        Assert.Contains("Stored-Secret-1", Copied());   // the user's own connection: the spec 043 copy

        source.SharedConnectionId = "shared-1";
        source.GrantLevel = AkmlSql.Core.Team.GrantLevels.Read;

        Assert.False(As(A, () => SessionPasswordCopy.MayCopyFrom(source)));
        Assert.DoesNotContain("Stored-Secret-1", Copied());
    }

    [Fact]
    public void A_named_pipe_request_is_unaffected()
    {
        ConnectAsA();
        var sessions = _engine.Context.Sessions;

        Assert.NotNull(As(null, () => sessions.GetSession(ASession)));
        Assert.True(As(null, () => SessionAccess.Allows(sessions, ASession)));

        var reply = Route(null, MessageTypes.RequestCompletion, new CompletionRequest { SessionId = ASession, CursorOffset = 0 });
        Assert.NotEqual(MessageTypes.Error, reply?.MessageType);
    }

    [Fact]
    public void A_session_created_over_the_named_pipe_is_not_another_users_to_take()
    {
        var sessions = _engine.Context.Sessions;
        sessions.UpdateSession(new ConnectionInfo { SessionId = "ssms-tab", ConnectionString = ConnStr, DatabaseName = "Northwind" });

        Assert.Null(As(B, () => sessions.GetSession("ssms-tab")));
        Assert.Null(sessions.GetSession("ssms-tab")!.OwnerUserId);
    }

    [Fact]
    public void The_owner_reconnecting_from_a_new_sign_in_session_is_stamped_with_it()
    {
        ConnectAsA();
        var again = A with { SessionId = "sign-in-a2" };

        As(again, () => _engine.Context.Sessions.UpdateSession(new ConnectionInfo
        {
            SessionId = ASession, ConnectionString = ConnStr, DatabaseName = "Northwind",
        }));

        Assert.Equal("sign-in-a2", As(again, () => _engine.Context.Sessions.GetSession(ASession))!.SignInSessionId);
    }

    /// <summary>
    /// SC-003, data-driven: every S+ row of the access map whose typed request names a session refuses (or ignores) user B
    /// naming user A's session. A session-scoped handler added later is covered without editing this test.
    /// </summary>
    [Fact]
    public void Every_scoped_typed_request_refuses_another_users_session()
    {
        ConnectAsA();
        var covered = new List<int>();

        foreach (var (type, rule) in TeamAccessMap.Rules)
        {
            if (!rule.Scoped) continue;
            var dto = _engine.Router.RequestTypeOf(type);
            if (dto == null || !typeof(ISessionScoped).IsAssignableFrom(dto)) continue;
            var property = dto.GetProperty(nameof(ISessionScoped.SessionId));
            if (property?.CanWrite != true) continue;

            var request = Activator.CreateInstance(dto)!;
            property.SetValue(request, ASession);
            var reply = Route(B, type, request);

            Assert.True(reply == null || reply.MessageType == MessageTypes.Error,
                $"Type {type} ({dto.Name}) answered user B about user A's session with {reply?.MessageType}");
            if (reply != null)
                Assert.Equal(SessionAccess.NotAvailableText, MessagePackSerializer.Deserialize<ErrorInfo>(reply.Payload!).Message);
            covered.Add(type);
        }

        Assert.Contains(MessageTypes.RequestCompletion, covered);
        Assert.Contains(MessageTypes.ConnectionChanged, covered);
        Assert.Contains(MessageTypes.SchemaPhaseARequest, covered);
        Assert.Contains(MessageTypes.SessionDisconnect, covered);

        // Nothing B sent changed A's session.
        var session = As(A, () => _engine.Context.Sessions.GetSession(ASession))!;
        Assert.Equal(ConnStr, session.ConnectionString);
        Assert.Equal("user-a", session.OwnerUserId);
    }

    [Fact]
    public async Task Clearing_engine_sessions_forgets_every_users_sessions_and_connections()
    {
        using var kit = new TeamTestKit();
        var engine = EngineComposition.Build(team: kit.Services);
        As(A, () => engine.Context.Sessions.UpdateSession(new ConnectionInfo { SessionId = ASession, ConnectionString = ConnStr, DatabaseName = "Northwind" }));
        As(B, () => engine.Context.Sessions.UpdateSession(new ConnectionInfo { SessionId = "tab-of-b", ConnectionString = ConnStr, DatabaseName = "Northwind" }));
        engine.Context.SessionConnections!.GetOrCreate(ASession, ConnStr);

        await kit.Services.ClearEngineSessionsAsync();

        Assert.Equal(0, engine.Context.Sessions.SessionCount);
        Assert.Null(engine.Context.SessionConnections.TryGet(ASession));
    }

    private static object WithSession(object request, string sessionId)
    {
        var copy = MessagePackSerializer.Deserialize(request.GetType(), MessagePackSerializer.Serialize(request.GetType(), request))!;
        copy.GetType().GetProperty(nameof(ISessionScoped.SessionId))!.SetValue(copy, sessionId);
        return copy;
    }
}
