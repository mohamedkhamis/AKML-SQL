using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using AkmlSql.Core.Ipc.Messages;
using AkmlSql.Engine.Snippets.Models;
using Serilog;

namespace AkmlSql.Engine.Snippets;

[UnconditionalSuppressMessage("Trimming", "IL2026",
    Justification = "Snippet models are simple POCOs preserved by DynamicDependency in Program.cs")]
public class SnippetRequestHandler
{
    private const int MaxSnippetJsonChars = 1024 * 1024; // 1 MB
    private readonly SnippetLoader _loader;
    private readonly SnippetIndex _index = new();
    private readonly BuiltInVariableResolver _variableResolver = new();
    private readonly List<SnippetSource> _sources = [];
    private readonly bool _sharedReadOnly;

    // One change of snippet files at a time: a name is chosen by looking at what is there (UI test 2026-12-29, SN-1).
    private static readonly object Changing = new();

    public SnippetRequestHandler(string personalFolder, string builtInFolder, string? teamFolder = null, bool sharedReadOnly = false, SnippetLoader? loader = null)
    {
        _loader = loader ?? new SnippetLoader();
        _sharedReadOnly = sharedReadOnly;
        _sources.Add(new SnippetSource { Type = SnippetSourceType.Personal, Path = personalFolder, IsWriteable = true });
        if (!string.IsNullOrEmpty(teamFolder))
            _sources.Add(new SnippetSource { Type = SnippetSourceType.Team, Path = teamFolder, IsWriteable = false });
        _sources.Add(new SnippetSource { Type = SnippetSourceType.BuiltIn, Path = builtInFolder, IsWriteable = false });

        ReloadIndex();
    }

    public void ReloadIndex()
    {
        var allSnippets = _loader.LoadFromSources(_sources);
        _index.Rebuild(allSnippets);
        Log.Information("Snippet index rebuilt: {Count} snippets from {Sources} sources", _index.Count, _sources.Count);
    }

    public SnippetExpandResponse HandleExpand(SnippetExpandRequest request, string? databaseName = null, string? serverName = null, string? sqlUserName = null, string dialect = SnippetDialects.SqlServer)
    {
        // UI test 2026-12-29, SN-1: a caller that chose one of a list names it; its shortcode may belong to two.
        var byId = !string.IsNullOrEmpty(request.SnippetId);
        var snippet = byId ? _index.GetById(request.SnippetId)?.Snippet : _index.GetByShortcode(request.Shortcode, dialect);
        if (snippet == null && byId)
            return new SnippetExpandResponse { Success = false, ErrorMessage = "This snippet no longer exists. Refresh the list." };
        if (snippet == null)
            return new SnippetExpandResponse { Success = false, ErrorMessage = $"No snippet found for shortcode: {request.Shortcode}" };

        var bodyText = string.Join("\n", snippet.Body);
        // UI test 2026-12-29, CX-1: what the user selected or copied is not a template. A stand-in keeps its place while the
        // markers and placeholders are read; "$CURSOR$" in a selected string was taken out of it.
        char selected = SpareChar(bodyText, '\uE000'), copied = SpareChar(bodyText, (char)(selected + 1));
        var context = new BuiltInVariableContext
        {
            DatabaseName = databaseName ?? string.Empty,
            ServerName = serverName ?? string.Empty,
            ClipboardText = copied.ToString(),
            SelectedText = selected.ToString(),
            // $USER$ prefers the SQL login; empty means fall back to Environment.UserName in the resolver.
            SqlUserName = sqlUserName ?? string.Empty
        };

        var expandedText = _variableResolver.Resolve(bodyText, context);

        // Locate the markers in the resolved text BEFORE stripping. $CURSOR$ positions the caret;
        // $SELECTIONSTART$/$SELECTIONEND$ delimit the post-expansion selection (T040/T047). All three
        // are stripped, so each surviving offset must be remapped against the FINAL text — a marker
        // shifts every offset that appears AFTER it by its own length.
        var rawCursor   = expandedText.IndexOf("$CURSOR$",         StringComparison.OrdinalIgnoreCase);
        var rawSelStart = expandedText.IndexOf("$SELECTIONSTART$", StringComparison.OrdinalIgnoreCase);
        var rawSelEnd   = expandedText.IndexOf("$SELECTIONEND$",   StringComparison.OrdinalIgnoreCase);

        expandedText = expandedText
            .Replace("$CURSOR$",         "", StringComparison.OrdinalIgnoreCase)
            .Replace("$SELECTIONSTART$", "", StringComparison.OrdinalIgnoreCase)
            .Replace("$SELECTIONEND$",   "", StringComparison.OrdinalIgnoreCase);

        // Strict '<' so a marker never subtracts its own length; -1 (absent) maps to -1.
        int MapOffset(int raw)
        {
            if (raw < 0) return -1;
            var shift = 0;
            if (rawCursor   >= 0 && rawCursor   < raw) shift += "$CURSOR$".Length;
            if (rawSelStart >= 0 && rawSelStart < raw) shift += "$SELECTIONSTART$".Length;
            if (rawSelEnd   >= 0 && rawSelEnd   < raw) shift += "$SELECTIONEND$".Length;
            return raw - shift;
        }

        var cursorOffset     = MapOffset(rawCursor);
        var selectionStart   = MapOffset(rawSelStart);
        var selectionEnd     = MapOffset(rawSelEnd);

        // Adjust cursor offset for removed $CURSOR$ marker (caret falls at end-of-text when absent).
        // Selection offsets stay -1 when absent — they are not clamped.
        if (cursorOffset < 0) cursorOffset = expandedText.Length;

        var placeholders = PlaceholderParser.Parse(expandedText, snippet.Variables);

        var template = expandedText;
        string? TextFor(char c) => c == selected ? request.SelectedText ?? "" : c == copied ? request.ClipboardText ?? "" : null;
        int Filled(int offset) => offset < 0 ? offset : offset + template.Take(offset).Sum(c => TextFor(c) is { } text ? text.Length - 1 : 0);
        expandedText = string.Concat(template.Select(c => TextFor(c) ?? c.ToString()));
        foreach (var placeholder in placeholders) placeholder.Offset = Filled(placeholder.Offset);

        return new SnippetExpandResponse
        {
            Success = true,
            ExpandedText = expandedText,
            Placeholders = placeholders.ToArray(),
            CursorOffset = Filled(cursorOffset),
            SelectionStartOffset = Filled(selectionStart),
            SelectionEndOffset = Filled(selectionEnd),
            WasFormatted = false // TODO: integrate format-on-expand
        };
    }

