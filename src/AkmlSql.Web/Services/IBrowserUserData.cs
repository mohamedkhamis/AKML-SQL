using System;
using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.Tasks;
using Microsoft.JSInterop;

namespace AkmlSql.Web.Services;

/// <summary>
/// Spec 048 (T037, research R19, data-model §6): which browser database this page uses, and the Team sign-in it remembers
/// per engine. Chosen once at start-up (<see cref="InitializeAsync"/>, before anything else reads a store): with a Team
/// sign-in for the active engine the user stores live in <c>AkmlSqlWeb.u.{h}</c>; otherwise — always while Team mode was
/// never on — in <c>AkmlSqlWeb</c>, as before. A change of account reloads the page, so the choice never changes while it runs.
/// The session token is stored wrapped by the browser's non-extractable key, never as text.
/// </summary>
public interface IBrowserUserData
{
    /// <summary>The engine record that was active at start-up; null when none was.</summary>
    string? ActiveEngineId { get; }

    /// <summary>The active engine's Team record at start-up (or as since changed by this page); null when it has none.</summary>
    TeamAuthRecord? Current { get; }

    /// <summary>The selected user database, or null for <c>AkmlSqlWeb</c>.</summary>
    string? UserDatabase { get; }

    Task InitializeAsync();

    Task<TeamAuthRecord?> GetRecordAsync(string engineId);

    /// <summary>The session token for the account whose database this page selected, or null if sign-in is required.</summary>
    Task<string?> GetSessionTokenAsync(string? engineId = null);

    /// <summary>
    /// Review R41: whether a sign-in survives the reload that follows it, which needs the token stored wrapped. False on a
    /// page that is not a secure context (plain HTTP by a name other than localhost): there the token lives in memory only.
    /// </summary>
    Task<bool> CanKeepSignInAsync() => Task.FromResult(true);

    /// <summary>Remembers a successful sign-in; the page reloads afterwards, which selects the user's database.</summary>
    Task SaveSignInAsync(string engineId, string userId, string username, string token, bool firstSignIn = false);

    /// <summary>
    /// Forgets the token (sign-out, or a session the engine ended); the user name is kept to prefill the next sign-in. A
    /// record that another account signed in to since this page started (another tab) is left as it is (review R16).
    /// </summary>
    Task ClearSignInAsync(string? engineId = null);

    /// <summary>
    /// UI test 2026-12-29, SI-3: the engine's record was removed from this browser. Its token goes with it, so adding the engine
    /// again asks for a sign-in; which account signed in and where its data is stays, and this page keeps its session.
    /// </summary>
    Task ForgetSignInAsync(string engineId) => Task.CompletedTask;

    /// <summary>
    /// "Remove this browser's data": deletes the database this page uses (its user's) and, while the record is still that
    /// user's, the user fields of the record. Another account's database and sign-in are never touched (review R16). The
    /// record is cleared first: another tab of this user starts again when it hears of the removal (review R45). A record that
    /// cannot be changed, because the browser's storage is full, does not keep the data (UI test 2026-12-29, FS-1).
    /// </summary>
    Task RemoveThisBrowsersDataAsync();

    /// <summary>
    /// UI test 2026-12-29, FS-1: data that somebody asked to remove from this browser and that is, or may be, still here. Until it
    /// is gone, or its owner signs in again, the sign-in page says so. Null when there is none.
    /// </summary>
    Task<UnremovedData?> UnremovedDataAsync() => Task.FromResult<UnremovedData?>(null);

    /// <summary>FS-1: removes it now. False when it is still not known to be gone, or when its owner signed in again meanwhile.</summary>
    Task<bool> RemoveUnremovedDataAsync(UnremovedData data) => Task.FromResult(false);

    /// <summary>FS-1: before this account signs in here again, its data that was to be removed goes. False while another window of the
    /// browser holds it: the page that opens next would wait for that window without a word.</summary>
    Task<bool> FinishRemovalAsync(string engineId, string userId) => Task.FromResult(true);

    /// <summary>Remembers whether <paramref name="engineId"/> runs Team mode (from each handshake).</summary>
    Task RememberTeamModeAsync(string engineId, bool teamMode);

    /// <summary>
    /// UI test 2026-12-29, SI-22, SI-23: told once, on the page that opens after Team mode was turned off under a page of this
    /// tab: a signed-in person's query tabs are out of reach now, and a sign-in page is gone. The new page says so.
    /// </summary>
    Task<TeamModeEnd> TakeTeamModeEndedAsync() => Task.FromResult(TeamModeEnd.None);

