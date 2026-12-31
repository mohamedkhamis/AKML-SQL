using AkmlSql.Web.Services;
using Xunit;

namespace AkmlSql.Web.Tests.Shell;

/// <summary>
/// UI test 2026-12-29: a message that stays until the user dismisses it, for something they did not start and must
/// not miss. The messages of <see cref="INotificationService.Notify"/> keep leaving after their time.
/// </summary>
public sealed class StayingNotificationTests
{
    private readonly NotificationService _notes = new();

    private string[] Texts => _notes.Visible.Select(n => n.Text).ToArray();

    [Theory]
    [InlineData(NotificationKind.Info)]
    [InlineData(NotificationKind.Success)]
    [InlineData(NotificationKind.Warning)]
    [InlineData(NotificationKind.Error)]
    public async Task It_stays_while_an_ordinary_message_leaves(NotificationKind kind)
    {
        _notes.NotifyUntilDismissed("Your access changed.", kind);
        _notes.Notify("Copied 4 rows.", NotificationKind.Info, TimeSpan.FromMilliseconds(20));

        for (var i = 0; i < 100 && _notes.Visible.Count > 1; i++) await Task.Delay(20);

        var left = Assert.Single(_notes.Visible);
        Assert.Equal("Your access changed.", left.Text);
        Assert.Equal(kind, left.Kind);
        _notes.Dismiss(left.Id);
        Assert.Empty(_notes.Visible);
    }

    [Fact]
    public void A_burst_of_ordinary_messages_does_not_push_it_out()
    {
        _notes.NotifyUntilDismissed("Your access changed.");
        for (var i = 1; i <= 5; i++) _notes.Notify($"note {i}");

        Assert.Equal(new[] { "Your access changed.", "note 4", "note 5" }, Texts);
    }

    [Fact]
    public void A_message_that_leaves_by_itself_makes_room_first()
    {
        _notes.Notify("note 1");
        _notes.Notify("Copy failed.", NotificationKind.Error);
        _notes.Notify("note 2");
        _notes.NotifyUntilDismissed("Your access changed.");

        Assert.Equal(new[] { "Copy failed.", "note 2", "Your access changed." }, Texts);
    }

    [Fact]
    public void The_new_message_always_shows_and_the_oldest_staying_one_goes()
    {
        for (var i = 1; i <= 3; i++) _notes.NotifyUntilDismissed($"stays {i}");
        _notes.Notify("Copied 4 rows.");

        Assert.Equal(new[] { "stays 2", "stays 3", "Copied 4 rows." }, Texts);
    }

    [Fact]
    public void The_same_text_again_replaces_the_first_one()
    {
        _notes.NotifyUntilDismissed("Your access changed.", NotificationKind.Warning);
        var first = _notes.Visible[0].Id;
        _notes.NotifyUntilDismissed(" Your access changed. ", NotificationKind.Warning);

        Assert.NotEqual(first, Assert.Single(_notes.Visible).Id);   // a new element, so it is announced again
    }

    [Fact]
    public void Empty_text_is_ignored()
    {
        _notes.NotifyUntilDismissed("  ");
        Assert.Empty(_notes.Visible);
    }

    [Fact]
    public void A_service_that_does_not_know_it_is_asked_for_a_message_without_an_end()
    {
        var plain = new Plain();
        ((INotificationService)plain).NotifyUntilDismissed("Your access changed.", NotificationKind.Warning);
        Assert.Equal(("Your access changed.", NotificationKind.Warning, Timeout.InfiniteTimeSpan), Assert.Single(plain.Asked));
    }

    private sealed class Plain : INotificationService
    {
        public List<(string, NotificationKind, TimeSpan?)> Asked { get; } = new();
        public void Notify(string text, NotificationKind kind = NotificationKind.Info, TimeSpan? duration = null) => Asked.Add((text, kind, duration));
        public IReadOnlyList<Notification> Visible => Array.Empty<Notification>();
        public void Dismiss(int id) { }
#pragma warning disable CS0067
        public event Action? Changed;
#pragma warning restore CS0067
    }
}
