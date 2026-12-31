using System.Text;
using AkmlSql.Core.Ipc;
using AkmlSql.Core.Ipc.Messages;
using AkmlSql.Core.Team;
using Microsoft.Playwright;
using Xunit;
using Xunit.Abstractions;

namespace AkmlSql.Web.E2E.Tests;

/// <summary>
/// Spec 048 (T077, quickstart V12–V13): each user's saved-queries library in a real browser, against a sandbox engine with
/// Team mode on that also serves the page. V12: ana saves a query, edits and saves it back from the linked tab, compares two
/// versions, restores one, deletes and restores it, and imports three files. V13: ben sees none of it and the engine answers
/// notFound for ana's query; the owner reviews ana's library read-only. Needs Debug builds of AkmlSql.Web and AkmlSql.Engine.
/// </summary>
[Collection("Engine served web")]
public sealed class TeamLibraryTests(ITestOutputHelper output)
{
    private const string Owner = "khamis";
    private const string OwnerPassword = "owner violet harbor lamp";
    private const string Passphrase = "backup passphrase long enough";
    private const string Temporary = "Temporary7Harbor9";
    private const string UserPassword = "violet river lantern";   // contains neither "ana" nor "ben"

    private static readonly LocatorAssertionsToBeVisibleOptions Slow = new() { Timeout = 60_000 };

