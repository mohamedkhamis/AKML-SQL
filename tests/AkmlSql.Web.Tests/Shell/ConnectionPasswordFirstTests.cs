using AkmlSql.Core;
using AkmlSql.Web.Services;
using AkmlSql.Web.Shared;
using Bunit;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace AkmlSql.Web.Tests.Shell;

/// <summary>
/// UI test 2026-12-29, CX-4 — after a reload a run asks for the password of its tab's connection. The keyboard was in Display name,
/// so the password was typed there, in clear text, and Enter did nothing.
/// </summary>
public sealed class ConnectionPasswordFirstTests : BunitContext
{
    private readonly FakeSaveConnectionService _sql = new() { EngineSupportsPostgres = true };
    private readonly SavedSqlConnectionStore _store = new(new InMemoryIndexedDbAdapter());
    private readonly ConnectionManagerController _controller = new();
    private readonly BunitJSModuleInterop _module;
    private readonly List<bool> _closed = new();

    public ConnectionPasswordFirstTests()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        _module = JSInterop.SetupModule("./js/akml-connection-manager.js");
        _module.Mode = JSRuntimeMode.Loose;
        Services.AddSingleton<ISqlConnectionService>(_sql);
        Services.AddSingleton<ISavedSqlConnectionStore>(_store);
        Services.AddSingleton<IConnectionManagerController>(_controller);
        Services.AddSingleton<IDialogService>(new FakeDialogService());
        Services.AddSingleton<INotificationService>(new FakeNotificationService());
        _controller.Closed += _closed.Add;
    }

    private static ConnectionBinding Binding(DatabaseKind kind, string? savedId = null) => kind == DatabaseKind.PostgreSql
        ? new() { Kind = kind, Server = "db1", Port = 5432, Database = "sales", Login = "app", SslMode = "prefer", SavedConnectionId = savedId }
        : new() { Kind = kind, Server = "sql01", Database = "Sales", WindowsAuth = false, Login = "app", SavedConnectionId = savedId };

    private async Task<IRenderedComponent<ConnectionManagerModal>> OpenAsync(Action open)
    {
        var cut = Render<ConnectionManagerModal>();
        await cut.InvokeAsync(open);
        cut.WaitForElement("[data-testid=connection-manager]");
        return cut;
    }

    private string Start => (string)_module.Invocations["focusFirst"].Single().Arguments[1]!;

    [Theory]
    [InlineData(DatabaseKind.PostgreSql, false)]
    [InlineData(DatabaseKind.PostgreSql, true)]
    [InlineData(DatabaseKind.SqlServer, false)]
    [InlineData(DatabaseKind.SqlServer, true)]
    public async Task A_run_that_needs_the_password_starts_in_its_box_and_Enter_connects(DatabaseKind kind, bool saved)
    {
        string? id = null;
        if (saved)
        {
            var row = kind == DatabaseKind.PostgreSql
                ? new SavedSqlConnection { Name = "Sales", Kind = kind, Server = "db1", Port = 5432, Database = "sales", Login = "app", SslMode = "prefer" }
                : new SavedSqlConnection { Name = "Sales", Server = "sql01", Database = "Sales", WindowsAuth = false, Login = "app" };
            await _store.AddAsync(row);
            id = row.Id;
        }
        var cut = await OpenAsync(() => _controller.Open(new SqlSessionState(), Binding(kind, id)));

        Assert.Equal("#conn-pg-password, #conn-password", Start);
        var box = cut.Find("input[type=password]");
        var why = cut.Find("[data-testid=conn-password-wanted]");
        Assert.Equal("Enter the password to reconnect.", why.TextContent);
        Assert.Equal(why.Id, box.GetAttribute("aria-describedby"));

        box.Input("s3cret");
        cut.Find("input[type=password]").KeyDown(new KeyboardEventArgs { Key = "Enter", Repeat = true });
        cut.Find("input[type=password]").KeyDown(new KeyboardEventArgs { Key = "Enter", IsComposing = true });
        Assert.Empty(_sql.Connected);
        cut.Find("input[type=password]").KeyDown("Enter");

        cut.WaitForAssertion(() => Assert.Equal(new[] { true }, _closed));   // the waiting run goes on
        Assert.Equal("s3cret", Assert.Single(_sql.Connected).Password);
    }

    [Fact]
    public async Task A_refused_password_keeps_the_dialog_and_Enter_tries_the_next_one_once()
    {
        _sql.Refusal = t => t.Password == "right" ? null : "Login failed for user 'app'.";
        var cut = await OpenAsync(() => _controller.Open(new SqlSessionState(), Binding(DatabaseKind.SqlServer)));
        cut.Find("#conn-password").Input("wrong");
        cut.Find("#conn-password").KeyDown("Enter");
        cut.WaitForAssertion(() => Assert.Contains("Login failed", cut.Markup));

        _sql.ConnectGate = new();
        cut.Find("#conn-password").Input("right");
        cut.Find("#conn-password").KeyDown("Enter");
        cut.Find("#conn-password").KeyDown("Enter");   // it is on its way
        await cut.InvokeAsync(() => _sql.ConnectGate.SetResult(new ConnectResult(true)));

        cut.WaitForAssertion(() => Assert.Equal(new[] { true }, _closed));
        Assert.Equal(new[] { "wrong", "right" }, _sql.Connected.Select(t => t.Password));
    }

    [Fact]
    public async Task A_tab_missing_its_password_starts_there_too_and_keeps_its_own_words()
    {
        _sql.ActiveSession = new SqlSessionState { PasswordMissing = true, PasswordMissingFor = Binding(DatabaseKind.SqlServer) };
        var cut = await OpenAsync(() => _controller.Open());
        Assert.Equal("#conn-pg-password, #conn-password", Start);
        Assert.Empty(cut.FindAll("[data-testid=conn-password-wanted]"));
        Assert.Equal(cut.Find("[data-testid=conn-sql-missing-hint]").Id, cut.Find("#conn-password").GetAttribute("aria-describedby"));
    }

    [Fact]
    public async Task Any_other_opening_starts_in_Display_name_and_Enter_in_the_password_box_does_nothing()
    {
        // Settings > Connections > Connect…: to look at, or to connect, a saved connection.
        var cut = await OpenAsync(() => _controller.Open(null, Binding(DatabaseKind.SqlServer)));
        Assert.StartsWith("#conn-name", Start);
        Assert.Empty(cut.FindAll("[data-testid=conn-password-wanted]"));
        Assert.Null(cut.Find("#conn-password").GetAttribute("aria-describedby"));
        cut.Find("#conn-password").Input("s3cret");
        cut.Find("#conn-password").KeyDown("Enter");
        Assert.Empty(_sql.Connected);
    }

    [Fact]
    public async Task With_nothing_to_type_or_another_connection_picked_nothing_is_asked()
    {
        var windows = await OpenAsync(() => _controller.Open(new SqlSessionState(), new ConnectionBinding { Server = "sql01", Database = "Sales", WindowsAuth = true }));
        Assert.StartsWith("#conn-name", Start);
        await windows.InvokeAsync(() => windows.Find("[data-testid=conn-close-btn]").Click());

        await windows.InvokeAsync(() => _controller.Open(new SqlSessionState(), Binding(DatabaseKind.SqlServer)));
        windows.WaitForElement("[data-testid=conn-password-wanted]");
        windows.Find("[data-testid=conn-new-btn]").Click();
        Assert.Empty(windows.FindAll("[data-testid=conn-password-wanted]"));
    }
}
