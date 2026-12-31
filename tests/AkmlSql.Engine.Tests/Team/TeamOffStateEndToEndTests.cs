using System.Net.WebSockets;
using AkmlSql.Core.Ipc;
using AkmlSql.Core.Ipc.Messages;
using AkmlSql.Core.Team;
using AkmlSql.Engine.Team;
using AkmlSql.Engine.Team.Access;
using AkmlSql.Engine.Team.Audit;
using AkmlSql.Engine.Tests.Pairing;
using AkmlSql.Engine.Transports;
using MessagePack;
using Xunit;

namespace AkmlSql.Engine.Tests.Team;

/// <summary>
/// Spec 048 (contracts/authorization.md, introduction; review R01, R05, R12): Team mode turned on, used and turned off, end to
/// end — a real WebSocket transport, the router and the Team services over a temporary store. A classic browser (no account,
/// no sign-in) that connects afterwards reads no audit entry and does nothing to the backups, also before its handshake; the
/// status, the library and turning Team mode on again still work.
/// </summary>
[Collection(BridgeConnectionCollection.Name)]
public sealed class TeamOffStateEndToEndTests : IAsyncLifetime
{
    private const string OwnerPassword = "owner violet harbor lamp";

    private readonly TeamTestKit _kit = new();
    private EngineComposition _engine = null!;
    private WebSocketTransport _transport = null!;
    private int _port;
    private int _nextId;
    private string _archive = string.Empty;

    public async Task InitializeAsync()
    {
        _engine = EngineComposition.Build(team: _kit.Services);
        var on = await _kit.Services.Mode.EnableAsync(new TeamEnableArgs("khamis", "Owner", OwnerPassword, "backup passphrase long", true));
        Assert.True(on.Ok, string.Join(" ", on.Problems));
        await _kit.Services.Mode.LastClearing;

        WebSocketTransport? started = null;
        for (var attempt = 0; attempt < 5 && started == null; attempt++)
        {
            _port = 56291 + Random.Shared.Next(1000, 8000);
            var transport = new WebSocketTransport(new WebSocketTransportOptions
            {
                BindAddress = "127.0.0.1",
                Port = _port,
                RequireSignIn = () => _kit.Services.Mode.IsOn,
                LocalAddresses = new LocalAddresses(),
                WindowsSignInAsBrowserUser = false,
            });
            transport.RequestReceived += (msg, ct) => _engine.Router.RouteAsync(msg, _engine.Context, ct);
            try
            {
                await transport.StartAsync(CancellationToken.None);
                started = transport;
            }
            catch (InvalidOperationException)
            {
                await transport.DisposeAsync();
            }
        }
        _transport = started ?? throw new InvalidOperationException("Could not bind a free localhost port for the test.");

        // Team mode in use: the owner signs in and makes a backup, so there is an audit trail and an archive to protect.
        using (var owner = await ConnectAsync())
        {
            await HandshakeAsync(owner);
            var signIn = Parse<SignInResponse>(await RoundTripAsync(owner, MessageTypes.SignInRequest,
                new SignInRequest { Username = "khamis", Password = OwnerPassword }));
            Assert.Equal(SignInStatus.Ok, signIn.Status);
            var made = Parse<BackupResponse>(await RoundTripAsync(owner, MessageTypes.BackupRequest, new BackupRequest { Action = BackupActions.BackupNow }));
            Assert.True(made.Ok, made.Message);
            _archive = Assert.Single(made.Backups).Name;
            Assert.NotEmpty(Parse<AuditSearchResponse>(await RoundTripAsync(owner, MessageTypes.AuditSearchRequest, new AuditSearchRequest { Limit = 50 })).Entries);
        }

        var off = await _kit.Services.Mode.DisableAsync(new TeamDisableArgs(TeamStore.OwnerUserId, true, TeamDisableRequest.ConfirmText));
        Assert.True(off.Ok, off.Message);
        await _kit.Services.Mode.LastClearing;
    }