    /// <summary>The first character from <paramref name="from"/> on, in the private use area, that the body does not have.</summary>
    private static char SpareChar(string body, char from)
    {
        while (body.Contains(from)) from++;
        return from;
    }

    public SnippetListResponse HandleList(SnippetListRequest request)
    {
        // Spec 042: the dialect of the list the caller asked for (SQL Server unless it says PostgreSQL)
        var dialect = SnippetDialects.For((AkmlSql.Core.DatabaseKind)request.Kind);
        IEnumerable<(Snippet Snippet, SnippetSourceType Source)> results;

        if (!string.IsNullOrEmpty(request.Query))
            results = _index.Search(request.Query, dialect);
        else if (!string.IsNullOrEmpty(request.Context) || request.HasSelection)
            results = _index.GetByContext(request.Context, request.HasSelection, dialect);
        else
            results = _index.GetAll(dialect);

        if (request.SourceFilter > 0)
            results = results.Where(r => (int)r.Source == request.SourceFilter);
        if (!string.IsNullOrEmpty(request.CategoryFilter))
            results = results.Where(r => r.Snippet.Metadata.Category.Equals(request.CategoryFilter, StringComparison.OrdinalIgnoreCase));

        var infos = results.Select(r => new SnippetInfo
        {
            Id = r.Snippet.Metadata.Id,
            Shortcode = r.Snippet.Metadata.Shortcode,
            Name = r.Snippet.Metadata.Name,
            Description = r.Snippet.Metadata.Description,
            Category = r.Snippet.Metadata.Category,
            Source = (int)r.Source,
            SurroundsWith = r.Snippet.Metadata.SurroundsWith,
            UsageCount = 0, // TODO: integrate usage tracker
            Tags = r.Snippet.Metadata.Tags,
            SnippetJson = request.IncludeContent ? System.Text.Json.JsonSerializer.Serialize(r.Snippet) : null,
            // Spec 030 T046 / FR-036 — deliver the custom variable definitions to the shell so the
            // Snippet Manager can edit/re-save them without wiping. Engine SnippetVariable JSON keys
            // (name/default/tooltip/schemaAware) are preserved on the Core DTO.
            Variables = (r.Snippet.Variables ?? []).Select(v => new SnippetVariableInfo
            {
                Name = v.Name,
                Default = v.Default,
                Tooltip = v.Tooltip,
                SchemaAware = v.SchemaAware
            }).ToArray()
        }).ToArray();

        return new SnippetListResponse { Snippets = infos };
    }

