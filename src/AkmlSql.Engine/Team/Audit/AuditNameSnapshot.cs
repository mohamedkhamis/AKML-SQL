using System.Text.Json;
using System.Text.Json.Nodes;
using AkmlSql.Core.Team;
using Microsoft.Data.Sqlite;

namespace AkmlSql.Engine.Team.Audit;

/// <summary>
/// UI test 2026-12-29, AD-5: writes the names beside the ids of an entry, as they are when it is written, so it can still be
/// read after a role, folder or saved query is gone: <c>targetName</c> (and the owner of a saved query), <c>name</c> in each
/// grant and <c>roleNames</c>. The ids stay; <see cref="AuditNames"/> reads both.
/// </summary>
internal static class AuditNameSnapshot
{
    /// <summary>How much of the names and of a list of grants an entry holds. Details above 64 KB are not stored at all.</summary>
    private enum Keep { Everything, AllIds, WhatDiffers, NoLists }

    /// <summary>
    /// The details to store, with as much in them as fits. The names of some hundred people go first, then the grants that did
    /// not change, then the lists; the name of what the entry is about and the reason of a refusal always stay.
    /// </summary>
    internal static string? Details(AuditEvent auditEvent, TeamStore store)
    {
        foreach (var keep in Enum.GetValues<Keep>())
        {
            var stored = AuditSanitizer.Details(Add(auditEvent.Details, auditEvent.Target, store, keep));
            if (stored != null || string.IsNullOrWhiteSpace(auditEvent.Details)) return stored;
        }
        return null;
    }

    /// <summary>The details with the names in them, or <paramref name="details"/> itself when the entry names nothing.</summary>
    private static string? Add(string? details, string? target, TeamStore store, Keep keep)
    {
        var (kind, id) = AuditNames.Split(target);
        if (kind == null) return details;
        try
        {
            if ((string.IsNullOrWhiteSpace(details) ? new JsonObject() : JsonNode.Parse(details)) is not JsonObject root) return details;
            if (keep == Keep.WhatDiffers) LeaveOutUnchanged(root);
            if (keep == Keep.NoLists)
            {
                var reason = Text(root, "reason");
                root = new JsonObject { ["omitted"] = true };
                if (reason != null) root["reason"] = reason;
            }
            using var team = store.Open();
            var names = new Dictionary<(string, string), string?>();
            string? Name(string type, string of)
            {
                if (!names.TryGetValue((type, of), out var name)) names[(type, of)] = name = Read(team, type, of);
                return name;
            }

            if (Name(kind, id) is { } targetName) root["targetName"] = targetName;
            if (kind == "query" && Value(team, "SELECT f.owner_user_id FROM queries q JOIN folders f ON f.id = q.folder_id WHERE q.id = $id", id) is { } owner)
            {
                root["targetOwnerId"] = owner;
                root["targetOwner"] = Name("user", owner);
            }
            if (keep != Keep.AllIds) Beside(root, Name);
            return root.Count == 0 ? details : root.ToJsonString();
        }
        catch (Exception ex) when (ex is JsonException or SqliteException)
        {
            // The entry matters more than its names.
            Serilog.Log.Warning("The names of an audit entry could not be read ({Type})", ex.GetType().Name);
            return details;
        }
    }

    /// <summary>A grant that is the same before and after goes out of both lists; <c>unchanged</c> says how many there were.</summary>
    private static void LeaveOutUnchanged(JsonObject root)
    {
        if (root["before"] is not JsonArray before || root["after"] is not JsonArray after) return;
        static string Grant(JsonNode? node) => node?.ToJsonString() ?? "null";
        var same = before.Select(Grant).Intersect(after.Select(Grant)).ToHashSet(StringComparer.Ordinal);
        root["unchanged"] = same.Count;
        foreach (var list in new[] { before, after })
            for (var i = list.Count - 1; i >= 0; i--)
                if (same.Contains(Grant(list[i]))) list.RemoveAt(i);
    }

    private static void Beside(JsonNode? node, Func<string, string, string?> name)
    {
        if (node is JsonArray list) { foreach (var item in list) Beside(item, name); return; }
        if (node is not JsonObject obj) return;
        foreach (var child in obj.Select(p => p.Value).ToArray()) Beside(child, name);
        if ((Text(obj, "type") ?? Text(obj, "PrincipalType")) is "user" or "role" && (Text(obj, "id") ?? Text(obj, "PrincipalId")) is { } id)
            obj["name"] = name((Text(obj, "type") ?? Text(obj, "PrincipalType"))!, id);
        if (obj["roles"] is JsonArray roles && roles.Count > 0 && roles.All(r => r is JsonValue v && v.TryGetValue<string>(out _)))
            obj["roleNames"] = new JsonArray(roles.Select(r => (JsonNode?)name("role", r!.GetValue<string>())).ToArray());
    }

    private static string? Text(JsonObject obj, string property) => obj[property] is JsonValue v && v.TryGetValue<string>(out var text) ? text : null;

    private static string? Read(SqliteConnection team, string type, string id)
    {
        if (type != "user")
            return type switch
            {
                "role" => Value(team, "SELECT name FROM roles WHERE id = $id", id),
                "connection" => Value(team, "SELECT name FROM shared_connections WHERE id = $id", id),
                "folder" => Value(team, "SELECT name FROM folders WHERE id = $id", id),
                "query" => Value(team, "SELECT name FROM queries WHERE id = $id", id),
                _ => null,
            };
        using var cmd = team.CreateCommand();
        cmd.CommandText = "SELECT username, display_name, status FROM users WHERE id = $id";
        cmd.Parameters.AddWithValue("$id", id);
        using var reader = cmd.ExecuteReader();
        return reader.Read() ? AuditNames.Person(reader.GetString(0), reader.GetString(1), reader.GetString(2) == AkmlSql.Core.Ipc.Messages.UserStatuses.Deleted) : null;
    }

    private static string? Value(SqliteConnection team, string sql, string id)
    {
        using var cmd = team.CreateCommand();
        cmd.CommandText = sql;
        cmd.Parameters.AddWithValue("$id", id);
        return cmd.ExecuteScalar() as string;
    }
}
