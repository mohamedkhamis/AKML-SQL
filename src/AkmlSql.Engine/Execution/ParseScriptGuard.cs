using System;
using System.Collections.Generic;
using System.IO;
using AkmlSql.Core.Ipc.Messages;
using AkmlSql.Engine.Parser;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace AkmlSql.Engine.Execution
{
    /// <summary>
    /// Spec 041 (R21), review of PR #262 (R03) — what Parse may send to SQL Server. Parse sends each batch under
    /// <c>SET PARSEONLY ON</c>, and the server runs nothing while that holds. But the setting is the session's and it is set
    /// while a batch is PARSED: a batch that holds <c>SET PARSEONLY OFF</c> anywhere — inside <c>IF 1 = 0</c>, in an option
    /// list, before or after a syntax error — switches it off for the whole of itself and for every later batch, which then
    /// run for real (verified on SQL Server 2019, 2026-12-03; <c>specs/041-web-ssms-ux-parity/contracts/ipc.md</c>). So Parse
    /// promises to run nothing only for a script that cannot change the setting, and that is decided here, before the
    /// session's connection is touched. A script is sent only when, for every batch:
    /// <list type="bullet">
    ///   <item>the engine's parser read the batch to its last character (ScriptDom takes U+FFFF for the end of the text, the
    ///   server does not: a statement behind it in a comment is seen by the server only);</item>
    ///   <item>it parsed. A batch that does not is answered from the parser's own errors: the server reads the option's name
    ///   in spellings the parser does not know (it ignores some characters inside a name and takes some letters for
    ///   others), and those never parse here;</item>
    ///   <item>no statement in it, nested ones included, sets PARSEONLY;</item>
    ///   <item>and its text does not hold the word at all — in a comment, a string or a name, with or without characters
    ///   outside ASCII inside it. This last one does not depend on how either parser reads the text.</item>
    /// </list>
    /// <c>SET NOEXEC</c> and <c>SET FMTONLY</c> are not refused: under PARSEONLY they are not executed, so they run nothing
    /// and do not stay set (verified the same day). Everything else keeps the server's check.
    /// </summary>
    internal static class ParseScriptGuard
    {
        /// <summary>The Messages line that says where the check ran (the browser's own check has the same line for itself).</summary>
        internal const string CheckedInEngine = "Checked in the engine; the server was not asked.";

        /// <summary>The same, for a script that parses and only holds the word.</summary>
        internal const string MentionsParseOnlyNote =
            "Checked in the engine; the server was not asked, because the script holds the word PARSEONLY.";

        /// <summary>The error on the line of a statement that sets PARSEONLY.</summary>
        internal const string SetsParseOnly =
            "Parse does not check a script that sets PARSEONLY: the statement would switch the check off, and the script would run. Remove it and parse again.";

        /// <summary>The error on the line the parser stopped reading at.</summary>
        internal const string StopsReading =
            "Parse cannot read past the character U+FFFF on this line. Remove it and parse again.";

        /// <summary>The error on the line that holds U+0000.</summary>
        internal const string HoldsNul =
            "Parse does not check a script that holds the character U+0000 on this line. Remove it and parse again.";

        internal const string NotReadToTheEnd = "Parse could not read this batch to its end.";

        // The server's number and level for "Incorrect syntax near …", which is what an error of the engine's parser stands
        // for (the web's own check words them the same way: AkmlSql.Web SyntaxCheck).
        private const int SyntaxErrorNumber = 102;
        private const int SyntaxErrorSeverity = 15;

        private const string Word = "PARSEONLY";
        private const char EndOfText = '\uFFFF';

        private readonly record struct Finding(int Line, string Text, bool Syntax);

        /// <summary>
        /// Null: every batch may be sent. Otherwise the whole reply — nothing is sent, not even <c>SET PARSEONLY ON</c>: the
        /// batches as the engine's parser found them, each error on its batch and line, and a line that says the server was
        /// not asked.
        /// </summary>
        internal static ExecuteQueryResult? AnswerWithoutServer(IReadOnlyList<SqlBatchSpan> batches)
        {
            var findings = new List<Finding>[batches.Count];
            bool anyFinding = false, mentioned = false;
            for (int b = 0; b < batches.Count; b++)
            {
                findings[b] = Read(batches[b].Text);
                anyFinding |= findings[b].Count > 0;
                mentioned |= MentionsParseOnly(batches[b].Text);
            }
            if (!anyFinding && !mentioned) return null;

            var outcome = new ExecuteOutcome();
            outcome.ReserveBatches(batches.Count);
            outcome.AddSystem(anyFinding ? CheckedInEngine : MentionsParseOnlyNote);
            for (int b = 0; b < batches.Count; b++)
            {
                outcome.BeginBatch(batches[b], 1);
                foreach (var finding in findings[b])
                {
                    if (finding.Syntax) outcome.AddServerMessage(SyntaxErrorNumber, SyntaxErrorSeverity, 1, finding.Line, null, finding.Text);
                    else outcome.AddEngineError(finding.Text, finding.Line);
                }
                outcome.EndBatch(0);
            }
            return outcome.Build(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        }

        /// <summary>What stops one batch from being sent, each with its line in the batch; empty when nothing does.</summary>
        private static List<Finding> Read(string text)
        {
            var findings = new List<Finding>();
            int stop = text.IndexOf(EndOfText);
            if (stop >= 0)
            {
                findings.Add(new Finding(LineAt(text, stop), StopsReading, Syntax: false));
                return findings;
            }
            // U+0000 likewise: the two parsers need not agree on where text holding it ends (security review of 866f8008).
            int nul = text.IndexOf('\0');
            if (nul >= 0)
            {
                findings.Add(new Finding(LineAt(text, nul), HoldsNul, Syntax: false));
                return findings;
            }

            TSqlFragment? fragment;
            IList<ParseError> errors;
            try
            {
                fragment = Parse(text, quotedIdentifiers: true, out errors);
                // A session may run with QUOTED_IDENTIFIER OFF, where "text" is a string and not a name. The tokens end at the
                // same places either way, so a batch that reads cleanly one way holds no statement the other way would add.
                if (errors.Count > 0)
                {
                    var relaxed = Parse(text, quotedIdentifiers: false, out var relaxedErrors);
                    if (relaxedErrors.Count == 0) (fragment, errors) = (relaxed, relaxedErrors);
                }
            }
            catch (Exception ex)
            {
                // Whatever the parser could not survive is not sent either.
                findings.Add(new Finding(1, "Parse could not read this batch: " + ex.Message, Syntax: false));
                return findings;
            }

            foreach (var error in errors)
                findings.Add(new Finding(Math.Max(1, error.Line), error.Message, Syntax: true));
            if (findings.Count > 0) return findings;

            int read = CharactersRead(fragment);
            if (fragment == null || read != text.Length)
            {
                findings.Add(new Finding(LineAt(text, Math.Min(Math.Max(read, 0), text.Length)), NotReadToTheEnd, Syntax: false));
                return findings;
            }

            var finder = new ParseOnlyFinder();
            fragment.Accept(finder);
            foreach (var line in finder.Lines)
                findings.Add(new Finding(Math.Max(1, line), SetsParseOnly, Syntax: false));
            return findings;
        }

        // The newest grammar, whatever the server is: syntax an older server does not know is sent, and the server says so.
        private static TSqlFragment? Parse(string text, bool quotedIdentifiers, out IList<ParseError> errors)
        {
            var parser = new TSql170Parser(quotedIdentifiers);
            using var reader = new StringReader(text);
            return parser.Parse(reader, out errors);
        }

        /// <summary>How many characters the fragment's tokens cover: the whole text when the parser read all of it.</summary>
        private static int CharactersRead(TSqlFragment? fragment)
        {
            if (fragment?.ScriptTokenStream is not { } tokens) return -1;
            int read = 0;
            foreach (var token in tokens)
            {
                if (token.TokenType == TSqlTokenType.EndOfFile) continue;
                read += token.Text?.Length ?? 0;
            }
            return read;
        }

        /// <summary>
        /// Whether the text holds the word PARSEONLY anywhere, in any case, ignoring every character outside printable ASCII
        /// (the server ignores many of them inside a name: a zero-width joiner, a tatweel, letters newer than its sort table).
        /// </summary>
        internal static bool MentionsParseOnly(string text)
        {
            int matched = 0;
            foreach (char c in text)
            {
                // Control characters are skipped too, so the word cannot be split by one (fails closed: security review
                // of 866f8008). A false match only means the server is not asked.
                if (c > 0x7E || c < 0x20) continue;
                char upper = c is >= 'a' and <= 'z' ? (char)(c - 32) : c;
                // 'P' is only the word's first letter, so a mismatch can restart the word at most at this character.
                if (upper == Word[matched]) { if (++matched == Word.Length) return true; }
                else matched = upper == Word[0] ? 1 : 0;
            }
            return false;
        }

        private static int LineAt(string text, int offset)
        {
            int line = 1;
            for (int i = 0; i < offset && i < text.Length; i++)
                if (text[i] == '\n') line++;
            return line;
        }

        private sealed class ParseOnlyFinder : TSqlFragmentVisitor
        {
            public List<int> Lines { get; } = new();

            public override void Visit(PredicateSetStatement node)
            {
                // Options is a set of flags: SET NOCOUNT, PARSEONLY OFF names two.
                if ((node.Options & SetOptions.ParseOnly) != 0) Lines.Add(node.StartLine);
            }
        }
    }
}
