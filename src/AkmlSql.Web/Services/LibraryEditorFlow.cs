using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using AkmlSql.Core;
using AkmlSql.Core.Ipc.Messages;

namespace AkmlSql.Web.Services;

/// <summary>
/// Spec 048 (T084, web-ui.md §6, FR-035–FR-038): the editor and the saved-queries library.
/// <list type="bullet">
/// <item><b>Save to Saved queries…</b> (<c>editor:save-to-library</c>) asks where and under what name, saves a new query, and
/// links the tab to it: the tab takes the query's name.</item>
/// <item><b>Save</b> (Ctrl+S) on a linked tab saves back to the query from the version the tab holds. A newer version saved
/// meanwhile is a conflict: save mine as the newest, save as a copy, or Cancel (the default). An unlinked tab downloads its
/// <c>.sql</c> file, as before.</item>
/// <item><b>Save as</b> on a linked tab offers "To Saved queries…" (a new query) and "Download .sql…".</item>
/// <item><b>Open</b> opens a saved query in a new tab, linked, on its linked connection and database when the user can still
/// use it; otherwise unconnected, with the status-bar notice "Opened without a connection: you no longer have access to …".</item>
/// </list>
/// Personal and shared links resolve against the connections available to the current user.
/// </summary>
public sealed class LibraryEditorFlow
{
    private readonly ILibraryService _library;
    private readonly ILibraryDialogs _dialogs;
    private readonly IDialogService _choices;
    private readonly INotificationService _notifications;
    private readonly IWorkspaceStatus? _status;
    private readonly ISavedSqlConnectionStore? _connections;

    public LibraryEditorFlow(ILibraryService library, ILibraryDialogs dialogs, IDialogService choices, INotificationService notifications,
        IWorkspaceStatus? status = null, ISavedSqlConnectionStore? connections = null)
    {
        _library = library ?? throw new ArgumentNullException(nameof(library));
        _dialogs = dialogs ?? throw new ArgumentNullException(nameof(dialogs));
        _choices = choices ?? throw new ArgumentNullException(nameof(choices));
        _notifications = notifications ?? throw new ArgumentNullException(nameof(notifications));
        _status = status;
        _connections = connections;
    }

    /// <summary>The engine serves the library (<c>library.v1</c>).</summary>
    public bool IsAvailable => _library.IsAvailable;

    internal const string ConnectionLostNotice = "Opened without a connection: you no longer have access to {0}.";

    // ── Save ─────────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>Ctrl+S: back to the saved query when the tab is linked, else today's download.</summary>
    public async Task<bool> SaveAsync(QueryTab tab)
    {
        ArgumentNullException.ThrowIfNull(tab);
        if (tab.Document.Library is not { } link) return await tab.Document.SaveAsync().ConfigureAwait(false);
        if (!IsAvailable)
        {
            _notifications.Notify("Reconnect to save this query to the library, or use Save as to download a copy.", NotificationKind.Warning);
            return false;
        }
        var text = await tab.Document.CurrentTextAsync().ConfigureAwait(false);
        return await SaveBackAsync(tab, link, text).ConfigureAwait(false) && !tab.IsModified;
    }

    /// <summary>Save as: on a linked tab, "To Saved queries…" or "Download .sql…"; otherwise the download, as before.</summary>
    public async Task<bool> SaveAsAsync(QueryTab tab)
    {
        ArgumentNullException.ThrowIfNull(tab);
        if (tab.Document.Library == null || !IsAvailable) return await tab.Document.SaveAsAsync().ConfigureAwait(false);
        var choice = await _choices.ChooseAsync(new DialogRequest
        {
            Title = "Save query as",
            Message = $"Where do you want to save {tab.Name}?",
            ConfirmLabel = "To Saved queries…",
            AlternateLabel = "Download .sql…",
            DialogId = "library-saveas",
            ConfirmTestId = "library-saveas-library",
            AlternateTestId = "library-saveas-download",
        }).ConfigureAwait(false);
        return choice switch
        {
            DialogChoice.Confirm => await SaveToLibraryAsync(tab).ConfigureAwait(false),
            DialogChoice.Alternate => await tab.Document.SaveAsAsync().ConfigureAwait(false),
            _ => false,
        };
    }

