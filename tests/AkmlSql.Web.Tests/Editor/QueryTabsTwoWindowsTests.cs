using AkmlSql.Core;
using AkmlSql.Core.Ipc.Messages;
using AkmlSql.Web.Services;
using Xunit;

namespace AkmlSql.Web.Tests.Editor;

/// <summary>
/// UI test 2026-12-29, CX-3 — two windows of one browser show the same query tab, and both are typed in. The one that saved last
/// replaced the other one's text, which was gone at that window's next reload, and nothing said so. Now the second text goes on as
/// a tab of its own, once, and both are there after a reload.
/// </summary>
public sealed class QueryTabsTwoWindowsTests
{
    private readonly InMemoryIndexedDbAdapter _db = new();

    private sealed class NoDownloads : IFileDownloader
    {
        public Task DownloadTextAsync(string fileName, string mimeType, string text, bool withBom) => Task.CompletedTask;
    }

    /// <summary>Save as: the name typed there, and no file.</summary>
    private sealed class SaveAsName(FakeDialogService dialogs)
    {
        public string Name { set => dialogs.PromptAnswer = _ => value; }
    }

    private sealed class FakeBridge : IEngineBridge
    {
        public BridgeState State => BridgeState.Disconnected;
        public string[] EngineCapabilities => Array.Empty<string>();
        public string? EngineVersion => null;
        public event Action<BridgeState>? StateChanged { add { } remove { } }
        public event Action<DateTimeOffset?>? RetryScheduled { add { } remove { } }
        public event Action<TlsFingerprintMismatch>? FingerprintMismatchDetected { add { } remove { } }
        public Task<HandshakeResponse> ConnectAsync(EngineConnection c, string? b, string? p, CancellationToken ct) => throw new NotSupportedException();
        public Task<TResponse> SendAsync<TRequest, TResponse>(int type, TRequest request, CancellationToken ct) where TRequest : class where TResponse : class => throw new NotSupportedException();
        public Task SendNotificationAsync<TPayload>(int type, TPayload payload, CancellationToken ct) where TPayload : class => Task.CompletedTask;
        public Task DisconnectAsync() => Task.CompletedTask;
        public ValueTask DisposeAsync() => default;
    }

    /// <summary>A full disk: nothing new is stored, and what is there can be read.</summary>
    private sealed class FullAdapter(InMemoryIndexedDbAdapter inner) : IIndexedDbAdapter
    {
        public bool Full { get; set; }
        private Task Refuse() => Task.FromException(new Microsoft.JSInterop.JSException("QuotaExceededError: full"));
        public Task<string?> GetAsync(string store, string key) => inner.GetAsync(store, key);
        public Task SetAsync(string store, string key, string valueJson) => Full ? Refuse() : inner.SetAsync(store, key, valueJson);
        public Task DeleteAsync(string store, string key) => inner.DeleteAsync(store, key);
        public Task<IReadOnlyList<KeyValuePair<string, string>>> ListAsync(string store) => inner.ListAsync(store);
        public Task ClearAsync(string store) => inner.ClearAsync(store);
    }

    /// <summary>What another window does right after this one read the tab set: once.</summary>
    private sealed class AfterTheSetIsRead(InMemoryIndexedDbAdapter inner) : IIndexedDbAdapter
    {
        public Func<Task>? Meanwhile { get; set; }
        public async Task<string?> GetAsync(string store, string key)
        {
            var value = await inner.GetAsync(store, key);
            if (key != EditorSessionStore.SetKey || Meanwhile is not { } act) return value;
            Meanwhile = null;
            await act();
            return value;
        }
        public Task SetAsync(string store, string key, string valueJson) => inner.SetAsync(store, key, valueJson);
        public Task DeleteAsync(string store, string key) => inner.DeleteAsync(store, key);
        public Task<IReadOnlyList<KeyValuePair<string, string>>> ListAsync(string store) => inner.ListAsync(store);
        public Task ClearAsync(string store) => inner.ClearAsync(store);
    }

