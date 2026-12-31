using System;
using System.Collections.Generic;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.JSInterop;

namespace AkmlSql.Web.Services;

/// <summary>One turn of a persisted conversation. <see cref="ProviderId"/> records which
/// provider produced the turn (FR-033) — empty for user turns.</summary>
public sealed class ChatTurn
{
    public string Role { get; set; } = "user";   // "user" | "assistant"
    public string Content { get; set; } = string.Empty;
    public string ProviderId { get; set; } = string.Empty;
    public DateTimeOffset Timestamp { get; set; }

    /// <summary>
    /// Re-review REV-07: why this assistant answer stopped before it finished (the stream failed, broke off or was stopped);
    /// null for a complete answer and for every turn saved before the field existed. Safe text only — the typed failure, never
    /// the provider's words. Kept with the turn so the answer stays marked after a reload, an export or the next message.
    /// </summary>
    public string? IncompleteReason { get; set; }

    /// <summary>
    /// Spec 046 (FR-022, research R10): the label of the agent an assistant answer was requested
    /// from — "Name · Provider · model" (<c>AiAgentLabel</c>) — set when the answer starts, so the
    /// turn keeps saying who answered after a rename, a delete or a reload. Null on user turns and
    /// on turns saved before the field existed (they read "Assistant").
    /// </summary>
    public string? AgentLabel { get; set; }
}

/// <summary>A locally-persisted AI chat conversation (data-model E8).</summary>
public sealed class ChatConversation
{
    public string Id { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public List<ChatTurn> Turns { get; set; } = new();

    /// <summary>
    /// UI test 2026-12-29 (AI-7, AI-8): a question that was asked and has no answer, because the chat was left before the first word or
    /// no agent could answer any more; it goes back into the box when the chat opens. Null otherwise, and in every conversation saved
    /// before the field existed. Not a turn: never sent as context, never exported.
    /// </summary>
    public string? Draft { get; set; }

    /// <summary>Render the conversation as Markdown (FR-031). Turn content is emitted verbatim so
    /// SQL / fenced code blocks render as intended (a per-turn heading separates turns).</summary>
    public string ToMarkdown()
    {
        var sb = new StringBuilder();
        sb.Append("# AI chat — ").AppendLine(string.IsNullOrEmpty(Title) ? "conversation" : Title);
        sb.Append("_Exported ").Append(UpdatedAt.ToString("u")).AppendLine("_").AppendLine();
        foreach (var turn in Turns)
        {
            sb.Append("## ").AppendLine(turn.Role == "user" ? "You" : string.IsNullOrWhiteSpace(turn.AgentLabel) ? "Assistant" : turn.AgentLabel);
            sb.AppendLine(turn.Content).AppendLine();
            if (turn.IncompleteReason != null) sb.Append("> _This answer is incomplete: ").Append(turn.IncompleteReason).AppendLine("_").AppendLine();
        }
        return sb.ToString();
    }
}

/// <summary>
/// Spec 028 (M6) task T034 (US6). Persists the active AI chat conversation locally
/// (IndexedDB <see cref="StoreNames.ChatHistory"/>) so it survives a reload. Local-only — no
/// network egress, no sync (FR-033). Independent of the schema cache and key vault.
/// </summary>
public interface IChatHistoryStore
{
    /// <summary>The persisted conversation, or null when none is stored.</summary>
    Task<ChatConversation?> GetAsync();

    /// <summary>Persist (replace) the conversation. Stamps <see cref="ChatConversation.UpdatedAt"/>.</summary>
    Task SaveAsync(ChatConversation conversation);

    /// <summary>Drop the persisted conversation.</summary>
    Task ClearAsync();

    /// <summary>
    /// UI test 2026-12-29, CA-4: what the person must know when the browser refused the last change (its storage is full), else null.
    /// The conversation then lives here for as long as the page is open.
    /// </summary>
    string? NotStored => null;
}

internal sealed class ChatHistoryStore : IChatHistoryStore
{
    private const string Key = "current";
    private const string KeptText = " is kept only until you reload or close this page.";
    private readonly IIndexedDbAdapter _store;
    private string? _kept;   // what the browser refused; null for a conversation that should be gone

    public ChatHistoryStore(IIndexedDbAdapter store)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
    }

    public async Task<ChatConversation?> GetAsync()
    {
        var raw = NotStored != null ? _kept : await _store.GetAsync(StoreNames.ChatHistory, Key).ConfigureAwait(false);
        if (string.IsNullOrEmpty(raw)) return null;
        try { return JsonSerializer.Deserialize<ChatConversation>(raw!); }
        catch (JsonException) { return null; }
    }

    public Task SaveAsync(ChatConversation conversation)
    {
        if (conversation == null) throw new ArgumentNullException(nameof(conversation));
        conversation.UpdatedAt = DateTimeOffset.UtcNow;
        return WriteAsync(JsonSerializer.Serialize(conversation), conversation.Turns.Count > 0);
    }

    public Task ClearAsync() => WriteAsync(null);

    public string? NotStored { get; private set; }

    /// <param name="exportable">There is a conversation; else only a question that was not answered (UI test 2026-12-29, CA-4).</param>
    private async Task WriteAsync(string? json, bool exportable = false)
    {
        try
        {
            await (json == null ? _store.DeleteAsync(StoreNames.ChatHistory, Key) : _store.SetAsync(StoreNames.ChatHistory, Key, json)).ConfigureAwait(false);
            (NotStored, _kept) = (null, null);
        }
        catch (JSException ex)
        {
            _kept = json;
            var full = EditorSessionStore.FailureOf(ex) == EditorStoreFailure.StorageFull;
            NotStored = json == null ? "This browser could not delete the earlier conversation. It may be back after a reload."
                : exportable ? (full ? "This browser's storage is full, so this conversation" : "This browser could not store this conversation, so it") + KeptText + " Export it to keep it."
                : (full ? "This browser's storage is full, so what you type here" : "This browser could not store what you typed, so it") + KeptText;
        }
    }
}
