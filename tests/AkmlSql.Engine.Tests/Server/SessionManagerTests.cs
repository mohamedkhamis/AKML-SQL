using Xunit;
using AkmlSql.Core.Ipc.Messages;
using AkmlSql.Engine.Server;

namespace AkmlSql.Engine.Tests.Server;

public class SessionManagerTests
{
    private readonly SessionManager _mgr = new();

    private static ConnectionInfo MakeConnection(string sessionId, string db = "TestDb")
    {
        return new ConnectionInfo
        {
            SessionId = sessionId,
            ConnectionString = $"Server=.;Database={db};",
            DatabaseName = db,
            ServerVersion = 170,
            EngineEdition = 3
        };
    }

    // ── UpdateSession ─────────────────────────────────────────────────────

    /// <summary>
    /// Code review of PR #262: the shared connection's grant level was stamped a few statements after the string, so a run
    /// answered in between had the shared login and no level. Stamped in the same step, a snapshot never sees one without the
    /// other, however the two threads interleave.
    /// </summary>
    [Fact]
    public void A_snapshot_never_pairs_the_shared_login_with_no_grant_level()
    {
        const string Shared = "Server=.;User ID=team_admin;Password=x;";
        const string Personal = "Server=.;Integrated Security=true;";
        _mgr.UpdateSession(new ConnectionInfo { SessionId = "s1", ConnectionString = Personal, DatabaseName = "master" });
        var session = _mgr.GetSession("s1")!;
        var stop = DateTime.UtcNow.AddMilliseconds(600);
        var torn = 0;

        var writer = Task.Run(() =>
        {
            for (var i = 0; DateTime.UtcNow < stop; i++)
            {
                var toShared = i % 2 == 0;
                _mgr.UpdateSession(new ConnectionInfo { SessionId = "s1", ConnectionString = toShared ? Shared : Personal, DatabaseName = "master" },
                    toShared ? s => { s.SharedConnectionId = "c1"; s.GrantLevel = "read"; } : null);
            }
        });
        while (!writer.IsCompleted)
        {
            var view = session.ConnectionSnapshot();
            if (view.ConnectionString == Shared && view.GrantLevel != "read") torn++;
            if (view.ConnectionString == Personal && view.SharedConnectionId != null) torn++;
        }
        writer.GetAwaiter().GetResult();

        Assert.Equal(0, torn);
    }

    [Fact]
    public void UpdateSession_NewSession_Stored()
    {
        _mgr.UpdateSession(MakeConnection("s1"));

        var session = _mgr.GetSession("s1");

        Assert.NotNull(session);
        Assert.Equal("s1", session.SessionId);
    }

    [Fact]
    public void UpdateSession_ExistingSession_UpdatesConnectionString()
    {
        _mgr.UpdateSession(MakeConnection("s1", "OldDb"));
        _mgr.UpdateSession(MakeConnection("s1", "NewDb"));

        var session = _mgr.GetSession("s1");

        Assert.NotNull(session);
        Assert.Equal("NewDb", session.DatabaseName);
    }

    [Fact]
    public void UpdateSession_SetsIsConnectedTrue()
    {
        _mgr.UpdateSession(MakeConnection("s1"));

        var session = _mgr.GetSession("s1");

        Assert.True(session!.IsConnected);
    }

    [Fact]
    public void UpdateSession_SetsServerVersion()
    {
        _mgr.UpdateSession(MakeConnection("s1"));

        var session = _mgr.GetSession("s1");

        Assert.Equal(170, session!.ServerVersion);
    }

    // ── UpdateDocument ────────────────────────────────────────────────────

    [Fact]
    public void UpdateDocument_UpdatesDocumentText()
    {
        _mgr.UpdateSession(MakeConnection("s1"));

        _mgr.UpdateDocument(new DocumentChange
        {
            SessionId = "s1",
            ChangeType = 0, // Full
            FullText = "SELECT 1"
        });

        var session = _mgr.GetSession("s1");
        Assert.Equal("SELECT 1", session!.DocumentText);
    }

    [Fact]
    public void UpdateDocument_UnknownSession_NoThrow()
    {
        var ex = Record.Exception(() => _mgr.UpdateDocument(new DocumentChange
        {
            SessionId = "ghost",
            ChangeType = 0,
            FullText = "SELECT 1"
        }));

        Assert.Null(ex);
    }

    // ── GetSession ────────────────────────────────────────────────────────

    [Fact]
    public void GetSession_Unknown_ReturnsNull()
    {
        var session = _mgr.GetSession("unknown-id");

        Assert.Null(session);
    }

    // ── RemoveSession ─────────────────────────────────────────────────────

    [Fact]
    public void RemoveSession_ExistingSession_Removed()
    {
        _mgr.UpdateSession(MakeConnection("s1"));
        _mgr.RemoveSession("s1");

        var session = _mgr.GetSession("s1");

        Assert.Null(session);
    }

    [Fact]
    public void RemoveSession_UnknownSession_NoThrow()
    {
        var ex = Record.Exception(() => _mgr.RemoveSession("nonexistent"));

        Assert.Null(ex);
    }

    // ── SessionCount ──────────────────────────────────────────────────────

    [Fact]
    public void SessionCount_StartsAtZero()
    {
        Assert.Equal(0, _mgr.SessionCount);
    }

    [Fact]
    public void SessionCount_IncreasesAfterAdd()
    {
        _mgr.UpdateSession(MakeConnection("s1"));
        _mgr.UpdateSession(MakeConnection("s2"));
        _mgr.UpdateSession(MakeConnection("s3"));

        Assert.Equal(3, _mgr.SessionCount);
    }

    [Fact]
    public void SessionCount_DecreasesAfterRemove()
    {
        _mgr.UpdateSession(MakeConnection("s1"));
        _mgr.UpdateSession(MakeConnection("s2"));
        _mgr.RemoveSession("s1");

        Assert.Equal(1, _mgr.SessionCount);
    }

    // ── Thread safety ─────────────────────────────────────────────────────

    [Fact]
    public async Task UpdateSession_Concurrent_NoException()
    {
        const int count = 50;
        var tasks = Enumerable.Range(0, count)
            .Select(i => Task.Run(() => _mgr.UpdateSession(MakeConnection($"session-{i}"))))
            .ToArray();

        await Task.WhenAll(tasks);

        Assert.Equal(count, _mgr.SessionCount);
    }
}