    /// <summary>The browser's locks and each window's own storage.</summary>
    private sealed class Leases(Dictionary<string, string> owners, string window) : ISessionLeases
    {
        public Dictionary<string, string> Own { get; } = new();
        public Task<LeaseClaim> ClaimAsync(string sessionId, bool fresh = false) =>
            Task.FromResult(owners.TryAdd(sessionId, window) || owners[sessionId] == window ? LeaseClaim.Held : LeaseClaim.Refused);
        public Task ReleaseAsync(string sessionId) { if (owners.GetValueOrDefault(sessionId) == window) owners.Remove(sessionId); return Task.CompletedTask; }
        public Task<string?> WindowSessionAsync(string tabId) => Task.FromResult(Own.GetValueOrDefault(tabId));
        public Task RememberWindowSessionAsync(string tabId, string sessionId) { Own[tabId] = sessionId; return Task.CompletedTask; }
        public Task ForgetWindowSessionAsync(string tabId) { Own.Remove(tabId); return Task.CompletedTask; }
        public void Unload() { foreach (var id in owners.Where(o => o.Value == window).Select(o => o.Key).ToList()) owners.Remove(id); }
    }

    private sealed class Window(QueryTabs tabs, EditorSessionStore store, FakeNotificationService notes, SaveAsName downloads)
    {
        public SaveAsName Downloads => downloads;
        public QueryTabs Tabs => tabs;
        public EditorSessionStore Store => store;
        public QueryTab Tab => tabs.Active!;
        public string[] Said => notes.Staying.Select(n => n.Text).ToArray();
        public string[] Names => tabs.Tabs.Select(t => t.Name).ToArray();

        /// <summary>As the page does for a text report of the editor; the pause is over.</summary>
        public async Task TypeAsync(string text, QueryTab? tab = null)
        {
            tab ??= Tab;
            tab.Text = text;
            tab.Document.OnTextChanged(text);
            await SaveAsync(tab);
        }

        public async Task SaveAsync(QueryTab? tab = null)
        {
            await tabs.PersistAsync(tab ?? Tab);
            await store.FlushAsync();
        }
    }

    private const string KeptText = "SQLQuery1 was also changed in another window. That text is kept: the tab opens here again when you reload this page, unless you close it there.";

    private async Task<Window> OpenAsync(IIndexedDbAdapter? db = null, ISessionLeases? leases = null)
    {
        var store = new EditorSessionStore(db ?? _db.OpenTab());
        var notes = new FakeNotificationService();
        var dialogs = new FakeDialogService();
        var tabs = new QueryTabs(store, new SqlConnectionService(new FakeBridge(), new FakeDiagnosticsRingBuffer()), dialogs, notes, new NoDownloads(), leases: leases);
        await tabs.LoadAsync();
        return new Window(tabs, store, notes, new SaveAsName(dialogs));
    }

    private async Task<Dictionary<string, string>> TextsAfterReloadAsync()
    {
        var fresh = await OpenAsync();
        return fresh.Tabs.Tabs.ToDictionary(t => t.Name, t => t.Text);
    }

    [Fact]
    public async Task The_second_text_goes_on_as_a_tab_of_its_own_and_both_are_there_after_a_reload()
    {
        var one = await OpenAsync();
        await one.TypeAsync("SELECT 1;");
        var two = await OpenAsync();
        await one.TypeAsync("SELECT 1; -- window one");
        var tab = two.Tab;
        tab.Session.Restore(ConnectionBinding.FromTarget(new ConnectionTarget(DatabaseKind.SqlServer, "localhost", "Northwind", WindowsAuth: true), "nw"));
        tab.CursorOffset = 7;

        await two.TypeAsync("SELECT 1; -- ten minutes of work in window two");

        Assert.Same(tab, two.Tab);                                    // the page keeps it: result, caret, connection
        Assert.Equal("Northwind", tab.Session.Binding!.Database);
        Assert.Equal(new[] { "SQLQuery2" }, two.Names);
        Assert.Equal(new[] { "SQLQuery1 was also changed in another window. Your text in this window is now SQLQuery2." }, two.Said);
        Assert.Equal(new[] { "SQLQuery1" }, one.Names);
        Assert.Empty(one.Said);

        // From here on they are two tabs: each is written, and nothing more is said.
        await two.TypeAsync("two again");
        await one.TypeAsync("one again");
        Assert.Single(two.Said);
        Assert.Empty(one.Said);
        Assert.Equal(new() { ["SQLQuery1"] = "one again", ["SQLQuery2"] = "two again" }, await TextsAfterReloadAsync());
    }

