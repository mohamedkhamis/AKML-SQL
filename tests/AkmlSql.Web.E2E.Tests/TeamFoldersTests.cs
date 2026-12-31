using AkmlSql.Core.Ipc;
using AkmlSql.Core.Ipc.Messages;
using AkmlSql.Core.Team;
using Deque.AxeCore.Commons;
using Deque.AxeCore.Playwright;
using Microsoft.Playwright;
using Xunit;
using Xunit.Abstractions;

namespace AkmlSql.Web.E2E.Tests;

/// <summary>Spec 048 (T136, V21): a viewer copies and runs; two editors conflict; grants and saver names survive.</summary>
[Collection("Engine served web")]
public sealed class TeamFoldersTests(ITestOutputHelper output)
{
    private const string Owner = "khamis";
    private const string OwnerPassword = "owner violet harbor lamp";
    private const string Password = "violet river lantern";
    private const string Temporary = "Temporary7Harbor9";
    private static readonly LocatorAssertionsToBeVisibleOptions Slow = new() { Timeout = 60_000 };

    [Fact]
    public async Task V21_shared_viewers_copy_editors_conflict_and_versions_name_the_saver()
    {
        using var bundle = new EngineServedBundle();
        await using var engine = await SandboxEngine.StartTeamAsync(Owner, OwnerPassword, "backup passphrase long enough", webRoot: bundle.Root);
        await using var admin = await TeamTestClient.SignInAsync(engine.Port, Owner, OwnerPassword);
        var ana = await ReadyAsync(admin, engine, "ana", BuiltInRoles.Analyst);
        var ben = await ReadyAsync(admin, engine, "ben", BuiltInRoles.Developer);
        var root = await admin.SendAsync<LibraryActionRequest, LibraryActionResponse>(MessageTypes.LibraryActionRequest,
            new() { Action = LibraryActions.CreateFolder, Shared = true, Name = "Reports" });
        Assert.True(root.Ok, root.Message);
        var folder = root.Folder!;

        // The real owner grants view to Analyst and edit to ben through the Directory editor.
        await using var ownerBrowser = await EngineServedBrowser.OpenAsync(engine);
        await ownerBrowser.SignInAsync(Owner, OwnerPassword);
        await ownerBrowser.DismissFirstSignInNoticeAsync();
        var owner = ownerBrowser.Page;
        await owner.GotoAsync(ownerBrowser.Origin + "/saved-queries");
        await owner.GetByTestId($"library-folder-{folder.Id}").ClickAsync();
        await owner.GetByTestId("folder-grants").ClickAsync();
        await Assertions.Expect(owner.GetByTestId("folder-grants-editor")).ToBeVisibleAsync(Slow);
        await owner.GetByTestId("folder-grant-principal").SelectOptionAsync("role:analyst");
        await owner.GetByTestId("folder-grant-add").ClickAsync();
        await owner.GetByTestId("folder-grant-principal").SelectOptionAsync("user:" + ben.Id);
        await owner.GetByTestId("folder-grant-add").ClickAsync();
        await owner.GetByTestId("folder-grant-user-" + ben.Id).GetByTestId("folder-grant-access").SelectOptionAsync("edit");
        await owner.GetByTestId("folder-grants-save").ClickAsync();
        await Assertions.Expect(owner.GetByTestId("folder-grants-editor")).ToHaveCountAsync(0);
        string? connectionId = null;
        if (await SandboxEngine.LocalSqlServerAnswersAsync())
        {
            var connection = await admin.SendAsync<SharedConnectionAdminRequest, SharedConnectionAdminResponse>(MessageTypes.SharedConnectionAdminRequest,
                new() { Action = SharedConnectionAdminActions.Create, Connection = new() { Name = "Reports SQL", Kind = ConnectionKinds.SqlServer,
                    Server = "localhost", DefaultDatabase = "tempdb", AuthMode = SharedConnectionAuthModes.EngineWindows } });
            Assert.True(connection.Ok, connection.Message);
            connectionId = Assert.Single(connection.Connections).Id;
            var grants = await admin.SendAsync<SharedConnectionAdminRequest, SharedConnectionAdminResponse>(MessageTypes.SharedConnectionAdminRequest,
                new() { Action = SharedConnectionAdminActions.SetGrants, ConnectionId = connectionId,
                    Grants = new[] { new ConnectionGrantDto { PrincipalId = BuiltInRoles.Analyst, Level = GrantLevels.Read } } });
            Assert.True(grants.Ok, grants.Message);
        }

        var created = await admin.SendAsync<LibraryActionRequest, LibraryActionResponse>(MessageTypes.LibraryActionRequest,
            new() { Action = LibraryActions.SaveAs, FolderId = folder.Id, Name = "Daily revenue", SqlText = "SELECT 'shared first 048' AS v;",
                ConnectionRef = connectionId == null ? null : "shared:" + connectionId, Database = connectionId == null ? null : "tempdb" });
        Assert.True(created.Ok, created.Message);
        var query = created.Query!;

        await using var viewerBrowser = await EngineServedBrowser.OpenAsync(engine);
        await viewerBrowser.SignInAsync("ana", Password);
        await viewerBrowser.DismissFirstSignInNoticeAsync();
        var viewer = viewerBrowser.Page;
        await viewer.GotoAsync(viewerBrowser.Origin + "/saved-queries");
        await viewer.GetByTestId($"library-folder-{folder.Id}").ClickAsync();
        await Assertions.Expect(viewer.GetByTestId("library-readonly-reason")).ToContainTextAsync("view");
        Assert.Equal(0, await viewer.GetByTestId("library-delete").CountAsync());
        Assert.Equal(0, await viewer.GetByTestId("library-new-shared").CountAsync());
        var viewerRow = viewer.GetByTestId($"library-query-{query.Id}");
        await viewerRow.GetByTestId("library-copy").ClickAsync();
        await using var anaClient = await TeamTestClient.SignInAsync(engine.Port, "ana", Password);
        var tree = await anaClient.SendAsync<LibraryRequest, LibraryResponse>(MessageTypes.LibraryRequest, new());
        Assert.Contains(tree.Queries, q => q.Id != query.Id && q.Name.Contains("copy") && q.FolderId != folder.Id);
        await viewerRow.GetByTestId("library-open").ClickAsync();
        await Assertions.Expect(viewer.GetByTestId("doc-name")).ToHaveTextAsync(query.Name);
        await viewerBrowser.TypeInEditorAsync("SELECT 'viewer cannot save 048';");
        await viewer.Keyboard.PressAsync("Control+s");
        // UI test 2026-12-29, LQ-11: the refusal offers to keep the changes in a query of ana's own.
        var refusedSave = viewer.Locator("[data-dialog-id='library-cannot-save']");
        await Assertions.Expect(refusedSave).ToContainTextAsync("only view", new() { Timeout = 30_000 });
        await viewer.GetByTestId("library-cannot-save-cancel").ClickAsync();
        await Assertions.Expect(refusedSave).ToHaveCountAsync(0);
        if (connectionId != null)
        {
            // Opening the saved query already bound this viewer's granted connection and its database.
            await viewerBrowser.TypeInEditorAsync("SELECT 'shared first 048' AS v;");
            await viewer.GetByTestId("execute-button").ClickAsync();
            await Assertions.Expect(viewer.Locator("[data-testid='results-pane'] [data-testid='results-cell-0-0']"))
                .ToHaveTextAsync("shared first 048", new() { Timeout = 60_000 });
            output.WriteLine("V21: the viewer also ran the query through a read-only shared SQL Server connection (tempdb).");
        }
        else output.WriteLine("V21 run variant not run: no local SQL Server answered; folder and save checks still ran.");

        await using var editorBrowser = await EngineServedBrowser.OpenAsync(engine);
        await editorBrowser.SignInAsync("ben", Password);
        await editorBrowser.DismissFirstSignInNoticeAsync();
        var editor = editorBrowser.Page;
        await editor.GotoAsync(editorBrowser.Origin + "/saved-queries");
        await editor.GetByTestId($"library-folder-{folder.Id}").ClickAsync();
        await editor.GetByTestId($"library-query-{query.Id}").GetByTestId("library-open").ClickAsync();
        await Assertions.Expect(editor.GetByTestId("doc-name")).ToHaveTextAsync(query.Name);
        await editorBrowser.TypeInEditorAsync("SELECT 'ben newest 048';");
        Assert.True((await admin.SendAsync<LibraryActionRequest, LibraryActionResponse>(MessageTypes.LibraryActionRequest,
            new() { Action = LibraryActions.Save, QueryId = query.Id, BaseVersion = 1, SqlText = "SELECT 'owner intervening 048';" })).Ok);
        await editor.Keyboard.PressAsync("Control+s");
        await Assertions.Expect(editor.GetByTestId("library-conflict-dialog")).ToBeVisibleAsync(Slow);
        await Assertions.Expect(editor.GetByTestId("library-conflict-cancel")).ToBeFocusedAsync();
        await editor.GetByTestId("library-conflict-newest").ClickAsync();
        await Assertions.Expect(editor.GetByTestId("doc-modified")).ToHaveCountAsync(0, new() { Timeout = 30_000 });
        await editor.GetByTestId("nav-saved").ClickAsync();
        await editor.GetByTestId($"library-folder-{folder.Id}").ClickAsync();
        await editor.GetByTestId($"library-query-{query.Id}").GetByTestId("library-versions").ClickAsync();
        await Assertions.Expect(editor.GetByTestId("library-version-3")).ToContainTextAsync("ben");
        await Assertions.Expect(editor.GetByTestId("library-version-2")).ToContainTextAsync(Owner);
        var versions = await anaClient.SendAsync<LibraryRequest, LibraryResponse>(MessageTypes.LibraryRequest,
            new() { Action = LibraryReadActions.GetVersion, QueryId = query.Id, Version = 2 });
        Assert.Contains("owner intervening", Assert.Single(versions.Versions).SqlText);
        output.WriteLine("V21: role view + user edit, viewer copy and refused save, editor conflict and preserved saver names passed.");
    }

