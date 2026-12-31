using System.Reflection;
using AkmlSql.Web.Services;
using AkmlSql.Web.Tests.Bridge;
using Xunit;

namespace AkmlSql.Web.Tests.Editor;

/// <summary>
/// UI test 2026-12-29, CN-6: a run whose tab cannot connect says so until it is dismissed. The server words the same failure
/// differently from one try to the next, and two messages for one tab stood beside each other.
/// </summary>
public sealed class EditorConnectFailureTests
{
    [Fact]
    public async Task A_new_try_takes_the_place_of_the_tabs_last_message()
    {
        var notes = new NotificationService();
        var sql = new FakeSaveConnectionService();
        var editor = NewPage(sql, notes);
        var one = await TabAsync("SQLQuery1");
        var two = await TabAsync("SQLQuery2");

        Assert.False(await RunAsync(one, "The network path was not found.\r\n"));
        Assert.False(await RunAsync(two, "The network path was not found."));
        Assert.False(await RunAsync(one, "The server was not found."));

        Assert.Equal(new[]
        {
            "SQLQuery2 could not connect to sql01: The network path was not found.",
            "SQLQuery1 could not connect to sql01: The server was not found.",
        }, notes.Visible.Select(n => n.Text));

        one.Session.IsConnected = true;
        Assert.True(await RunAsync(one, "not asked"));
        Assert.StartsWith("SQLQuery2", Assert.Single(notes.Visible).Text);

        Task<bool> RunAsync(QueryTab tab, string error) => EditorConnectFailureTests.RunAsync(editor, sql, tab, error);
    }

    /// <summary>The page is made anew by a visit to another page; the message and the tab are not.</summary>
    [Fact]
    public async Task The_message_goes_when_the_tab_connects_by_any_way_and_after_a_visit_to_another_page()
    {
        var notes = new NotificationService();
        var sql = new FakeSaveConnectionService();
        var tab = await TabAsync("SQLQuery1");

        Assert.False(await RunAsync(NewPage(sql, notes), sql, tab, "The network path was not found."));
        Assert.False(await RunAsync(NewPage(sql, notes), sql, tab, "The server was not found."));
        Assert.Equal("SQLQuery1 could not connect to sql01: The server was not found.", Assert.Single(notes.Visible).Text);

        tab.Session.RaiseChanged();
        Assert.Single(notes.Visible);   // still not connected
        tab.Session.IsConnected = true;
        tab.Session.RaiseChanged();
        Assert.Empty(notes.Visible);
    }

    private static AkmlSql.Web.Pages.Editor NewPage(FakeSaveConnectionService sql, NotificationService notes)
    {
        var bridge = new FakeEngineBridge();
        bridge.SetState(BridgeState.Open);
        var editor = new AkmlSql.Web.Pages.Editor();
        foreach (var (name, value) in new (string, object)[] { ("SqlConn", sql), ("Bridge", bridge), ("Notifications", notes) })
            typeof(AkmlSql.Web.Pages.Editor).GetProperty(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)!.SetValue(editor, value);
        return editor;
    }

    private static Task<bool> RunAsync(AkmlSql.Web.Pages.Editor editor, FakeSaveConnectionService sql, QueryTab tab, string error)
    {
        sql.ConnectGate = new TaskCompletionSource<ConnectResult>();
        sql.ConnectGate.SetResult(ConnectResult.Failed(error));
        return (Task<bool>)typeof(AkmlSql.Web.Pages.Editor)
            .GetMethod("EnsureConnectedAsync", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(editor, new object[] { tab })!;
    }

    private static async Task<QueryTab> TabAsync(string name)
    {
        var document = new EditorDocumentFlow(new EditorSessionStore(new InMemoryIndexedDbAdapter()), new FakeDialogService(), new FakeNotificationService(), new NoDownloads());
        await document.LoadAsync(new EditorSessionRecord { DocumentName = name });
        return new QueryTab(name, document, new SqlSessionState(name)
        {
            NeedsReattach = true, Binding = new ConnectionBinding { Server = "sql01", Database = "Sales", WindowsAuth = true },
        });
    }

    private sealed class NoDownloads : IFileDownloader
    {
        public Task DownloadTextAsync(string fileName, string mimeType, string text, bool withBom) => Task.CompletedTask;
    }
}
