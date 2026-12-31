using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using AkmlSql.Core.Ipc.Messages;

namespace AkmlSql.Web.Services;

/// <summary>
/// Spec 048 (T082, web-ui.md §6): the two questions saving to the library asks — where and under what name
/// (<c>library-save-dialog</c>), and what to do when the query was saved meanwhile (<c>library-conflict-dialog</c>). One
/// question at a time, shown by <c>Shared/Library/LibraryDialogHost.razor</c> in <c>MainLayout</c>; the host-facing members
/// exist only for it.
/// </summary>
public interface ILibraryDialogs
{
    /// <summary>The answer, or null when the user cancelled.</summary>
    Task<LibrarySaveAnswer?> AskSaveAsync(LibrarySaveQuestion question);

    /// <summary>FR-038: Cancel is the default (Escape, and the focus on open).</summary>
    Task<LibraryConflictChoice> AskConflictAsync(LibraryConflictQuestion question);

    /// <summary>Host-facing: the question to show now, or null.</summary>
    object? Current { get; }

    /// <summary>Host-facing: raised when <see cref="Current"/> changes.</summary>
    event Action? Changed;

    /// <summary>Host-facing: answer the current question and show the next.</summary>
    void Complete(object question, object? answer);
}

/// <summary>A folder the query can be saved in: its path for the picker ("My queries / Sales").</summary>
public sealed record LibraryFolderChoice(string Id, string Path);

/// <summary>What the save dialog starts with (web-ui.md §6: the name is the tab's document name; link on when connected).</summary>
public sealed record LibrarySaveQuestion(
    string Title,
    string Name,
    IReadOnlyList<LibraryFolderChoice> Folders,
    string? FolderId,
    string? Description,
    bool CanLink,
    bool Link,
    string? LinkDescription,
    string? LinkUnavailableReason)
{
    /// <summary>The queries already saved, to say when the chosen folder has one of the name typed.</summary>
    public IReadOnlyList<QueryHeaderDto> Existing { get; init; } = Array.Empty<QueryHeaderDto>();

    /// <summary>
    /// Set when the question is asked before the library has said the rest (the folders, the description, the connection, the saved
    /// names): the dialog has the keyboard at once, and calls this for the whole question; again when the first try failed. While the
    /// folders were read first, the name typed after the shortcut went into the SQL text (UI test 2026-12-29, LQ-9).
    /// </summary>
    public Func<Task<LibrarySaveQuestion>>? Read { get; init; }

    /// <summary>Why <see cref="Read"/> could not say the rest; null when it did.</summary>
    public string? ReadError { get; init; }

    /// <summary>Why the answer before this one could not be saved: the question comes back with what was typed.</summary>
    public string? Problem { get; init; }

    /// <summary>UI test 2026-12-29 (LN-1): the answer before this one was saved after all, only nobody heard it. <see cref="Problem"/> says so,
    /// and is no error.</summary>
    public bool Saved { get; init; }
}

public sealed record LibrarySaveAnswer(string Name, string FolderId, string? Description, bool Link);

/// <param name="Newest">The query as it is now: who saved it, when, and the text to compare with; null when it could not be read.</param>
/// <param name="Mine">The tab's text.</param>
public sealed record LibraryConflictQuestion(string Name, int OpenedVersion, int CurrentVersion, QueryDto? Newest = null, string? Mine = null);

public enum LibraryConflictChoice
{
    Cancel,
    SaveAsNewest,
    SaveAsCopy,
}

internal sealed class LibraryDialogs : ILibraryDialogs
{
    private readonly Queue<(object Question, TaskCompletionSource<object?> Answer)> _queue = new();

    public object? Current => _queue.Count > 0 ? _queue.Peek().Question : null;

    public event Action? Changed;

    public async Task<LibrarySaveAnswer?> AskSaveAsync(LibrarySaveQuestion question) =>
        await Enqueue(question ?? throw new ArgumentNullException(nameof(question))).ConfigureAwait(false) as LibrarySaveAnswer;

    public async Task<LibraryConflictChoice> AskConflictAsync(LibraryConflictQuestion question) =>
        await Enqueue(question ?? throw new ArgumentNullException(nameof(question))).ConfigureAwait(false) is LibraryConflictChoice choice
            ? choice
            : LibraryConflictChoice.Cancel;

    public void Complete(object question, object? answer)
    {
        if (_queue.Count == 0 || !ReferenceEquals(_queue.Peek().Question, question)) return;
        var (_, completion) = _queue.Dequeue();
        completion.TrySetResult(answer);
        Changed?.Invoke();
    }

    private Task<object?> Enqueue(object question)
    {
        var completion = new TaskCompletionSource<object?>(TaskCreationOptions.RunContinuationsAsynchronously);
        _queue.Enqueue((question, completion));
        if (_queue.Count == 1) Changed?.Invoke();
        return completion.Task;
    }
}
