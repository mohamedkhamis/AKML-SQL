using System.Text;
using System.Text.Json;
using AkmlSql.Core.Ipc.Messages;

namespace AkmlSql.Engine.Team.Content;

/// <summary>The account's bounded settings document. The server owns its timestamp; the last successful writer wins.</summary>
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
    public PreferencesResponse Set(string userId, string key, string? json)
    {
        if (key != PreferenceKeys.Settings || json == null || Encoding.UTF8.GetByteCount(json) > MaxBytes) return Rejected(userId);
        try { using var parsed = JsonDocument.Parse(json); if (parsed.RootElement.ValueKind != JsonValueKind.Object) return Rejected(userId); }
        catch (JsonException) { return Rejected(userId); }
        using var connection = store.Open(); using var tx = connection.BeginTransaction();
        using var command = connection.CreateCommand(); command.Transaction = tx;
        // A monotonic version also distinguishes two saves within one clock tick.
        command.CommandText = "SELECT updated_utc FROM preferences WHERE user_id=$user AND key=$key";
        command.Parameters.AddWithValue("$user", userId); command.Parameters.AddWithValue("$key", key);
        var existing = TeamStore.ParseIso(command.ExecuteScalar());
        var now = store.Now().ToUniversalTime();
        if (existing >= now) now = existing.Value.AddTicks(1);
        command.CommandText = "INSERT INTO preferences(user_id,key,json,updated_utc) VALUES($user,$key,$json,$at) ON CONFLICT(user_id,key) DO UPDATE SET json=excluded.json,updated_utc=excluded.updated_utc";
        command.Parameters.AddWithValue("$json", json); command.Parameters.AddWithValue("$at", TeamStore.Iso(now));
        command.ExecuteNonQuery();
        tx.Commit();
        return new() { Ok = true, Json = json, UpdatedUtc = now };
    }
    private PreferencesResponse Rejected(string userId) { var result = Get(userId); result.Ok = false; return result; }
    internal void Remove(string userId)
    {
        using var connection = store.Open(); using var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM preferences WHERE user_id=$user"; command.Parameters.AddWithValue("$user", userId); command.ExecuteNonQuery();
    }
}
