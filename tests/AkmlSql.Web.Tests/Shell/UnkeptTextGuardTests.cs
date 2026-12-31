using AkmlSql.Web.Services;
using AkmlSql.Web.Shared;
using AkmlSql.Web.Tests.Bridge;
using Bunit;
using Microsoft.AspNetCore.Components.Routing;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace AkmlSql.Web.Tests.Shell;

/// <summary>UI test 2026-12-29, CN-11: a browser that cannot keep the query tabs says so, and asks before the page goes.</summary>
public sealed class UnkeptTextGuardTests : BunitContext
{
    private sealed class FailingStore : IEditorSessionStore
    {
        public EditorStoreFailure Failure { get; private set; }
        public event Action? FailureChanged;

        public void Set(EditorStoreFailure failure)
        {
            Failure = failure;
            FailureChanged?.Invoke();
        }

        public Task SaveAsync(EditorSessionRecord record) => Task.CompletedTask;
        public Task FlushAsync() => Task.CompletedTask;
        public Task<EditorSessionRecord?> RestoreAsync() => Task.FromResult<EditorSessionRecord?>(null);
        public Task ClearAsync() => Task.CompletedTask;
    }

    [Fact]
    public void A_full_storage_is_one_message_that_stays_and_a_question_before_leaving_until_it_works_again()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        var store = new FailingStore();
        var notes = new NotificationService();
        Services.AddSingleton<IEditorSessionStore>(store);
        Services.AddSingleton<INotificationService>(notes);
        var guard = Render<UnkeptTextGuard>();
        Assert.Empty(guard.FindComponents<NavigationLock>());
        Assert.Empty(notes.Visible);

        store.Set(EditorStoreFailure.StorageFull);

        guard.WaitForAssertion(() => Assert.True(Assert.Single(guard.FindComponents<NavigationLock>()).Instance.ConfirmExternalNavigation));
        var note = Assert.Single(notes.Visible);
        Assert.Equal((UnkeptTextGuard.FullText, NotificationKind.Error), (note.Text, note.Kind));

        store.Set(EditorStoreFailure.None);

        guard.WaitForAssertion(() => Assert.Empty(guard.FindComponents<NavigationLock>()));
        Assert.Equal(UnkeptTextGuard.KeptAgainText, Assert.Single(notes.Visible).Text);
    }

    // SI-1: the page is loaded again once the session is over, and a question nobody can answer by then must not stop that.
    [Fact]
    public void Nothing_holds_the_page_once_the_session_is_over()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        var store = new FailingStore();
        var edits = new UnappliedEdits();
        Services.AddSingleton<IEditorSessionStore>(store);
        Services.AddSingleton<INotificationService>(new NotificationService());
        Services.AddSingleton<IUnappliedEdits>(edits);
        var guard = Render<UnkeptTextGuard>();
        store.Set(EditorStoreFailure.StorageFull);
        guard.WaitForAssertion(() => Assert.Single(guard.FindComponents<NavigationLock>()));

        edits.Leave();

        guard.WaitForAssertion(() => Assert.Empty(guard.FindComponents<NavigationLock>()));
    }

    /// <summary>"Stay" on the sign-in page kept the person there: the sign-in ends in a reload.</summary>
    [Theory]
    [InlineData(true)]    // signed out here
    [InlineData(false)]   // the session ended
    public void Nobody_is_held_back_on_the_way_to_or_on_the_sign_in_page(bool signedOutHere)
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        var store = new FailingStore();
        var notes = new NotificationService();
        var team = new AkmlSql.Web.Tests.Team.FakeTeamAccount().As("alice");
        var bridge = new FakeEngineBridge();
        Services.AddSingleton<IEditorSessionStore>(store);
        Services.AddSingleton<INotificationService>(notes);
        Services.AddSingleton<ITeamAccount>(team);
        Services.AddSingleton<IEngineBridge>(bridge);
        var guard = Render<UnkeptTextGuard>();
        store.Set(EditorStoreFailure.StorageFull);
        guard.WaitForAssertion(() => Assert.Single(guard.FindComponents<NavigationLock>()));

        if (signedOutHere) { team.IsLeaving = true; team.RaiseChanged(); }
        else bridge.SetState(BridgeState.SignInRequired);

        guard.WaitForAssertion(() => Assert.Empty(guard.FindComponents<NavigationLock>()));
        Assert.Empty(notes.Visible);   // the queries cannot be saved from there, and nothing is kept again
    }
}
