using AkmlSql.Core;
using AkmlSql.Core.Ipc;
using AkmlSql.Core.Ipc.Messages;
using AkmlSql.Core.Team;
using AkmlSql.Engine.Execution;
using AkmlSql.Engine.Pairing;
using AkmlSql.Engine.Server;
using AkmlSql.Engine.Team.Audit;
using AkmlSql.Engine.Team.Sessions;
using AkmlSql.Engine.Team.Statements;
using AkmlSql.Engine.Tests.Pairing;
using MessagePack;
using Xunit;

namespace AkmlSql.Engine.Tests.Team.Statements;

/// <summary>
/// Spec 048 (T099, FR-022–FR-025, contracts/statement-classes.md §1, §4): the check before anything runs. A session may run
/// the classes the user's roles allow, narrowed by its shared connection's grant level. A refused script lists every refused
/// statement with the contract's words and runs nothing (no connection is even opened), for SQL Server and PostgreSQL; it is
/// audited as <c>statement.refused</c>. Parse is not checked; nor is anything with Team mode off or without a signed-in user.
/// Apply needs grid.edit and the data class; AI redaction needs ai.use.
/// </summary>
[Collection(BridgeConnectionCollection.Name)]
public sealed class StatementGuardTests : IDisposable
{
    private readonly TeamTestKit _kit = new();
    private readonly TeamTestKit.CapturingAuditLog _audit = new();
    private readonly Dictionary<string, SessionState> _sessions = new();
    private readonly StatementGuard _guard;
    private readonly string _analyst;
    private readonly string _developer;
    private readonly string _reporting;

    public StatementGuardTests()
    {
        _kit.Services.Audit = _audit;
        _guard = new StatementGuard(_kit.Services, id => _sessions.GetValueOrDefault(id))
        {
            ConnectionName = s => s.SharedConnectionId == "c1" ? "Sales (prod)" : s.SharedConnectionId ?? "this connection",
        };
        _analyst = _kit.AddUser("ana", BuiltInRoles.Analyst);
        _developer = _kit.AddUser("dev", BuiltInRoles.Developer);
        var reporting = _kit.AddRole("Reporting", TeamPermissions.RunRead, TeamPermissions.RunProcedures);
        _reporting = _kit.AddUser("rep", reporting);
        _kit.SetState(TeamStates.On);
        _sessions["s1"] = new SessionState { SessionId = "s1", ConnectionString = LookupConnection };   // what Lookup reads, as in the engine
    }

    public void Dispose() => _kit.Dispose();

    private static T As<T>(string? userId, Func<T> act)
    {
        using (BridgeConnection.Set("sock-" + Guid.NewGuid().ToString("N")))
        {
            if (userId != null)
            {
                BridgeConnection.SetPrincipal(new TeamPrincipal(userId, "sign-in-" + userId));
                BridgeConnection.SetAuthenticated(true);
            }
            return act();
        }
    }

    private IReadOnlyList<StatementRefusal>? Check(string? userId, string sql, DatabaseKind kind = DatabaseKind.SqlServer, string session = "s1") =>
        As(userId, () => _guard.Check(session, sql, kind));

    // ── effective classes and texts ────────────────────────────────────────────────────────────────────

    [Fact]
    public void An_analyst_runs_reads_and_an_update_names_its_line_and_the_permission()
    {
        Assert.Empty(Check(_analyst, "SELECT 1;\nSELECT 2;")!);

        var refused = Check(_analyst, "SELECT 1;\nSELECT 2;\nUPDATE dbo.Orders SET id = id;")!;

        var only = Assert.Single(refused);
        Assert.Equal("Line 3: UPDATE needs the \"Run data-change statements\" permission. Nothing in the script was run.", only.Text);
        Assert.Equal((0, 3, 3), (only.BatchIndex, only.BatchLine, only.Line));
    }

    [Fact]
    public void Every_refused_statement_is_listed()
    {
        var refused = Check(_analyst, "DELETE FROM dbo.A;\nSELECT 1;\nGO\nCREATE TABLE dbo.T (id int);\nEXEC dbo.usp_Report;")!;

        Assert.Equal(new[]
        {
            "Line 1: DELETE needs the \"Run data-change statements\" permission. Nothing in the script was run.",
            "Line 4: CREATE TABLE needs the \"Run schema-change statements\" permission. Nothing in the script was run.",
            "Line 5: EXEC needs the \"Run procedures\" permission. Nothing in the script was run.",
        }, refused.Select(r => r.Text));
        Assert.Equal((1, 1), (refused[1].BatchIndex, refused[1].BatchLine));
    }