    /// <summary>Save to Saved queries…: a new saved query from the tab, which is then linked to it.</summary>
    public async Task<bool> SaveToLibraryAsync(QueryTab tab)
    {
        ArgumentNullException.ThrowIfNull(tab);
        if (!IsAvailable)
        {
            _notifications.Notify("Saved queries need an AKML server that keeps them.", NotificationKind.Info);
            return false;
        }
        var tree = await _library.TreeAsync().ConfigureAwait(false);
        if (!tree.Ok)
        {
            _notifications.Notify(tree.Message ?? "Saved queries could not be read.", NotificationKind.Error);
            return false;
        }
        var folders = FolderChoices(tree.Folders);
        if (folders.Count == 0)
        {
            _notifications.Notify("There is no folder to save in.", NotificationKind.Error);
            return false;
        }
        var connection = await LinkableConnectionAsync(tab).ConfigureAwait(false);
        var folderId = tab.Document.Library?.FolderId is { } linked && folders.Any(f => f.Id == linked) ? linked : folders[0].Id;
        var answer = await _dialogs.AskSaveAsync(new LibrarySaveQuestion(
            Title: "Save to Saved queries",
            Name: tab.Name,
            Folders: folders,
            FolderId: folderId,
            Description: null,
            CanLink: connection.Ref != null,
            Link: connection.Ref != null && tab.Session.IsConnected,
            LinkDescription: connection.Description,
            LinkUnavailableReason: connection.Reason)).ConfigureAwait(false);
        if (answer == null) return false;

        var text = await tab.Document.CurrentTextAsync().ConfigureAwait(false);
        var reply = await _library.ActAsync(new LibraryActionRequest
        {
            Action = LibraryActions.SaveAs,
            FolderId = answer.FolderId,
            Name = answer.Name,
            Description = string.IsNullOrWhiteSpace(answer.Description) ? null : answer.Description,
            SqlText = text,
            ConnectionRef = answer.Link ? connection.Ref : null,
            Database = answer.Link ? connection.Database : null,
            Kind = KindOf(tab),
        }).ConfigureAwait(false);
        return await LinkFromReplyAsync(tab, reply, text, $"Saved {answer.Name} to Saved queries.").ConfigureAwait(false);
    }

    private async Task<bool> SaveBackAsync(QueryTab tab, LibraryLink link, string text)
    {
        var reply = await _library.ActAsync(new LibraryActionRequest
        {
            Action = LibraryActions.Save, QueryId = link.QueryId, SqlText = text, BaseVersion = link.Version,
        }).ConfigureAwait(false);
        if (reply.Status == LibraryStatuses.Conflict)
        {
            var choice = await _dialogs.AskConflictAsync(new LibraryConflictQuestion(tab.Name, link.Version, reply.CurrentVersion)).ConfigureAwait(false);
            switch (choice)
            {
                case LibraryConflictChoice.SaveAsNewest:
                    reply = await _library.ActAsync(new LibraryActionRequest
                    {
                        Action = LibraryActions.Save, QueryId = link.QueryId, SqlText = text, BaseVersion = link.Version, Force = true,
                    }).ConfigureAwait(false);
                    break;
                case LibraryConflictChoice.SaveAsCopy:
                    return await SaveCopyAsync(tab, link, text).ConfigureAwait(false);
                default:
                    return false;
            }
        }
        return await LinkFromReplyAsync(tab, reply, text, null).ConfigureAwait(false);
    }

