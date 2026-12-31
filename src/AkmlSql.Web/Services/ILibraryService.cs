using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using AkmlSql.Core.Ipc;
using AkmlSql.Core.Ipc.Messages;

namespace AkmlSql.Web.Services;

/// <summary>
/// Spec 048 (T080, contracts/ipc-team.md §4.4): the saved-queries library on the engine — <c>Library</c> (261) reads and
/// <c>LibraryAction</c> (263) writes. The engine answers for the signed-in user in Team mode and for the owner otherwise, so
/// the same calls serve both. A refusal or a lost engine comes back as the reply's <c>Message</c>; nothing here throws.
/// </summary>
public interface ILibraryService
{
    /// <summary>The engine advertises <c>library.v1</c>.</summary>
    bool IsAvailable { get; }

    Task<LibraryResponse> ReadAsync(LibraryRequest request);

    Task<LibraryActionResponse> ActAsync(LibraryActionRequest request);

    Task<FolderGrantsResponse> GrantsAsync(FolderGrantsRequest request) =>
        Task.FromResult(new FolderGrantsResponse { Message = "Folder grants are not available." });

    /// <summary>
    /// Import <c>.sql</c> files into <paramref name="folderId"/> (null: My queries). A file over 10 MB is skipped here and never
    /// sent; the rest go in requests of at most 12 MB each. The reply adds up every request's counts.
    /// </summary>
    Task<LibraryActionResponse> ImportAsync(string? folderId, IReadOnlyList<ImportFileDto> files);

    Task<LibraryResponse> TreeAsync(string? forUserId = null) =>
        ReadAsync(new LibraryRequest { Action = LibraryReadActions.Tree, ForUserId = forUserId });

    Task<LibraryResponse> SearchAsync(string text, string? forUserId = null, int offset = 0, int limit = 200) =>
        ReadAsync(new LibraryRequest { Action = LibraryReadActions.Search, Text = text, ForUserId = forUserId, Offset = offset, Limit = limit });

    Task<LibraryResponse> GetAsync(string queryId, string? forUserId = null) =>
        ReadAsync(new LibraryRequest { Action = LibraryReadActions.Get, QueryId = queryId, ForUserId = forUserId });

    Task<LibraryResponse> VersionsAsync(string queryId, string? forUserId = null) =>
        ReadAsync(new LibraryRequest { Action = LibraryReadActions.Versions, QueryId = queryId, ForUserId = forUserId });

    Task<LibraryResponse> GetVersionAsync(string queryId, int version, string? forUserId = null) =>
        ReadAsync(new LibraryRequest { Action = LibraryReadActions.GetVersion, QueryId = queryId, Version = version, ForUserId = forUserId });

    /// <summary>The text of a query in Recently deleted (LQ-20); <see cref="GetAsync"/> does not find it any more.</summary>
    Task<LibraryResponse> GetDeletedAsync(string queryId, string? forUserId = null) =>
        ReadAsync(new LibraryRequest { Action = LibraryReadActions.GetDeleted, QueryId = queryId, ForUserId = forUserId });

    Task<LibraryResponse> DeletedAsync(string? forUserId = null) =>
        ReadAsync(new LibraryRequest { Action = LibraryReadActions.Deleted, ForUserId = forUserId });
}

internal sealed class LibraryService(IEngineBridge bridge) : ILibraryService
{
    /// <summary>A query's text limit, in characters and in UTF-8 bytes (the editor's document limit).</summary>
    internal const int MaxTextLength = 10 * 1024 * 1024;

    /// <summary>The most one import request carries (research R15): well inside the 16 MB frame.</summary>
    internal const long MaxImportBatchBytes = 12L * 1024 * 1024;

    /// <summary>The capability the engine advertises for the library (Engine <c>Capabilities.LibraryV1</c>).</summary>
    internal const string Capability = "library.v1";

    public bool IsAvailable => bridge.Advertises(Capability);

    public async Task<LibraryResponse> ReadAsync(LibraryRequest request)
    {
        var reply = await Send(MessageTypes.LibraryRequest, request, m => new LibraryResponse { Ok = false, Message = m }).ConfigureAwait(false);
        if (NamesAuthors) return reply;
        foreach (var query in reply.Queries ?? Array.Empty<QueryHeaderDto>()) query.ModifiedBy = null;
        foreach (var version in reply.Versions ?? Array.Empty<VersionDto>()) version.SavedBy = null;
        if (reply.Query != null) reply.Query.ModifiedBy = null;
        return reply;
    }

    public async Task<LibraryActionResponse> ActAsync(LibraryActionRequest request)
    {
        var reply = await Send(MessageTypes.LibraryActionRequest, request, m => new LibraryActionResponse { Ok = false, Status = LibraryStatuses.Refused, Message = m },
            LostAnswer.OfLibrary(request.Action) is { } lost ? () => new LibraryActionResponse { Ok = false, Status = NoAnswer, Message = lost } : null).ConfigureAwait(false);
        if (!NamesAuthors && reply.Query != null) reply.Query.ModifiedBy = null;
        return reply;
    }

    /// <summary>
    /// Without Team mode there is one person, whom the engine calls Owner (UI test 2026-12-29, LQ-39). Taken out here, so no page, dialog
    /// or message says who saved a query; each of them leaves the words out when there is no name.
    /// </summary>
    private bool NamesAuthors => bridge.TeamMode == TeamStates.On;

