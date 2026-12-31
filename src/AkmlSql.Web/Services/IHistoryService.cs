using System;
using System.Threading;
using System.Threading.Tasks;
using AkmlSql.Core.Ipc;
using AkmlSql.Core.Ipc.Messages;

namespace AkmlSql.Web.Services;

/// <summary>
/// Browser-side facade over the engine's SQL History IPC (HistoryRecord=40, HistorySearch=41,
/// HistoryAction=42), reachable over the WebSocket bridge. Every method no-ops / returns an empty
/// result when the bridge is not <see cref="BridgeState.Open"/>; failures are logged, never thrown.
/// </summary>
public interface IHistoryService
{
    /// <summary>True when the engine bridge is open (history can be read/written).</summary>
    bool IsAvailable { get; }

    Task<HistorySearchResponse> SearchAsync(HistorySearchRequest request, CancellationToken ct);

    /// <summary>Records a completed execution (fire-and-forget notification).</summary>
    Task RecordAsync(HistoryRecordRequest request, CancellationToken ct);

    Task<bool> ToggleFavoriteAsync(long id, CancellationToken ct);
    Task<bool> RenameAsync(long id, string newName, CancellationToken ct);
    Task<int> DeleteAsync(long[] ids, CancellationToken ct);
    Task<int> RemoveOlderThanAsync(long anchorId, bool keepFavorites, CancellationToken ct);
    Task<string?> GetFullSqlAsync(long id, CancellationToken ct);
    Task<HistoryVersionDto[]> GetVersionsAsync(long id, CancellationToken ct);
    Task<(string left, string right)?> GetDiffAsync(long a, long b, CancellationToken ct);

    /// <summary>UI test 2026-12-29, HS-3: the runs and versions that <see cref="DeleteAsync"/> of these entries would remove now (0 and 0:
    /// none of them exists any more). Null when the engine cannot say: an older one, or no answer in time.</summary>
    Task<(int Runs, int Versions)?> CountDeletionAsync(long[] ids, CancellationToken ct) => Task.FromResult<(int Runs, int Versions)?>(null);

    /// <summary>UI test 2026-12-29, HS-2: how many entries <see cref="RemoveOlderEntriesAsync"/> would remove now. Entries is null when the
    /// engine cannot say (<see cref="HistoryAnswer.None"/>): an older one, or no answer in time.</summary>
    Task<(HistoryAnswer Answer, int? Entries)> CountOlderAsync(long anchorId, bool keepFavorites, CancellationToken ct) =>
        Task.FromResult<(HistoryAnswer, int?)>((HistoryAnswer.None, null));

    /// <summary>Removes the entries whose last run is before <paramref name="anchorId"/>, each with all its runs. Entries is null when an
    /// older engine did it: that one removed Runs single runs, also of the anchor and of newer entries.</summary>
    async Task<(HistoryAnswer Answer, int? Entries, int Runs)> RemoveOlderEntriesAsync(long anchorId, bool keepFavorites, CancellationToken ct) =>
        (HistoryAnswer.Done, null, await RemoveOlderThanAsync(anchorId, keepFavorites, ct));

    /// <summary>UI test 2026-12-29, HS-1: the whole texts of several entries. An entry that is left out does not exist any more. Null
    /// when the engine did not answer for all of them: then nothing is known of any.</summary>
    async Task<IReadOnlyDictionary<long, string>?> GetFullSqlAsync(long[] ids, CancellationToken ct)
    {
        var texts = new Dictionary<long, string>();
        foreach (var id in ids)
        {
            if (await GetFullSqlAsync(id, ct) is not { } sql) return null;
            texts[id] = sql;
        }
        return texts;
    }
}

/// <summary>What the engine said about an entry named by its id.</summary>
public enum HistoryAnswer
{
    /// <summary>No answer, or one that does not tell.</summary>
    None,
    Done,
    /// <summary>The entry does not exist (any more).</summary>
    Gone,
}

