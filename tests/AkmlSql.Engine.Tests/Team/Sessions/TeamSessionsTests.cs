using System.Security.Cryptography;
using System.Text;
using AkmlSql.Core.Team;
using AkmlSql.Engine.Team;
using AkmlSql.Engine.Team.Audit;
using AkmlSql.Engine.Team.Sessions;
using Xunit;

namespace AkmlSql.Engine.Tests.Team.Sessions;

/// <summary>
/// Spec 048 (T042, research R8, data-model §1.5, FR-012, FR-016, SC-005): sign-in sessions. Only the token's SHA-256 is
/// stored; a session is found by its token. Idle and maximum age come from the policy (a shorter policy ends sessions at the
/// next sweep); activity is kept in memory and written every 60 s; a running query keeps a session from going idle. Sessions
/// survive a restart. Ending sessions closes their browsers' connections and their engine sessions within the call.
/// </summary>
public sealed class TeamSessionsTests : IDisposable
{
    private readonly TeamTestKit _kit = new();
    private readonly TeamTestKit.CapturingAuditLog _audit = new();
    private readonly FakeEnvironment _env = new();
    private readonly string _alice;
    private readonly string _bob;

    public TeamSessionsTests()
    {
        _alice = _kit.AddUser("alice", BuiltInRoles.Developer);
        _bob = _kit.AddUser("bob", BuiltInRoles.Analyst);
    }

    public void Dispose() => _kit.Dispose();

    private TeamSessions NewSessions() => new(_kit.Store, new TeamPolicyStore(_kit.Store), _audit, _env, () => _kit.Now);

