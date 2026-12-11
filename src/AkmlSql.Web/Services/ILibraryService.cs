using System;
using System.Collections.Generic;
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

    public Task<LibraryResponse> ReadAsync(LibraryRequest request) =>
        Send(MessageTypes.LibraryRequest, request, m => new LibraryResponse { Ok = false, Message = m });

    public Task<LibraryActionResponse> ActAsync(LibraryActionRequest request) =>
        Send(MessageTypes.LibraryActionRequest, request, m => new LibraryActionResponse { Ok = false, Status = LibraryStatuses.Refused, Message = m });

    public Task<FolderGrantsResponse> GrantsAsync(FolderGrantsRequest request) =>
        Send(MessageTypes.FolderGrantsRequest, request, m => new FolderGrantsResponse { Message = m });

    public async Task<LibraryActionResponse> ImportAsync(string? folderId, IReadOnlyList<ImportFileDto> files)
    {
        var (batches, skipped) = Batch(files ?? Array.Empty<ImportFileDto>(), MaxImportBatchBytes);
        var total = new LibraryActionResponse { Ok = true, Status = LibraryStatuses.Ok };
        var allSkipped = new List<string>(skipped);
        foreach (var batch in batches)
        {
            var reply = await ActAsync(new LibraryActionRequest { Action = LibraryActions.Import, FolderId = folderId, Files = batch.ToArray() }).ConfigureAwait(false);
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

    /// <summary>"Imported 12. Skipped 1: big.sql (over 10 MB)." (web-ui.md §5).</summary>
    internal static string ImportSummary(LibraryActionResponse reply)
    {
        var text = $"Imported {reply.Imported}.";
        if (reply.Skipped is { Length: > 0 } skipped) text += $" Skipped {skipped.Length}: {string.Join(", ", skipped)}.";
        if (!reply.Ok && !string.IsNullOrEmpty(reply.Message)) text += " " + reply.Message;
        return text;
    }

    private async Task<TResponse> Send<TRequest, TResponse>(int type, TRequest request, Func<string, TResponse> refused)
        where TRequest : class
        where TResponse : class
    {
        try
        {
            return await bridge.SendAsync<TRequest, TResponse>(type, request, CancellationToken.None).ConfigureAwait(false)
                   ?? refused("The engine did not answer.");
        }
        catch (EngineRefusedException ex)
        {
            return refused(ex.Message);
        }
        catch (Exception ex) when (ex is InvalidOperationException or OperationCanceledException)
        {
            return refused("Can't reach the AKML server.");
        }
    }
}
