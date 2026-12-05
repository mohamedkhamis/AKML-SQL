using System.Text;
using AkmlSql.Core;
using AkmlSql.Core.Ipc;
using AkmlSql.Core.Ipc.Messages;
using AkmlSql.Core.Team;
using AkmlSql.Web.E2E.Tests.Harness;
using Microsoft.Playwright;
using Xunit;
using Xunit.Abstractions;

namespace AkmlSql.Web.E2E.Tests;

/// <summary>
/// Spec 048 (T120, quickstart V18–V20, FR-027–FR-032, SC-006): shared connections in a real browser on an engine-served page.
/// V18: the administrator shares a PostgreSQL connection with a SQL login (on the throwaway server of
/// scripts/pg-test-server.ps1); ana connects to it from "Shared with you" and runs a query as that login — and neither any
/// WebSocket frame nor anything in IndexedDB holds its password. With a local SQL Server, a connection on the AKML server's
/// Windows account is shared too and runs. V19: the grant is taken away while she is connected, and within 5 seconds the tab
/// says so. V20: with every browser counted as remote, Windows authentication of one's own is refused in the dialog and by
/// the engine with the FR-032 text. Needs Debug builds of AkmlSql.Web and AkmlSql.Engine; V18/V19 skip without
/// AKML_PG_TEST_CONNECTION.
/// </summary>
[Collection("Engine served web")]
public sealed class TeamConnectionsTests(ITestOutputHelper output)
{
    private const string Owner = "khamis";
    private const string OwnerPassword = "owner violet harbor lamp";
    private const string Passphrase = "backup passphrase long enough";
    private const string Temporary = "Temporary7Harbor9";
    private const string UserPassword = "violet river lantern";

    private static readonly LocatorAssertionsToBeVisibleOptions Slow = new() { Timeout = 60_000 };

    [SkippableFact]
    public async Task V18_and_V19_a_shared_connection_keeps_its_password_on_the_server_and_a_revoked_grant_disconnects_at_once()
    {
        var pg = PgWebSession.Configured();
        Skip.If(pg is null, "No PostgreSQL test server: set AKML_PG_TEST_CONNECTION (see scripts/pg-test-server.ps1).");
        var (host, port, adminUser, adminPassword) = pg!.Value;
        Skip.IfNot(await PgWebSession.ServerAnswersAsync(host, port), $"No PostgreSQL server answering on {host}:{port}.");

        using var bundle = new EngineServedBundle();
        await using var engine = await SandboxEngine.StartTeamAsync(Owner, OwnerPassword, Passphrase, webRoot: bundle.Root);
        await using var admin = await TeamTestClient.SignInAsync(engine.Port, Owner, OwnerPassword);

        // A login whose password exists only here and in the engine's vault.
        var suffix = Guid.NewGuid().ToString("N")[..10];
        var role = "akml_v18_" + suffix;
        var secret = "V18-Shared-" + suffix + "-Secret";
        await admin.NotifyAsync(MessageTypes.ConnectionChanged, new ConnectionInfo
        {
            SessionId = "setup-" + suffix, Kind = (int)DatabaseKind.PostgreSql, DatabaseName = "postgres",
            ConnectionString = $"Host={host};Port={port};Database=postgres;Username={adminUser};Password={adminPassword}",
        });
        var created = await RunAsync(admin, "setup-" + suffix, $"CREATE ROLE {role} LOGIN PASSWORD '{secret}';");
        Assert.True(created.Status == ExecuteStatus.Ok, string.Join(" ", created.MessageDetails.Select(m => m.Text)));

        var warehouse = await CreateSharedAsync(admin, new SharedConnectionDto
        {
            Name = "Warehouse", Kind = ConnectionKinds.PostgreSql, Server = host, Port = port, DefaultDatabase = "postgres",
            AuthMode = SharedConnectionAuthModes.Sql, Login = role,
        }, secret);
        await GrantAsync(admin, warehouse, (PrincipalTypes.Role, BuiltInRoles.Analyst, GrantLevels.Read));
        string? localSql = null;
        if (await SandboxEngine.LocalSqlServerAnswersAsync())
        {
            localSql = await CreateSharedAsync(admin, new SharedConnectionDto
            {
                Name = "Local SQL", Kind = ConnectionKinds.SqlServer, Server = "localhost", DefaultDatabase = "tempdb",
                AuthMode = SharedConnectionAuthModes.EngineWindows,
            }, null);
            await GrantAsync(admin, localSql, (PrincipalTypes.Role, BuiltInRoles.Analyst, GrantLevels.Read));
        }
        await ReadyUserAsync(admin, engine, "ana", BuiltInRoles.Analyst);

        await using var session = await EngineServedBrowser.OpenAsync(engine);
        var page = session.Page;
        var frames = new List<byte[]>();
        page.WebSocket += (_, ws) =>
        {
            ws.FrameSent += (_, f) => { lock (frames) frames.Add(f.Binary ?? Encoding.UTF8.GetBytes(f.Text ?? string.Empty)); };
            ws.FrameReceived += (_, f) => { lock (frames) frames.Add(f.Binary ?? Encoding.UTF8.GetBytes(f.Text ?? string.Empty)); };
        };
        await session.SignInAsync("ana", UserPassword);
        await session.DismissFirstSignInNoticeAsync();

        // V18: from "Shared with you", no credential fields, and the query runs as the shared login.
        await ConnectSharedAsync(page, warehouse);
        await session.TypeInEditorAsync("SELECT current_user AS who;");
        await page.GetByTestId("execute-button").ClickAsync();
        await Assertions.Expect(page.Locator("[data-testid='results-pane'] [data-testid='results-cell-0-0']")).ToHaveTextAsync(role, new() { Timeout = 60_000 });
        output.WriteLine($"V18: ana ran a query as {role} through the shared connection Warehouse.");

        if (localSql != null)
        {
            await ConnectSharedAsync(page, localSql);
            await session.TypeInEditorAsync("SELECT DB_NAME() AS db;");
            await page.GetByTestId("execute-button").ClickAsync();
            await Assertions.Expect(page.Locator("[data-testid='results-pane'] [data-testid='results-cell-0-0']")).ToHaveTextAsync("tempdb", new() { Timeout = 60_000 });
            output.WriteLine("V18: the shared SQL Server connection on the server's Windows account ran too.");
            await ConnectSharedAsync(page, warehouse);
        }

        var needle = Encoding.UTF8.GetBytes(secret);
        lock (frames)
        {
            Assert.NotEmpty(frames);
            Assert.DoesNotContain(frames, f => Contains(f, needle));
        }
        var stored = await page.EvaluateAsync<string>(DumpIndexedDb);
        Assert.DoesNotContain(secret, stored, StringComparison.Ordinal);
        output.WriteLine($"V18: {frames.Count} WebSocket frames and {stored.Length} characters of IndexedDB checked; the password is in none.");

        // V19: the grant goes; within 5 seconds the tab is disconnected and says why.
        var started = DateTime.UtcNow;
        await GrantAsync(admin, warehouse);
        await Assertions.Expect(page.GetByTestId("toast").Filter(new() { HasText = "Your access to Warehouse was removed." }))
            .ToBeVisibleAsync(new() { Timeout = 5_000 });
        var took = DateTime.UtcNow - started;
        await Assertions.Expect(page.GetByTestId("status-connection")).Not.ToContainTextAsync(host, new() { Timeout = 5_000 });
        output.WriteLine($"V19: the revoked tab said so after {took.TotalMilliseconds:F0} ms.");

        // The login goes with the test.
        await RunAsync(admin, "setup-" + suffix, $"DROP ROLE IF EXISTS {role};");
    }

