using AkmlSql.Core;
using AkmlSql.Engine.Formatter;
using AkmlSql.Engine.Snippets;
using AkmlSql.Formatting.Profiles;

namespace AkmlSql.Engine.Team.Content;

public sealed record UserContentInstance(ProfileManager Profiles, SnippetRequestHandler Snippets, FormatRequestHandler Formatting);

/// <summary>Per-account format/snippet services, with a bounded LRU. Constructing or reading creates no user folders.</summary>
public sealed class UserContent(TeamServices team)
{
    private readonly object _sync = new();
    private readonly Dictionary<string, (UserContentInstance Value, LinkedListNode<string> Node)> _instances = new(StringComparer.Ordinal);
    private readonly LinkedList<string> _recent = new();
    public int Count { get { lock (_sync) return _instances.Count; } }
    public UserContentInstance For(string userId)
    {
        lock (_sync)
        {
            if (_instances.TryGetValue(userId, out var entry)) { _recent.Remove(entry.Node); _recent.AddFirst(entry.Node); return entry.Value; }
            var folder = UserFolder(userId);
            var profiles = new ProfileManager(Path.Combine(Path.GetDirectoryName(typeof(ProfileManager).Assembly.Location)!, "profiles"),
                Path.Combine(folder, "styles"), () => Path.Combine(team.Location.SharedFolder, "styles"), teamReadOnly: true);
            var snippets = new SnippetRequestHandler(Path.Combine(folder, "snippets"), Path.Combine(AppContext.BaseDirectory, "snippets"),
                Path.Combine(team.Location.SharedFolder, "snippets"), sharedReadOnly: true);
            var value = new UserContentInstance(profiles, snippets, new FormatRequestHandler(profiles));
            _instances.Add(userId, (value, _recent.AddFirst(userId)));
            if (_instances.Count > 50) { var last = _recent.Last!; _instances.Remove(last.Value); _recent.RemoveLast(); }
            return value;
        }
    }
    internal string UserFolder(string id)
    {
        if (string.IsNullOrWhiteSpace(id) || id is "." or ".." || id.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || Path.GetFileName(id) != id)
            throw new ArgumentException("Invalid account id.", nameof(id));
        return Path.Combine(team.Location.UsersFolder, id);
    }
    internal void Invalidate() { lock (_sync) { _instances.Clear(); _recent.Clear(); } }
    internal void Remove(string userId)
    {
        var folder = UserFolder(userId);
        if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
        Invalidate(); team.Preferences.Remove(userId);
    }
}

/// <summary>Copies the owner's pre-Team content once; the shared sources are never copied into private content.</summary>
public sealed class CopyClassicContentStep : ITeamActivationStep
{
    private readonly Func<string> _styles;
    private readonly Func<string> _snippets;
    public CopyClassicContentStep(Func<string>? styles = null, Func<string>? snippets = null)
    {
        _styles = styles ?? (() => ProfileManager.CreateDefault().CustomProfilesPath);
        _snippets = snippets ?? (() => Path.Combine(Constants.AppDataPath, "snippets", "personal"));
    }
    public string Name => "copy-classic-content";
    public void Run(TeamServices team)
    {
        var owner = team.Content.UserFolder(TeamStore.OwnerUserId);
        Copy(_styles(), Path.Combine(owner, "styles"), new[] { ".akmlstyle", ".json" });
        Copy(_snippets(), Path.Combine(owner, "snippets"), new[] { ".akmlsnippet" });
        team.Content.Invalidate();
    }
    private static void Copy(string source, string destination, string[] extensions)
    {
        if (!Directory.Exists(source)) return;
        foreach (var file in Directory.EnumerateFiles(source).Where(f => extensions.Contains(Path.GetExtension(f), StringComparer.OrdinalIgnoreCase)))
        {
            Directory.CreateDirectory(destination);
            var target = Path.Combine(destination, Path.GetFileName(file));
            if (!File.Exists(target)) File.Copy(file, target);
        }
    }
}
