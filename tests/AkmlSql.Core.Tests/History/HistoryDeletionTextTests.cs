using AkmlSql.Core.Models.History;
using Xunit;

namespace AkmlSql.Core.Tests.History;

/// <summary>UI test 2026-12-29, HS-3: how much a deletion from History removes, in words.</summary>
public class HistoryDeletionTextTests
{
    [Theory]
    [InlineData(1, 1, 1, "Its 1 run is deleted.")]
    [InlineData(1, 3, 1, "All its 3 runs are deleted.")]
    [InlineData(1, 3, 2, "All its 3 runs and 2 versions are deleted.")]
    [InlineData(1, 1, 2, "Its 1 run and 2 versions are deleted.")]
    [InlineData(1, 0, 1, "Its 1 version is deleted.")]          // written, never run
    [InlineData(1, 0, 2, "All its 2 versions are deleted.")]
    [InlineData(1, null, null, "All its runs and versions are deleted.")]
    [InlineData(2, 2, 2, "All their 2 runs are deleted.")]
    [InlineData(2, 7, 3, "All their 7 runs and 3 versions are deleted.")]
    [InlineData(2, 1, 2, "Their 1 run is deleted.")]            // the other one was never run
    [InlineData(2, null, null, "All their runs and versions are deleted.")]
    public void It_names_the_runs_and_the_versions_that_go(int entries, int? runs, int? versions, string text)
        => Assert.Equal(text, HistoryDeletionText.For(entries, runs, versions, "deleted"));

    [Fact]
    public void SSMS_says_removed() => Assert.Equal("Its 1 run is removed.", HistoryDeletionText.For(1, 1, 1, "removed"));
}
