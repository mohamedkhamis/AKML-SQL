using System.Text.Json;
using System.Text.Json.Nodes;
using Serilog;

namespace AkmlSql.Engine.Team;

/// <summary>
/// Spec 048 (T057, contracts/ipc-team.md §2.4): keeps <c>teamMode</c> in the page manifest <c>{app}\Web\akml-engine.json</c>
/// that setup writes for IIS and "Don't host" installs, so a static page knows to show the sign-in gate. It rewrites only that
/// field, atomically (temp file + rename), and only when the file exists; it never creates one, and the path is fixed — the
/// engine folder's sibling <c>Web</c> folder, never anything taken from a request.
/// </summary>
public sealed class PageManifest
{
    public PageManifest(string path) => Path = path ?? throw new ArgumentNullException(nameof(path));

    /// <summary>The manifest of this engine's install: <c>&lt;engine folder&gt;\..\Web\akml-engine.json</c>.</summary>
    public static PageManifest ForThisEngine() =>
        new(System.IO.Path.GetFullPath(System.IO.Path.Combine(AppContext.BaseDirectory, "..", "Web", "akml-engine.json")));

    public string Path { get; }

    /// <summary>Writes <paramref name="teamMode"/>; returns false when there is no manifest (or it could not be written).</summary>
    public bool Update(bool teamMode)
    {
        if (!File.Exists(Path)) return false;
        try
        {
            var node = JsonNode.Parse(File.ReadAllText(Path)) as JsonObject;
            if (node == null)
            {
                Log.Warning("PageManifest: {Path} is not a JSON object; left as it is", Path);
                return false;
            }
            if (node["teamMode"] is JsonValue current && current.TryGetValue<bool>(out var existing) && existing == teamMode) return true;

            node["teamMode"] = teamMode;
            var temp = Path + ".tmp";
            File.WriteAllText(temp, node.ToJsonString(new JsonSerializerOptions { WriteIndented = false }));
            File.Move(temp, Path, overwrite: true);
            Log.Information("PageManifest: teamMode={TeamMode} in {Path}", teamMode, Path);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            Log.Warning(ex, "PageManifest: could not update {Path}", Path);
            return false;
        }
    }
}
