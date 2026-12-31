using AkmlSql.Web.Services;
using Bunit;
using Xunit;

namespace AkmlSql.Web.Tests.Settings;

/// <summary>
/// UI review 2026-12-03 (PS9) — a number setting refuses 0, a negative, a decimal or nothing with a message that names
/// the setting and its range, and the box goes back to the value that is saved. Before, the box kept the typed 0 with no
/// word while the saved limit stayed 1,000, and Wait after typing took -5 silently and 999999 without a limit.
/// </summary>
public sealed class NumberSettingsTests : IDisposable
{
    private readonly SettingsPageHost _host = new();

    public void Dispose() => _host.Dispose();

    private async Task<ExecutionSettings> SavedQueriesAsync() => await new ExecutionSettingsStore(_host.Stores.Db).GetAsync();

    [Theory]
    [InlineData("0")]
    [InlineData("-5")]
    [InlineData("1.5")]
    [InlineData("")]
    public async Task The_row_limit_refuses_a_value_that_is_not_a_whole_number_of_at_least_one(string typed)
    {
        var cut = _host.Open("settings/queries");

        cut.Find("#setting-queries-max-rows-control").Change(typed);

        Assert.Equal(1000, (await SavedQueriesAsync()).MaxRows);
        cut.WaitForAssertion(() =>
        {
            Assert.Equal("1000", cut.Find("#setting-queries-max-rows-control").GetAttribute("value"));
            var error = cut.Find("#setting-queries-max-rows-control-error");
            Assert.Equal("Default row limit needs a whole number from 1 to 100,000. It stays 1,000 rows.", error.TextContent);
            Assert.Equal("alert", error.GetAttribute("role"));
            Assert.Contains("setting-queries-max-rows-control-error",
                cut.Find("#setting-queries-max-rows-control").GetAttribute("aria-describedby") ?? "");
        });
        Assert.DoesNotContain(_host.Notifications.Sent, n => n.Kind == NotificationKind.Success);
    }

    [Fact]
    public async Task A_valid_row_limit_after_a_refused_one_is_saved_and_clears_the_message()
    {
        var cut = _host.Open("settings/queries");
        cut.Find("#setting-queries-max-rows-control").Change("0");
        cut.WaitForElement("#setting-queries-max-rows-control-error");

        cut.Find("#setting-queries-max-rows-control").Change("500");

        Assert.Equal(500, (await SavedQueriesAsync()).MaxRows);
        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll("#setting-queries-max-rows-control-error")));
        Assert.Equal("setting-queries-max-rows-help", cut.Find("#setting-queries-max-rows-control").GetAttribute("aria-describedby"));
    }

    [Fact]
    public async Task A_row_limit_over_the_maximum_is_refused_and_the_box_shows_what_is_saved()
    {
        var cut = _host.Open("settings/queries");

        cut.Find("#setting-queries-max-rows-control").Change("100001");

        Assert.Equal(1000, (await SavedQueriesAsync()).MaxRows);
        cut.WaitForAssertion(() => Assert.Equal("1000", cut.Find("#setting-queries-max-rows-control").GetAttribute("value")));
        Assert.Equal("Default row limit needs a whole number from 1 to 100,000. It stays 1,000 rows.", cut.Find("#setting-queries-max-rows-control-error").TextContent);
        Assert.Empty(_host.Notifications.Sent);

        cut.Find("#setting-queries-max-rows-control").Change("100000");
        Assert.Equal(100_000, (await SavedQueriesAsync()).MaxRows);
    }

    /// <summary>UI test 2026-12-29 (CB-4): one is not a plural.</summary>
    [Fact]
    public void One_row_and_one_second_are_counted_as_one()
    {
        var cut = _host.Open("settings/queries");

        cut.Find("#setting-queries-max-rows-control").Change("1");
        cut.Find("#setting-queries-timeout-control").Change("1");
        cut.Find("#setting-queries-max-rows-control").Change("0");

        Assert.Contains(_host.Notifications.Sent, n => n.Text == "Default row limit: 1 row.");
        Assert.Contains(_host.Notifications.Sent, n => n.Text == "Command timeout: 1 second.");
        cut.WaitForAssertion(() => Assert.EndsWith(" It stays 1 row.", cut.Find("#setting-queries-max-rows-control-error").TextContent));
    }

    [Fact]
    public async Task The_timeout_refuses_zero_with_a_message()
    {
        var cut = _host.Open("settings/queries");

        cut.Find("#setting-queries-timeout-control").Change("0");

        Assert.Equal(30, (await SavedQueriesAsync()).CommandTimeoutSeconds);
        cut.WaitForAssertion(() =>
        {
            Assert.Equal("30", cut.Find("#setting-queries-timeout-control").GetAttribute("value"));
            Assert.Equal("Command timeout needs a whole number from 1 to 600. It stays 30 seconds.",
                cut.Find("#setting-queries-timeout-control-error").TextContent);
        });
    }

    [Theory]
    [InlineData("-5")]
    [InlineData("99")]
    [InlineData("250.5")]
    public async Task Wait_after_typing_refuses_a_value_under_100_ms_or_a_decimal(string typed)
    {
        var cut = _host.Open("settings/ai-assistance");
        var box = cut.WaitForElement("[data-testid=ai-ghost-delay]");
        var before = (await _host.Stores.Features.GetAsync()).GhostTextDelayMs;

        box.Change(typed);

        Assert.Equal(before, (await _host.Stores.Features.GetAsync()).GhostTextDelayMs);
        cut.WaitForAssertion(() =>
        {
            Assert.Equal(before.ToString(), cut.Find("[data-testid=ai-ghost-delay]").GetAttribute("value"));
            Assert.Equal($"Wait after typing needs a whole number from 100 to 5,000. It stays {before:N0} ms.",
                cut.Find("[data-testid=ai-ghost-delay-error]").TextContent);
        });
    }

    [Fact]
    public async Task Wait_after_typing_has_an_upper_limit()
    {
        var cut = _host.Open("settings/ai-assistance");

        var before = (await _host.Stores.Features.GetAsync()).GhostTextDelayMs;

        cut.WaitForElement("[data-testid=ai-ghost-delay]").Change("999999");

        Assert.Equal(before, (await _host.Stores.Features.GetAsync()).GhostTextDelayMs);
        Assert.Equal("5000", cut.Find("[data-testid=ai-ghost-delay]").GetAttribute("max"));
        cut.WaitForAssertion(() => Assert.Equal(before.ToString(), cut.Find("[data-testid=ai-ghost-delay]").GetAttribute("value")));
        Assert.StartsWith("Wait after typing needs a whole number from 100 to 5,000.", cut.Find("[data-testid=ai-ghost-delay-error]").TextContent);
    }

    [Fact]
    public async Task Most_requests_refuses_zero_with_a_message()
    {
        var cut = _host.Open("settings/ai-assistance");
        var before = (await _host.Stores.Features.GetAsync()).GhostTextMaxRequestsPer3s;

        cut.WaitForElement("[data-testid=ai-ghost-rate]").Change("0");

        Assert.Equal(before, (await _host.Stores.Features.GetAsync()).GhostTextMaxRequestsPer3s);
        cut.WaitForAssertion(() =>
            Assert.StartsWith("Most requests per 3 seconds needs a whole number from 1 to ", cut.Find("[data-testid=ai-ghost-rate-error]").TextContent));
    }
}
