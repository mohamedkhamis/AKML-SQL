using System;
using System.Collections.Generic;
using System.Threading.Tasks;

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
    string? LinkUnavailableReason);

public sealed record LibrarySaveAnswer(string Name, string FolderId, string? Description, bool Link);

public sealed record LibraryConflictQuestion(string Name, int OpenedVersion, int CurrentVersion);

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
