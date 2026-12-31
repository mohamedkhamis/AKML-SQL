using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using AkmlSql.Core.Ipc.Messages;

namespace AkmlSql.Core.Team
{
    /// <summary>One change an audit entry records about a person or a role: "Added" "Amal Analyst (analyst)" "read only".</summary>
    public sealed class AuditChange
    {
        public AuditChange(string kind, string name, string? detail = null)
        {
            Kind = kind;
            Name = name;
            Detail = detail;
        }

        public string Kind { get; }

        public string Name { get; }

        public string? Detail { get; }

        public override string ToString() => Kind + ": " + Name + (Detail == null ? string.Empty : ", " + Detail);
    }

    /// <summary>
    /// UI test 2026-12-29, AD-5: whom and what an audit entry is about, by name. An entry stores ids. The Directory gives the
    /// name of a person or role as it is now; for one that is gone, and for folders and saved queries, which the Directory does
    /// not hold, there is the name the engine wrote into the entry. An id nothing names is shown as it is.
    /// </summary>
    public sealed class AuditNames
    {
        private readonly Dictionary<string, DirectoryUserDto> _users;
        private readonly Dictionary<string, string> _roles;

        public AuditNames(IEnumerable<DirectoryUserDto>? users, IEnumerable<RoleDto>? roles)
        {
            _users = (users ?? Array.Empty<DirectoryUserDto>()).GroupBy(u => u.Id, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
            _roles = (roles ?? Array.Empty<RoleDto>()).GroupBy(r => r.Id, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First().Name, StringComparer.Ordinal);
        }

        /// <summary>How a person is named in lists: "Nora Newbie (newbie)", or "newbie (deleted account)".</summary>
        public static string Person(string username, string? displayName, bool isDeleted) =>
            isDeleted ? username + " (deleted account)" : string.IsNullOrWhiteSpace(displayName) ? username : displayName + " (" + username + ")";

        public static string Person(DirectoryUserDto user) => Person(user.Username, user.DisplayName, user.IsDeleted);

        /// <summary>The person, role, connection, folder or saved query the entry is about; null when nothing names it.</summary>
        public string? Target(AuditEntryDto entry)
        {
            var (kind, id) = Split(entry.Target);
            if (kind == null || id.Length == 0) return null;
            if (kind == PrincipalTypes.Role && entry.Event == "role.created" && entry.Outcome == "refused")
            {
                // UI test 2026-12-29, AD-21: no role was made, so this is the name that was typed, or the role that was to be copied.
                using (var refused = Parse(entry.Details))
                    if (refused == null || Text(refused.RootElement, "copiedFrom") != id) return id;
                return "Copy of " + (_roles.TryGetValue(id, out var source) ? source : id);
            }
            if (kind == PrincipalTypes.User && _users.TryGetValue(id, out var user)) return Person(user);
            if (kind == PrincipalTypes.Role && _roles.TryGetValue(id, out var role)) return role;
            using (var document = Parse(entry.Details))
            {
                var written = document == null ? null : Text(document.RootElement, "targetName")
                    ?? NameIn(document.RootElement, "after") ?? NameIn(document.RootElement, "before");
                return written ?? (kind == "connection" && !string.IsNullOrWhiteSpace(entry.ConnectionName) ? entry.ConnectionName : null);
            }
        }

        /// <summary>Whose saved query was opened; null for every other entry.</summary>
        public string? TargetOwner(AuditEntryDto entry)
        {
            using (var document = Parse(entry.Details))
            {
                if (document == null) return null;
                return Text(document.RootElement, "targetOwnerId") is { } id && _users.TryGetValue(id, out var user)
                    ? Person(user) : Text(document.RootElement, "targetOwner");
            }
        }

        /// <summary>
        /// Who was given or lost access to a connection or folder, and which roles a person was given or lost. The engine stores
        /// no lists that are too long for an entry (<c>omitted</c>): then that is said, instead of nothing.
        /// </summary>
        public IReadOnlyList<AuditChange> Changes(AuditEntryDto entry)
        {
            var isGrants = entry.Event == "connection.grants_changed" || entry.Event == "folder.grants_changed";
            if (!isGrants && entry.Event != "user.created" && entry.Event != "user.updated") return Array.Empty<AuditChange>();
            using (var document = Parse(entry.Details))
            {
                if (document == null) return Array.Empty<AuditChange>();
                var root = document.RootElement;
                if (Has(root, "omitted", out var omitted) && omitted.ValueKind == JsonValueKind.True) return new[] { new AuditChange("Details", "too long to be kept") };
                if (isGrants) return GrantChanges(root);
                if (entry.Event == "user.created") return Roles(root).Select(r => new AuditChange("Role", r.Value)).ToArray();
                if (!Has(root, "before", out var before) || !Has(root, "after", out var after)) return Array.Empty<AuditChange>();
                Dictionary<string, string> had = Roles(before), has = Roles(after);
                return has.Where(r => !had.ContainsKey(r.Key)).Select(r => new AuditChange("Role added", r.Value))
                    .Concat(had.Where(r => !has.ContainsKey(r.Key)).Select(r => new AuditChange("Role removed", r.Value))).ToArray();
            }
        }

        private IReadOnlyList<AuditChange> GrantChanges(JsonElement root)
        {
            // A refused change has no "after": nothing was added or removed.
            if (!Has(root, "after", out var after) || after.ValueKind != JsonValueKind.Array) return Array.Empty<AuditChange>();
            var had = Has(root, "before", out var before) ? Grants(before) : new Dictionary<string, (string Name, string Level)>();
            var has = Grants(after);
            var added = has.Where(g => !had.ContainsKey(g.Key)).Select(g => new AuditChange("Added", g.Value.Name, g.Value.Level));
            var changed = has.Where(g => had.TryGetValue(g.Key, out var old) && old.Level != g.Value.Level)
                .Select(g => new AuditChange("Changed", g.Value.Name, had[g.Key].Level + " before, " + g.Value.Level + " now"));
            var removed = had.Where(g => !has.ContainsKey(g.Key)).Select(g => new AuditChange("Removed", g.Value.Name, g.Value.Level + " before"));
            return added.Concat(changed).Concat(removed).ToArray();
        }

        private Dictionary<string, (string Name, string Level)> Grants(JsonElement list)
        {
            var grants = new Dictionary<string, (string, string)>(StringComparer.Ordinal);
            if (list.ValueKind != JsonValueKind.Array) return grants;
            foreach (var grant in list.EnumerateArray())
            {
                // A connection's grant is type, id and level; a folder's is PrincipalType, PrincipalId and Access.
                var type = Text(grant, "type") ?? Text(grant, "PrincipalType");
                var id = Text(grant, "id") ?? Text(grant, "PrincipalId");
                if (type == null || id == null) continue;
                var level = Text(grant, "level") is { } connection ? GrantLevels.Label(connection) : Text(grant, "Access") switch
                {
                    FolderAccessLevels.View => "can view",
                    FolderAccessLevels.Edit => "can edit",
                    var other => other ?? string.Empty,
                };
                grants[type + ":" + id] = (Principal(type, id, Text(grant, "name")), level);
            }
            return grants;
        }

        private Dictionary<string, string> Roles(JsonElement of)
        {
            var roles = new Dictionary<string, string>(StringComparer.Ordinal);
            if (!Has(of, "roles", out var ids) || ids.ValueKind != JsonValueKind.Array) return roles;
            var written = Has(of, "roleNames", out var names) && names.ValueKind == JsonValueKind.Array
                ? names.EnumerateArray().Select(n => n.ValueKind == JsonValueKind.String ? n.GetString() : null).ToArray() : Array.Empty<string?>();
            var i = 0;
            foreach (var item in ids.EnumerateArray())
            {
                var name = i < written.Length ? written[i] : null;
                i++;
                if (item.ValueKind == JsonValueKind.String && item.GetString() is { } id) roles[id] = _roles.TryGetValue(id, out var now) ? now : name ?? id;
            }
            return roles;
        }

        private string Principal(string type, string id, string? written)
        {
            if (type == PrincipalTypes.User) return _users.TryGetValue(id, out var user) ? Person(user) : written ?? id;
            return (_roles.TryGetValue(id, out var role) ? role : written ?? id) + " (role)";
        }

        /// <summary><c>user:3f2a…</c> as its two parts; no kind for a table name or a file name.</summary>
        public static (string? Kind, string Id) Split(string? target)
        {
            var colon = target?.IndexOf(':') ?? -1;
            if (colon <= 0) return (null, string.Empty);
            var kind = target!.Substring(0, colon);
            return kind is "user" or "role" or "connection" or "folder" or "query" ? (kind, target.Substring(colon + 1)) : (null, string.Empty);
        }

        private static JsonDocument? Parse(string? json)
        {
            if (string.IsNullOrWhiteSpace(json)) return null;
            try
            {
                var document = JsonDocument.Parse(json!);
                if (document.RootElement.ValueKind == JsonValueKind.Object) return document;
                document.Dispose();
            }
            catch (JsonException) { }
            return null;
        }

        private static bool Has(JsonElement of, string property, out JsonElement value)
        {
            value = default;
            return of.ValueKind == JsonValueKind.Object && of.TryGetProperty(property, out value) && value.ValueKind != JsonValueKind.Null;
        }

        private static string? Text(JsonElement of, string property) =>
            Has(of, property, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

        private static string? NameIn(JsonElement root, string property) => Has(root, property, out var value) ? Text(value, "Name") : null;
    }
}
