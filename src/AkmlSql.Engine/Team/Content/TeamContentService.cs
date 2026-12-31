using System.Text.Json;
using AkmlSql.Core.Ipc.Messages;
using AkmlSql.Core.Team;
using AkmlSql.Engine.Snippets;

namespace AkmlSql.Engine.Team.Content;

/// <summary>The sole browser write path for shared styles/snippets. Names never become paths outside their fixed folder.</summary>
public sealed class TeamContentService(TeamServices team)
{
    private readonly object _sync = new();
    public TeamContentResponse Act(string userId, TeamContentRequest request)
    {
        lock (_sync)
        {
            if (request.Action == TeamContentActions.List) return List();
            if (team.Permissions.Get(userId)?.Permissions.Contains(TeamPermissions.TeamPublish) != true)
                return new() { Ok = false, Message = "Publishing team content needs the Publish team content permission." };
            var name = request.Name;
            // UI test 2026-12-29, SN-4: what was never saved has no name or id to publish.
            if (string.IsNullOrWhiteSpace(name)) return new() { Ok = false, Message = "Save it first, then publish it." };
            if (!SafeName(name)) return new() { Ok = false, Message = "Choose a style or snippet name without a path." };
            try
            {
                var personal = team.Content.For(userId);
                switch (request.Action)
                {
                    case TeamContentActions.PublishStyle:
                    {
                        if (!personal.Profiles.TryReadRaw(name!, out var json, out _, out var source) || source != "user") return Missing();
                        var folder = Path.Combine(team.Location.SharedFolder, "styles");
                        var shared = Path.Combine(folder, name! + ".akmlstyle");
                        // UI test 2026-12-29: a style's name is all it has, so another publisher's style of that name went without a word.
                        if (request.Replace == false && File.Exists(shared) && File.ReadAllText(shared) != json)
                            return new() { Ok = false, Exists = true, Message = "The team already has another style with this name." };
                        Write(folder, name! + ".akmlstyle", json);
                        break;
                    }
                    case TeamContentActions.UnpublishStyle:
                        Delete(Path.Combine(team.Location.SharedFolder, "styles", name! + ".akmlstyle")); break;
                    case TeamContentActions.PublishSnippet:
                    {
                        var folder = Path.Combine(team.Content.UserFolder(userId), "snippets");
                        var found = new SnippetLoader().LoadFromDirectory(folder, AkmlSql.Engine.Snippets.Models.SnippetSourceType.Personal)
                            .FirstOrDefault(s => s.Snippet.Metadata.Id == name).Snippet;
                        if (found == null || !SafeName(found.Metadata.Shortcode)) return Missing();
                        found.Metadata.Id = "team." + name;
                        var text = JsonSerializer.Serialize(found, new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase });
                        Write(Path.Combine(team.Location.SharedFolder, "snippets"), found.Metadata.Id + ".akmlsnippet", text);
                        break;
                    }
                    case TeamContentActions.UnpublishSnippet:
                        Delete(Path.Combine(team.Location.SharedFolder, "snippets", name! + ".akmlsnippet")); break;
                    default: return new() { Ok = false, Message = "Unknown team content action." };
                }
                team.Content.Invalidate(); return List();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or ArgumentException)
            { return new() { Ok = false, Message = "The team content could not be changed." }; }
        }
    }
    private TeamContentResponse List()
    {
        var styles = Path.Combine(team.Location.SharedFolder, "styles"); var snippets = Path.Combine(team.Location.SharedFolder, "snippets");
        return new() { Ok = true, Styles = Directory.Exists(styles) ? Directory.EnumerateFiles(styles, "*.akmlstyle").Select(f => Path.GetFileNameWithoutExtension(f)).OrderBy(n => n).ToArray() : [],
            Snippets = Directory.Exists(snippets) ? Directory.EnumerateFiles(snippets, "*.akmlsnippet").Select(f => Path.GetFileNameWithoutExtension(f)).OrderBy(n => n).ToArray() : [] };
    }
    private static bool SafeName(string? name) => !string.IsNullOrWhiteSpace(name) && name is not ("." or "..") && name.Length <= 160 && Path.GetFileName(name) == name && name.IndexOfAny(Path.GetInvalidFileNameChars()) < 0;
    private static TeamContentResponse Missing() => new() { Ok = false, Message = "That item is not in your own content." };
    private static void Delete(string path) { if (File.Exists(path)) File.Delete(path); }
    private static void Write(string directory, string file, string content)
    {
        Directory.CreateDirectory(directory); var target = Path.Combine(directory, file); var temporary = target + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try { File.WriteAllText(temporary, content); File.Move(temporary, target, overwrite: true); }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }
}