internal sealed class HistoryService : IHistoryService
{
    private readonly IEngineBridge _bridge;
    private readonly IDiagnosticsRingBuffer _diagnostics;

    public HistoryService(IEngineBridge bridge, IDiagnosticsRingBuffer diagnostics)
    {
        _bridge = bridge ?? throw new ArgumentNullException(nameof(bridge));
        _diagnostics = diagnostics ?? throw new ArgumentNullException(nameof(diagnostics));
    }

    public bool IsAvailable => _bridge.State == BridgeState.Open;

    public async Task<HistorySearchResponse> SearchAsync(HistorySearchRequest request, CancellationToken ct)
    {
        if (!IsAvailable)
            return new HistorySearchResponse { Success = false, Entries = Array.Empty<HistoryEntryDto>(), TotalCount = 0 };
        try
        {
            var r = await _bridge.SendAsync<HistorySearchRequest, HistorySearchResponse>(
                MessageTypes.HistorySearch, request, ct).ConfigureAwait(false);
            return r ?? new HistorySearchResponse { Success = false, Entries = Array.Empty<HistoryEntryDto>() };
        }
        catch (Exception ex)
        {
            _diagnostics.Log(DiagnosticLevel.Warn, "history", $"HistorySearch failed: {ex.Message}");
            return new HistorySearchResponse { Success = false, Entries = Array.Empty<HistoryEntryDto>(), Error = ex.Message };
        }
    }

    public async Task RecordAsync(HistoryRecordRequest request, CancellationToken ct)
    {
        if (!IsAvailable) return;
        try
        {
            await _bridge.SendNotificationAsync(MessageTypes.HistoryRecord, request, ct).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _diagnostics.Log(DiagnosticLevel.Trace, "history", $"HistoryRecord send failed: {ex.Message}");
        }
    }

    // UI test 2026-12-29: a row of the page is a query with all its runs (the search groups them), so a star, a deletion and the versions
    // are those of the whole query, as in SSMS. Asked for the newest run alone, "2 versions" opened an empty list, a deleted query came
    // back with one run less, and a star that an earlier run had could not be taken away.
    public Task<bool> ToggleFavoriteAsync(long id, CancellationToken ct) =>
        ActionBool(new HistoryActionRequest { Action = HistoryActions.ToggleFavorite, EntryIds = new[] { id }, GroupScope = true }, ct);

    public Task<bool> RenameAsync(long id, string newName, CancellationToken ct) =>
        ActionBool(new HistoryActionRequest { Action = HistoryActions.Rename, EntryIds = new[] { id }, NewName = newName }, ct);

    public async Task<int> DeleteAsync(long[] ids, CancellationToken ct)
    {
        var r = await Action(new HistoryActionRequest { Action = HistoryActions.Delete, EntryIds = ids, GroupScope = true }, ct);
        return r?.DeletedCount ?? 0;
    }

    public async Task<int> RemoveOlderThanAsync(long anchorId, bool keepFavorites, CancellationToken ct) =>
        (await RemoveOlderEntriesAsync(anchorId, keepFavorites, ct)).Runs;

    public async Task<(HistoryAnswer Answer, int? Entries, int Runs)> RemoveOlderEntriesAsync(long anchorId, bool keepFavorites, CancellationToken ct)
    {
        var r = await Action(Older(HistoryActions.RemoveOlderThan, anchorId, keepFavorites), ct);
        return (AnswerOf(r), r?.EntryCount, r?.DeletedCount ?? 0);
    }