    [Fact]
    public async Task The_new_name_is_free_in_both_windows_and_the_history_groups_are_two()
    {
        var one = await OpenAsync();
        await one.TypeAsync("a");
        var two = await OpenAsync();
        await one.Tabs.NewAsync(null);                                // SQLQuery2, which window two does not know
        await one.TypeAsync("b", one.Tabs.Tabs[0]);

        await two.TypeAsync("c");

        Assert.Equal("SQLQuery3", two.Tab.Name);
        Assert.NotEqual(one.Tabs.Tabs[0].Document.SessionKey, two.Tab.Document.SessionKey);
        Assert.Equal("SQLQuery4", (await one.Tabs.NewAsync(null))!.Name);
    }

    [Fact]
    public async Task A_document_with_a_name_of_its_own_keeps_it_with_a_number()
    {
        var one = await OpenAsync();
        await one.Tab.Document.ReplaceUnmodifiedAsync("SELECT 1;", "Monthly report");
        await one.TypeAsync("SELECT 1;");
        var two = await OpenAsync();
        await one.TypeAsync("one");
        await two.TypeAsync("two");
        Assert.Equal("Monthly report (2)", two.Tab.Name);
        Assert.Equal("Monthly report was also changed in another window. Your text in this window is now Monthly report (2).", Assert.Single(two.Said));
        Assert.Equal("Monthly report (3)", EditorDocument.NumberedCopy("Monthly report (2)", _ => false));
        Assert.Equal("Q (4)", EditorDocument.NumberedCopy("Q", n => n is "Q (2)" or "Q (3)"));
    }

    [Fact]
    public async Task Caret_and_connection_are_no_text_nothing_is_split_and_the_newer_text_stays()
    {
        var one = await OpenAsync();
        await one.TypeAsync("SELECT 1;");
        var two = await OpenAsync();
        await one.TypeAsync("SELECT 2;");

        two.Tab.CursorOffset = 3;
        two.Tab.Session.Restore(ConnectionBinding.FromTarget(new ConnectionTarget(DatabaseKind.SqlServer, "localhost", "Northwind", WindowsAuth: true), "nw"));
        await two.SaveAsync();

        Assert.Empty(two.Said);
        Assert.Equal(new() { ["SQLQuery1"] = "SELECT 2;" }, await TextsAfterReloadAsync());
    }

    [Fact]
    public async Task One_window_at_a_time_and_its_reloads_never_raise_a_false_alarm()
    {
        var one = await OpenAsync();
        await one.TypeAsync("a\r\nb");
        var two = await OpenAsync();
        await two.SaveAsync();
        two.Tab.Text = "a\nb";                                        // the editor hands the text back with LF when it shows it
        await two.SaveAsync();
        await one.TypeAsync("a\r\nb\r\nc");
        Assert.Empty(one.Said);

        var reloaded = await OpenAsync();
        await reloaded.TypeAsync("d");
        await reloaded.TypeAsync("e");
        Assert.Empty(reloaded.Said);
        Assert.Single(reloaded.Names);
    }

    [Fact]
    public async Task A_record_of_an_older_build_without_a_name_is_no_change()
    {
        _db.Seed(StoreNames.EditorTabs, "set", """{"Order":["old"],"ActiveId":"old","NextDefaultNumber":4,"Version":1}""");
        _db.Seed(StoreNames.EditorTabs, "tab:old", """{"DocumentText":"SELECT 1;","CursorOffset":0,"TabId":"old"}""");
        var one = await OpenAsync();
        await one.TypeAsync("SELECT 2;");
        Assert.Empty(one.Said);
        Assert.Single(one.Names);
        Assert.Equal("SELECT 2;", (await one.Store.RestoreTabAsync("old"))!.DocumentText);
    }

