using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using AkmlSql.Core.Config;

namespace AkmlSql.Web.Services;

/// <summary>
/// UI test 2026-12-29 (AI-14, AI-8): which of this browser's AI agents can answer, and why the active one cannot. One reading for the
/// Chat and Actions tabs and the agent picker, by the rules Settings › AI assistance applies.
/// </summary>
internal sealed class AiAgentState
{
    private AiAgentState(IReadOnlyList<AiProviderConfig> agents, string activeId, bool onlyLocal, IAiClientFactory? client)
    {
        // UI test 2026-12-29, CA-3: OpenAI and Azure OpenAI ("Desktop only" in Settings). A host without the client asks nothing anyway.
        bool InBrowser(AiProviderConfig a) => client?.IsBrowserDirectCapable(a.ProviderId) != false;

        Active = agents.FirstOrDefault(a => a.Id == activeId);
        Usable = agents.Where(a => a.Enabled && InBrowser(a) && !NeedsKey(a) && (!onlyLocal || RunsLocally(a))).ToList();
        Gap = GapOf(agents, Active, onlyLocal, InBrowser);
    }

    /// <summary>The active agent's record; null when none is active.</summary>
    public AiProviderConfig? Active { get; }

    /// <summary>The agents that can answer: on, of a service the browser can call, with the key their service needs, and on this computer under Fully local.</summary>
    public IReadOnlyList<AiProviderConfig> Usable { get; }

    /// <summary>Why nothing can be asked now; null when the active agent can answer.</summary>
    public AiAgentGap? Gap { get; }

    /// <summary>Null when the host has no key vault, or it cannot be read.</summary>
    /// <param name="featureId">A feature whose own privacy mode counts too ("chat"); null for the global mode only.</param>
    public static async Task<AiAgentState?> LoadAsync(IServiceProvider services, string activeId, string? featureId = null)
    {
        if (services.GetService(typeof(IAiKeyVault)) is not IAiKeyVault vault) return null;
        IReadOnlyList<AiProviderConfig> agents;
        try { agents = await vault.ListAsync(); }
        catch (Exception ex)
        {
            (services.GetService(typeof(IDiagnosticsRingBuffer)) as IDiagnosticsRingBuffer)?
                .Log(DiagnosticLevel.Warn, "ai", $"AI agents unavailable: {ex.GetType().Name}");
            return null;
        }

        var onlyLocal = false;
        if (services.GetService(typeof(IAiFeatureSettings)) is IAiFeatureSettings settings)
        {
            await settings.ReloadAsync();   // the privacy mode may have been changed in another tab of the browser, as the agents may
            onlyLocal = (await settings.GetAsync()).GlobalDefaultMode == AiPrivacyMode.FullyLocal
                        || (featureId != null && await settings.ResolveModeAsync(featureId) == AiPrivacyMode.FullyLocal);
        }
        return new AiAgentState(agents, activeId, onlyLocal, services.GetService(typeof(IAiClientFactory)) as IAiClientFactory);
    }

    public static bool NeedsKey(AiProviderConfig agent) => !agent.HasKey && AiProviders.KeyRequired(agent.ProviderId, agent.Endpoint);

    public static bool RunsLocally(AiProviderConfig agent) => AiProviders.RunsLocally(agent.ProviderId, agent.Endpoint);

    /// <summary>"Name · Service · model"; the service of a custom endpoint by its name ("Groq"), as Settings shows it.</summary>
    public static string Label(AiProviderConfig agent) => AiAgentLabel.FormatService(agent.DisplayName, Service(agent.ProviderId, agent.Endpoint), agent.Model);

    public static string Service(string providerId, string? endpoint) =>
        AiProviderTemplates.Label(providerId, endpoint, AiProviderIds.DisplayName(AiProviderIds.Normalize(providerId)));

    /// <summary>Why a feature that is set to Fully local cannot use this agent.</summary>
    /// <param name="agent">Null when the active agent is not known by name.</param>
    public static string NotLocalText(string feature, AiProviderConfig? agent) =>
        $"{feature} is set to Fully local, but {(agent != null ? Name(agent) : "the active agent")} does not run on this computer. " +
        "Choose an agent that does, or change the privacy mode in Settings › AI assistance.";

    public static string Name(AiProviderConfig agent) =>
        string.IsNullOrWhiteSpace(agent.DisplayName) ? Service(agent.ProviderId, agent.Endpoint) : agent.DisplayName.Trim();

    private static AiAgentGap? GapOf(IReadOnlyList<AiProviderConfig> agents, AiProviderConfig? active, bool onlyLocal, Func<AiProviderConfig, bool> inBrowser)
    {
        if (agents.Count == 0) return AiAgentGap.NoAgent;
        if (active == null && onlyLocal && agents.Any(a => !RunsLocally(a)))
            return new("Fully local is on", "Only an agent on this computer can answer, and none is active.", "Choose or add one, or change the privacy mode, in Settings");

        var agent = active ?? (agents.Count == 1 ? agents[0] : null);
        if (agent is { Enabled: false }) return new($"{Name(agent)} is turned off", null, "Turn it on in Settings");
        if (agent != null && !inBrowser(agent)) return AiAgentGap.NotInBrowser(Name(agent), Service(agent.ProviderId, agent.Endpoint));
        if (agent != null && NeedsKey(agent)) return new($"{Name(agent)} has no API key", "Its key is not stored in this browser.", "Enter it in Settings");
        return active != null ? null : new("No AI agent is active", null, "Choose one in Settings");
    }
}

/// <summary>What the AI panel shows in place of the chat or the actions: a title, a sentence and the words of the link to Settings.</summary>
public sealed record AiAgentGap(string Title, string? Text, string Link)
{
    public static readonly AiAgentGap NoAgent = new("No AI agent configured", null, "Add one in Settings");

    /// <param name="name">The agent, or its service when the agent is not known.</param>
    public static AiAgentGap NotInBrowser(string name, string service) => new($"{name} can't be used directly from the browser",
        $"{service}'s API doesn't allow cross-origin calls. Use the desktop edition, choose a browser-capable provider " +
        "(Claude, Gemini, Ollama, LM Studio), or point it at an OpenAI-compatible endpoint.", "Open Settings");
}
