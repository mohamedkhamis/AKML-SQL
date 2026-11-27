using System.Text;
using AkmlSql.Core.Ipc.Messages;
using AkmlSql.Core.Team;
using AkmlSql.Engine.Team;
using AkmlSql.Engine.Team.Audit;
using Microsoft.Data.Sqlite;
using Xunit;

namespace AkmlSql.Engine.Tests.Team.Audit;

/// <summary>Spec 048 T141: durable append-only audit, complete once, bounded text, retention and stable search pages.</summary>
public sealed class AuditLogTests : IDisposable
{
    private readonly TeamTestKit _kit = new();
    public AuditLogTests() => _kit.SetState(TeamStates.On);
    public void Dispose() => _kit.Dispose();
    private IAuditLog Log => _kit.Services.Audit;
    private AuditSearchResponse Search(AuditSearchRequest? request = null)
    {
        Assert.NotEqual(nameof(NullAuditLog), Log.GetType().Name);
        return (AuditSearchResponse)Log.GetType().GetMethod("Search")!.Invoke(Log, new object[] { request ?? new() })!;
    }
    private long Write(string name = AuditEvents.StatementRun, string outcome = AuditOutcomes.Succeeded, string? user = null, string? sql = null) =>
        Log.Write(new() { Event = name, Outcome = outcome, UserId = user, StatementText = sql, ConnectionName = "Reporting",
            Server = "sql01", Database = "Sales", Details = "{\"reason\":\"test\"}" });

    [Fact]
    public void Export_snapshot_excludes_events_written_between_pages()
    {
        Write(sql: "oldest"); Write(sql: "middle"); var last = Write(sql: "newest");
        var first = Search(new() { Limit = 1 });
        Write(sql: "arrived during export");
        var rest = Search(new() { Limit = 100, Offset = 1, SnapshotId = first.SnapshotId });
        Assert.Equal(3, rest.Total);
        Assert.Equal(2, rest.Entries.Length);
        Assert.All(rest.Entries, e => Assert.True(e.Id < last));
    }

    [Fact]
    public void A_pending_run_from_an_earlier_engine_is_reported_as_unknown()
    {
        var id = Write(outcome: AuditOutcomes.Started);
        Assert.Equal(AuditOutcomes.Started, Assert.Single(Search().Entries).Outcome);
        using var restarted = TeamServices.Create(_kit.Location, true, keyProtector: new TeamTestKit.TestKeyProtector(), clock: () => _kit.Now, kdfIterations: 1000);
        var log = restarted.Audit;
        Assert.NotEqual(nameof(NullAuditLog), log.GetType().Name);
        var result = (AuditSearchResponse)log.GetType().GetMethod("Search")!.Invoke(log, new object[] { new AuditSearchRequest() })!;
        Assert.Equal(id, Assert.Single(result.Entries).Id);
        Assert.Equal(AuditOutcomes.Unknown, result.Entries[0].Outcome);
    }

    [Fact]
    public void Activation_creates_the_schema_and_indexes_and_write_returns_a_durable_id()
    {
        var id = Write();
        Assert.True(id > 0);
        Assert.True(File.Exists(_kit.Location.AuditDbPath));
        using var conn = new SqliteConnection("Data Source=" + _kit.Location.AuditDbPath);
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT name FROM sqlite_master WHERE type='index' AND tbl_name='audit_events'";
        using var reader = cmd.ExecuteReader();
        var indexes = new List<string>();
        while (reader.Read()) indexes.Add(reader.GetString(0));
        Assert.True(indexes.Count >= 3);
        var entry = Assert.Single(Search().Entries);
        Assert.Equal(id, entry.Id);
        Assert.Equal(_kit.Now, entry.AtUtc);
    }

    [Fact]
    public void A_library_only_store_does_not_create_an_audit_database()
    {
        using var classic = new TeamTestKit();
        classic.Services.Library.Tree(new(TeamStore.OwnerUserId, false), null);
        Assert.IsType<NullAuditLog>(classic.Services.Audit);
        Assert.False(File.Exists(classic.Location.AuditDbPath));
    }