    [Fact]
    public async Task What_is_typed_in_a_tab_the_other_window_closed_is_kept_as_a_tab_without_a_word()
    {
        var one = await OpenAsync();
        await one.TypeAsync("shared");
        var two = await OpenAsync();
        await one.Tabs.CloseAsync(one.Tab);

        await two.SaveAsync();                                        // nothing typed: closed is closed
        Assert.DoesNotContain("shared", (await TextsAfterReloadAsync()).Values);

        await two.TypeAsync("typed after the close");
        await two.TypeAsync("and more");
        Assert.Empty(two.Said);
        Assert.Equal("SQLQuery1", two.Tab.Name);
        Assert.Equal("and more", (await TextsAfterReloadAsync())["SQLQuery1"]);
    }

    [Fact]
    public async Task A_reset_in_the_other_window_takes_no_text_typed_here()
    {
        var one = await OpenAsync();
        await one.TypeAsync("shared");
        var two = await OpenAsync();
        await one.Tabs.ResetAsync();
        await two.TypeAsync("still working");
        Assert.Equal("SQLQuery1 was closed in another window. Your text in this window is now SQLQuery2.", Assert.Single(two.Said));
        Assert.Equal(new() { ["SQLQuery1"] = "", ["SQLQuery2"] = "still working" }, await TextsAfterReloadAsync());
    }

    [Fact]
    public async Task Closing_the_new_tab_leaves_the_other_windows_one()
    {
        var one = await OpenAsync();
        await one.TypeAsync("a");
        var two = await OpenAsync();
        await one.TypeAsync("one");
        await two.TypeAsync("two");
        await two.Tabs.CloseAsync(two.Tab);
        await two.Tabs.NewAsync(null);
        var texts = await TextsAfterReloadAsync();
        Assert.Contains("one", texts.Values);
        Assert.DoesNotContain("two", texts.Values);
    }

    // Review of CX-3: a close is a save of nothing, and it took the text typed in the other window with it.
    [Theory]
    [InlineData(false)]   // closed without a change of its own
    [InlineData(true)]    // "Don't save": a change that was still waiting to be written
    public async Task Closing_a_tab_here_keeps_what_another_window_typed_in_it(bool changedHere)
    {
        var one = await OpenAsync();
        await one.TypeAsync("shared");
        var two = await OpenAsync();
        await two.TypeAsync("ten minutes of work");

        var tab = one.Tab;
        if (changedHere)
        {
            tab.Text = "not to be saved";
            tab.Document.OnTextChanged(tab.Text);
            await one.Tabs.PersistAsync(tab);
        }
        await one.Tabs.CloseAsync(tab);

        Assert.DoesNotContain(tab, one.Tabs.Tabs);
        Assert.Equal(KeptText, Assert.Single(one.Said));
        await one.Tabs.NewAsync(null);                                // whatever else this window stores, the tab stays in the set
        Assert.Equal("ten minutes of work", (await TextsAfterReloadAsync())["SQLQuery1"]);

        await two.TypeAsync("eleven minutes");
        Assert.Empty(two.Said);                                       // the other window noticed nothing
        Assert.Equal(new[] { "SQLQuery1" }, two.Names);
        Assert.Equal("eleven minutes", (await TextsAfterReloadAsync())["SQLQuery1"]);
        await two.Tabs.CloseAsync(two.Tab);                           // and there it is closed for good
        Assert.DoesNotContain("SQLQuery1", (await TextsAfterReloadAsync()).Keys);
        Assert.Empty(two.Said);
    }

    [Fact]
    public async Task The_kept_text_is_told_under_the_name_it_comes_back_with()
    {
        var one = await OpenAsync();
        await one.TypeAsync("shared");
        var two = await OpenAsync();
        two.Downloads.Name = "Monthly";
        await two.Tab.Document.SaveAsAsync();
        await two.SaveAsync();
        await one.Tabs.CloseAsync(one.Tab);
        Assert.Equal("SQLQuery1 was also changed in another window. That text is kept as Monthly: the tab opens here again when you reload this page, unless you close it there.", Assert.Single(one.Said));
        Assert.Contains("Monthly", (await TextsAfterReloadAsync()).Keys);

        await one.Tabs.ResetAsync();                                  // which clears it: the promise is taken back
        Assert.Empty(one.Said);
    }

