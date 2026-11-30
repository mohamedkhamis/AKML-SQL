using AkmlSql.Core.Ipc.Messages;
using AkmlSql.Core.Team;
using AkmlSql.Web.Pages.Admin;
using AkmlSql.Web.Services;
using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace AkmlSql.Web.Tests.Team;

public sealed class AdminBackupsPageTests : AdminPageTestBase
{
    private readonly BackupStatusDto _status = new() { Folder = @"C:\Backups", HasPassphrase = true, LastSuccessUtc = DateTimeOffset.UtcNow, NextDueUtc = DateTimeOffset.UtcNow.AddDays(1) };
    public AdminBackupsPageTests()
    {
        Ctx.Services.AddSingleton<INotificationService>(new FakeNotificationService());
        Ctx.Services.AddSingleton<ILibraryService>(new Library.FakeLibrary());
        Team.As("owner", TeamPermissions.All.ToArray());
        Admin.BackupAnswer = _ => new() { Ok = true, Status = _status, Backups = new[] { new BackupFileDto { Name = "test.akmlbackup", SizeBytes = 5 } } };
    }
    private IRenderedComponent<DynamicComponent> Render()
    {
        var type = typeof(AdminUsers).Assembly.GetType("AkmlSql.Web.Pages.Admin.AdminBackups"); Assert.NotNull(type);
        return Ctx.Render<DynamicComponent>(p => p.Add(x => x.Type, type!));
    }
    [Fact]
    public void Typing_a_passphrase_enables_save_without_needing_to_leave_the_field()
    {
        var cut = Render(); cut.Find("[data-testid=admin-backup-passphrase]").Input("a new safe backup phrase");
        Assert.False(cut.Find("[data-testid=admin-backup-passphrase-save]").HasAttribute("disabled"));
    }
    [Fact]
    public void Status_phrase_note_folder_and_manual_backup_use_the_admin_contract_and_clear_the_phrase()
    {
        var cut = Render();
        Assert.Contains("Last success", cut.Find("[data-testid=admin-backup-status]").TextContent);
        Assert.Contains("Without the passphrase, a backup can't be read. Keep it somewhere safe.", cut.Find("[data-testid=admin-backup-passphrase-note]").TextContent);
        cut.Find("[data-testid=admin-backup-passphrase]").Input("a new safe backup phrase");
        cut.Find("[data-testid=admin-backup-passphrase-save]").Click();
        Assert.Equal("a new safe backup phrase", Assert.Single(Admin.BackupRequests, r => r.Action == BackupActions.SetPassphrase).Passphrase);
        Assert.Equal("", cut.Find("[data-testid=admin-backup-passphrase]").GetAttribute("value"));
        cut.Find("[data-testid=admin-backup-folder]").Change(@"D:\Team backups");
        cut.Find("[data-testid=admin-backup-folder-save]").Click();
        Assert.Equal(@"D:\Team backups", Assert.Single(Admin.BackupRequests, r => r.Action == BackupActions.SetFolder).Folder);
        cut.Find("[data-testid=admin-backup-now]").Click(); Assert.Single(Admin.BackupRequests, r => r.Action == BackupActions.BackupNow);
        Assert.Contains("team restore --file", cut.Markup);
    }
    [Fact]
    public void Download_collects_every_chunk_in_order_before_invoking_the_blob_helper()
    {
        var module = Ctx.JSInterop.SetupModule("./js/akml-download.js"); module.SetupVoid("downloadBytes", _ => true).SetVoidResult();
        Admin.BackupAnswer = r => r.Action == BackupActions.Download
            ? new() { Ok = true, Chunk = r.Offset == 0 ? new byte[] { 1, 2, 3 } : new byte[] { 4, 5 }, TotalLength = 5 }
            : new() { Ok = true, Status = _status, Backups = new[] { new BackupFileDto { Name = "test.akmlbackup", SizeBytes = 5 } } };
        var cut = Render(); cut.Find("[data-testid='admin-backup-download-test.akmlbackup']").Click();
        cut.WaitForAssertion(() => Assert.Single(module.Invocations["downloadBytes"]));
        Assert.Equal(new long[] { 0, 3 }, Admin.BackupRequests.Where(r => r.Action == BackupActions.Download).Select(r => r.Offset));
        var call = module.Invocations["downloadBytes"].Single(); Assert.Equal("test.akmlbackup", call.Arguments[0]);
        Assert.Equal(new byte[] { 1, 2, 3, 4, 5 }, Assert.IsType<byte[][]>(call.Arguments[1]).SelectMany(x => x));
    }
    [Fact]
    public void A_short_or_changed_download_shows_an_error_without_saving_a_partial_file()
    {
        Admin.BackupAnswer = r => r.Action == BackupActions.Download ? new() { Ok = true, Chunk = Array.Empty<byte>(), TotalLength = 5 }
            : new() { Ok = true, Status = _status, Backups = new[] { new BackupFileDto { Name = "test.akmlbackup", SizeBytes = 5 } } };
        var cut = Render(); cut.Find("[data-testid='admin-backup-download-test.akmlbackup']").Click();
        cut.WaitForAssertion(() => Assert.Contains("could not be downloaded", cut.Find("[data-testid=admin-backup-message]").TextContent));
        Assert.Empty(Ctx.JSInterop.Invocations["downloadBytes"]);
    }
    [Theory]
    [InlineData(typeof(AdminUsers))]
    [InlineData(typeof(AdminRoles))]
    [InlineData(typeof(AdminConnections))]
    [InlineData(typeof(AdminFolders))]
    [InlineData(typeof(AdminActivity))]
    [InlineData(typeof(AdminSecurity))]
    [InlineData(typeof(AdminTeamMode))]
    public void A_failed_backup_is_visible_on_every_admin_page(Type page)
    {
        _status.LastFailureUtc = DateTimeOffset.UtcNow; _status.LastError = "Backup folder is full.";
        var cut = Ctx.Render<DynamicComponent>(p => p.Add(x => x.Type, page));
        cut.WaitForAssertion(() => Assert.Contains("Backup folder is full.", cut.Find("[data-testid=admin-backup-failed]").TextContent));
    }
    [Fact]
    public void Other_administrators_do_not_request_backup_status_and_non_administrators_cannot_open_backups()
    {
        Team.As("hr", TeamPermissions.UsersManage); Ctx.Render<AdminUsers>(); Assert.Empty(Admin.BackupRequests);
        var cut = Render(); Assert.NotEmpty(cut.FindAll("[data-testid=admin-not-available]")); Assert.Empty(Admin.BackupRequests);
    }
    [Fact]
    public void A_successful_manual_backup_clears_the_banner_on_the_current_page()
    {
        _status.LastFailureUtc = DateTimeOffset.UtcNow; _status.LastError = "Backup folder is full.";
        var cut = Render(); Assert.NotEmpty(cut.FindAll("[data-testid=admin-backup-failed]"));
        _status.LastFailureUtc = null; _status.LastError = null;
        cut.Find("[data-testid=admin-backup-now]").Click(); cut.WaitForAssertion(() => Assert.Empty(cut.FindAll("[data-testid=admin-backup-failed]")));
    }
}
