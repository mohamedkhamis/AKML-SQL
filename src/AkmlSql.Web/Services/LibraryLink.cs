namespace AkmlSql.Web.Services;

/// <summary>
/// Spec 048 (US2, web-ui.md §6): the saved query a tab's document is linked to — its id, the version the tab opened or last
/// saved (the base of the next save, FR-038), and its folder. Kept in the tab's <c>tab:{id}</c> record.
/// </summary>
public sealed record LibraryLink(string QueryId, int Version, string? FolderId)
{
    /// <summary>The link a tab record holds; null when the record is not linked.</summary>
    public static LibraryLink? FromRecord(EditorSessionRecord? record) =>
        string.IsNullOrEmpty(record?.LibraryQueryId) ? null : new LibraryLink(record!.LibraryQueryId!, record.LibraryVersion, record.LibraryFolderId);

    /// <summary>Write this link (or none) into a tab record.</summary>
    public static void ToRecord(LibraryLink? link, EditorSessionRecord record)
    {
        record.LibraryQueryId = link?.QueryId;
        record.LibraryVersion = link?.Version ?? 0;
        record.LibraryFolderId = link?.FolderId;
    }
}

/// <summary>Spec 048 (US2, web-ui.md §6): the editor's library commands (palette, menus and the Ctrl+K chords).</summary>
public static class LibraryCommands
{
    /// <summary>"Save to Saved queries…" (Ctrl+K, Ctrl+Q).</summary>
    public const string SaveToLibrary = "editor:save-to-library";

    /// <summary>"Open saved query…" (Ctrl+K, Ctrl+O): a palette list that searches the library.</summary>
    public const string Open = "library:open";
}
