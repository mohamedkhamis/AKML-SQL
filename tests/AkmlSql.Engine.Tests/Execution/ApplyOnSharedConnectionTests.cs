using AkmlSql.Core.Ipc;
using AkmlSql.Core.Ipc.Messages;
using AkmlSql.Core.Team;
using AkmlSql.Engine.Server;
using AkmlSql.Engine.Team;
using AkmlSql.Engine.Team.Audit;
using AkmlSql.Engine.Team.Connections;
using AkmlSql.Engine.Team.Sessions;
using AkmlSql.Engine.Tests.Pairing;
using AkmlSql.Engine.Tests.Team.Connections;
using AkmlSql.Engine.Tests.Team.Handlers;
using Xunit;

namespace AkmlSql.Engine.Tests.Execution;

/// <summary>
/// Review of PR #262 (GA1, R33): the results grid's Apply in Team mode, through the real router and the engine's own wiring.
/// On a shared connection it keeps what Execute keeps: the grant's level (a read-only grant applies nothing), the
/// connection's allowed databases (the grid names the database of its table, and the edits are written with a three-part
/// name) and the audit (the entry is written before the edits run, so an Apply nobody could record does not run). And an
/// audit entry that cannot be completed after the run never replaces the reply of work that is already done.
/// </summary>
[Collection(BridgeConnectionCollection.Name)]
public sealed class ApplyOnSharedConnectionTests : IDisposable
{
    // Nobody listens there: a run that gets as far as the server fails at once, and nothing is ever written.
    private const string Unreachable = "Server=127.0.0.1,1;Initial Catalog=tempdb;Integrated Security=true;Connect Timeout=1;Encrypt=false";

    private readonly TeamEngineHarness _h = new();
    private readonly string _sales;

    public ApplyOnSharedConnectionTests()
    {
        var dto = SharedConnectionStoreTests.Sales();   // allows Sales and SalesArchive
        dto.Server = "nowhere.invalid";
        _sales = _h.Team.Connections.Shared.Create(dto, "Shared-Password-7d1f").Connection!.Id;
        _h.Team.Connections.Resolver.Probe = (_, _, _, _) => Task.FromResult(new ConnectionProbe("SQL Server 16.0", false));
    }

    public void Dispose() => _h.Dispose();

    private TeamPrincipal DeveloperOnSales(string level, string sessionId)
    {
        var (_, dev, _) = _h.SignedInUser("dev", BuiltInRoles.Developer);   // grid.edit and every work class
        _h.Team.Connections.Shared.SetGrants(_sales, new[]
        {
            new ConnectionGrantDto { PrincipalType = PrincipalTypes.Role, PrincipalId = BuiltInRoles.Developer, Level = level },
        });
        _h.SendRaw(dev, MessageTypes.ConnectionChanged, new ConnectionInfo { SessionId = sessionId, SharedConnectionId = _sales });
        var session = Session(sessionId)!;
        Assert.Equal((true, _sales, level), (session.IsConnected, session.SharedConnectionId, session.GrantLevel));
        return dev;
    }

    private SessionState? Session(string id) => _h.Engine.Context.Sessions.AllSessionsForEngine().FirstOrDefault(s => s.SessionId == id);

    // No edits: once every check has passed the engine answers Ok without opening a connection, so "Ok" is "allowed".
    private ApplyChangesResult Apply(TeamPrincipal principal, string sessionId, string? catalog, params CrudEditDto[] edits) =>
        _h.Send<ApplyChangesRequest, ApplyChangesResult>(principal, MessageTypes.ApplyChanges,
            new ApplyChangesRequest { SessionId = sessionId, BaseCatalog = catalog, BaseSchema = "dbo", BaseTable = "Orders", Edits = edits })!;

