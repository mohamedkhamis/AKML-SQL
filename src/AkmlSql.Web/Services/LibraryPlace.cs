namespace AkmlSql.Web.Services;

/// <summary>
/// UI test 2026-12-29, LQ-24: the folder Saved queries showed last, for as long as this page of the browser lives. The page is made
/// anew at each visit and the menu's link to it names no folder. Kept with the account and, in a review, with the person
/// reviewed: another one starts at My queries.
/// </summary>
public sealed class LibraryPlace
{
    private (string? User, string? Reviewed, string? Node, string? Name) _last;
    private (string? User, string? Reviewed, string Words) _search = (null, null, string.Empty);

    public void Keep(string? userId, string? reviewedUserId, string? node, string? name) => _last = (userId, reviewedUserId, node, name);

    /// <summary>What the folder was called, for the title while the list is read again; null when it is not the one shown last.</summary>
    public string? NameOf(string node) => _last.Node == node ? _last.Name : null;

    /// <summary>The folder id or tree node; null for My queries.</summary>
    public string? Of(string? userId, string? reviewedUserId) =>
        _last.User == userId && _last.Reviewed == reviewedUserId ? _last.Node : null;

    /// <summary>CB-4: the words in the search box, which come back with the folder.</summary>
    public void KeepWords(string? userId, string? reviewedUserId, string words) => _search = (userId, reviewedUserId, words);

    public string WordsOf(string? userId, string? reviewedUserId) =>
        _search.User == userId && _search.Reviewed == reviewedUserId ? _search.Words : string.Empty;
}
