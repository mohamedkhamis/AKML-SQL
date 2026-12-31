using AkmlSql.Core;
using AkmlSql.Web.Services;
using AkmlSql.Web.Shared;
using AkmlSql.Web.Tests.Bridge;
using Bunit;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace AkmlSql.Web.Tests.Shell;

/// <summary>
/// Owner request of 2026-11-23 ("automatic like SSMS"): the Connect dialog says who Windows authentication signs in as — the
/// name the engine gives in its handshake: the Windows user of this browser on the engine's computer, else the engine's account.
/// Before, it never said, and Windows authentication silently meant NT AUTHORITY\SYSTEM for the installed service.
/// </summary>
public sealed class WindowsAuthHintTests : BunitContext
{
    private readonly FakeSaveConnectionService _sql = new();
    private readonly ConnectionManagerController _controller = new();

    public WindowsAuthHintTests()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        Services.AddSingleton<ISqlConnectionService>(_sql);
        Services.AddSingleton<ISavedSqlConnectionStore>(new SavedSqlConnectionStore(new InMemoryIndexedDbAdapter()));
        Services.AddSingleton<IConnectionManagerController>(_controller);
        Services.AddSingleton<IDialogService>(new FakeDialogService());
        Services.AddSingleton<INotificationService>(new FakeNotificationService());
    }

    private async Task<string> HintAsync()
    {
        var cut = Render<ConnectionManagerModal>();
        await cut.InvokeAsync(() => _controller.Open(new SqlSessionState(), new ConnectionBinding
        {
            Kind = DatabaseKind.SqlServer, Server = "localhost", Database = "aqmar", WindowsAuth = true,
        }));
        return cut.WaitForElement("[data-testid=conn-auth-hint]").TextContent.Trim();
    }

    // The wording is tested on its own: rendering the dialog with a bridge registered started background work that slowed the
    // timing-based ReconnectLoopTests running beside it in the same suite.
    [Fact]
    public void It_names_who_the_engine_says_Windows_authentication_signs_in_as()
        => Assert.StartsWith(@"Windows authentication signs in as 1442-MOHAMEDKHA\Administrator.",
            ConnectionManagerModal.WindowsAuthHintFor(@"1442-MOHAMEDKHA\Administrator"));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void Without_a_name_it_keeps_the_general_advice(string? runsAs)
        => Assert.Equal("Windows authentication works for a SQL Server on the engine's own computer. For a remote server, use SQL Server authentication.",
            ConnectionManagerModal.WindowsAuthHintFor(runsAs));

    /// <summary>UI test 2026-12-29 (found by the last testers): a few lines below, the list of databases named "the engine's account".</summary>
    [Theory]
    [InlineData(@"PC\ana", @"only the databases PC\ana can open are listed. For another database, grant that account access")]
    [InlineData(null, "only the databases the engine's account can open are listed. For another database, grant that account access")]
    public void The_list_of_databases_names_the_same_account(string? runsAs, string text)
        => Assert.Contains(text, ConnectionManagerModal.WindowsDatabasesHintFor(runsAs));

    /// <summary>UI test 2026-12-29, RT-23: opened before the engine was reached, the dialog went on saying that it cannot be, and listed only master.</summary>
    [Fact]
    public async Task The_databases_are_read_again_when_the_engine_is_reached()
    {
        var bridge = new FakeEngineBridge();
        bridge.SetState(BridgeState.Reconnecting);
        Services.AddSingleton<IEngineBridge>(bridge);
        _sql.Refusal = _ => "Can't reach the engine.";
        var cut = Render<ConnectionManagerModal>();
        await cut.InvokeAsync(() => _controller.Open(new SqlSessionState(), new ConnectionBinding
        {
            Kind = DatabaseKind.SqlServer, Server = "localhost", Database = "aqmar", WindowsAuth = true,
        }));
        cut.WaitForAssertion(() => Assert.Equal("Can't reach the engine.", cut.Find("[data-testid=conn-database-hint]").TextContent.Trim()));
        var asked = _sql.Listed.Count;
        _sql.Refusal = null;

        await cut.InvokeAsync(() => bridge.SetState(BridgeState.Open));

        cut.WaitForAssertion(() => Assert.DoesNotContain("Can't reach", cut.Markup));
        Assert.Equal(asked + 1, _sql.Listed.Count);
        await cut.InvokeAsync(() => bridge.SetState(BridgeState.Open));
        Assert.Equal(asked + 1, _sql.Listed.Count);   // nothing is missing any more
    }

    [Fact]
    public async Task The_dialog_shows_the_hint_when_Windows_authentication_is_chosen()
    {
        var hint = await HintAsync();

        Assert.Equal(ConnectionManagerModal.WindowsAuthHintFor(null), hint);
    }
}
