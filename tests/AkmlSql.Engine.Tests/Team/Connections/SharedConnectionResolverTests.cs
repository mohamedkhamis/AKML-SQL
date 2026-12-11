using AkmlSql.Core;
using AkmlSql.Core.Ipc.Messages;
using AkmlSql.Core.Team;
using AkmlSql.Engine.PostgreSql;
using AkmlSql.Engine.Team.Connections;
using Microsoft.Data.SqlClient;
using Npgsql;
using Xunit;

namespace AkmlSql.Engine.Tests.Team.Connections;

/// <summary>
/// Spec 048 (T114, authorization.md §7, research R12, R13): a shared connection for a user. The grant may come through a role
/// or the user, the most generous level wins, and no grant gives the refusal text (an unknown id reads the same). The
/// allowed databases hold. The engine builds the string from the definition and ignores any browser string; the engine's
/// Windows account gives Integrated Security and the engine-account flag; a read-only PostgreSQL session gets the server
/// option.
/// </summary>
public sealed class SharedConnectionResolverTests : IDisposable
{
    private readonly TeamTestKit _kit = new();
    private readonly string _ana;
    private readonly string _dev;

    public SharedConnectionResolverTests()
    {
        _ana = _kit.AddUser("ana", BuiltInRoles.Analyst);
        _dev = _kit.AddUser("dev", BuiltInRoles.Developer);
    }

    public void Dispose() => _kit.Dispose();

    private TeamConnections Connections => _kit.Services.Connections;

    private string Create(SharedConnectionDto dto, string? password = "Shared-Password-7d1f")
    {
        var created = Connections.Shared.Create(dto, password);
        Assert.True(created.Ok, created.Message);
        return created.Connection!.Id;
    }

    private void Grant(string connectionId, params (string Type, string Id, string Level)[] grants) =>
        Assert.True(Connections.Shared.SetGrants(connectionId,
            grants.Select(g => new ConnectionGrantDto { PrincipalType = g.Type, PrincipalId = g.Id, Level = g.Level })).Ok);

    private static SharedConnectionDto Postgres() => new()
    {
        Name = "Warehouse", Kind = ConnectionKinds.PostgreSql, Server = "pg01", Port = 5433, DefaultDatabase = "dw",
        AuthMode = SharedConnectionAuthModes.Sql, Login = "dw_reader",
    };

    [Fact]
    public void A_grant_through_a_role_resolves_with_its_level()
    {
        var id = Create(SharedConnectionStoreTests.Sales());
        Grant(id, (PrincipalTypes.Role, BuiltInRoles.Analyst, GrantLevels.Read));

        var target = Connections.Resolver.Resolve(_ana, id, null).Target!;

        Assert.Equal(GrantLevels.Read, target.GrantLevel);
        Assert.Equal(id, target.SharedConnectionId);
        Assert.Equal("Sales", target.Database);
        Assert.Equal("Sales (prod)", target.ConnectionName);
    }

    [Fact]
    public void The_most_generous_of_a_role_grant_and_a_user_grant_wins()
    {
        var id = Create(SharedConnectionStoreTests.Sales());
        Grant(id, (PrincipalTypes.Role, BuiltInRoles.Analyst, GrantLevels.Read), (PrincipalTypes.User, _ana, GrantLevels.Full));

        Assert.Equal(GrantLevels.Full, Connections.Resolver.Resolve(_ana, id, null).Target!.GrantLevel);
    }

    [Fact]
    public void No_grant_and_an_unknown_id_give_the_same_refusal()
    {
        var id = Create(SharedConnectionStoreTests.Sales());
        Grant(id, (PrincipalTypes.Role, BuiltInRoles.Analyst, GrantLevels.Read));

        Assert.Equal(ConnectionTexts.NotGranted, Connections.Resolver.Resolve(_dev, id, null).Refusal);
        Assert.Equal(ConnectionTexts.NotGranted, Connections.Resolver.Resolve(_ana, "no-such-id", null).Refusal);
    }

    [Fact]
    public void Postgres_allowed_databases_preserve_and_match_exact_case()
    {
        var dto = Postgres();
        dto.AllowedDatabases = new[] { "dw", "DW" };
        var id = Create(dto);
        Grant(id, (PrincipalTypes.User, _ana, GrantLevels.Read));
        Assert.Equal(new[] { "dw", "DW" }, Connections.Shared.Get(id)!.AllowedDatabases);
        Assert.Equal("DW", Connections.Resolver.Resolve(_ana, id, "DW").Target!.Database);
        Assert.NotNull(Connections.Resolver.Resolve(_ana, id, "Dw").Refusal);
    }

