using System;
using System.Linq;
using AkmlSql.Core.Team;

namespace AkmlSql.Web.Services;

/// <summary>
/// UI test 2026-12-29, CN-7: what a person can really do on a shared connection, in words. The engine runs a statement only when
/// both the grant and the role allow its class (statement-classes.md section 1), so the grant alone promises too much: it is
/// named as it is while the role allows all of it, and otherwise what is left is named, with "(your role)" as the reason.
/// </summary>
internal static class SharedAccess
{
    internal const string RoleNote = " (your role)";

    internal static string LevelLabel(string? level) => level switch
    {
        GrantLevels.Read => "Read only",
        GrantLevels.ReadWrite => "Read and change data",
        GrantLevels.Full => "Full access",
        _ => string.Empty,
    };

    internal static string Describe(string? level, Func<string, bool> hasPermission)
    {
        var granted = GrantLevels.ClassesOf(level ?? string.Empty);
        var left = granted.Where(c => hasPermission(StatementClasses.PermissionFor(c))).ToArray();
        if (left.Length == granted.Count) return LevelLabel(level);
        if (left.Length == 0) return "No queries" + RoleNote;
        // A level that allows just this has its words already.
        if (GrantLevels.All.FirstOrDefault(l => GrantLevels.ClassesOf(l).SequenceEqual(left)) is { } same) return LevelLabel(same) + RoleNote;
        var words = left.Select(WordsFor).ToArray();
        var text = words.Length == 1 ? words[0] + " only" : string.Join(", ", words.SkipLast(1)) + " and " + words[^1];
        return char.ToUpperInvariant(text[0]) + text[1..] + RoleNote;
    }

    private static string WordsFor(string statementClass) => statementClass switch
    {
        StatementClasses.Read => "read",
        StatementClasses.Data => "change data",
        StatementClasses.Schema => "change tables and other objects",
        StatementClasses.Procedures => "run procedures",
        StatementClasses.Admin => "run administration statements",
        _ => statementClass,
    };
}
