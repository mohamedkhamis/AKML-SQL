using AkmlSql.Web.Services;
using AkmlSql.Web.Shared;
using AkmlSql.Web.Tests.Bridge;
using Bunit;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace AkmlSql.Web.Tests.Services;

/// <summary>
/// Spec 041 (T024, research R38, FR-027/FR-042) — a command can say it is not available right now
/// (Execute while a query runs) and whether it is on (a visible panel). The command palette shows a
/// disabled command but never runs it, and marks a checked command. Commands that say neither behave
/// exactly as before.
/// </summary>
public sealed class CommandRegistryStateTests : BunitContext
{
    private readonly CommandRegistry _registry = new();

    public CommandRegistryStateTests()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        var adapter = new InMemoryIndexedDbAdapter();
        Services.AddSingleton<ICommandRegistry>(_registry);
        Services.AddSingleton<IThemeService>(new ThemeService(adapter, new NoopApplier()));
        _schemaCache = new SchemaCacheStore(adapter);
        Services.AddSingleton<ISchemaCacheStore>(_schemaCache);
        Services.AddSingleton<IConnectionManagerController>(new ConnectionManagerController());
        Services.AddSingleton<IDialogService>(_dialogs);
        Services.AddSingleton<IEngineBridge>(_bridge);
        Services.AddSingleton<IWorkspaceStatus>(_status);
        Services.AddSingleton<INotificationService>(_notes);
    }

    private readonly FakeEngineBridge _bridge = new();
    private readonly WorkspaceStatus _status = new();
    private readonly FakeNotificationService _notes = new();

    private readonly FakeDialogService _dialogs = new();
    private readonly SchemaCacheStore _schemaCache;

    private sealed class NoopApplier : IThemeApplier
    {
        public Task ApplyAsync(ThemeMode mode) => Task.CompletedTask;
        public Task ForgetAsync() => Task.CompletedTask;
    }

    private IRenderedComponent<CommandPalette> OpenPalette(string query)
    {
        var cut = Render<CommandPalette>();
        cut.InvokeAsync(() => cut.Instance.Open(commandMode: true));
        cut.WaitForElement("[data-testid=command-palette-input]").Input(query);
        return cut;
    }

    [Fact]
    public void A_command_with_no_state_is_enabled_and_unchecked_by_default()
    {
        var action = new CommandAction { Id = "x", Title = "Plain", Group = CommandGroup.Action, Run = () => Task.CompletedTask };

        Assert.True(action.IsAvailable);
        Assert.False(action.IsOn);
    }

    [Fact]
    public void A_disabled_command_is_shown_disabled_and_Enter_does_not_run_it()
    {
        int runs = 0;
        _registry.Register(new[]
        {
            new CommandAction
            {
                Id = "editor:execute", Title = "Execute", Group = CommandGroup.Action, Shortcut = "F5",
                IsEnabled = () => false,
                Run = () => { runs++; return Task.CompletedTask; },
            },
        });

        var cut = OpenPalette("Execute");

        var row = cut.WaitForElement("[data-testid=command-palette-row]");
        Assert.Equal("true", row.GetAttribute("aria-disabled"));
        cut.Find("[data-testid=command-palette-input]").KeyDown(new KeyboardEventArgs { Key = "Enter" });
        row.Click();

        Assert.Equal(0, runs);
        Assert.NotEmpty(cut.FindAll("[data-testid=command-palette]"));   // still open
    }

    // UI test 2026-12-29, GR-17: the reason was only a tooltip under the mouse, and Enter did nothing without a word.
    [Fact]
    public void A_disabled_command_says_why_in_its_row_and_Enter_says_it_again()
    {
        _registry.Register(new[]
        {
            new CommandAction
            {
                Id = "view:toggle-ai", Title = "AI panel", Group = CommandGroup.View, Run = () => Task.CompletedTask,
                IsEnabled = () => false, DisabledReason = () => AiPermission.NotPermittedText,
            },
            new CommandAction { Id = "x", Title = "Schema panel", Group = CommandGroup.View, Run = () => Task.CompletedTask, IsEnabled = () => false },
            new CommandAction { Id = "y", Title = "Results panel", Group = CommandGroup.View, Run = () => Task.CompletedTask },
        });

        var cut = OpenPalette("panel");

        cut.WaitForElement("[data-testid=command-palette-reason]");
        string? Reason(string id) => cut.Find($"[data-action-id='{id}']").QuerySelector("[data-testid=command-palette-reason]")?.TextContent;
        Assert.Equal(AiPermission.NotPermittedText, Reason("view:toggle-ai"));
        Assert.Equal("Not available right now.", Reason("x"));
        Assert.Null(Reason("y"));

        cut.Find("[data-testid=command-palette-input]").Input("AI panel");
        cut.Find("[data-testid=command-palette-input]").KeyDown(new KeyboardEventArgs { Key = "Enter" });
        Assert.Equal(AiPermission.NotPermittedText, cut.Find("[data-testid=command-palette] [role=status]").TextContent);
        cut.Find("[data-testid=command-palette-input]").Input("panel");
        Assert.Equal("", cut.Find("[data-testid=command-palette] [role=status]").TextContent);
    }

    // UI test 2026-12-29, VA-9: aria-label is not allowed on a kbd; the arrows are named by hidden text.
    [Fact]
    public void The_arrow_keys_in_the_footer_are_named_by_text()
    {
        var cut = OpenPalette("");

        var keys = cut.FindAll(".akml-cmd-footer kbd");
        Assert.All(keys, k => Assert.False(k.HasAttribute("aria-label")));
        Assert.Equal(new[] { "Up", "Down", "Enter", "Esc" }, keys.Select(k => k.TextContent.Trim()));
    }

    // UI test 2026-12-29: the palette stayed over the sign-in page when the session ended.
    [Fact]
    public void The_end_of_the_session_closes_the_palette_and_it_does_not_open_over_the_sign_in_page()
    {
        _bridge.SetState(BridgeState.Open);
        var cut = OpenPalette("");

        _bridge.SetState(BridgeState.Disconnected);   // a link that is only down closes nothing
        Assert.NotEmpty(cut.FindAll("[data-testid=command-palette]"));
        cut.InvokeAsync(() => _bridge.SetState(BridgeState.SignInRequired));
        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll("[data-testid=command-palette]")));

        cut.InvokeAsync(() => cut.Instance.Open(commandMode: false));
        Assert.Empty(cut.FindAll("[data-testid=command-palette]"));
        cut.InvokeAsync(() => _bridge.SetState(BridgeState.Open));
        cut.InvokeAsync(() => cut.Instance.Open(commandMode: false));
        cut.WaitForElement("[data-testid=command-palette]");
    }

    // UI test 2026-12-29, VA-1: a contrast theme of Windows hides the choice, and the command said nothing.
    [Theory]
    [InlineData("Theme: Dark", false, "Theme: Dark.")]
    [InlineData("Theme: Dark", true, "Theme: Dark. While a Windows contrast theme is on, high contrast is shown; your choice applies when it is off.")]
    [InlineData("Theme: High contrast", true, "Theme: High contrast.")]
    public void A_theme_command_says_what_was_chosen_and_when_it_applies(string command, bool contrastTheme, string said)
    {
        var module = JSInterop.SetupModule("./js/akml-command-palette.js");
        module.Mode = JSRuntimeMode.Loose;
        module.Setup<bool>("contrastThemeOn").SetResult(contrastTheme);
        var cut = OpenPalette(command);

        cut.WaitForElement("[data-testid=command-palette-row]").Click();

        // The long one is a message: a narrow status bar cut it off.
        cut.WaitForAssertion(() => Assert.Equal(said, _notes.Sent.Count > 0 ? _notes.Sent[0].Text : _status.Notice));
        Assert.Equal(said.Contains("contrast theme is on"), _notes.Sent.Count > 0);
    }

    [Fact]
    public void An_enabled_command_runs_from_Enter()
    {
        int runs = 0;
        _registry.Register(new[]
        {
            new CommandAction
            {
                Id = "editor:execute", Title = "Execute", Group = CommandGroup.Action,
                IsEnabled = () => true,
                Run = () => { runs++; return Task.CompletedTask; },
            },
        });

        var cut = OpenPalette("Execute");
        cut.WaitForElement("[data-testid=command-palette-row]");
        cut.Find("[data-testid=command-palette-input]").KeyDown(new KeyboardEventArgs { Key = "Enter" });

        cut.WaitForAssertion(() => Assert.Equal(1, runs));
    }

    [Fact]
    public void A_checked_command_shows_a_check_mark()
    {
        _registry.Register(new[]
        {
            new CommandAction { Id = "view:toggle-schema", Title = "Schema panel", Group = CommandGroup.Action, IsChecked = () => true, Run = () => Task.CompletedTask },
            new CommandAction { Id = "view:toggle-ai", Title = "AI panel", Group = CommandGroup.Action, IsChecked = () => false, Run = () => Task.CompletedTask },
        });

        var cut = OpenPalette("panel");

        cut.WaitForAssertion(() =>
        {
            var rows = cut.FindAll("[data-testid=command-palette-row]");
            Assert.Equal(2, rows.Count);
            var schema = rows.Single(r => r.TextContent.Contains("Schema panel"));
            var ai = rows.Single(r => r.TextContent.Contains("AI panel"));
            Assert.Equal("true", schema.GetAttribute("aria-checked"));
            Assert.Equal("false", ai.GetAttribute("aria-checked"));
            Assert.NotNull(schema.QuerySelector("use[href$='akml-icon-check']"));
            Assert.Null(ai.QuerySelector("use[href$='akml-icon-check']"));
        });
    }

    [Fact]
    public void A_command_without_IsChecked_carries_no_checked_state()
    {
        _registry.Register(new[]
        {
            new CommandAction { Id = "editor:format", Title = "Format SQL", Group = CommandGroup.Action, Run = () => Task.CompletedTask },
        });

        var cut = OpenPalette("Format");

        var row = cut.WaitForElement("[data-testid=command-palette-row]");
        Assert.Null(row.GetAttribute("aria-checked"));
        Assert.Null(row.GetAttribute("aria-disabled"));
    }

    [Fact]
    public void A_throwing_state_delegate_reads_as_disabled_and_unchecked()
    {
        var action = new CommandAction
        {
            Id = "x", Title = "x", Group = CommandGroup.Action,
            IsEnabled = () => throw new InvalidOperationException(),
            IsChecked = () => throw new InvalidOperationException(),
            Run = () => Task.CompletedTask,
        };

        Assert.False(action.IsAvailable);
        Assert.False(action.IsOn);
    }

    // Spec 041 (T185, R59, SC-012) — clearing every cached schema asks first, in the app.
    [Theory]
    [InlineData(false, 1)]
    [InlineData(true, 0)]
    public async Task Clear_schema_cache_asks_first_and_declining_keeps_the_cache(bool answer, int left)
    {
        await _schemaCache.SetAsync(new SchemaSnapshot { ServerCanonicalIdentity = "srv", DatabaseName = "db", Checksum = "x" });
        _dialogs.ConfirmAnswer = _ => answer;
        var cut = OpenPalette("Clear schema cache");

        cut.WaitForElement("[data-testid=command-palette-row]").Click();

        cut.WaitForAssertion(() => Assert.Single(_dialogs.Confirms));
        var confirm = _dialogs.Confirms[0];
        Assert.Equal("Clear schema cache", confirm.Title);
        Assert.Equal("Clear", confirm.ConfirmLabel);
        Assert.True(confirm.Destructive);
        await cut.InvokeAsync(() => Task.Delay(50));
        Assert.Equal(left, (await _schemaCache.ListAsync()).Count);
        Assert.DoesNotContain(JSInterop.Invocations, i => i.Identifier is "confirm" or "prompt" or "alert");
    }
}
