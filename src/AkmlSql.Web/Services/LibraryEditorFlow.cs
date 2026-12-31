using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using AkmlSql.Core;
using AkmlSql.Core.Ipc.Messages;
using AkmlSql.Core.Text;

namespace AkmlSql.Web.Services;

/// <summary>
/// Spec 048 (T084, web-ui.md §6, FR-035–FR-038): the editor and the saved-queries library.
/// <list type="bullet">
/// <item><b>Save to Saved queries…</b> (<c>editor:save-to-library</c>) asks where and under what name, saves a new query, and
/// links the tab to it: the tab takes the query's name.</item>
/// <item><b>Save</b> (Ctrl+S) on a linked tab saves back to the query from the version the tab holds. A newer version saved
/// meanwhile is a conflict: save mine as the newest, save as a copy, or Cancel (the default). Without changes nothing is saved
/// (it says when the query is gone or has a newer version), and the saves of one tab run one after the other. A query that
/// cannot take the save (view access, deleted, access removed) offers Save to Saved queries… instead. An unlinked tab downloads its <c>.sql</c> file, as before.</item>
/// <item><b>Save as</b> on a linked tab offers "To Saved queries…" (a new query) and "Download .sql…".</item>
/// <item><b>Open</b> opens a saved query in a new tab, linked, on its linked connection and database when the user can still
/// use it; otherwise unconnected, with a message that says why. A reviewed query of another person opens as an unlinked copy.
/// A query already open shows its tab, brought up to the newest version (a tab with unsaved changes asks first).</item>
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
    private readonly Func<string?>? _me;

    /// <param name="me">The name the library gives the signed-in person's own saves (LN-1).</param>
    public LibraryEditorFlow(ILibraryService library, ILibraryDialogs dialogs, IDialogService choices, INotificationService notifications,
        IWorkspaceStatus? status = null, ISavedSqlConnectionStore? connections = null, Func<string?>? me = null)
    {
        _me = me;
        _library = library ?? throw new ArgumentNullException(nameof(library));
        _dialogs = dialogs ?? throw new ArgumentNullException(nameof(dialogs));
        _choices = choices ?? throw new ArgumentNullException(nameof(choices));
        _notifications = notifications ?? throw new ArgumentNullException(nameof(notifications));
        _status = status;
        _connections = connections;
    }

    /// <summary>The engine serves the library (<c>library.v1</c>).</summary>
    public bool IsAvailable => _library.IsAvailable;

    // UI test 2026-12-29 (LQ-1, LQ-28, LQ-33): what a person must read is a message, not a status-bar notice, which was cut off.
    internal const string NoConnectionNotice = "Opened without a connection: {0}. Connect the tab to run the query.";

    internal const string ReviewCopyNotice = "This is a copy of {0} query. Save downloads it as a file; the original does not change.";

    /// <summary>How long a message of two sentences stays.</summary>
    private static readonly TimeSpan ReadingTime = TimeSpan.FromSeconds(20);

    internal const string NoChangesNotice = "No changes to save (version {0}).";

    // ── Save ─────────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// UI test 2026-12-29 (LQ-19): one save of a tab at a time. A second Ctrl+S before the first was answered sent the old version
    /// number again, and the user got "Saved meanwhile" about their own save. Not re-entrant: what runs in a turn
    /// (<see cref="SaveBackAsync"/>, <see cref="SaveNewQueryAsync"/>) must not start another save of the same tab through the public methods.
    /// </summary>
    private sealed class SaveTurn
    {
        public SemaphoreSlim Gate { get; } = new(1, 1);

        /// <summary>The last save left the tab's text in the library (or the last turn was no save): a press that waited goes on.</summary>
        public bool Saved { get; set; }

        /// <summary>The message on screen about the version this tab holds.</summary>
        public string? VersionMessage { get; set; }

        /// <summary>The message on screen about a save that failed or was not answered: it goes when a later one succeeds.</summary>
        public string? FailureMessage { get; set; }

        /// <summary>The save dialog is open for this tab, or waits for another question.</summary>
        public bool Asking { get; set; }

        /// <summary>What is on its way to the library (LN-2): its name, and whether it is a new query. Null when nothing is.</summary>
        public (string Name, bool New)? Sending { get; set; }

        /// <summary>The save that got no answer; null once it is known what became of it.</summary>
        public LostSave? Lost { get; set; }
    }

    /// <summary>
    /// UI test 2026-12-29 (LN-1): a save that was sent and whose answer was lost with the connection. The engine may have made it, so the
    /// next save of the same thing finds that out first and goes on from there: no second query of the name, and no "Saved meanwhile"
    /// about a save of one's own.
    /// </summary>
    /// <param name="QueryId">The query it was to save back to; null for a new one.</param>
    /// <param name="Before">For a new query: the ids that were in the library before.</param>
    /// <param name="Document">The session key of the document the tab held: a tab that starts something else has nothing to go on with.</param>
    private sealed record LostSave(string? QueryId, string? FolderId, string? Name, string Text, int Version, IReadOnlySet<string> Before, string? Document);

    private readonly ConditionalWeakTable<QueryTab, SaveTurn> _turns = new();

    private LostSave? LostSaveOf(QueryTab tab) =>
        _turns.GetOrCreateValue(tab).Lost is { } lost && lost.Document == tab.Document.SessionKey ? lost : null;

    /// <summary>The new query a lost save made, with its text; null when it made none. Not in the list before, in the folder, with the name
    /// and the text that were sent, and this person's. <c>Known</c> false: the library could not say.</summary>
    private async Task<(QueryDto? Made, bool Known)> FindLostAsync(LostSave lost, LibraryResponse tree)
    {
        if (!tree.Ok) return (null, false);
        var me = _me?.Invoke();
        foreach (var listed in tree.Queries.Where(q => q.FolderId == lost.FolderId && q.Name == lost.Name && !lost.Before.Contains(q.Id)))
        {
            if (me != null && listed.ModifiedBy != null && listed.ModifiedBy != me) continue;
            var read = await _library.GetAsync(listed.Id).ConfigureAwait(false);
            if (!read.Ok || read.Query is not { } query) return (null, false);
            if (SavedQueryText.SameText(query.SqlText, lost.Text)) return (query, true);
        }
        return (null, true);
    }

    /// <summary>Saves a new query. The same one pressed again after a lost answer goes on with the first, when the library has it.</summary>
    private async Task<LibraryActionResponse> SaveAsNewAsync(QueryTab tab, LibraryActionRequest request, IEnumerable<QueryHeaderDto> before)
    {
        var name = request.Name!.Trim();
        QueryDto? made = null;
        if (LostSaveOf(tab) is { QueryId: null } lost && lost.FolderId == request.FolderId && lost.Name == name)
        {
            var tree = await _library.TreeAsync().ConfigureAwait(false);
            (made, var known) = await FindLostAsync(lost, tree).ConfigureAwait(false);
            // Not sent while nobody can say whether the first is there.
            if (!known) return new LibraryActionResponse { Ok = false, Status = LibraryService.NoAnswer, Message = LostAnswer.OfLibrary(LibraryActions.SaveAs) };
            before = tree.Queries;
            if (made != null)
            {
                request.Action = LibraryActions.Save;
                request.QueryId = made.Id;
                request.BaseVersion = made.Version;
                request.Description ??= string.Empty;   // null would keep the first one
            }
        }
        var reply = await SendSaveAsync(tab, name, isNew: true, request).ConfigureAwait(false);
        var turn = _turns.GetOrCreateValue(tab);
        if (reply.Ok) turn.Lost = null;
        else if (reply.Status == LibraryService.NoAnswer && made == null)
            turn.Lost = new LostSave(null, request.FolderId, name, request.SqlText ?? string.Empty, 0, before.Select(q => q.Id).ToHashSet(), tab.Document.SessionKey);
        return reply;
    }

    /// <summary>
    /// UI test 2026-12-29 (LN-2): a save whose answer takes longer than about a second says in the status bar that it is on its way, and goes
    /// on saying it (a notice there lives only for a while). The save dialog closed as if it had worked, and nothing said that it had not yet.
    /// </summary>
    private async Task<LibraryActionResponse> SendSaveAsync(QueryTab tab, string name, bool isNew, LibraryActionRequest request)
    {
        var turn = _turns.GetOrCreateValue(tab);
        turn.Sending = (name, isNew);
        var answer = _library.ActAsync(request);
        try
        {
            return await SlowAnswer.SayAsync(answer, () =>
            {
                if (_status?.Notice != StillSaving(name)) _status?.SetNotice(Saving(name));
                _ = GoOnSayingAsync();
            }).ConfigureAwait(false);
        }
        finally
        {
            turn.Sending = null;
            if (_status?.Notice is { } said && (said == Saving(name) || said == StillSaving(name))) _status.SetNotice(null);
        }

        async Task GoOnSayingAsync()
        {
            while (await Task.WhenAny(answer, Task.Delay(SayAgain)).ConfigureAwait(false) != answer)
                if (_status?.Notice is { } said && (said == Saving(name) || said == StillSaving(name))) _status.SetNotice(said);
        }
    }

    private static string Saving(string name) => $"Saving “{name}”…";
    private static string StillSaving(string name) => $"Still saving “{name}”…";

    /// <summary>Shorter than a notice lives (<see cref="WorkspaceStatus.NoticeLifetime"/>).</summary>
    private static readonly TimeSpan SayAgain = TimeSpan.FromSeconds(10);

    /// <summary>Ctrl+S: back to the saved query when the tab is linked, else today's download. True when nothing is left to save.</summary>
    public async Task<bool> SaveAsync(QueryTab tab)
    {
        ArgumentNullException.ThrowIfNull(tab);
        // While a save of the tab is on its way it may be the one that links it: a download is not asked about before its answer.
        bool waited = _turns.TryGetValue(tab, out var turn) && turn.Gate.CurrentCount == 0;
        if (tab.Document.Library == null && !waited) return await tab.Document.SaveAsync().ConfigureAwait(false);
        turn ??= _turns.GetOrCreateValue(tab);
        if (waited && turn.Sending is { } sending) _status?.SetNotice(StillSaving(sending.Name));
        await turn.Gate.WaitAsync().ConfigureAwait(false);
        try
        {
            // The save this press waited for was cancelled or failed, and said so: it is not asked or reported twice.
            if (waited && !turn.Saved) return false;
            // Read now, not at the press: the save before this one moved the tab to a newer version.
            if (tab.Document.Library is not { } link) return false;
            var text = await tab.Document.CurrentTextAsync().ConfigureAwait(false);
            // After a lost answer the library may hold the text of that save, and not the one the tab started from.
            if (tab.Document.IsSavedText(text) && LostSaveOf(tab)?.QueryId != link.QueryId)
            {
                // After a save it waited for, what that save said stays.
                turn.Saved = waited || await NothingToSaveAsync(tab, link, text).ConfigureAwait(false);
                return turn.Saved && !tab.IsModified;
            }
            turn.Saved = false;
            if (!IsAvailable)
            {
                _notifications.Notify("Reconnect to save this query to the library, or use Save as to download a copy.", NotificationKind.Warning);
                return false;
            }
            turn.Saved = await SaveBackAsync(tab, link, text).ConfigureAwait(false);
            return turn.Saved && !tab.IsModified;
        }
        finally
        {
            turn.Gate.Release();
        }
    }

    /// <summary>
    /// UI test 2026-12-29 (LQ-10): Ctrl+S without changes. "No changes to save" reads as "it is safe in the library", so the library is
    /// asked first: when the query is gone, the text can be kept as a new one (false when the user does not); a newer version is
    /// named, and Open loads it. When the library cannot be asked, only the tab is spoken of.
    /// RT-17: an older version than the tab's is there after a backup was restored: the tab may hold the only copy of what came later, so it
    /// is saved as a change is, with the question. "No changes to save (version 4)" was said while the library held version 3.
    /// </summary>
    private async Task<bool> NothingToSaveAsync(QueryTab tab, LibraryLink link, string text)
    {
        // The list names version, name and folder; the text, which can be megabytes, is read only when there is a newer one.
        if (IsAvailable && await _library.TreeAsync().ConfigureAwait(false) is { Ok: true } tree)
        {
            var listed = tree.Queries.FirstOrDefault(q => q.Id == link.QueryId);
            if (listed == null || listed.Version != link.Version)
            {
                var now = await _library.GetAsync(link.QueryId).ConfigureAwait(false);
                if (listed == null && !now.Ok)
                {
                    return await OfferNewQueryAsync(tab, "No longer in Saved queries",
                        $"{now.Message} The text of {tab.Name} is still in its tab. To keep it, save it as a query of your own.").ConfigureAwait(false);
                }
                if (now is { Ok: true, Query: { } query } && query.Version != link.Version && SavedQueryText.SameText(text, query.SqlText))
                {
                    await tab.Document.LinkAsync(new LibraryLink(query.Id, query.Version, query.FolderId), query.Name, query.SqlText).ConfigureAwait(false);
                    listed = null;   // the tab holds what is there now
                }
            }
            if (listed != null) await tab.Document.TakeLibraryPlaceAsync(listed.Name, listed.FolderId).ConfigureAwait(false);
            if (listed != null && listed.Version < link.Version) return await SaveBackAsync(tab, link, text).ConfigureAwait(false);
            if (listed != null && listed.Version > link.Version)
            {
                SayVersion(tab, $"No changes to save, but {listed.Name} is now at version {listed.Version}{SavedBy(listed.ModifiedBy)}; the tab holds version {link.Version}. " +
                                "Open the query again to load the newer version.");
                return true;
            }
        }
        SayNoChanges(tab.Document.Library?.Version ?? link.Version);
        return true;
    }

    /// <summary>A message about the version the tab holds. The one before it goes: it is not true any more, or the same. So does what
    /// the status bar says about the version before ("No changes to save (version 3)").</summary>
    private void SayVersion(QueryTab tab, string message)
    {
        ForgetVersionMessage(tab);
        if (_said != null && _status?.Notice == _said) _status.SetNotice(null);
        _turns.GetOrCreateValue(tab).VersionMessage = message;
        _notifications.Notify(message, NotificationKind.Info, ReadingTime);
    }

    private void ForgetVersionMessage(QueryTab tab)
    {
        var turn = _turns.GetOrCreateValue(tab);
        if (turn.VersionMessage != null) _notifications.Dismiss(turn.VersionMessage);
        turn.VersionMessage = null;
    }

    /// <summary>UI test 2026-12-29 (LN-1): why a save did not happen, or that nobody knows. It stays until it is dismissed, or until
    /// a later save of the tab succeeds: the red message stood beside "Saved … (version 2)".</summary>
    private void SayFailure(QueryTab tab, string message)
    {
        ForgetFailure(tab);
        _turns.GetOrCreateValue(tab).FailureMessage = message;
        _notifications.Notify(message, NotificationKind.Error);
    }

    private void ForgetFailure(QueryTab tab)
    {
        var turn = _turns.GetOrCreateValue(tab);
        if (turn.FailureMessage != null) _notifications.Dismiss(turn.FailureMessage);
        turn.FailureMessage = null;
    }

    private void SayNoChanges(int version) =>
        Say(string.Format(System.Globalization.CultureInfo.InvariantCulture, NoChangesNotice, version), NotificationKind.Info);

    private static string SavedBy(string? who) => string.IsNullOrEmpty(who) ? string.Empty : $", saved by {who}";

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
        var turn = _turns.GetOrCreateValue(tab);
        if (turn.Sending is { New: true } sending)
        {
            _status?.SetNotice(StillSaving(sending.Name));   // LN-2: asked again, it would make a second one
            return false;
        }
        if (await AskNewQueryAsync(tab).ConfigureAwait(false) is not { } target) return false;

        // After a save of the tab that is still on its way: its late reply would link the tab back to the query it was.
        await turn.Gate.WaitAsync().ConfigureAwait(false);
        try
        {
            turn.Saved = false;
            turn.Saved = await SaveNewQueryAsync(tab, target).ConfigureAwait(false);
            return turn.Saved;
        }
        finally
        {
            turn.Gate.Release();
        }
    }

    /// <summary>A new saved query as the save dialog answered it, with the kind of the connection it is written for, and the queries
    /// the library had when the dialog read it.</summary>
    private sealed record NewQuery(LibrarySaveAnswer Answer, string? ConnectionRef, string? Database, string Kind, IReadOnlyList<QueryHeaderDto> Before);

    /// <summary>Asks where and under what name; null when the user cancelled. The dialog opens at once and reads the rest itself
    /// (<see cref="LibrarySaveQuestion.Read"/>); a second press while it is open asks once.</summary>
    /// <param name="typed">The answer that could not be saved, because of <paramref name="problem"/>: the dialog opens with it.</param>
    private async Task<NewQuery?> AskNewQueryAsync(QueryTab tab, LibrarySaveAnswer? typed = null, string? problem = null)
    {
        var turn = _turns.GetOrCreateValue(tab);
        if (turn.Asking) return null;
        turn.Asking = true;
        try
        {
            QueryHeaderDto? from = null;
            IReadOnlyList<QueryHeaderDto> before = Array.Empty<QueryHeaderDto>();
            (string? Ref, string? Database, string? Description, string? Reason) connection = default;
            var question = new LibrarySaveQuestion("Save to Saved queries", typed?.Name ?? tab.Name, Array.Empty<LibraryFolderChoice>(), null, typed?.Description, false, false, null, null)
            {
                Problem = problem,
            };
            var answer = await _dialogs.AskSaveAsync(question with { Read = ReadRestAsync }).ConfigureAwait(false);
            if (answer == null) return null;
            return new NewQuery(answer, answer.Link ? connection.Ref : null, answer.Link ? connection.Database : null, KindOf(tab, from?.Kind), before);

            async Task<LibrarySaveQuestion> ReadRestAsync()
            {
                var linkable = LinkableConnectionAsync(tab);   // at the same time: it asks the engine too
                var tree = await _library.TreeAsync().ConfigureAwait(false);
                if (!tree.Ok) return question with { ReadError = tree.Message ?? "Saved queries could not be read." };
                var folders = FolderChoices(tree.Folders);
                if (folders.Count == 0) return question with { ReadError = "There is no folder to save in." };
                connection = await linkable.ConfigureAwait(false);
                var link = tab.Document.Library;
                from = link == null ? null : tree.Queries.FirstOrDefault(q => q.Id == link.QueryId);
                before = tree.Queries;
                // LN-1: what became of the save that got no answer. Its query is the one Save goes on with, not another of the same name.
                var lost = LostSaveOf(tab) is { QueryId: null } l ? l : null;
                var (made, known) = lost == null ? (null, false) : await FindLostAsync(lost, tree).ConfigureAwait(false);
                return question with
                {
                    Name = typed == null && made != null ? made.Name : question.Name,
                    Problem = made != null ? $"{made.Name} was saved before the connection was lost. Save goes on with that query. With another name or folder it makes a second one."
                        : known && LostAnswer.Is(question.Problem) ? "The connection was lost before the query was saved. Save it again."
                        : question.Problem,
                    Saved = made != null,
                    Folders = folders,
                    FolderId = new[] { typed?.FolderId, made?.FolderId, link?.FolderId }.FirstOrDefault(id => folders.Any(f => f.Id == id)) ?? folders[0].Id,
                    Description = typed != null ? typed.Description : made != null ? made.Description : from?.Description,
                    CanLink = connection.Ref != null,
                    Link = connection.Ref != null && (typed?.Link ?? tab.Session.IsConnected),
                    LinkDescription = connection.Description,
                    LinkUnavailableReason = connection.Reason,
                    Existing = made == null ? tree.Queries : tree.Queries.Where(q => q.Id != made.Id).ToArray(),
                };
            }
        }
        finally { turn.Asking = false; }
    }

    /// <summary>Saves the tab's text as the new query and links the tab to it. The caller holds the tab's turn. When it cannot be
    /// saved (its folder was deleted meanwhile, the link was lost), the dialog comes back with what was typed and says why.</summary>
    private async Task<bool> SaveNewQueryAsync(QueryTab tab, NewQuery target)
    {
        while (true)
        {
            var text = await tab.Document.CurrentTextAsync().ConfigureAwait(false);
            var reply = await SaveAsNewAsync(tab, new LibraryActionRequest
            {
                Action = LibraryActions.SaveAs,
                FolderId = target.Answer.FolderId,
                Name = target.Answer.Name,
                Description = string.IsNullOrWhiteSpace(target.Answer.Description) ? null : target.Answer.Description,
                SqlText = text,
                ConnectionRef = target.ConnectionRef,
                Database = target.Database,
                Kind = target.Kind,
            }, target.Before).ConfigureAwait(false);
            // Asked again already, by another press of the keys: that dialog stays as it is, and the message says it.
            if ((reply.Ok && reply.Query != null) || _turns.GetOrCreateValue(tab).Asking)
                return await LinkFromReplyAsync(tab, reply, text, $"Saved {target.Answer.Name} to Saved queries.").ConfigureAwait(false);
            if (await AskNewQueryAsync(tab, target.Answer, reply.Message ?? "The AKML server gave no reason.").ConfigureAwait(false) is not { } again) return false;
            target = again;
        }
    }

    private const string NotSaved = "The query was not saved.";

    private async Task<bool> SaveBackAsync(QueryTab tab, LibraryLink link, string text)
    {
        var reply = await SendAsync(link.Version, force: false).ConfigureAwait(false);
        QueryDto? newest = null;
        if (reply.Status == LibraryStatuses.Conflict)
        {
            // UI test 2026-12-29 (LQ-31): who saved it, when and what, so the choice is not made blind.
            var now = await _library.GetAsync(link.QueryId).ConfigureAwait(false);
            newest = now.Ok ? now.Query : null;
            // LN-1: saved meanwhile by this tab, whose answer was lost: that is the version these changes start from.
            if (newest != null && LostSaveOf(tab) is { } lost && lost.QueryId == link.QueryId && newest.Version == lost.Version + 1
                && SavedQueryText.SameText(newest.SqlText, lost.Text))
                reply = await SendAsync(newest.Version, force: false).ConfigureAwait(false);
        }
        var forced = false;
        if (reply.Status == LibraryStatuses.Conflict)
        {
            var choice = await _dialogs.AskConflictAsync(new LibraryConflictQuestion(tab.Name, link.Version, newest?.Version ?? reply.CurrentVersion, newest, text)).ConfigureAwait(false);
            switch (choice)
            {
                case LibraryConflictChoice.SaveAsNewest:
                    reply = await SendAsync(link.Version, force: true).ConfigureAwait(false);
                    forced = true;
                    break;
                case LibraryConflictChoice.SaveAsCopy:
                    return await SaveCopyAsync(tab, link, newest, text).ConfigureAwait(false);
                default:
                    return false;
            }
        }
        return await FinishSaveAsync(tab, link, reply, text, forced).ConfigureAwait(false);

        async Task<LibraryActionResponse> SendAsync(int version, bool force)
        {
            var answer = await SendSaveAsync(tab, tab.Name, isNew: false, new LibraryActionRequest
            {
                Action = LibraryActions.Save, QueryId = link.QueryId, SqlText = text, BaseVersion = version, Force = force,
            }).ConfigureAwait(false);
            var turn = _turns.GetOrCreateValue(tab);
            if (answer.Ok) turn.Lost = null;
            if (answer.Status != LibraryService.NoAnswer) return answer;
            // A forced save starts from whatever is there: which version it made cannot be told.
            turn.Lost = force ? null : new LostSave(link.QueryId, null, null, text, version, new HashSet<string>(), tab.Document.SessionKey);
            answer.Message = LostAnswer.OfSaveBack(tab.Name);
            return answer;
        }
    }

    /// <summary>The copy keeps what <paramref name="original"/> says about itself; a tab connected through a saved connection gives it that one.</summary>
    private async Task<bool> SaveCopyAsync(QueryTab tab, LibraryLink link, QueryDto? original, string text)
    {
        var connection = await LinkableConnectionAsync(tab).ConfigureAwait(false);
        var fromTab = tab.Session.IsConnected && connection.Ref != null;
        var before = await _library.TreeAsync().ConfigureAwait(false);
        var reply = await SaveAsNewAsync(tab, new LibraryActionRequest
        {
            Action = LibraryActions.SaveAs,
            FolderId = original?.FolderId ?? link.FolderId,
            Name = CopyName(tab.Name),
            Description = original?.Description,
            SqlText = text,
            ConnectionRef = fromTab ? connection.Ref : original?.ConnectionRef,
            Database = fromTab ? connection.Database : original?.Database,
            Kind = fromTab ? KindOf(tab, null) : original?.Kind ?? KindOf(tab, null),
        }, before.Queries).ConfigureAwait(false);
        return await FinishSaveAsync(tab, link, reply, text).ConfigureAwait(false);
    }

    /// <summary>
    /// UI test 2026-12-29 (LQ-11, LQ-12): the end of a save to the linked query. One the query cannot take any more used to say
    /// only why, or to advise a copy that does not hold the changes; now it offers the way that keeps them, in place. The tab
    /// stays linked when the user cancels: unlinked, the next Ctrl+S would be a download.
    /// </summary>
    private async Task<bool> FinishSaveAsync(QueryTab tab, LibraryLink link, LibraryActionResponse reply, string text, bool forced = false)
    {
        if (reply.Ok || await CannotSaveReasonAsync(tab, link, reply).ConfigureAwait(false) is not { } reason)
            return await LinkFromReplyAsync(tab, reply, text, null, forced).ConfigureAwait(false);
        return await OfferNewQueryAsync(tab, "Your changes are not saved",
            $"{reason} Your changes to {tab.Name} are still in its tab. To keep them, save them as a query of your own.").ConfigureAwait(false);
    }

    /// <summary>The way that keeps the tab's text when its query cannot take it. The message names the tab: by the time the engine
    /// answers, another tab or another page may be on screen. The caller holds the tab's turn.</summary>
    private async Task<bool> OfferNewQueryAsync(QueryTab tab, string title, string message)
    {
        var keep = await _choices.ConfirmAsync(new DialogRequest
        {
            Title = title,
            Message = message,
            ConfirmLabel = "Save to Saved queries…",
            DialogId = "library-cannot-save",
            ConfirmTestId = "library-cannot-save-library",
            CancelTestId = "library-cannot-save-cancel",
        }).ConfigureAwait(false);
        return keep && await AskNewQueryAsync(tab).ConfigureAwait(false) is { } target && await SaveNewQueryAsync(tab, target).ConfigureAwait(false);
    }

    /// <summary>Why no save can reach the linked query; null when the engine's own words say it (too large, no connection).</summary>
    private async Task<string?> CannotSaveReasonAsync(QueryTab tab, LibraryLink link, LibraryActionResponse reply)
    {
        // The engine knows whether this person can restore it, and from which folder.
        if (reply.Status == LibraryStatuses.NotFound) return reply.Message ?? $"{tab.Name} was deleted, or you no longer have access to it.";
        if (reply.Status != LibraryStatuses.Refused) return null;
        var tree = await _library.TreeAsync().ConfigureAwait(false);
        var folderId = tree.Queries.FirstOrDefault(q => q.Id == link.QueryId)?.FolderId ?? link.FolderId;
        return tree.Ok && tree.Folders.FirstOrDefault(f => f.Id == folderId)?.Access == FolderAccessLevels.View
            ? $"{tab.Name} is in a shared folder that you can only view."
            : null;
    }

    /// <param name="forced">The save the question led to: it is a new version, also when that has the number of the one the tab held (RT-17).</param>
    private async Task<bool> LinkFromReplyAsync(QueryTab tab, LibraryActionResponse reply, string text, string? success, bool forced = false)
    {
        if (!reply.Ok || reply.Query is not { } saved)
        {
            SayFailure(tab, reply.Message ?? NotSaved);
            return false;
        }
        ForgetVersionMessage(tab);
        ForgetFailure(tab);
        // The engine found nothing to change: after a reload the tab itself could not tell.
        var unchanged = !forced && tab.Document.Library is { } link && link.QueryId == saved.Id && link.Version == saved.Version;
        await tab.Document.LinkAsync(new LibraryLink(saved.Id, saved.Version, saved.FolderId), saved.Name, text).ConfigureAwait(false);
        if (unchanged) SayNoChanges(saved.Version);
        else Say(success ?? $"Saved {saved.Name} (version {saved.Version}).", NotificationKind.Success);
        return true;
    }

    private string? _said;   // the last thing said in the status bar

    /// <summary>What an action did, in the status bar (a toast where a page has none).</summary>
    private void Say(string message, NotificationKind kind)
    {
        _said = message;
        if (_status != null) _status.SetNotice(message);
        else _notifications.Notify(message, kind);
    }

    internal static string CopyName(string name) => SavedQueryText.CopyName(name);

    // ── Open ─────────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// A saved query in a new tab (or the empty active one), linked to it, on its linked connection when the user can still use
    /// it; a query already open in a linked tab shows that tab, with the newest version (<see cref="UpdateOpenTabAsync"/>). A reviewed query (<paramref name="forUserId"/>, read-only)
    /// opens unlinked and unconnected, as a copy that says whose it is (<paramref name="ownerName"/>): it is not the user's.
    /// After <paramref name="cancel"/> no tab is opened, changed or shown any more.
    /// </summary>
    public Task<QueryTab?> OpenAsync(IQueryTabs tabs, string queryId, string? forUserId = null, string? ownerName = null, CancellationToken cancel = default)
    {
        ArgumentNullException.ThrowIfNull(tabs);
        // UI test 2026-12-29 (LQ-1): a double click on Open is one Open. The second asked the same question again.
        if (_opening is { } running && running.Query == (queryId, forUserId) && !running.Open.IsCompleted
            && !running.Cancel.IsCancellationRequested) return running.Open;
        var open = OpenOnceAsync(tabs, queryId, forUserId, ownerName, cancel);
        _opening = ((queryId, forUserId), open, cancel);
        return open;
    }

    private ((string QueryId, string? ForUserId) Query, Task<QueryTab?> Open, CancellationToken Cancel)? _opening;

    private async Task<QueryTab?> OpenOnceAsync(IQueryTabs tabs, string queryId, string? forUserId, string? ownerName, CancellationToken cancel)
    {
        await tabs.LoadAsync().ConfigureAwait(false);   // after a reload of Saved queries nothing has read the tabs yet
        var reply = await _library.GetAsync(queryId, forUserId).ConfigureAwait(false);
        if (cancel.IsCancellationRequested) return null;
        // Already open in a linked tab: that tab is shown, as SSMS shows an open file again.
        if (forUserId == null && tabs.Tabs.FirstOrDefault(t => t.Document.Library?.QueryId == queryId) is { } open
            && await UpdateOpenTabAsync(open, queryId, reply, cancel).ConfigureAwait(false))
        {
            if (cancel.IsCancellationRequested) return null;
            await tabs.ActivateAsync(open).ConfigureAwait(false);
            return open;
        }
        if (!reply.Ok || reply.Query is not { } query)
        {
            _notifications.Notify(reply.Message ?? "The saved query was not found.", NotificationKind.Error);
            return null;
        }
        if (forUserId != null)
        {
            var copy = await tabs.OpenInNewTabAsync(query.SqlText, CopyName(query.Name), autorun: false, connection: TabConnection.None).ConfigureAwait(false);
            if (copy != null)
                _notifications.Notify(string.Format(System.Globalization.CultureInfo.InvariantCulture, ReviewCopyNotice,
                    string.IsNullOrEmpty(ownerName) ? "another person's" : ownerName + "'s"), NotificationKind.Info, ReadingTime);
            return copy;
        }

        var (connection, unavailable) = await ConnectionForAsync(query).ConfigureAwait(false);
        if (cancel.IsCancellationRequested) return null;
        var tab = await tabs.OpenInNewTabAsync(query.SqlText, query.Name, autorun: false,
            link: new LibraryLink(query.Id, query.Version, query.FolderId), connection: connection).ConfigureAwait(false);
        if (tab != null && unavailable != null)
            _notifications.Notify(string.Format(System.Globalization.CultureInfo.InvariantCulture, NoConnectionNotice, unavailable), NotificationKind.Warning, ReadingTime);
        return tab;
    }

    /// <summary>
    /// UI test 2026-12-29 (LQ-1): brings the open tab of a saved query up to what the library holds now. It showed the text it was
    /// opened with, silently, after a colleague's save or the user's own Restore. A tab without unsaved changes takes the newer
    /// version; one with changes asks, and keeps them unless the user says otherwise (its next save then asks as before). A save of the
    /// tab that is still on its way goes first; false when it moved the tab to another query (Save as a copy).
    /// </summary>
    private async Task<bool> UpdateOpenTabAsync(QueryTab tab, string queryId, LibraryResponse reply, CancellationToken cancel)
    {
        var turn = _turns.GetOrCreateValue(tab);
        await turn.Gate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (tab.Document.Library is not { } link || link.QueryId != queryId) return false;
            if (cancel.IsCancellationRequested) return true;   // closed while a save of the tab was waited for
            await TakeNewestAsync(tab, link, reply).ConfigureAwait(false);
            turn.Saved = true;
            return true;
        }
        finally
        {
            turn.Gate.Release();
        }
    }

    private async Task TakeNewestAsync(QueryTab tab, LibraryLink link, LibraryResponse reply)
    {
        if (!reply.Ok || reply.Query is not { } query)
        {
            _notifications.Notify($"{reply.Message ?? "The saved query could not be read."} Your tab keeps the text it has.", NotificationKind.Warning);
            return;
        }
        // Not below the tab's version either: a save of the tab was answered while this one was read.
        if (query.Version < link.Version) return;
        // A rename or a move makes no version, and the tab has the query's name whatever is answered below.
        await tab.Document.TakeLibraryPlaceAsync(query.Name, query.FolderId).ConfigureAwait(false);
        if (query.Version == link.Version) return;
        var newer = new LibraryLink(query.Id, query.Version, query.FolderId);
        if (SavedQueryText.SameText(tab.Text, query.SqlText))
        {
            await tab.Document.LinkAsync(newer, query.Name, query.SqlText).ConfigureAwait(false);
            return;
        }
        if (tab.IsModified && !await _choices.ConfirmAsync(new DialogRequest
        {
            Title = "The saved query has changed",
            Message = $"{query.Name} is now at version {query.Version}{SavedBy(query.ModifiedBy)}. " +
                      $"Your tab started from version {link.Version} and has changes that are not saved.",
            Details = new[]
            {
                $"Keep my changes: the tab stays as it is. When you save it, you choose what happens to version {query.Version}.",
                $"Load version {query.Version}: the changes in the tab are lost.",
            },
            ConfirmLabel = $"Load version {query.Version}",
            CancelLabel = "Keep my changes",
            Destructive = true,
            DialogId = "library-newer",
            ConfirmTestId = "library-newer-load",
            CancelTestId = "library-newer-keep",
        }).ConfigureAwait(false)) return;

        tab.Text = query.SqlText;
        await tab.Document.SetTextAsync(query.SqlText).ConfigureAwait(false);
        await tab.Document.LinkAsync(newer, query.Name, query.SqlText).ConfigureAwait(false);
        // They belong to the text that was replaced.
        tab.Findings = null;
        tab.ErrorMark = null;
        SayVersion(tab, $"Loaded version {query.Version} of {query.Name}, saved meanwhile{(string.IsNullOrEmpty(query.ModifiedBy) ? string.Empty : " by " + query.ModifiedBy)}.");
    }

    /// <summary>
    /// The connection a saved query opens on: null (the active tab's, as History opens) when it has no link; its saved connection
    /// on its database; or none, with the reason. The user may never have had it, and its name is not theirs to know then: the
    /// database, which the query itself says, is named instead. Nor does the browser know whether it is gone for everybody.
    /// </summary>
    private async Task<(TabConnection? Connection, string? Unavailable)> ConnectionForAsync(QueryDto query)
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
        var database = string.IsNullOrWhiteSpace(query.Database) ? string.Empty : $" (database {query.Database})";
        return (TabConnection.None,
            saved?.Name is { Length: > 0 } name ? $"{name} was deleted, or you do not have access to it"
            : reference.StartsWith(LibraryConnectionRefs.Personal, StringComparison.Ordinal) ? $"the connection it is linked to is not one of your saved connections{database}"
            : $"the connection it is linked to{database} was deleted, or you do not have access to it");
    }

    // ── helpers ──────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>The folders a query can be saved in, as paths, the root of My queries first; deleted ones and those the user may
    /// only view are left out.</summary>
    internal static List<LibraryFolderChoice> FolderChoices(IReadOnlyList<FolderDto> folders)
    {
        var paths = FolderPaths(folders);
        bool Writable(FolderDto f) => f.Access is FolderAccessLevels.Owner or FolderAccessLevels.Edit;
        return folders
            .Where(f => f.DeletedUtc == null && Writable(f))
            .Select(f => (Folder: f, Path: paths[f.Id]))
            .OrderBy(x => x.Folder.Kind == FolderKinds.Private ? 0 : 1)
            .ThenBy(x => x.Path, StringComparer.CurrentCultureIgnoreCase)
            .Select(x => new LibraryFolderChoice(x.Folder.Id, x.Path))
            .ToList();
    }

    /// <summary>Where each folder is ("My queries / Finance / 2026"), by its id; deleted ones are left out.</summary>
    internal static Dictionary<string, string> FolderPaths(IReadOnlyList<FolderDto> folders)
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
        return live.Values.ToDictionary(f => f.Id, PathOf);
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

    /// <summary>The kind of the tab's connection; without one, that of the saved query the text comes from (<paramref name="from"/>).</summary>
    private static string KindOf(QueryTab tab, string? from) =>
        tab.Session.Binding == null && from != null ? from
        : (tab.Session.Binding?.Kind ?? tab.Session.Kind) == DatabaseKind.PostgreSql ? ConnectionKinds.PostgreSql : ConnectionKinds.SqlServer;
}
