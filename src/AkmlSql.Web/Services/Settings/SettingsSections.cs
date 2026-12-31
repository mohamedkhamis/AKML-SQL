using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using AkmlSql.Core.Config;

namespace AkmlSql.Web.Services.Settings;

// Spec 041 (research R46–R49, data-model.md §1.5) — the exportable sections. Each reads and writes only its own
// preference store, so an export can never carry a key, a password, a pairing token, a connection, the schema
// cache, snippets, history, chat, the document or the log (SC-013): those stores are never touched here.

internal sealed class GeneralSettingsSection : ISettingsSection
{
    private readonly IThemeService _theme;

    public GeneralSettingsSection(IThemeService theme) => _theme = theme ?? throw new ArgumentNullException(nameof(theme));

    public string Id => SettingsCatalog.General;
    public string Title => "General";
    public string ExportKey => "general";

    public Task<IReadOnlyList<string>> DescribeResetAsync() =>
        Task.FromResult<IReadOnlyList<string>>(new[] { "The theme goes back to System (it follows Windows)." });

    public Task ResetAsync() => _theme.ResetAsync();

    public async Task<object> ExportAsync()
    {
        await _theme.InitializeAsync().ConfigureAwait(false);
        return new GeneralDto { Theme = _theme.Current };
    }

    public async Task<int> ImportAsync(JsonElement section)
    {
        var dto = SettingsJson.Read<GeneralDto>(section);
        if (dto == null) return 1;
        await _theme.InitializeAsync().ConfigureAwait(false);
        if (dto.Theme is { } mode) await _theme.SetAsync(mode).ConfigureAwait(false);
        return SettingsJson.CountUnknown(dto);
    }

    public sealed class GeneralDto : SettingsDto
    {
        public ThemeMode? Theme { get; set; }
    }
}

internal sealed class EditorSettingsSection : ISettingsSection
{
    private readonly IEditorSettingsStore _store;

    public EditorSettingsSection(IEditorSettingsStore store) => _store = store ?? throw new ArgumentNullException(nameof(store));

    public string Id => SettingsCatalog.Editor;
    public string Title => "Editor";
    public string ExportKey => "editor";
    public Task ReloadAsync() => _store.ReloadAsync();

    public Task<IReadOnlyList<string>> DescribeResetAsync() =>
        Task.FromResult<IReadOnlyList<string>>(new[] { "Editor font, font size, word wrap and tab size go back to the default font, 13 px, off and 4." });

    public Task ResetAsync() => _store.ResetAsync();

    public async Task<object> ExportAsync()
    {
        var s = await _store.GetAsync().ConfigureAwait(false);
        return new EditorDto { FontSize = s.FontSize, WordWrap = s.WordWrap, TabSize = s.TabSize, FontFamily = s.FontFamily };
    }

    public async Task<int> ImportAsync(JsonElement section)
    {
        var dto = SettingsJson.Read<EditorDto>(section);
        if (dto == null) return 1;
        var current = await _store.GetAsync().ConfigureAwait(false);
        await _store.SetAsync(new EditorSettings
        {
            FontSize = dto.FontSize ?? current.FontSize,
            WordWrap = dto.WordWrap ?? current.WordWrap,
            TabSize = dto.TabSize ?? current.TabSize,
            FontFamily = dto.FontFamily ?? current.FontFamily,
        }).ConfigureAwait(false);
        return SettingsJson.CountUnknown(dto);
    }

    public sealed class EditorDto : SettingsDto
    {
        public int? FontSize { get; set; }
        public bool? WordWrap { get; set; }
        public int? TabSize { get; set; }

        /// <summary>Spec 043: by name (<c>cascadiaMono</c>); absent in an older export, which keeps the current font.</summary>
        public EditorFontFamily? FontFamily { get; set; }
    }
}

internal sealed class FormatSettingsSection : ISettingsSection
{
    private readonly IProfileStore _profiles;

    public FormatSettingsSection(IProfileStore profiles) => _profiles = profiles ?? throw new ArgumentNullException(nameof(profiles));

    public string Id => SettingsCatalog.Format;
    public string Title => "Format";
    public string ExportKey => "format";

    public async Task<IReadOnlyList<string>> DescribeResetAsync()
    {
        var name = (await _profiles.GetAsync(ProfileStore.DefaultActiveId).ConfigureAwait(false))?.Name ?? "the default style";
        return new[] { $"The active style goes back to {name}." };
    }

