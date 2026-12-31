using System;
using System.Collections.Generic;
using System.Linq;

namespace AkmlSql.Web.Services;

/// <summary>
/// UI test 2026-12-29, SI-1: the work on the page that is not applied or saved yet, for the commands outside it that end the page.
/// Signing out asks about it before it sends anything (<see cref="LeaveQuestion"/>); the question used to come from the reload that
/// follows, when the session was already over and "Keep editing" had nothing left to keep.
/// </summary>
public interface IUnappliedEdits
{
    /// <summary>The changes in the results grids of every query tab; 0 while the editor is not on the page.</summary>
    int Count { get; }

    /// <summary>GR-6: some of them were sent and no answer came, so they may be saved already.</summary>
    bool MayBeSaved { get; }

    /// <summary>XC-5: the query tabs they are in, when that is not the one on screen; otherwise empty.</summary>
    IReadOnlyList<string> Tabs { get; }

    /// <summary>AD-35: what else on the page is not saved, as the question names it ("the security policy").</summary>
    IReadOnlyList<string> Unsaved { get; }

    /// <summary>CC-7: what else is gone with the page and was never something to save, in the owner's words: a sentence, and an entry of a list.</summary>
    IReadOnlyList<(string Sentence, string Entry)> Lost { get; }

    /// <summary>The page is going away for good (the session is over): nothing asks about the changes any more.</summary>
    bool IsLeaving { get; }

    event Action? Changed;

    /// <summary>The editor gives its count while it is on the page.</summary>
    void Track(Func<int> count, Func<bool>? mayBeSaved = null, Func<IReadOnlyList<string>>? tabs = null);

    /// <summary>Only the count that is tracked now is dropped: a new editor page may have come before the old one went.</summary>
    void Untrack(Func<int> count);

    /// <summary><paramref name="owner"/> has unsaved changes to <paramref name="what"/>, until it says <see cref="Release"/>.</summary>
    void Hold(object owner, string what);

    /// <summary><paramref name="owner"/> shows something that is gone with the page (<see cref="Lost"/>), until it says <see cref="Release"/>.</summary>
    void Hold(object owner, string sentence, string entry);

    void Release(object owner);

    void Leave();
}

internal sealed class UnappliedEdits : IUnappliedEdits
{
    private readonly List<(object Owner, string What)> _held = new();
    private readonly List<(object Owner, string Sentence, string Entry)> _lost = new();
    private Func<int>? _count;
    private Func<bool>? _mayBeSaved;
    private Func<IReadOnlyList<string>>? _tabs;

    public int Count => _count?.Invoke() ?? 0;

    public bool MayBeSaved => _mayBeSaved?.Invoke() == true;

    public IReadOnlyList<string> Tabs => _tabs?.Invoke() ?? Array.Empty<string>();

    public IReadOnlyList<string> Unsaved => _held.Select(h => h.What).ToList();

    public IReadOnlyList<(string Sentence, string Entry)> Lost => _lost.Select(l => (l.Sentence, l.Entry)).ToList();

    public bool IsLeaving { get; private set; }

    public event Action? Changed;

    public void Track(Func<int> count, Func<bool>? mayBeSaved = null, Func<IReadOnlyList<string>>? tabs = null)
    {
        _count = count;
        _mayBeSaved = mayBeSaved;
        _tabs = tabs;
    }

    public void Untrack(Func<int> count)
    {
        if (!ReferenceEquals(_count, count)) return;
        _count = null;
        _mayBeSaved = null;
        _tabs = null;
    }

    public void Hold(object owner, string what)
    {
        Release(owner);
        _held.Add((owner, what));
    }

    public void Hold(object owner, string sentence, string entry)
    {
        Release(owner);
        _lost.Add((owner, sentence, entry));
    }

    public void Release(object owner)
    {
        _held.RemoveAll(h => ReferenceEquals(h.Owner, owner));
        _lost.RemoveAll(l => ReferenceEquals(l.Owner, owner));
    }

    public void Leave()
    {
        IsLeaving = true;
        Changed?.Invoke();
    }
}
