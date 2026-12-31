using System.Text.Json;
using AkmlSql.Core.Ipc;
using AkmlSql.Core.Ipc.Messages;
using AkmlSql.Core.Team;
using AkmlSql.Web.E2E.Tests.Harness;
using Deque.AxeCore.Commons;
using Deque.AxeCore.Playwright;
using Microsoft.Playwright;
using Xunit;
using Xunit.Abstractions;

namespace AkmlSql.Web.E2E.Tests;

[Collection("Engine served web")]
public sealed class TeamBackupTests(ITestOutputHelper output)
{
    private const string OwnerPassword = "owner violet harbor lamp", Phrase = "backup passphrase long enough", Temporary = "temporary violet lantern", Password = "member river lantern 048";
    [Fact]
    public async Task V25_browser_backup_download_and_offline_CLI_restore_recover_the_team_in_a_second_sandbox()
    {
        using var bundle = new EngineServedBundle();
        await using var source = await SandboxEngine.StartTeamAsync("khamis", OwnerPassword, Phrase, webRoot: bundle.Root);
        await using var admin = await TeamTestClient.SignInAsync(source.Port, "khamis", OwnerPassword);
        var member = await admin.CreateUserAsync("ana", Temporary, BuiltInRoles.Developer);
        await using (var first = await TeamTestClient.SignInAsync(source.Port, "ana", Temporary))
            Assert.True((await first.SendAsync<PasswordChangeRequest,PasswordChangeResponse>(MessageTypes.PasswordChangeRequest,
                new() { CurrentPassword = Temporary, NewPassword = Password })).Ok);
        await using var ana = await TeamTestClient.SignInAsync(source.Port, "ana", Password);
        var role = await admin.SendAsync<RoleAdminRequest,RoleAdminResponse>(MessageTypes.RoleAdminRequest,
            new() { Action = RoleAdminActions.Create, Role = new() { Name = "Backup reviewers", Permissions = new[] { TeamPermissions.ActivityReview } } });
        Assert.True(role.Ok);
        var shared = await admin.SendAsync<SharedConnectionAdminRequest,SharedConnectionAdminResponse>(MessageTypes.SharedConnectionAdminRequest,
            new() { Action = SharedConnectionAdminActions.Create, Connection = new() { Name = "Reports", Server = "sql01", DefaultDatabase = "Sales", Login = "report", AuthMode = SharedConnectionAuthModes.Sql }, NewPassword = "backup SQL secret 048" });
        Assert.True(shared.Ok);
        var connectionId = Assert.Single(shared.Connections).Id;
        Assert.True((await admin.SendAsync<SharedConnectionAdminRequest,SharedConnectionAdminResponse>(MessageTypes.SharedConnectionAdminRequest,
            new() { Action = SharedConnectionAdminActions.SetGrants, ConnectionId = connectionId, Grants = new[] { new ConnectionGrantDto { PrincipalType = PrincipalTypes.User, PrincipalId = member.Id, Level = GrantLevels.Read } } })).Ok);
        var folder = (await admin.SendAsync<LibraryActionRequest,LibraryActionResponse>(MessageTypes.LibraryActionRequest,
            new() { Action = LibraryActions.CreateFolder, Shared = true, Name = "Shared reports" })).Folder!;
        Assert.True((await admin.SendAsync<FolderGrantsRequest,FolderGrantsResponse>(MessageTypes.FolderGrantsRequest,
            new() { Action = "set", FolderId = folder.Id, Grants = new[] { new FolderGrantDto { PrincipalType = PrincipalTypes.User, PrincipalId = member.Id, Access = FolderAccessLevels.View } } })).Ok);
        var sharedQuery = (await admin.SendAsync<LibraryActionRequest,LibraryActionResponse>(MessageTypes.LibraryActionRequest,
            new() { Action = LibraryActions.SaveAs, FolderId = folder.Id, Name = "Shared daily", SqlText = "SELECT 'shared backup 048';" })).Query!;
        var mine = (await ana.SendAsync<LibraryActionRequest,LibraryActionResponse>(MessageTypes.LibraryActionRequest,
            new() { Action = LibraryActions.SaveAs, Name = "Private daily", SqlText = "SELECT 'private backup 048';" })).Query!;
        Assert.True((await ana.SendAsync<HistoryRecordRequest,HistoryRecordResponse>(MessageTypes.HistoryRecord,
            new() { SqlText = "SELECT 'history backup 048';", Server = "sql01", Database = "Sales", SessionKey = "backup-tab" })).Success);
        Assert.True((await ana.SendAsync<PreferencesRequest,PreferencesResponse>(MessageTypes.PreferencesRequest,
            new() { Action = "set", Json = "{\"version\":1,\"sections\":{\"editor\":{\"fontSize\":19}}}" })).Ok);
        var snippet = "{\"metadata\":{\"id\":\"backup-private-048\",\"shortcode\":\"bak048\",\"name\":\"Backup private snippet\",\"dialect\":\"sqlserver\"},\"body\":[\"SELECT 48;\"]}";
        Assert.True((await ana.SendAsync<SnippetSaveRequest,SnippetSaveResponse>(MessageTypes.SnippetSave, new() { SnippetJson = snippet })).Success);
        var large = new byte[5 * 1024 * 1024]; new Random(168).NextBytes(large);
        File.WriteAllBytes(Path.Combine(source.Root, "team", "users", member.Id, "backup-payload.bin"), large);
        await using var browser = await EngineServedBrowser.OpenAsync(source, "/admin/backups");
        await browser.SignInAsync("khamis", OwnerPassword); await browser.DismissFirstSignInNoticeAsync();
        var page = browser.Page;
        await Assertions.Expect(page.GetByTestId("admin-backup-status")).ToBeVisibleAsync(new() { Timeout = 60000 });
        File.Delete(Path.Combine(source.Root, "team", "keys", "backup.key"));
        await page.GetByTestId("admin-backup-now").ClickAsync();
        await Assertions.Expect(page.GetByTestId("admin-backup-failed")).ToBeVisibleAsync();
        await page.GotoAsync(browser.Origin + "/admin/security");
        await Assertions.Expect(page.GetByTestId("admin-backup-failed")).ToBeVisibleAsync();
        await page.GotoAsync(browser.Origin + "/admin/backups");
        await page.GetByTestId("admin-backup-passphrase").FillAsync(Phrase);
        await page.GetByTestId("admin-backup-passphrase-confirm").FillAsync(Phrase);
        await page.GetByTestId("admin-backup-passphrase-save").ClickAsync();
        await Assertions.Expect(page.GetByTestId("admin-backup-passphrase")).ToHaveValueAsync("");
        await Assertions.Expect(page.GetByTestId("admin-backup-failed")).ToBeVisibleAsync();
        var previousAudit = (await admin.SendAsync<AuditSearchRequest,AuditSearchResponse>(MessageTypes.AuditSearchRequest, new() { Limit = 1000 })).Entries;
        var users = (await admin.UsersAsync(new())).Users;
        var roles = (await admin.RolesAsync()).Roles;
        await page.GetByTestId("admin-backup-now").ClickAsync();
        await Assertions.Expect(page.GetByTestId("admin-backup-message")).ToHaveTextAsync("Backup made.", new() { Timeout = 60000 });
        await Assertions.Expect(page.GetByTestId("admin-backup-failed")).ToHaveCountAsync(0);
        var files = (await admin.SendAsync<BackupRequest,BackupResponse>(MessageTypes.BackupRequest, new() { Action = BackupActions.List })).Backups;
        var backup = files.First(f => f.Kind == "manual");
        Assert.True(backup.SizeBytes > 4 * 1024 * 1024);
        var download = await page.RunAndWaitForDownloadAsync(() => page.GetByTestId("admin-backup-download-" + backup.Name).ClickAsync());
        var downloaded = (await download.PathAsync())!;
        Assert.Equal(backup.Name, download.SuggestedFilename);
        Assert.Equal(File.ReadAllBytes(Path.Combine(source.Root, "team", "backups", backup.Name)), File.ReadAllBytes(downloaded));
        await page.EmulateMediaAsync(new() { ReducedMotion = ReducedMotion.Reduce });
        foreach (var theme in new[] { "light", "dark", "high-contrast" })
        {
            await page.EvaluateAsync("async mode => (await import('./js/akml-theme.js')).apply(mode)", theme);
            await page.WaitForFunctionAsync("() => document.getElementById('akml-theme-css').sheet != null");
            var scan = await page.RunAxe(new AxeRunOptions { RunOnly = new RunOnlyOptions { Type = "tag", Values = new() { "wcag2a", "wcag2aa", "best-practice" } } });
            output.WriteLine($"{theme}: Backups, {scan.Violations.Length} axe violations.");
            Assert.True(scan.Violations.Length == 0, string.Join("\n", scan.Violations.Select(v => v.Id + ": " + v.Help + " " + string.Join(";", v.Nodes.Select(n => n.Target.ToString())))));
        }
        await using var destination = await SandboxEngine.StartAsync(webRoot: bundle.Root);
        await destination.StopAsync();
        var restore = await destination.RunTeamToolAsync(Phrase + "\n", "restore", "--file", downloaded, "--yes");
        Assert.True(restore.ExitCode == 0, restore.Output + "\n" + restore.Error);
        Assert.DoesNotContain(Phrase, restore.Output + restore.Error);
        await destination.RestartAsync();
        Assert.Equal(large, File.ReadAllBytes(Path.Combine(destination.Root, "team", "users", member.Id, "backup-payload.bin")));
        await using var restoredOwner = await TeamTestClient.SignInAsync(destination.Port, "khamis", OwnerPassword);
        await using var restoredMember = await TeamTestClient.SignInAsync(destination.Port, "ana", Password);
        Assert.Equal(users.Select(u => u.Id).Order(), (await restoredOwner.UsersAsync(new())).Users.Select(u => u.Id).Order());
        Assert.Equal(roles.Select(r => r.Id).Order(), (await restoredOwner.RolesAsync()).Roles.Select(r => r.Id).Order());
        var restoredGrants = await restoredOwner.SendAsync<SharedConnectionAdminRequest,SharedConnectionAdminResponse>(MessageTypes.SharedConnectionAdminRequest,
            new() { Action = SharedConnectionAdminActions.GetGrants, ConnectionId = connectionId });
        Assert.Equal(member.Id, Assert.Single(restoredGrants.Grants).PrincipalId);
        var restoredFolder = await restoredOwner.SendAsync<FolderGrantsRequest,FolderGrantsResponse>(MessageTypes.FolderGrantsRequest, new() { FolderId = folder.Id });
        Assert.Equal(member.Id, Assert.Single(restoredFolder.Grants).PrincipalId);
        foreach (var query in new[] { mine, sharedQuery })
            Assert.Contains("backup 048", (await restoredMember.SendAsync<LibraryRequest,LibraryResponse>(MessageTypes.LibraryRequest,
                new() { Action = LibraryReadActions.Get, QueryId = query.Id })).Query!.SqlText);
        Assert.Contains((await restoredMember.SendAsync<HistorySearchRequest,HistorySearchResponse>(MessageTypes.HistorySearch, new())).Entries, h => h.SqlText.Contains("history backup 048"));
        Assert.Contains((await restoredMember.SendAsync<SnippetListRequest,SnippetListResponse>(MessageTypes.SnippetList, new())).Snippets, s => s.Shortcode == "bak048");
        Assert.Contains("19", (await restoredMember.SendAsync<PreferencesRequest,PreferencesResponse>(MessageTypes.PreferencesRequest, new())).Json);
        var restoredAudit = (await restoredOwner.SendAsync<AuditSearchRequest,AuditSearchResponse>(MessageTypes.AuditSearchRequest, new() { Limit = 1000 })).Entries;
        foreach (var entry in previousAudit) Assert.Contains(restoredAudit, restored => restored.Id == entry.Id && JsonSerializer.Serialize(restored) == JsonSerializer.Serialize(entry));
        Assert.Equal("backup.restored", restoredAudit.Where(e => e.Id > previousAudit.Max(a => a.Id)).MinBy(e => e.Id)!.Event);
        Assert.Single(restoredAudit, e => e.Event == "backup.restored"); Assert.Single(restoredAudit, e => e.Event == "support.restore");
        await using var restoredBrowser = await EngineServedBrowser.OpenAsync(destination, "/saved-queries");
        await restoredBrowser.SignInAsync("ana", Password); await restoredBrowser.DismissFirstSignInNoticeAsync();
        await Assertions.Expect(restoredBrowser.Page.GetByTestId("library-query-" + mine.Id)).ToBeVisibleAsync(new() { Timeout = 60000 });
        output.WriteLine("V25: byte-identical browser download restored by the real CLI to a second sandbox; accounts, roles, grants, private/shared queries, history, audit, preferences and snippets recovered. Cross-machine secret decryption is covered by RestoreOperationTests with a different protector.");
    }
}
