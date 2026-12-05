using AkmlSql.Core;
using AkmlSql.Core.Ipc.Messages;
using AkmlSql.Core.Team;
using AkmlSql.Engine.Pairing;
using AkmlSql.Engine.PostgreSql;
using AkmlSql.Engine.Server;
using AkmlSql.Engine.Team.Sessions;
using AkmlSql.Engine.Team.Statements;
using AkmlSql.Engine.Tests.Pairing;
using AkmlSql.Engine.Tests.Team;
using Npgsql;
using Xunit;

namespace AkmlSql.Engine.Tests.PostgreSql;

/// <summary>
/// Spec 048 (T118, research R12): a PostgreSQL session whose effective rights are read only opens with
/// <c>default_transaction_read_only=on</c>, so the server refuses a write the statement check cannot see — a volatile
/// function that writes, called from a SELECT. Lifting the setting is an administration statement, refused by the check
/// before it runs. The live part needs <c>AKML_PG_TEST_CONNECTION</c> (scripts/pg-test-server.ps1) and is skipped without it.
/// </summary>
[Collection(BridgeConnectionCollection.Name)]
public sealed class PgReadOnlySessionTests : IDisposable
{
    private readonly TeamTestKit _kit = new();

    public void Dispose() => _kit.Dispose();

    [SkippableFact]
    [Trait("Category", "LivePostgres")]
    public async Task The_server_refuses_a_write_hidden_in_a_select()
    {
        await using var database = await PgTestServer.CreateDatabaseAsync(
            "CREATE TABLE audit_trail (id int);" +
            "CREATE FUNCTION bump() RETURNS int LANGUAGE sql VOLATILE AS $$ INSERT INTO audit_trail VALUES (1) RETURNING id $$;");

        await using (var connection = PgConnectionFactory.Create(PgConnectionFactory.WithReadOnly(database.ConnectionString, readOnly: true)))
        {
            await connection.OpenAsync();
            await using var select = new NpgsqlCommand("SELECT bump();", connection);

            var refused = await Assert.ThrowsAsync<PostgresException>(() => select.ExecuteScalarAsync());

            Assert.Equal(PostgresErrorCodes.ReadOnlySqlTransaction, refused.SqlState);
        }

        // The same function runs on a session that is not read only: the refusal came from the option, not the function.
        await using (var connection = PgConnectionFactory.Create(database.ConnectionString))
        {
            await connection.OpenAsync();
            await using var select = new NpgsqlCommand("SELECT bump();", connection);
            Assert.Equal(1, await select.ExecuteScalarAsync());
        }
    }

    [Theory]
    [InlineData("SET default_transaction_read_only = off;")]
    [InlineData("SET SESSION CHARACTERISTICS AS TRANSACTION READ WRITE;")]
    [InlineData("BEGIN READ WRITE;")]
    [InlineData("RESET ALL;")]
    // The function form of SET, and a function that runs text as SQL, are no way round it (review 2026-12-03, S3).
    [InlineData("SELECT set_config('default_transaction_read_only', 'off', false);")]
    [InlineData("SELECT query_to_xml('select set_config(''default_transaction_read_only'', ''off'', false)', false, false, '');")]
    [InlineData("SELECT count(*) FROM ts_stat('select to_tsvector(set_config(''default_transaction_read_only'', ''off'', false))');")]
    public void Lifting_the_option_is_refused_before_it_runs(string sql)
    {
        var ana = _kit.AddUser("ana", BuiltInRoles.Analyst);
        _kit.SetState(TeamStates.On);
        var guard = new StatementGuard(_kit.Services, _ => new SessionState { SessionId = "s1", Kind = DatabaseKind.PostgreSql });

        IReadOnlyList<StatementRefusal>? refusals;
        using (BridgeConnection.Set("sock-" + Guid.NewGuid().ToString("N")))
        {
            BridgeConnection.SetPrincipal(new TeamPrincipal(ana, "sign-in-ana"));
            BridgeConnection.SetAuthenticated(true);
            refusals = guard.Check("s1", sql, DatabaseKind.PostgreSql);
        }

        var only = Assert.Single(refusals!);
        Assert.Equal(StatementClasses.Admin, only.MissingClass);
        Assert.EndsWith(StatementRefusalTexts.NothingRunSuffix, only.Text);
    }

