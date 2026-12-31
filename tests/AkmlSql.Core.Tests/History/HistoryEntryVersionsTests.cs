using AkmlSql.Core.Ipc.Messages;
using AkmlSql.Core.Models.History;
using Xunit;

namespace AkmlSql.Core.Tests.History;

/// <summary>UI test 2026-12-29, HS-1: which version a History row is, from a current engine and from an older one.</summary>
public class HistoryEntryVersionsTests
{
    private static HistoryEntryDto Entry(string sql = "select 1", string? hash = null) => new()
    {
        Id = 7, SqlText = sql, ContentHash = hash ?? HistoryEntryVersions.HashOf(sql), Server = "pg:5432", Database = "db1", Kind = 1,
        ExecutedAt = "2026-12-29T10:00:00.0000000Z",
    };

    private static HistoryVersionDto Version(string sql, string? database = "db2", bool? isEntry = null, int? kind = null) => new()
    {
        Id = 1, SqlText = sql, SavedAt = "2026-12-29T11:00:00.0000000Z", Server = database == null ? null : "pg:5432", Database = database, IsEntry = isEntry, Kind = kind,
    };

    [Fact]
    public void A_current_engine_says_it_and_its_versions_are_taken_as_they_are()
    {
        var versions = new[] { Version("select 1", isEntry: false, kind: 1), Version("select 2", isEntry: true, kind: 1) };

        var (all, own) = HistoryEntryVersions.For(Entry(), "select 1", versions);

        Assert.Equal(1, own);
        Assert.Same(versions[1], all[1]);
    }

    [Theory]
    [InlineData(null)]                 // only the entry's hash is known
    [InlineData("SELECT\n  1 ")]       // the whole text is: white space and case make no other version
    public void An_older_engine_is_answered_by_the_text(string? fullSql)
    {
        var (all, own) = HistoryEntryVersions.For(Entry(), fullSql, new[] { Version("select 2"), Version("select 1") });

        Assert.Equal(1, own);
        Assert.Equal(fullSql ?? "select 1", all[1].SqlText);
        Assert.Equal(("db1", (int?)1, "2026-12-29T10:00:00.0000000Z"), (all[1].Database, all[1].Kind, all[1].SavedAt));
        Assert.Equal(("db2", (int?)1, "2026-12-29T11:00:00.0000000Z"), (all[0].Database, all[0].Kind, all[0].SavedAt));
    }

    [Fact]
    public void No_version_is_marked_when_none_is_the_entry()
    {
        Assert.Equal(-1, HistoryEntryVersions.For(Entry(), "select 3", new[] { Version("select 2") }).Own);
        Assert.Equal(-1, HistoryEntryVersions.For(new HistoryEntryDto { SqlText = "select 1" }, null, new[] { Version("select 1") }).Own);
        Assert.Equal(-1, HistoryEntryVersions.For(Entry(), "select 1", null).Own);
    }

    [Fact]
    public void Versions_that_name_no_place_ran_where_the_entry_did()
    {
        var (all, _) = HistoryEntryVersions.For(Entry(), "select 1", new[] { Version("select 2", database: null) });
        Assert.Equal(("pg:5432", "db1"), (all[0].Server, all[0].Database));
    }

    [Fact]
    public void The_hash_is_the_one_the_engine_stored_before()
        // Computed by the engine's own function before it moved here: the hashes in existing databases must keep matching.
        => Assert.Equal("822ae07d4783158bc1912bb623e5107cc9002d519e1143a9c200ed6ee18b6d0f", HistoryEntryVersions.HashOf(" SELECT \r\n 1 "));
}