    [Fact]
    public async Task V20_windows_authentication_of_ones_own_from_another_computer_is_refused()
    {
        using var bundle = new EngineServedBundle();
        await using var engine = await SandboxEngine.StartTeamAsync(Owner, OwnerPassword, Passphrase, remote: true, webRoot: bundle.Root);
        await using var admin = await TeamTestClient.SignInAsync(engine.Port, Owner, OwnerPassword);
        await ReadyUserAsync(admin, engine, "dev", BuiltInRoles.Developer);

        // The engine refuses it, whatever the browser shows.
        await using (var dev = await TeamTestClient.SignInAsync(engine.Port, "dev", UserPassword))
        {
            var reply = await dev.SendAsync<TestSqlConnectionRequest, TestSqlConnectionResponse>(MessageTypes.TestSqlConnection,
                new TestSqlConnectionRequest { ConnectionString = "Data Source=localhost;Initial Catalog=master;Integrated Security=True" });
            Assert.False(reply.Ok);
            Assert.Equal(WindowsFromAnotherComputer, reply.ErrorMessage);
        }

        // And the dialog does not offer it.
        await using var session = await EngineServedBrowser.OpenAsync(engine);
        var page = session.Page;
        await session.SignInAsync("dev", UserPassword);
        await session.DismissFirstSignInNoticeAsync();
        await page.ClickAsync("[data-testid='status-connection']");
        await page.WaitForSelectorAsync("[data-testid='connection-manager']");
        await page.GetByTestId("conn-new-btn").ClickAsync();
        await Assertions.Expect(page.GetByTestId("conn-auth-windows")).ToBeDisabledAsync();
        await Assertions.Expect(page.GetByTestId("conn-auth-windows-refused")).ToHaveTextAsync(WindowsFromAnotherComputer);
        output.WriteLine("V20: refused by the engine and not offered by the dialog, with the FR-032 text.");
    }

    private const string WindowsFromAnotherComputer =
        "Windows authentication from another computer is available only through a connection your administrator shares.";