    private async Task<bool> SaveCopyAsync(QueryTab tab, LibraryLink link, string text)
    {
        var connection = await LinkableConnectionAsync(tab).ConfigureAwait(false);
        var reply = await _library.ActAsync(new LibraryActionRequest
        {
            Action = LibraryActions.SaveAs,
            FolderId = link.FolderId,
            Name = CopyName(tab.Name),
            SqlText = text,
            ConnectionRef = tab.Session.IsConnected ? connection.Ref : null,
            Database = tab.Session.IsConnected ? connection.Database : null,
            Kind = KindOf(tab),
        }).ConfigureAwait(false);
        return await LinkFromReplyAsync(tab, reply, text, null).ConfigureAwait(false);
    }

    private async Task<bool> LinkFromReplyAsync(QueryTab tab, LibraryActionResponse reply, string text, string? success)
    {
        if (!reply.Ok || reply.Query is not { } saved)
        {
            _notifications.Notify(reply.Message ?? "The query was not saved.", NotificationKind.Error);
            return false;
        }
        await tab.Document.LinkAsync(new LibraryLink(saved.Id, saved.Version, saved.FolderId), saved.Name, text).ConfigureAwait(false);
        var message = success ?? $"Saved {saved.Name} (version {saved.Version}).";
        if (_status != null) _status.SetNotice(message);
        else _notifications.Notify(message, NotificationKind.Success);
        return true;
    }

    internal static string CopyName(string name)
    {
        var copy = $"{name} (copy)";
        return copy.Length <= 200 ? copy : copy[..200];
    }

    // ── Open ─────────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// A saved query in a new tab (or the empty active one), linked to it, on its linked connection when the user can still use
    /// it; a query already open in a linked tab shows that tab. A reviewed query (<paramref name="forUserId"/>, read-only) opens unlinked and unconnected: it is not the user's.
    /// </summary>
    public async Task<QueryTab?> OpenAsync(IQueryTabs tabs, string queryId, string? forUserId = null)
    {
        ArgumentNullException.ThrowIfNull(tabs);
        // Already open in a linked tab: that tab is shown, as SSMS shows an open file again.
        if (forUserId == null && tabs.Tabs.FirstOrDefault(t => t.Document.Library?.QueryId == queryId) is { } open)
        {
            await tabs.ActivateAsync(open).ConfigureAwait(false);
            return open;
        }
        var reply = await _library.GetAsync(queryId, forUserId).ConfigureAwait(false);
        if (!reply.Ok || reply.Query is not { } query)
        {
            _notifications.Notify(reply.Message ?? "The saved query was not found.", NotificationKind.Error);
            return null;
        }
        if (forUserId != null)
            return await tabs.OpenInNewTabAsync(query.SqlText, query.Name, autorun: false, connection: TabConnection.None).ConfigureAwait(false);

        var (connection, lost) = await ConnectionForAsync(query).ConfigureAwait(false);
        var tab = await tabs.OpenInNewTabAsync(query.SqlText, query.Name, autorun: false,
            link: new LibraryLink(query.Id, query.Version, query.FolderId), connection: connection).ConfigureAwait(false);
        if (tab != null && lost != null) _status?.SetNotice(string.Format(System.Globalization.CultureInfo.InvariantCulture, ConnectionLostNotice, lost));
        return tab;
    }

    /// <summary>
    /// The connection a saved query opens on: null (the active tab's, as History opens) when it has no link; its saved connection
    /// on its database; or none, with the name of what the user can no longer use.
    /// </summary>
    private async Task<(TabConnection? Connection, string? Lost)> ConnectionForAsync(QueryDto query)
    {
        if (string.IsNullOrEmpty(query.ConnectionRef)) return (null, null);
        SavedSqlConnection? saved = null;
        var reference = LibraryConnectionRefs.Normalize(query.ConnectionRef)!;
        var id = reference.StartsWith(LibraryConnectionRefs.Personal, StringComparison.Ordinal) ? reference[LibraryConnectionRefs.Personal.Length..]
            : reference.StartsWith(LibraryConnectionRefs.Shared, StringComparison.Ordinal) ? reference : null;
        if (id != null && _connections != null)
        {
            try { saved = await _connections.GetAsync(id).ConfigureAwait(false); }
            catch (Exception) { saved = null; }   // the browser's store could not be read: treated as not held
        }
        if (saved != null && query.ConnectionUsable)
            return (new TabConnection(ConnectionBinding.FromSaved(saved, query.Database)), null);
        var name = saved?.Name is { Length: > 0 } savedName ? savedName
            : !string.IsNullOrWhiteSpace(query.Database) ? query.Database!
            : "its connection";
        return (TabConnection.None, name);
    }