    [Fact]
    public void A_custom_role_with_procedures_runs_a_procedure_but_not_a_grant()
    {
        Assert.Empty(Check(_reporting, "EXEC dbo.MonthlyReport;")!);

        var refused = Assert.Single(Check(_reporting, "GRANT SELECT ON dbo.T TO r;")!);

        Assert.Equal("Line 1: GRANT needs the \"Run administration statements\" permission. Nothing in the script was run.", refused.Text);
    }

    [Fact]
    public void An_unreadable_script_is_refused_unless_the_role_has_administration()
    {
        // (SELEC 1; would be a call of a procedure named SELEC in T-SQL; this one cannot be read.)
        var reporting = _reporting;
        // Live QA cycle 2 (M2): the refusal carries the parser's words and place, so a typo reads as a typo.
        var refused = Assert.Single(Check(reporting, "SELECT FROM WHERE;")!);
        Assert.Equal(
            "Line 1, column 8: Incorrect syntax near 'FROM'. AKML could not read this script to check it. Nothing in the script was run.",
            refused.Text);
        Assert.True(StatementRefusalTexts.IsSyntaxText(refused.Text));
        Assert.True(StatementRefusalTexts.IsRefusalText(refused.Text));
        Assert.Equal(1, refused.Line);

        var admin = _kit.AddUser("root", BuiltInRoles.Administrator);
        Assert.Null(Check(admin, "SELECT FROM WHERE;"));
        Assert.Null(Check(_developer, "SELECT FROM WHERE;"));   // Developer holds run.admin too
    }

    [Fact]
    public void The_grant_level_narrows_what_the_role_allows_and_says_so()
    {
        _sessions["s1"].SharedConnectionId = "c1";
        _sessions["s1"].GrantLevel = GrantLevels.Read;

        var refused = Assert.Single(Check(_developer, "UPDATE dbo.T SET a = 1;")!);

        Assert.Equal("Line 1: UPDATE is not allowed on Sales (prod), which is shared with you as read only. Nothing in the script was run.", refused.Text);
        _sessions["s1"].GrantLevel = GrantLevels.ReadWrite;
        Assert.Empty(Check(_developer, "UPDATE dbo.T SET a = 1;\nEXEC dbo.p;")!);
        Assert.Equal("Line 1: CREATE TABLE is not allowed on Sales (prod), which is shared with you as read and change data. Nothing in the script was run.",
            Assert.Single(Check(_developer, "CREATE TABLE dbo.X (id int);")!).Text);
        // A class the role itself lacks names the permission, whatever the level.
        Assert.Equal("Line 1: UPDATE needs the \"Run data-change statements\" permission. Nothing in the script was run.",
            Assert.Single(Check(_analyst, "UPDATE dbo.T SET a = 1;")!).Text);
    }

    [Fact]
    public void A_database_outside_the_shared_connections_list_is_refused_by_name_or_counted_as_administration()
    {
        _sessions["s1"].SharedConnectionId = "c1";
        _sessions["s1"].GrantLevel = GrantLevels.Full;
        _guard.AllowedDatabases = _ => new[] { "Sales", "Reports" };

        Assert.Empty(Check(_developer, "USE Sales;\nSELECT * FROM Reports.dbo.T;")!);
        Assert.Equal("Line 1: USE Archive — Sales (prod) is limited to Sales, Reports. Nothing in the script was run.",
            Assert.Single(Check(_developer, "USE Archive;")!).Text);
        // A three-part name outside the list is administration: refused for the analyst, who cannot run it, naming the
        // database it reaches (live QA cycle 2, M3).
        Assert.Equal("Line 1: SELECT reaches the database Archive — Sales (prod) is limited to Sales, Reports. Nothing in the script was run.",
            Assert.Single(Check(_analyst, "SELECT * FROM Archive.dbo.T;")!).Text);
        Assert.Empty(Check(_analyst, "SELECT * FROM Sales.dbo.T;")!);
    }

    [Fact]
    public void A_syntax_error_in_a_later_batch_names_its_script_line()
    {
        var refused = Assert.Single(Check(_reporting, "SELECT 1;\nGO\nSELECT 2;\nSELEC * FRM dbo.T WHERE;")!);

        Assert.StartsWith("Line 4, column ", refused.Text);
        Assert.Equal(4, refused.Line);
    }

