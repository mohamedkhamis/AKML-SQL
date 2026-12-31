using System;
using System.Collections.Generic;
using System.Linq;
using AkmlSql.Core.Ipc.Messages;

namespace AkmlSql.Core.Team
{
    /// <summary>
    /// Spec 048 (contracts/statement-classes.md §4, ipc-team.md §5): the words a refused script and a refused Apply are answered
    /// with, built in one place so the engine writes them and the browser recognises them (a refusal changes nothing on the
    /// wire: <c>Status = Error</c>, one Error message per refused statement).
    /// </summary>
    public static class StatementRefusalTexts
    {
        /// <summary>The end of every refusal of one statement: on the wire each line stands alone, and an older page recognises it
        /// by this ending. A list of refusals says it once (<see cref="InAList"/>, <see cref="AboveTheList"/>).</summary>
        public const string NothingRunSuffix = "Nothing in the script was run.";

        /// <summary>UI test 2026-12-29, GR-16: who can help with a refusal that is about permissions.</summary>
        public const string WhoCanHelp = "An administrator can change your access.";

        /// <summary>The script could not be read and the role cannot run administration statements.</summary>
        public const string Unclassifiable =
            "AKML could not read this script, so it cannot check it, and your role cannot run administration statements. Nothing was run.";

        /// <summary>Code review of PR #262: the session connected elsewhere between reading its connection and checking the
        /// script, so the check would have been made for another connection than the one the script would run on. Not a
        /// permission refusal (it does not end with <see cref="NothingRunSuffix"/>), so the browser shows it as an error.</summary>
        public const string ConnectionChanged =
            "This query window connected to another server or connection while the script was being checked, so nothing was run. Run it again.";

        /// <summary>The same for a grid Apply.</summary>
        public const string ApplyConnectionChanged =
            "This query window connected to another server or connection while the edits were being checked. Nothing was saved; apply them again.";

        /// <summary>A grid Apply without both permissions (ipc-team.md §5).</summary>
        public const string ApplyNotPermitted =
            "Editing data needs the Edit data in the results grid and Run data-change statements permissions on this connection.";

        /// <summary>Live QA cycle 2 (M2): the words that mark a refusal of a script AKML could not read.</summary>
        public const string SyntaxMarker = "AKML could not read this script";

        /// <summary>Live QA cycle 2 (M2): a script that does not parse, for a role that can't run what it can't check. The
        /// parser's own words and place come first, so the line is the one to fix.</summary>
        public static string SyntaxError(int line, int column, string message)
        {
            // PostgreSQL's messages have no full stop, SQL Server's do.
            var words = message.TrimEnd();
            if (words.Length > 0 && ".!?".IndexOf(words[words.Length - 1]) < 0) words += ".";
            return $"Line {line}{(column > 0 ? $", column {column}" : string.Empty)}: {words} {CouldNotRead} {NothingRunSuffix}";
        }

        private const string CouldNotRead = SyntaxMarker + " to check it.";

        /// <summary>A refusal line is about a script that could not be read (the old unclassifiable text or <see cref="SyntaxError"/>).</summary>
        public static bool IsSyntaxText(string? text) =>
            text != null && (string.Equals(text, Unclassifiable, StringComparison.Ordinal)
                || text.EndsWith(CouldNotRead + " " + NothingRunSuffix, StringComparison.Ordinal));

        /// <summary>Live QA cycle 2 (M3): a statement that reaches a database outside the shared connection's list.</summary>
        public static string DatabaseReached(int line, string verb, string database, string connectionName, IEnumerable<string> allowed) =>
            $"Line {line}: {verb} {Reaches(database, connectionName, allowed)} {NothingRunSuffix}";

        /// <summary>The same as a second sentence, when the statement is refused for something else too (ER-1).</summary>
        public static string AlsoReaches(string database, string connectionName, IEnumerable<string> allowed) =>
            $"It also {Reaches(database, connectionName, allowed)}";

        private static string Reaches(string database, string connectionName, IEnumerable<string> allowed) =>
            $"reaches the database {database} — {connectionName} is limited to {string.Join(", ", allowed)}.";

        /// <summary>The role does not hold the permission a class needs.</summary>
        /// <param name="hint">A sentence that says how to write the statement so that it runs.</param>
        public static string MissingPermission(int line, string verb, string statementClass, string? hint = null) =>
            MissingPermissions(line, WritingVerb(verb, new[] { statementClass }), new[] { statementClass }, hint);

        /// <summary>The role does not hold the permissions these classes need: all of them are named, or the administrator who grants
        /// the one that was named sees the next run refused for another (UI test 2026-12-29, ER-1).</summary>
        /// <param name="more">What else is in the way, or how to write the statement so that it runs; whole sentences.</param>
        public static string MissingPermissions(int line, string verb, IReadOnlyList<string> statementClasses, string? more = null)
        {
            var names = statementClasses.Select(c => $"\"{TeamPermissions.Label(StatementClasses.PermissionFor(c))}\"").ToArray();
            var last = names[names.Length - 1];
            var needed = names.Length == 1 ? $"{last} permission" : $"{string.Join(", ", names.Take(names.Length - 1))} and {last} permissions";
            return $"Line {line}: {verb} needs the {needed}. {Sentence(more)}{NothingRunSuffix}";
        }

