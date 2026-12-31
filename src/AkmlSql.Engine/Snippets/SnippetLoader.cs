using System.Diagnostics.CodeAnalysis;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AkmlSql.Engine.Snippets.Models;
using Serilog;

namespace AkmlSql.Engine.Snippets;

[UnconditionalSuppressMessage("Trimming", "IL2026",
    Justification = "Snippet models are simple POCOs preserved by DynamicDependency in Program.cs")]
[SuppressMessage("ReSharper", "UnusedMember.Global")]
public class SnippetLoader
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip
    };

    private static readonly JsonSerializerOptions FileJsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    public List<(Snippet Snippet, SnippetSourceType Source, string? FilePath)> LoadFromSources(IEnumerable<SnippetSource> sources)
    {
        var results = new List<(Snippet, SnippetSourceType, string?)>();
        foreach (var source in sources.Where(s => s.IsAvailable))
        {
            var snippets = LoadFromDirectory(source.Path, source.Type);
            results.AddRange(snippets);
        }
        return results;
    }

    /// <summary>
    /// Every readable snippet of a folder, each with an id of its own (UI test 2026-12-29, SN-1 and SN-3): a file written by
    /// hand without an id gets one made from its name, the same at every load, and when several files carry one id (releases
    /// before kept the old file of a changed shortcode) the last one modified keeps it and the others count as snippets of
    /// their own, so nothing is hidden and an edit is never answered with an older text. A file named after the shortcode alone
    /// comes before the others with that shortcode, so typing the shortcode always gives the same one.
    /// </summary>
    public virtual List<(Snippet Snippet, SnippetSourceType Source, string? FilePath)> LoadFromDirectory(string directoryPath, SnippetSourceType sourceType)
    {
        var results = new List<(Snippet, SnippetSourceType, string?)>();
        var ids = new Dictionary<string, (Snippet Snippet, DateTime Modified, string File)>(StringComparer.OrdinalIgnoreCase);
        if (!Directory.Exists(directoryPath))
        {
            // Expected on fresh install: the personal folder is created on first
            // SaveSnippet, and the built-in folder is only present when the installer
            // ships a snippet pack. Log at Information so it's still visible for
            // diagnostics without looking like a defect.
            Log.Information("Snippet directory not present ({Source}): {Path}", sourceType, directoryPath);
            return results;
        }

        foreach (var file in Directory.EnumerateFiles(directoryPath, "*.akmlsnippet").OrderBy(f => Path.GetFileNameWithoutExtension(f), StringComparer.OrdinalIgnoreCase))
        {
            try
            {
                var json = File.ReadAllText(file);
                var snippet = JsonSerializer.Deserialize<Snippet>(json, JsonOptions);
                if (snippet != null && !string.IsNullOrEmpty(snippet.Metadata.Shortcode))
                {
                    var written = JsonSerializer.Deserialize<WrittenIdentity>(json, JsonOptions)?.Metadata;
                    var modified = written?.Modified ?? DateTime.MinValue;
                    if (string.IsNullOrWhiteSpace(written?.Id)) snippet.Metadata.Id = IdFromFileName(file, sourceType);
                    var id = snippet.Metadata.Id;
                    if (!ids.TryGetValue(id, out var holder)) ids[id] = (snippet, modified, file);
                    else if (modified > holder.Modified)
                    {
                        holder.Snippet.Metadata.Id = IdFromFileName(holder.File, sourceType);
                        ids[id] = (snippet, modified, file);
                    }
                    else snippet.Metadata.Id = IdFromFileName(file, sourceType);
                    results.Add((snippet, sourceType, file));
                }
                else
                {
                    Log.Warning("Invalid snippet file (missing shortcode): {File}", file);
                }
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "Failed to load snippet file: {File}", file);
            }
        }

        Log.Information("Loaded {Count} snippets from {Path} ({Source})", results.Count, directoryPath, sourceType);
        return results;
    }

    public Snippet? LoadSingle(string filePath)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(filePath) || !Path.IsPathRooted(filePath))
            {
                Log.Warning("LoadSingle rejected non-absolute path: {Path}", filePath);
                return null;
            }
            var json = File.ReadAllText(filePath);
            return JsonSerializer.Deserialize<Snippet>(json, JsonOptions);
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Failed to load snippet: {Path}", filePath);
            return null;
        }
    }

    /// <summary>What a file itself says; <see cref="SnippetMetadata"/> fills a missing id and time with new ones.</summary>
    private sealed class WrittenIdentity
    {
        public WrittenMetadata? Metadata { get; set; }
        public sealed class WrittenMetadata { public string? Id { get; set; } public DateTime? Modified { get; set; } }
    }

    private static string IdFromFileName(string file, SnippetSourceType sourceType) =>
        new Guid(MD5.HashData(Encoding.UTF8.GetBytes($"{(int)sourceType}/{Path.GetFileName(file).ToLowerInvariant()}"))).ToString();

    /// <summary>
    /// Writes a snippet to its own file: the one it has while its shortcode stays, else <c>{shortcode}.akmlsnippet</c>, or
    /// <c>{shortcode}.{id}.akmlsnippet</c> when that name belongs to another snippet (UI test 2026-12-29, SN-1). After a change
    /// of shortcode the old file goes (SN-3), once the new one is written.
    /// </summary>
    public void SaveSnippet(Snippet snippet, string directoryPath) =>
        SaveSnippet(snippet, directoryPath, LoadFromDirectory(directoryPath, SnippetSourceType.Personal));

    /// <summary>The same for a caller that saves many: <paramref name="folder"/> is what the folder holds, and is kept current.</summary>
    public void SaveSnippet(Snippet snippet, string directoryPath, List<(Snippet Snippet, SnippetSourceType Source, string? FilePath)> folder)
    {
        var shortcode = snippet.Metadata.Shortcode;
        if (string.IsNullOrWhiteSpace(shortcode) || shortcode.Length > 160 || shortcode is "." or ".." ||
            Path.GetFileName(shortcode) != shortcode || shortcode.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            throw new ArgumentException("A snippet shortcode cannot contain a path.");
        Directory.CreateDirectory(directoryPath);
        var at = folder.FindIndex(s => string.Equals(s.Snippet.Metadata.Id, snippet.Metadata.Id, StringComparison.OrdinalIgnoreCase));
        var (stored, _, storedPath) = at < 0 ? default : folder[at];
        var filePath = storedPath != null && string.Equals(stored.Metadata.Shortcode, shortcode, StringComparison.OrdinalIgnoreCase)
            ? storedPath
            : FreePath(directoryPath, shortcode, snippet.Metadata.Id);
        File.WriteAllText(filePath, JsonSerializer.Serialize(snippet, FileJsonOptions));
        if (storedPath != null && storedPath != filePath) DeleteSnippet(storedPath);
        if (at < 0) folder.Add((snippet, SnippetSourceType.Personal, filePath));
        else folder[at] = (snippet, SnippetSourceType.Personal, filePath);
    }

    private static string FreePath(string directoryPath, string shortcode, string id)
    {
        var path = Path.Combine(directoryPath, $"{shortcode}.akmlsnippet");
        // An id can come from a file or a message, so only what is safe in a file name is used of it.
        var suffix = new string(id.Where(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_').Take(64).ToArray());
        for (var n = 1; File.Exists(path); n++)
            path = Path.Combine(directoryPath, $"{shortcode}.{suffix}{(n == 1 ? "" : "-" + n)}.akmlsnippet");
        return path;
    }

    public bool DeleteSnippet(string filePath)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(filePath) || !Path.IsPathRooted(filePath))
            {
                Log.Warning("DeleteSnippet rejected non-absolute path: {Path}", filePath);
                return false;
            }
            if (File.Exists(filePath))
            {
                File.Delete(filePath);
                return true;
            }
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Failed to delete snippet file: {Path}", filePath);
        }
        return false;
    }
}