    Task<LegacyImportRecord?> GetLegacyImportAsync();

    Task<bool> SaveLegacyImportAsync(LegacyImportRecord record);

    /// <summary>
    /// UI test 2026-12-29, SI-13: the engine refused the remembered session. Forgets it as <see cref="ClearSignInAsync"/> does, and
    /// keeps why it ended (<paramref name="reason"/>, the engine's words) for the sign-in page until somebody signs in here: the
    /// engine can say so only while the token is there to ask about.
    /// </summary>
    Task ForgetEndedSessionAsync(string engineId, string? reason) => ClearSignInAsync(engineId);

    /// <summary>
    /// UI test 2026-12-29, CD-2: who signed in to <paramref name="engineId"/> in another tab of this browser since this page read
    /// the record; null when nobody did. A sign-in this page knew counts for nothing: it was refused here, or left on purpose.
    /// </summary>
    Task<string?> SignedInElsewhereAsync(string engineId) => Task.FromResult<string?>(null);

    /// <summary>CD-2: from its next start on this tab uses the sign-in <see cref="SignedInElsewhereAsync"/> told of. The page reloads afterwards.</summary>
    Task UseSignInElsewhereAsync() => Task.CompletedTask;

    /// <summary>CD-2: calls <paramref name="look"/> when that answer may be another one, until disposed.</summary>
    Task<IAsyncDisposable?> WatchSignInsAsync(Func<Task> look) => Task.FromResult<IAsyncDisposable?>(null);

    /// <summary>Spec 048 (web-ui.md §1): whether the first-sign-in notice is still to be shown for the active engine.</summary>
    Task SetFirstSignInNoticeAsync(string engineId, bool show) => Task.CompletedTask;
}

/// <summary>Spec 048 (data-model §6): <c>teamAuth/engine:{engineId}</c>.</summary>
public sealed class TeamAuthRecord
{
    [JsonPropertyName("teamMode")] public bool TeamMode { get; set; }

    /// <summary>The session token, wrapped with aad <c>akmlsql.teamtoken.{engineId}</c>; null when signed out.</summary>
    [JsonPropertyName("wrappedToken")] public WrappedSecret? WrappedToken { get; set; }

    [JsonPropertyName("userId")] public string? UserId { get; set; }

    [JsonPropertyName("username")] public string? Username { get; set; }

    [JsonPropertyName("userDb")] public string? UserDb { get; set; }

    [JsonPropertyName("lastSeenUtc")] public DateTimeOffset? LastSeenUtc { get; set; }

    /// <summary>
    /// UI test 2026-12-29, SI-12: Team mode went on while this browser was in use without it, and nobody signed in here since.
    /// The sign-in page then says why it is shown.
    /// </summary>
    [JsonPropertyName("teamModeTurnedOn")] public bool TeamModeTurnedOn { get; set; }

    /// <summary>SI-13: why the last session here ended, in the engine's words, when the engine ended it; null after a sign-out or a sign-in.</summary>
    [JsonPropertyName("endedReason")] public string? EndedReason { get; set; }

    /// <summary>The first sign-in's notice ("Administrators can view …") is still to be shown once.</summary>
    [JsonPropertyName("firstSignInNotice")] public bool FirstSignInNotice { get; set; }
}

/// <summary>Spec 048 (data-model §6): <c>teamAuth/legacyImport</c> — whether this browser's single-user data was imported.</summary>
public sealed class LegacyImportRecord
{
    public const string InProgress = "importing";
    public const string Imported = "imported";
    public const string Declined = "declined";

    [JsonPropertyName("decision")] public string Decision { get; set; } = Declined;

    [JsonPropertyName("userId")] public string? UserId { get; set; }

    [JsonPropertyName("userDb")] public string? UserDb { get; set; }

    public bool IsPendingFor(string? userId, string? userDb) => Decision == InProgress && UserId == userId && UserDb == userDb;

    [JsonPropertyName("atUtc")] public DateTimeOffset? AtUtc { get; set; }
}

public sealed class BrowserUserData : IBrowserUserData
{
    private const string LegacyImportKey = "legacyImport";

    private readonly IIndexedDbAdapter _db;
    private readonly IConnectionStore _connections;
    private readonly IWebCryptoWrapper _crypto;
    private readonly Func<DateTimeOffset> _clock;