    public async Task DisposeAsync()
    {
        await _transport.DisposeAsync();
        _kit.Dispose();
    }

    private string KeyFile => Path.Combine(_kit.Location.KeysFolder, "backup.key");

    private int Audited(string auditEvent) =>
        ((AuditLog)_kit.Services.Audit).Search(new AuditSearchRequest { Events = new[] { auditEvent }, Limit = 1 }).Total;

    [Fact]
    public async Task A_browser_that_has_not_even_shaken_hands_reads_no_audit_entry()
    {
        using var bare = await ConnectAsync();

        var reply = await RoundTripAsync(bare, MessageTypes.AuditSearchRequest, new AuditSearchRequest { Limit = 100, ForExport = true });

        Assert.Equal(AccessGuard.TeamModeOffText, Refusal(reply));
        Assert.Equal(0, Audited(AuditEvents.AuditExported));
    }

    [Fact]
    public async Task A_classic_browser_reads_no_audit_entry_and_does_nothing_to_the_backups()
    {
        var key = File.ReadAllBytes(KeyFile);
        using var client = await ConnectAsync();
        var handshake = await HandshakeAsync(client);
        Assert.Equal(HandshakeStatus.Ok, handshake.Status);
        Assert.Equal(TeamStates.Off, handshake.TeamMode);

        var answers = new List<(string What, RpcMessage Reply)>
        {
            ("audit", await RoundTripAsync(client, MessageTypes.AuditSearchRequest, new AuditSearchRequest { Limit = 100 })),
            ("audit export", await RoundTripAsync(client, MessageTypes.AuditSearchRequest, new AuditSearchRequest { Limit = 100, ForExport = true })),
            ("backup status", await RoundTripAsync(client, MessageTypes.BackupRequest, new BackupRequest { Action = BackupActions.Status })),
            ("backup list", await RoundTripAsync(client, MessageTypes.BackupRequest, new BackupRequest { Action = BackupActions.List })),
            ("backup passphrase", await RoundTripAsync(client, MessageTypes.BackupRequest,
                new BackupRequest { Action = BackupActions.SetPassphrase, Passphrase = "a passphrase only the caller knows" })),
            ("backup folder", await RoundTripAsync(client, MessageTypes.BackupRequest,
                new BackupRequest { Action = BackupActions.SetFolder, Folder = Path.Combine(_kit.Folder, "elsewhere") })),
            ("backup now", await RoundTripAsync(client, MessageTypes.BackupRequest, new BackupRequest { Action = BackupActions.BackupNow })),
            ("backup download", await RoundTripAsync(client, MessageTypes.BackupRequest,
                new BackupRequest { Action = BackupActions.Download, BackupName = _archive, Length = 4096 })),
            ("users", await RoundTripAsync(client, MessageTypes.UserAdminRequest, new UserAdminRequest { Action = UserAdminActions.List })),
            ("preferences", await RoundTripAsync(client, MessageTypes.PreferencesRequest, new PreferencesRequest())),
            ("team content", await RoundTripAsync(client, MessageTypes.TeamContentRequest, new TeamContentRequest())),
        };

        Assert.All(answers, a => Assert.True(a.Reply.MessageType == MessageTypes.Error, $"{a.What} was answered with {a.Reply.MessageType}"));
        Assert.All(answers, a => Assert.Equal(AccessGuard.TeamModeOffText, Refusal(a.Reply)));
        Assert.Equal(key, File.ReadAllBytes(KeyFile));
        Assert.Equal(new[] { _archive }, Directory.GetFiles(_kit.Location.DefaultBackupFolder).Select(Path.GetFileName));
        Assert.False(Directory.Exists(Path.Combine(_kit.Folder, "elsewhere")));
        Assert.Equal(1, Audited(AuditEvents.BackupMade));
        Assert.Equal(0, Audited(AuditEvents.BackupDownloaded));
        Assert.Equal(0, Audited(AuditEvents.AuditExported));
    }