    public SnippetSaveResponse HandleSave(SnippetSaveRequest request)
    {
        try
        {
            if (request.SnippetJson?.Length > MaxSnippetJsonChars)
                return new SnippetSaveResponse { Success = false, ErrorMessage = "Snippet JSON exceeds maximum allowed size (1 MB)." };

            var snippet = JsonSerializer.Deserialize<Snippet>(request.SnippetJson);
            if (snippet == null)
                return new SnippetSaveResponse { Success = false, ErrorMessage = "Invalid snippet JSON" };
            if (string.IsNullOrWhiteSpace(snippet.Metadata.Id))
                snippet.Metadata.Id = Guid.NewGuid().ToString();

            if (_sharedReadOnly && _index.GetById(snippet.Metadata.Id) is { Source: not SnippetSourceType.Personal })
                return new SnippetSaveResponse { Success = false, ErrorMessage = "Shared and built-in snippets are read-only. Make your own copy first." };

            var personalSource = _sources.FirstOrDefault(s => s.Type == SnippetSourceType.Personal);
            if (personalSource == null)
                return new SnippetSaveResponse { Success = false, ErrorMessage = "No personal snippet folder configured" };

            snippet.Metadata.Modified = DateTime.UtcNow;
            if (request.IsNew)
                snippet.Metadata.Created = DateTime.UtcNow;

            lock (Changing)
            {
                _loader.SaveSnippet(snippet, personalSource.Path);
                ReloadIndex();
            }
            return new SnippetSaveResponse { Success = true };
        }
        catch (Exception ex)
        {
            return new SnippetSaveResponse { Success = false, ErrorMessage = FileErrorText.For(ex) };
        }
    }

    public SnippetDeleteResponse HandleDelete(SnippetDeleteRequest request)
    {
        var entry = _index.GetById(request.SnippetId);
        if (entry == null)
            return new SnippetDeleteResponse { Success = false, ErrorMessage = "Snippet not found" };
        if (entry.Value.Source == SnippetSourceType.BuiltIn)
            return new SnippetDeleteResponse { Success = false, ErrorMessage = "Cannot delete built-in snippet" };
        if (_sharedReadOnly && entry.Value.Source != SnippetSourceType.Personal)
            return new SnippetDeleteResponse { Success = false, ErrorMessage = "Shared and built-in snippets are read-only." };

        var filePath = _index.GetFilePath(request.SnippetId);
        if (filePath == null)
            return new SnippetDeleteResponse { Success = false, ErrorMessage = "Snippet file path not tracked" };

        bool deleted;
        lock (Changing)
        {
            deleted = _loader.DeleteSnippet(filePath);
            if (deleted) ReloadIndex();
        }
        return new SnippetDeleteResponse { Success = deleted, ErrorMessage = deleted ? null : "Snippet file not found" };
    }

