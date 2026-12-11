using AkmlSql.Core.Ipc;
using AkmlSql.Core.Ipc.Messages;
using AkmlSql.Core.Team;
using AkmlSql.Engine.Handlers.Refactoring;
using AkmlSql.Engine.Pairing;
using AkmlSql.Engine.Server;
using AkmlSql.Engine.Team.Connections;
using AkmlSql.Engine.Team.Sessions;
using AkmlSql.Engine.Tests.Pairing;
using AkmlSql.Engine.Tests.Team.Connections;
using AkmlSql.Engine.Tests.Team.Handlers;
using MessagePack;
using Xunit;

namespace AkmlSql.Engine.Tests.Refactoring;

/// <summary>
/// Review of PR #262 (R32), spec 048 FR-027: Find Invalid Objects names the database it scans, and the scan runs on the
/// session's own login. On a shared connection of Team mode that login is the one an administrator stored, so the request
/// keeps to the databases the connection allows (and needs its grant still), as ChangeDatabase, ListDatabases and Execute
/// do. A refused database is answered before any connection is opened; every other session scans as before.
/// </summary>
[Collection(BridgeConnectionCollection.Name)]
public sealed class FindInvalidObjectsOnSharedConnectionTests : IDisposable
{
    // Nobody listens there: a scan that gets as far as the server fails at once, with the handler's own error.
    private const string Unreachable = "Server=127.0.0.1,1;Initial Catalog=Sales;Integrated Security=true;Connect Timeout=1;Encrypt=false";

    private const string NotAllowed = "Sales (prod) is limited to Sales, SalesArchive; {0} is not one of them.";

    private readonly TeamEngineHarness _h = new();
    private readonly string _sales;

    public FindInvalidObjectsOnSharedConnectionTests()
    {
        var dto = SharedConnectionStoreTests.Sales();   // allows Sales and SalesArchive
        dto.Server = "nowhere.invalid";
        _sales = _h.Team.Connections.Shared.Create(dto, "Shared-Password-7d1f").Connection!.Id;
        _h.Team.Connections.Resolver.Probe = (_, _, _, _) => Task.FromResult(new ConnectionProbe("SQL Server 16.0", false));
    }

    public void Dispose() => _h.Dispose();

    private static RpcMessage Request(string sessionId, string? database) => new()
    {
        MessageType = MessageTypes.FindInvalidObjects,
        RequestId = 7,
        Payload = MessagePackSerializer.Serialize(new FindInvalidObjectsRequest { SessionId = sessionId, DatabaseName = database ?? string.Empty }),
    };

    private static FindInvalidObjectsResponse Scan(FindInvalidObjectsHandler handler, string sessionId, string? database, string sessionDatabase = "Sales")
    {
        var reply = handler.HandleAsync(Request(sessionId, database), _ => (Unreachable, sessionDatabase), CancellationToken.None).GetAwaiter().GetResult();
        return MessagePackSerializer.Deserialize<FindInvalidObjectsResponse>(reply!.Payload!);
    }

    // ── the handler ──────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public void A_database_the_check_refuses_is_answered_before_any_connection_is_opened()
    {
        var asked = new List<(string Session, string Database)>();
        var handler = new FindInvalidObjectsHandler((session, database) => { asked.Add((session, database)); return "Not that database."; });

        var response = Scan(handler, "tab-1", "HR");

        // The shape the shell already shows for a login without the permission; a scan that reached the server reads otherwise.
        Assert.Equal((1, true, "Not that database."), (response.Status, response.IsFinalChunk, response.ErrorMessage));
        Assert.Empty(response.Records);
        Assert.Equal(0, response.TotalScanned);
        Assert.Equal(("tab-1", "HR"), Assert.Single(asked));
    }

    [Fact]
    public void A_request_that_names_no_database_is_checked_for_the_sessions_own()
    {
        var asked = new List<(string Session, string Database)>();
        var handler = new FindInvalidObjectsHandler((session, database) => { asked.Add((session, database)); return "Not that database."; });

        var response = Scan(handler, "tab-1", database: null, sessionDatabase: "SalesArchive");

        Assert.Equal(1, response.Status);
        Assert.Equal(("tab-1", "SalesArchive"), Assert.Single(asked));
    }

    [Fact]
    public void A_database_that_may_be_scanned_and_a_handler_with_no_check_go_on_to_the_server()
    {
        var allowed = Scan(new FindInvalidObjectsHandler((_, _) => null), "tab-1", "Sales");
        var classic = Scan(new FindInvalidObjectsHandler(), "tab-1", "HR");   // the named pipe, an engine without Team mode

        // The server is not there: the handler's own error, not a refusal.
        Assert.Equal(2, allowed.Status);
        Assert.StartsWith("Find Invalid Objects failed:", allowed.ErrorMessage);
        Assert.Equal(2, classic.Status);
        Assert.StartsWith("Find Invalid Objects failed:", classic.ErrorMessage);
    }

    // ── Team mode: a session on a shared connection ──────────────────────────────────────────────────────