    public async Task<(HistoryAnswer Answer, int? Entries)> CountOlderAsync(long anchorId, bool keepFavorites, CancellationToken ct)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(CountLimit);
        var r = await Action(Older(HistoryActions.CountOlder, anchorId, keepFavorites), limit.Token);
        return (AnswerOf(r), r is { Success: true } ? r.EntryCount : null);
    }

    private static HistoryActionRequest Older(int action, long anchorId, bool keepFavorites) =>
        new() { Action = action, EntryIds = new[] { anchorId }, KeepFavorites = keepFavorites, GroupScope = true };

    private static HistoryAnswer AnswerOf(HistoryActionResponse? r) =>
        r is { Success: true } ? HistoryAnswer.Done : r?.Error == HistoryActions.NotFound ? HistoryAnswer.Gone : HistoryAnswer.None;

    /// <summary>How many entries one request for whole texts names.</summary>
    internal const int TextsAtOnce = 100;

    public async Task<IReadOnlyDictionary<long, string>?> GetFullSqlAsync(long[] ids, CancellationToken ct)
    {
        var texts = new Dictionary<long, string>();
        foreach (var part in ids.Chunk(TextsAtOnce))
            if (!await ReadAsync(part)) return null;
        return texts;

        async Task<bool> ReadAsync(long[] part)
        {
            if (part.Length == 1)
            {
                var one = await Action(new HistoryActionRequest { Action = HistoryActions.GetFullSql, EntryIds = part }, ct);
                if (one is { Success: true, FullSqlText: { } sql }) texts[part[0]] = sql;
                return AnswerOf(one) != HistoryAnswer.None;
            }
            var r = await Action(new HistoryActionRequest { Action = HistoryActions.GetEntries, EntryIds = part }, ct);
            if (r == null) return false;
            if (r is { Success: true, Entries: { } entries })
            {
                foreach (var entry in entries) texts[entry.Id] = entry.SqlText;
                return true;
            }
            // In Team mode one entry that is gone refuses them all: the halves find it.
            int half = part.Length / 2;
            return await ReadAsync(part[..half]) && await ReadAsync(part[half..]);
        }
    }

    public async Task<string?> GetFullSqlAsync(long id, CancellationToken ct)
    {
        var r = await Action(new HistoryActionRequest { Action = HistoryActions.GetFullSql, EntryIds = new[] { id } }, ct);
        return r?.FullSqlText;
    }

    public async Task<HistoryVersionDto[]> GetVersionsAsync(long id, CancellationToken ct)
    {
        var r = await Action(new HistoryActionRequest { Action = HistoryActions.GetVersions, EntryIds = new[] { id }, GroupScope = true }, ct);
        return r?.Versions ?? Array.Empty<HistoryVersionDto>();
    }

    public async Task<(string left, string right)?> GetDiffAsync(long a, long b, CancellationToken ct)
    {
        var r = await Action(new HistoryActionRequest { Action = HistoryActions.GetDiff, EntryIds = new[] { a, b } }, ct);
        return r is { Success: true } ? (r.DiffLeftSql ?? string.Empty, r.DiffRightSql ?? string.Empty) : null;
    }

    /// <summary>How long the question before a deletion waits for its numbers.</summary>
    internal static readonly TimeSpan CountLimit = TimeSpan.FromSeconds(3);

    public async Task<(int Runs, int Versions)?> CountDeletionAsync(long[] ids, CancellationToken ct)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(CountLimit);
        var r = await Action(new HistoryActionRequest { Action = HistoryActions.CountDeletion, EntryIds = ids, GroupScope = true }, limit.Token);
        return r is { Success: true, RunCount: { } runs, VersionCount: { } versions } ? (runs, versions) : null;
    }

    private async Task<HistoryActionResponse?> Action(HistoryActionRequest request, CancellationToken ct)
    {
        if (!IsAvailable) return null;
        try
        {
            return await _bridge.SendAsync<HistoryActionRequest, HistoryActionResponse>(
                MessageTypes.HistoryAction, request, ct).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _diagnostics.Log(DiagnosticLevel.Warn, "history", $"HistoryAction {request.Action} failed: {ex.Message}");
            return null;
        }
    }

    private async Task<bool> ActionBool(HistoryActionRequest request, CancellationToken ct)
    {
        var r = await Action(request, ct);
        return r?.Success == true;
    }
}