    public Task ResetAsync() => _profiles.ResetActiveAsync();

    public async Task<object> ExportAsync() =>
        new FormatDto { ActiveStyleId = await _profiles.GetActiveIdAsync().ConfigureAwait(false) };

    public async Task<int> ImportAsync(JsonElement section)
    {
        var dto = SettingsJson.Read<FormatDto>(section);
        if (dto == null) return 1;
        int skipped = SettingsJson.CountUnknown(dto);
        if (!string.IsNullOrEmpty(dto.ActiveStyleId))
        {
            // A style this browser does not have (a user style from another browser) is skipped.
            if (await _profiles.GetAsync(dto.ActiveStyleId!).ConfigureAwait(false) != null)
                await _profiles.SetActiveIdAsync(dto.ActiveStyleId!).ConfigureAwait(false);
            else
                skipped++;
        }
        return skipped;
    }

    public sealed class FormatDto : SettingsDto
    {
        public string? ActiveStyleId { get; set; }
    }
}

internal sealed class QueriesSettingsSection : ISettingsSection
{
    private readonly IExecutionSettingsStore _store;

    public QueriesSettingsSection(IExecutionSettingsStore store) => _store = store ?? throw new ArgumentNullException(nameof(store));

    public string Id => SettingsCatalog.Queries;
    public string Title => "Queries";
    public string ExportKey => "queries";
    public Task ReloadAsync() => _store.ReloadAsync();

    public Task<IReadOnlyList<string>> DescribeResetAsync() =>
        Task.FromResult<IReadOnlyList<string>>(new[]
        {
            "The default row limit and command timeout go back to 1,000 rows and 30 seconds.",
            "Show column types and Retain line breaks on copy or save are switched off.",
            "The toolbar's row limit and timeout for this session are dropped.",
        });

    public Task ResetAsync() => _store.ResetAsync();

    public async Task<object> ExportAsync()
    {
        var s = await _store.GetAsync().ConfigureAwait(false);
        return new QueriesDto
        {
            MaxRows = s.MaxRows,
            CommandTimeoutSeconds = s.CommandTimeoutSeconds,
            ShowColumnTypes = s.ShowColumnTypes,
            RetainLineBreaksOnCopy = s.RetainLineBreaksOnCopy,
        };
    }

    public async Task<int> ImportAsync(JsonElement section)
    {
        var dto = SettingsJson.Read<QueriesDto>(section);
        if (dto == null) return 1;
        var current = await _store.GetAsync().ConfigureAwait(false);
        await _store.SetAsync(new ExecutionSettings
        {
            MaxRows = Math.Clamp(dto.MaxRows ?? current.MaxRows, 1, 100_000),
            CommandTimeoutSeconds = Math.Clamp(dto.CommandTimeoutSeconds ?? current.CommandTimeoutSeconds, 1, 600),
            ShowColumnTypes = dto.ShowColumnTypes ?? current.ShowColumnTypes,
            RetainLineBreaksOnCopy = dto.RetainLineBreaksOnCopy ?? current.RetainLineBreaksOnCopy,
        }).ConfigureAwait(false);
        return SettingsJson.CountUnknown(dto);
    }

    public sealed class QueriesDto : SettingsDto
    {
        public int? MaxRows { get; set; }
        public int? CommandTimeoutSeconds { get; set; }
        public bool? ShowColumnTypes { get; set; }
        public bool? RetainLineBreaksOnCopy { get; set; }
    }
}

internal sealed class CodeAnalysisSettingsSection : ISettingsSection
{
    private readonly IAnalysisSettingsStore _store;

    public CodeAnalysisSettingsSection(IAnalysisSettingsStore store) => _store = store ?? throw new ArgumentNullException(nameof(store));

    public string Id => SettingsCatalog.CodeAnalysis;
    public string Title => "Code analysis";
    public string ExportKey => "codeAnalysis";
    public Task ReloadAsync() => _store.ReloadAsync();

    public async Task<IReadOnlyList<string>> DescribeResetAsync()
    {
        var s = await _store.GetAsync().ConfigureAwait(false);
        var lines = new List<string> { "Code analysis is switched on, with Re-analyse after format, every Problems filter, and advisory findings as a margin marker only." };
        int suppressed = s.RuleOverrides.Count(kv => string.Equals(kv.Value, "off", StringComparison.OrdinalIgnoreCase));
        int remapped = s.RuleOverrides.Count - suppressed;
        if (suppressed > 0) lines.Add(suppressed == 1 ? "1 suppressed rule comes back." : $"{suppressed} suppressed rules come back.");
        if (remapped > 0) lines.Add(remapped == 1 ? "1 rule gets its own severity back." : $"{remapped} rules get their own severity back.");
        return lines;
    }