    // A token that could not be stored wrapped (no secure context) lives for this page only.
    private readonly ConcurrentDictionary<string, (string UserId, string Token)> _memoryTokens = new(StringComparer.Ordinal);

    private readonly ConcurrentDictionary<string, WrappedSecret> _pageSessions = new(StringComparer.Ordinal);

    // CD-2: the stored token this page read last, also one it does not use (the tab signed out while another is signed in).
    private readonly ConcurrentDictionary<string, WrappedSecret> _known = new(StringComparer.Ordinal);

    public BrowserUserData(IIndexedDbAdapter db, IConnectionStore connections, IWebCryptoWrapper crypto, Func<DateTimeOffset>? clock = null)
    {
        _db = db ?? throw new ArgumentNullException(nameof(db));
        _connections = connections ?? throw new ArgumentNullException(nameof(connections));
        _crypto = crypto ?? throw new ArgumentNullException(nameof(crypto));
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
    }

    public string? ActiveEngineId { get; private set; }

    public TeamAuthRecord? Current { get; private set; }

    public string? UserDatabase => _db.SelectedUserDatabase;

    /// <summary><c>AkmlSqlWeb.u.</c> and the first 16 hex digits of SHA-256(engine record id + "/" + user id).</summary>
    public static string UserDatabaseFor(string engineId, string userId)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(engineId + "/" + userId));
        return "AkmlSqlWeb.u." + Convert.ToHexString(hash, 0, 8).ToLowerInvariant();
    }

    private static string KeyOf(string engineId) => "engine:" + engineId;

    private static string AadOf(string engineId) => "akmlsql.teamtoken." + engineId;

    public async Task InitializeAsync()
    {
        try
        {
            ActiveEngineId = await _connections.GetActiveIdAsync().ConfigureAwait(false);
            Current = string.IsNullOrEmpty(ActiveEngineId) ? null : await GetRecordAsync(ActiveEngineId!).ConfigureAwait(false);
            if (Current == null && await UsedWithoutTeamModeAsync(ActiveEngineId).ConfigureAwait(false)) Current = new TeamAuthRecord();
        }
        catch (Exception ex)
        {
            // Storage that cannot be read leaves the page on the shared database: the sign-in page still works.
            Console.Error.WriteLine("[BrowserUserData] could not read the Team record: " + ex.Message);
            Current = null;
        }

        if (Current?.WrappedToken is { } known) _known[ActiveEngineId!] = known;
        var userDb = Current is { TeamMode: true, UserId: { Length: > 0 } userId } && ActiveEngineId != null
            && !await _db.IsTabSignedOutAsync().ConfigureAwait(false)
            ? UserDatabaseFor(ActiveEngineId, userId)
            : null;
        if (userDb != null && Current?.WrappedToken is { } wrapped) _pageSessions[ActiveEngineId!] = wrapped;
        await _db.SelectUserDatabaseAsync(userDb).ConfigureAwait(false);
    }

    /// <summary>
    /// UI test 2026-12-29, SI-12: for an engine without a Team record. A version from before Team mode left its connection and no
    /// record, so the browser did use that engine, and without Team mode.
    /// </summary>
    private async Task<bool> UsedWithoutTeamModeAsync(string? engineId) =>
        !string.IsNullOrEmpty(engineId) && (await _connections.GetAsync(engineId).ConfigureAwait(false))?.LastConnectedAt != null
        // FS-1: a tab that signed out was signed in; its record is gone when the browser had no room for a new one.
        && !(engineId == ActiveEngineId && await _db.IsTabSignedOutAsync().ConfigureAwait(false));

    public async Task<TeamAuthRecord?> GetRecordAsync(string engineId)
    {
        if (string.IsNullOrEmpty(engineId)) return null;
        var raw = await _db.GetAsync(StoreNames.TeamAuth, KeyOf(engineId)).ConfigureAwait(false);
        return ReadRecord(raw);
    }

    private static TeamAuthRecord? ReadRecord(string? raw)
    {
        if (string.IsNullOrEmpty(raw)) return null;
        try
        {
            return JsonSerializer.Deserialize<TeamAuthRecord>(raw!);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public async Task<string?> GetSessionTokenAsync(string? engineId = null)
    {
        engineId ??= ActiveEngineId;
        if (string.IsNullOrEmpty(engineId)) return null;
        var selected = UserDatabase;
        if (selected == null) return null;
        if (_memoryTokens.TryGetValue(engineId!, out var inMemory))
            return selected == UserDatabaseFor(engineId, inMemory.UserId) ? inMemory.Token : null;

        var record = await GetRecordAsync(engineId!).ConfigureAwait(false);
        // Another tab can replace the engine record. Bind the token from this read to this page's database.
        if (record?.WrappedToken is not { } wrapped || string.IsNullOrEmpty(record.UserId) ||
            selected != UserDatabaseFor(engineId, record.UserId)) return null;
        _known[engineId!] = wrapped;
        try
        {
            var token = await _crypto.UnwrapAsync(wrapped).ConfigureAwait(false);
            _pageSessions[engineId!] = wrapped;
            return token;
        }
        catch (Exception)
        {
            // The browser's key changed (site data partly cleared) or the record was tampered with: sign in again.
            return null;
        }
    }

    public Task<bool> CanKeepSignInAsync() => _crypto.IsSecureStorageAvailableAsync();

    public async Task SaveSignInAsync(string engineId, string userId, string username, string token, bool firstSignIn = false)
    {
        if (string.IsNullOrEmpty(engineId)) throw new ArgumentException("An engine id is required.", nameof(engineId));
        if (string.IsNullOrEmpty(userId)) throw new ArgumentException("A user id is required.", nameof(userId));
        if (string.IsNullOrEmpty(token)) throw new ArgumentException("A token is required.", nameof(token));

        WrappedSecret? wrapped = null;
        if (await _crypto.IsSecureStorageAvailableAsync().ConfigureAwait(false))
        {
            wrapped = await _crypto.WrapAsync(token, AadOf(engineId)).ConfigureAwait(false);
            _memoryTokens.TryRemove(engineId, out _);
        }
        else
        {
            _memoryTokens[engineId] = (userId, token);
        }

        await UpdateRecordAsync(engineId, record =>
        {
            record ??= new TeamAuthRecord();
            record.FirstSignInNotice = firstSignIn || (record.UserId == userId && record.FirstSignInNotice);
            record.TeamMode = true;
            record.TeamModeTurnedOn = false;
            record.EndedReason = null;
            record.WrappedToken = wrapped;
            record.UserId = userId;
            record.Username = username;
            record.UserDb = UserDatabaseFor(engineId, userId);
            record.LastSeenUtc = _clock();
            return record;
        }).ConfigureAwait(false);
        if (wrapped != null) _known[engineId] = _pageSessions[engineId] = wrapped;
        else _pageSessions.TryRemove(engineId, out _);
        await _db.SetTabSignedOutAsync(false).ConfigureAwait(false);
        await _db.KeepUserDatabaseAsync(UserDatabaseFor(engineId, userId)).ConfigureAwait(false);
        await _db.TakeTeamModeEndedAsync().ConfigureAwait(false);   // Team mode is on again: nothing left to say
        await _db.AnnounceSignInAsync().ConfigureAwait(false);
    }

    public async Task<string?> SignedInElsewhereAsync(string engineId) =>
        await GetRecordAsync(engineId).ConfigureAwait(false) is { TeamMode: true, WrappedToken: { } stored, UserId.Length: > 0, Username: { Length: > 0 } name }
        && !(_known.TryGetValue(engineId, out var known) && Same(stored, known)) ? name : null;

    public async Task UseSignInElsewhereAsync()
    {
        await _db.SetTabSignedOutAsync(false).ConfigureAwait(false);
        await _db.TakeTeamModeEndedAsync().ConfigureAwait(false);
    }

    public Task<IAsyncDisposable?> WatchSignInsAsync(Func<Task> look) => _db.WatchSignInsAsync(look);

    private static bool Same(WrappedSecret a, WrappedSecret b) =>
        a.Iv.AsSpan().SequenceEqual(b.Iv) && a.Ciphertext.AsSpan().SequenceEqual(b.Ciphertext);

    public Task ClearSignInAsync(string? engineId = null) => ClearSignInAsync(engineId, null, orDelete: true);

    // The engine refused this session already: a record that a full browser cannot change does no harm, and it knows the username.
    public Task ForgetEndedSessionAsync(string engineId, string? reason) => ClearSignInAsync(engineId, reason, orDelete: false);

    private async Task ClearSignInAsync(string? engineId, string? endedReason, bool orDelete)
    {
        engineId ??= ActiveEngineId;
        WrappedSecret? expected = null;
        if (!string.IsNullOrEmpty(engineId))
        {
            _pageSessions.TryRemove(engineId, out expected);
            _memoryTokens.TryRemove(engineId, out _);
        }
        try { await _db.SetTabSignedOutAsync(true).ConfigureAwait(false); }
        catch (JSException) { /* FS-1: the record is changed all the same, and says it too */ }
        if (expected == null || string.IsNullOrEmpty(engineId)) return;
        await UpdateRecordAsync(engineId!, record =>
        {
            if (record?.WrappedToken is not { } stored || NamesAnotherAccount(engineId!, record) || !Same(stored, expected)) return null;
            record.WrappedToken = null;
            record.EndedReason = endedReason;
            return record;
        }, orDelete).ConfigureAwait(false);
        await _db.AnnounceSignInAsync().ConfigureAwait(false);
    }

    public async Task ForgetSignInAsync(string engineId)
    {
        if (string.IsNullOrEmpty(engineId)) return;
        _pageSessions.TryRemove(engineId, out _);
        _memoryTokens.TryRemove(engineId, out _);
        await UpdateRecordAsync(engineId, record =>
        {
            if (record?.WrappedToken == null) return null;
            record.WrappedToken = null;
            return record;
        }, orDelete: true).ConfigureAwait(false);
    }

    public async Task RemoveThisBrowsersDataAsync()
    {
        // Review R16: the database this page uses, chosen at start-up; never the record's, which names whoever signed in
        // last from any tab of this browser.
        var userDb = _db.SelectedUserDatabase;

        // Review R45: the record first, the database after it. Another tab of this user starts again the moment it hears
        // of the removal, and a record that still named the user would make that start select, and so create again, the
        // database being deleted.
        var username = Current is { } mine && string.Equals(mine.UserDb, userDb, StringComparison.Ordinal) ? mine.Username : null;
        // FS-1: with a full storage the record may not be changed. That must not keep the data, which is what takes the space.
        var forgotten = await ForgetUserAsync(userDb).ConfigureAwait(false);
        try
        {
            if (StoreNames.IsUserDatabaseName(userDb)) await _db.DeleteUserDatabaseAsync(userDb!, username).ConfigureAwait(false);
        }
        finally
        {
            if (!forgotten) await ForgetUserAsync(userDb).ConfigureAwait(false);
        }
    }

    /// <summary>The user fields of the active engine's record, while it is still the one of <paramref name="userDb"/>. False when the browser refused.</summary>
    private async Task<bool> ForgetUserAsync(string? userDb)
    {
        if (ActiveEngineId is not { Length: > 0 } engineId) return true;
        _memoryTokens.TryRemove(engineId, out _);
        try
        {
            await UpdateRecordAsync(engineId, record =>
            {
                if (record == null || !string.Equals(record.UserDb, userDb, StringComparison.Ordinal)) return null;
                record.WrappedToken = null;
                record.UserId = null;
                record.Username = null;
                record.UserDb = null;
                record.EndedReason = null;
                return record;
            }, orDelete: true).ConfigureAwait(false);
            return true;
        }
        catch (JSException ex)
        {
            Console.WriteLine("[BrowserUserData] could not forget the sign-in: " + ex.Message);   // the error stream shows the red bar
            return false;
        }
    }

    public async Task<UnremovedData?> UnremovedDataAsync() =>
        (await _db.UnremovedDataAsync().ConfigureAwait(false)) is { Count: > 0 } left ? left[0] : null;

    public Task<bool> RemoveUnremovedDataAsync(UnremovedData data) => _db.RemoveUnremovedAsync(data.Database);

    public Task<bool> FinishRemovalAsync(string engineId, string userId) => _db.FinishRemovalAsync(UserDatabaseFor(engineId, userId));

    /// <summary>
    /// Review R16: the record is one per engine and names whoever signed in last from any tab of this browser, while this
    /// page keeps the database it chose at start-up. True when the active engine's record now belongs to another account
    /// than this page's, so signing out here must not touch it.
    /// </summary>
    private bool NamesAnotherAccount(string engineId, TeamAuthRecord record) =>
        string.Equals(engineId, ActiveEngineId, StringComparison.Ordinal)
        && _db.SelectedUserDatabase is { Length: > 0 } mine
        && record.UserDb is { Length: > 0 } theirs
        && !string.Equals(mine, theirs, StringComparison.Ordinal);

    public async Task RememberTeamModeAsync(string engineId, bool teamMode)
    {
        if (string.IsNullOrEmpty(engineId)) return;
        var usedWithout = await UsedWithoutTeamModeAsync(engineId).ConfigureAwait(false);
        if (!teamMode && engineId == ActiveEngineId && Current?.TeamMode == true)
            await _db.MarkTeamModeEndedAsync(UserDatabase != null ? TeamModeEnd.SignedIn : TeamModeEnd.SignedOut).ConfigureAwait(false);
        await UpdateRecordAsync(engineId, record =>
        {
            record ??= new TeamAuthRecord { TeamMode = teamMode && !usedWithout };
            record.TeamModeTurnedOn = teamMode && (record.TeamModeTurnedOn || !record.TeamMode);
            record.TeamMode = teamMode;
            if (!teamMode) record.EndedReason = null;
            record.LastSeenUtc = _clock();
            return record;
        }, orDelete: !teamMode).ConfigureAwait(false);   // FS-1: left as it is, it would say at every start that Team mode is on
    }

    public async Task<TeamModeEnd> TakeTeamModeEndedAsync() =>
        UserDatabase == null && Current?.TeamMode != true ? await _db.TakeTeamModeEndedAsync().ConfigureAwait(false) : TeamModeEnd.None;

    public async Task SetFirstSignInNoticeAsync(string engineId, bool show)
    {
        if (string.IsNullOrEmpty(engineId)) return;
        var expectedUser = Current?.UserId;
        try
        {
            await UpdateRecordAsync(engineId, record =>
            {
                if (record == null || record.FirstSignInNotice == show || NamesAnotherAccount(engineId, record) ||
                    (engineId == ActiveEngineId && expectedUser != null && record.UserId != expectedUser)) return null;
                record.FirstSignInNotice = show;
                return record;
            }).ConfigureAwait(false);
        }
        catch (JSException) when (engineId == ActiveEngineId && Current != null)
        {
            Current.FirstSignInNotice = show;   // FS-1: read here all the same; a full browser shows it again at the next visit
        }
    }

    public async Task<LegacyImportRecord?> GetLegacyImportAsync()
    {
        var raw = await _db.GetAsync(StoreNames.TeamAuth, LegacyImportKey).ConfigureAwait(false);
        return ReadLegacyImport(raw);
    }

    private static LegacyImportRecord? ReadLegacyImport(string? raw)
    {
        if (string.IsNullOrEmpty(raw)) return null;
        try
        {
            return JsonSerializer.Deserialize<LegacyImportRecord>(raw!);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public async Task<bool> SaveLegacyImportAsync(LegacyImportRecord record)
    {
        if (record == null) throw new ArgumentNullException(nameof(record));
        record.AtUtc ??= _clock();
        var value = JsonSerializer.Serialize(record);
        while (true)
        {
            var raw = await _db.GetAsync(StoreNames.TeamAuth, LegacyImportKey).ConfigureAwait(false);
            var previous = ReadLegacyImport(raw);
            if (previous != null)
            {
                // UI test 2026-12-29, SI-4: "Don't import" after an import that stopped replaces the claim, but only the account's own.
                if (!previous.IsPendingFor(record.UserId, record.UserDb)) return false;
                if (record.Decision == LegacyImportRecord.InProgress) return true;
            }
            else if (record.Decision == LegacyImportRecord.Imported) return false;
            if (await _db.CompareExchangeAsync(StoreNames.TeamAuth, LegacyImportKey, raw, value).ConfigureAwait(false)) return true;
        }
    }

    /// <param name="orDelete">
    /// FS-1: the record must not stay as it is. A browser whose storage is full refuses every write and still deletes, so the
    /// record goes when it cannot be changed.
    /// </param>
    private async Task UpdateRecordAsync(string engineId, Func<TeamAuthRecord?, TeamAuthRecord?> update, bool orDelete = false)
    {
        var key = KeyOf(engineId);
        while (true)
        {
            var original = await _db.GetAsync(StoreNames.TeamAuth, key).ConfigureAwait(false);
            var record = update(ReadRecord(original));
            if (record == null) return;
            bool changed;
            try { changed = await _db.CompareExchangeAsync(StoreNames.TeamAuth, key, original, JsonSerializer.Serialize(record)).ConfigureAwait(false); }
            catch (JSException) when (orDelete && original != null)
            {
                changed = await _db.CompareExchangeAsync(StoreNames.TeamAuth, key, original, null).ConfigureAwait(false);
            }
            if (!changed) continue;
            if (string.Equals(engineId, ActiveEngineId, StringComparison.Ordinal)) Current = record;
            return;
        }
    }
}
