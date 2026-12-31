using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AkmlSql.Web.Services;
using AkmlSql.Web.Tests.Bridge;
using Xunit;

namespace AkmlSql.Web.Tests.Team;

/// <summary>
/// Spec 048 (T036, research R19, data-model §6): which browser database the app uses. Without a Team sign-in for the
/// active engine everything stays in <c>AkmlSqlWeb</c>; with one, the user stores live in <c>AkmlSqlWeb.u.{h}</c>, where h is
/// the first 16 hex digits of SHA-256(engine record id + "/" + user id). The session token is stored wrapped only.
/// </summary>
public sealed class BrowserUserDataTests
{
    private const string EngineId = "engine-record-1";
    private const string UserId = "3f2b8c1e7d4a4c5b9e6f0a1b2c3d4e5f";
    private const string Token = "raw-session-token-never-stored-plain";

    private readonly InMemoryIndexedDbAdapter _db = new();
    private readonly FakeConnectionStore _connections = new();
    private readonly RecordingCrypto _crypto = new();

    private BrowserUserData NewData() => new(_db, _connections, _crypto);

    private static string ExpectedDatabase(string engineId, string userId)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(engineId + "/" + userId));
        return "AkmlSqlWeb.u." + Convert.ToHexString(hash).ToLowerInvariant()[..16];
    }

    private async Task WithActiveEngineAsync()
    {
        await _connections.AddAsync(new EngineConnection { Id = EngineId, Name = "Server" });
        await _connections.SetActiveIdAsync(EngineId);
    }

    [Fact]
    public async Task With_no_team_record_for_the_active_engine_no_user_database_is_selected()
    {
        await WithActiveEngineAsync();
        var data = NewData();

        await data.InitializeAsync();

        Assert.Null(data.UserDatabase);
        Assert.Null(_db.SelectedUserDatabase);
        Assert.Null(await data.GetSessionTokenAsync());
    }

    [Fact]
    public async Task With_no_active_engine_no_user_database_is_selected()
    {
        var data = NewData();

        await data.InitializeAsync();

        Assert.Null(_db.SelectedUserDatabase);
    }

    [Fact]
    public void The_database_name_is_the_first_16_hex_digits_of_the_hash_of_engine_and_user()
    {
        var name = BrowserUserData.UserDatabaseFor(EngineId, UserId);

        Assert.Equal(ExpectedDatabase(EngineId, UserId), name);
        Assert.True(StoreNames.IsUserDatabaseName(name));
        Assert.NotEqual(name, BrowserUserData.UserDatabaseFor("engine-record-2", UserId));
        Assert.NotEqual(name, BrowserUserData.UserDatabaseFor(EngineId, "another-user"));
    }

    [Fact]
    public async Task A_signed_in_record_selects_the_users_database_at_start_up()
    {
        await WithActiveEngineAsync();
        await NewData().SaveSignInAsync(EngineId, UserId, "alice", Token);

        var data = NewData();
        await data.InitializeAsync();

        Assert.Equal(ExpectedDatabase(EngineId, UserId), data.UserDatabase);
        Assert.Equal(ExpectedDatabase(EngineId, UserId), _db.SelectedUserDatabase);
        Assert.Equal("alice", data.Current!.Username);
        Assert.True(data.Current.TeamMode);
    }

    [Fact]
    public async Task A_record_for_an_engine_whose_team_mode_is_off_keeps_the_shared_database()
    {
        await WithActiveEngineAsync();
        var first = NewData();
        await first.SaveSignInAsync(EngineId, UserId, "alice", Token);
        await first.RememberTeamModeAsync(EngineId, teamMode: false);

        var data = NewData();
        await data.InitializeAsync();

        Assert.Null(_db.SelectedUserDatabase);
    }

    [Fact]
    public async Task The_token_is_stored_wrapped_and_read_back_unwrapped()
    {
        await WithActiveEngineAsync();
        var data = NewData();

        await data.SaveSignInAsync(EngineId, UserId, "alice", Token);

        var raw = await _db.GetAsync(StoreNames.TeamAuth, "engine:" + EngineId);
        Assert.NotNull(raw);
        Assert.DoesNotContain(Token, raw!, StringComparison.Ordinal);
        Assert.Equal(new[] { "akmlsql.teamtoken." + EngineId }, _crypto.WrappedAads);
        Assert.Null(await data.GetSessionTokenAsync(EngineId)); // The sign-in reload selects the account database.

        var restarted = NewData();
        await restarted.InitializeAsync();
        Assert.Equal(Token, await restarted.GetSessionTokenAsync());
    }

    /// <summary>Review R41: a sign-in is kept across the reload that follows it only where the token can be stored wrapped.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_sign_in_can_be_kept_only_with_secure_storage(bool secureStorage)
    {
        _crypto.SecureStorage = secureStorage;

        Assert.Equal(secureStorage, await NewData().CanKeepSignInAsync());
    }

    [Fact]
    public async Task Without_secure_storage_the_token_is_kept_in_memory_only()
    {
        await WithActiveEngineAsync();
        _crypto.SecureStorage = false;
        var data = NewData();

        await data.SaveSignInAsync(EngineId, UserId, "alice", Token);

        await data.InitializeAsync();
        Assert.Equal(Token, await data.GetSessionTokenAsync(EngineId));
        var record = JsonSerializer.Deserialize<TeamAuthRecord>((await _db.GetAsync(StoreNames.TeamAuth, "engine:" + EngineId))!);
        Assert.Null(record!.WrappedToken);
        Assert.Null(await NewData().GetSessionTokenAsync(EngineId));
    }

    [Fact]
    public async Task A_token_that_no_longer_unwraps_reads_as_none()
    {
        await WithActiveEngineAsync();
        await NewData().SaveSignInAsync(EngineId, UserId, "alice", Token);
        _crypto.FailUnwrap = true;

        var data = NewData();
        await data.InitializeAsync();

        Assert.Null(await data.GetSessionTokenAsync());
    }

    [Fact]
    public async Task Clearing_the_sign_in_drops_the_token_and_keeps_the_user_for_the_next_sign_in()
    {
        await WithActiveEngineAsync();
        var data = NewData();
        await data.SaveSignInAsync(EngineId, UserId, "alice", Token);

        await data.ClearSignInAsync(EngineId);

        Assert.Null(await data.GetSessionTokenAsync(EngineId));
        var record = await data.GetRecordAsync(EngineId);
        Assert.Null(record!.WrappedToken);
        Assert.Equal("alice", record.Username);
    }

    [Fact]
    public async Task Removing_this_browsers_data_deletes_the_user_database_and_clears_the_user_fields()
    {
        await WithActiveEngineAsync();
        await NewData().SaveSignInAsync(EngineId, UserId, "alice", Token);
        var data = NewData();
        await data.InitializeAsync();
        await _db.SetAsync(StoreNames.EditorTabs, "set", "{}");
        await _db.SetAsync(StoreNames.Connections, "keep", "{}");
        var userDb = ExpectedDatabase(EngineId, UserId);
        Assert.Equal(1, _db.Count(userDb, StoreNames.EditorTabs));

        await data.RemoveThisBrowsersDataAsync();

        Assert.False(_db.HasDatabase(userDb));
        Assert.Null(_db.SelectedUserDatabase);
        var record = await data.GetRecordAsync(EngineId);
        Assert.NotNull(record);
        Assert.True(record!.TeamMode);
        Assert.Null(record.UserId);
        Assert.Null(record.Username);
        Assert.Null(record.UserDb);
        Assert.Null(record.WrappedToken);
        Assert.Equal(1, _db.Count(StoreNames.SharedDatabase, StoreNames.Connections));
    }

    /// <summary>
    /// Review R45: another tab of this user starts again the moment it hears that the database is removed, and its start
    /// reads the record. By then the record must say that this browser has no user, or that tab selects, and so creates
    /// again, the database being deleted.
    /// </summary>
    [Fact]
    public async Task Removing_this_browsers_data_forgets_the_user_before_the_database_is_deleted()
    {
        await WithActiveEngineAsync();
        await NewData().SaveSignInAsync(EngineId, UserId, "alice", Token);
        var db = new DeleteWatchingAdapter(_db);
        var data = new BrowserUserData(db, _connections, _crypto);
        await data.InitializeAsync();
        string? recordAtDelete = null;
        db.OnDelete = async () => recordAtDelete = await _db.GetAsync(StoreNames.TeamAuth, "engine:" + EngineId);

        await data.RemoveThisBrowsersDataAsync();

        Assert.NotNull(recordAtDelete);
        var record = JsonSerializer.Deserialize<TeamAuthRecord>(recordAtDelete!)!;
        Assert.Null(record.UserId);
        Assert.Null(record.UserDb);
        Assert.Null(record.WrappedToken);
        Assert.False(_db.HasDatabase(ExpectedDatabase(EngineId, UserId)));
    }

    /// <summary>The in-memory adapter, saying when a user database is about to be deleted.</summary>
    private sealed class DeleteWatchingAdapter : IIndexedDbAdapter
    {
        private readonly InMemoryIndexedDbAdapter _inner;

        public DeleteWatchingAdapter(InMemoryIndexedDbAdapter inner) => _inner = inner;

        public Func<Task>? OnDelete { get; set; }
        public Func<Task>? BeforeWrite { get; set; }

        public async Task<bool> CompareExchangeAsync(string store, string key, string? expected, string? replacement)
        {
            var before = BeforeWrite;
            BeforeWrite = null;
            if (before != null) await before();
            return await _inner.CompareExchangeAsync(store, key, expected, replacement);
        }

        public Task<string?> GetAsync(string store, string key) => _inner.GetAsync(store, key);
        public Task SetAsync(string store, string key, string valueJson) => _inner.SetAsync(store, key, valueJson);
        public Task DeleteAsync(string store, string key) => _inner.DeleteAsync(store, key);
        public Task<IReadOnlyList<KeyValuePair<string, string>>> ListAsync(string store) => _inner.ListAsync(store);
        public Task ClearAsync(string store) => _inner.ClearAsync(store);
        public string? SelectedUserDatabase => _inner.SelectedUserDatabase;
        public Task SelectUserDatabaseAsync(string? name) => _inner.SelectUserDatabaseAsync(name);

        public async Task<bool> DeleteUserDatabaseAsync(string name, string? username = null)
        {
            if (OnDelete != null) await OnDelete();
            return await _inner.DeleteUserDatabaseAsync(name, username);
        }
    }

    // UI test 2026-12-29, FS-1: the record could not be written, and so the data of a shared computer's user was not removed either.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_full_browser_still_removes_the_data_whether_or_not_the_record_can_go(bool refusesDeletes)
    {
        await WithActiveEngineAsync();
        await NewData().SaveSignInAsync(EngineId, UserId, "alice", Token);
        var full = new FullBrowserAdapter(_db) { Refusal = FullBrowserAdapter.Quota, RefusesDeletes = refusesDeletes };
        var data = new BrowserUserData(full, _connections, _crypto);
        await data.InitializeAsync();
        await _db.SetAsync(StoreNames.EditorTabs, "set", "{}");

        await data.RemoveThisBrowsersDataAsync();
        try { await data.ClearSignInAsync(EngineId); }   // the next step of a sign-out
        catch (Microsoft.JSInterop.JSException) when (refusesDeletes) { }

        Assert.False(_db.HasDatabase(ExpectedDatabase(EngineId, UserId)));
        Assert.Null(await data.UnremovedDataAsync());
        Assert.Equal(refusesDeletes, await data.GetRecordAsync(EngineId) != null);
        var next = NewData();   // this tab, after the reload
        await next.InitializeAsync();
        Assert.Null(next.UserDatabase);
        Assert.Null(await next.GetSessionTokenAsync());
    }

    [Fact]
    public async Task Signing_out_of_a_full_browser_leaves_no_token_for_a_new_tab()
    {
        await WithActiveEngineAsync();
        await NewData().SaveSignInAsync(EngineId, UserId, "alice", Token);
        var data = new BrowserUserData(new FullBrowserAdapter(_db) { Refusal = FullBrowserAdapter.Quota }, _connections, _crypto);
        await data.InitializeAsync();
        Assert.Equal(Token, await data.GetSessionTokenAsync());

        await data.ClearSignInAsync(EngineId);

        var newTab = new BrowserUserData(_db.OpenTab(), _connections, _crypto);
        await newTab.InitializeAsync();
        Assert.Null(await newTab.GetSessionTokenAsync());
    }

    // The session is over at the server, so its token opens nothing; the record still knows who to ask for.
    [Fact]
    public async Task A_session_that_ended_keeps_the_username_when_the_browser_is_full()
    {
        await WithActiveEngineAsync();
        await NewData().SaveSignInAsync(EngineId, UserId, "alice", Token);
        var data = new BrowserUserData(new FullBrowserAdapter(_db) { Refusal = FullBrowserAdapter.Quota }, _connections, _crypto);
        await data.InitializeAsync();

        await Assert.ThrowsAsync<Microsoft.JSInterop.JSException>(() => data.ForgetEndedSessionAsync(EngineId, "Your session has expired."));

        Assert.Equal("alice", (await data.GetRecordAsync(EngineId))!.Username);
    }

    [Fact]
    public async Task Data_that_another_window_keeps_is_told_until_it_is_gone()
    {
        await WithActiveEngineAsync();
        await NewData().SaveSignInAsync(EngineId, UserId, "alice", Token);
        var data = NewData();
        await data.InitializeAsync();
        await _db.SetAsync(StoreNames.EditorTabs, "set", "{}");
        _db.DeletesAreHeldUp = true;

        await data.RemoveThisBrowsersDataAsync();

        var tomorrow = new BrowserUserData(_db.OpenTab(), _connections, _crypto);
        var left = await tomorrow.UnremovedDataAsync();
        Assert.Equal(new UnremovedData(ExpectedDatabase(EngineId, UserId), "alice"), left);
        Assert.False(await data.RemoveUnremovedDataAsync(left!));

        _db.DeletesAreHeldUp = false;
        Assert.True(await data.RemoveUnremovedDataAsync(left!));
        Assert.Null(await data.UnremovedDataAsync());
        Assert.False(_db.HasDatabase(left!.Database));
    }

    [Fact]
    public async Task Data_of_somebody_who_signed_in_again_is_never_removed_by_the_old_question()
    {
        await WithActiveEngineAsync();
        await NewData().SaveSignInAsync(EngineId, UserId, "alice", Token);
        var data = NewData();
        await data.InitializeAsync();
        await _db.SetAsync(StoreNames.EditorTabs, "set", "{}");
        _db.DeletesAreHeldUp = true;
        await data.RemoveThisBrowsersDataAsync();
        _db.DeletesAreHeldUp = false;
        var asked = await data.UnremovedDataAsync();

        await new BrowserUserData(_db.OpenTab(), _connections, _crypto).SaveSignInAsync(EngineId, UserId, "alice", "token-2");

        Assert.False(await data.RemoveUnremovedDataAsync(asked!));
        Assert.Null(await data.UnremovedDataAsync());
        Assert.True(_db.HasDatabase(asked!.Database));
    }

    // "Team mode was turned on for this AKML server" is for somebody who used it without: not for who just signed out.
    [Fact]
    public async Task A_record_that_had_to_go_does_not_make_the_page_say_that_Team_mode_was_turned_on()
    {
        await _connections.AddAsync(new EngineConnection { Id = EngineId, Name = "Server", Host = "127.0.0.1", Port = 5081, LastConnectedAt = DateTimeOffset.UtcNow });
        await _connections.SetActiveIdAsync(EngineId);
        await NewData().SaveSignInAsync(EngineId, UserId, "alice", Token);
        var full = new FullBrowserAdapter(_db) { Refusal = FullBrowserAdapter.Quota };
        var data = new BrowserUserData(full, _connections, _crypto);
        await data.InitializeAsync();
        await data.RemoveThisBrowsersDataAsync();
        await data.ClearSignInAsync(EngineId);   // as a sign-out does

        full.Refusal = null;
        var next = new BrowserUserData(full, _connections, _crypto);
        await next.InitializeAsync();
        Assert.Null(next.Current);
        await next.RememberTeamModeAsync(EngineId, true);
        Assert.False(next.Current!.TeamModeTurnedOn);
    }

    [Fact]
    public async Task The_first_sign_in_notice_closes_in_a_full_browser_too()
    {
        await WithActiveEngineAsync();
        await NewData().SaveSignInAsync(EngineId, UserId, "alice", Token, firstSignIn: true);
        var data = new BrowserUserData(new FullBrowserAdapter(_db) { Refusal = FullBrowserAdapter.Quota }, _connections, _crypto);
        await data.InitializeAsync();
        Assert.True(data.Current!.FirstSignInNotice);

        await data.SetFirstSignInNoticeAsync(EngineId, false);

        Assert.False(data.Current!.FirstSignInNotice);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_sign_in_between_read_and_write_survives_another_tabs_update(bool signOut)
    {
        await WithActiveEngineAsync();
        await NewData().SaveSignInAsync(EngineId, UserId, "alice", Token);
        var adapter = new DeleteWatchingAdapter(_db);
        var alice = new BrowserUserData(adapter, _connections, _crypto);
        await alice.InitializeAsync();
        adapter.BeforeWrite = () => NewData().SaveSignInAsync(EngineId, OtherUserId, "bob", OtherToken, firstSignIn: true);

        if (signOut) await alice.ClearSignInAsync(EngineId);
        else await alice.RememberTeamModeAsync(EngineId, true);

        var record = await alice.GetRecordAsync(EngineId);
        Assert.Equal(OtherUserId, record!.UserId);
        Assert.NotNull(record.WrappedToken);
        Assert.True(record.FirstSignInNotice);
    }

    private const string OtherUserId = "9a8b7c6d5e4f40312a1b0c9d8e7f6a5b";
    private const string OtherToken = "the-other-accounts-session-token";

    /// <summary>
    /// Review R16: two tabs of one browser profile hold two accounts. This page started as alice and keeps her database;
    /// the other tab signed in last, so the one record per engine now names the other account.
    /// </summary>
    private async Task<BrowserUserData> ThisPageIsAliceAndAnotherTabSignedInSinceAsync()
    {
        await WithActiveEngineAsync();
        await _db.SelectUserDatabaseAsync(ExpectedDatabase(EngineId, OtherUserId));
        await _db.SetAsync(StoreNames.EditorTabs, "set", "{\"theirs\":true}");
        await NewData().SaveSignInAsync(EngineId, UserId, "alice", Token);
        var page = NewData();
        await page.InitializeAsync();
        await _db.SetAsync(StoreNames.EditorTabs, "set", "{\"mine\":true}");
        await NewData().SaveSignInAsync(EngineId, OtherUserId, "bob", OtherToken);
        Assert.Equal(ExpectedDatabase(EngineId, UserId), _db.SelectedUserDatabase);
        return page;
    }

    [Fact]
    public async Task Reconnecting_uses_only_the_selected_accounts_token()
    {
        var alice = await ThisPageIsAliceAndAnotherTabSignedInSinceAsync();

        Assert.Null(await alice.GetSessionTokenAsync(EngineId));
        Assert.Equal(ExpectedDatabase(EngineId, UserId), alice.UserDatabase);
        var bob = NewData();
        await bob.InitializeAsync();
        Assert.Equal(OtherToken, await bob.GetSessionTokenAsync(EngineId));
    }

    [Fact]
    public async Task A_page_in_the_shared_workspace_does_not_adopt_a_later_sign_in()
    {
        await WithActiveEngineAsync();
        var page = NewData();
        await page.InitializeAsync();
        await NewData().SaveSignInAsync(EngineId, UserId, "alice", Token);

        Assert.Null(await page.GetSessionTokenAsync());
        Assert.Null(page.UserDatabase);
    }

    [Fact]
    public async Task Removing_this_browsers_data_deletes_this_pages_database_and_leaves_an_account_that_signed_in_since()
    {
        var page = await ThisPageIsAliceAndAnotherTabSignedInSinceAsync();

        await page.RemoveThisBrowsersDataAsync();

        Assert.False(_db.HasDatabase(ExpectedDatabase(EngineId, UserId)), "this page's own database is removed");
        Assert.Equal(1, _db.Count(ExpectedDatabase(EngineId, OtherUserId), StoreNames.EditorTabs));
        var record = await page.GetRecordAsync(EngineId);
        Assert.Equal(OtherUserId, record!.UserId);
        Assert.Equal("bob", record.Username);
        Assert.Equal(ExpectedDatabase(EngineId, OtherUserId), record.UserDb);
        Assert.NotNull(record.WrappedToken);
        var otherPage = NewData();
        await otherPage.InitializeAsync();
        Assert.Equal(OtherToken, await otherPage.GetSessionTokenAsync(EngineId));
    }

    [Fact]
    public async Task Signing_out_leaves_the_token_of_an_account_that_signed_in_since()
    {
        var page = await ThisPageIsAliceAndAnotherTabSignedInSinceAsync();
        var otherPage = new BrowserUserData(_db.OpenTab(), _connections, _crypto);
        await otherPage.InitializeAsync();

        await page.ClearSignInAsync(EngineId);

        var record = await page.GetRecordAsync(EngineId);
        Assert.Equal(OtherUserId, record!.UserId);
        Assert.NotNull(record.WrappedToken);
        var reloaded = NewData();
        await reloaded.InitializeAsync();
        Assert.Null(reloaded.UserDatabase);
        Assert.Null(await reloaded.GetSessionTokenAsync());
        Assert.Equal(OtherToken, await otherPage.GetSessionTokenAsync(EngineId));

        await reloaded.SaveSignInAsync(EngineId, UserId, "alice", Token);
        await reloaded.InitializeAsync();
        Assert.Equal(Token, await reloaded.GetSessionTokenAsync());
    }

    [Fact]
    public async Task Signing_out_after_a_heartbeat_preserves_a_newer_sign_in_of_the_same_user()
    {
        await WithActiveEngineAsync();
        var first = NewData();
        await first.SaveSignInAsync(EngineId, UserId, "alice", Token);
        await first.InitializeAsync();
        Assert.Equal(Token, await first.GetSessionTokenAsync());
        var newer = new BrowserUserData(_db.OpenTab(), _connections, _crypto);
        await newer.SaveSignInAsync(EngineId, UserId, "alice", OtherToken);
        await newer.InitializeAsync();
        await first.RememberTeamModeAsync(EngineId, true);
        await first.ClearSignInAsync();
        Assert.Equal(OtherToken, await newer.GetSessionTokenAsync());
    }

    // UI test 2026-12-29, CD-2: a tab whose session ended follows a new sign-in of another tab, and never one that it knew.
    [Fact]
    public async Task A_new_sign_in_in_another_tab_is_told_and_one_this_page_knew_is_not()
    {
        await WithActiveEngineAsync();
        await NewData().SaveSignInAsync(EngineId, UserId, "alice", Token);
        var page = NewData();
        await page.InitializeAsync();
        Assert.Null(await page.SignedInElsewhereAsync(EngineId));

        await page.ForgetEndedSessionAsync(EngineId, "ended");
        Assert.Null(await page.SignedInElsewhereAsync(EngineId));

        var otherDb = _db.OpenTab();
        var other = new BrowserUserData(otherDb, _connections, _crypto);
        await other.SaveSignInAsync(EngineId, UserId, "alice", OtherToken);
        Assert.Equal(1, otherDb.SignInAnnouncements);
        Assert.Equal("alice", await page.SignedInElsewhereAsync(EngineId));

        // The next start of this tab is signed in, and has nothing to follow: no endless reload.
        await page.UseSignInElsewhereAsync();
        var next = NewData();
        await next.InitializeAsync();
        Assert.Equal(OtherToken, await next.GetSessionTokenAsync());
        Assert.Null(await next.SignedInElsewhereAsync(EngineId));

        // Signed out here on purpose while the other tab stays: that sign-in is known, also after the reload.
        await next.ClearSignInAsync(EngineId);
        await other.SaveSignInAsync(EngineId, UserId, "alice", Token);
        var signedOut = NewData();
        await signedOut.InitializeAsync();
        Assert.Null(signedOut.UserDatabase);
        Assert.Null(await signedOut.SignedInElsewhereAsync(EngineId));

        // And when the other tab signs out again there is nothing to continue with.
        await other.ClearSignInAsync(EngineId);
        Assert.True(otherDb.SignInAnnouncements >= 3);
        Assert.Null(await page.SignedInElsewhereAsync(EngineId));
    }

    [Fact]
    public async Task A_page_that_knew_no_team_mode_is_told_of_the_first_sign_in()
    {
        await WithActiveEngineAsync();
        var page = NewData();
        await page.InitializeAsync();
        await page.RememberTeamModeAsync(EngineId, true);
        Assert.Null(await page.SignedInElsewhereAsync(EngineId));

        await new BrowserUserData(_db.OpenTab(), _connections, _crypto).SaveSignInAsync(EngineId, UserId, "owner", Token);

        Assert.Equal("owner", await page.SignedInElsewhereAsync(EngineId));
    }

    [Fact]
    public async Task Team_mode_is_remembered_per_engine()
    {
        var data = NewData();

        await data.RememberTeamModeAsync(EngineId, teamMode: true);
        await data.RememberTeamModeAsync("engine-record-2", teamMode: false);

        Assert.True((await data.GetRecordAsync(EngineId))!.TeamMode);
        Assert.False((await data.GetRecordAsync("engine-record-2"))!.TeamMode);
        Assert.NotNull((await data.GetRecordAsync(EngineId))!.LastSeenUtc);
    }

    [Fact]
    public async Task A_competing_import_claim_between_read_and_write_keeps_the_winning_workspace()
    {
        var adapter = new DeleteWatchingAdapter(_db);
        var first = new BrowserUserData(adapter, _connections, _crypto);
        var second = NewData();
        var loser = new LegacyImportRecord { Decision = LegacyImportRecord.InProgress, UserId = UserId, UserDb = "workspace-a" };
        var winner = new LegacyImportRecord { Decision = LegacyImportRecord.InProgress, UserId = UserId, UserDb = "workspace-b" };
        adapter.BeforeWrite = async () => Assert.True(await second.SaveLegacyImportAsync(winner));
        Assert.False(await first.SaveLegacyImportAsync(loser));
        loser.Decision = LegacyImportRecord.Declined;
        Assert.False(await first.SaveLegacyImportAsync(loser));
        Assert.True(await second.SaveLegacyImportAsync(winner));
        winner.Decision = LegacyImportRecord.Imported;
        Assert.True(await second.SaveLegacyImportAsync(winner));
        Assert.False(await first.SaveLegacyImportAsync(loser));
        Assert.Equal("workspace-b", (await first.GetLegacyImportAsync())!.UserDb);
    }

    // UI test 2026-12-29, SI-4: "Don't import" after a failed import replaces the account's own claim, never another account's.
    [Fact]
    public async Task Not_now_replaces_only_the_claim_of_the_same_account_and_database()
    {
        var data = NewData();
        Assert.True(await data.SaveLegacyImportAsync(new() { Decision = LegacyImportRecord.InProgress, UserId = UserId, UserDb = "workspace-a" }));

        Assert.False(await data.SaveLegacyImportAsync(new() { Decision = LegacyImportRecord.Declined, UserId = "someone-else", UserDb = "workspace-a" }));
        Assert.False(await data.SaveLegacyImportAsync(new() { Decision = LegacyImportRecord.Declined, UserId = UserId, UserDb = "workspace-b" }));
        Assert.Equal(LegacyImportRecord.InProgress, (await data.GetLegacyImportAsync())!.Decision);

        Assert.True(await data.SaveLegacyImportAsync(new() { Decision = LegacyImportRecord.Declined, UserId = UserId, UserDb = "workspace-a" }));
        Assert.Equal(LegacyImportRecord.Declined, (await data.GetLegacyImportAsync())!.Decision);
        Assert.False(await data.SaveLegacyImportAsync(new() { Decision = LegacyImportRecord.Imported, UserId = UserId, UserDb = "workspace-a" }));
    }

    [Fact]
    public async Task The_legacy_import_choice_can_be_read_and_written()
    {
        var data = NewData();
        Assert.Null(await data.GetLegacyImportAsync());

        await data.SaveLegacyImportAsync(new LegacyImportRecord { Decision = LegacyImportRecord.Declined, UserId = UserId });

        var record = await NewData().GetLegacyImportAsync();
        Assert.Equal(LegacyImportRecord.Declined, record!.Decision);
        Assert.Equal(UserId, record.UserId);
        Assert.NotNull(record.AtUtc);
    }

    [Fact]
    public async Task Team_records_live_in_the_shared_database_whichever_user_is_selected()
    {
        await WithActiveEngineAsync();
        await NewData().SaveSignInAsync(EngineId, UserId, "alice", Token);
        var data = NewData();
        await data.InitializeAsync();

        await data.RememberTeamModeAsync(EngineId, teamMode: true);

        Assert.Equal(1, _db.Count(StoreNames.SharedDatabase, StoreNames.TeamAuth));
        Assert.Equal(0, _db.Count(ExpectedDatabase(EngineId, UserId), StoreNames.TeamAuth));
    }

    /// <summary>The in-memory wrapper, recording each aad it wrapped for.</summary>
    private sealed class RecordingCrypto : IWebCryptoWrapper
    {
        private readonly InMemoryWebCryptoWrapper _inner = new();

        public List<string> WrappedAads { get; } = new();

        public bool SecureStorage { get; set; } = true;

        public bool FailUnwrap { get; set; }

        public Task<WrappedSecret> WrapAsync(string plaintext, string aadString)
        {
            WrappedAads.Add(aadString);
            return _inner.WrapAsync(plaintext, aadString);
        }

        public Task<string> UnwrapAsync(WrappedSecret wrapped) =>
            FailUnwrap ? throw new InvalidOperationException("OperationError") : _inner.UnwrapAsync(wrapped);

        public Task<string> Sha256HexAsync(string text) => _inner.Sha256HexAsync(text);

        public Task<bool> IsSecureStorageAvailableAsync() => Task.FromResult(SecureStorage);
    }
}