    public Task ResetAsync() => _store.ResetAsync();

    public async Task<object> ExportAsync()
    {
        var s = await _store.GetAsync().ConfigureAwait(false);
        return new CodeAnalysisDto
        {
            Enabled = s.Enabled,
            AutoAnalyseOnFormat = s.AutoAnalyseOnFormat,
            ProblemsFilter = new ProblemsFilterDto { ShowInfo = s.ProblemsFilter.ShowInfo, ShowWarning = s.ProblemsFilter.ShowWarning, ShowError = s.ProblemsFilter.ShowError },
            RuleOverrides = new Dictionary<string, string>(s.RuleOverrides, StringComparer.Ordinal),   // keys verbatim (R48)
            AdvisoryDisplay = s.AdvisoryDisplay,
        };
    }

    public async Task<int> ImportAsync(JsonElement section)
    {
        var dto = SettingsJson.Read<CodeAnalysisDto>(section);
        if (dto == null) return 1;
        var current = await _store.GetAsync().ConfigureAwait(false);
        var next = new WebAnalysisSettings
        {
            Enabled = dto.Enabled ?? current.Enabled,
            AutoAnalyseOnFormat = dto.AutoAnalyseOnFormat ?? current.AutoAnalyseOnFormat,
            ProblemsFilter = dto.ProblemsFilter == null
                ? current.ProblemsFilter
                : new ProblemsFilter
                {
                    ShowInfo = dto.ProblemsFilter.ShowInfo ?? current.ProblemsFilter.ShowInfo,
                    ShowWarning = dto.ProblemsFilter.ShowWarning ?? current.ProblemsFilter.ShowWarning,
                    ShowError = dto.ProblemsFilter.ShowError ?? current.ProblemsFilter.ShowError,
                },
            RuleOverrides = dto.RuleOverrides != null
                ? new Dictionary<string, string>(dto.RuleOverrides, StringComparer.Ordinal)
                : current.RuleOverrides,
            AdvisoryDisplay = dto.AdvisoryDisplay == null
                ? current.AdvisoryDisplay
                : string.Equals(dto.AdvisoryDisplay, WebAnalysisSettings.Underline, StringComparison.Ordinal)
                    ? WebAnalysisSettings.Underline
                    : WebAnalysisSettings.MarkerOnly,
        };
        await _store.SetAsync(next).ConfigureAwait(false);
        return SettingsJson.CountUnknown(dto);
    }

    public sealed class CodeAnalysisDto : SettingsDto
    {
        public bool? Enabled { get; set; }
        public bool? AutoAnalyseOnFormat { get; set; }
        public ProblemsFilterDto? ProblemsFilter { get; set; }
        public Dictionary<string, string>? RuleOverrides { get; set; }

        /// <summary>Spec 047: "marker" or "underline" (absent in an export from before it).</summary>
        public string? AdvisoryDisplay { get; set; }
    }

    public sealed class ProblemsFilterDto : SettingsDto
    {
        public bool? ShowInfo { get; set; }
        public bool? ShowWarning { get; set; }
        public bool? ShowError { get; set; }
    }
}

internal sealed class AiAssistanceSettingsSection : ISettingsSection
{
    private readonly IAiKeyVault _vault;
    private readonly IAiPreference _preference;
    private readonly IAiFeatureSettings _features;

    public AiAssistanceSettingsSection(IAiKeyVault vault, IAiPreference preference, IAiFeatureSettings features)
    {
        _vault = vault ?? throw new ArgumentNullException(nameof(vault));
        _preference = preference ?? throw new ArgumentNullException(nameof(preference));
        _features = features ?? throw new ArgumentNullException(nameof(features));
    }

    public string Id => SettingsCatalog.AiAssistance;
    public string Title => "AI assistance";
    public string ExportKey => "aiAssistance";
    public Task ReloadAsync() => _features.ReloadAsync();

