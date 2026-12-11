using System.Net;
using AkmlSql.Core;
using AkmlSql.Core.Ipc.Messages;
using AkmlSql.Core.Team;
using AkmlSql.Engine.Execution;
using AkmlSql.Engine.Pairing;
using AkmlSql.Engine.Team.Connections;
using AkmlSql.Engine.Team.Sessions;
using AkmlSql.Engine.Tests.Pairing;
using Microsoft.Data.SqlClient;
using Xunit;

namespace AkmlSql.Engine.Tests.Team.Connections;

/// <summary>
/// Spec 048 (T116, authorization.md §7, research R14, FR-032): Windows authentication in Team mode. A personal connection or
/// a typed string with Windows authentication is allowed only for a browser on the server whose Windows user was resolved —
/// a <c>localhost</c> target included — and is never opened as the engine's account. A browser on the server that connects
/// through one of the server's own addresses is resolved like a loopback one in Team mode; classic mode still resolves
/// loopback only and keeps its rules. A shared connection set to the engine's account is the one way to it, and only the
/// engine can make one.
/// </summary>
[Collection(BridgeConnectionCollection.Name)]
public sealed class TeamWindowsAuthRulesTests : IDisposable
{
    private const string LocalWindows = "Data Source=localhost;Initial Catalog=master;Integrated Security=True";
    private const string RemoteWindows = "Data Source=sql01.corp;Initial Catalog=master;Integrated Security=True";
    private const string RemoteLogin = "Data Source=sql01.corp;Initial Catalog=master;User ID=me;Password=mine;Encrypt=True";

    private readonly TeamTestKit _kit = new();

    public void Dispose() => _kit.Dispose();

    [Theory]
    [InlineData(LocalWindows, false, false, true)]    // a browser on another computer, even to the server's own SQL Server
    [InlineData(LocalWindows, true, false, true)]     // on the server, but its Windows user was not resolved
    [InlineData(RemoteWindows, false, true, true)]
    [InlineData(LocalWindows, true, true, false)]     // on the server and resolved: signs in as that user
    [InlineData(RemoteLogin, false, false, false)]    // a SQL login is not Windows authentication
    public void Windows_authentication_needs_a_resolved_browser_on_the_server(string connectionString, bool onServer, bool resolved, bool refused)
    {
        var result = BridgeSqlTargetGuard.CheckTeam(connectionString, onServer, resolved);

        if (refused) Assert.Equal(ConnectionTexts.WindowsFromAnotherComputer, result);
        else Assert.Null(result);
    }

