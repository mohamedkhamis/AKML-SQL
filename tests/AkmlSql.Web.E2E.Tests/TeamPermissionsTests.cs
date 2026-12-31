using AkmlSql.Core.Ipc;
using AkmlSql.Core.Ipc.Messages;
using AkmlSql.Core.Team;
using Microsoft.Playwright;
using Xunit;
using Xunit.Abstractions;

namespace AkmlSql.Web.E2E.Tests;

/// <summary>
/// Spec 048 (T102, quickstart V15–V17, FR-021–FR-025): roles decide what runs, against the local SQL Server. ana is an
/// Analyst (plus a custom role holding connections.personal, so she connects with her own login now and after US5).
/// V15: a script whose third statement is an UPDATE runs nothing, and Messages names line 3 and the permission. V16: a
/// procedure call is refused, runs once a custom role with run procedures is added, and a GRANT is still refused. V17: a
/// role change while she is signed in applies to her next action, and the AI button goes and comes back without a reload.
/// Skips without a SQL Server on localhost:1433. Needs Debug builds of AkmlSql.Web and AkmlSql.Engine.
/// </summary>
[Collection("Engine served web")]
public sealed class TeamPermissionsTests(ITestOutputHelper output)
{
    private const string Owner = "khamis";
    private const string OwnerPassword = "owner violet harbor lamp";
    private const string Passphrase = "backup passphrase long enough";
    private const string Temporary = "Temporary7Harbor9";
    private const string UserPassword = "violet river lantern";

    private static readonly LocatorAssertionsToContainTextOptions Within = new() { Timeout = 60_000 };

    [SkippableFact]
    public async Task V15_to_V17_roles_decide_what_runs_and_a_change_applies_without_signing_in_again()
    {
        Skip.IfNot(await SandboxEngine.LocalSqlServerAnswersAsync(), "No local SQL Server answering on localhost:1433.");
        using var bundle = new EngineServedBundle();
        await using var engine = await SandboxEngine.StartTeamAsync(Owner, OwnerPassword, Passphrase, webRoot: bundle.Root);
        await using var admin = await TeamTestClient.SignInAsync(engine.Port, Owner, OwnerPassword);
        var personal = await CreateRoleAsync(admin, "Personal connections", TeamPermissions.ConnectionsPersonal);
        var ana = await ReadyUserAsync(admin, engine, "ana", BuiltInRoles.Analyst, personal);

        await using var session = await EngineServedBrowser.OpenAsync(engine);
        await session.SignInAsync("ana", UserPassword);
        await session.DismissFirstSignInNoticeAsync();
        var page = session.Page;
        await WebAppFixture.ConnectAsync(page, "tempdb");

        // V15: nothing in the script runs; Messages lists line 3.
        await RunAsync(session, "SELECT 1 AS a;\nSELECT 2 AS b;\nUPDATE dbo.NoSuchTable SET x = 1;");
        await ExpectRefusalAsync(page, "Line 3: UPDATE needs the \"Run data-change statements\" permission.");
        Assert.Equal(0, await page.Locator("[data-testid='results-pane'] [data-testid='results-cell-0-0']").CountAsync());
        output.WriteLine("V15: the UPDATE on line 3 refused; nothing ran.");

        // V16: a procedure is refused, then runs with a custom role, while a GRANT stays refused as administration.
        await RunAsync(session, "EXEC dbo.MonthlyReport;");
        await ExpectRefusalAsync(page, "Line 1: EXEC needs the \"Run procedures\" permission.");
        var reporting = await CreateRoleAsync(admin, "Reporting", TeamPermissions.RunRead, TeamPermissions.RunProcedures, TeamPermissions.AiUse);
        await SetRolesAsync(admin, ana.Id, BuiltInRoles.Analyst, personal, reporting);
        await RunAsync(session, "EXEC sp_who;");
        await Assertions.Expect(page.Locator("[data-testid='results-pane'] [data-testid='results-cell-0-0']")).ToBeVisibleAsync(new() { Timeout = 60_000 });
        await Assertions.Expect(page.GetByTestId("status-outcome")).Not.ToContainTextAsync("Not run: permission");
        await RunAsync(session, "GRANT SELECT ON SCHEMA::dbo TO public;");
        await ExpectRefusalAsync(page, "Line 1: GRANT needs the \"Run administration statements\" permission.");
        output.WriteLine("V16: EXEC refused, then ran with run procedures; GRANT refused.");

        // V17: taking ai.use away hides the AI button without a reload; giving it back shows it again.
        await Assertions.Expect(page.GetByTestId("ai-button")).ToBeVisibleAsync(new() { Timeout = 30_000 });
        var noAi = await CreateRoleAsync(admin, "Read only, no AI", TeamPermissions.RunRead);
        await SetRolesAsync(admin, ana.Id, noAi, personal);
        await Assertions.Expect(page.GetByTestId("ai-button")).ToHaveCountAsync(0, new() { Timeout = 30_000 });
        await RunAsync(session, "EXEC sp_who;");
        await ExpectRefusalAsync(page, "Line 1: EXEC needs the \"Run procedures\" permission.");
        await SetRolesAsync(admin, ana.Id, BuiltInRoles.Analyst, personal);
        await Assertions.Expect(page.GetByTestId("ai-button")).ToBeVisibleAsync(new() { Timeout = 30_000 });
        output.WriteLine("V17: role changes applied to the next action; the AI button went and came back without a reload.");
    }

