using AkmlSql.Web.Services;

namespace AkmlSql.Web.Tests;

/// <summary>Spec 041 — records notifications for component tests; nothing is shown or timed.</summary>
internal sealed class FakeNotificationService : INotificationService
{
    public List<(string Text, NotificationKind Kind)> Sent { get; } = new();

    /// <summary>The messages of <see cref="Sent"/> that stay until they are dismissed by request (UI test 2026-12-29).</summary>
    public List<(string Text, NotificationKind Kind)> Staying { get; } = new();

    public void Notify(string text, NotificationKind kind = NotificationKind.Info, TimeSpan? duration = null)
    {
        if (!string.IsNullOrWhiteSpace(text)) Sent.Add((text, kind));
    }

    public void NotifyUntilDismissed(string text, NotificationKind kind = NotificationKind.Info)
    {
        if (string.IsNullOrWhiteSpace(text)) return;
        Sent.Add((text, kind));
        Staying.Add((text, kind));
        _visible.Add(new Notification(Staying.Count, text, kind, stays: true));
    }

    private readonly List<Notification> _visible = new();

    /// <summary>The staying messages that were not dismissed yet.</summary>
    public IReadOnlyList<Notification> Visible => _visible.ToArray();

    public void Dismiss(int id) => _visible.RemoveAll(n => n.Id == id);

    public void Dismiss(string text) => Staying.RemoveAll(n => n.Text == text);

#pragma warning disable CS0067 // never raised: nothing is shown in component tests
    public event Action? Changed;
#pragma warning restore CS0067
}