    [Fact]
    public async Task A_tab_only_this_window_changed_is_closed_for_good_also_when_the_other_one_moved_its_caret()
    {
        var one = await OpenAsync();
        await one.TypeAsync("shared");
        var two = await OpenAsync();
        two.Tab.CursorOffset = 4;
        await two.SaveAsync();
        await one.TypeAsync("mine");
        await one.Tabs.CloseAsync(one.Tab);
        Assert.Empty(one.Said);
        Assert.Equal(new[] { "" }, (await TextsAfterReloadAsync()).Values);
        Assert.Equal(2, _db.Count(StoreNames.EditorTabs));            // the set and the empty tab: no record is left over
    }

    // Review of CX-3: the window that has just named its tab was told that "Monthly" had been changed elsewhere, and got "Monthly (2)".
    [Fact]
    public async Task A_name_given_here_a_moment_ago_stays_and_nothing_untrue_is_said()
    {
        var one = await OpenAsync();
        await one.TypeAsync("shared");
        var two = await OpenAsync();
        await two.TypeAsync("theirs");
        one.Downloads.Name = "Monthly";
        await one.Tab.Document.SaveAsAsync();
        await one.SaveAsync();

        Assert.Equal(new[] { "Monthly" }, one.Names);
        Assert.Empty(one.Said);
        Assert.NotEqual(two.Tab.Document.SessionKey, one.Tab.Document.SessionKey);
        await one.TypeAsync("mine");
        Assert.Equal(new() { ["Monthly"] = "mine", ["SQLQuery1"] = "theirs" }, await TextsAfterReloadAsync());
        Assert.Empty(two.Said);
    }

    [Fact]
    public async Task Named_the_same_in_both_windows_the_second_gets_a_number_and_reads_the_name_it_knew()
    {
        var one = await OpenAsync();
        await one.TypeAsync("shared");
        var two = await OpenAsync();
        foreach (var window in new[] { two, one })
        {
            window.Downloads.Name = "Monthly";
            window.Tab.Text = "shared, by " + (window == one ? "one" : "two");
            await window.Tab.Document.SaveAsAsync();
            await window.SaveAsync();
        }
        Assert.Equal("Monthly (2)", one.Tab.Name);
        Assert.Equal("SQLQuery1 was also changed in another window. Your text in this window is now Monthly (2).", Assert.Single(one.Said));
    }

    [Fact]
    public async Task When_only_the_other_window_named_its_tab_both_names_are_free_and_nothing_is_said()
    {
        var one = await OpenAsync();
        await one.TypeAsync("shared");
        var two = await OpenAsync();
        two.Downloads.Name = "Monthly";
        await two.Tab.Document.SaveAsAsync();
        await two.SaveAsync();
        await one.TypeAsync("mine");
        Assert.Equal(new[] { "SQLQuery1" }, one.Names);
        Assert.Empty(one.Said);
        Assert.Equal(new[] { "Monthly", "SQLQuery1" }, (await TextsAfterReloadAsync()).Keys.Order());
    }

    // Review of CX-3: the split tab was called "My scratch query (2)" and Ctrl+S still wrote over "My scratch query".
    [Fact]
    public async Task A_tab_of_a_saved_query_keeps_the_name_of_what_it_saves_to()
    {
        var one = await OpenAsync();
        await one.Tab.Document.LinkAsync(new LibraryLink("q1", 1, null), "My scratch query", "SELECT 1;");
        await one.TypeAsync("SELECT 1;");
        var two = await OpenAsync();
        await one.TypeAsync("one");
        await two.TypeAsync("two");

        Assert.Equal("My scratch query", two.Tab.Name);
        Assert.Equal("q1", two.Tab.Document.Library!.QueryId);
        Assert.Equal("My scratch query was also changed in another window. Both texts are kept, each in a tab of its own, and both tabs save to the same saved query.",
            Assert.Single(two.Said));
        Assert.Equal(2, (await OpenAsync()).Tabs.Tabs.Count);
    }

