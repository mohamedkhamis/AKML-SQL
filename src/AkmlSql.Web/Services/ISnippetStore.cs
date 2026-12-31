using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using AkmlSql.Core;
using AkmlSql.Core.Ipc;
using AkmlSql.Core.Ipc.Messages;
using AkmlSql.Core.Team;

namespace AkmlSql.Web.Services;

/// <summary>
/// Spec 021 (web edition) -- M5 task T114. IndexedDB-backed snippet persistence.
/// Built-in snippets ship as resources baked into the WASM bundle (synthesised
/// programmatically in <see cref="SnippetStore.BuildBuiltIns"/>); user snippets
/// persist to IndexedDB and round-trip as JSON.
///
/// <para>
/// Bridge integration (T115): when the bridge is open AND
/// <c>Capabilities.SnippetsWrite</c> is advertised, save/delete propagate to the
/// engine. Otherwise the operation is local-only.
/// </para>
/// </summary>
public interface ISnippetStore
{
    /// <summary>
    /// Return every snippet (built-in + user). Built-ins precede user. In Team mode the engine holds them, and this, a save and a
    /// delete throw what it refuses as <see cref="EngineRefusedException"/>, in its words; any other failure is the link or this browser
    /// (<see cref="Failure"/>; UI test 2026-12-29, PO-2).
    /// </summary>
    Task<IReadOnlyList<WebSnippet>> ListAsync();

    /// <summary>The words for what a call of this store threw.</summary>
    string Failure(Exception exception) => exception.Message;

    /// <summary>Spec 042 (FR-066): the snippets of one database kind - the built-ins of that kind and the user's own that carry it.</summary>
    Task<IReadOnlyList<WebSnippet>> ListAsync(DatabaseKind kind);

    /// <summary>Find a snippet by id. Returns null when missing.</summary>
    Task<WebSnippet?> GetByIdAsync(string id);

    /// <summary>Find a snippet by shortcode (the trigger the user types).</summary>
    Task<WebSnippet?> GetByShortcodeAsync(string shortcode);

    /// <summary>Spec 042: the snippet with that shortcode in the given kind, so <c>sel</c> expands to the dialect of the connection.</summary>
    Task<WebSnippet?> GetByShortcodeAsync(string shortcode, DatabaseKind kind);

    /// <summary>Save a user snippet. Built-in ids reject writes.</summary>
    Task SaveAsync(WebSnippet snippet);

    /// <summary>Delete a user snippet. Built-in ids reject deletes.</summary>
    Task DeleteAsync(string id);

    /// <summary>
    /// Spec 047 (SN-001): raised after a user snippet is saved or deleted (an import saves), so a reader that keeps the
    /// list (completion) drops it and reads the store again.
    /// </summary>
    event Action? Changed;

    /// <summary>Raises <see cref="Changed"/> after the team's snippets were changed past this store (published, or removed from the team).</summary>
    void NotifyChanged() { }
}

/// <summary>Snippet shape used by the web edition. Matches the engine's `Snippet` POCO shape (JSON-compatible) so future engine round-trips are byte-for-byte.</summary>
public sealed class WebSnippet
{
    public WebSnippetMetadata Metadata { get; set; } = new();
    public WebSnippetVariable[] Variables { get; set; } = Array.Empty<WebSnippetVariable>();
    public string[] Body { get; set; } = Array.Empty<string>();

    /// <summary>True when the id begins with "builtin." -- such records are immutable.</summary>
    public bool IsBuiltIn => Source == 3 || (Metadata.Id?.StartsWith("builtin.", StringComparison.Ordinal) ?? false);
    [System.Text.Json.Serialization.JsonIgnore] public int Source { get; set; } = 1;
    [System.Text.Json.Serialization.JsonIgnore] public bool IsReadOnly => IsBuiltIn || Source == 2;
}