    [Fact]
    public void Complete_changes_only_a_started_run_once_and_keeps_its_original_fields()
    {
        var id = Write(outcome: AuditOutcomes.Started, sql: "SELECT 1;");
        Assert.Equal(AuditOutcomes.Started, Assert.Single(Search().Entries).Outcome);
        Log.Complete(id, AuditOutcomes.Succeeded, 7, 18, null);
        Log.Complete(id, AuditOutcomes.Failed, 90, 100, "{\"changed\":true}");
        var entry = Assert.Single(Search().Entries);
        Assert.Equal((AuditOutcomes.Succeeded, 7L, 18L), (entry.Outcome, entry.RowsAffected, entry.DurationMs));
        Assert.Equal("SELECT 1;", entry.StatementText);
        Assert.Contains("reason", entry.Details);
        var ordinary = Write(AuditEvents.UserCreated);
        Log.Complete(ordinary, AuditOutcomes.Failed, 1, 1, null);
        Assert.All(Search().Entries, e => Assert.Equal(AuditOutcomes.Succeeded, e.Outcome));
    }

    [Theory]
    [InlineData("a")]
    [InlineData("€")]
    [InlineData("😀")]
    public void The_statement_cap_is_64_KB_of_valid_UTF8_with_a_shortened_flag(string character)
    {
        var sql = string.Concat(Enumerable.Repeat(character, 70_000));
        Write(sql: sql);
        var entry = Assert.Single(Search().Entries);
        Assert.True(entry.Shortened);
        Assert.True(Encoding.UTF8.GetByteCount(entry.StatementText!) <= 65_536);
        Assert.StartsWith(character, entry.StatementText);
        Assert.DoesNotContain('�', entry.StatementText!);
    }

    [Fact]
    public void Search_combines_filters_and_pages_in_deterministic_order()
    {
        var user = _kit.AddUser("ana", BuiltInRoles.Analyst);
        Write(user: user, sql: "SELECT needle;");
        _kit.Advance(TimeSpan.FromSeconds(1));
        var newest = Write(user: user, sql: "SELECT needle again;");
        Write(AuditEvents.UserCreated, user: user);
        Write(user: _kit.AddUser("ben", BuiltInRoles.Developer), sql: "SELECT needle;");
        var filter = new AuditSearchRequest { UserId = user, Events = new[] { AuditEvents.StatementRun }, ConnectionName = "Reporting",
            FromUtc = _kit.Now - TimeSpan.FromSeconds(2), ToUtc = _kit.Now + TimeSpan.FromSeconds(1), Text = "needle", Limit = 1 };
        var first = Search(filter);
        Assert.Equal(2, first.Total);
        Assert.Equal(newest, Assert.Single(first.Entries).Id);
        filter.Offset = 1;
        Assert.True(Assert.Single(Search(filter).Entries).Id < newest);
        filter.ConnectionName = "Other";
        Assert.Empty(Search(filter).Entries);
    }

    [Fact]
    public void Review_browsing_is_deduplicated_per_reviewer_event_and_target_for_ten_minutes()
    {
        var user = _kit.AddUser("admin", BuiltInRoles.Administrator);
        var review = new AuditEvent { Event = AuditEvents.ReviewLibrary, Outcome = AuditOutcomes.Succeeded, UserId = user, Target = "user:ana" };
        Assert.True(Log.Write(review) > 0);
        Assert.Equal(0, Log.Write(review));
        Assert.True(Log.Write(review with { Target = "user:ben" }) > 0);
        Assert.True(Log.Write(review with { Event = AuditEvents.ReviewHistory }) > 0);
        _kit.Advance(TimeSpan.FromMinutes(10));
        Assert.True(Log.Write(review) > 0);
        Assert.Equal(4, Search().Total);
    }

    [Fact]
    public void Retention_uses_the_current_policy_and_never_removes_newer_entries()
    {
        Write();
        _kit.Advance(TimeSpan.FromDays(31));
        var recent = Write();
        _kit.Exec("UPDATE policy SET audit_retention_days=30 WHERE id=1");
        Assert.NotEqual(nameof(NullAuditLog), Log.GetType().Name);
        Log.GetType().GetMethod("PurgeExpired")!.Invoke(Log, null);
        Assert.Equal(recent, Assert.Single(Search().Entries).Id);
    }

    [Fact]
    public void The_public_surface_has_no_edit_or_arbitrary_delete_operation()
    {
        Assert.NotEqual(nameof(NullAuditLog), Log.GetType().Name);
        var methods = Log.GetType().GetMethods().Where(m => m.DeclaringType == Log.GetType() && !m.IsSpecialName).Select(m => m.Name).Distinct();
        Assert.All(methods, name => Assert.Contains(name, new[] { "Write", "Complete", "Search", "PurgeExpired", "Dispose" }));
    }
}