    public async Task<IReadOnlyList<string>> DescribeResetAsync()
    {
        var providers = await _vault.ListAsync().ConfigureAwait(false);
        var lines = new List<string>();
        lines.Add(providers.Count switch
        {
            0 => "No AI agents are configured.",
            1 => "This removes your AI agent and its key.",
            _ => $"This removes your {providers.Count.ToString(CultureInfo.InvariantCulture)} AI agents and their keys.",
        });
        lines.Add("Privacy modes and ghost text go back to their defaults.");
        lines.Add("Chat history is kept.");
        return lines;
    }

    public async Task ResetAsync()
    {
        // Through RemoveAsync, one agent at a time, so each key goes through the zeroise path.
        foreach (var p in await _vault.ListAsync().ConfigureAwait(false))
            await _vault.RemoveAsync(string.IsNullOrEmpty(p.Id) ? p.ProviderId : p.Id).ConfigureAwait(false);
        await _preference.SetActiveAsync(string.Empty).ConfigureAwait(false);
        await _features.ResetAsync().ConfigureAwait(false);
    }

    public async Task<object> ExportAsync()
    {
        var providers = await _vault.ListAsync().ConfigureAwait(false);
        var f = await _features.GetAsync().ConfigureAwait(false);
        var active = await _preference.GetActiveAsync().ConfigureAwait(false);
        return new AiAssistanceDto
        {
            // Name, model and endpoint only: the config list never holds key material (R49), and an address is
            // written without the parts that can hold a key.
            Providers = providers.Select(p => new ProviderDto
            {
                AgentId = string.IsNullOrEmpty(p.Id) ? null : p.Id,
                ProviderId = p.ProviderId,
                DisplayName = p.DisplayName,
                Model = p.Model,
                Endpoint = WithoutSecretParts(p.Endpoint),
                Enabled = p.Enabled ? null : false,
            }).ToList(),
            ActiveProviderId = string.IsNullOrEmpty(active) ? null : active,
            Privacy = new PrivacyDto { GlobalDefaultMode = f.GlobalDefaultMode, FeatureModeOverrides = new Dictionary<string, AiPrivacyMode>(f.FeatureModeOverrides, StringComparer.Ordinal) },
            GhostText = new GhostTextDto { Enabled = f.GhostTextEnabled, DelayMs = f.GhostTextDelayMs, MaxRequestsPer3s = f.GhostTextMaxRequestsPer3s },
        };
    }

    public async Task<IReadOnlyList<string>> DescribeExportAsync()
    {
        var lines = new List<string>();
        foreach (var p in await _vault.ListAsync().ConfigureAwait(false))
        {
            var exported = WithoutSecretParts(p.Endpoint);
            if (exported != p.Endpoint)
                lines.Add($"The address of {Quoted(p.DisplayName)} is in the file without the part that can hold a key (after “?” or before “@”). "
                          + "In another browser, enter the full address after the import.");
            if (HasLongCodeInPath(exported))
                lines.Add($"The address of {Quoted(p.DisplayName)} is in the file as you typed it, with a long code in its path. "
                          + "If that code is a key, remove it from the file before you share it.");
        }
        return lines;
    }

    /// <summary>
    /// AI-16: a key can be in the path as well ("…/k/4f9a8b7c…/v1"), but so can an account or a deployment that the address needs,
    /// so it is named and not cut out. A code is a GUID, or 16 or more letters and digits in a row that are not one word.
    /// </summary>
    private static bool HasLongCodeInPath(string? endpoint)
    {
        if (string.IsNullOrEmpty(endpoint)) return false;
        int host = endpoint.IndexOf("://", StringComparison.Ordinal);
        int path = endpoint.IndexOf('/', host < 0 ? 0 : host + 3);
        if (path < 0) return false;
        return endpoint.Substring(path).Split('?')[0].Split('/').Any(part => Guid.TryParse(part, out _)
            || part.Split('-', '_', '.', '~', ':').Any(run => run.Length >= 16 && run.Any(char.IsAsciiDigit) && run.Any(char.IsAsciiLetter)));
    }