    [Fact]
    public async Task V12_a_user_saves_edits_compares_restores_deletes_and_imports_and_the_tab_saves_back()
    {
        using var bundle = new EngineServedBundle();
        await using var engine = await SandboxEngine.StartTeamAsync(Owner, OwnerPassword, Passphrase, webRoot: bundle.Root);
        await using (var admin = await TeamTestClient.SignInAsync(engine.Port, Owner, OwnerPassword))
            await ReadyUserAsync(admin, engine, "ana");
        await using var session = await EngineServedBrowser.OpenAsync(engine);
        await session.SignInAsync("ana", UserPassword);
        await session.DismissFirstSignInNoticeAsync();
        var page = session.Page;

        // Save to Saved queries (Ctrl+K, Ctrl+Q): the dialog starts from the tab's name; the tab is linked after.
        await session.TypeInEditorAsync("SELECT 'first 048' AS v;");
        await page.Keyboard.PressAsync("Control+k");
        await page.Keyboard.PressAsync("Control+q");
        await Assertions.Expect(page.GetByTestId("library-save-dialog")).ToBeVisibleAsync(Slow);
        await Assertions.Expect(page.GetByTestId("library-save-name")).ToHaveValueAsync("SQLQuery1");
        await page.GetByTestId("library-save-name").FillAsync("Daily orders");
        await page.GetByTestId("library-save-description").FillAsync("For the morning check");
        await page.GetByTestId("library-save-confirm").ClickAsync();
        await Assertions.Expect(page.GetByTestId("doc-name")).ToHaveTextAsync("Daily orders", new() { Timeout = 30_000 });
        await Assertions.Expect(page.GetByTestId("doc-library")).ToBeVisibleAsync();
        await Assertions.Expect(page.GetByTestId("status-notice")).ToContainTextAsync("Saved Daily orders to Saved queries.");

        // Ctrl+S on the linked tab saves back to the query: version 2, no download.
        await session.TypeInEditorAsync("SELECT 'second 048' AS v;");
        await Assertions.Expect(page.GetByTestId("doc-modified")).ToBeVisibleAsync();
        await page.Keyboard.PressAsync("Control+s");
        await Assertions.Expect(page.GetByTestId("doc-modified")).ToHaveCountAsync(0, new() { Timeout = 30_000 });

        await using var ana = await TeamTestClient.SignInAsync(engine.Port, "ana", UserPassword);
        var tree = await ana.SendAsync<LibraryRequest, LibraryResponse>(MessageTypes.LibraryRequest, new LibraryRequest { Action = LibraryReadActions.Tree });
        var saved = Assert.Single(tree.Queries);
        var root = tree.Folders.Single(f => f.ParentId == null).Id;
        Assert.Equal(2, saved.Version);
        Assert.Equal("Daily orders", saved.Name);

        // Versions: compare 1 and 2 side by side, then restore 1 as the newest (version 3).
        await page.GetByTestId("nav-saved").ClickAsync();
        var row = page.GetByTestId($"library-query-{saved.Id}");
        await Assertions.Expect(row).ToBeVisibleAsync(Slow);
        await row.GetByTestId("library-versions").ClickAsync();
        await Assertions.Expect(page.GetByTestId("library-versions-dialog")).ToBeVisibleAsync(Slow);
        await page.GetByTestId("library-version-pick-1").CheckAsync();
        await page.GetByTestId("library-version-pick-2").CheckAsync();
        await page.GetByTestId("library-versions-compare").ClickAsync();
        var compare = page.GetByTestId("library-versions-compare-view");
        await Assertions.Expect(compare.GetByTestId("text-compare-left")).ToContainTextAsync("first 048");
        await Assertions.Expect(compare.GetByTestId("text-compare-right")).ToContainTextAsync("second 048");
        await page.GetByTestId("library-versions-back").ClickAsync();
        await page.GetByTestId("library-version-pick-2").UncheckAsync();
        await page.GetByTestId("library-versions-restore").ClickAsync();
        await Assertions.Expect(page.GetByTestId("library-versions-dialog")).ToHaveCountAsync(0, new() { Timeout = 30_000 });
        var restored = (await ana.SendAsync<LibraryRequest, LibraryResponse>(MessageTypes.LibraryRequest,
            new LibraryRequest { Action = LibraryReadActions.Get, QueryId = saved.Id })).Query!;
        Assert.Equal(3, restored.Version);
        Assert.Contains("first 048", restored.SqlText);

        // Delete moves it to Recently deleted; Restore brings it back.
        await row.GetByTestId("library-delete").ClickAsync();
        await Assertions.Expect(row).ToHaveCountAsync(0, new() { Timeout = 30_000 });
        await page.GetByTestId("library-node-deleted").ClickAsync();
        await Assertions.Expect(page.GetByTestId("library-deleted-note")).ToContainTextAsync("removed for good after 30 days");
        await page.GetByTestId($"library-query-{saved.Id}").GetByTestId("library-restore").ClickAsync();
        await page.GetByTestId($"library-folder-{root}").ClickAsync();
        await Assertions.Expect(row).ToBeVisibleAsync(Slow);

        // Import three .sql files into My queries.
        await page.GetByTestId("library-import-input").SetInputFilesAsync(new[]
        {
            File("monthly.sql", "SELECT 'monthly 048';"),
            File("stock.sql", "SELECT 'stock 048';"),
            File("returns.sql", "SELECT 'returns 048';"),
        });
        await Assertions.Expect(page.GetByTestId("toast").Filter(new() { HasTextString = "Imported 3 to My queries." })).ToBeVisibleAsync(Slow);
        await Assertions.Expect(page.Locator("[data-testid^='library-query-']")).ToHaveCountAsync(4, new() { Timeout = 30_000 });

        // Search finds an imported query by its text; Open puts it in a linked tab on the editor.
        await page.GetByTestId("library-search").FillAsync("stock");
        var hit = page.Locator("[data-testid^='library-query-']").Filter(new() { HasTextString = "stock" });
        await Assertions.Expect(hit).ToHaveCountAsync(1, new() { Timeout = 30_000 });
        await hit.GetByTestId("library-open").ClickAsync();
        await Assertions.Expect(page.GetByTestId("doc-name")).ToHaveTextAsync("stock", new() { Timeout = 30_000 });
        await Assertions.Expect(page.GetByTestId("doc-library")).ToBeVisibleAsync();
        output.WriteLine("V12: save, save back, compare, restore, delete, restore, import and open passed.");
    }