    [Theory]
    [InlineData("DECLARE @t TABLE (x int);\nINSERT @t (x) OUTPUT inserted.x INTO dbo.Log (x) VALUES (1);")]
    [InlineData("DECLARE @t TABLE (x int);\nUPDATE @t SET x = 2 OUTPUT inserted.x INTO dbo.Log (x);")]
    [InlineData("CREATE TABLE #t (x int);\nDELETE #t OUTPUT deleted.x INTO dbo.Log (x);")]
    [InlineData("CREATE TABLE #t (x int);\nMERGE #t AS t USING (SELECT 1 AS x) s ON t.x = s.x WHEN MATCHED THEN DELETE OUTPUT deleted.x INTO dbo.Log (x);")]
    public void Output_into_a_permanent_table_is_a_data_change_even_from_scratch_space(string sql)
    {
        // Live QA cycle 2 (H1): a read-only user wrote rows to dbo.AkmlQa2_Log this way.
        var refused = Assert.Single(Check(_analyst, sql)!);

        Assert.Equal(2, refused.Line);
        Assert.EndsWith("needs the \"Run data-change statements\" permission. Nothing in the script was run.", refused.Text);
        Assert.Empty(Check(_analyst, "DECLARE @t TABLE (x int);\nDECLARE @o TABLE (x int);\nINSERT @t (x) OUTPUT inserted.x INTO @o (x) VALUES (1);")!);
    }

    [Fact]
    public void System_procedures_need_what_they_do_and_the_refusal_names_them()
    {
        // Live QA cycle 2 (H2, M3): a "Read and change data" grant ran sp_addrolemember and sp_rename as procedures.
        _sessions["s1"].SharedConnectionId = "c1";
        _sessions["s1"].GrantLevel = GrantLevels.ReadWrite;

        Assert.Equal("Line 1: EXEC (sp_addrolemember) is not allowed on Sales (prod), which is shared with you as read and change data. Nothing in the script was run.",
            Assert.Single(Check(_developer, "EXEC sp_addrolemember N'db_datawriter', N'reader';")!).Text);
        Assert.Equal("Line 1: EXEC (sp_rename) is not allowed on Sales (prod), which is shared with you as read and change data. Nothing in the script was run.",
            Assert.Single(Check(_developer, "EXEC sp_rename N'dbo.T.a', N'b', N'COLUMN';")!).Text);
        Assert.Empty(Check(_developer, "EXEC sp_help N'dbo.T';\nEXEC dbo.usp_Report;")!);

        _sessions["s1"].GrantLevel = GrantLevels.Full;
        Assert.Empty(Check(_developer, "EXEC sp_rename N'dbo.T.a', N'b', N'COLUMN';")!);
    }

    [Fact]
    public void Dynamic_sql_and_execute_as_are_named_in_the_refusal()
    {
        _sessions["s1"].SharedConnectionId = "c1";
        _sessions["s1"].GrantLevel = GrantLevels.ReadWrite;

        Assert.Equal("Line 1: INSERT (dynamic SQL) is not allowed on Sales (prod), which is shared with you as read and change data. Nothing in the script was run.",
            Assert.Single(Check(_developer, "INSERT dbo.Log (x) EXEC (N'SELECT 1');")!).Text);
        Assert.StartsWith("Line 1: EXECUTE AS is not allowed on Sales (prod)",
            Check(_developer, "EXECUTE AS USER = 'dbo';\nREVERT;")!.First().Text);
    }

    [Fact]
    public void PostgreSQL_scripts_are_checked_with_their_own_grammar()
    {
        var refused = Assert.Single(Check(_analyst, "SELECT 1;\nDO $$ BEGIN END $$;", DatabaseKind.PostgreSql)!);

        Assert.Equal("Line 2: DO needs the \"Run administration statements\" permission. Nothing in the script was run.", refused.Text);
        Assert.Empty(Check(_analyst, "SELECT $$DELETE FROM t$$;", DatabaseKind.PostgreSql)!);
    }

