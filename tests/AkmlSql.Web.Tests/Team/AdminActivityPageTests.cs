using AkmlSql.Core.Ipc.Messages;
using AkmlSql.Core.Team;
using AkmlSql.Web.Services;
using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace AkmlSql.Web.Tests.Team;

public sealed class AdminActivityPageTests : AdminPageTestBase
{
    private readonly Downloads _downloads = new();
    public AdminActivityPageTests()
    {
        Team.As("owner", TeamPermissions.All.ToArray());
        Ctx.Services.AddSingleton<IFileDownloader>(_downloads);
        Admin.DirectoryUsers = new[] { new DirectoryUserDto { Id = "gone", Username = "ana", IsDeleted = true } };
        Admin.AuditAnswer = r => new() { SnapshotId = 321, Total = 201, Entries = Enumerable.Range(r.Offset + 1, Math.Min(100, 201 - r.Offset)).Select(Entry).ToArray() };
    }
    private static AuditEntryDto Entry(int id) => new() { Id = id, UserId = "gone", Username = "ana", Event = "statement.run", Outcome = "succeeded", StatementText = "SELECT 'audit needle';", Details = "{\"rows\":1}" };
    private IRenderedComponent<DynamicComponent> Render()
    {
        var type = typeof(AkmlSql.Web.Pages.Admin.AdminUsers).Assembly.GetType("AkmlSql.Web.Pages.Admin.AdminActivity");
        Assert.NotNull(type);
        return Ctx.Render<DynamicComponent>(p => p.Add(x => x.Type, type!));
    }
    [Fact]
    public void Filters_paging_details_and_deleted_labels_use_server_data()
    {
        var cut = Render();
        Assert.Contains(true, Admin.DirectoryIncludeDeleted);
        Assert.Contains("ana (deleted account)", cut.Markup);
        cut.Find("[data-testid=audit-text]").Change("needle");
        cut.Find("[data-testid='audit-event-statement.run']").Change(true);
        Assert.Equal("Statement run", cut.Find("[data-testid=audit-events]").TextContent.Trim());
        cut.Find("[data-testid=audit-user]").Change("gone");
        cut.Find("[data-testid=audit-connection]").Change("Reports");
        cut.Find("[data-testid=audit-filter]").Click();
        var r = Admin.AuditRequests.Last();
        Assert.Equal(("needle", "gone", "Reports"), (r.Text, r.UserId, r.ConnectionName));
        Assert.Equal(new[] { "statement.run" }, r.Events);
        var serve = Admin.AuditAnswer!;
        Admin.AuditAnswer = _ => new() { Message = "Temporarily unavailable." };
        cut.Find("[data-testid=audit-next]").Click();
        Assert.Contains("Temporarily unavailable.", cut.Markup);
        Assert.True(cut.Find("[data-testid=audit-previous]").HasAttribute("disabled"));
        Admin.AuditAnswer = serve;
        cut.Find("[data-testid=audit-next]").Click();
        Assert.Equal(100, Admin.AuditRequests.Last().Offset);
        Assert.Equal(321L, Admin.AuditRequests.Last().SnapshotId);
        cut.Find("[data-testid=audit-detail-101]").Click();
        Assert.Contains("SELECT 'audit needle';", cut.Find("[data-testid=audit-detail-content-101]").TextContent);
        cut.Find("[data-testid=audit-previous]").Click();
        Assert.Equal(321L, Admin.AuditRequests.Last().SnapshotId);
        cut.Find("[data-testid=audit-filter]").Click();
        Assert.Null(Admin.AuditRequests.Last().SnapshotId);
    }
    [Fact]
    public void Csv_exports_every_page_and_labels_personal_data_and_deleted_accounts()
    {
        Admin.AuditAnswer = r => new() { Total = 3, Entries = r.Offset < 3 ? new[] { Entry(r.Offset + 1) } : Array.Empty<AuditEntryDto>() };
        var cut = Render();
        Assert.Contains("Contains personal data", cut.Markup);
        cut.Find("[data-testid=audit-export]").Click();
        cut.WaitForAssertion(() => Assert.NotNull(_downloads.Text));
        var export = Admin.AuditRequests.Where(r => r.Limit == 1000).ToArray();
        Assert.Equal(new[] { 0, 1, 2 }, export.Select(r => r.Offset));
        Assert.True(export[0].ForExport);
        Assert.All(export.Skip(1), r => Assert.False(r.ForExport));
        Assert.Contains("ana (deleted account)", _downloads.Text);
        Assert.Contains("SELECT 'audit needle';", _downloads.Text);
    }
    [Fact]
    public void Review_tabs_link_to_the_selected_users_private_history_and_queries()
    {
        var cut = Render();
        cut.Find("[data-testid=activity-tab-history]").Click();
        Assert.Equal("true", cut.Find("[data-testid=activity-tab-history]").GetAttribute("aria-selected"));
        Assert.Contains("history?user=gone", cut.Markup);
        cut.Find("[data-testid=activity-tab-saved]").Click();
        Assert.Equal("true", cut.Find("[data-testid=activity-tab-saved]").GetAttribute("aria-selected"));
        Assert.Contains("saved-queries?review=gone", cut.Markup);
    }
    [Fact]
    public void A_user_without_activity_review_loads_nothing()
    {
        Team.As("analyst", TeamPermissions.RunRead);
        Render();
        Assert.Empty(Admin.AuditRequests);
        Assert.Empty(Admin.DirectoryIncludeDeleted);
    }
    private sealed class Downloads : IFileDownloader
    {
        public string? Text { get; private set; }
        public Task DownloadTextAsync(string fileName, string mimeType, string text, bool withBom) { Text = text; return Task.CompletedTask; }
    }
}
