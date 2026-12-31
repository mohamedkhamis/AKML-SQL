using AkmlSql.Core.Ipc.Messages;

namespace AkmlSql.Web.Services;

/// <summary>
/// The one rule for "this folder already has a saved query of that name" (UI test 2026-12-29, ER-4): trimmed, any letter case. The
/// library keeps two of one name, so it is a warning wherever a query gets a name or a folder: Save, Rename, Move to.
/// </summary>
internal static class LibraryNames
{
    public static bool Taken(IEnumerable<QueryHeaderDto>? queries, string folderId, string name, string? exceptId = null) =>
        !string.IsNullOrWhiteSpace(name)
        && queries?.Any(q => q.FolderId == folderId && q.Id != exceptId
                             && string.Equals(q.Name.Trim(), name.Trim(), StringComparison.CurrentCultureIgnoreCase)) == true;
}