    public Task<FolderGrantsResponse> GrantsAsync(FolderGrantsRequest request) =>
        Send(MessageTypes.FolderGrantsRequest, request, m => new FolderGrantsResponse { Message = m },
            LostAnswer.OfFolderGrants(request.Action) is { } lost ? () => new FolderGrantsResponse { Message = lost } : null);

    public async Task<LibraryActionResponse> ImportAsync(string? folderId, IReadOnlyList<ImportFileDto> files)
    {
        var (batches, skipped) = Batch(files ?? Array.Empty<ImportFileDto>(), MaxImportBatchBytes);
        var total = new LibraryActionResponse { Ok = true, Status = LibraryStatuses.Ok };
        var allSkipped = new List<string>(skipped);
        foreach (var batch in batches)
        {
            var reply = await Send(MessageTypes.LibraryActionRequest, new LibraryActionRequest { Action = LibraryActions.Import, FolderId = folderId, Files = batch.ToArray() },
                m => new LibraryActionResponse { Ok = false, Status = LibraryStatuses.Refused, Message = m },
                () => new LibraryActionResponse { Ok = false, Status = NoAnswer }).ConfigureAwait(false);
            if (!reply.Ok)
            {
                // A refused batch stops the import: the files already imported stay, and the reply says why the rest did not.
                total.Ok = false;
                total.Status = reply.Status;
                total.Message = reply.Message;
                break;
            }
            total.Imported += reply.Imported;
            allSkipped.AddRange(reply.Skipped ?? Array.Empty<string>());
        }
        total.Skipped = allSkipped.ToArray();
        return total;
    }

    /// <summary>
    /// The import requests, in file order, each at most <paramref name="maxBytes"/> of names and text in UTF-8, and the files
    /// too large to import at all ("big.sql (over 10 MB)", as the engine words it).
    /// </summary>
    internal static (List<List<ImportFileDto>> Batches, List<string> Skipped) Batch(IReadOnlyList<ImportFileDto> files, long maxBytes)
    {
        var batches = new List<List<ImportFileDto>>();
        var skipped = new List<string>();
        var current = new List<ImportFileDto>();
        long size = 0;
        foreach (var file in files)
        {
            var content = file.Content ?? string.Empty;
            long bytes = Encoding.UTF8.GetByteCount(content);
            if (content.Length > MaxTextLength || bytes > MaxTextLength)
            {
                skipped.Add($"{(string.IsNullOrWhiteSpace(file.Name) ? "query.sql" : file.Name)} (over 10 MB)");
                continue;
            }
            bytes += Encoding.UTF8.GetByteCount(file.Name ?? string.Empty);
            if (current.Count > 0 && size + bytes > maxBytes)
            {
                batches.Add(current);
                current = new List<ImportFileDto>();
                size = 0;
            }
            current.Add(file);
            size += bytes;
        }
        if (current.Count > 0) batches.Add(current);
        return (batches, skipped);
    }

    /// <summary>
    /// A status of this class, never of the engine (UI test 2026-12-29, LQ-22, LN-1): the change was sent and the link went before the answer, so
    /// it may have been made or not. "Nothing was imported." and "Not saved." made people do it twice.
    /// </summary>
    internal const string NoAnswer = "noAnswer";

    /// <summary>The most skipped files a message names.</summary>
    private const int NamedSkipped = 10;

    /// <summary>"Imported 12 to My queries. Skipped 1: big.sql (over 10 MB)." (web-ui.md §5; the folder since UI test 2026-12-29, LQ-22).</summary>
    internal static string ImportSummary(LibraryActionResponse reply, string folder)
    {
        var text = reply.Imported > 0 ? $"Imported {reply.Imported} to {folder}." : "Nothing was imported.";
        if (reply.Status == NoAnswer)
            text = reply.Imported > 0
                ? $"{text} The connection was lost before the AKML server answered for the rest. Look in {folder} before you import it again: some of it may be there already."
                : $"The connection was lost before the AKML server answered. Look in {folder} before you import the files again: they may be there already.";
        else if (!reply.Ok) text += (reply.Imported > 0 ? " The rest was not imported. " : " ") + reply.Message;
        if (reply.Skipped is { Length: > 0 } skipped)
        {
            var more = skipped.Length - NamedSkipped;
            text += $" Skipped {skipped.Length}: {string.Join(", ", skipped.Take(NamedSkipped))}{(more > 0 ? $" and {more} more" : string.Empty)}.";
        }
        return text.TrimEnd();
    }

    /// <param name="unanswered">The reply when the request may have reached the engine and no answer came; without it that is a refusal too.</param>
    private async Task<TResponse> Send<TRequest, TResponse>(int type, TRequest request, Func<string, TResponse> refused, Func<TResponse>? unanswered = null)
        where TRequest : class
        where TResponse : class
    {
        var open = bridge.State == BridgeState.Open;
        try
        {
            return await bridge.SendAsync<TRequest, TResponse>(type, request, CancellationToken.None).ConfigureAwait(false)
                   ?? unanswered?.Invoke() ?? refused("The engine did not answer.");
        }
        catch (EngineRefusedException ex)
        {
            return refused(ex.Message);
        }
        catch (Exception ex) when (ex is InvalidOperationException or OperationCanceledException)
        {
            return open && unanswered != null && !LostAnswer.NeverSent(ex) ? unanswered() : refused("Can't reach the AKML server.");
        }
    }
}
