using AkmlSql.Core.Ipc;
using AkmlSql.Core.Ipc.Messages;
using AkmlSql.Web.Services;
using AkmlSql.Web.Tests.Bridge;
using Xunit;

namespace AkmlSql.Web.Tests.History;

/// <summary>
/// UI test 2026-12-29 (found while fixing GR-1): a row of the History page is a query with all its runs, because the search groups them.
/// What is done to the row goes to all of them, as in SSMS. Sent for the newest run alone, "2 versions" opened an empty list, a deleted
/// query came back with one run less, and a star set on an earlier run could not be taken away.
/// </summary>
public sealed class HistoryServiceTests
{
    private readonly FakeEngineBridge _bridge = new()
    {
        RequestAnswer = (_, _) => new HistoryActionResponse { Success = true, DeletedCount = 3, Versions = new[] { new HistoryVersionDto { Id = 1 } } },
    };

    private readonly HistoryService _history;

    public HistoryServiceTests()
    {
        _bridge.SetState(BridgeState.Open);
        _history = new HistoryService(_bridge, new FakeDiagnosticsRingBuffer());
    }

    private HistoryActionRequest Sent()
    {
        var (type, request) = Assert.Single(_bridge.Requests);
        Assert.Equal(MessageTypes.HistoryAction, type);
        return Assert.IsType<HistoryActionRequest>(request);
    }

    [Fact]
    public async Task The_versions_of_a_query_are_those_of_all_its_runs()
    {
        Assert.Single(await _history.GetVersionsAsync(7, default));

        Assert.Equal((HistoryActions.GetVersions, true), (Sent().Action, Sent().GroupScope));
    }

    [Fact]
    public async Task A_deleted_query_goes_with_all_its_runs()
    {
        Assert.Equal(3, await _history.DeleteAsync(new[] { 7L }, default));

        Assert.Equal((HistoryActions.Delete, true), (Sent().Action, Sent().GroupScope));
    }

    [Fact]
    public async Task A_star_is_that_of_the_query_and_not_of_its_newest_run()
    {
        Assert.True(await _history.ToggleFavoriteAsync(7, default));

        Assert.Equal((HistoryActions.ToggleFavorite, true), (Sent().Action, Sent().GroupScope));
    }

    // UI test 2026-12-29, HS-3
    [Fact]
    public async Task What_a_deletion_removes_is_asked_for_the_same_runs_the_deletion_takes()
    {
        _bridge.RequestAnswer = (_, _) => new HistoryActionResponse { Success = true, RunCount = 5, VersionCount = 2 };

        Assert.Equal((5, 2), await _history.CountDeletionAsync(new[] { 7L }, default));

        Assert.Equal((HistoryActions.CountDeletion, true, 7L), (Sent().Action, Sent().GroupScope, Assert.Single(Sent().EntryIds)));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task An_engine_that_cannot_count_says_nothing(bool success)
    {
        _bridge.RequestAnswer = (_, _) => new HistoryActionResponse { Success = success, Error = "Unknown action: 14" };

        Assert.Null(await _history.CountDeletionAsync(new[] { 7L }, default));
    }
}
