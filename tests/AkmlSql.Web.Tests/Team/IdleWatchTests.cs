using AkmlSql.Core.Ipc;
using AkmlSql.Core.Ipc.Messages;
using AkmlSql.Web.Services;
using AkmlSql.Web.Shared;
using Bunit;
using MessagePack;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace AkmlSql.Web.Tests.Team;

/// <summary>
/// UI test 2026-12-29, SI-21: the page tells the engine that somebody is there, and shows the engine's warning before the
/// session goes idle until somebody is, here or in another window.
/// </summary>
public sealed class IdleWatchTests : IDisposable
{
    private const string Warning = "You will be signed out in about a minute.";

    private readonly BunitContext _ctx = new();
    private readonly FakeTeamAccount _team = new();
    private readonly NoticeBridge _bridge = new();
    private readonly NotificationService _notifications = new();

    public IdleWatchTests()
    {
        _ctx.JSInterop.Mode = JSRuntimeMode.Loose;
        _ctx.Services.AddSingleton<ITeamAccount>(_team);
        _ctx.Services.AddSingleton<IEngineBridge>(_bridge);
        _ctx.Services.AddSingleton<INotificationService>(_notifications);
    }

    public void Dispose() => _ctx.Dispose();

    private int Watches => _ctx.JSInterop.Invocations.Count(i => i.Identifier == "watchActivity");

    [Fact]
    public void Input_is_watched_only_while_somebody_is_signed_in()
    {
        var cut = _ctx.Render<IdleWatch>();
        Assert.Equal(0, Watches);

        _team.As("alice").RaiseChanged();
        cut.WaitForAssertion(() => Assert.Equal(1, Watches));

        _team.RaiseChanged();
        Assert.Equal(1, Watches);
    }

    [Fact]
    public async Task Input_reaches_the_engine_as_a_request_of_its_own()
    {
        _team.As("alice");
        var cut = _ctx.Render<IdleWatch>();

        _bridge.Set(BridgeState.Open);
        await cut.Instance.OnActivityAsync();
        Assert.Equal(MessageTypes.Ping, Assert.Single(_bridge.Sent));
    }

    // The engine does not count a page's own reconnect, so what somebody did while the link was down is told afterwards.
    [Fact]
    public async Task Input_while_the_link_is_down_is_told_when_it_is_back_and_a_reconnect_alone_tells_nothing()
    {
        _team.As("alice");
        _bridge.Set(BridgeState.Open);
        var cut = _ctx.Render<IdleWatch>();

        _bridge.Set(BridgeState.Reconnecting);
        _bridge.Set(BridgeState.Open);
        Assert.Empty(_bridge.Sent);

        _bridge.Set(BridgeState.Reconnecting);
        await cut.Instance.OnActivityAsync();
        Assert.Empty(_bridge.Sent);
        _bridge.Set(BridgeState.Open);
        cut.WaitForAssertion(() => Assert.Equal(MessageTypes.Ping, Assert.Single(_bridge.Sent)));

        _bridge.Set(BridgeState.Reconnecting);
        _bridge.Set(BridgeState.Open);
        Assert.Single(_bridge.Sent);
    }

    [Fact]
    public async Task The_warning_stays_until_somebody_is_there()
    {
        _team.As("alice");
        _bridge.Set(BridgeState.Open);
        var cut = _ctx.Render<IdleWatch>();

        _bridge.Notice(AccountNoticeKinds.IdleWarning, Warning);
        var shown = Assert.Single(_notifications.Visible);
        Assert.Equal((Warning, NotificationKind.Warning), (shown.Text, shown.Kind));

        await cut.Instance.OnActivityAsync();
        Assert.Empty(_notifications.Visible);
        Assert.Single(_bridge.Sent);
    }

    [Fact]
    public void The_warning_goes_when_another_window_was_used_or_the_link_goes()
    {
        _team.As("alice");
        _bridge.Set(BridgeState.Open);
        _ctx.Render<IdleWatch>();

        _bridge.Notice(AccountNoticeKinds.IdleWarning, Warning);
        _notifications.Notify("Copied 4 rows.");
        _bridge.Notice(AccountNoticeKinds.IdleCleared, null);
        Assert.Equal("Copied 4 rows.", Assert.Single(_notifications.Visible).Text);

        _bridge.Notice(AccountNoticeKinds.IdleWarning, Warning);
        _bridge.Set(BridgeState.SignInRequired);
        Assert.Single(_notifications.Visible);
    }

    private sealed class NoticeBridge : IEngineBridge
    {
        public BridgeState State { get; private set; } = BridgeState.Disconnected;
        public string[] EngineCapabilities => Array.Empty<string>();
        public string? EngineVersion => null;
        public List<int> Sent { get; } = new();

        public event Action<BridgeState>? StateChanged;
        public event Action<RpcMessage>? NotificationReceived;
#pragma warning disable CS0067
        public event Action<DateTimeOffset?>? RetryScheduled;
        public event Action<TlsFingerprintMismatch>? FingerprintMismatchDetected;
#pragma warning restore CS0067

        public void Set(BridgeState state)
        {
            State = state;
            StateChanged?.Invoke(state);
        }

        public void Notice(string kind, string? text) => NotificationReceived?.Invoke(new RpcMessage
        {
            MessageType = MessageTypes.AccountNotice,
            Payload = MessagePackSerializer.Serialize(new AccountNoticeMessage { Kind = kind, Text = text }),
        });

        public Task<TResponse> SendAsync<TRequest, TResponse>(int requestMessageType, TRequest request, CancellationToken ct)
            where TRequest : class
            where TResponse : class
        {
            Sent.Add(requestMessageType);
            return Task.FromResult<TResponse>(null!);
        }

        public Task SendNotificationAsync<TPayload>(int messageType, TPayload payload, CancellationToken ct) where TPayload : class => Task.CompletedTask;
        public Task<HandshakeResponse> ConnectAsync(EngineConnection connection, string? bearerToken, string? pairingPin, CancellationToken ct) => throw new NotSupportedException();
        public Task DisconnectAsync() => Task.CompletedTask;
        public ValueTask DisposeAsync() => default;
    }
}