    [Fact]
    public void Nothing_is_checked_without_a_signed_in_user_or_with_team_mode_off()
    {
        Assert.Null(Check(null, "DROP DATABASE Northwind;"));
        Assert.Null(As(_analyst, () =>
        {
            BridgeConnection.SetPrincipal(TeamPrincipal.Owner);
            return _guard.Check("s1", "DROP DATABASE Northwind;", DatabaseKind.SqlServer);
        }));
        _kit.SetState(TeamStates.Off);
        Assert.Null(Check(_analyst, "DROP DATABASE Northwind;"));
    }

    [Fact]
    public void A_refusal_is_audited_with_its_lines_classes_and_text()
    {
        Check(_analyst, "SELECT 1;\nDELETE FROM dbo.T;");

        var entry = Assert.Single(_audit.Of(AuditEvents.StatementRefused));
        Assert.Equal(AuditOutcomes.Refused, entry.Outcome);
        Assert.Equal(_analyst, entry.UserId);
        Assert.Equal("SELECT 1;\nDELETE FROM dbo.T;", entry.StatementText);
        Assert.Contains("\"line\":2", entry.Details);
        Assert.Contains("\"permission\":\"run.data\"", entry.Details);
        Check(_analyst, "SELECT 1;");
        Assert.Single(_audit.Of(AuditEvents.StatementRefused));   // an allowed script is not
    }

    /// <summary>Code review of PR #262: a script is checked for the connection it will run on. When the session connected
    /// elsewhere after the caller read its string, nothing runs, rather than checking one connection's level for another.</summary>
    [Fact]
    public void A_check_for_a_connection_the_session_has_left_is_refused()
    {
        const string Shared = "Server=prod;User ID=team_admin;Password=x;";
        var s1 = _sessions["s1"];
        s1.ConnectionString = Shared;
        s1.SharedConnectionId = "c1";
        s1.GrantLevel = GrantLevels.Read;

        var moved = Assert.Single(As(_developer, () => _guard.Check("s1", "DELETE FROM dbo.T;", DatabaseKind.SqlServer, runsOn: "Server=dev;"))!);
        Assert.Equal(StatementRefusalTexts.ConnectionChanged, moved.Text);
        Assert.False(StatementRefusalTexts.IsRefusalText(moved.Text));   // an error to run again, not a permission refusal
        Assert.Equal(StatementRefusalTexts.ApplyConnectionChanged, As(_developer, () => _guard.CheckApply("s1", runsOn: "Server=dev;")));

        var onShared = Assert.Single(As(_developer, () => _guard.Check("s1", "DELETE FROM dbo.T;", DatabaseKind.SqlServer, runsOn: Shared))!);
        Assert.Equal(StatementRefusalTexts.NotOnConnection(1, "DELETE", "Sales (prod)", GrantLevels.Read), onShared.Text);
        Assert.Equal(StatementRefusalTexts.ApplyNotPermitted, As(_developer, () => _guard.CheckApply("s1", runsOn: Shared)));
    }

    // ── Apply and AI ───────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public void Apply_needs_grid_edit_and_data_change_on_the_connection()
    {
        Assert.Equal(StatementRefusalTexts.ApplyNotPermitted, As(_analyst, () => _guard.CheckApply("s1")));
        Assert.Equal("Editing data needs the Edit data in the results grid and Run data-change statements permissions on this connection.",
            StatementRefusalTexts.ApplyNotPermitted);
        Assert.Null(As(_developer, () => _guard.CheckApply("s1")));

        _sessions["s1"].GrantLevel = GrantLevels.Read;
        Assert.Equal(StatementRefusalTexts.ApplyNotPermitted, As(_developer, () => _guard.CheckApply("s1")));
        Assert.Null(As(null, () => _guard.CheckApply("s1")));
    }

    [Fact]
    public void Ai_redaction_needs_ai_use()
    {
        var rule = AkmlSql.Engine.Team.Access.TeamAccessMap.Rules[MessageTypes.RedactRequest];

        Assert.Equal(new[] { TeamPermissions.AiUse }, rule.Permissions);
    }

    // ── through ExecuteQueryHandler and ApplyChangesHandler ────────────────────────────────────────────

    private (ExecuteQueryHandler Handler, SessionConnectionRegistry Registry) Handler(DatabaseKind kind)
    {
        var registry = new SessionConnectionRegistry();
        var handler = new ExecuteQueryHandler(registry, new AkmlSql.Engine.Schema.SchemaCacheManager(), kindOf: _ => kind, gate: _guard);
        return (handler, registry);
    }

