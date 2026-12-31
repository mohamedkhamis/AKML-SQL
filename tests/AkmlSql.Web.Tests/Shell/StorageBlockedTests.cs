using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using AkmlSql.Web.Services;
using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.JSInterop;
using Xunit;

namespace AkmlSql.Web.Tests.Shell;

/// <summary>UI test 2026-12-29, CN-20: a browser that does not store data for this address gets a page that says so, and nothing else starts.</summary>
public class StorageBlockedTests : BunitContext
{
    private IRenderedComponent<App> RenderWith(StorageProblem problem)
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        // Only the adapter is registered: the page must not ask for a service that reads a store or talks to the engine.
        Services.AddSingleton<IIndexedDbAdapter>(new BlockedAdapter(problem));
        return Render<App>();
    }

    [Fact]
    public void Says_that_the_app_needs_site_data_for_this_address_and_what_the_browser_answered()
    {
        var page = RenderWith(new StorageProblem("SecurityError", "The user denied permission to access the database."));

        var text = page.Find("[data-testid='storage-blocked']").TextContent;
        Assert.Contains("does not let AKML SQL store data", page.Find("h1").TextContent);
        Assert.Contains("allow cookies and site data for this address", text);
        Assert.Contains("http://localhost", text);
        Assert.Equal("The browser said: SecurityError: The user denied permission to access the database.",
            page.Find("[data-testid='storage-detail']").TextContent);
    }

    [Theory]
    [InlineData(StorageProblem.UpgradeBlocked, "Close the other tabs")]
    [InlineData(StorageProblem.NewerVersion, "Ctrl+F5")]
    [InlineData(StorageProblem.NewerVersion, "Install the newer version there, or remove this site's data")]   // RT-6: the server went back to an older one
    [InlineData(StorageProblem.Full, "Free some disk space")]
    public void Another_cause_gets_advice_that_helps_and_no_word_about_permissions(string name, string advice)
    {
        var page = RenderWith(new StorageProblem(name, ""));

        var text = page.Find("[data-testid='storage-blocked']").TextContent;
        Assert.Contains(advice, text);
        Assert.DoesNotContain("allow cookies", text);
        Assert.Equal("The browser said: " + name, page.Find("[data-testid='storage-detail']").TextContent);
    }

    [Fact]
    public void Reload_loads_the_same_address_again()
    {
        var page = RenderWith(new StorageProblem("SecurityError", "no"));
        var nav = (Bunit.TestDoubles.BunitNavigationManager)Services.GetRequiredService<NavigationManager>();

        page.Find("[data-testid='storage-reload']").Click();

        Assert.Contains(nav.History, h => h.Options.ForceLoad && h.Uri == nav.BaseUri);
    }

    [Fact]
    public async Task The_adapter_keeps_the_answer_of_the_browser()
    {
        var module = JSInterop.SetupModule("./js/akml-indexeddb.js");
        module.Setup<StorageProblem?>("probe").SetResult(new StorageProblem("SecurityError", "denied"));
        var adapter = new JsIndexedDbAdapter(JSInterop.JSRuntime);

        await adapter.ProbeAsync();

        Assert.Equal(new StorageProblem("SecurityError", "denied"), adapter.Problem);
    }

    [Fact]
    public async Task A_script_that_did_not_load_is_not_called_blocked_storage()
    {
        var module = JSInterop.SetupModule("./js/akml-indexeddb.js");
        module.Setup<StorageProblem?>("probe").SetException(new JSException("Failed to fetch"));
        var adapter = new JsIndexedDbAdapter(JSInterop.JSRuntime);

        await adapter.ProbeAsync();

        Assert.Null(adapter.Problem);
    }

    private sealed class BlockedAdapter : IIndexedDbAdapter
    {
        public BlockedAdapter(StorageProblem problem) => Problem = problem;

        public StorageProblem? Problem { get; }

        public Task<string?> GetAsync(string store, string key) => throw new InvalidOperationException("Nothing may read a store.");
        public Task SetAsync(string store, string key, string valueJson) => throw new InvalidOperationException();
        public Task DeleteAsync(string store, string key) => throw new InvalidOperationException();
        public Task<IReadOnlyList<KeyValuePair<string, string>>> ListAsync(string store) => throw new InvalidOperationException();
        public Task ClearAsync(string store) => throw new InvalidOperationException();
    }
}
