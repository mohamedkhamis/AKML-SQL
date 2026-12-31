using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace AkmlSql.Web.Services;

/// <summary>The five actions of the AI panel.</summary>
internal enum AiAction { Explain, Fix, Optimize, TextToSql, IndexAnalysis }

/// <summary>
/// UI test 2026-12-29 (AI-9): the prompts of the actions ask for plain text, "FIXED SQL:" and "EXPLANATION:" or the query alone, and
/// models answer in markdown as well. This turns the first into the second: a section name becomes a heading and the SQL under it a
/// fenced block, so the panel shows both the way Chat does and offers Insert for the SQL alone. Markdown passes through unchanged.
/// SQL is looked for only where the prompt puts it: an explanation is text, whatever word it starts with.
/// </summary>
internal static class AiActionAnswer
{
    /// <summary>The section names each prompt asks for (<c>AkmlSql.AI/Prompts</c>).</summary>
    private static readonly Dictionary<AiAction, string[]> Sections = new()
    {
        [AiAction.Explain] = new[] { "PURPOSE", "STEP BY STEP", "KEY DETAILS", "SUGGESTIONS" },
        [AiAction.Fix] = new[] { "FIXED SQL", "EXPLANATION" },
        [AiAction.Optimize] = new[] { "OPTIMIZED SQL", "EXPLANATION", "ANNOTATIONS", "INDEX SUGGESTIONS" },
        [AiAction.TextToSql] = Array.Empty<string>(),
        [AiAction.IndexAnalysis] = new[] { "SUMMARY", "INDEX SUGGESTIONS" },
    };

    private static bool HoldsSql(string section) => section is "FIXED SQL" or "OPTIMIZED SQL" or "INDEX SUGGESTIONS";

    public static string ToMarkdown(AiAction action, string answer)
    {
        var text = new StringBuilder();
        var body = new List<string>();
        var fenced = false;
        var holdsSql = action != AiAction.Explain;   // what stands before the first section is the query of a model that left the name out
        var comment = new AiAnswerSql.Mask();

        void Flush()
        {
            AppendBody(text, body, holdsSql);
            body.Clear();
            comment = new AiAnswerSql.Mask();
        }

        var lines = answer.Replace("\r\n", "\n").Split('\n');
        for (var i = 0; i < lines.Length; i++)
        {
            var line = lines[i];
            if (IsFence(line)) fenced = !fenced;
            if (!fenced && !comment.InComment && SectionOf(Sections[action], line, out var rest) is { } name)
            {
                Flush();
                text.Append("# ").Append(Title(name)).Append("\n\n");
                holdsSql = HoldsSql(name);
                line = rest;
                if (line.Length == 0) continue;
            }
            body.Add(line);
            // "EXPLANATION:" inside a comment of the query is no section, unless the comment never ends.
            if (holdsSql && !fenced && (comment.InComment || line.Contains("/*", StringComparison.Ordinal)))
            {
                comment.Next(line);
                if (comment.InComment && !lines.Skip(i + 1).Any(l => l.Contains("*/", StringComparison.Ordinal))) comment = new AiAnswerSql.Mask();
            }
        }
        Flush();
        return text.ToString();
    }

    private static void AppendBody(StringBuilder text, List<string> lines, bool holdsSql)
    {
        while (lines.Count > 0 && string.IsNullOrWhiteSpace(lines[0])) lines.RemoveAt(0);
        if (!holdsSql || lines.Any(IsFence))
        {
            text.AppendJoin('\n', lines).Append("\n\n");
            return;
        }
        foreach (var (part, piece) in AiAnswerSql.Split(lines))
        {
            if (part == AiAnswerPart.Prose) text.Append(piece).Append("\n\n");
            else text.Append(part == AiAnswerPart.Sql ? "```sql\n" : "```text\n").Append(piece.TrimEnd()).Append("\n```\n\n");
        }
    }

    /// <summary>"FIXED SQL: …", also dressed up as "**FIXED SQL:**" or "## Fixed SQL"; <paramref name="rest"/> is what follows on the line.</summary>
    private static string? SectionOf(string[] names, string line, out string rest)
    {
        rest = string.Empty;
        var start = line.TrimStart(' ', '#', '*', '_');
        foreach (var name in names)
        {
            if (!start.StartsWith(name, StringComparison.OrdinalIgnoreCase)) continue;
            var after = start.Substring(name.Length).TrimStart('*', '_', ' ');
            if (after.StartsWith(':'))
            {
                rest = after.Substring(1).TrimStart('*', '_', ' ').TrimEnd();
                return name;
            }
            if (after.Trim().Length == 0 && line.TrimStart()[0] is '#' or '*') return name;
        }
        return null;
    }

    private static string Title(string name) => name[0] + name.Substring(1).ToLowerInvariant().Replace("sql", "SQL");

    private static bool IsFence(string line) => line.TrimStart().StartsWith("```", StringComparison.Ordinal);
}