    // ── helpers ──────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>The folders a query can be saved in, as paths, the root of My queries first; deleted ones and those the user may
    /// only view are left out.</summary>
    internal static List<LibraryFolderChoice> FolderChoices(IReadOnlyList<FolderDto> folders)
    {
        var live = folders.Where(f => f.DeletedUtc == null).ToDictionary(f => f.Id);
        string PathOf(FolderDto folder)
        {
            var names = new List<string>();
            var seen = new HashSet<string>();
            for (var f = folder; f != null && seen.Add(f.Id); f = f.ParentId != null && live.TryGetValue(f.ParentId, out var parent) ? parent : null)
                names.Insert(0, f.Name);
            return string.Join(" / ", names);
        }
        bool Writable(FolderDto f) => f.Access is FolderAccessLevels.Owner or FolderAccessLevels.Edit;
        return live.Values
            .Where(Writable)
            .Select(f => (Folder: f, Path: PathOf(f)))
            .OrderBy(x => x.Folder.Kind == FolderKinds.Private ? 0 : 1)
            .ThenBy(x => x.Path, StringComparer.CurrentCultureIgnoreCase)
            .Select(x => new LibraryFolderChoice(x.Folder.Id, x.Path))
            .ToList();
    }

    /// <summary>
    /// The tab's saved connection, or the reason it cannot be linked.
    /// </summary>
    private async Task<(string? Ref, string? Database, string? Description, string? Reason)> LinkableConnectionAsync(QueryTab tab)
    {
        var binding = tab.Session.Binding;
        if (binding == null) return (null, null, null, "Connect the tab to link its connection.");
        IReadOnlyList<SavedSqlConnection> saved = Array.Empty<SavedSqlConnection>();
        if (_connections != null)
        {
            try { saved = await _connections.ListAsync().ConfigureAwait(false); }
            catch (Exception) { saved = Array.Empty<SavedSqlConnection>(); }
        }
        SavedSqlConnection? row;
        if (binding.SharedConnectionId != null)
            row = saved.FirstOrDefault(c => c.SharedConnectionId == binding.SharedConnectionId);
        else if (binding.PersonalConnectionId != null)
            row = saved.FirstOrDefault(c => c.PersonalConnectionId == binding.PersonalConnectionId);
        else
            row = saved.FirstOrDefault(c => c.Id == binding.SavedConnectionId && binding.SameConnectionAs(c))
                ?? saved.FirstOrDefault(c => !c.IsShared && binding.SameConnectionAs(c));
        if (row == null) return (null, null, null, "Save this connection in Connect to database to link it.");
        var database = tab.Session.IsConnected && !string.IsNullOrWhiteSpace(tab.Session.Database) ? tab.Session.Database : binding.Database;
        var reference = row.SharedConnectionId != null ? LibraryConnectionRefs.Shared + row.SharedConnectionId : LibraryConnectionRefs.Personal + row.Id;
        return (reference, database, $"{row.Name} — {database}", null);
    }

    private static string KindOf(QueryTab tab) =>
        (tab.Session.Binding?.Kind ?? tab.Session.Kind) == DatabaseKind.PostgreSql ? ConnectionKinds.PostgreSql : ConnectionKinds.SqlServer;
}
