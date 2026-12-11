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
        /// <summary>The end of every refusal of one statement.</summary>
        public const string NothingRunSuffix = "Nothing in the script was run.";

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
        public static string SyntaxError(int line, int column, string message) =>
            $"Line {line}{(column > 0 ? $", column {column}" : string.Empty)}: {message.TrimEnd()} {SyntaxMarker} to check it. {NothingRunSuffix}";

        /// <summary>A refusal line is about a script that could not be read (the old unclassifiable text or <see cref="SyntaxError"/>).</summary>
        public static bool IsSyntaxText(string? text) =>
            text != null && (string.Equals(text, Unclassifiable, StringComparison.Ordinal) || text.Contains(SyntaxMarker));

        /// <summary>Live QA cycle 2 (M3): a statement that reaches a database outside the shared connection's list.</summary>
        public static string DatabaseReached(int line, string verb, string database, string connectionName, IEnumerable<string> allowed) =>
            $"Line {line}: {verb} reaches the database {database} — {connectionName} is limited to {string.Join(", ", allowed)}. {NothingRunSuffix}";

        /// <summary>The role does not hold the permission a class needs.</summary>
        /// <remarks>
        /// UI review 2026-12-03, TM12: a plain SELECT is a read, so a SELECT refused for creating a table is a
        /// <c>SELECT … INTO</c>, and one refused for changing data is a <c>SELECT … INTO</c> or (PostgreSQL) a SELECT whose
        /// <c>WITH</c> changes data. It is named that way so the text does not read as if SELECT itself were refused.
        /// </remarks>
        public static string MissingPermission(int line, string verb, string statementClass) =>
            $"Line {line}: {WritingVerb(verb, statementClass)} needs the \"{TeamPermissions.Label(StatementClasses.PermissionFor(statementClass))}\" permission. {NothingRunSuffix}";

        private static string WritingVerb(string verb, string statementClass)
        {
            if (!string.Equals(verb, "SELECT", StringComparison.OrdinalIgnoreCase)) return verb;
            if (statementClass == StatementClasses.Schema) return "SELECT INTO";
            if (statementClass == StatementClasses.Data) return "A SELECT that writes data";
            return verb;
        }

        /// <summary>The role allows it, the connection's grant level does not.</summary>
        public static string NotOnConnection(int line, string verb, string connectionName, string level) =>
            $"Line {line}: {verb} is not allowed on {connectionName}, which is shared with you as {GrantLevels.Label(level)}. {NothingRunSuffix}";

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
    }
}
