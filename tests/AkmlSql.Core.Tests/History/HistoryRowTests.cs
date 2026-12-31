using AkmlSql.Core.Ipc.Messages;
using AkmlSql.Core.Models.History;
using Xunit;

namespace AkmlSql.Core.Tests.History;

/// <summary>UI test 2026-12-29, HS-1: the same row under another run's id, by the rule the engine groups with.</summary>
public class HistoryRowTests
{
    private static HistoryEntryDto Entry(long id, string? session, string? hash, int kind = 0) => new() { Id = id, SessionKey = session, ContentHash = hash, Kind = kind };

    [Theory]
    [InlineData("tab", "a", 0, "tab", "b", 0, true)]     // one session, another text
    [InlineData("tab", "a", 0, "tab", "a", 1, false)]    // the same tab on the other kind of server
    [InlineData("tab", "a", 0, "tab2", "a", 0, false)]   // the same text in two tabs
    [InlineData("tab", "a", 0, null, "a", 0, false)]
    [InlineData(null, "a", 0, null, "a", 0, true)]       // no session: the runs of one text
    [InlineData(null, "a", 0, "", "a", 0, true)]
    [InlineData(null, "a", 0, null, "a", 1, false)]
    [InlineData(null, "a", 0, null, "b", 0, false)]
    [InlineData(null, null, 0, null, null, 0, false)]    // nothing known: not the same
    public void A_row_is_a_session_or_a_text_on_one_kind_of_server(string? s1, string? h1, int k1, string? s2, string? h2, int k2, bool same)
    {
        Assert.Equal(same, HistoryRow.IsSame(Entry(1, s1, h1, k1), Entry(2, s2, h2, k2)));
        Assert.Equal(same, HistoryRow.IsSame(Entry(2, s2, h2, k2), Entry(1, s1, h1, k1)));
    }

    [Fact]
    public void An_entry_is_itself_and_none_is_no_entry()
    {
        Assert.True(HistoryRow.IsSame(Entry(1, null, null), Entry(1, "tab", "a")));
        Assert.False(HistoryRow.IsSame(null, Entry(1, "tab", "a")));
        Assert.False(HistoryRow.IsSame(null, null));
    }
}
