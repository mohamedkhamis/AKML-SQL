using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using AkmlSql.Core.Ipc.Messages;
using AkmlSql.Core.Text;

namespace AkmlSql.Engine.Team.Content;

/// <summary>
/// The account's bounded settings document. The server owns its timestamp; the last successful writer wins, per setting when
/// the save says what changed (UI test 2026-12-29, ST-1) and for the whole document when it does not (an older page).
/// </summary>
public sealed class PreferenceStore(TeamStore store)
{
    public const int MaxBytes = 1_048_576;
    public PreferencesResponse Get(string userId, string key = PreferenceKeys.Settings)
    {
        if (key != PreferenceKeys.Settings) return new() { Ok = false };
        using var connection = store.Open(); using var command = connection.CreateCommand();
        command.CommandText = "SELECT json,updated_utc FROM preferences WHERE user_id=$user AND key=$key";
        command.Parameters.AddWithValue("$user", userId); command.Parameters.AddWithValue("$key", key);
        using var reader = command.ExecuteReader();
        return reader.Read() ? new() { Ok = true, Json = reader.GetString(0), UpdatedUtc = TeamStore.ParseIso(reader.GetString(1)) } : new() { Ok = true };
    }
    /// <param name="json">The browser's whole document: stored when there is no <paramref name="patch"/> or no document to put it into.</param>
    /// <param name="patch">The settings that changed, a JSON merge patch over the document's <c>sections</c>.</param>
    public PreferencesResponse Set(string userId, string key, string? json, string? patch = null)
    {
        if (key != PreferenceKeys.Settings || json == null || Encoding.UTF8.GetByteCount(json) > MaxBytes) return Rejected(userId);
        try { using var parsed = JsonDocument.Parse(json); if (parsed.RootElement.ValueKind != JsonValueKind.Object) return Rejected(userId); }
        catch (JsonException) { return Rejected(userId); }
        JsonObject? changes = null;
        if (patch != null && (Encoding.UTF8.GetByteCount(patch) > MaxBytes || (changes = ParseObject(patch)) == null)) return Rejected(userId);
        using var connection = store.Open(); using var tx = connection.BeginTransaction();
        using var command = connection.CreateCommand(); command.Transaction = tx;
        // A monotonic version also distinguishes two saves within one clock tick.
        command.CommandText = "SELECT json,updated_utc FROM preferences WHERE user_id=$user AND key=$key";
        command.Parameters.AddWithValue("$user", userId); command.Parameters.AddWithValue("$key", key);
        string? stored = null; DateTimeOffset? existing = null;
        using (var reader = command.ExecuteReader())
            if (reader.Read()) { stored = reader.GetString(0); existing = TeamStore.ParseIso(reader.GetString(1)); }
        // Read and written in one write transaction: of two browsers saving at once, neither loses its change.
        if (changes != null && stored != null && ParseObject(stored) is { } document && document["sections"] is JsonObject sections)
        {
            JsonMergePatch.Apply(sections, changes);
            json = document.ToJsonString();
            if (Encoding.UTF8.GetByteCount(json) > MaxBytes) { tx.Rollback(); return Rejected(userId); }
        }
        var now = store.Now().ToUniversalTime();
        if (existing >= now) now = existing.Value.AddTicks(1);
        command.CommandText = "INSERT INTO preferences(user_id,key,json,updated_utc) VALUES($user,$key,$json,$at) ON CONFLICT(user_id,key) DO UPDATE SET json=excluded.json,updated_utc=excluded.updated_utc";
        command.Parameters.AddWithValue("$json", json); command.Parameters.AddWithValue("$at", TeamStore.Iso(now));
        command.ExecuteNonQuery();
        tx.Commit();
        return new() { Ok = true, Json = json, UpdatedUtc = now };
    }
    private static readonly JsonDocumentOptions NoDuplicates = new() { AllowDuplicateProperties = false };
    private static JsonObject? ParseObject(string json)
    {
        try { return JsonNode.Parse(json, documentOptions: NoDuplicates) as JsonObject; }
        catch (JsonException) { return null; }
    }
    private PreferencesResponse Rejected(string userId) { var result = Get(userId); result.Ok = false; return result; }
    internal void Remove(string userId)
    {
        using var connection = store.Open(); using var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM preferences WHERE user_id=$user"; command.Parameters.AddWithValue("$user", userId); command.ExecuteNonQuery();
    }
}