public sealed class WebSnippetMetadata
{
    public string? Id { get; set; }
    public string Shortcode { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public string? Description { get; set; }
    public string? Author { get; set; }
    public string[] Tags { get; set; } = Array.Empty<string>();

    /// <summary>
    /// Spec 027 (M5 offline closure) T008 / FR-003: true when this snippet wraps a
    /// selection (surround-with eligible). Mirrors the engine's
    /// <c>SnippetMetadata.SurroundsWith</c> so import/export round-trips stay lossless.
    /// Surround-capable bodies embed the engine-native <c>$SELECTEDTEXT$</c> token where the
    /// current selection lands (NOT the VS-Code <c>$selected$</c> form).
    /// </summary>
    public bool SurroundsWith { get; set; }

    /// <summary>Spec 042 (FR-066): the <c>DatabaseKind</c> the snippet is for; 0 (SQL Server) for everything saved before the feature.</summary>
    public int Kind { get; set; }
}

public sealed class WebSnippetVariable
{
    public string Name { get; set; } = string.Empty;
    public string? Default { get; set; }
    public string? Description { get; set; }

    /// <summary>Spec 027 T008: optional hover tooltip, mirroring the engine's <c>SnippetVariable.Tooltip</c>.</summary>
    public string? Tooltip { get; set; }
}

internal sealed class SnippetStore : ISnippetStore
{
    private const string CapabilitySnippetsWrite = "snippets.write";

    private static readonly Dictionary<string, WebSnippet> BuiltIns = BuildBuiltIns();
    private readonly IIndexedDbAdapter _store;
    private readonly IEngineBridge? _bridge;
    private bool IsTeam => _bridge?.TeamMode == TeamStates.On;

    /// <inheritdoc />
    public event Action? Changed;

    public void NotifyChanged() => Changed?.Invoke();

    public string Failure(Exception exception) =>
        IsTeam && exception is not (UnansweredException or EngineRefusedException or IOException or JsonException or Microsoft.JSInterop.JSException) ? "Can't reach the AKML server." : exception.Message;

    public SnippetStore(IIndexedDbAdapter store) : this(store, null) { }

    public SnippetStore(IIndexedDbAdapter store, IEngineBridge? bridge)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _bridge = bridge;   // optional -- when null, save/delete are local-only
    }