    // ── the grant's level ────────────────────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData(GrantLevels.Read, false)]
    [InlineData(GrantLevels.ReadWrite, true)]
    [InlineData(GrantLevels.Full, true)]
    public void The_level_of_the_grant_decides_whether_the_grid_may_apply(string level, bool allowed)
    {
        var dev = DeveloperOnSales(level, "tab-1");

        var result = Apply(dev, "tab-1", catalog: null);

        if (allowed) Assert.Equal((ExecuteStatus.Ok, (string?)null), (result.Status, result.ErrorMessage));
        else Assert.Equal((ExecuteStatus.Error, StatementRefusalTexts.ApplyNotPermitted), (result.Status, result.ErrorMessage));
        Assert.Null(_h.Engine.Context.SessionConnections!.TryGet("tab-1"));
    }

    // ── the allowed databases ────────────────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData(null, true)]              // the database the session is in: connect, USE and the selector keep it in the list
    [InlineData("Sales", true)]
    [InlineData("salesarchive", true)]    // names compare as the connection's list does
    [InlineData("HR", false)]
    [InlineData("master", false)]
    public void The_grids_database_must_be_one_the_shared_connection_allows(string? catalog, bool allowed)
    {
        var dev = DeveloperOnSales(GrantLevels.ReadWrite, "tab-1");

        // One real edit: an Apply that got past the checks would go on to the server.
        var result = Apply(dev, "tab-1", catalog, allowed ? Array.Empty<CrudEditDto>() : new[] { new CrudEditDto { Op = CrudOp.Delete } });

        if (allowed)
        {
            Assert.Equal((ExecuteStatus.Ok, (string?)null), (result.Status, result.ErrorMessage));
        }
        else
        {
            Assert.Equal(ExecuteStatus.Error, result.Status);
            Assert.Equal($"Sales (prod) is limited to Sales, SalesArchive; {catalog} is not one of them.", result.ErrorMessage);
            Assert.Empty(_h.Audit.Of(AuditEvents.GridApplied));   // nothing ran, so there is no run to record
        }
        Assert.Null(_h.Engine.Context.SessionConnections!.TryGet("tab-1"));   // refused, or nothing to do: never connected
    }

    [Fact]
    public void A_grant_taken_away_refuses_the_apply_of_a_session_that_is_still_there()
    {
        var dev = DeveloperOnSales(GrantLevels.ReadWrite, "tab-1");
        // The store alone: the recheck that closes such a session has not run yet.
        _h.Team.Connections.Shared.SetGrants(_sales, Array.Empty<ConnectionGrantDto>());

        var result = Apply(dev, "tab-1", "Sales", new CrudEditDto { Op = CrudOp.Delete });

        Assert.Equal((ExecuteStatus.Error, ConnectionTexts.NotGranted), (result.Status, result.ErrorMessage));
        Assert.Null(_h.Engine.Context.SessionConnections!.TryGet("tab-1"));
    }

    [Fact]
    public void A_connection_of_the_users_own_names_any_database()
    {
        var (_, dev, _) = _h.SignedInUser("dev", BuiltInRoles.Developer);
        _h.SendRaw(dev, MessageTypes.ConnectionChanged,
            new ConnectionInfo { SessionId = "own-tab", ConnectionString = "Server=nowhere.invalid;Database=Scratch;User ID=me;Password=mine;Encrypt=true", DatabaseName = "Scratch" });
        Assert.Null(Session("own-tab")!.SharedConnectionId);

        var result = Apply(dev, "own-tab", "HR");

        Assert.Equal((ExecuteStatus.Ok, (string?)null), (result.Status, result.ErrorMessage));
    }

    // ── the audit ────────────────────────────────────────────────────────────────────────────────────────

    private sealed class FailingAudit : IAuditLog
    {
        public bool FailWrites { get; set; }
        public bool FailCompletions { get; set; }
        public List<AuditEvent> Written { get; } = new();
        public List<(long Id, string Outcome)> Completed { get; } = new();

        public long Write(AuditEvent auditEvent)
        {
            if (FailWrites) throw new InvalidOperationException("SQLite Error 5: 'database is locked'.");
            Written.Add(auditEvent);
            return Written.Count;
        }