    [Fact]
    public void Only_an_allowed_database_is_opened()
    {
        var id = Create(SharedConnectionStoreTests.Sales());
        Grant(id, (PrincipalTypes.User, _ana, GrantLevels.Read));

        Assert.Equal("SalesArchive", Connections.Resolver.Resolve(_ana, id, "salesarchive").Target!.Database);
        Assert.Equal("Sales (prod) is limited to Sales, SalesArchive; HR is not one of them.",
            Connections.Resolver.Resolve(_ana, id, "HR").Refusal);
    }

    [Fact]
    public void The_string_is_built_from_the_definition_and_a_browser_string_is_ignored()
    {
        var id = Create(SharedConnectionStoreTests.Sales());
        Grant(id, (PrincipalTypes.User, _ana, GrantLevels.Read));
        var request = new TeamConnectRequest("Server=evil.example;User ID=sa;Password=guess", DatabaseKind.SqlServer, null, id, null, null);

        var target = Connections.Decide(_ana, request, null, onServer: false, callerResolved: false).Target!;

        var b = new SqlConnectionStringBuilder(target.ConnectionString);
        Assert.Equal("sql01", b.DataSource);
        Assert.Equal("reporting", b.UserID);
        Assert.Equal("Shared-Password-7d1f", b.Password);
        Assert.Equal("Sales", b.InitialCatalog);
        Assert.False(b.IntegratedSecurity);
        Assert.False(target.EngineAccount);
    }

    [Fact]
    public void The_engine_windows_account_gives_integrated_security_and_the_engine_account_flag()
    {
        var dto = SharedConnectionStoreTests.Sales();
        dto.AuthMode = SharedConnectionAuthModes.EngineWindows;
        var id = Create(dto, password: null);
        Grant(id, (PrincipalTypes.User, _ana, GrantLevels.Read));

        var target = Connections.Resolver.Resolve(_ana, id, "SalesArchive").Target!;

        Assert.True(new SqlConnectionStringBuilder(target.ConnectionString).IntegratedSecurity);
        Assert.True(target.EngineAccount);
        Assert.True(EngineAccountConnections.IsEngineAccount(target.ConnectionString));
        // A database switch keeps it the engine's.
        var moved = new SqlConnectionStringBuilder(target.ConnectionString) { InitialCatalog = "Sales" }.ConnectionString;
        Assert.True(EngineAccountConnections.IsEngineAccount(moved));
        // The same server with Windows authentication typed by hand is not.
        Assert.False(EngineAccountConnections.IsEngineAccount("Data Source=sql01;Initial Catalog=Sales;Integrated Security=True"));
    }

    /// <summary>Code review of PR #262: the registry was keyed by the server alone and never cleared, so any marked string to
    /// that server stayed "the engine's account" after the connection moved to a SQL login, was deleted, or Team mode went off.</summary>
    [Fact]
    public void Only_the_exact_string_counts_and_only_while_its_connection_uses_the_engine_account()
    {
        var dto = SharedConnectionStoreTests.Sales();
        dto.AuthMode = SharedConnectionAuthModes.EngineWindows;
        dto.Server = "sql-move-" + Guid.NewGuid().ToString("N")[..6];   // the registry is process-wide: a server of its own
        var id = Create(dto, password: null);
        Grant(id, (PrincipalTypes.User, _ana, GrantLevels.Read));
        var built = Connections.Resolver.Resolve(_ana, id, "Sales").Target!.ConnectionString;
        Assert.True(EngineAccountConnections.IsEngineAccount(built));

        // The same server and marker with another option is not a string the engine built.
        var other = new SqlConnectionStringBuilder(built) { Encrypt = SqlConnectionEncryptOption.Optional }.ConnectionString;
        Assert.False(EngineAccountConnections.IsEngineAccount(other));

        // Moved to a SQL login: its strings are forgotten.
        var stored = Connections.Shared.Get(id)!.ToDto();
        stored.AuthMode = SharedConnectionAuthModes.Sql;
        stored.Login = "report_reader";
        Assert.True(Connections.Shared.Update(stored, "Shared-Password-7d1f").Ok);
        Assert.False(EngineAccountConnections.IsEngineAccount(built));
    }

    [Fact]
    public void A_deleted_connection_forgets_its_strings()
    {
        var dto = SharedConnectionStoreTests.Sales();
        dto.AuthMode = SharedConnectionAuthModes.EngineWindows;
        dto.Server = "sql-delete-" + Guid.NewGuid().ToString("N")[..6];
        var id = Create(dto, password: null);
        Grant(id, (PrincipalTypes.User, _ana, GrantLevels.Read));
        var built = Connections.Resolver.Resolve(_ana, id, "Sales").Target!.ConnectionString;
        Assert.True(EngineAccountConnections.IsEngineAccount(built));

        Assert.True(Connections.Shared.Delete(id).Ok);

        Assert.False(EngineAccountConnections.IsEngineAccount(built));
    }

