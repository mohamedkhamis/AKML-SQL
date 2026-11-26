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
