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

    // Review 2026-12-03 (TA1): Blazor's own script sends a datetime-local change WITH seconds ("2027-01-01T12:00:00"). A
    // format without them could not read it, so the field went blank and the filter never reached the engine.
    [Fact]
    public void The_date_filters_take_the_value_the_browser_sends_and_reach_the_engine()
    {
        var cut = Render();
        cut.Find("[data-testid=audit-from]").Change("2027-01-01T12:00:00");
        cut.Find("[data-testid=audit-to]").Change("2027-02-01T08:30:00");
        Assert.StartsWith("2027-01-01T12:00", cut.Find("[data-testid=audit-from]").GetAttribute("value"));
        Assert.StartsWith("2027-02-01T08:30", cut.Find("[data-testid=audit-to]").GetAttribute("value"));
        cut.Find("[data-testid=audit-filter]").Click();
        var r = Admin.AuditRequests.Last();
        Assert.Equal(new DateTimeOffset(2027, 1, 1, 12, 0, 0, TimeSpan.Zero), r.FromUtc);
        Assert.Equal(new DateTimeOffset(2027, 2, 1, 8, 30, 0, TimeSpan.Zero), r.ToUtc);
    }

    [Fact]
    public void From_after_To_is_refused_here_and_nothing_is_asked()
    {
        var cut = Render();
        var asked = Admin.AuditRequests.Count;
        cut.Find("[data-testid=audit-from]").Change("2026-12-04T00:00:00");
        cut.Find("[data-testid=audit-to]").Change("2026-12-01T00:00:00");
        cut.Find("[data-testid=audit-filter]").Click();
        Assert.Contains("From must be before To.", cut.Find("[role=alert]").TextContent);
        Assert.Equal(asked, Admin.AuditRequests.Count);
    }

    // Review 2026-12-03 (TA6, TV5, R50): the filter bar used a class no stylesheet defined.
    [Fact]
    public void Each_filter_is_a_labelled_field_of_the_filter_bar_and_the_pager_is_a_named_group()
    {
        var cut = Render();
        Assert.DoesNotContain("akml-form-row", cut.Markup);
        var bar = cut.Find(".akml-admin-filters");
        foreach (var id in new[] { "audit-user", "audit-events", "audit-connection", "audit-from", "audit-to", "audit-text" })
        {
            // The Events picker is a field of its own (a disclosure, which a label can't wrap); the others are labels.
            var field = bar.QuerySelector($"[data-testid={id}]")?.Closest(id == "audit-events" ? ".akml-field" : "label.akml-field");
            Assert.NotNull(field);
            Assert.False(string.IsNullOrWhiteSpace(field!.QuerySelector(".akml-field-label")?.TextContent), id);
        }
        var actions = cut.Find(".akml-admin-filter-actions");
        Assert.NotNull(actions.QuerySelector("[data-testid=audit-filter]"));
        Assert.NotNull(actions.QuerySelector("[data-testid=admin-audit-export] [data-testid=audit-export]"));
        Assert.Contains("Contains personal data", actions.TextContent);
        var pager = cut.Find(".akml-admin-pager");
        Assert.Equal("group", pager.GetAttribute("role"));
        Assert.Equal("Audit pages", pager.GetAttribute("aria-label"));
    }

    // Review 2026-12-03 (TA7) and live QA cycle 2 (M10): the events are listed by name, in groups, and ticked to filter.
    [Fact]
    public void The_events_are_listed_in_words_and_ticking_them_fills_the_filter()
    {
        var cut = Render();
        var picker = cut.Find("[data-testid=audit-events-picker]");
        Assert.Contains("Signed in", picker.TextContent);
        Assert.Contains("Statement run", picker.TextContent);
        Assert.Equal("All events", cut.Find("[data-testid=audit-events]").TextContent.Trim());
        cut.Find("[data-testid='audit-event-sign_in']").Change(true);
        cut.Find("[data-testid='audit-event-statement.run']").Change(true);
        Assert.Equal("2 events", cut.Find("[data-testid=audit-events]").TextContent.Trim());
        cut.Find("[data-testid='audit-event-sign_in']").Change(false);
        Assert.Equal("Statement run", cut.Find("[data-testid=audit-events]").TextContent.Trim());
        cut.Find("[data-testid=audit-filter]").Click();
        Assert.Equal(new[] { "statement.run" }, Admin.AuditRequests.Last().Events);
        Assert.All(AkmlSql.Web.Pages.Admin.AuditEventNames.All, id => Assert.NotNull(cut.Find($"[data-testid='audit-event-{id}']")));
    }

    // A name the list does not hold is still sent: the list only suggests (the support tool writes support.{verb}).
    [Fact]
    public void A_typed_event_name_outside_the_list_is_still_sent()
    {
        var cut = Render();
        cut.Find("[data-testid=audit-events-other]").Input("support.restore, sign_in");
        cut.Find("[data-testid=audit-filter]").Click();
        Assert.Equal(new[] { "support.restore", "sign_in" }, Admin.AuditRequests.Last().Events);
    }

    // Review 2026-12-03 (TA7, TV5): the detail printed empty labels, a lone "/" and "Rows affected -1".
    [Fact]
    public void A_rows_detail_shows_only_what_the_entry_has()
    {
        Admin.AuditAnswer = _ => new()
        {
            Total = 2,
            Entries = new[]
            {
                new AuditEntryDto { Id = 1, Event = "sign_in", Outcome = "failed", SourceAddress = "127.0.0.1", Details = "{\"reason\":\"locked\",\"name\":\"\\u0644\\u064A\\u0644\\u0649\"}" },
                new AuditEntryDto { Id = 2, Event = "statement.run", Outcome = "succeeded", Server = "localhost", Database = "Northwind", RowsAffected = -1, DurationMs = 17, StatementText = "SELECT 1;" },
            },
        };
        var cut = Render();
        cut.Find("[data-testid=audit-detail-1]").Click();
        var signIn = cut.Find("[data-testid=audit-detail-content-1]");
        Assert.NotNull(signIn.QuerySelector("dl.akml-admin-facts"));
        Assert.Contains("127.0.0.1", signIn.TextContent);
        Assert.DoesNotContain("Server / database", signIn.TextContent);
        Assert.DoesNotContain("Rows affected", signIn.TextContent);
        Assert.DoesNotContain("Duration", signIn.TextContent);
        Assert.DoesNotContain("Target", signIn.TextContent);
        Assert.Contains("locked", signIn.TextContent);
        Assert.Contains("ليلى", signIn.TextContent);

        cut.Find("[data-testid=audit-detail-2]").Click();
        var run = cut.Find("[data-testid=audit-detail-content-2]");
        Assert.Contains("localhost / Northwind", run.TextContent);
        Assert.DoesNotContain("-1", run.TextContent);
        Assert.Contains("17 ms", run.TextContent);
        Assert.Contains("SELECT 1;", run.TextContent);
    }
    private sealed class Downloads : IFileDownloader
    {
        public string? Text { get; private set; }
        public Task DownloadTextAsync(string fileName, string mimeType, string text, bool withBom) { Text = text; return Task.CompletedTask; }
    }
}