    /// <summary>
    /// UI test 2026-12-29, AI-16: some services take the key in the address ("…/v1?api_key=…", "https://user:key@…"), and the export
    /// promises to hold none. The user part, the query and the fragment are left out; only Azure's <c>api-version</c> stays, which
    /// its address needs. Works on the text, so an address that is not a URL is covered too.
    /// </summary>
    internal static string? WithoutSecretParts(string? endpoint)
    {
        if (string.IsNullOrEmpty(endpoint)) return endpoint;
        var address = endpoint;
        var query = string.Empty;
        int cut = address.IndexOfAny(new[] { '?', '#' });
        if (cut >= 0)
        {
            if (address[cut] == '?')
            {
                var version = address.Substring(cut + 1).Split('#')[0].Split('&')
                    .FirstOrDefault(x => x.StartsWith("api-version=", StringComparison.OrdinalIgnoreCase));
                if (version != null) query = "?" + version;
            }
            address = address.Substring(0, cut);
        }
        int host = address.IndexOf("://", StringComparison.Ordinal);
        host = host < 0 ? 0 : host + 3;
        int path = address.IndexOf('/', host);
        int at = address.Substring(host, (path < 0 ? address.Length : path) - host).LastIndexOf('@');
        return address.Remove(host, at + 1) + query;
    }

    public Task<int> ImportAsync(JsonElement section) => ImportAsync(section, new List<string>());

    public async Task<int> ImportAsync(JsonElement section, ICollection<string> notes)
    {
        var dto = SettingsJson.Read<AiAssistanceDto>(section);
        if (dto == null) return 1;
        int skipped = SettingsJson.CountUnknown(dto);

        var here = new Dictionary<string, AiProviderConfig>(StringComparer.Ordinal);
        foreach (var p in await _vault.ListAsync().ConfigureAwait(false)) here[p.Id] = p;
        var leftOut = new Dictionary<string, string>(StringComparer.Ordinal);
        var inFile = new HashSet<string>(StringComparer.Ordinal);
        foreach (var p in dto.Providers ?? new List<ProviderDto>())
        {
            if (string.IsNullOrWhiteSpace(p.ProviderId) || string.IsNullOrWhiteSpace(p.Model)) { skipped++; continue; }
            // Never a key: an existing one is kept, a new agent "Needs key" (R49). A file from before
            // agents had ids carries none: the provider id is the agent id, as it was then.
            var agent = new AiProviderConfig
            {
                Id = string.IsNullOrWhiteSpace(p.AgentId) ? p.ProviderId! : p.AgentId!,
                ProviderId = p.ProviderId!,
                DisplayName = p.DisplayName ?? p.ProviderId!,
                Model = p.Model!,
                Endpoint = p.Endpoint,
                Enabled = p.Enabled ?? true,
            };
            here.TryGetValue(agent.Id, out var before);
            inFile.Add(agent.Id);
            // UI test 2026-12-29, AI-15: the list has the same limit here as in Settings and SSMS. An agent it has already takes no new place.
            if (before == null && !AiAgentResolver.CanAddAgent(here.Count))
            {
                leftOut[agent.Id] = agent.DisplayName;
                continue;
            }
            // The file has the address without the part that can hold a key; the one stored here is kept, as its key is.
            if (before != null && before.ProviderId == agent.ProviderId && WithoutSecretParts(before.Endpoint) == agent.Endpoint)
                agent.Endpoint = before.Endpoint;
            await _vault.UpsertConfigAsync(agent).ConfigureAwait(false);
            agent.HasKey = await _vault.HasKeyAsync(agent.Id).ConfigureAwait(false);
            here[agent.Id] = agent;
            if (before is { HasKey: true } && !agent.HasKey) notes.Add(KeyRemoved(before, agent));
            if (before != null && before.Endpoint != agent.Endpoint && WithoutSecretParts(before.Endpoint) != before.Endpoint && WithoutSecretParts(agent.Endpoint) == agent.Endpoint)
                notes.Add($"The address of {Quoted(agent.DisplayName)} now comes from the file. The part of the old address that can hold a key (after “?” or before “@”) was removed. "
                          + "If the service needs it, edit the agent and enter the full address.");
        }
        if (leftOut.Count > 0) notes.Add(LeftOut(leftOut.Values, fits: inFile.Count <= AiAgentResolver.MaxAgents));

        var f = await _features.GetAsync().ConfigureAwait(false);
        var next = new AiFeatureSettings
        {
            GlobalDefaultMode = dto.Privacy?.GlobalDefaultMode ?? f.GlobalDefaultMode,
            FeatureModeOverrides = dto.Privacy?.FeatureModeOverrides != null
                ? new Dictionary<string, AiPrivacyMode>(dto.Privacy.FeatureModeOverrides, StringComparer.Ordinal)
                : f.FeatureModeOverrides,
            GhostTextEnabled = dto.GhostText?.Enabled ?? f.GhostTextEnabled,
            GhostTextDelayMs = Math.Max(100, dto.GhostText?.DelayMs ?? f.GhostTextDelayMs),
            GhostTextMaxRequestsPer3s = Math.Max(1, dto.GhostText?.MaxRequestsPer3s ?? f.GhostTextMaxRequestsPer3s),
        };
        await _features.SetAsync(next).ConfigureAwait(false);

        // The active provider only if it exists here after the import.
        if (!string.IsNullOrEmpty(dto.ActiveProviderId))
        {
            if (await _vault.GetConfigAsync(dto.ActiveProviderId!).ConfigureAwait(false) != null)
                await _preference.SetActiveAsync(dto.ActiveProviderId!).ConfigureAwait(false);
            else if (!leftOut.ContainsKey(dto.ActiveProviderId!))
                skipped++;
        }

        // Fully local never leaves a cloud provider active (spec 028 T012).
        var active = await _preference.GetActiveAsync().ConfigureAwait(false);
        if (next.GlobalDefaultMode == AiPrivacyMode.FullyLocal && !string.IsNullOrEmpty(active) && !await _preference.IsLocalAsync(active).ConfigureAwait(false))
            await _preference.SetActiveAsync(string.Empty).ConfigureAwait(false);

        return skipped;
    }

