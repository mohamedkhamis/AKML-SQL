using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using AkmlSql.Web.Services;
using AkmlSql.Web.Shared;
using Bunit;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.JSInterop;
using Xunit;

namespace AkmlSql.Web.Tests.Shell;

/// <summary>
/// UI test 2026-12-29, SI-1: the palette goes with the workspace now, which the sign-in page can replace while the palette's
/// script still loads. Going on then ended in the crash bar, and left its commands behind.
/// </summary>
public class CommandPaletteLifetimeTests : BunitContext
{
    [Fact]
    public async Task A_palette_that_goes_while_its_script_loads_starts_nothing()
    {
        var registry = new CommandRegistry();
        var adapter = new InMemoryIndexedDbAdapter();
        var js = new SlowScript();
        Services.AddSingleton<ICommandRegistry>(registry);
        Services.AddSingleton<IThemeService>(new ThemeService(adapter, new NoopApplier()));
        Services.AddSingleton<ISchemaCacheStore>(new SchemaCacheStore(adapter));
        Services.AddSingleton<IConnectionManagerController>(new ConnectionManagerController());
        Services.AddSingleton<IDialogService>(new FakeDialogService());
        Services.AddSingleton<IJSRuntime>(js);
        Render<CommandPalette>();

        await DisposeComponentsAsync();
        js.Module.SetResult(js);
        await Task.Delay(50);

        Assert.DoesNotContain("init", js.Calls);
        Assert.Empty(registry.Snapshot());
    }

    private sealed class NoopApplier : IThemeApplier
    {
        public Task ApplyAsync(ThemeMode mode) => Task.CompletedTask;
        public Task ForgetAsync() => Task.CompletedTask;
    }

    private sealed class SlowScript : IJSRuntime, IJSObjectReference
    {
        public TaskCompletionSource<object> Module { get; } = new();
        public List<string> Calls { get; } = new();

        public async ValueTask<TValue> InvokeAsync<TValue>(string identifier, object?[]? args)
        {
            Calls.Add(identifier);
            return identifier == "import" ? (TValue)await Module.Task : default!;
        }

        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, CancellationToken cancellationToken, object?[]? args) =>
            InvokeAsync<TValue>(identifier, args);

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
