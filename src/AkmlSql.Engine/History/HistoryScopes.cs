using AkmlSql.Core.Ipc.Messages;

namespace AkmlSql.Engine.History;

/// <summary>
/// Spec 048 (T091, research R16): whose history a request is. Null means the classic database, exactly as before — the
/// named pipe (SSMS), and a browser while Team mode has never been on.
/// </summary>
public interface IHistoryScopes
{
    /// <summary>The caller's scope in the Team store's history database, ready to use; null for the classic database.</summary>
    Task<HistoryCallerScope?> ResolveAsync();

    /// <summary>A reviewer looked at another user's history (<c>review.history</c>, once per reviewer and user per 10 minutes).</summary>
    void AuditReview(string reviewerUserId, string targetUserId);
}

/// <summary>
/// The caller in the Team store's history database: <paramref name="Database"/> is the per-user database itself (each use goes
/// through <see cref="HistoryDatabase.ForUser"/>), <paramref name="UserId"/> the signed-in user (the owner while Team mode is
/// off), and <paramref name="CanReview"/> whether they hold <c>activity.review</c>.
/// </summary>
public sealed record HistoryCallerScope(HistoryDatabase Database, string UserId, bool CanReview);

/// <summary>Spec 048: the words history refusals use in Team mode.</summary>
public static class HistoryTeamTexts
{
    /// <summary>A search for another user's history without activity.review.</summary>
    public const string ReviewNotAllowed = "You don't have permission to review other users' history.";

    /// <summary>A change to history being reviewed.</summary>
    public const string ReviewReadOnly = "Another user's history is read-only.";

    /// <summary>An entry that is not the caller's (and not reviewable): it does not exist for them.</summary>
    public const string NotFound = HistoryActions.NotFound;

    /// <summary>Export to a file and SSMS's open-state reconciliation are for the engine's own machine, never a browser.</summary>
    public const string NotFromBrowser = "This history action isn't available from a browser.";
}