    /// <summary>A name in a sentence. An Arabic or Hebrew one is isolated, or its quotes and the commas between two names swap sides.</summary>
    private static string Quoted(string name) =>
        name.Any(c => c is >= '\u0590' and <= '\u08FF') ? $"“\u2068{name}\u2069”" : $"“{name}”";

    /// <param name="fits">The agents of the file alone fit in the list. When they do not, importing it again brings back the ones just deleted.</param>
    private static string LeftOut(IReadOnlyCollection<string> names, bool fits)
    {
        var one = names.Count == 1;
        var text = string.Join(", ", names.Take(AiAgentResolver.MaxAgents).Select(Quoted));
        if (names.Count > AiAgentResolver.MaxAgents) text += $" and {(names.Count - AiAgentResolver.MaxAgents).ToString(CultureInfo.InvariantCulture)} more";
        return $"{(one ? "1 AI agent was" : $"{names.Count.ToString(CultureInfo.InvariantCulture)} AI agents were")} left out, because the list holds at most "
               + $"{AiAgentResolver.MaxAgents.ToString(CultureInfo.InvariantCulture)}: {text}. "
               + (fits ? $"To add {(one ? "it" : "them")}, delete agents that are not in this file and import it again."
                       : $"This file has more agents than that. To use {(one ? "it" : "one of them")}, delete another agent and add it by hand.");
    }

    private static string KeyRemoved(AiProviderConfig before, AiProviderConfig now)
    {
        var text = $"The stored key of {Quoted(now.DisplayName)} belongs to {Service(before)} and was removed.";
        if (AiProviders.KeyRequired(now.ProviderId, now.Endpoint)) return $"{text} Edit the agent and enter a key for {Service(now)}.";
        return now.ProviderId == AiProviders.Custom ? $"{text} If {Service(now)} needs a key, edit the agent and enter it." : text;
    }

    /// <summary>The service as the page names it; for a custom endpoint nobody knows, its server.</summary>
    private static string Service(AiProviderConfig c)
    {
        var name = AiProviderTemplates.Label(c.ProviderId, c.Endpoint, AiProviderIds.DisplayName(c.ProviderId));
        if (c.ProviderId != AiProviders.Custom || name != AiProviderIds.DisplayName(AiProviders.Custom)) return name;
        return Uri.TryCreate(c.Endpoint, UriKind.Absolute, out var uri) ? uri.Authority : "another server";
    }

    public sealed class AiAssistanceDto : SettingsDto
    {
        public List<ProviderDto>? Providers { get; set; }

        /// <summary>The active agent's id (named for the files written before agents had ids, when it was the provider id).</summary>
        public string? ActiveProviderId { get; set; }
        public PrivacyDto? Privacy { get; set; }
        public GhostTextDto? GhostText { get; set; }
    }

    public sealed class ProviderDto : SettingsDto
    {
        /// <summary>The agent's id; absent in files written before agents had ids.</summary>
        public string? AgentId { get; set; }
        public string? ProviderId { get; set; }
        public string? DisplayName { get; set; }
        public string? Model { get; set; }
        public string? Endpoint { get; set; }