    [Fact]
    public async Task Shared_folder_pages_and_grant_dialog_are_keyboard_operable_and_axe_clean_in_three_themes()
    {
        using var bundle = new EngineServedBundle();
        await using var engine = await SandboxEngine.StartTeamAsync(Owner, OwnerPassword, "backup passphrase long enough", webRoot: bundle.Root);
        await using var admin = await TeamTestClient.SignInAsync(engine.Port, Owner, OwnerPassword);
        var root = await admin.SendAsync<LibraryActionRequest, LibraryActionResponse>(MessageTypes.LibraryActionRequest,
            new() { Action = LibraryActions.CreateFolder, Shared = true, Name = "Reports" });
        Assert.True(root.Ok, root.Message);
        var saved = await admin.SendAsync<LibraryActionRequest, LibraryActionResponse>(MessageTypes.LibraryActionRequest,
            new() { Action = LibraryActions.SaveAs, FolderId = root.Folder!.Id, Name = "Revenue", SqlText = "SELECT 1;" });
        Assert.True(saved.Ok, saved.Message);
        await using var session = await EngineServedBrowser.OpenAsync(engine);
        await session.Page.EmulateMediaAsync(new() { ReducedMotion = ReducedMotion.Reduce });
        await session.SignInAsync(Owner, OwnerPassword);
        await session.DismissFirstSignInNoticeAsync();
        var page = session.Page;
        var options = new AxeRunOptions { RunOnly = new RunOnlyOptions { Type = "tag", Values = new List<string> { "wcag2a", "wcag2aa", "best-practice" } } };
        foreach (var theme in new[] { "Light", "Dark", "HighContrast" })
        {
            await ShellPolishTests.NavigateAsync(page, "settings/general");
            await page.Locator("#setting-theme-control").SelectOptionAsync(theme);
            await page.GetByTestId("nav-saved").ClickAsync();
            await Assertions.Expect(page.GetByTestId("library-tree")).ToBeVisibleAsync(Slow);
            await page.GetByTestId("library-folder-" + root.Folder!.Id).ClickAsync();
            await page.GetByTestId("library-query-" + saved.Query!.Id).GetByTestId("library-select").ClickAsync();
            await ScanAsync("Saved queries");
            await page.GetByTestId("nav-admin").ClickAsync();
            await page.GetByTestId("admin-nav-folders").ClickAsync();
            await Assertions.Expect(page.GetByTestId("admin-folders")).ToBeVisibleAsync(Slow);
            await Assertions.Expect(page.GetByTestId("admin-folder-row-" + root.Folder!.Id)).ToContainTextAsync("Reports");
            await ScanAsync("Administration / Shared folders");
            await page.GetByTestId("admin-folder-access").ClickAsync();
            await Assertions.Expect(page.GetByTestId("folder-grants-cancel")).ToBeFocusedAsync();
            await Assertions.Expect(page.GetByTestId("folder-grants-save")).ToBeEnabledAsync();   // after the list was read (AD-6)
            await ScanAsync("Who has access");
            await page.Keyboard.PressAsync("Tab");
            await Assertions.Expect(page.GetByTestId("folder-grants-save")).ToBeFocusedAsync();
            await page.Keyboard.PressAsync("Tab");
            await Assertions.Expect(page.GetByTestId("folder-grant-principal")).ToBeFocusedAsync();
            await page.Keyboard.PressAsync("Escape");
            await Assertions.Expect(page.GetByTestId("folder-grants-editor")).ToHaveCountAsync(0);
            await Assertions.Expect(page.GetByTestId("admin-folder-access")).ToBeFocusedAsync();

            async Task ScanAsync(string surface)
            {
                var result = await page.RunAxe(options);
                output.WriteLine($"{theme}, {surface}: {result.Violations.Length} axe violations.");
                Assert.True(result.Violations.Length == 0, string.Join("\n", result.Violations.Select(v => $"{theme}, {surface}: {v.Id} {v.Help} {string.Join(" ; ", v.Nodes.Select(n => $"{n.Target}: {n.Any?.FirstOrDefault()?.Message}"))}")));
            }
        }
    }

    private static async Task<UserDto> ReadyAsync(TeamTestClient admin, SandboxEngine engine, string name, string role)
    {
        var user = await admin.CreateUserAsync(name, Temporary, role);
        await using var self = await TeamTestClient.SignInAsync(engine.Port, name, Temporary);
        var changed = await self.SendAsync<PasswordChangeRequest, PasswordChangeResponse>(MessageTypes.PasswordChangeRequest,
            new() { CurrentPassword = Temporary, NewPassword = Password });
        Assert.True(changed.Ok, string.Join(" ", changed.Problems));
        return user;
    }
}
