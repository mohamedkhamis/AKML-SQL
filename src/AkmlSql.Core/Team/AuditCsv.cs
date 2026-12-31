using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using AkmlSql.Core.Ipc.Messages;

namespace AkmlSql.Core.Team
{
    /// <summary>The audit's portable CSV format, generated from sanitized server results.</summary>
    public static class AuditCsv
    {
        public static string UserLabel(AuditEntryDto entry, IEnumerable<DirectoryUserDto> users) =>
            users.Any(u => u.Id == entry.UserId && u.IsDeleted)
                ? (entry.Username ?? users.First(u => u.Id == entry.UserId).Username) + " (deleted account)"
                : entry.Username ?? "—";

        public static string Build(IEnumerable<AuditEntryDto> entries, IEnumerable<DirectoryUserDto> users, IEnumerable<RoleDto>? roles = null)
        {
            var directory = users.ToArray();
            // UI test 2026-12-29, AD-5: Target and Details keep the ids; the last two columns say whom and what they are.
            var names = new AuditNames(directory, roles);
            var csv = new StringBuilder("Id,AtUtc,Event,User,Source,Outcome,Target,Connection,Server,Database,Statement,Shortened,RowsAffected,DurationMs,Details,TargetName,Changes\r\n");
            // UI review 2026-12-03, TA14: every line ends with CRLF. AppendLine wrote Environment.NewLine, which is LF in the
            // browser, after a header written with CRLF. The number columns are written as numbers: the formula guard is for
            // text, and it turned the -1 of a statement without a row count into the text '-1.
            foreach (var e in entries)
            {
                csv.Append(string.Join(",", new[] { Number(e.Id), Cell(e.AtUtc.ToString("O")), Cell(e.Event),
                    Cell(UserLabel(e, directory)), Cell(e.SourceAddress), Cell(e.Outcome), Cell(e.Target), Cell(e.ConnectionName),
                    Cell(e.Server), Cell(e.Database), Cell(e.StatementText), Cell(e.Shortened ? "true" : "false"),
                    Number(e.RowsAffected), Number(e.DurationMs), Cell(e.Details),
                    Cell(string.Join(", ", new[] { names.Target(e), names.TargetOwner(e) }.Where(n => n != null))),
                    Cell(string.Join("; ", names.Changes(e))) }));
                csv.Append("\r\n");
            }
            return csv.ToString();
        }
        /// <summary>A number column, quoted like every cell but never guarded: it holds digits and a sign, not text.</summary>
        private static string Number(long? value) =>
            "\"" + (value?.ToString(CultureInfo.InvariantCulture) ?? "") + "\"";

        private static string Cell(string? value)
        {
            value = value ?? "";
            // Prevent a spreadsheet from interpreting an untrusted name or SQL fragment as a formula.
            if (value.TrimStart().Length > 0 && "=+-@".IndexOf(value.TrimStart()[0]) >= 0) value = "'" + value;
            return "\"" + value.Replace("\"", "\"\"") + "\"";
        }
    }
}
