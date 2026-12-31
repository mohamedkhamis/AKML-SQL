using AkmlSql.Web.Services;

namespace AkmlSql.Web.Tests.Bridge;

internal sealed class FakeEngineAutoConnect : IEngineAutoConnect
{
    public EngineConnectFailure? LastFailure { get; private set; }
    public event Action? FailureChanged;
    public int Starts { get; private set; }
    public int Retries { get; private set; }

    public void Fail(EngineConnectFailureKind kind, DateTimeOffset? next = null)
    {
        LastFailure = new EngineConnectFailure(kind, "why", next);
        FailureChanged?.Invoke();
    }

    public Task StartAsync() { Starts++; return Task.CompletedTask; }
    public Task RetryNowAsync() { Retries++; return Task.CompletedTask; }
}