    /// <summary>
    /// Review 2026-12-03 (S3): the statement check reads the script, not the functions it calls. A function that switches
    /// the session default off is an ordinary SELECT to it. The runner therefore sets the default again before every statement
    /// of a read-only session, so the next statement still starts a read-only transaction.
    /// </summary>
    [SkippableFact]
    [Trait("Category", "LivePostgres")]
    public async Task A_read_only_session_stays_read_only_after_a_function_switches_the_setting_off()
    {
        await using var database = await PgTestServer.CreateDatabaseAsync(
            "CREATE TABLE audit_trail (id int);" +
            "CREATE FUNCTION lift() RETURNS text LANGUAGE sql VOLATILE AS $$ SELECT set_config('default_transaction_read_only', 'off', false) $$;");
        await using var connection = PgConnectionFactory.Create(PgConnectionFactory.WithReadOnly(database.ConnectionString, readOnly: true));
        await connection.OpenAsync();

        var result = await new PgExecuteRunner().RunAsync(connection, "SELECT lift(); INSERT INTO audit_trail VALUES (1);",
            TransactionState.None, maxRows: 100, commandTimeoutSeconds: 30, scriptLimit: TimeSpan.FromMinutes(1), CancellationToken.None);

        var error = Assert.Single(result.MessageDetails, m => m.Kind == ExecuteMessageKind.Error);
        Assert.Contains("read-only transaction", error.Text);
        await using var check = PgConnectionFactory.Create(database.ConnectionString);
        await check.OpenAsync();
        await using var count = new NpgsqlCommand("SELECT count(*) FROM audit_trail;", check);
        Assert.Equal(0L, await count.ExecuteScalarAsync());
    }

    [SkippableFact]
    [Trait("Category", "LivePostgres")]
    public async Task Keeping_a_session_read_only_leaves_a_transaction_block_as_the_user_wrote_it()
    {
        await using var database = await PgTestServer.CreateDatabaseAsync("CREATE TABLE audit_trail (id int);");
        await using var connection = PgConnectionFactory.Create(PgConnectionFactory.WithReadOnly(database.ConnectionString, readOnly: true));
        await connection.OpenAsync();
        var runner = new PgExecuteRunner();

        // SET TRANSACTION must come before any query of the block: the engine's own SET in between is not one.
        var block = await runner.RunAsync(connection,
            "BEGIN; SET TRANSACTION ISOLATION LEVEL REPEATABLE READ; SELECT count(*) FROM audit_trail; COMMIT;",
            TransactionState.None, maxRows: 100, commandTimeoutSeconds: 30, scriptLimit: TimeSpan.FromMinutes(1), CancellationToken.None);
        Assert.DoesNotContain(block.MessageDetails, m => m.Kind == ExecuteMessageKind.Error);

        // An aborted block still reports its own error, and ROLLBACK still ends it.
        var aborted = await runner.RunAsync(connection, "BEGIN; SELECT 1 / 0;",
            TransactionState.None, maxRows: 100, commandTimeoutSeconds: 30, scriptLimit: TimeSpan.FromMinutes(1), CancellationToken.None);
        Assert.Equal((int)TransactionState.Aborted, aborted.TransactionState);
        var rolledBack = await runner.RunAsync(connection, "ROLLBACK; SELECT count(*) FROM audit_trail;",
            TransactionState.Aborted, maxRows: 100, commandTimeoutSeconds: 30, scriptLimit: TimeSpan.FromMinutes(1), CancellationToken.None);
        Assert.DoesNotContain(rolledBack.MessageDetails, m => m.Kind == ExecuteMessageKind.Error);
        Assert.Equal((int)TransactionState.None, rolledBack.TransactionState);
    }

    [Fact]
    public void The_option_is_set_only_by_the_engine_and_comes_off_again()
    {
        const string plain = "Host=pg01;Port=5432;Database=dw;Username=reader;Password=x";

        var readOnly = PgConnectionFactory.WithReadOnly(plain, readOnly: true);

        Assert.True(PgConnectionFactory.IsReadOnly(readOnly));
        Assert.False(PgConnectionFactory.IsReadOnly(PgConnectionFactory.WithReadOnly(readOnly, readOnly: false)));
        // A browser cannot send the option itself.
        Assert.NotNull(PgTargetGuard.Check("Host=pg01;Username=reader;Password=x;Options=-c default_transaction_read_only=off", fromBridge: true));
    }
}