    private static RpcMessage Execute(string sql, int type = MessageTypes.ExecuteQuery) => new()
    {
        MessageType = type,
        RequestId = 3,
        Payload = MessagePackSerializer.Serialize(new ExecuteQueryRequest { SessionId = "s1", QueryId = "q1", Sql = sql }),
    };

    private const string LookupConnection = "Server=nowhere.invalid;Database=x;Integrated Security=true;Connect Timeout=1";

    private static (string?, string?) Lookup(string _) => (LookupConnection, "x");

    [Theory]
    [InlineData(DatabaseKind.SqlServer)]
    [InlineData(DatabaseKind.PostgreSql)]
    public async Task A_refused_script_runs_nothing_and_answers_one_error_per_refused_statement(DatabaseKind kind)
    {
        var (handler, registry) = Handler(kind);
        var sql = kind == DatabaseKind.SqlServer ? "SELECT 1;\nGO\nUPDATE dbo.T SET a = 1;" : "SELECT 1;\nUPDATE t SET a = 1;";

        var reply = await AsAsync(_analyst, () => handler.HandleAsync(Execute(sql), Lookup, CancellationToken.None));

        var result = MessagePackSerializer.Deserialize<ExecuteQueryResult>(reply!.Payload!);
        Assert.Null(registry.TryGet("s1"));   // no connection was opened: nothing ran
        Assert.Equal(ExecuteStatus.Error, result.Status);
        Assert.Empty(result.ResultSets);
        var error = Assert.Single(result.MessageDetails, m => m.Kind == ExecuteMessageKind.Error);
        if (kind == DatabaseKind.SqlServer)
        {
            Assert.Equal((1, 1), (error.BatchIndex, error.Line));   // batch 1, its line 1 — script line 3
            Assert.Contains(result.Batches, b => b.Index == 1 && b.StartLine == 3 && b.Status == ExecuteStatus.Skipped);
            Assert.Equal("Line 3: UPDATE needs the \"Run data-change statements\" permission. Nothing in the script was run.", error.Text);
        }
        else
        {
            Assert.Equal((0, 2, "42501"), (error.BatchIndex, error.Line, error.SqlState));
            Assert.Equal("Line 2: UPDATE needs the \"Run data-change statements\" permission. Nothing in the script was run.", error.Text);
        }
        Assert.True(StatementRefusalTexts.IsRefusal(result));
    }

    [Fact]
    public async Task Parse_is_not_checked()
    {
        var (handler, _) = Handler(DatabaseKind.PostgreSql);

        var reply = await AsAsync(_analyst, () => handler.HandleAsync(Execute("DROP TABLE t;", MessageTypes.ExecuteParse), Lookup, parseOnly: true, CancellationToken.None));

        var result = MessagePackSerializer.Deserialize<ExecuteQueryResult>(reply!.Payload!);
        Assert.False(StatementRefusalTexts.IsRefusal(result));
        Assert.Empty(_audit.Of(AuditEvents.StatementRefused));
    }

    [Fact]
    public async Task An_apply_without_the_permissions_is_refused_before_it_connects()
    {
        var registry = new SessionConnectionRegistry();
        var apply = new ApplyChangesHandler(registry, gate: _guard);
        var request = new RpcMessage
        {
            MessageType = MessageTypes.ApplyChanges,
            RequestId = 4,
            Payload = MessagePackSerializer.Serialize(new ApplyChangesRequest
            {
                SessionId = "s1",
                ConnectionStamp = ConnectionStamp.Of(DatabaseKind.SqlServer, Lookup("s1").Item1),
                Edits = new[] { new CrudEditDto() },
            }),
        };

        var reply = await AsAsync(_analyst, () => apply.HandleAsync(request, Lookup, CancellationToken.None));

        var result = MessagePackSerializer.Deserialize<ApplyChangesResult>(reply!.Payload!);
        Assert.Equal(StatementRefusalTexts.ApplyNotPermitted, result.ErrorMessage);
        Assert.Null(registry.TryGet("s1"));
    }

    private static async Task<T> AsAsync<T>(string userId, Func<Task<T>> act)
    {
        using (BridgeConnection.Set("sock-" + Guid.NewGuid().ToString("N")))
        {
            BridgeConnection.SetPrincipal(new TeamPrincipal(userId, "sign-in-" + userId));
            BridgeConnection.SetAuthenticated(true);
            return await act();
        }
    }
}
