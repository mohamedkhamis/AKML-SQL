using System.Security.Cryptography;
using System.Text;
using AkmlSql.Core.Ipc.Messages;

namespace AkmlSql.Engine.Team;

/// <summary>
/// UI test 2026-12-29, AD-8: which list of grants an administrator changed. A grants dialog saves the whole list, so one that was
/// open while someone else took access away gave it back. The version is made from the list itself: a grant that went with its
/// role or account counts too, there is nothing to store, and the connection's own row version, which an open editor holds,
/// stays as it is.
/// </summary>
internal static class GrantList
{
    public static string Version(IEnumerable<ConnectionGrantDto> grants) => Version(grants.Select(g => (g.PrincipalType, g.PrincipalId, g.Level)));

    public static string Version(IEnumerable<FolderGrantDto> grants) => Version(grants.Select(g => (g.PrincipalType, g.PrincipalId, g.Access)));

    private static string Version(IEnumerable<(string Type, string Id, string Level)> grants)
    {
        var lines = grants.Select(g => $"{g.Type}\n{g.Id}\n{g.Level}\n").Order(StringComparer.Ordinal);
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Concat(lines))), 0, 16);
    }

    /// <summary>
    /// The change was made from another list than the stored one. Not when the stored list is already what is asked for: the
    /// answer to the first save was lost and it is sent again. No version (a page from before it): not checked.
    /// </summary>
    public static bool ChangedSince(string? opened, string stored, string asked) =>
        !string.IsNullOrEmpty(opened) && opened != stored && asked != stored;
}