        public void Complete(long id, string outcome, long? rowsAffected, long? durationMs, string? details)
        {
            if (FailCompletions) throw new InvalidOperationException("SQLite Error 13: 'database or disk is full'.");
            Completed.Add((id, outcome));
        }
    }

    private FailingAudit UseAudit(bool failWrites = false, bool failCompletions = false)
    {
        var audit = new FailingAudit { FailWrites = failWrites, FailCompletions = failCompletions };
        _h.Team.Audit = audit;
        return audit;
    }

    private void ConnectOwner(string sessionId) =>
        _h.Engine.Context.Sessions.UpdateSession(new ConnectionInfo { SessionId = sessionId, ConnectionString = Unreachable, DatabaseName = "tempdb" });

    private ApplyChangesResult OwnerApply(string sessionId) =>
        _h.Send<ApplyChangesRequest, ApplyChangesResult>(_h.OwnerSession, MessageTypes.ApplyChanges,
            new ApplyChangesRequest { SessionId = sessionId, BaseSchema = "dbo", BaseTable = "Orders", Edits = new[] { new CrudEditDto { Op = CrudOp.Delete } } },
            afterBind: () => ConnectOwner(sessionId))!;

    [Fact]
    public void An_apply_is_recorded_as_started_before_it_runs_and_completed_once()
    {
        var audit = UseAudit();

        var result = OwnerApply("audit-apply");

        Assert.Equal(ExecuteStatus.Error, result.Status);   // the server is not there: the edits failed
        var entry = Assert.Single(audit.Written);
        Assert.Equal((AuditEvents.GridApplied, AuditOutcomes.Started, "dbo.Orders", "tempdb"), (entry.Event, entry.Outcome, entry.Target, entry.Database));
        Assert.Equal("{\"table\":\"Orders\",\"schema\":\"dbo\",\"edits\":1}", entry.Details);
        Assert.Equal((1L, AuditOutcomes.Failed), Assert.Single(audit.Completed));
    }

    [Fact]
    public void An_apply_that_cannot_be_recorded_does_not_run()
    {
        var audit = UseAudit(failWrites: true);

        var result = OwnerApply("audit-apply");

        Assert.Equal(ExecuteStatus.Error, result.Status);
        Assert.Contains("database is locked", result.ErrorMessage);
        Assert.Null(_h.Engine.Context.SessionConnections!.TryGet("audit-apply"));   // refused before the connection was touched
        Assert.Empty(audit.Completed);
    }

    [Fact]
    public void An_apply_whose_entry_cannot_be_completed_still_answers_with_its_own_result()
    {
        var audit = UseAudit(failCompletions: true);

        var result = OwnerApply("audit-apply");   // an error envelope in place of the result would throw here

        Assert.Equal(ExecuteStatus.Error, result.Status);
        Assert.DoesNotContain("disk is full", result.ErrorMessage);
        Assert.Single(audit.Written);
    }

    [Fact]
    public void A_run_whose_entry_cannot_be_completed_still_answers_with_its_own_result()
    {
        var audit = UseAudit(failCompletions: true);

        var result = _h.Send<ExecuteQueryRequest, ExecuteQueryResult>(_h.OwnerSession, MessageTypes.ExecuteQuery,
            new ExecuteQueryRequest { SessionId = "audit-run", QueryId = "q1", Sql = "SELECT 1;" }, afterBind: () => ConnectOwner("audit-run"))!;

        Assert.Equal("q1", result.QueryId);
        Assert.NotEqual(ExecuteStatus.Ok, result.Status);   // the server is not there; the reply is the handler's all the same
        Assert.DoesNotContain("disk is full", result.ErrorMessage ?? string.Empty);
        Assert.Equal((AuditEvents.StatementRun, AuditOutcomes.Started), (Assert.Single(audit.Written).Event, audit.Written[0].Outcome));
    }
}