    /// <summary>Every record of every IndexedDB database of the page, as text.</summary>
    private const string DumpIndexedDb = @"async () => {
        const out = [];
        for (const info of await indexedDB.databases()) {
            const db = await new Promise((ok, fail) => { const r = indexedDB.open(info.name); r.onsuccess = () => ok(r.result); r.onerror = () => fail(r.error); });
            for (const name of Array.from(db.objectStoreNames)) {
                const all = await new Promise((ok, fail) => { const r = db.transaction(name, 'readonly').objectStore(name).getAll(); r.onsuccess = () => ok(r.result); r.onerror = () => fail(r.error); });
                out.push(info.name + '/' + name + ':' + JSON.stringify(all));
            }
            db.close();
        }
        return out.join('\n');
    }";

    private static bool Contains(byte[] haystack, byte[] needle) =>
        Enumerable.Range(0, Math.Max(0, haystack.Length - needle.Length + 1)).Any(i => haystack.AsSpan(i, needle.Length).SequenceEqual(needle));

    private static async Task ConnectSharedAsync(IPage page, string sharedId)
    {
        await page.ClickAsync("[data-testid='status-connection']");
        await page.WaitForSelectorAsync("[data-testid='connection-manager']");
        await page.GetByTestId($"conn-shared-{sharedId}").ClickAsync();
        await Assertions.Expect(page.GetByTestId("conn-shared-pane")).ToBeVisibleAsync(Slow);
        Assert.Equal(0, await page.GetByTestId("conn-password-input").CountAsync());
        await page.GetByTestId("conn-connect-btn").ClickAsync();
        var closed = page.GetByTestId("connection-manager");
        for (var i = 0; i < 120 && await closed.CountAsync() > 0; i++)
        {
            if (await page.GetByTestId("dialog").CountAsync() > 0)
                throw new Xunit.Sdk.XunitException("A dialog asked: " + await page.GetByTestId("dialog").InnerTextAsync());
            await Task.Delay(250);
        }
        if (await closed.CountAsync() > 0)
        {
            var message = await page.GetByTestId("conn-message").CountAsync() > 0 ? await page.GetByTestId("conn-message").InnerTextAsync() : "(no message)";
            throw new Xunit.Sdk.XunitException($"The connect to {sharedId} did not close the dialog: {message}");
        }
    }

    /// <summary>Runs <paramref name="sql"/>; a connect notification may still be on its way, so "no connection" is asked again.</summary>
    private static async Task<ExecuteQueryResult> RunAsync(TeamTestClient client, string sessionId, string sql)
    {
        for (var attempt = 0; ; attempt++)
        {
            var result = await client.SendAsync<ExecuteQueryRequest, ExecuteQueryResult>(MessageTypes.ExecuteQuery,
                new ExecuteQueryRequest { SessionId = sessionId, QueryId = Guid.NewGuid().ToString("N"), Sql = sql });
            if (result.Status != ExecuteStatus.NoConnection || attempt == 20) return result;
            await Task.Delay(250);
        }
    }

    private static async Task<string> CreateSharedAsync(TeamTestClient admin, SharedConnectionDto connection, string? password)
    {
        var reply = await admin.SendAsync<SharedConnectionAdminRequest, SharedConnectionAdminResponse>(MessageTypes.SharedConnectionAdminRequest,
            new SharedConnectionAdminRequest { Action = SharedConnectionAdminActions.Create, Connection = connection, NewPassword = password });
        Assert.True(reply.Ok, reply.Message ?? string.Join(" ", reply.Problems));
        return reply.Connections.Single().Id;
    }

    private static async Task GrantAsync(TeamTestClient admin, string connectionId, params (string Type, string Id, string Level)[] grants)
    {
        var reply = await admin.SendAsync<SharedConnectionAdminRequest, SharedConnectionAdminResponse>(MessageTypes.SharedConnectionAdminRequest,
            new SharedConnectionAdminRequest
            {
                Action = SharedConnectionAdminActions.SetGrants, ConnectionId = connectionId,
                Grants = grants.Select(g => new ConnectionGrantDto { PrincipalType = g.Type, PrincipalId = g.Id, Level = g.Level }).ToArray(),
            });
        Assert.True(reply.Ok, reply.Message ?? string.Join(" ", reply.Problems));
    }

    private static async Task ReadyUserAsync(TeamTestClient admin, SandboxEngine engine, string username, params string[] roles)
    {
        await admin.CreateUserAsync(username, Temporary, roles);
        await using var self = await TeamTestClient.SignInAsync(engine.Port, username, Temporary);
        var changed = await self.SendAsync<PasswordChangeRequest, PasswordChangeResponse>(MessageTypes.PasswordChangeRequest,
            new PasswordChangeRequest { CurrentPassword = Temporary, NewPassword = UserPassword });
        Assert.True(changed.Ok, string.Join(" ", changed.Problems));
    }
}