    public async Task<IReadOnlyList<WebSnippet>> ListAsync()
    {
        if (IsTeam) return await ListTeamAsync().ConfigureAwait(false);
        var snippetEntries = await _store.ListAsync(StoreNames.Snippets).ConfigureAwait(false);

        var userSnippets = snippetEntries
            .Select(kv => SafeDeserialize(kv.Value))
            .Where(s => s != null)
            .Cast<WebSnippet>()
            .OrderBy(s => s.Metadata.Title, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var output = new List<WebSnippet>(BuiltIns.Count + userSnippets.Count);
        output.AddRange(BuiltIns.Values.OrderBy(s => s.Metadata.Title, StringComparer.OrdinalIgnoreCase));
        output.AddRange(userSnippets);
        return output;
    }

    public async Task<WebSnippet?> GetByIdAsync(string id)
    {
        if (string.IsNullOrEmpty(id)) return null;
        if (BuiltIns.TryGetValue(id, out var builtIn)) return builtIn;
        if (IsTeam) return (await ListTeamAsync().ConfigureAwait(false)).FirstOrDefault(s => s.Metadata.Id == id);
        var raw = await _store.GetAsync(StoreNames.Snippets, id).ConfigureAwait(false);
        return string.IsNullOrEmpty(raw) ? null : SafeDeserialize(raw!);
    }

    public async Task<WebSnippet?> GetByShortcodeAsync(string shortcode)
    {
        if (string.IsNullOrEmpty(shortcode)) return null;
        var all = await ListAsync().ConfigureAwait(false);
        // before a connection has a kind, the SQL Server snippet of that name wins (what it always was)
        return all.OrderBy(s => s.Metadata.Kind).FirstOrDefault(s =>
            string.Equals(s.Metadata.Shortcode, shortcode, StringComparison.OrdinalIgnoreCase));
    }

    public async Task<IReadOnlyList<WebSnippet>> ListAsync(DatabaseKind kind)
    {
        var all = await ListAsync().ConfigureAwait(false);
        return all.Where(s => s.Metadata.Kind == (int)kind).ToList();
    }

    public async Task<WebSnippet?> GetByShortcodeAsync(string shortcode, DatabaseKind kind)
    {
        if (string.IsNullOrEmpty(shortcode)) return null;
        var ofKind = await ListAsync(kind).ConfigureAwait(false);
        return ofKind.FirstOrDefault(s => string.Equals(s.Metadata.Shortcode, shortcode, StringComparison.OrdinalIgnoreCase));
    }

    public async Task SaveAsync(WebSnippet snippet)
    {
        if (snippet == null) throw new ArgumentNullException(nameof(snippet));
        if (string.IsNullOrEmpty(snippet.Metadata.Id))
        {
            snippet.Metadata.Id = Guid.NewGuid().ToString();
        }
        if (snippet.IsReadOnly)
        {
            throw new InvalidOperationException("Built-in snippets cannot be modified.");
        }

        var json = JsonSerializer.Serialize(snippet);
        if (IsTeam)
        {
            SnippetSaveResponse response;
            try
            {
                response = await _bridge!.SendAsync<SnippetSaveRequest,SnippetSaveResponse>(MessageTypes.SnippetSave,
                    new() { SnippetJson = EngineJson(snippet) }, CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception ex) when (LostAnswer.Unanswered(ex)) { throw LostAnswer.Of(LostAnswer.OfSnippetSave, ex); }
            if (!response.Success) throw new EngineRefusedException(response.ErrorMessage ?? "The snippet could not be saved.");
            Changed?.Invoke(); return;
        }

        // Always persist locally first so the next ListAsync sees the update even when
        // the bridge is down.
        await _store.SetAsync(StoreNames.Snippets, snippet.Metadata.Id!, json).ConfigureAwait(false);
        Changed?.Invoke();   // spec 047 (SN-001): completion reads the list again

        // T115 -- if the bridge is open AND the engine advertises snippets.write,
        // propagate the save. Bridge failures are silent (the local copy is the
        // source of truth in the web edition).
        if (IsBridgeSnippetWriteAvailable())
        {
            try
            {
                var isNew = await IsLocallyNewAsync(snippet.Metadata.Id!).ConfigureAwait(false);
                await _bridge!.SendAsync<SnippetSaveRequest, SnippetSaveResponse>(
                    MessageTypes.SnippetSave,
                    new SnippetSaveRequest { SnippetJson = EngineJson(snippet), IsNew = isNew },
                    CancellationToken.None).ConfigureAwait(false);
            }
            catch
            {
                // Best-effort -- local save already succeeded; the engine catches up
                // on the next save attempt.
            }
        }
    }

    public async Task DeleteAsync(string id)
    {
        if (string.IsNullOrEmpty(id)) return;
        if (BuiltIns.ContainsKey(id))
        {
            throw new InvalidOperationException("Built-in snippets cannot be deleted.");
        }

        if (IsTeam)
        {
            SnippetDeleteResponse response;
            try
            {
                response = await _bridge!.SendAsync<SnippetDeleteRequest,SnippetDeleteResponse>(MessageTypes.SnippetDelete,
                    new() { SnippetId = id }, CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception ex) when (LostAnswer.Unanswered(ex)) { throw LostAnswer.Of(LostAnswer.OfSnippetDelete, ex); }
            if (!response.Success) throw new EngineRefusedException(response.ErrorMessage ?? "The snippet could not be deleted.");
            Changed?.Invoke(); return;
        }

        await _store.DeleteAsync(StoreNames.Snippets, id).ConfigureAwait(false);
        Changed?.Invoke();   // spec 047 (SN-001)

        if (IsBridgeSnippetWriteAvailable())
        {
            try
            {
                await _bridge!.SendAsync<SnippetDeleteRequest, SnippetDeleteResponse>(
                    MessageTypes.SnippetDelete,
                    new SnippetDeleteRequest { SnippetId = id },
                    CancellationToken.None).ConfigureAwait(false);
            }
            catch
            {
                // Best-effort -- local delete already succeeded.
            }
        }
    }

    /// <summary>
    /// True iff the bridge is open AND the engine advertises the
    /// `snippets.write` capability. UI test 2026-12-29, RT-14: not after Team mode was turned off. The engine then keeps the owner's
    /// snippets for the next time, and this browser's older copy replaced them.
    /// </summary>
    private bool IsBridgeSnippetWriteAvailable() =>
        _bridge != null &&
        _bridge.State == BridgeState.Open &&
        _bridge.TeamMode != TeamStates.Off &&
        Array.IndexOf(_bridge.EngineCapabilities, CapabilitySnippetsWrite) >= 0;

    private async Task<IReadOnlyList<WebSnippet>> ListTeamAsync()
    {
        var result = new List<WebSnippet>();
        var replies = await Task.WhenAll(new[] { 0, 1 }.Select(kind => _bridge!.SendAsync<SnippetListRequest,SnippetListResponse>(MessageTypes.SnippetList,
            new() { Kind = kind, IncludeContent = true }, CancellationToken.None))).ConfigureAwait(false);   // together: the popup may wait for them (CB-5)
        for (var kind = 0; kind < replies.Length; kind++)
        {
            foreach (var entry in replies[kind].Snippets)
            {
                if (entry.SnippetJson == null) continue;
                var item = JsonSerializer.Deserialize<WebSnippet>(entry.SnippetJson, new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
                if (item == null) continue;
                item.Source = entry.Source; item.Metadata.Id = entry.Id; item.Metadata.Shortcode = entry.Shortcode;
                item.Metadata.Title = entry.Name; item.Metadata.Kind = kind; result.Add(item);
            }
        }
        result.AddRange(BuiltIns.Values.Where(b => !result.Any(s => s.IsBuiltIn && s.Metadata.Shortcode == b.Metadata.Shortcode && s.Metadata.Kind == b.Metadata.Kind)));
        return result.OrderBy(s => s.IsBuiltIn ? 3 : s.Source).ThenBy(s => s.Metadata.Title, StringComparer.OrdinalIgnoreCase).ToArray();
    }
    private static string EngineJson(WebSnippet snippet)
    {
        var root = JsonSerializer.SerializeToNode(snippet, new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase })!;
        root["metadata"]!["name"] = snippet.Metadata.Title;
        root["metadata"]!["dialect"] = snippet.Metadata.Kind == 1 ? "postgresql" : "sqlserver";
        return root.ToJsonString();
    }

    /// <summary>
    /// Used by the bridge's SnippetSaveRequest.IsNew flag. We treat any save where
    /// the local store didn't already have the id as "new" from the engine's
    /// perspective -- this maps to the engine's existing create-vs-update branch.
    /// </summary>
    private Task<bool> IsLocallyNewAsync(string id) =>
        Task.FromResult(false);   // we just wrote it; conservatively false to take the update path.

    private static WebSnippet? SafeDeserialize(string json)
    {
        try { return JsonSerializer.Deserialize<WebSnippet>(json); }
        catch (JsonException) { return null; }
    }

    /// <summary>
    /// Spec 027 (M5 offline closure) T009 / FR-001: the curated built-in snippet set,
    /// synthesised programmatically (the same convention <see cref="ProfileStore"/> uses for
    /// built-in profiles — no MSBuild EmbeddedResource gymnastics for the WASM bundle). The
    /// set is the in-repo source of record: the engine ships no canonical <c>.akmlsnippet</c>
    /// files (it loads built-ins from an installer-placed directory at runtime), so this is
    /// defined fresh per spec 027 §Assumptions.
    ///
    /// <para>
    /// <b>Placeholder syntax is the ENGINE-NATIVE form</b> (confirmed against
    /// <c>AkmlSql.Engine.Snippets.PlaceholderParser</c>, regex <c>\$([A-Za-z_]\w*)\$</c>): a
    /// tab-stop / variable is <c>$Name$</c> — it must start with a letter or underscore, so a
    /// numbered <c>$1$</c> is NOT valid; use descriptive names like <c>$table$</c>. The final
    /// caret is <c>$CURSOR$</c>; the selection slot for surround-with is <c>$SELECTEDTEXT$</c>.
    /// We do NOT use the VS-Code/CodeMirror <c>${1:label}</c> / <c>$selected$</c> dialect — the
    /// editor's <c>expandSnippet</c> translates <c>$Name$</c> to CM6 placeholders at expand
    /// time, so a web-authored snippet exported as <c>.akmlsnippet</c> ALSO expands correctly
    /// on the engine/WPF surface (FR-006 / SC-002 cross-surface fidelity). Default text for a
    /// named stop comes from the matching <see cref="WebSnippetVariable"/> (else the name).
    /// </para>
    /// </summary>
    private static (string Shortcode, string Title, string Desc, string[] Tags, (string Name, string Default)[] Vars, string[] Body)[] PostgresDefinitions() => new[]
    {
        ("ssf", "SELECT * FROM", "SELECT every column of a table", new[] { "select" }, new[] { ("table", "table") }, new[] { "SELECT * FROM $table$$CURSOR$;" }),
        ("sel", "SELECT columns", "SELECT with WHERE, ORDER BY and LIMIT", new[] { "select" }, new[] { ("columns", "columns"), ("table", "table"), ("condition", "condition") },
            new[] { "SELECT $columns$", "FROM $table$", "WHERE $condition$", "ORDER BY $CURSOR$", "LIMIT 100;" }),
        ("ins", "INSERT INTO", "INSERT ... VALUES ... RETURNING", new[] { "insert" }, new[] { ("table", "table"), ("columns", "columns"), ("values", "values") },
            new[] { "INSERT INTO $table$ ($columns$)", "VALUES ($values$)", "RETURNING *;" }),
        ("upd", "UPDATE SET", "UPDATE ... SET ... WHERE ... RETURNING", new[] { "update" }, new[] { ("table", "table"), ("column", "column"), ("value", "value"), ("condition", "condition") },
            new[] { "UPDATE $table$", "SET $column$ = $value$", "WHERE $condition$", "RETURNING *;" }),
        ("del", "DELETE FROM", "DELETE FROM ... WHERE ... RETURNING", new[] { "delete" }, new[] { ("table", "table"), ("condition", "condition") },
            new[] { "DELETE FROM $table$", "WHERE $condition$", "RETURNING *;" }),
        ("cte", "Common Table Expression", "WITH ... AS (SELECT ...) SELECT ...", new[] { "cte", "with" }, new[] { ("name", "my_cte"), ("query", "SELECT 1") },
            new[] { "WITH $name$ AS (", "    $query$", ")", "SELECT * FROM $name$;" }),
        ("crt", "CREATE TABLE", "CREATE TABLE with an identity key and a timestamp", new[] { "create", "table" }, new[] { ("name", "my_table") },
            new[] { "CREATE TABLE $name$ (", "    id bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,", "    created_at timestamptz NOT NULL DEFAULT now()", ");" }),
        ("cix", "CREATE INDEX", "CREATE INDEX on a table", new[] { "create", "index" }, new[] { ("name", "ix_name"), ("table", "table"), ("columns", "column") },
            new[] { "CREATE INDEX $name$ ON $table$ ($columns$);" }),
        ("cfn", "CREATE FUNCTION", "CREATE OR REPLACE FUNCTION in PL/pgSQL", new[] { "create", "function" }, new[] { ("name", "my_function") },
            new[] { "CREATE OR REPLACE FUNCTION $name$()", "RETURNS void", "LANGUAGE plpgsql", "AS $$", "BEGIN", "    $CURSOR$", "END;", "$$;" }),
        ("cvi", "CREATE VIEW", "CREATE OR REPLACE VIEW", new[] { "create", "view" }, new[] { ("name", "my_view"), ("query", "SELECT 1") },
            new[] { "CREATE OR REPLACE VIEW $name$ AS", "$query$;" }),
        ("txn", "Transaction block", "BEGIN ... COMMIT", new[] { "transaction" }, Array.Empty<(string, string)>(), new[] { "BEGIN;", "$CURSOR$", "COMMIT;" }),
    };

    private static Dictionary<string, WebSnippet> BuildBuiltIns()
    {
        var defs = new (string Shortcode, string Title, string Desc, string[] Tags, bool Surrounds,
                        (string Name, string Default)[] Vars, string[] Body)[]
        {
            ("ssf", "SELECT * FROM", "SELECT * FROM a table", new[] { "select" }, false,
                new[] { ("table", "table") },
                new[] { "SELECT * FROM $table$$CURSOR$;" }),

            ("sel", "SELECT columns", "SELECT a column list with a WHERE clause", new[] { "select" }, false,
                new[] { ("columns", "columns"), ("table", "table"), ("condition", "condition") },
                new[] { "SELECT $columns$", "FROM $table$", "WHERE $condition$;" }),

            ("cte", "Common Table Expression", "A WITH ... AS (SELECT ...) skeleton", new[] { "cte", "with" }, false,
                new[] { ("name", "MyCte"), ("query", "SELECT 1") },
                new[] { "WITH $name$ AS (", "    $query$", ")", "SELECT * FROM $name$;" }),

            ("ins", "INSERT INTO", "INSERT INTO with an explicit column list", new[] { "insert" }, false,
                new[] { ("table", "table"), ("columns", "columns"), ("values", "values") },
                new[] { "INSERT INTO $table$ ($columns$)", "VALUES ($values$);" }),

            ("upd", "UPDATE SET", "UPDATE ... SET ... WHERE", new[] { "update" }, false,
                new[] { ("table", "table"), ("column", "column"), ("value", "value"), ("condition", "condition") },
                new[] { "UPDATE $table$", "SET $column$ = $value$", "WHERE $condition$;" }),

            ("del", "DELETE FROM", "DELETE FROM ... WHERE (guarded with a WHERE)", new[] { "delete" }, false,
                new[] { ("table", "table"), ("condition", "condition") },
                new[] { "DELETE FROM $table$", "WHERE $condition$;" }),

            ("ij", "INNER JOIN", "An INNER JOIN ... ON clause", new[] { "join" }, false,
                new[] { ("table", "table"), ("alias", "alias"), ("condition", "condition") },
                new[] { "INNER JOIN $table$ AS $alias$", "    ON $condition$" }),

            ("crproc", "CREATE PROCEDURE", "A stored-procedure skeleton", new[] { "ddl", "procedure" }, false,
                new[] { ("name", "dbo.MyProcedure"), ("param", "@param int") },
                new[]
                {
                    "CREATE PROCEDURE $name$",
                    "    $param$",
                    "AS",
                    "BEGIN",
                    "    SET NOCOUNT ON;",
                    "    $CURSOR$",
                    "END;",
                }),

            // ── surround-with snippets: $SELECTEDTEXT$ is replaced by the current selection ──
            ("beginend", "Surround with BEGIN/END", "Wrap the selection in a BEGIN ... END block",
                new[] { "surround", "block" }, true,
                Array.Empty<(string, string)>(),
                new[] { "BEGIN", "    $SELECTEDTEXT$", "END;" }),

            ("iftest", "Surround with IF", "Wrap the selection in an IF block",
                new[] { "surround", "control" }, true,
                new[] { ("condition", "condition") },
                new[] { "IF $condition$", "BEGIN", "    $SELECTEDTEXT$", "END;" }),

            ("try", "Surround with TRY/CATCH", "Wrap the selection in a TRY ... CATCH block",
                new[] { "surround", "error" }, true,
                Array.Empty<(string, string)>(),
                new[]
                {
                    "BEGIN TRY",
                    "    $SELECTEDTEXT$",
                    "END TRY",
                    "BEGIN CATCH",
                    "    $CURSOR$",
                    "END CATCH;",
                }),
        };

        var map = new Dictionary<string, WebSnippet>(StringComparer.Ordinal);
        foreach (var d in defs)
        {
            var id = "builtin." + d.Shortcode;
            map[id] = new WebSnippet
            {
                Metadata = new WebSnippetMetadata
                {
                    Id = id,
                    Shortcode = d.Shortcode,
                    Title = d.Title,
                    Description = d.Desc,
                    Author = "AKML SQL",
                    Tags = d.Tags,
                    SurroundsWith = d.Surrounds,
                },
                Variables = d.Vars.Select(v => new WebSnippetVariable { Name = v.Name, Default = v.Default }).ToArray(),
                Body = d.Body,
            };
        }

        // Spec 042 (FR-066): the same shortcodes in PostgreSQL syntax, for a PostgreSQL connection.
        foreach (var d in PostgresDefinitions())
        {
            var id = "builtin.pg." + d.Shortcode;
            map[id] = new WebSnippet
            {
                Metadata = new WebSnippetMetadata { Id = id, Shortcode = d.Shortcode, Title = d.Title, Description = d.Desc, Author = "AKML SQL", Tags = d.Tags, Kind = (int)DatabaseKind.PostgreSql },
                Variables = d.Vars.Select(v => new WebSnippetVariable { Name = v.Name, Default = v.Default }).ToArray(),
                Body = d.Body,
            };
        }
        return map;
    }
}