    public SnippetImportResponse HandleImport(SnippetImportRequest request)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(request.FileContent))
                return new SnippetImportResponse { Success = false, FailedCount = 1, FailedDetails = ["File content is empty"] };

            if (request.FileContent.Length > MaxSnippetJsonChars)
                return new SnippetImportResponse { Success = false, FailedCount = 1, FailedDetails = ["Import content exceeds maximum allowed size (1 MB)"] };

            var personalSource = _sources.FirstOrDefault(s => s.Type == SnippetSourceType.Personal);
            if (personalSource == null)
                return new SnippetImportResponse { Success = false, FailedCount = 1, FailedDetails = ["No personal snippet folder configured"] };

            var snippets = ParseImportContent(request.FileContent, request.SourceFormat);
            if (snippets == null)
                return new SnippetImportResponse { Success = false, FailedCount = 1, FailedDetails = [$"Failed to parse content as source format {request.SourceFormat}"] };

            var importedCount = 0;
            var failedDetails = new List<string>();
            var importedIds = new List<string>();

            lock (Changing)
            {
                // Read once: reading the folder again for every snippet made a file of 300 take half a minute, and SSMS waits 10 s.
                var folder = _loader.LoadFromDirectory(personalSource.Path, SnippetSourceType.Personal);
                foreach (var snippet in snippets)
                {
                    try
                    {
                        if (string.IsNullOrWhiteSpace(snippet.Metadata.Shortcode))
                        {
                            var name = string.IsNullOrWhiteSpace(snippet.Metadata.Name) ? "(unnamed)" : snippet.Metadata.Name;
                            failedDetails.Add($"Snippet '{name}' has no shortcode");
                            continue;
                        }

                        snippet.Metadata.Modified = DateTime.UtcNow;
                        snippet.Metadata.Id = ImportId(snippet, folder);
                        _loader.SaveSnippet(snippet, personalSource.Path, folder);
                        importedIds.Add(snippet.Metadata.Id);
                        importedCount++;
                    }
                    catch (Exception ex)
                    {
                        failedDetails.Add($"Failed to save snippet '{snippet.Metadata.Shortcode}': {FileErrorText.For(ex)}");
                    }
                }

                if (importedCount > 0) ReloadIndex();
            }

            return new SnippetImportResponse
            {
                Success = importedCount > 0,
                ImportedCount = importedCount,
                FailedCount = failedDetails.Count,
                FailedDetails = failedDetails.ToArray(),
                SnippetIds = importedIds.ToArray()
            };
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Unexpected error during snippet import");
            return new SnippetImportResponse { Success = false, FailedCount = 1, FailedDetails = [FileErrorText.For(ex)] };
        }
    }

    /// <summary>
    /// The id an imported snippet is stored under. It never takes the place of a different snippet (UI test 2026-12-29, SN-1):
    /// the id in the file counts only while it is free or still belongs to your snippet of that shortcode. The same file
    /// imported twice stays one snippet, also when its format has no ids (SQL Prompt).
    /// </summary>
    private string ImportId(Snippet snippet, List<(Snippet Snippet, SnippetSourceType Source, string? FilePath)> folder)
    {
        var id = snippet.Metadata.Id;
        bool HasId(Snippet s) => string.Equals(s.Metadata.Id, id, StringComparison.OrdinalIgnoreCase);
        var mine = folder.Select(s => s.Snippet).ToList();
        var alike = mine.Where(s => SnippetDialects.Is(s, SnippetDialects.PostgreSql) == SnippetDialects.Is(snippet, SnippetDialects.PostgreSql)
            && string.Equals(s.Metadata.Shortcode, snippet.Metadata.Shortcode, StringComparison.OrdinalIgnoreCase)).ToList();
        if (alike.Any(HasId)) return id;
        if (alike.FirstOrDefault(s => s.Metadata.Name == snippet.Metadata.Name && s.Body.SequenceEqual(snippet.Body)) is { } same) return same.Metadata.Id;
        var taken = string.IsNullOrWhiteSpace(id) || mine.Any(HasId) || (_sharedReadOnly && _index.GetById(id) != null);
        return taken ? Guid.NewGuid().ToString() : id;
    }

    private static readonly JsonSerializerOptions ImportJsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip
    };

    private static List<Snippet>? ParseImportContent(string content, int sourceFormat)
    {
        // SourceFormat: 0=Auto, 1=SqlPromptXml, 4=AkmlSnippet
        if (sourceFormat == 4 || sourceFormat == 0)
        {
            var result = TryParseAkmlSnippet(content);
            if (result != null)
                return result;
        }

        // .sqlpromptsnippet (SQL Prompt XML) — T042/T043, FR-032. In Auto mode this runs AFTER the
        // AkmlSnippet (JSON) probe, which throws JsonException on XML and returns null, so we reach here.
        if (sourceFormat == 1 || sourceFormat == 0)
        {
            var result = SqlPromptSnippetParser.ParseXml(content);
            if (result.Count > 0)
                return result;
        }

        if (sourceFormat == 0)
        {
            Log.Warning("Auto-detect: no supported format matched the import content");
        }
        else if (sourceFormat != 4 && sourceFormat != 1)
        {
            Log.Warning("Source format {Format} is not yet supported for import", sourceFormat);
        }

        return null;
    }

    private static List<Snippet>? TryParseAkmlSnippet(string content)
    {
        var trimmed = content.TrimStart();

        try
        {
            if (trimmed.StartsWith("["))
            {
                var array = JsonSerializer.Deserialize<Snippet[]>(content, ImportJsonOptions);
                return array?.ToList();
            }

            var single = JsonSerializer.Deserialize<Snippet>(content, ImportJsonOptions);
            return single != null ? [single] : null;
        }
        catch (JsonException ex)
        {
            Log.Debug(ex, "Failed to parse content as AkmlSnippet format");
            return null;
        }
    }
}
