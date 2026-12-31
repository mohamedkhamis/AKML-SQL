using AkmlSql.Core.Ipc;
using AkmlSql.Core.Ipc.Messages;
using AkmlSql.Core.Team;
using Microsoft.Playwright;
using Xunit;
using Xunit.Abstractions;

namespace AkmlSql.Web.E2E.Tests;

/// <summary>
/// Spec 048 (T089, quickstart V14, FR-042–FR-045): each user's history is their own. ana and ben run statements in two
/// browser contexts against the local SQL Server; each History page lists only their own, with the notice for
/// non-administrators; the owner picks ana and reads her history read-only. Skips without a SQL Server on localhost:1433.
/// Needs Debug builds of AkmlSql.Web and AkmlSql.Engine.
/// </summary>
[Collection("Engine served web")]
public sealed class TeamHistoryTests(ITestOutputHelper output)
{
    private const string Owner = "khamis";
    private const string OwnerPassword = "owner violet harbor lamp";
    private const string Passphrase = "backup passphrase long enough";
    private const string Temporary = "Temporary7Harbor9";
    private const string UserPassword = "violet river lantern";

    private static readonly LocatorAssertionsToBeVisibleOptions Slow = new() { Timeout = 60_000 };

    [SkippableFact]
    public async Task V14_each_user_sees_only_their_own_history_and_the_owner_reviews_it_read_only()
    {
        Skip.IfNot(await SandboxEngine.LocalSqlServerAnswersAsync(), "No local SQL Server answering on localhost:1433.");
        using var bundle = new EngineServedBundle();
        await using var engine = await SandboxEngine.StartTeamAsync(Owner, OwnerPassword, Passphrase, webRoot: bundle.Root);
        string anaId;
        await using (var admin = await TeamTestClient.SignInAsync(engine.Port, Owner, OwnerPassword))
        {
            anaId = (await ReadyUserAsync(admin, engine, "ana")).Id;
            await ReadyUserAsync(admin, engine, "ben");
        }

        await using var ana = await EngineServedBrowser.OpenAsync(engine);
        await using var ben = await EngineServedBrowser.OpenAsync(engine);
        await RunAsAsync(ana, "ana", "SELECT 'ana v14' AS who;");
        await RunAsAsync(ben, "ben", "SELECT 'ben v14' AS who;");

        // Each History page lists only its user's run, under the notice for non-administrators.
        await ExpectOnlyAsync(ana, "ana v14", "ben v14");
        await ExpectOnlyAsync(ben, "ben v14", "ana v14");
        await Assertions.Expect(ben.Page.GetByTestId("history-admin-notice")).ToContainTextAsync("Administrators can view your query history.");
        Assert.Equal(0, await ben.Page.GetByTestId("history-user").CountAsync());

        // The owner reviews ana's history: her run, read-only.
        await using var owner = await EngineServedBrowser.OpenAsync(engine);
        await owner.SignInAsync(Owner, OwnerPassword);
        await owner.DismissFirstSignInNoticeAsync();
        await owner.Page.GotoAsync(owner.Origin + "/history");
        var picker = owner.Page.GetByTestId("history-user");
        await Assertions.Expect(picker).ToBeVisibleAsync(Slow);
        Assert.Equal(0, await owner.Page.GetByTestId("history-admin-notice").CountAsync());
        await Assertions.Expect(picker.Locator($"option[value='{anaId}']")).ToHaveCountAsync(1, new() { Timeout = 30_000 });
        await picker.SelectOptionAsync(anaId);
        await Assertions.Expect(owner.Page.GetByTestId("history-review-banner")).ToContainTextAsync("read-only", new() { Timeout = 30_000 });
        var rows = owner.Page.GetByTestId("history-row");
        await Assertions.Expect(rows.Filter(new() { HasTextString = "ana v14" })).ToHaveCountAsync(1, new() { Timeout = 30_000 });
        await Assertions.Expect(rows.Filter(new() { HasTextString = "ben v14" })).ToHaveCountAsync(0);
        Assert.Equal(0, await owner.Page.GetByTestId("history-row-favorite").CountAsync());
        await rows.Filter(new() { HasTextString = "ana v14" }).First.ClickAsync();
        await Assertions.Expect(owner.Page.GetByTestId("history-preview")).ToContainTextAsync("ana v14", new() { Timeout = 30_000 });
        Assert.Equal(0, await owner.Page.GetByTestId("history-delete").CountAsync());
        await Assertions.Expect(owner.Page.GetByTestId("history-open")).ToBeVisibleAsync();

        // The engine refuses ben a review, whatever his browser sends.
        await using var benClient = await TeamTestClient.SignInAsync(engine.Port, "ben", UserPassword);
        var refused = await benClient.SendAsync<HistorySearchRequest, HistorySearchResponse>(MessageTypes.HistorySearch,
            new HistorySearchRequest { Limit = 10, ForUserId = anaId });
        Assert.False(refused.Success);
        Assert.Empty(refused.Entries);
        output.WriteLine("V14: ana and ben see only their own runs; the owner reviews ana's read-only; ben's review is refused.");
    }

    private static async Task RunAsAsync(EngineServedBrowser session, string username, string sql)
    {
        await session.SignInAsync(username, UserPassword);
        await session.DismissFirstSignInNoticeAsync();
        await WebAppFixture.ConnectAsync(session.Page, "tempdb");
        await session.TypeInEditorAsync(sql);
        await session.Page.GetByTestId("execute-button").ClickAsync();
        await Assertions.Expect(session.Page.Locator("[data-testid='results-pane'] [data-testid='results-cell-0-0']"))
            .ToContainTextAsync(sql.Split('\'')[1], new() { Timeout = 60_000 });
    }

    private static async Task ExpectOnlyAsync(EngineServedBrowser session, string mine, string theirs)
    {
        await session.Page.GetByTestId("nav-history").ClickAsync();
        var rows = session.Page.GetByTestId("history-row");
        await Assertions.Expect(rows.Filter(new() { HasTextString = mine })).ToHaveCountAsync(1, new() { Timeout = 30_000 });
        await Assertions.Expect(rows.Filter(new() { HasTextString = theirs })).ToHaveCountAsync(0);
    }

    private static async Task<UserDto> ReadyUserAsync(TeamTestClient admin, SandboxEngine engine, string username)
    {
        var user = await admin.CreateUserAsync(username, Temporary, BuiltInRoles.Developer);
        await using var self = await TeamTestClient.SignInAsync(engine.Port, username, Temporary);
        var changed = await self.SendAsync<PasswordChangeRequest, PasswordChangeResponse>(MessageTypes.PasswordChangeRequest,
            new PasswordChangeRequest { CurrentPassword = Temporary, NewPassword = UserPassword });
        Assert.True(changed.Ok, string.Join(" ", changed.Problems));
        return user;
    }
}