    [Theory]
    [InlineData(GrantLevels.Read, "dev", true)]
    [InlineData(GrantLevels.ReadWrite, "dev", false)]
    [InlineData(GrantLevels.Full, "ana", true)]   // an analyst can only read, whatever the grant
    public void A_read_only_postgres_session_opens_read_only(string level, string who, bool readOnly)
    {
        var id = Create(Postgres());
        var userId = who == "dev" ? _dev : _ana;
        Grant(id, (PrincipalTypes.User, userId, level));

        var target = Connections.Resolver.Resolve(userId, id, null).Target!;

        var b = new NpgsqlConnectionStringBuilder(target.ConnectionString);
        Assert.Equal(("pg01", 5433, "dw", "dw_reader"), (b.Host, b.Port, b.Database, b.Username));
        Assert.Equal(readOnly ? PgConnectionFactory.ReadOnlyOption : null, b.Options);
        Assert.Equal(DatabaseKind.PostgreSql, target.Kind);
    }

    [Fact]
    public async Task An_administrator_test_uses_the_stored_password_and_reports_whether_the_login_can_write()
    {
        var id = Create(SharedConnectionStoreTests.Sales());
        string? opened = null;
        Connections.Resolver.Probe = (cs, kind, _, _) => { opened = cs; return Task.FromResult(new ConnectionProbe("SQL Server 16.0", true)); };

        var dto = Connections.Shared.Get(id)!.ToDto();
        var test = await Connections.Resolver.TestAsync(dto, newPassword: null, CancellationToken.None);

        Assert.True(test.Ok);
        Assert.True(test.LoginCanWrite);
        Assert.Equal("Shared-Password-7d1f", new SqlConnectionStringBuilder(opened).Password);

        var replaced = await Connections.Resolver.TestAsync(dto, newPassword: "typed instead", CancellationToken.None);
        Assert.True(replaced.Ok);
        Assert.Equal("typed instead", new SqlConnectionStringBuilder(opened).Password);
    }

    [Theory]
    [InlineData(true, LoginWriteScopes.Database, LoginWriteScopes.Database)]
    [InlineData(true, LoginWriteScopes.Objects, LoginWriteScopes.Objects)]
    [InlineData(false, LoginWriteScopes.Objects, null)]
    [InlineData(null, null, null)]
    public async Task A_test_reports_where_the_login_can_write_and_says_unknown_as_null(bool? canWrite, string? probed, string? reported)
    {
        // Live QA 2026-12-02 (QA-05): a login granted UPDATE on one table read as "can't write" with a database-only check.
        var id = Create(SharedConnectionStoreTests.Sales());
        Connections.Resolver.Probe = (_, _, _, _) => Task.FromResult(new ConnectionProbe("SQL Server 16.0", canWrite, probed));

        var test = await Connections.Resolver.TestAsync(Connections.Shared.Get(id)!.ToDto(), newPassword: null, CancellationToken.None);

        Assert.True(test.Ok);
        Assert.Equal(canWrite, test.LoginCanWrite);
        Assert.Equal(reported, test.LoginWriteScope);
    }

    [Fact]
    public void The_object_check_reads_tables_and_views_through_has_perms_by_name_without_scalar_name_lookups()
    {
        var sql = SharedConnectionResolver.LoginCanWriteObjectsQuery;

        Assert.Contains("o.type IN ('U', 'V')", sql);
        Assert.Contains("o.is_ms_shipped = 0", sql);
        Assert.Contains("JOIN sys.schemas", sql);
        foreach (var permission in new[] { "INSERT", "UPDATE", "DELETE", "ALTER" })
            Assert.Contains($"HAS_PERMS_BY_NAME(q.name, N'OBJECT', N'{permission}')", sql);
        Assert.DoesNotContain("OBJECT_NAME(", sql);
        Assert.DoesNotContain("OBJECT_SCHEMA_NAME(", sql);
    }

    [Fact]
    public void A_server_that_cannot_be_reached_is_said_first_and_other_failures_keep_the_drivers_words()
    {
        // Live QA cycle 2 (L2): the unreachable-host test showed only SqlClient's long provider sentence.
        var unreachable = SharedConnectionResolver.TestFailureText(new System.Net.Sockets.SocketException(11001), "no-such-host");
        Assert.StartsWith("Can't reach no-such-host. Check the server name and port, and that it accepts connections from the AKML server. (", unreachable);

        Assert.Equal("Login failed for user 'reader'.",
            SharedConnectionResolver.TestFailureText(new InvalidOperationException("Login failed for user 'reader'."), "localhost"));
    }
}
