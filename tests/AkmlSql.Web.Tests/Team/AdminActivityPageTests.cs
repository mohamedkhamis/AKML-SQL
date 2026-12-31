using AkmlSql.Core.Ipc.Messages;
using AkmlSql.Core.Team;
using AkmlSql.Web.Services;
using Bunit;
using Bunit.TestDoubles;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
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
        Assert.Equal("true", cut.Find("[data-testid=audit-previous]").GetAttribute("aria-disabled"));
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
        // UI test 2026-12-29, AD-44: To names a minute, and everything in that minute belongs to it.
        Assert.Equal(new DateTimeOffset(2027, 2, 1, 8, 31, 0, TimeSpan.Zero).AddTicks(-1), r.ToUtc);
        cut.Find("[data-testid=audit-from]").Change("2027-02-01T08:30:00");
        cut.Find("[data-testid=audit-filter]").Click();
        Assert.Empty(cut.FindAll("[data-testid=audit-message]"));   // one minute, from its start to its end
        cut.Find("[data-testid=audit-to]").Change("9999-12-31T23:59:00");
        cut.Find("[data-testid=audit-filter]").Click();
        Assert.Equal(DateTimeOffset.MaxValue, Admin.AuditRequests.Last().ToUtc);
    }

    // UI test 2026-12-29, AD-21.
    [Fact]
    public void Failed_sign_ins_can_be_asked_for_and_read_as_failed_with_the_reason()
    {
        Admin.AuditAnswer = r => new()
        {
            Total = 201, SnapshotId = 9, FailedOnly = r.FailedOnly,
            Entries = new[]
            {
                new AuditEntryDto { Id = r.Offset + 1, Event = "sign_in", Outcome = "failed", UserId = "x", Username = "reader", Details = "{\"reason\":\"wrong_password\"}" },
                new AuditEntryDto { Id = r.Offset + 2, Event = "sign_in", Outcome = "failed", Details = "{\"reason\":\"something_new\"}" },
            },
        };
        var cut = Render();
        cut.Find("[data-testid=audit-event-sign_in]").Change(true);
        cut.Find("[data-testid=audit-outcome]").Change("failed");
        cut.Find("[data-testid=audit-filter]").Click();
        Assert.True(Admin.AuditRequests.Last().FailedOnly);
        Assert.Empty(cut.FindAll("[data-testid=audit-message]"));
        var row = cut.Find("[data-testid=audit-row-1]").TextContent;
        Assert.Contains("Sign-in failed", row);
        Assert.Contains("Wrong password", row);
        cut.Find("[data-testid=audit-detail-1]").Click();
        Assert.Contains("Wrong password", cut.Find("[data-testid=audit-detail-content-1]").TextContent);
        Assert.DoesNotContain("wrong_password", cut.Find("[data-testid=audit-detail-content-1]").TextContent);
        // A reason this page does not know is shown as it is recorded.
        cut.Find("[data-testid=audit-detail-2]").Click();
        Assert.Contains("something_new", cut.Find("[data-testid=audit-detail-content-2]").TextContent);

        cut.Find("[data-testid=audit-next]").Click();
        Assert.True(Admin.AuditRequests.Last().FailedOnly);
        cut.Find("[data-testid=audit-outcome]").Change("");
        cut.Find("[data-testid=audit-filter]").Click();
        Assert.False(Admin.AuditRequests.Last().FailedOnly);
    }

    // An engine from before the key sends every outcome: that must not stand there as if they had all failed.
    [Fact]
    public void An_older_engine_that_cannot_list_only_failures_says_so_and_the_list_stays()
    {
        var cut = Render();
        var before = cut.Find("[data-testid=audit-range]").TextContent;
        cut.Find("[data-testid=audit-outcome]").Change("failed");
        cut.Find("[data-testid=audit-filter]").Click();
        Assert.Contains("All outcomes", cut.Find("[data-testid=audit-message]").TextContent);
        cut.Find("[data-testid=audit-export]").Click();
        Assert.Null(_downloads.Text);
        Assert.Equal(before, cut.Find("[data-testid=audit-range]").TextContent);
        cut.Find("[data-testid=audit-outcome]").Change("");
        cut.Find("[data-testid=audit-filter]").Click();
        Assert.Empty(cut.FindAll("[data-testid=audit-message]"));
    }

    // UI test 2026-12-29, AD-41: the file held everybody's activity while the form named one person.
    [Fact]
    public void An_export_uses_the_filters_on_screen_and_shows_what_it_saved()
    {
        Admin.AuditAnswer = r => new() { SnapshotId = 5, Total = r.UserId == null ? 201 : 1, FailedOnly = r.FailedOnly,
            Entries = r.UserId == null ? Enumerable.Range(r.Offset + 1, Math.Min(r.Limit, 201 - r.Offset)).Select(Entry).ToArray() : new[] { Entry(7) } };
        var cut = Render();
        cut.Find("[data-testid=audit-user]").Change("gone");
        cut.Find("[data-testid=audit-outcome]").Change("failed");
        cut.Find("[data-testid=audit-export]").Click();
        cut.WaitForAssertion(() => Assert.NotNull(_downloads.Text));
        var export = Assert.Single(Admin.AuditRequests, r => r.ForExport);
        Assert.Equal(("gone", true, (long?)null), (export.UserId, export.FailedOnly, export.SnapshotId));
        Assert.Equal(3, _downloads.Text!.Split("\r\n").Length);   // the header, one entry, the end
        Assert.Equal("1–1 of 1", cut.Find("[data-testid=audit-range]").TextContent);
    }

    [Fact]
    public void An_export_of_applied_filters_stays_on_the_page_that_is_open()
    {
        var cut = Render();
        cut.Find("[data-testid=audit-next]").Click();
        cut.Find("[data-testid=audit-export]").Click();
        cut.WaitForAssertion(() => Assert.NotNull(_downloads.Text));
        Assert.Equal("101–200 of 201", cut.Find("[data-testid=audit-range]").TextContent);
    }

    [Fact]
    public void An_export_with_wrong_dates_saves_nothing_and_says_why()
    {
        var cut = Render();
        cut.Find("[data-testid=audit-from]").Change("2026-12-04T00:00:00");
        cut.Find("[data-testid=audit-to]").Change("2026-12-01T00:00:00");
        cut.Find("[data-testid=audit-export]").Click();
        Assert.Contains("From must be before To.", cut.Find("[data-testid=audit-message]").TextContent);
        Assert.Null(_downloads.Text);
        Assert.DoesNotContain(Admin.AuditRequests, r => r.ForExport);
    }

    // The browser gives no value for a date without its time, so the filter counted as not set and the file held everybody's activity.
    [Theory]
    [InlineData("audit-export", "audit-from", "From needs a date and a time.")]
    [InlineData("audit-filter", "audit-to", "To needs a date and a time.")]
    [InlineData("audit-export", "audit-from,audit-to", "From and To each need a date and a time.")]
    public void A_date_without_its_time_is_asked_for_and_nothing_is_searched_or_saved(string button, string incomplete, string message)
    {
        var dates = Ctx.JSInterop.SetupModule("./js/akml-activity.js").Setup<string[]?>("incompleteDates", _ => true);
        dates.SetResult(incomplete.Split(','));
        Ctx.JSInterop.SetupModule("./js/akml-ui.js").Mode = JSRuntimeMode.Loose;
        var cut = Render();
        var asked = Admin.AuditRequests.Count;
        cut.Find($"[data-testid={button}]").Click();
        Assert.StartsWith(message, Where(cut, "audit-message"));
        Assert.Equal(asked, Admin.AuditRequests.Count);
        Assert.Null(_downloads.Text);
        foreach (var id in new[] { "audit-from", "audit-to" })
        {
            var box = cut.Find($"[data-testid={id}]");
            var wrong = incomplete.Contains(id);
            Assert.Equal(wrong ? "true" : null, box.GetAttribute("aria-invalid"));
            Assert.Equal(wrong ? cut.Find("[data-testid=audit-message]").Id : null, box.GetAttribute("aria-describedby"));
        }
        Assert.Contains(Ctx.JSInterop.Invocations, i => i.Identifier == "focusFirstInvalid");
        Assert.True(cut.Find("form").HasAttribute("novalidate"));   // else the browser stops Apply filters itself, and the page says nothing

        cut.Find("[data-testid=audit-from]").Change("");   // the browser reports a box it leaves, also when nothing changed in it
        Assert.StartsWith(message, Where(cut, "audit-message"));
        dates.SetResult(Array.Empty<string>());
        cut.Find("[data-testid=audit-from]").Change("2026-12-01T10:00:00");
        Assert.Empty(cut.FindAll("[data-testid=audit-message]"));
        cut.Find($"[data-testid={button}]").Click();
        Assert.Equal(new DateTimeOffset(2026, 12, 1, 10, 0, 0, TimeSpan.Zero), Admin.AuditRequests.Last().FromUtc);
        Assert.Null(cut.Find("[data-testid=audit-to]").GetAttribute("aria-invalid"));
    }

    // The answer of the browser about the dates takes a moment: a second press in it must not start a second export.
    [Fact]
    public async Task Export_pressed_again_while_the_dates_are_read_saves_one_file()
    {
        var dates = Ctx.JSInterop.SetupModule("./js/akml-activity.js").Setup<string[]?>("incompleteDates", _ => true);
        var cut = Render();
        var first = cut.InvokeAsync(() => cut.Find("[data-testid=audit-export]").ClickAsync(new()));
        var second = cut.InvokeAsync(() => cut.Find("[data-testid=audit-export]").ClickAsync(new()));
        dates.SetResult(Array.Empty<string>());
        await Task.WhenAll(first, second).WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(1, _downloads.Count);
    }

    [Fact]
    public async Task Export_pressed_twice_saves_one_file()
    {
        var cut = Render();
        Admin.Gate = new TaskCompletionSource();
        var button = cut.Find("[data-testid=audit-export]");
        var first = button.ClickAsync(new());
        var second = button.ClickAsync(new());
        Admin.Gate.SetResult();
        await Task.WhenAll(first, second).WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Single(Admin.AuditRequests, r => r.ForExport);
        Assert.Equal(1, _downloads.Count);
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
        Assert.Equal("true", cut.Find("[data-testid=audit-from]").GetAttribute("aria-invalid"));
        Assert.Equal("true", cut.Find("[data-testid=audit-to]").GetAttribute("aria-invalid"));
    }

    // Review 2026-12-03 (TA6, TV5, R50): the filter bar used a class no stylesheet defined.
    [Fact]
    public void Each_filter_is_a_labelled_field_of_the_filter_bar_and_the_pager_is_a_named_group()
    {
        var cut = Render();
        Assert.DoesNotContain("akml-form-row", cut.Markup);
        var bar = cut.Find(".akml-admin-filters");
        foreach (var id in new[] { "audit-user", "audit-events", "audit-connection", "audit-from", "audit-to", "audit-text", "audit-outcome" })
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
        Assert.Equal("Sign-in", cut.Find("[data-testid=audit-event-sign_in]").Closest("label")!.TextContent.Trim());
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

    // UI test 2026-12-29, AD-5: the row and its details name the person, not only an internal id. Both entries are as an engine
    // from before wrote them.
    [Fact]
    public void An_entry_names_whom_it_is_about_and_who_got_access()
    {
        Admin.DirectoryUsers = new[]
        {
            new DirectoryUserDto { Id = "n1", Username = "newbie", DisplayName = "Nora Newbie" },
            new DirectoryUserDto { Id = "a1", Username = "analyst", DisplayName = "Amal Analyst" },
        };
        Admin.AuditAnswer = r => new()
        {
            Total = 4,
            Entries = r.Offset > 0 ? Array.Empty<AuditEntryDto>() : new[]
            {
                new AuditEntryDto { Id = 1, Event = "user.disabled", Outcome = "succeeded", UserId = "o", Username = "owner", Target = "user:n1" },
                new AuditEntryDto { Id = 2, Event = "connection.grants_changed", Outcome = "succeeded", UserId = "o", Username = "owner", Target = "connection:c1", ConnectionName = "Reports",
                    Details = "{\"before\":[],\"after\":[{\"type\":\"user\",\"id\":\"a1\",\"level\":\"read\"}],\"reason\":null}" },
                new AuditEntryDto { Id = 3, Event = "password.changed", Outcome = "succeeded", UserId = "n1", Username = "newbie", Target = "user:n1" },
                new AuditEntryDto { Id = 4, Event = "user.disabled", Outcome = "succeeded", UserId = "o", Username = "owner", Target = "user:unknown" },
            },
        };
        var cut = Render();
        Assert.Contains("Nora Newbie (newbie)", cut.Find("[data-testid=audit-row-1]").TextContent);
        cut.Find("[data-testid=audit-detail-1]").Click();
        Assert.Contains("Nora Newbie (newbie)", cut.Find("[data-testid=audit-detail-content-1]").TextContent);
        Assert.DoesNotContain("user:n1", cut.Find("[data-testid=audit-detail-content-1]").TextContent);
        cut.Find("[data-testid=audit-detail-2]").Click();
        Assert.Contains("Added", cut.Find("[data-testid=audit-detail-content-2]").TextContent);
        Assert.Contains("Amal Analyst (analyst), read only", cut.Find("[data-testid=audit-detail-content-2]").TextContent);
        // Somebody who changed their own password is named once, in the User column.
        Assert.DoesNotContain("Nora Newbie", cut.Find("[data-testid=audit-row-3]").TextContent);
        // Nothing names this one: the id stays, for whoever has to trace it.
        cut.Find("[data-testid=audit-detail-4]").Click();
        Assert.Contains("user:unknown", cut.Find("[data-testid=audit-detail-content-4]").TextContent);

        cut.Find("[data-testid=audit-export]").Click();
        cut.WaitForAssertion(() => Assert.NotNull(_downloads.Text));
        Assert.Contains("Nora Newbie (newbie)", _downloads.Text);
        Assert.Contains("Added: Amal Analyst (analyst), read only", _downloads.Text);
    }

    // UI test 2026-12-29, AD-21: a refused deletion read "User deleted" and its reason stood only in the JSON.
    [Fact]
    public void A_refused_change_reads_as_refused_and_says_why()
    {
        Admin.AuditAnswer = _ => new()
        {
            Total = 3,
            Entries = new[]
            {
                new AuditEntryDto { Id = 1, Event = "user.deleted", Outcome = "refused", UserId = "h", Username = "helpdesk", Target = "user:gone",
                    Details = "{\"action\":\"delete\",\"reason\":\"Only the owner can change the owner's account.\"}" },
                new AuditEntryDto { Id = 2, Event = "role.created", Outcome = "refused", UserId = "o", Username = "owner", Target = "role:Night shift",
                    Details = "{\"before\":null,\"after\":null,\"copiedFrom\":null,\"reason\":\"A role with this name already exists.\"}" },
                new AuditEntryDto { Id = 3, Event = "backup.failed", Outcome = "failed", Target = "x.akmlbackup", Details = "{\"name\":\"x.akmlbackup\",\"error\":\"The disk is full.\"}" },
            },
        };
        var cut = Render();
        Assert.Contains("User deleted (refused)", cut.Find("[data-testid=audit-row-1]").TextContent);
        Assert.Contains("User deleted (refused)", cut.Find("[data-testid=audit-detail-1]").GetAttribute("aria-label"));
        var role = cut.Find("[data-testid=audit-row-2]").TextContent;
        Assert.Contains("Role added (refused)", role);
        Assert.Contains("Night shift", role);
        string[] Facts(int id)
        {
            cut.Find($"[data-testid=audit-detail-{id}]").Click();
            var facts = cut.Find($"[data-testid=audit-detail-content-{id}] dl");
            return facts.QuerySelectorAll("dt").Zip(facts.QuerySelectorAll("dd"), (dt, dd) => dt.TextContent + ": " + dd.TextContent).ToArray();
        }
        Assert.Equal(new[] { "Reason given: Only the owner can change the owner's account.", "Target: ana (deleted account)" }, Facts(1));
        // Everything in this one is said in words: no JSON with empty values under it.
        Assert.Equal(new[] { "Reason given: A role with this name already exists.", "Target: Night shift" }, Facts(2));
        Assert.Contains("Reason given: The disk is full.", Facts(3));
    }

    private NavigationManager Nav => Ctx.Services.GetRequiredService<NavigationManager>();
    private static string Where(IRenderedComponent<DynamicComponent> cut, string id) => cut.Find($"[data-testid={id}]").TextContent.Trim();
    private static bool Dimmed(IRenderedComponent<DynamicComponent> cut, string id)
    {
        var button = cut.Find($"[data-testid={id}]");
        Assert.False(button.HasAttribute("disabled"), id + " is disabled: the browser takes the focus from a disabled button");
        return button.GetAttribute("aria-disabled") == "true";
    }

    // UI test 2026-12-29, AD-26: a disabled button drops the focus to the page body, so Enter on Next worked once.
    [Fact]
    public async Task A_busy_button_keeps_the_focus_and_a_second_press_does_nothing()
    {
        var cut = Render();
        var asked = Admin.AuditRequests.Count;
        Admin.Gate = new TaskCompletionSource();
        // Found and pressed in one step of the renderer: a render between the two failed this test on a busy computer.
        var first = cut.InvokeAsync(() => cut.Find("[data-testid=audit-next]").ClickAsync(new()));
        foreach (var id in new[] { "audit-filter", "audit-export", "audit-next", "audit-previous", "audit-first", "audit-last" }) Assert.True(Dimmed(cut, id), id);
        var second = cut.InvokeAsync(() => cut.Find("[data-testid=audit-next]").ClickAsync(new()));
        var third = cut.InvokeAsync(() => cut.Find("[data-testid=audit-export]").ClickAsync(new()));
        Admin.Gate.SetResult();
        await Task.WhenAll(first, second, third).WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal("101–200 of 201", Where(cut, "audit-range"));
        Assert.Equal(asked + 1, Admin.AuditRequests.Count);
        Assert.All(new[] { "audit-filter", "audit-export", "audit-next", "audit-previous" }, id => Assert.False(Dimmed(cut, id), id));
    }

    [Fact]
    public void The_second_click_of_a_double_click_does_not_export_again()
    {
        var cut = Render();
        var export = cut.Find("[data-testid=audit-export]");
        export.Click(new MouseEventArgs { Detail = 1 });
        export.Click(new MouseEventArgs { Detail = 2 });
        Assert.Equal(1, _downloads.Count);
    }

    // UI test 2026-12-29, AD-39: 35 pages could only be walked one by one, from below the table.
    [Fact]
    public void The_pager_is_above_the_table_too_and_goes_to_the_first_and_the_last_page()
    {
        var cut = Render();
        var pagers = cut.FindAll(".akml-admin-pager");
        Assert.Equal(2, pagers.Count);
        Assert.NotEqual(pagers[0].GetAttribute("aria-label"), pagers[1].GetAttribute("aria-label"));
        Assert.Single(cut.FindAll("[data-testid=audit-range]"));
        Assert.True(Dimmed(cut, "audit-first") && Dimmed(cut, "audit-previous"));
        cut.Find("[data-testid=audit-top-last]").Click();
        Assert.Equal("201–201 of 201", Where(cut, "audit-range"));
        Assert.Equal("201–201 of 201", Where(cut, "audit-top-range"));
        Assert.True(Dimmed(cut, "audit-next") && Dimmed(cut, "audit-last"));
        var asked = Admin.AuditRequests.Count;
        cut.Find("[data-testid=audit-next]").Click();
        Assert.Equal(asked, Admin.AuditRequests.Count);
        cut.Find("[data-testid=audit-previous]").Click();
        Assert.Equal("101–200 of 201", Where(cut, "audit-range"));
        cut.Find("[data-testid=audit-first]").Click();
        Assert.Equal("1–100 of 201", Where(cut, "audit-range"));
    }

    // The engine ends a page early when its statements are long: Last must still reach the end, and Previous must not repeat rows.
    [Fact]
    public void Last_and_Previous_work_with_pages_the_engine_cut_short()
    {
        Admin.AuditAnswer = r => new() { SnapshotId = 5, Total = 150, Entries = Enumerable.Range(r.Offset + 1, Math.Min(Math.Min(30, r.Limit), 150 - r.Offset)).Select(Entry).ToArray() };
        var cut = Render();
        cut.Find("[data-testid=audit-last]").Click();
        Assert.Equal("101–130 of 150", Where(cut, "audit-range"));
        cut.Find("[data-testid=audit-last]").Click();
        Assert.Equal("131–150 of 150", Where(cut, "audit-range"));
        cut.Find("[data-testid=audit-first]").Click();
        cut.Find("[data-testid=audit-next]").Click();
        cut.Find("[data-testid=audit-next]").Click();
        Assert.Equal("61–90 of 150", Where(cut, "audit-range"));
        cut.Find("[data-testid=audit-previous]").Click();
        Assert.Equal("31–60 of 150", Where(cut, "audit-range"));
    }

    // The log keeps its entries for a time only: the page asked for can be gone, whichever way it was asked for.
    [Theory]
    [InlineData("audit-next")]
    [InlineData("audit-previous")]
    public void A_page_whose_entries_are_gone_gives_way_to_the_first_one(string button)
    {
        var cut = Render();
        cut.Find("[data-testid=audit-next]").Click();
        cut.Find("[data-testid=audit-next]").Click();
        if (button == "audit-next") cut.Find("[data-testid=audit-previous]").Click();
        Admin.AuditAnswer = r => new() { SnapshotId = 400, Total = 30, Entries = r.Offset > 0 ? Array.Empty<AuditEntryDto>() : Enumerable.Range(1, 30).Select(Entry).ToArray() };
        cut.Find($"[data-testid={button}]").Click();
        Assert.Equal("1–30 of 30", Where(cut, "audit-range"));
        Assert.True(Dimmed(cut, "audit-previous") && Dimmed(cut, "audit-next"));
    }

    [Fact]
    public void One_page_of_entries_has_one_pager()
    {
        Admin.AuditAnswer = _ => new() { Total = 1, Entries = new[] { Entry(1) } };
        var cut = Render();
        Assert.Single(cut.FindAll(".akml-admin-pager"));
        Assert.Equal("1–1 of 1", Where(cut, "audit-range"));
    }

    [Fact]
    public void A_page_that_could_not_be_read_says_so_beside_the_pager_that_was_pressed()
    {
        var cut = Render();
        Admin.AuditAnswer = _ => new() { Message = "Temporarily unavailable." };
        cut.Find("[data-testid=audit-next]").Click();
        Assert.Contains("Temporarily unavailable.", cut.Find("[data-testid=admin-audit] ~ .akml-admin-pager [data-testid=audit-message]").TextContent);
        cut.Find("[data-testid=audit-filter]").Click();
        Assert.NotNull(Assert.Single(cut.FindAll("[data-testid=audit-message]")).Closest("form"));
    }

    // UI test 2026-12-29, AD-25: the list of events stayed open over the results.
    [Fact]
    public async Task The_events_list_closes_on_Escape_on_a_press_beside_it_and_when_the_filters_are_applied()
    {
        var cut = Render();
        bool Open() => cut.Find("[data-testid=audit-events-picker]").HasAttribute("open");
        void Show() { cut.Find("[data-testid=audit-events]").Click(); Assert.True(Open()); }
        Show();
        cut.Find("[data-testid=audit-event-sign_in]").KeyDown("Escape");
        Assert.False(Open());
        Show();
        cut.Find("[data-testid=audit-events-other]").Input("support.unlock");
        cut.Find("form").Submit();
        Assert.False(Open());
        Assert.Equal(new[] { "support.unlock" }, Admin.AuditRequests.Last().Events);
        Show();
        await cut.InvokeAsync(((AkmlSql.Web.Pages.Admin.AdminActivity)cut.Instance.Instance!).CloseEvents);   // akml-activity.js, on a press beside it
        Assert.False(Open());
    }

    // UI test 2026-12-29, AD-42: Back from a person's history opened the audit log with every filter cleared.
    [Fact]
    public void The_tab_the_applied_filters_and_the_page_are_in_the_address_and_come_back_from_it()
    {
        Admin.AuditAnswer = r => new() { SnapshotId = 321, Total = 201, FailedOnly = r.FailedOnly, Entries = Enumerable.Range(r.Offset + 1, Math.Min(100, 201 - r.Offset)).Select(Entry).ToArray() };
        Nav.NavigateTo("admin/activity");
        var cut = Render();
        Assert.EndsWith("/admin/activity", Nav.Uri);   // nothing to say about the page as it opens
        cut.Find("[data-testid=audit-user]").Change("gone");
        cut.Find("[data-testid=audit-events-other]").Input("support.unlock, sign_in");
        cut.Find("[data-testid=audit-outcome]").Change("failed");
        cut.Find("[data-testid=audit-connection]").Change("تقارير & more");
        cut.Find("[data-testid=audit-from]").Change("2026-12-01T00:00:00");
        cut.Find("[data-testid=audit-to]").Change("2026-12-04T10:30:00");
        cut.Find("[data-testid=audit-text]").Change("a=1&user=x");
        Assert.EndsWith("/admin/activity", Nav.Uri);   // not applied yet
        cut.Find("[data-testid=audit-filter]").Click();
        cut.Find("[data-testid=audit-next]").Click();
        cut.Find("[data-testid=activity-tab-history]").Click();
        var asked = Admin.AuditRequests.Last();
        var address = Nav.Uri;
        Assert.All(((BunitNavigationManager)Nav).History.Where(h => h.Uri.Contains('?')), h => Assert.True(h.Options.ReplaceHistoryEntry));

        Nav.NavigateTo("history?user=gone");
        Nav.NavigateTo(address);
        var back = Render();
        Assert.Equal("true", back.Find("[data-testid=activity-tab-history]").GetAttribute("aria-selected"));
        var again = Admin.AuditRequests.Last();
        Assert.NotSame(asked, again);
        Assert.Equal((asked.UserId, asked.FailedOnly, asked.ConnectionName, asked.Text, asked.FromUtc, asked.ToUtc, asked.Offset, (long?)321),
            (again.UserId, again.FailedOnly, again.ConnectionName, again.Text, again.FromUtc, again.ToUtc, again.Offset, again.SnapshotId));
        Assert.Equal(asked.Events.Order(), again.Events.Order());
        back.Find("[data-testid=activity-tab-audit]").Click();
        Assert.Equal("101–200 of 201", Where(back, "audit-range"));
        Assert.Equal("2 events", Where(back, "audit-events"));
        Assert.True(back.Find("[data-testid=audit-event-sign_in]").HasAttribute("checked"));
        Assert.StartsWith("2026-12-04T10:30", back.Find("[data-testid=audit-to]").GetAttribute("value"));
        // The form says what is applied, so an export does not apply it once more and stays on this page.
        back.Find("[data-testid=audit-export]").Click();
        Assert.Equal("101–200 of 201", Where(back, "audit-range"));
        // Page 1 has no snapshot in its address: a bookmark of it shows new events.
        back.Find("[data-testid=audit-previous]").Click();
        Assert.DoesNotContain("321", Nav.Uri);
    }

    [Fact]
    public void The_menu_link_of_the_page_clears_the_filters_and_the_tab()
    {
        Nav.NavigateTo("admin/activity");
        var cut = Render();
        cut.Find("[data-testid=audit-user]").Change("gone");
        cut.Find("[data-testid=audit-filter]").Click();
        cut.Find("[data-testid=activity-tab-saved]").Click();
        Nav.NavigateTo("admin/activity");
        cut.WaitForAssertion(() => Assert.Equal("true", cut.Find("[data-testid=activity-tab-audit]").GetAttribute("aria-selected")));
        Assert.Null(Admin.AuditRequests.Last().UserId);
        Assert.Equal("All users", cut.Find("[data-testid=audit-user] option[selected], [data-testid=audit-user] option").TextContent);
        var asked = Admin.AuditRequests.Count;
        Nav.NavigateTo("history?user=gone");   // on the way out nothing is read
        Assert.Equal(asked, Admin.AuditRequests.Count);
    }

    // The menu link pressed while a page is still on its way: the late answer must not bring the old filter back.
    [Fact]
    public async Task An_address_opened_during_a_read_wins_over_its_answer()
    {
        Nav.NavigateTo("admin/activity?user=gone");
        var cut = Render();
        Admin.Gate = new TaskCompletionSource();
        var next = cut.Find("[data-testid=audit-next]").ClickAsync(new());
        Nav.NavigateTo("admin/activity");
        Admin.Gate.SetResult();
        await next.WaitAsync(TimeSpan.FromSeconds(10));
        cut.WaitForAssertion(() => Assert.Equal("1–100 of 201", Where(cut, "audit-range")));
        Assert.Null(Admin.AuditRequests.Last().UserId);
        Assert.EndsWith("/admin/activity", Nav.Uri);
    }

    // UI test 2026-12-29, CC-4: the page read by Back or a link of the menu left the buttons as they were, and a press meanwhile was lost.
    [Fact]
    public async Task A_page_read_for_a_new_address_shows_that_the_buttons_wait()
    {
        Nav.NavigateTo("admin/activity");
        var cut = Render();
        Admin.Gate = new TaskCompletionSource();
        Nav.NavigateTo("admin/activity?user=gone");
        await cut.WaitForAssertionAsync(() => Assert.Equal("gone", cut.Find("[data-testid=audit-user]").GetAttribute("value")));
        Assert.All(new[] { "audit-filter", "audit-export", "audit-next", "audit-last" }, id => Assert.True(Dimmed(cut, id), id));
        Admin.Gate.SetResult();
        await cut.WaitForAssertionAsync(() => Assert.False(Dimmed(cut, "audit-next")));
        cut.Find("[data-testid=audit-next]").Click();
        Assert.Equal("101–200 of 201", Where(cut, "audit-range"));
    }

    // UI test 2026-12-29, CC-1: another address of the page, opened while the connection broke. The entries of the address before
    // stayed under the new filters, and nothing read the page again when the connection was back.
    [Theory]
    [InlineData("admin/activity", null)]                // the link in the menu
    [InlineData("admin/activity?user=u-bo", "u-bo")]    // Back to another filter
    public async Task An_address_that_could_not_be_read_shows_no_entries_of_the_one_before_and_is_read_when_the_server_is_back(string address, string? user)
    {
        Nav.NavigateTo("admin/activity?user=gone");
        var cut = Render();
        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll("[data-testid^=audit-row-]")));
        Admin.Unreachable = "Can't reach the AKML server.";
        Bridge.SetState(BridgeState.Reconnecting);

        Nav.NavigateTo(address);

        cut.WaitForAssertion(() => Assert.Equal("Can't reach the AKML server.", Where(cut, "audit-error")));
        Assert.Empty(cut.FindAll("[data-testid^=audit-row-], [data-testid=audit-message], [data-testid=audit-range]"));

        Admin.Unreachable = null;
        await cut.InvokeAsync(() => Bridge.SetState(BridgeState.Open));
        cut.WaitForAssertion(() => Assert.Equal("1–100 of 201", Where(cut, "audit-range")));
        Assert.Equal(user, Admin.AuditRequests.Last().UserId);
        Assert.Empty(cut.FindAll("[data-testid=audit-error], [data-testid=audit-message]"));
        Assert.EndsWith(address, Nav.Uri);

        // It was read: a page turned in vain keeps the entries, as before.
        Admin.Unreachable = "Can't reach the AKML server.";
        cut.Find("[data-testid=audit-next]").Click();
        cut.WaitForAssertion(() => Assert.Equal("Can't reach the AKML server.", Where(cut, "audit-message")));
        Assert.Equal("1–100 of 201", Where(cut, "audit-range"));
    }

    /// <summary>The list was not on screen when the connection came back, so nothing read it again.</summary>
    [Fact]
    public async Task The_audit_log_that_failed_behind_another_tab_is_read_when_its_tab_is_opened()
    {
        Nav.NavigateTo("admin/activity?tab=history");
        Admin.Unreachable = "Can't reach the AKML server.";
        Bridge.SetState(BridgeState.Reconnecting);
        var cut = Render();
        Admin.Unreachable = null;
        await cut.InvokeAsync(() => Bridge.SetState(BridgeState.Open));
        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll("[data-testid=activity-user-list] a")));

        cut.Find("[data-testid=activity-tab-audit]").Click();

        cut.WaitForAssertion(() => Assert.Equal("1–100 of 201", Where(cut, "audit-range")));
        Assert.Empty(cut.FindAll("[data-testid=audit-error]"));
    }

    [Fact]
    public async Task An_address_opened_during_a_read_that_fails_shows_no_entries_of_the_one_before_either()
    {
        Nav.NavigateTo("admin/activity?user=gone");
        var cut = Render();
        Admin.Gate = new TaskCompletionSource();
        Admin.Unreachable = "Can't reach the AKML server.";
        var next = cut.Find("[data-testid=audit-next]").ClickAsync(new());
        Nav.NavigateTo("admin/activity");
        Admin.Gate.SetResult();
        await next.WaitAsync(TimeSpan.FromSeconds(10));
        cut.WaitForAssertion(() => Assert.Equal("Can't reach the AKML server.", Where(cut, "audit-error")));
        Assert.Empty(cut.FindAll("[data-testid^=audit-row-]"));
    }

    // UI test 2026-12-29, CC-5: the User filter offered only "All users" and nothing said why.
    [Fact]
    public void The_audit_log_says_beside_the_filter_that_the_users_could_not_be_read()
    {
        Admin.DirectoryFails = true;
        Nav.NavigateTo("admin/activity?user=gone");
        var cut = Render();
        Assert.Equal("1–100 of 201", Where(cut, "audit-range"));
        var filters = cut.Find(".akml-admin-filters");
        Assert.Contains("The list of users could not be read", filters.QuerySelector("[data-testid=audit-users-error]")!.TextContent);
        Assert.Equal("alert", filters.QuerySelector("[data-testid=audit-users-error]")!.GetAttribute("role"));
        Assert.Equal("Name not available", cut.Find("[data-testid=audit-user] option[value=gone]").TextContent);   // it said "Loading…" for good

        var asked = Admin.AuditRequests.Count;
        Admin.DirectoryFails = false;
        cut.Find("[data-testid=audit-users-retry]").Click();
        Assert.Empty(cut.FindAll("[data-testid=audit-users-error]"));
        Assert.Equal("ana (deleted account)", cut.Find("[data-testid=audit-user] option[value=gone]").TextContent);
        Assert.Equal(asked, Admin.AuditRequests.Count);   // the entries stay
    }

    // CC-4: the entries were there, and the page went on saying "Loading…", with its buttons dimmed, until the names came too.
    [Fact]
    public async Task The_entries_do_not_wait_for_the_names()
    {
        (Admin.Gate, Admin.DirectoryGate) = (new TaskCompletionSource(), new TaskCompletionSource());
        var cut = Render();
        Admin.Gate.SetResult();
        await cut.WaitForAssertionAsync(() => Assert.Equal("1–100 of 201", Where(cut, "audit-range")));
        Assert.False(Dimmed(cut, "audit-next"));
        Admin.DirectoryGate.SetResult();
        await cut.WaitForAssertionAsync(() => Assert.Contains("ana (deleted account)", cut.Find("[data-testid=audit-user]").TextContent));
    }

    // When nothing could be read there is one message with one Try again, and it reads both.
    [Fact]
    public void One_message_is_enough_when_the_entries_could_not_be_read_either()
    {
        var serve = Admin.AuditAnswer;
        Admin.DirectoryFails = true;
        Admin.AuditAnswer = _ => new() { Message = "The AKML server did not answer." };
        var cut = Render();
        Assert.Single(cut.FindAll("[role=alert]"));
        Admin.DirectoryFails = false;
        Admin.AuditAnswer = serve;
        cut.Find("[data-testid=audit-retry]").Click();
        Assert.Empty(cut.FindAll("[role=alert]"));
        Assert.Contains("ana (deleted account)", cut.Find("[data-testid=audit-user]").TextContent);
    }

    [Theory]
    [InlineData("tab=nothing&skip=-5&upto=x&from=yesterday&to=&outcome=odd&other=1", 0)]
    [InlineData("from=2026-12-04T00:00&to=2026-12-01T00:00", 0)]
    [InlineData("skip=5000&upto=9", 0)]
    [InlineData("skip=99999999999999", 0)]
    public void An_address_that_makes_no_sense_opens_the_page_all_the_same(string query, int offset)
    {
        Admin.AuditAnswer = r => new() { SnapshotId = 9, Total = 201, Entries = r.Offset >= 201 ? Array.Empty<AuditEntryDto>() : Enumerable.Range(r.Offset + 1, Math.Min(100, 201 - r.Offset)).Select(Entry).ToArray() };
        Nav.NavigateTo("admin/activity?" + query);
        var cut = Render();
        Assert.Equal(offset, Admin.AuditRequests.Last().Offset);
        Assert.Equal("1–100 of 201", Where(cut, "audit-range"));
        Assert.Empty(cut.FindAll("[data-testid=audit-message]"));
    }

    // The answer of a page turned just before the person went on would have brought them back here.
    [Fact]
    public async Task A_late_answer_does_not_bring_the_person_back()
    {
        Nav.NavigateTo("admin/activity");
        var cut = Render();
        Admin.Gate = new TaskCompletionSource();
        var next = cut.Find("[data-testid=audit-next]").ClickAsync(new());
        Nav.NavigateTo("history?user=gone");
        Admin.Gate.SetResult();
        await next.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.EndsWith("/history?user=gone", Nav.Uri);
    }

    // A filter that is on must not read as "All users".
    [Fact]
    public void An_address_with_a_user_nobody_knows_says_so_in_the_filter()
    {
        Nav.NavigateTo("admin/activity?user=nobody");
        var cut = Render();
        Assert.Equal("nobody", Admin.AuditRequests.Last().UserId);
        Assert.Equal("Unknown user", cut.Find("[data-testid=audit-user] option[value=nobody]").TextContent);
    }

    // IIS answers 404 to a query of more than 2,048 characters, and the reload of such an address is a request.
    [Fact]
    public void A_filter_too_long_for_an_address_is_not_put_into_it()
    {
        Nav.NavigateTo("admin/activity");
        var cut = Render();
        cut.Find("[data-testid=audit-text]").Change(new string('x', 3000));
        cut.Find("[data-testid=audit-filter]").Click();
        Assert.Equal(3000, Admin.AuditRequests.Last().Text!.Length);
        Assert.EndsWith("/admin/activity", Nav.Uri);
        cut.Find("[data-testid=activity-tab-saved]").Click();
        Assert.EndsWith("/admin/activity?tab=saved", Nav.Uri);
        cut.Find("[data-testid=activity-tab-audit]").Click();
        cut.Find("[data-testid=audit-next]").Click();
        Assert.Equal(3000, Admin.AuditRequests.Last().Text!.Length);
    }

    // UI test 2026-12-29, AD-43.
    [Fact]
    public void The_people_to_review_are_in_name_order_and_a_box_finds_one()
    {
        Nav.NavigateTo("admin/activity?tab=history");
        Admin.DirectoryUsers = new[]
        {
            new DirectoryUserDto { Id = "gone", Username = "ana", IsDeleted = true },
            new DirectoryUserDto { Id = "z", Username = "adam", DisplayName = "Zoe Adam" },
            new DirectoryUserDto { Id = "l", Username = "zz", DisplayName = "ليلى" },
            new DirectoryUserDto { Id = "b", Username = "zed", DisplayName = "Bob" },
        };
        var cut = Render();
        string[] Names() => cut.FindAll("[data-testid=activity-user-list] a").Select(a => a.TextContent).ToArray();
        Assert.Equal(new[] { "Bob (zed)", "Zoe Adam (adam)", "ليلى (zz)", "ana (deleted account)" }, Names());
        var box = cut.Find("[data-testid=activity-user-search]");
        Assert.Equal("Find a user", box.GetAttribute("aria-label"));
        box.Input(" ADAM ");
        Assert.Equal(new[] { "Zoe Adam (adam)" }, Names());
        cut.Find("[data-testid=activity-user-search]").Input("ليل");
        Assert.Equal(new[] { "ليلى (zz)" }, Names());
        // The text comes back with the tab.
        cut.Find("[data-testid=activity-user-search]").Change("ليل");
        var back = Render();
        Assert.Equal("ليل", back.Find("[data-testid=activity-user-search]").GetAttribute("value"));
        Assert.Single(back.FindAll("[data-testid=activity-user-list] a"));
        cut.Find("[data-testid=activity-user-search]").Input("nobody");
        Assert.Empty(Names());
        Assert.Contains("No user matches “nobody”.", Where(cut, "activity-user-nomatch"));
    }

    private sealed class Downloads : IFileDownloader
    {
        public string? Text { get; private set; }
        public int Count { get; private set; }
        public Task DownloadTextAsync(string fileName, string mimeType, string text, bool withBom) { Text = text; Count++; return Task.CompletedTask; }
    }
}
