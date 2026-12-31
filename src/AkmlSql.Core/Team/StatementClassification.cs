using System;
using System.Collections.Generic;

namespace AkmlSql.Core.Team
{
    /// <summary>
    /// Spec 048 (contracts/statement-classes.md §2–§3): one statement of a script and what it needs to run. The T-SQL classifier
    /// (engine) and the PostgreSQL classifier (<c>AkmlSql.PostgreSql</c>) both answer with these.
    /// </summary>
    public sealed class ClassifiedStatement
    {
        public ClassifiedStatement(int batchIndex, int line, int batchLine, string verb, IReadOnlyList<string> classes,
            IReadOnlyList<string>? databases = null, string? reason = null, string? hint = null)
        {
            BatchIndex = batchIndex;
            Line = line;
            BatchLine = batchLine;
            Verb = verb ?? string.Empty;
            Classes = classes ?? Array.Empty<string>();
            Databases = databases ?? Array.Empty<string>();
            Reason = reason;
            Hint = hint;
        }

        /// <summary>The GO batch (0-based) the statement is in; 0 for PostgreSQL.</summary>
        public int BatchIndex { get; }

        /// <summary>The line in the script the statement starts on (1-based).</summary>
        public int Line { get; }

        /// <summary>The line within its batch (1-based): what a Messages line carries for T-SQL.</summary>
        public int BatchLine { get; }

        /// <summary>The first one or two keywords, in capitals (<c>UPDATE</c>, <c>CREATE TABLE</c>, <c>EXEC</c>); <c>EXEC</c> and the
        /// name as typed for a procedure called without EXEC.</summary>
        public string Verb { get; }

        /// <summary>Every class it needs, in <see cref="StatementClasses.All"/> order.</summary>
        public IReadOnlyList<string> Classes { get; }

        /// <summary>The databases it names (<c>USE db</c>, three-part names); checked against a shared connection's list.</summary>
        public IReadOnlyList<string> Databases { get; }

        /// <summary>Live QA cycle 2 (M3): what in the statement needs administration or a schema change when its verb alone does
        /// not say so ("dynamic SQL", "OPENROWSET", "a linked server", "sp_addrolemember"), so a refusal names it; else null.</summary>
        public string? Reason { get; }

        /// <summary>UI test 2026-12-29, GR-8: a sentence for the refusal of a data change that may only be a misspelt write to scratch
        /// space (<see cref="StatementRefusalTexts.ReadAsATable"/>); else null.</summary>
        public string? Hint { get; }
    }

    /// <summary>Live QA cycle 2 (M2): where and why a script could not be read.</summary>
    public sealed class StatementSyntaxError
    {
        public StatementSyntaxError(int line, int column, string message)
        {
            Line = line;
            Column = column;
            Message = message ?? string.Empty;
        }

        /// <summary>The line in the script (1-based).</summary>
        public int Line { get; }

        /// <summary>The column (1-based); 0 when not known.</summary>
        public int Column { get; }

        /// <summary>The parser's words, as SQL Server would say them where it can ("Incorrect syntax near 'FRM'.").</summary>
        public string Message { get; }
    }

    /// <summary>A whole script: its statements, or <see cref="Parseable"/> false when a part of it could not be read.</summary>
    public sealed class StatementClassification
    {
        public StatementClassification(bool parseable, IReadOnlyList<ClassifiedStatement> statements,
            IReadOnlyList<StatementSyntaxError>? syntaxErrors = null)
        {
            Parseable = parseable;
            Statements = statements ?? Array.Empty<ClassifiedStatement>();
            SyntaxErrors = syntaxErrors ?? Array.Empty<StatementSyntaxError>();
        }

        /// <summary>When <see cref="Parseable"/> is false: what the parser could not read, first first; may be empty.</summary>
        public IReadOnlyList<StatementSyntaxError> SyntaxErrors { get; }

        /// <summary>A script that could not be read, with the parser's errors.</summary>
        public static StatementClassification UnparseableWith(IReadOnlyList<StatementSyntaxError> errors) =>
            new StatementClassification(false, Array.Empty<ClassifiedStatement>(), errors);

        /// <summary>False: the script (a batch of it) does not parse, so it cannot be checked (statement-classes.md §4).</summary>
        public bool Parseable { get; }

        public IReadOnlyList<ClassifiedStatement> Statements { get; }

        public static StatementClassification Unparseable { get; } = new StatementClassification(false, Array.Empty<ClassifiedStatement>());

        /// <summary>Puts classes in the canonical order, without duplicates.</summary>
        public static IReadOnlyList<string> Order(IEnumerable<string> classes)
        {
            var set = new HashSet<string>(classes ?? Array.Empty<string>(), StringComparer.Ordinal);
            var ordered = new List<string>();
            foreach (var c in StatementClasses.All)
                if (set.Contains(c)) ordered.Add(c);
            return ordered;
        }
    }
}