    private TeamPrincipal DeveloperOnSales(string sessionId)
    {
        var (_, dev, _) = _h.SignedInUser("dev", BuiltInRoles.Developer);
        _h.Team.Connections.Shared.SetGrants(_sales, new[]
        {
            new ConnectionGrantDto { PrincipalType = PrincipalTypes.Role, PrincipalId = BuiltInRoles.Developer, Level = GrantLevels.Read },
        });
        _h.SendRaw(dev, MessageTypes.ConnectionChanged, new ConnectionInfo { SessionId = sessionId, SharedConnectionId = _sales });
        var session = _h.Engine.Context.Sessions.AllSessionsForEngine().Single(s => s.SessionId == sessionId);
        Assert.Equal((true, _sales), (session.IsConnected, session.SharedConnectionId));
        return dev;
    }

    // What a request of this user's browser sees: the bridge connection carries the signed-in principal.
    private T As<T>(TeamPrincipal principal, Func<T> action)
    {
        using (BridgeConnection.Set("sock-r32"))
        {
            BridgeConnection.SetOnServer(true);
            BridgeConnection.SetPrincipal(principal);
            BridgeConnection.SetAuthenticated(true);
            return action();
        }
    }

    private string? Refusal(TeamPrincipal principal, string sessionId, string? database) =>
        As(principal, () => TeamConnections.SharedDatabaseRefusal(_h.Engine.Context, sessionId, database));

    [Theory]
    [InlineData("Sales", true)]
    [InlineData("salesarchive", true)]    // names compare as the connection's list does
    [InlineData("HR", false)]
    [InlineData("master", false)]
    [InlineData("", true)]                // no database named: nothing to check here (the handler names the session's)
    [InlineData(null, true)]
    public void A_session_on_a_shared_connection_keeps_to_the_databases_the_connection_allows(string? database, bool allowed)
    {
        var dev = DeveloperOnSales("tab-1");

        var refusal = Refusal(dev, "tab-1", database);

        Assert.Equal(allowed ? null : string.Format(NotAllowed, database), refusal);
    }

    [Fact]
    public void A_grant_taken_away_refuses_every_database_of_a_session_that_is_still_there()
    {
        var dev = DeveloperOnSales("tab-1");
        // The store alone: the recheck that closes such a session has not run yet.
        _h.Team.Connections.Shared.SetGrants(_sales, Array.Empty<ConnectionGrantDto>());

        Assert.Equal(ConnectionTexts.NotGranted, Refusal(dev, "tab-1", "Sales"));
    }

    [Fact]
    public void A_connection_of_the_users_own_and_a_request_outside_team_mode_are_not_limited()
    {
        var (_, dev, _) = _h.SignedInUser("dev", BuiltInRoles.Developer);
        _h.SendRaw(dev, MessageTypes.ConnectionChanged,
            new ConnectionInfo { SessionId = "own-tab", ConnectionString = "Server=nowhere.invalid;Database=Scratch;User ID=me;Password=mine;Encrypt=true", DatabaseName = "Scratch" });

        Assert.Null(Refusal(dev, "own-tab", "HR"));
        Assert.Null(Refusal(dev, "no-such-tab", "HR"));   // the handler's own lookup answers that one
        Assert.Null(TeamConnections.SharedDatabaseRefusal(null, "own-tab", "HR"));
    }

    [Fact]
    public void The_handler_composed_with_the_team_check_refuses_the_scan_of_another_database()
    {
        var dev = DeveloperOnSales("tab-1");
        var ctx = _h.Engine.Context;
        // What the engine's registry composes (EngineHandlerRegistry: the FindInvalidObjects registration).
        var handler = new FindInvalidObjectsHandler((sessionId, database) => TeamConnections.SharedDatabaseRefusal(ctx, sessionId, database));

        var refused = As(dev, () => Scan(handler, "tab-1", "HR"));
        var allowed = As(dev, () => Scan(handler, "tab-1", "SalesArchive"));

        Assert.Equal((1, true, string.Format(NotAllowed, "HR")), (refused.Status, refused.IsFinalChunk, refused.ErrorMessage));
        Assert.Empty(refused.Records);
        Assert.Equal(2, allowed.Status);   // went on to the server, which is not there
    }

    /// <summary>
    /// The engine's own wiring, through the real router. This is the test that says the product is fixed: the handler's
    /// check is only as good as the registration that hands it over. <c>EngineHandlerRegistry.RegisterAllHandlers</c> must
    /// build the handler as the test above does; with the bare <c>new FindInvalidObjectsHandler()</c> the scan of HR goes
    /// on to the server and this fails.
    /// </summary>
    [Fact]
    public void The_engine_refuses_the_scan_of_a_database_the_shared_connection_does_not_allow()
    {
        var dev = DeveloperOnSales("tab-1");

        var response = _h.Send<FindInvalidObjectsRequest, FindInvalidObjectsResponse>(dev, MessageTypes.FindInvalidObjects,
            new FindInvalidObjectsRequest { SessionId = "tab-1", DatabaseName = "HR" })!;

        Assert.True(response.Status == 1,
            "The scan of HR was not refused: EngineHandlerRegistry must register FindInvalidObjectsHandler with "
            + "TeamConnections.SharedDatabaseRefusal as its database check. The engine answered: " + response.ErrorMessage);
        Assert.Equal((true, string.Format(NotAllowed, "HR")), (response.IsFinalChunk, response.ErrorMessage));
        Assert.Empty(response.Records);
    }
}