    [Fact]
    public async Task The_message_about_a_name_goes_with_that_name()
    {
        var one = await OpenAsync();
        await one.TypeAsync("shared");
        var two = await OpenAsync();
        await one.TypeAsync("one");
        await two.TypeAsync("two");
        Assert.Single(two.Said);
        two.Downloads.Name = "Report";
        await two.Tab.Document.SaveAsAsync();
        Assert.Empty(two.Said);

        await two.SaveAsync();
        var three = await OpenAsync();
        await three.Tabs.ActivateAsync(three.Tabs.Tabs.Single(t => t.Name == "SQLQuery1"));
        await one.TypeAsync("one again");
        await three.TypeAsync("three");
        Assert.Single(three.Said);
        await three.Tabs.CloseAsync(three.Tab);
        Assert.Empty(three.Said);
    }

    // Review of CX-3: New query pressed in both windows at the same moment gave SQLQuery2 twice.
    [Fact]
    public async Task New_query_in_two_windows_at_the_same_moment_gives_two_names()
    {
        var one = await OpenAsync();
        var between = new AfterTheSetIsRead(_db);
        var two = await OpenAsync(between);
        between.Meanwhile = () => one.Tabs.NewAsync(null);
        await two.Tabs.NewAsync(null);
        Assert.Null(between.Meanwhile);
        Assert.Equal(new[] { "SQLQuery1", "SQLQuery2", "SQLQuery3" }, (await TextsAfterReloadAsync()).Keys.Order());
    }

    [Theory]
    [InlineData(true)]    // the window that types second holds the engine session the record names
    [InlineData(false)]   // or runs on one of its own
    public async Task No_engine_session_is_named_by_two_records(bool holder)
    {
        var owners = new Dictionary<string, string>();
        Leases a = new(owners, "a"), b = new(owners, "b");
        var one = await OpenAsync(leases: a);
        await one.TypeAsync("a");
        var two = await OpenAsync(leases: b);
        var (first, second) = holder ? (two, one) : (one, two);
        await first.TypeAsync("first");
        var live = second.Tab.Session.SessionId;
        await second.TypeAsync("second");
        Assert.Equal(live, second.Tab.Session.SessionId);             // nothing is reconnected

        var mine = holder ? a : b;
        mine.Unload();                                                // the window that has the new tab reloads
        var again = await OpenAsync(leases: mine);
        Assert.Equal(2, again.Tabs.Tabs.Select(t => t.Session.SessionId).Distinct().Count());
        Assert.Equal(2, again.Tabs.Tabs.Count);
        Assert.DoesNotContain(again.Tabs.Tabs, t => t.Session.SessionId == first.Tab.Session.SessionId);
    }

    [Fact]
    public async Task With_a_full_disk_the_text_stays_here_and_is_written_when_there_is_room()
    {
        var one = await OpenAsync();
        await one.TypeAsync("a");
        var disk = new FullAdapter(_db);
        var two = await OpenAsync(disk);
        await one.TypeAsync("one");
        disk.Full = true;
        await two.TypeAsync("two");
        Assert.Equal(EditorStoreFailure.StorageFull, two.Store.Failure);
        Assert.Equal("two", two.Tab.Text);
        Assert.Equal("one", (await one.Store.RestoreTabAsync(one.Tab.Id))!.DocumentText);

        disk.Full = false;
        await two.TypeAsync("two and more");
        Assert.Equal(EditorStoreFailure.None, two.Store.Failure);
        Assert.Single(two.Said);
        Assert.Equal(new[] { "one", "two and more" }, (await TextsAfterReloadAsync()).Values.Order());
    }

    [Fact]
    public async Task After_the_accounts_data_was_removed_nothing_is_split_or_written()
    {
        const string user = "AkmlSqlWeb.u.0123456789abcdef";
        var db = _db.OpenTab();
        await db.SelectUserDatabaseAsync(user);
        var one = await OpenAsync(db);
        await one.TypeAsync("a");
        await db.DeleteUserDatabaseAsync(user);
        await one.TypeAsync("b");
        Assert.Empty(one.Said);
        Assert.Equal("SQLQuery1", one.Tab.Name);
        Assert.False(_db.HasDatabase(user));
        Assert.Equal(0, _db.Count(StoreNames.EditorTabs));
    }
}