    private static string Sha256Hex(string token) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token))).ToLowerInvariant();

    [Fact]
    public void A_session_stores_only_the_hash_of_its_token_and_is_found_by_the_token()
    {
        var sessions = NewSessions();

        var (id, token) = sessions.Create(_alice, "10.0.0.5", "Edge on Windows");

        Assert.True(Convert.FromBase64String(token.Replace('-', '+').Replace('_', '/') + "=").Length == 32);
        var rows = ReadSessions();
        var row = Assert.Single(rows);
        Assert.Equal(id, row.Id);
        Assert.Equal(Sha256Hex(token), row.TokenHash);
        Assert.DoesNotContain(rows, r => r.TokenHash == token);

        var found = sessions.Validate(token);
        Assert.NotNull(found);
        Assert.Equal(id, found!.SessionId);
        Assert.Equal(_alice, found.UserId);
        Assert.Null(sessions.Validate("not-a-token"));
        Assert.Null(sessions.Validate(""));
    }

    [Fact]
    public void A_session_is_valid_for_its_own_user_only()
    {
        var sessions = NewSessions();
        var (id, _) = sessions.Create(_alice, null, null);

        Assert.True(sessions.Check(id, _alice).IsValid);
        Assert.False(sessions.Check(id, _bob).IsValid);
        Assert.False(sessions.Check("no-such-session", _alice).IsValid);
    }

    [Fact]
    public void Idle_expiry_follows_the_policy_and_activity_keeps_a_session_alive()
    {
        var sessions = NewSessions();
        var (id, token) = sessions.Create(_alice, null, null);

        _kit.Advance(TimeSpan.FromMinutes(100));
        Assert.True(sessions.Check(id, _alice).IsValid);   // counts as activity

        _kit.Advance(TimeSpan.FromMinutes(100));
        Assert.NotNull(sessions.Validate(token));

        _kit.Advance(TimeSpan.FromMinutes(121));
        var check = sessions.Check(id, _alice);
        Assert.False(check.IsValid);
        Assert.Equal("idle", check.EndReason);
    }

    // UI test 2026-12-29, SI-21: the page's own schema check kept a session alive for five minutes more.
    [Fact]
    public void What_the_page_asks_by_itself_is_no_activity()
    {
        var sessions = NewSessions();
        var (id, _) = sessions.Create(_alice, null, null);

        _kit.Advance(TimeSpan.FromMinutes(100));
        Assert.True(sessions.Check(id, _alice, isActivity: false).IsValid);
        _kit.Advance(TimeSpan.FromMinutes(21));

        var check = sessions.Check(id, _alice, isActivity: false);
        Assert.False(check.IsValid);
        Assert.Equal("idle", check.EndReason);
    }

    // SI-21: a page that connects again after a link drop has lost the warning, and it is no activity.
    [Fact]
    public void A_page_that_connects_again_keeps_the_idle_time_and_is_warned_again()
    {
        var sessions = NewSessions();
        var page = Guid.NewGuid().ToString("N");
        var (id, token) = sessions.Create(_alice, null, null);
        sessions.RememberPage(id, page);
        _kit.Advance(TimeSpan.FromSeconds(119 * 60 + 5));
        sessions.Sweep();

        Assert.NotNull(sessions.Validate(token, page, out var reconnected));
        Assert.True(reconnected);
        sessions.Sweep();
        Assert.Equal(new[] { AkmlSql.Core.Ipc.Messages.AccountNoticeKinds.IdleWarning, AkmlSql.Core.Ipc.Messages.AccountNoticeKinds.IdleWarning },
            _env.Notices.Select(n => n.Kind));

        _kit.Advance(TimeSpan.FromMinutes(1));
        Assert.Null(sessions.Validate(token, page, out _));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("too short")]
    public void A_page_without_a_usable_id_counts_each_time_as_before(string? page)
    {
        var sessions = NewSessions();
        var (id, token) = sessions.Create(_alice, null, null);
        for (var i = 0; i < 2; i++)
        {
            _kit.Advance(TimeSpan.FromMinutes(5));
            sessions.Validate(token, page, out var reconnected);
            Assert.False(reconnected);
            Assert.Equal(_kit.Now, sessions.Get(id)!.LastActivityUtc);
        }
    }

    // SI-21: a minute before the end the browsers of that session are told, once; not while a query runs.
    [Fact]
    public void A_session_about_to_go_idle_is_warned_once_and_again_after_new_activity()
    {
        var sessions = NewSessions();
        var (id, _) = sessions.Create(_alice, null, null);
        var (busy, _) = sessions.Create(_bob, null, null);
        _env.EngineSessions["tab-1"] = busy;
        _env.Running.Add("tab-1");

        _kit.Advance(TimeSpan.FromSeconds(118 * 60 + 50));
        sessions.Sweep();
        Assert.Empty(_env.Notices);

        _kit.Advance(TimeSpan.FromSeconds(15));
        sessions.Sweep();
        sessions.Sweep();
        Assert.Equal(new[] { (id, AkmlSql.Core.Ipc.Messages.AccountNoticeKinds.IdleWarning) }, _env.Notices);

        // Somebody is there after all: every window of the session is told that the warning is over.
        Assert.True(sessions.Check(id, _alice).IsValid);
        Assert.Equal((id, AkmlSql.Core.Ipc.Messages.AccountNoticeKinds.IdleCleared), _env.Notices[^1]);
        sessions.Check(id, _alice);
        Assert.Equal(2, _env.Notices.Count);

        _kit.Advance(TimeSpan.FromSeconds(119 * 60 + 5));
        sessions.Sweep();
        Assert.Equal(new[] { AkmlSql.Core.Ipc.Messages.AccountNoticeKinds.IdleWarning, AkmlSql.Core.Ipc.Messages.AccountNoticeKinds.IdleCleared,
            AkmlSql.Core.Ipc.Messages.AccountNoticeKinds.IdleWarning }, _env.Notices.Where(n => n.Session == id).Select(n => n.Kind));
    }

    [Fact]
    public void The_maximum_age_ends_a_session_however_active()
    {
        var sessions = NewSessions();
        var (id, _) = sessions.Create(_alice, null, null);

        for (var i = 0; i < 12; i++)
        {
            _kit.Advance(TimeSpan.FromMinutes(59));
            Assert.True(sessions.Check(id, _alice).IsValid);
        }
        _kit.Advance(TimeSpan.FromMinutes(13));

        Assert.Equal("max_age", sessions.Check(id, _alice).EndReason);
    }

    [Fact]
    public void The_sweeper_ends_expired_sessions_and_records_why()
    {
        var sessions = NewSessions();
        var (id, _) = sessions.Create(_alice, null, null);
        _kit.Advance(TimeSpan.FromMinutes(121));

        sessions.Sweep();

        var row = Assert.Single(ReadSessions());
        Assert.NotNull(row.EndedUtc);
        Assert.Equal("idle", row.EndReason);
        Assert.Equal(new[] { id }, _env.ClosedBridgeSessions);
        Assert.Contains(_audit.Of(AuditEvents.SessionEnded), e => e.Target == "session:" + id);
    }

    [Fact]
    public void A_shorter_policy_ends_sessions_at_the_next_sweep()
    {
        var sessions = NewSessions();
        var (id, _) = sessions.Create(_alice, null, null);
        _kit.Advance(TimeSpan.FromMinutes(30));
        sessions.Sweep();
        Assert.True(sessions.Check(id, _alice).IsValid);
        _kit.Advance(TimeSpan.FromMinutes(20));

        _kit.Exec("UPDATE policy SET idle_minutes = 15 WHERE id = 1");
        sessions.Sweep();

        Assert.Equal("idle", Assert.Single(ReadSessions()).EndReason);
    }

    [Fact]
    public void A_running_query_keeps_a_session_from_going_idle()
    {
        var sessions = NewSessions();
        var (id, _) = sessions.Create(_alice, null, null);
        _env.EngineSessions["tab-1"] = id;
        _env.Running.Add("tab-1");

        _kit.Advance(TimeSpan.FromMinutes(200));
        sessions.Sweep();
        Assert.Null(Assert.Single(ReadSessions()).EndedUtc);
        Assert.True(sessions.Check(id, _alice).IsValid);

        _env.Running.Clear();
        _kit.Advance(TimeSpan.FromMinutes(121));
        sessions.Sweep();
        Assert.Equal("idle", Assert.Single(ReadSessions()).EndReason);
    }

    [Fact]
    public void Activity_is_written_to_the_store_by_the_flush()
    {
        var sessions = NewSessions();
        var (id, _) = sessions.Create(_alice, null, null);
        var created = Assert.Single(ReadSessions()).LastActivity;

        _kit.Advance(TimeSpan.FromMinutes(10));
        sessions.Touch(id);
        Assert.Equal(created, Assert.Single(ReadSessions()).LastActivity);

        sessions.Flush();
        Assert.Equal(_kit.Now, Assert.Single(ReadSessions()).LastActivity);
        Assert.Equal(_kit.Now.AddMinutes(120), Assert.Single(ReadSessions()).IdleExpires);
    }

    [Fact]
    public void Sessions_survive_a_restart()
    {
        var first = NewSessions();
        var (id, token) = first.Create(_alice, null, null);
        _kit.Advance(TimeSpan.FromMinutes(5));
        first.Touch(id);
        first.Dispose();   // flushes

        var restarted = NewSessions();

        Assert.Equal(id, restarted.Validate(token)!.SessionId);
        Assert.True(restarted.Check(id, _alice).IsValid);
    }

    [Fact]
    public void Ending_closes_the_browsers_and_the_bound_engine_sessions_within_the_call()
    {
        var sessions = NewSessions();
        var (a1, _) = sessions.Create(_alice, null, null);
        var (a2, _) = sessions.Create(_alice, null, null);
        var (b1, _) = sessions.Create(_bob, null, null);
        _env.EngineSessions["tab-a1"] = a1;
        _env.EngineSessions["tab-a2"] = a2;
        _env.EngineSessions["tab-b1"] = b1;

        var ended = sessions.End(new[] { a1, b1 }, "ended_by_admin");

        Assert.Equal(2, ended);
        Assert.Equal(new[] { a1, b1 }.OrderBy(x => x), _env.ClosedBridgeSessions.OrderBy(x => x));
        Assert.Equal("session ended: ended_by_admin", _env.LastReason);
        Assert.Equal(new[] { "tab-a1", "tab-b1" }, _env.ClosedEngineSessions.OrderBy(x => x));
        Assert.False(sessions.Check(a1, _alice).IsValid);
        Assert.True(sessions.Check(a2, _alice).IsValid);
        Assert.Equal("ended_by_admin", ReadSessions().Single(r => r.Id == a1).EndReason);
    }

    [Fact]
    public void Ending_a_session_twice_counts_it_once()
    {
        var sessions = NewSessions();
        var (id, _) = sessions.Create(_alice, null, null);

        Assert.Equal(1, sessions.End(new[] { id }, "signed_out"));
        Assert.Equal(0, sessions.End(new[] { id }, "signed_out"));
        Assert.Equal("signed_out", Assert.Single(ReadSessions()).EndReason);
    }

    [Fact]
    public void A_password_change_ends_the_users_other_sessions_and_keeps_the_current_one()
    {
        var sessions = NewSessions();
        var (current, _) = sessions.Create(_alice, null, null);
        var (other, _) = sessions.Create(_alice, null, null);
        var (bobs, _) = sessions.Create(_bob, null, null);

        var ended = sessions.EndAllOf(_alice, "password_changed", exceptSessionId: current);

        Assert.Equal(1, ended);
        Assert.True(sessions.Check(current, _alice).IsValid);
        Assert.False(sessions.Check(other, _alice).IsValid);
        Assert.True(sessions.Check(bobs, _bob).IsValid);
        Assert.Equal("password_changed", ReadSessions().Single(r => r.Id == other).EndReason);
    }

    [Fact]
    public void Ending_every_session_ends_them_all()
    {
        var sessions = NewSessions();
        sessions.Create(_alice, null, null);
        sessions.Create(_bob, null, null);

        Assert.Equal(2, sessions.EndAll("team_off"));
        Assert.All(ReadSessions(), r => Assert.Equal("team_off", r.EndReason));
    }

    [Fact]
    public void A_users_sessions_are_listed_newest_first_without_their_tokens()
    {
        var sessions = NewSessions();
        var (older, _) = sessions.Create(_alice, "10.0.0.1", "Firefox");
        _kit.Advance(TimeSpan.FromMinutes(1));
        var (newer, _) = sessions.Create(_alice, "10.0.0.2", "Edge");
        sessions.Create(_bob, null, null);

        var list = sessions.ListOf(_alice);

        Assert.Equal(new[] { newer, older }, list.Select(s => s.SessionId));
        Assert.Equal("Edge", list[0].BrowserLabel);
        Assert.Equal("10.0.0.2", list[0].SourceAddress);
    }

    // UI test 2026-12-29, SI-6: the label is the browser's own word, and it is shown in the lists of sessions.
    [Theory]
    [InlineData("Edge on Windows", "Edge on Windows")]
    [InlineData("Edge\r\non \u202eWindows\u0007 ", "Edgeon Windows")]
    [InlineData(null, null)]
    public void A_browser_label_is_kept_as_one_plain_line(string? sent, string? kept)
    {
        var sessions = NewSessions();
        sessions.Create(_alice, null, sent);
        sessions.Create(_bob, null, new string('x', 300));

        Assert.Equal(kept, Assert.Single(sessions.ListOf(_alice)).BrowserLabel);
        Assert.Equal(100, Assert.Single(sessions.ListOf(_bob)).BrowserLabel!.Length);
    }

    [Fact]
    public void A_reload_picks_up_sessions_the_support_tool_ended()
    {
        var sessions = NewSessions();
        var (id, _) = sessions.Create(_alice, null, null);
        _kit.EndSession(id, "restored");

        sessions.Reload();

        Assert.False(sessions.Check(id, _alice).IsValid);
        Assert.Contains(id, _env.ClosedBridgeSessions);
    }

    /// <summary>Code review of PR #262: a reload emptied the maps in place while requests read them without a lock, so every
    /// request during the reload query found no session and its browser was signed out.</summary>
    [Fact]
    public void Requests_during_a_reload_still_find_their_session()
    {
        var sessions = NewSessions();
        var (id, token) = sessions.Create(_alice, null, null);
        var others = Enumerable.Range(0, 50).Select(_ => sessions.Create(_bob, null, null)).ToList();
        var stop = DateTime.UtcNow.AddMilliseconds(600);
        var misses = 0;

        var reloads = Task.Run(() => { while (DateTime.UtcNow < stop) sessions.Reload(); });
        while (!reloads.IsCompleted)
        {
            if (!sessions.Check(id, _alice).IsValid) misses++;
            if (sessions.Validate(token) == null) misses++;
        }
        reloads.GetAwaiter().GetResult();

        Assert.Equal(0, misses);
        Assert.Empty(_env.ClosedBridgeSessions);
        Assert.Equal(others.Count, sessions.CountOf(_bob));
    }

    [Fact]
    public void A_reload_keeps_activity_not_yet_written_and_a_sign_in_made_meanwhile()
    {
        var sessions = NewSessions();
        var (id, _) = sessions.Create(_alice, null, null);
        _kit.Advance(TimeSpan.FromMinutes(100));
        Assert.True(sessions.Check(id, _alice).IsValid);   // activity at +100 min, in memory only (idle is 120 min)

        sessions.Reload();
        var (later, _) = sessions.Create(_bob, null, null);
        _kit.Advance(TimeSpan.FromMinutes(100));           // +200 min: idle only if the reload forgot the activity at +100
        sessions.Sweep();

        Assert.True(sessions.Check(id, _alice).IsValid);
        Assert.True(sessions.Check(later, _bob).IsValid);
    }

    /// <summary>Code review of PR #262: the checks every request makes read the policy from memory, refreshed every few
    /// seconds and at once after a change; the sweep still reads the store.</summary>
    [Fact]
    public void Request_checks_read_the_policy_from_memory_and_a_change_reaches_them()
    {
        var policy = new TeamPolicyStore(_kit.Store);
        var before = policy.Current();

        _kit.Exec("UPDATE policy SET idle_minutes = 15 WHERE id = 1");
        Assert.Equal(before.IdleMinutes, policy.Current().IdleMinutes);   // served from memory
        Assert.Equal(15, policy.Get().IdleMinutes);                         // the store, for the sweep and the admin pages

        policy.Invalidate();
        var now = policy.Current();
        Assert.Equal(15, now.IdleMinutes);

        now.IdleMinutes = 30;
        Assert.True(policy.Set(now).Ok);
        Assert.Equal(30, policy.Current().IdleMinutes);                     // Set drops what was in memory
    }

    private sealed record Row(string Id, string TokenHash, DateTimeOffset? LastActivity, DateTimeOffset? IdleExpires, DateTimeOffset? EndedUtc, string? EndReason);

    private List<Row> ReadSessions()
    {
        using var conn = _kit.Store.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT id, token_hash, last_activity_utc, idle_expires_utc, ended_utc, end_reason FROM sessions";
        using var reader = cmd.ExecuteReader();
        var rows = new List<Row>();
        while (reader.Read())
        {
            rows.Add(new Row(reader.GetString(0), reader.GetString(1), TeamStore.ParseIso(reader.GetValue(2)),
                TeamStore.ParseIso(reader.GetValue(3)), TeamStore.ParseIso(reader.GetValue(4)), reader.IsDBNull(5) ? null : reader.GetString(5)));
        }
        return rows;
    }

    private sealed class FakeEnvironment : ITeamSessionEnvironment
    {
        public List<string> ClosedBridgeSessions { get; } = new();
        public List<string> ClosedEngineSessions { get; } = new();
        public Dictionary<string, string> EngineSessions { get; } = new();   // engine session -> sign-in session
        public HashSet<string> Running { get; } = new();
        public string? LastReason { get; private set; }
        public List<(string Session, string Kind)> Notices { get; } = new();

        public void Notify(string signInSessionId, string kind, string? text) => Notices.Add((signInSessionId, kind));

        public int CloseBridgeConnections(IReadOnlyCollection<string> signInSessionIds, string reason)
        {
            ClosedBridgeSessions.AddRange(signInSessionIds);
            LastReason = reason;
            return signInSessionIds.Count;
        }

        public IReadOnlyList<string> EngineSessionsOf(IReadOnlyCollection<string> signInSessionIds) =>
            EngineSessions.Where(kv => signInSessionIds.Contains(kv.Value)).Select(kv => kv.Key).ToList();

        public bool IsRunning(string engineSessionId) => Running.Contains(engineSessionId);

        public void CloseEngineSession(string engineSessionId) => ClosedEngineSessions.Add(engineSessionId);
    }
}

/// <summary>Spec 048 (T055): the notifier sends request-id-0 <c>AccountNotice</c> frames to a user's connections.</summary>
public sealed class TeamNotifierTests
{
    [Fact]
    public void A_notice_is_an_account_notice_frame_for_that_user()
    {
        var sent = new List<(string User, AkmlSql.Core.Ipc.RpcMessage Message)>();
        var notifier = new TeamNotifier((user, message) => { sent.Add((user, message)); return 2; });

        var reached = notifier.ConnectionRevoked("user-a", "Your access to Sales was removed.", new[] { "tab-1" });

        Assert.Equal(2, reached);
        var (user, message) = Assert.Single(sent);
        Assert.Equal("user-a", user);
        Assert.Equal(AkmlSql.Core.Ipc.MessageTypes.AccountNotice, message.MessageType);
        Assert.Equal(0, message.RequestId);
        var notice = MessagePack.MessagePackSerializer.Deserialize<AkmlSql.Core.Ipc.Messages.AccountNoticeMessage>(message.Payload!);
        Assert.Equal(AkmlSql.Core.Ipc.Messages.AccountNoticeKinds.ConnectionRevoked, notice.Kind);
        Assert.Equal(new[] { "tab-1" }, notice.SessionIds);
    }
}