        /// <summary>False for a turned-off agent; omitted when on.</summary>
        public bool? Enabled { get; set; }
    }

    public sealed class PrivacyDto : SettingsDto
    {
        public AiPrivacyMode? GlobalDefaultMode { get; set; }
        public Dictionary<string, AiPrivacyMode>? FeatureModeOverrides { get; set; }
    }

    public sealed class GhostTextDto : SettingsDto
    {
        public bool? Enabled { get; set; }
        public int? DelayMs { get; set; }
        public int? MaxRequestsPer3s { get; set; }
    }
}

internal sealed class LayoutSettingsSection : ISettingsSection
{
    private readonly IWorkspaceLayoutStore _layout;

    public LayoutSettingsSection(IWorkspaceLayoutStore layout) => _layout = layout ?? throw new ArgumentNullException(nameof(layout));

    public string Id => "layout";
    public string Title => "Layout";
    public string ExportKey => "layout";

    public Task<IReadOnlyList<string>> DescribeResetAsync() =>
        Task.FromResult<IReadOnlyList<string>>(new[] { "The editor workspace goes back to its default panels, sizes and tabs." });

    public Task ResetAsync() => _layout.ResetAsync();

    public async Task<object> ExportAsync()
    {
        var l = (await _layout.LoadAsync().ConfigureAwait(false));
        return new LayoutDto
        {
            NavVisible = l.NavVisible, SchemaVisible = l.SchemaVisible, SchemaWidth = l.SchemaWidth,
            AiVisible = l.AiVisible, AiWidth = l.AiWidth, AiTab = l.AiTab,
            ResultsVisible = l.ResultsVisible, ResultsHeight = l.ResultsHeight, ResultsMaximised = l.ResultsMaximised, ResultsTab = l.ResultsTab,
        };
    }

    public async Task<int> ImportAsync(JsonElement section)
    {
        var dto = SettingsJson.Read<LayoutDto>(section);
        if (dto == null) return 1;
        await _layout.LoadAsync().ConfigureAwait(false);
        if (dto.NavVisible is { } nav) await _layout.SetAsync(WorkspaceLayoutFields.NavVisible, nav).ConfigureAwait(false);
        if (dto.SchemaVisible is { } sv) await _layout.SetAsync(WorkspaceLayoutFields.SchemaVisible, sv).ConfigureAwait(false);
        if (dto.SchemaWidth is { } sw) await _layout.SetAsync(WorkspaceLayoutFields.SchemaWidth, sw).ConfigureAwait(false);
        if (dto.AiVisible is { } av) await _layout.SetAsync(WorkspaceLayoutFields.AiVisible, av).ConfigureAwait(false);
        if (dto.AiWidth is { } aw) await _layout.SetAsync(WorkspaceLayoutFields.AiWidth, aw).ConfigureAwait(false);
        if (dto.AiTab is WorkspaceLayout.AiTabActions or WorkspaceLayout.AiTabChat) await _layout.SetAsync(WorkspaceLayoutFields.AiTab, dto.AiTab).ConfigureAwait(false);
        if (dto.ResultsVisible is { } rv) await _layout.SetAsync(WorkspaceLayoutFields.ResultsVisible, rv).ConfigureAwait(false);
        if (dto.ResultsHeight is { } rh) await _layout.SetAsync(WorkspaceLayoutFields.ResultsHeight, rh).ConfigureAwait(false);
        if (dto.ResultsMaximised is { } rm) await _layout.SetAsync(WorkspaceLayoutFields.ResultsMaximised, rm).ConfigureAwait(false);
        if (dto.ResultsTab is "results" or "messages" or "problems") await _layout.SetAsync(WorkspaceLayoutFields.ResultsTab, dto.ResultsTab).ConfigureAwait(false);
        return SettingsJson.CountUnknown(dto);
    }

    public sealed class LayoutDto : SettingsDto
    {
        public bool? NavVisible { get; set; }
        public bool? SchemaVisible { get; set; }
        public int? SchemaWidth { get; set; }
        public bool? AiVisible { get; set; }
        public int? AiWidth { get; set; }
        public string? AiTab { get; set; }
        public bool? ResultsVisible { get; set; }
        public int? ResultsHeight { get; set; }
        public bool? ResultsMaximised { get; set; }
        public string? ResultsTab { get; set; }
    }
}