    [Fact]
    public async Task The_status_the_library_and_turning_team_mode_on_again_still_work()
    {
        using var client = await ConnectAsync();
        await HandshakeAsync(client);

        var status = Parse<TeamStatusResponse>(await RoundTripAsync(client, MessageTypes.TeamStatusRequest, new TeamStatusRequest()));
        var tree = Parse<LibraryResponse>(await RoundTripAsync(client, MessageTypes.LibraryRequest, new LibraryRequest { Action = LibraryReadActions.Tree }));
        var signIn = Parse<SignInResponse>(await RoundTripAsync(client, MessageTypes.SignInRequest,
            new SignInRequest { Username = "khamis", Password = OwnerPassword }));

        Assert.Equal(TeamStates.Off, status.State);
        Assert.True(status.CanManageHere);
        Assert.Equal("khamis", status.OwnerUsername);
        Assert.True(tree.Ok, tree.Message);
        Assert.Equal(SignInStatus.Failed, signIn.Status);
        Assert.Equal("Team mode is not on.", signIn.Message);

        var on = Parse<TeamEnableResponse>(await RoundTripAsync(client, MessageTypes.TeamEnableRequest, new TeamEnableRequest { OwnerPassword = OwnerPassword }));

        Assert.True(on.Ok, on.Message);
        Assert.True(_kit.Services.Mode.IsOn);
        // The connection that turned it on is the owner's new session: the audit log answers it again.
        var audit = Parse<AuditSearchResponse>(await RoundTripAsync(client, MessageTypes.AuditSearchRequest, new AuditSearchRequest { Limit = 50 }));
        Assert.Contains(audit.Entries, e => e.Event == AuditEvents.TeamEnabled);
    }

    // --- helpers ---------------------------------------------------------------------------------------

    private async Task<ClientWebSocket> ConnectAsync()
    {
        var client = new ClientWebSocket();
        await client.ConnectAsync(new Uri($"ws://127.0.0.1:{_port}/"), CancellationToken.None);
        return client;
    }

    private async Task<HandshakeResponse> HandshakeAsync(ClientWebSocket client) =>
        Parse<HandshakeResponse>(await RoundTripAsync(client, MessageTypes.HandshakeRequest,
            new HandshakeRequest { ProtocolVersionMin = 1, ProtocolVersionMax = 1, ClientInstanceId = Guid.NewGuid().ToString("N") }));

    private async Task<RpcMessage> RoundTripAsync(ClientWebSocket client, int type, object payload)
    {
        var id = Interlocked.Increment(ref _nextId);
        var frame = MessagePackSerializer.Serialize(new RpcMessage
        {
            MessageType = type,
            RequestId = id,
            Payload = MessagePackSerializer.Serialize(payload.GetType(), payload),
        });
        await client.SendAsync(new ArraySegment<byte>(frame), WebSocketMessageType.Binary, true, CancellationToken.None);

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        while (true)
        {
            using var ms = new MemoryStream();
            var buffer = new byte[8192];
            WebSocketReceiveResult result;
            do
            {
                result = await client.ReceiveAsync(new ArraySegment<byte>(buffer), cts.Token);
                if (result.MessageType == WebSocketMessageType.Close) throw new InvalidOperationException("closed: " + client.CloseStatusDescription);
                ms.Write(buffer, 0, result.Count);
            }
            while (!result.EndOfMessage);
            var reply = MessagePackSerializer.Deserialize<RpcMessage>(ms.ToArray());
            if (reply.RequestId == id) return reply;   // a notice (request id 0) may come in between
        }
    }

    private static string? Refusal(RpcMessage reply) =>
        reply.MessageType == MessageTypes.Error ? MessagePackSerializer.Deserialize<ErrorInfo>(reply.Payload!).Message : null;

    private static T Parse<T>(RpcMessage reply)
    {
        Assert.True(reply.MessageType != MessageTypes.Error, Refusal(reply));
        return MessagePackSerializer.Deserialize<T>(reply.Payload!);
    }
}
