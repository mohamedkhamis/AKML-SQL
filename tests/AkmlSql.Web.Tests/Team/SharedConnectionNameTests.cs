using AkmlSql.Core;
using AkmlSql.Core.Ipc.Messages;
using AkmlSql.Core.Team;
using AkmlSql.Web.Services;
using AkmlSql.Web.Shared;
using AkmlSql.Web.Tests.Bridge;
using Bunit;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace AkmlSql.Web.Tests.Team;

/// <summary>
/// UI test 2026-12-29, CB-3: only the editor read the list of shared connections, so on every other page opened by its address the status
/// bar named the server behind a shared connection instead of the connection.
/// </summary>
public sealed class SharedConnectionNameTests : BunitContext
{
    private readonly FakeEngineBridge _bridge = new();
    private readonly FakeTeamConnections _team = new();
    private readonly SqlConnectionService _sql;

    public SharedConnectionNameTests()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        _bridge.SetState(BridgeState.Open);
        var adapter = new InMemoryIndexedDbAdapter();
        _sql = new SqlConnectionService(_bridge, new FakeDiagnosticsRingBuffer(), _team);
        Services.AddSingleton<IEngineBridge>(_bridge);
        Services.AddSingleton<ISchemaSync>(new FakeSchemaSync());
        Services.AddSingleton<ISchemaCacheStore>(new SchemaCacheStore(adapter));
        Services.AddSingleton<ISqlConnectionService>(_sql);
        Services.AddSingleton<ISavedSqlConnectionStore>(new SavedSqlConnectionStore(adapter));
        Services.AddSingleton<IConnectionManagerController>(new ConnectionManagerController());
        Services.AddSingleton<IEngineAutoConnect>(new NoFailureAutoConnect());
        Services.AddSingleton<ITeamConnections>(_team);
    }

    private static readonly ConnectionTarget Shared =
        new(DatabaseKind.SqlServer, "sql01", "Sales", WindowsAuth: false, SavedConnectionId: "shared-s1", SharedConnectionId: "s1");

    private void ListHas(string name) =>
        _team.SharedList.Add(new SharedConnectionSummaryDto { Id = "s1", Name = name, Server = "sql01", DefaultDatabase = "Sales", Level = GrantLevels.Read });

    private static string Label(IRenderedComponent<StatusBar> bar) => bar.Find("[data-testid=status-connection]").TextContent.Trim();

    [Fact]
    public async Task The_status_bar_names_the_shared_connection_on_a_page_that_never_read_the_list()
    {
        _team.WhileRefreshing = () => { _team.SharedList.Clear(); ListHas("Sales (prod)"); _team.RaiseChanged(); };
        var bar = Render<StatusBar>();

        await bar.InvokeAsync(() => _sql.ConnectAsync(Shared, CancellationToken.None));

        bar.WaitForAssertion(() => Assert.Equal("Sales (prod) · Sales", Label(bar)));
        Assert.Contains("Sales (prod)", bar.Find("[data-testid=status-connection]").GetAttribute("title"));
        Assert.Equal(1, _team.Refreshes);
        Assert.Equal(GrantLevels.Read, _sql.ActiveSession.GrantLevel);   // what the results grid may offer was not known either
    }

    [Fact]
    public async Task Until_the_list_is_there_the_server_is_not_named_for_it()
    {
        _team.RefreshFails = true;
        var bar = Render<StatusBar>();
        await bar.InvokeAsync(() => _sql.ConnectAsync(Shared, CancellationToken.None));

        bar.WaitForAssertion(() => Assert.Equal("Shared connection · Sales", Label(bar)));
        Assert.DoesNotContain("sql01", bar.Markup);

        // The link came back: asked again.
        _team.RefreshFails = false;
        _team.WhileRefreshing = () => { _team.WhileRefreshing = null; ListHas("Sales (prod)"); _team.RaiseChanged(); };
        await bar.InvokeAsync(() => _bridge.SetState(BridgeState.Open));
        bar.WaitForAssertion(() => Assert.Equal("Sales (prod) · Sales", Label(bar)));
    }

    [Fact]
    public async Task A_new_name_shows_at_once_and_a_known_list_is_not_read_again()
    {
        ListHas("Sales (prod)");
        var bar = Render<StatusBar>();
        await bar.InvokeAsync(() => _sql.ConnectAsync(Shared, CancellationToken.None));
        bar.WaitForAssertion(() => Assert.Equal("Sales (prod) · Sales", Label(bar)));
        Assert.Equal(0, _team.Refreshes);

        _team.SharedList.Clear();
        ListHas("Sales live");
        await bar.InvokeAsync(_team.RaiseChanged);
        bar.WaitForAssertion(() => Assert.Equal("Sales live · Sales", Label(bar)));
    }
}
