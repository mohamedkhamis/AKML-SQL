using AkmlSql.Web.Services;

namespace AkmlSql.Web.Tests;

/// <summary>
/// Spec 047 (WEB-002, WEB-004) — the connection service the Connect to database dialog's Save path talks to: it records
/// every login test, test-and-remember and forget, and answers each with a scripted result. Everything else keeps the
/// interface's defaults (no engine features beyond remembering SQL Server passwords).
/// </summary>
internal sealed class FakeSaveConnectionService : ISqlConnectionService
{
    public string SessionId => "save-tests";
    public bool IsConnected { get; set; }
    public string? Server { get; set; }
    public string? Database { get; set; }
    public event Action? StateChanged { add { } remove { } }

    public bool EngineRemembersSqlServerPasswords { get; set; } = true;
    public bool EngineSupportsPostgres { get; set; }
    public SqlSessionState? ActiveSession { get; set; }

    /// <summary>Every target passed to <see cref="TestAndRememberAsync"/>, in order.</summary>
    public List<ConnectionTarget> Remembers { get; } = new();

    /// <summary>The answer to the next <see cref="TestAndRememberAsync"/>.</summary>
    public ConnectResult RememberReply { get; set; } = new(true, Remembered: true);

    /// <summary>Holds the test open until the test releases it (for the double-click case).</summary>
    public TaskCompletionSource? Gate { get; set; }

    /// <summary>Whether the engine already holds a password for the login (asked when a row is shown).</summary>
    public bool SqlRemembered { get; set; }

    public List<(string Server, string Login)> SqlForgets { get; } = new();

    public async Task<ConnectResult> TestAndRememberAsync(ConnectionTarget target, CancellationToken ct)
    {
        Remembers.Add(target);
        if (Gate != null) await Gate.Task;
        if (RememberReply.Ok && RememberReply.Remembered) SqlRemembered = true;
        return RememberReply;
    }

    public Task<bool> HasRememberedSqlServerPasswordAsync(string server, string login, bool trustServerCertificate, CancellationToken ct) =>
        Task.FromResult(SqlRemembered);

    public Task<bool?> ForgetRememberedSqlServerPasswordAsync(string server, string login, CancellationToken ct)
    {
        SqlForgets.Add((server, login));
        var had = SqlRemembered;
        SqlRemembered = false;
        return Task.FromResult<bool?>(had);
    }

    /// <summary>UI test 2026-12-29 (CN-16): the same for a PostgreSQL user, and what was asked to be forgotten.</summary>
    public bool PgRemembered { get; set; }
    public List<string> PgForgets { get; } = new();

    public Task<bool> HasRememberedPasswordAsync(string host, int? port, string user, CancellationToken ct) => Task.FromResult(PgRemembered);

    public Task<bool?> ForgetRememberedPasswordAsync(string host, int? port, string user, CancellationToken ct)
    {
        PgForgets.Add(user);
        return Task.FromResult<bool?>(true);
    }

    /// <summary>UI test 2026-12-29 (CN-13): what a list, test or connect is refused with; null lets it through.</summary>
    public Func<ConnectionTarget, string?>? Refusal { get; set; }

    /// <summary>Holds <see cref="TestAsync(ConnectionTarget, CancellationToken)"/> open until released (UI review 2026-12-03, EG2).</summary>
    public TaskCompletionSource? TestGate { get; set; }

    public async Task<ConnectResult> TestAsync(ConnectionTarget target, CancellationToken ct)
    {
        Tested.Add(target);
        if (TestGate != null) await TestGate.Task;
        return Refusal?.Invoke(target) is { } refused ? ConnectResult.Failed(refused) : new ConnectResult(true);
    }

    /// <summary>Spec 048: every target listed, tested and connected, in order.</summary>
    public List<ConnectionTarget> Listed { get; } = new();
    public List<ConnectionTarget> Tested { get; } = new();
    public List<ConnectionTarget> Connected { get; } = new();

    /// <summary>Spec 048: the databases a shared connection lists (the filtered list the engine sends).</summary>
    public string[] SharedDatabases { get; set; } = { "Sales", "SalesArchive" };

    /// <summary>UI test 2026-12-29 (CN-4): the answer to a list, when the test decides when it comes; null answers at once.</summary>
    public Func<ConnectionTarget, Task<(bool Ok, IReadOnlyList<string> Databases, string? Error)>?>? ListAnswer { get; set; }

    /// <summary>Holds a connect open until released, and its answer.</summary>
    public TaskCompletionSource<ConnectResult>? ConnectGate { get; set; }

    /// <summary>A restored tab's connect again: answered as <see cref="ConnectGate"/> says.</summary>
    public Task<ConnectResult> ReattachAsync(SqlSessionState session, string? password, CancellationToken ct) =>
        ConnectGate?.Task ?? Task.FromResult(new ConnectResult(true));

    /// <summary>The tabs whose connect was given up.</summary>
    public List<SqlSessionState> Abandoned { get; } = new();

    public void AbandonConnect(SqlSessionState session) => Abandoned.Add(session);

    public Task<(bool Ok, IReadOnlyList<string> Databases, string? Error)> ListDatabasesAsync(ConnectionTarget target, CancellationToken ct)
    {
        Listed.Add(target);
        if (ListAnswer?.Invoke(target) is { } answer) return answer;
        if (Refusal?.Invoke(target) is { } refused) return Task.FromResult<(bool, IReadOnlyList<string>, string?)>((false, Array.Empty<string>(), refused));
        return Task.FromResult<(bool, IReadOnlyList<string>, string?)>((true,
            target.SharedConnectionId != null ? SharedDatabases : new[] { "master", "Northwind" }, null));
    }

    public Task<ConnectResult> ConnectAsync(ConnectionTarget target, CancellationToken ct)
    {
        Connected.Add(target);
        if (ConnectGate != null) return ConnectGate.Task;
        return Task.FromResult(Refusal?.Invoke(target) is { } refused ? ConnectResult.Failed(refused) : new ConnectResult(true));
    }

    public Task<ConnectResult> ConnectAsync(ConnectionTarget target, SqlSessionState session, CancellationToken ct) => ConnectAsync(target, ct);

    public Task<(bool Ok, string? Error)> ConnectAsync(string server, string database, bool windowsAuth, string? user, string? password, CancellationToken ct) =>
        Task.FromResult<(bool, string?)>((true, null));

    public Task<(bool Ok, string? Error)> TestAsync(string server, string database, bool windowsAuth, string? user, string? password, CancellationToken ct) =>
        Task.FromResult<(bool, string?)>((true, null));

    public Task<(bool Ok, IReadOnlyList<string> Databases, string? Error)> ListDatabasesAsync(string server, bool windowsAuth, string? user, string? password, CancellationToken ct) =>
        Task.FromResult<(bool, IReadOnlyList<string>, string?)>((true, new[] { "master" }, null));

    public Task DisconnectAsync() => Task.CompletedTask;
    public Task SendDocumentAsync(string documentText, CancellationToken ct) => Task.CompletedTask;
}