    private static async Task RunAsync(EngineServedBrowser session, string sql)
    {
        await session.TypeInEditorAsync(sql);
        await session.Page.GetByTestId("execute-button").ClickAsync();
    }

    private static async Task ExpectRefusalAsync(IPage page, string text)
    {
        await Assertions.Expect(page.GetByTestId("status-outcome")).ToContainTextAsync("Not run: permission", Within);
        await Assertions.Expect(page.GetByTestId("results-tab-messages")).ToHaveAttributeAsync("aria-selected", "true");
        var messages = page.Locator("[data-testid='results-pane'] [data-testid='messages-list']");
        await Assertions.Expect(messages).ToContainTextAsync(text, Within);
        // UI test 2026-12-29, GR-16: said once, above the list.
        await Assertions.Expect(messages.GetByTestId("messages-refusal-summary"))
            .ToHaveTextAsync("Nothing in the script was run. An administrator can change your access.", new() { Timeout = Within.Timeout });
    }

    private static async Task<string> CreateRoleAsync(TeamTestClient admin, string name, params string[] permissions)
    {
        var reply = await admin.SendAsync<RoleAdminRequest, RoleAdminResponse>(MessageTypes.RoleAdminRequest,
            new RoleAdminRequest { Action = RoleAdminActions.Create, Role = new RoleDto { Name = name, Permissions = permissions } });
        Assert.True(reply.Ok, reply.Message);
        return reply.Roles.Single().Id;
    }

    private static async Task SetRolesAsync(TeamTestClient admin, string userId, params string[] roles)
    {
        var current = (await admin.UsersAsync(new UserAdminRequest { Action = UserAdminActions.Get, UserId = userId })).Users.Single();
        var reply = await admin.UsersAsync(new UserAdminRequest
        {
            Action = UserAdminActions.Update, UserId = userId,
            User = new UserEditDto { Username = current.Username, DisplayName = current.DisplayName, RoleIds = roles, RowVersion = current.RowVersion },
        });
        Assert.True(reply.Ok, string.Join(" ", reply.Problems));
    }

    private static async Task<UserDto> ReadyUserAsync(TeamTestClient admin, SandboxEngine engine, string username, params string[] roles)
    {
        var user = await admin.CreateUserAsync(username, Temporary, roles);
        await using var self = await TeamTestClient.SignInAsync(engine.Port, username, Temporary);
        var changed = await self.SendAsync<PasswordChangeRequest, PasswordChangeResponse>(MessageTypes.PasswordChangeRequest,
            new PasswordChangeRequest { CurrentPassword = Temporary, NewPassword = UserPassword });
        Assert.True(changed.Ok, string.Join(" ", changed.Problems));
        return user;
    }
}
