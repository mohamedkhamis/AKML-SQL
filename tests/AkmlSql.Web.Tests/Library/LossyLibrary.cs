using AkmlSql.Core.Ipc.Messages;
using AkmlSql.Web.Services;

namespace AkmlSql.Web.Tests.Library;

/// <summary>UI test 2026-12-29, LN-1: a library that makes the change while its answer is lost with the connection, as <see cref="LibraryService"/>
/// reports it; or, with <see cref="Reaches"/> false, the connection went before the request was there.</summary>
internal sealed class LossyLibrary(FakeLibrary inner) : ILibraryService
{
    /// <summary>So many answers to a change are lost.</summary>
    public int Lose { get; set; }

    public bool Reaches { get; set; } = true;

    /// <summary>What goes with the answer: the connection.</summary>
    public Action? Lost { get; set; }

    /// <summary>The library cannot be read: the connection is not back.</summary>
    public bool Down { get; set; }

    /// <summary>A change waits for it (a slow server).</summary>
    public TaskCompletionSource? Slow { get; set; }

    public bool IsAvailable => inner.IsAvailable;

    public Task<LibraryResponse> ReadAsync(LibraryRequest request) =>
        Down ? Task.FromResult(new LibraryResponse { Message = "Can't reach the AKML server." }) : inner.ReadAsync(request);

    public Task<LibraryActionResponse> ImportAsync(string? folderId, IReadOnlyList<ImportFileDto> files) => inner.ImportAsync(folderId, files);

    public async Task<LibraryActionResponse> ActAsync(LibraryActionRequest request)
    {
        if (Slow != null) await Slow.Task;
        if (Lose <= 0) return await inner.ActAsync(request);
        Lose--;
        if (Reaches) await inner.ActAsync(request);
        Lost?.Invoke();
        return new LibraryActionResponse { Status = LibraryService.NoAnswer, Message = LostAnswer.OfLibrary(request.Action) };
    }
}