    /// <summary>Code review of PR #262 (second round): these modes were allowed on the server on the promise that they sign in as
    /// the browser's user, but only Windows authentication is opened that way; they signed in as the engine's own identity.</summary>
    [Theory]
    [InlineData("Data Source=localhost;Authentication=Active Directory Default")]
    [InlineData("Data Source=localhost;Authentication=Active Directory Managed Identity")]
    [InlineData("Data Source=localhost;Authentication=Active Directory Integrated")]
    public async Task Entra_sign_in_with_an_ambient_identity_is_refused_even_on_the_server(string connectionString)
    {
        Assert.Equal(ConnectionTexts.EntraAmbientRefused, BridgeSqlTargetGuard.CheckTeam(connectionString, onServer: true, callerResolved: true));

        using (BridgeConnection.Set("sock-" + Guid.NewGuid().ToString("N")))
        {
            BridgeConnection.SetPrincipal(new TeamPrincipal("ana", "sign-in-ana"));
            await using var conn = new SqlConnection(connectionString);
            var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => SqlOpen.OpenAsync(conn, CancellationToken.None));
            Assert.Equal(ConnectionTexts.EntraAmbientRefused, refused.Message);
        }
    }

    [Fact]
    public void The_classic_rules_still_apply_on_top()
    {
        // Resolved on the server, but Windows authentication to a remote server stays refused (the classic rule).
        Assert.Equal(BridgeSqlTargetGuard.AmbientIdentityRefused, BridgeSqlTargetGuard.CheckTeam(
            "Data Source=sql01.corp;Integrated Security=True", onServer: true, callerResolved: true));
        Assert.Equal(BridgeSqlTargetGuard.NonTcpRefused, BridgeSqlTargetGuard.CheckTeam(
            @"Data Source=np:\\sql01\pipe\sql\query;User ID=me;Password=mine", onServer: true, callerResolved: true));
    }

    [Fact]
    public void Classic_mode_is_unchanged()
    {
        Assert.Null(BridgeSqlTargetGuard.Check(LocalWindows, fromBridge: true));
        Assert.Equal(BridgeSqlTargetGuard.AmbientIdentityRefused, BridgeSqlTargetGuard.Check(RemoteWindows, fromBridge: true));
        Assert.Null(BridgeSqlTargetGuard.Check(RemoteLogin, fromBridge: true));
    }

    [Fact]
    public void A_browser_string_cannot_pass_for_an_engine_account_connection()
    {
        var forged = new SqlConnectionStringBuilder(LocalWindows) { ApplicationName = EngineAccountConnections.ApplicationName }.ConnectionString;

        Assert.Equal(BridgeSqlTargetGuard.InvalidString, BridgeSqlTargetGuard.Check(forged, fromBridge: true));
        Assert.Equal(BridgeSqlTargetGuard.InvalidString, BridgeSqlTargetGuard.CheckTeam(forged, onServer: true, callerResolved: true));
        Assert.False(EngineAccountConnections.IsEngineAccount(forged));   // never registered by the engine
    }

    [Fact]
    public void Through_the_gate_a_personal_windows_connection_follows_the_same_rule()
    {
        var dev = _kit.AddUser("dev", BuiltInRoles.Developer);
        _kit.SetState(TeamStates.On);
        var dto = PersonalConnectionStoreTests.Mine();
        dto.Server = "localhost";
        dto.WindowsAuth = true;
        var mine = _kit.Services.Connections.Personal.Add(dev, dto, null, remember: false).Connection!;
        var request = new TeamConnectRequest(null, DatabaseKind.SqlServer, null, null, mine.Id, null);

        var remote = _kit.Services.Connections.Decide(dev, request, null, onServer: false, callerResolved: false);
        var onServer = _kit.Services.Connections.Decide(dev, request, null, onServer: true, callerResolved: true);

        Assert.Equal(ConnectionTexts.WindowsFromAnotherComputer, remote.Refusal);
        Assert.True(new SqlConnectionStringBuilder(onServer.Target!.ConnectionString).IntegratedSecurity);
        Assert.False(onServer.Target.EngineAccount);
        Assert.False(EngineAccountConnections.IsEngineAccount(onServer.Target.ConnectionString));
    }

    [Fact]
    public void A_shared_engine_account_connection_is_allowed_from_anywhere()
    {
        var ana = _kit.AddUser("ana", BuiltInRoles.Analyst);
        _kit.SetState(TeamStates.On);
        var dto = SharedConnectionStoreTests.Sales();
        dto.AuthMode = SharedConnectionAuthModes.EngineWindows;
        var id = _kit.Services.Connections.Shared.Create(dto, null).Connection!.Id;
        _kit.Services.Connections.Shared.SetGrants(id, new[] { new ConnectionGrantDto { PrincipalType = PrincipalTypes.User, PrincipalId = ana, Level = GrantLevels.Read } });

        var decision = _kit.Services.Connections.Decide(ana, new TeamConnectRequest(null, DatabaseKind.SqlServer, null, id, null, null), null,
            onServer: false, callerResolved: false);

        Assert.True(decision.Target!.EngineAccount);
    }

    [Fact]
    public async Task A_team_users_own_windows_connection_is_never_opened_as_the_engine_account()
    {
        using (BridgeConnection.Set("sock-" + Guid.NewGuid().ToString("N")))
        {
            BridgeConnection.SetPrincipal(new TeamPrincipal("dev", "sign-in-dev"));
            await using var conn = new SqlConnection("Data Source=nowhere.invalid;Integrated Security=True;Connect Timeout=1");

            var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => SqlOpen.OpenAsync(conn, CancellationToken.None));

            Assert.Equal(ConnectionTexts.WindowsFromAnotherComputer, refused.Message);
        }
    }

    [Fact]
    public async Task An_engine_account_connection_opens_as_the_engine_whoever_asks()
    {
        var engineAccount = TeamConnectionStrings.SqlServer("nowhere.invalid", null, "master", null, null, new ConnectionOptions(), engineAccount: true,
            engineAccountOwner: "shared-" + Guid.NewGuid().ToString("N"));
        using (BridgeConnection.Set("sock-" + Guid.NewGuid().ToString("N")))
        {
            BridgeConnection.SetPrincipal(new TeamPrincipal("ana", "sign-in-ana"));
            await using var conn = new SqlConnection(new SqlConnectionStringBuilder(engineAccount) { ConnectTimeout = 1 }.ConnectionString);

            // It goes to the network (and fails there) instead of being refused for want of the browser's Windows user.
            var failure = await Assert.ThrowsAnyAsync<Exception>(() => SqlOpen.OpenAsync(conn, CancellationToken.None));

            Assert.IsNotType<InvalidOperationException>(failure);
        }
    }

    // ── who the browser is (research R14) ─────────────────────────────────────────────────────────────────

    private static IPEndPoint Ep(string address, int port) => new(IPAddress.Parse(address), port);

    [Fact]
    public void In_team_mode_a_browser_on_one_of_the_servers_own_addresses_is_looked_up()
    {
        var lan = IPAddress.Parse("192.168.1.20");

        Assert.True(LoopbackCaller.MayLookUp(IPAddress.Loopback, ownAddress: false));
        Assert.False(LoopbackCaller.MayLookUp(lan, ownAddress: false));   // classic mode: loopback only
        Assert.True(LoopbackCaller.MayLookUp(lan, ownAddress: true));     // Team mode, the peer is this computer
    }

    [Fact]
    public void The_browsers_process_is_found_for_a_lan_address_of_this_computer()
    {
        var server = Ep("192.168.1.20", 47391);
        var client = Ep("192.168.1.20", 51000);
        var rows = new[]
        {
            new LoopbackCaller.TcpRow(server, client, 4242),                      // the engine's end
            new LoopbackCaller.TcpRow(Ep("192.168.1.20", 51001), server, 777),    // another browser connection
            new LoopbackCaller.TcpRow(client, server, 1234),                      // the browser's end
        };

        Assert.Equal(1234, LoopbackCaller.MatchOwningProcess(rows, client, server));
    }
}