    [Fact]
    public async Task V13_another_user_sees_nothing_and_the_owner_reviews_read_only()
    {
        using var bundle = new EngineServedBundle();
        await using var engine = await SandboxEngine.StartTeamAsync(Owner, OwnerPassword, Passphrase, webRoot: bundle.Root);
        await using (var admin = await TeamTestClient.SignInAsync(engine.Port, Owner, OwnerPassword))
        {
            await ReadyUserAsync(admin, engine, "ana");
            await ReadyUserAsync(admin, engine, "ben");
        }
        await using var ana = await TeamTestClient.SignInAsync(engine.Port, "ana", UserPassword);
        var anas = (await ana.SendAsync<LibraryActionRequest, LibraryActionResponse>(MessageTypes.LibraryActionRequest,
            new LibraryActionRequest { Action = LibraryActions.SaveAs, Name = "Ana's margins", SqlText = "SELECT 'private to ana 048';", Kind = ConnectionKinds.SqlServer })).Query!;

        // ben: the search finds nothing, and ana's query by its id does not exist for him.
        await using (var benBrowser = await EngineServedBrowser.OpenAsync(engine))
        {
            await benBrowser.SignInAsync("ben", UserPassword);
            await benBrowser.DismissFirstSignInNoticeAsync();
            await benBrowser.Page.GotoAsync(benBrowser.Origin + "/saved-queries");
            await Assertions.Expect(benBrowser.Page.GetByTestId("library-tree")).ToBeVisibleAsync(Slow);
            await Assertions.Expect(benBrowser.Page.GetByTestId("library-admin-notice")).ToContainTextAsync("Administrators can view your private saved queries.");
            Assert.Equal(0, await benBrowser.Page.GetByTestId("library-review-user").CountAsync());
            await benBrowser.Page.GetByTestId("library-search").FillAsync("private");
            await Assertions.Expect(benBrowser.Page.GetByTestId("library-empty")).ToContainTextAsync("No saved query matches", Slow2);
            Assert.Equal(0, await benBrowser.Page.GetByTestId($"library-query-{anas.Id}").CountAsync());
        }
        await using (var ben = await TeamTestClient.SignInAsync(engine.Port, "ben", UserPassword))
        {
            var get = await ben.SendAsync<LibraryRequest, LibraryResponse>(MessageTypes.LibraryRequest, new LibraryRequest { Action = LibraryReadActions.Get, QueryId = anas.Id });
            Assert.False(get.Ok);
            Assert.Null(get.Query);
            var delete = await ben.SendAsync<LibraryActionRequest, LibraryActionResponse>(MessageTypes.LibraryActionRequest,
                new LibraryActionRequest { Action = LibraryActions.Delete, QueryId = anas.Id });
            Assert.Equal(LibraryStatuses.NotFound, delete.Status);
        }

        // The owner (activity.review) picks ana and reads her library, read-only.
        await using var owner = await EngineServedBrowser.OpenAsync(engine);
        await owner.SignInAsync(Owner, OwnerPassword);
        await owner.DismissFirstSignInNoticeAsync();
        var page = owner.Page;
        await page.GotoAsync(owner.Origin + "/saved-queries");
        await Assertions.Expect(page.GetByTestId("library-review-user")).ToBeVisibleAsync(Slow);
        Assert.Equal(0, await page.GetByTestId("library-admin-notice").CountAsync());
        var anaId = ana.Account!.UserId;
        await page.GetByTestId("library-review-user").SelectOptionAsync(anaId);
        await Assertions.Expect(page.GetByTestId("library-review-banner")).ToContainTextAsync("read-only", Slow2);
        var row = page.GetByTestId($"library-query-{anas.Id}");
        await Assertions.Expect(row).ToBeVisibleAsync(Slow);
        Assert.Equal(0, await row.GetByTestId("library-delete").CountAsync());
        Assert.Equal(0, await page.GetByTestId("library-new-folder").CountAsync());
        await row.GetByTestId("library-select").ClickAsync();
        await Assertions.Expect(page.GetByTestId("library-preview")).ToContainTextAsync("private to ana 048");

        // The engine keeps it read-only for the owner too.
        await using var ownerClient = await TeamTestClient.SignInAsync(engine.Port, Owner, OwnerPassword);
        var write = await ownerClient.SendAsync<LibraryActionRequest, LibraryActionResponse>(MessageTypes.LibraryActionRequest,
            new LibraryActionRequest { Action = LibraryActions.Delete, QueryId = anas.Id });
        Assert.Equal(LibraryStatuses.NotFound, write.Status);
        output.WriteLine("V13: ben sees nothing (notFound); the owner reviews ana's library read-only. The review.query audit entry is stored from US7 (NullAuditLog until then).");
    }

    private static readonly LocatorAssertionsToContainTextOptions Slow2 = new() { Timeout = 30_000 };

    private static FilePayload File(string name, string text) =>
        new() { Name = name, MimeType = "application/sql", Buffer = Encoding.UTF8.GetBytes(text) };

    /// <summary>A Developer who has already chosen <see cref="UserPassword"/>, so the browser asks for no password change.</summary>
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
