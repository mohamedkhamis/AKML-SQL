using AkmlSql.Web.Services;
using Microsoft.JSInterop;

namespace AkmlSql.Web.Tests.Team;

/// <summary>
/// UI test 2026-12-29, FS-1: a browser whose storage is full. While <see cref="Refusal"/> is set every write fails with that
/// message; deleting still works, as in a real browser, unless <see cref="RefusesDeletes"/> is set too.
/// </summary>
internal sealed class FullBrowserAdapter(InMemoryIndexedDbAdapter inner) : IIndexedDbAdapter
{
    public const string Quota = "QuotaExceededError: Encountered full disk while committing transaction.";

    public string? Refusal { get; set; }
    public bool RefusesDeletes { get; set; }

    private void Write()
    {
        if (Refusal != null) throw new JSException(Refusal);
    }

    private void Remove()
    {
        if (RefusesDeletes) Write();
    }

    public Task<string?> GetAsync(string store, string key) => inner.GetAsync(store, key);
    public Task SetAsync(string store, string key, string valueJson) { Write(); return inner.SetAsync(store, key, valueJson); }
    public Task<bool> AddAsync(string store, string key, string valueJson) { Write(); return inner.AddAsync(store, key, valueJson); }
    public Task DeleteAsync(string store, string key) { Remove(); return inner.DeleteAsync(store, key); }
    public Task<IReadOnlyList<KeyValuePair<string, string>>> ListAsync(string store) => inner.ListAsync(store);
    public Task ClearAsync(string store) { Remove(); return inner.ClearAsync(store); }

    public Task<bool> CompareExchangeAsync(string store, string key, string? expected, string? replacement)
    {
        if (replacement == null) Remove();
        else Write();
        return inner.CompareExchangeAsync(store, key, expected, replacement);
    }

    // The tab's own storage and the names of the databases take no room.
    public string? SelectedUserDatabase => inner.SelectedUserDatabase;
    public Task SelectUserDatabaseAsync(string? name) => inner.SelectUserDatabaseAsync(name);
    public Task<bool> IsTabSignedOutAsync() => inner.IsTabSignedOutAsync();
    public Task SetTabSignedOutAsync(bool signedOut) => inner.SetTabSignedOutAsync(signedOut);
    public Task MarkTeamModeEndedAsync(TeamModeEnd end) => inner.MarkTeamModeEndedAsync(end);
    public Task<TeamModeEnd> TakeTeamModeEndedAsync() => inner.TakeTeamModeEndedAsync();
    public Task<bool> DeleteUserDatabaseAsync(string name, string? username = null) => inner.DeleteUserDatabaseAsync(name, username);
    public Task<IReadOnlyList<UnremovedData>> UnremovedDataAsync() => inner.UnremovedDataAsync();
    public Task<bool> RemoveUnremovedAsync(string name) => inner.RemoveUnremovedAsync(name);
    public Task KeepUserDatabaseAsync(string name) => inner.KeepUserDatabaseAsync(name);
    public Task<bool> FinishRemovalAsync(string name) => inner.FinishRemovalAsync(name);
}
