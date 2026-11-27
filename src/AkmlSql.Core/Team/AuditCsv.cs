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

        public static string Build(IEnumerable<AuditEntryDto> entries, IEnumerable<DirectoryUserDto> users)
        {
            var directory = users.ToArray();
            var csv = new StringBuilder("Id,AtUtc,Event,User,Source,Outcome,Target,Connection,Server,Database,Statement,Shortened,RowsAffected,DurationMs,Details\r\n");
            foreach (var e in entries)
                csv.AppendLine(string.Join(",", new[] { e.Id.ToString(CultureInfo.InvariantCulture), e.AtUtc.ToString("O"), e.Event,
                    UserLabel(e, directory), e.SourceAddress, e.Outcome, e.Target, e.ConnectionName, e.Server, e.Database,
                    e.StatementText, e.Shortened ? "true" : "false", e.RowsAffected?.ToString(CultureInfo.InvariantCulture),
                    e.DurationMs?.ToString(CultureInfo.InvariantCulture), e.Details }.Select(Cell)));
            return csv.ToString();
        }
        private static string Cell(string? value)
        {
            value = value ?? "";
            // Prevent a spreadsheet from interpreting an untrusted name or SQL fragment as a formula.
            if (value.TrimStart().Length > 0 && "=+-@".IndexOf(value.TrimStart()[0]) >= 0) value = "'" + value;
            return "\"" + value.Replace("\"", "\"\"") + "\"";
        }
    }
}
