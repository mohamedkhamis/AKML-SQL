using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace AkmlSql.Web.Services;

/// <summary>
/// Spec 041 (research R60, FR-086) — the one notification area for transient status messages
/// ("Imported 12 settings", "Copied 4 rows", "No problems found"). Rendered by
/// <c>Shared/NotificationHost.razor</c> in <c>MainLayout</c>. Execution outcomes go to the status bar
/// and form validation stays inline; this is for everything in between.
/// </summary>
public interface INotificationService
{
    /// <summary>Show a message. Information, success and warnings leave on their own after
    /// <paramref name="duration"/> (4 s by default); errors stay until dismissed. Empty text is ignored.</summary>
    void Notify(string text, NotificationKind kind = NotificationKind.Info, TimeSpan? duration = null);

    /// <summary>Show a message that stays until the user dismisses it, whatever its kind: for something they did not start and
    /// must not miss, such as access that was taken away (UI test 2026-12-29).</summary>
    void NotifyUntilDismissed(string text, NotificationKind kind = NotificationKind.Info) => Notify(text, kind, Timeout.InfiniteTimeSpan);

    /// <summary>The messages on screen, oldest first (at most <see cref="NotificationService.MaxVisible"/>).</summary>
    IReadOnlyList<Notification> Visible { get; }

    /// <summary>Remove one message.</summary>
    void Dismiss(int id);

    /// <summary>Remove a message that stays, because what it says is over (UI test 2026-12-29, CN-5).</summary>
    void Dismiss(string text)
    {
        foreach (var note in Visible)
        {
            if (note.Text == text) Dismiss(note.Id);
        }
    }

    /// <summary>Raised when <see cref="Visible"/> changes.</summary>
    event Action? Changed;
}

public enum NotificationKind
{
    Info,
    Success,
    Warning,
    Error,
}

/// <summary>One message in the notification area.</summary>
public sealed class Notification
{
    internal Notification(int id, string text, NotificationKind kind, bool stays)
    {
        Id = id;
        Text = text;
        Kind = kind;
        Stays = stays;
    }

    public int Id { get; }
    public string Text { get; }
    public NotificationKind Kind { get; }

    /// <summary>It was asked to stay: other messages make room for it.</summary>
    internal bool Stays { get; }
}

/// <summary>The app's <see cref="INotificationService"/>.</summary>
public sealed class NotificationService : INotificationService
{
    /// <summary>More than this and the oldest message goes first; one that was asked to stay goes last.</summary>
    public const int MaxVisible = 3;

    private static readonly TimeSpan DefaultDuration = TimeSpan.FromSeconds(4);

    private readonly List<Notification> _visible = new();
    private int _nextId;

    public event Action? Changed;

    public IReadOnlyList<Notification> Visible => _visible.ToArray();

    public void Notify(string text, NotificationKind kind = NotificationKind.Info, TimeSpan? duration = null)
    {
        if (string.IsNullOrWhiteSpace(text)) return;
        var stays = duration == Timeout.InfiniteTimeSpan;
        var note = new Notification(++_nextId, text.Trim(), kind, stays);
        if (stays) _visible.RemoveAll(n => n.Stays && n.Kind == kind && n.Text == note.Text);
        _visible.Add(note);
        while (_visible.Count > MaxVisible) _visible.RemoveAt(OldestToDrop());
        Changed?.Invoke();

        if (kind != NotificationKind.Error && !stays)
        {
            _ = DismissLaterAsync(note.Id, duration ?? DefaultDuration);
        }
    }

    /// <summary>The oldest, as always, unless a message that was asked to stay is there: then the oldest that leaves by itself,
    /// then the oldest that was not asked to stay. Never the newest, which nobody has seen yet.</summary>
    private int OldestToDrop()
    {
        var last = _visible.Count - 1;
        if (!_visible.Exists(n => n.Stays)) return 0;
        var at = _visible.FindIndex(0, last, n => !n.Stays && n.Kind != NotificationKind.Error);
        if (at < 0) at = _visible.FindIndex(0, last, n => !n.Stays);
        return Math.Max(at, 0);
    }

    public void NotifyUntilDismissed(string text, NotificationKind kind = NotificationKind.Info) => Notify(text, kind, Timeout.InfiniteTimeSpan);

    public void Dismiss(int id)
    {
        int removed = _visible.RemoveAll(n => n.Id == id);
        if (removed > 0) Changed?.Invoke();
    }

    private async Task DismissLaterAsync(int id, TimeSpan after)
    {
        try { await Task.Delay(after).ConfigureAwait(false); }
        catch (TaskCanceledException) { return; }
        Dismiss(id);
    }
}