        /// <summary>UI test 2026-12-29, GR-8: <c>UPDATE T … FROM #work AS t</c>. In a case-sensitive database T is a table, and AKML does
        /// not know which kind this one is, so it takes it for a table and says how to write the alias (or the CTE).</summary>
        public static string ReadAsATable(string typed, string meant) => $"AKML takes {typed} for a table: if you mean {meant}, write it the same way.";

        private static string Sentence(string? text) => string.IsNullOrEmpty(text) ? string.Empty : text + " ";

        /// <summary>
        /// UI review 2026-12-03, TM12: a plain SELECT is a read, so a SELECT that creates a table is a <c>SELECT … INTO</c>, and one
        /// that only changes data is (PostgreSQL) a SELECT whose <c>WITH</c> does. It is named that way so the text does not read
        /// as if SELECT itself were refused.
        /// </summary>
        /// <param name="statementClasses">Every class the statement needs.</param>
        public static string WritingVerb(string verb, IEnumerable<string> statementClasses)
        {
            if (!string.Equals(verb, "SELECT", StringComparison.OrdinalIgnoreCase)) return verb;
            var classes = new HashSet<string>(statementClasses, StringComparer.Ordinal);
            if (classes.Contains(StatementClasses.Schema)) return "SELECT INTO";
            return classes.Contains(StatementClasses.Data) && !classes.Contains(StatementClasses.Admin) ? "A SELECT that writes data" : verb;
        }

        /// <summary>The role allows it, the connection's grant level does not.</summary>
        public static string NotOnConnection(int line, string verb, string connectionName, string level, string? hint = null) =>
            $"Line {line}: {verb} {NotAllowedOn(connectionName, level)} {Sentence(hint)}{NothingRunSuffix}";

        /// <summary>The same as a second sentence, when the role lacks a permission too (ER-1).</summary>
        public static string AlsoNotOnConnection(string connectionName, string level) => $"It is also {NotAllowedOn(connectionName, level).Substring(3)}";

        private static string NotAllowedOn(string connectionName, string level) =>
            $"is not allowed on {connectionName}, which is shared with you as {GrantLevels.Label(level)}.";

        /// <summary><c>USE</c> of a database the shared connection does not list.</summary>
        public static string DatabaseNotAllowed(int line, string database, string connectionName, IEnumerable<string> allowed) =>
            $"Line {line}: USE {database} — {connectionName} is limited to {string.Join(", ", allowed)}. {NothingRunSuffix}";

        /// <summary>
        /// Whether a reply is a refusal before anything ran: an error status, no result sets, and every error line one of the
        /// refusal texts. The browser then shows "Not run: permission" and the Messages tab.
        /// </summary>
        public static bool IsRefusal(ExecuteQueryResult? result)
        {
            if (result == null || result.Status != ExecuteStatus.Error) return false;
            if (result.ResultSets != null && result.ResultSets.Length > 0) return false;
            var errors = (result.MessageDetails ?? Array.Empty<ExecuteMessageDto>()).Where(m => m.Kind == ExecuteMessageKind.Error).ToList();
            return errors.Count > 0 && errors.All(m => IsRefusalText(m.Text));
        }

        public static bool IsRefusalText(string? text) =>
            text != null && (text.EndsWith(NothingRunSuffix, StringComparison.Ordinal) || string.Equals(text, Unclassifiable, StringComparison.Ordinal));

        /// <summary>
        /// UI test 2026-12-29, GR-16: a refusal as one line of a list, without the sentences every line ends with. They stand
        /// once above the list (<see cref="AboveTheList"/>).
        /// </summary>
        public static string InAList(string? text)
        {
            var line = text ?? string.Empty;
            foreach (var ending in new[] { NothingRunSuffix, CouldNotRead })
                if (line.EndsWith(" " + ending, StringComparison.Ordinal)) line = line.Substring(0, line.Length - ending.Length - 1);
            return line;
        }

        /// <summary>The line above the refusals of a script, where it is seen however long the list is: that nothing was run, and
        /// who can change that. Null when the reply is no refusal, or its text says it already (<see cref="Unclassifiable"/>).</summary>
        public static string? AboveTheList(ExecuteQueryResult? result)
        {
            if (!IsRefusal(result)) return null;
            var errors = result!.MessageDetails.Where(m => m.Kind == ExecuteMessageKind.Error).ToList();
            if (errors.All(m => string.Equals(m.Text, Unclassifiable, StringComparison.Ordinal))) return null;
            return errors.Any(m => IsSyntaxText(m.Text)) ? CouldNotRead + " " + NothingRunSuffix : NothingRunSuffix + " " + WhoCanHelp;
        }
    }
}
