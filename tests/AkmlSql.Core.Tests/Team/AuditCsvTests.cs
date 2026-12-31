using System;
using System.Linq;
using AkmlSql.Core.Ipc.Messages;
using AkmlSql.Core.Team;
using Xunit;

namespace AkmlSql.Core.Tests.Team
{
    /// <summary>
    /// Spec 048 (contracts/web-ui.md §10, US7) and UI review 2026-12-03, TA14: the audit export is one CSV with one line ending,
    /// its number columns stay numbers, and text that a spreadsheet would read as a formula keeps its apostrophe.
    /// </summary>
    public class AuditCsvTests
    {
        private static AuditEntryDto Entry(long id, string? statement = null, long? rows = null, long? ms = null) => new AuditEntryDto
        {
            Id = id, AtUtc = new DateTimeOffset(2026, 12, 3, 9, 49, 20, TimeSpan.Zero), Event = "statement.run", Username = "dana",
            Outcome = "succeeded", StatementText = statement, RowsAffected = rows, DurationMs = ms,
        };

        [Fact]
        public void Every_line_ends_with_CRLF()
        {
            var csv = AuditCsv.Build(new[] { Entry(1), Entry(2), Entry(3) }, Array.Empty<DirectoryUserDto>());

            Assert.EndsWith("\r\n", csv);
            var lines = csv.Split(new[] { "\r\n" }, StringSplitOptions.None);
            Assert.Equal(5, lines.Length); // header, three entries, and the empty text after the last line end
            Assert.DoesNotContain(lines, l => l.Contains('\n') || l.Contains('\r'));
        }

        [Fact]
        public void A_statement_without_a_row_count_stays_a_number()
        {
            var csv = AuditCsv.Build(new[] { Entry(1, "SELECT 1;", rows: -1, ms: 17) }, Array.Empty<DirectoryUserDto>());

            var row = csv.Split(new[] { "\r\n" }, StringSplitOptions.None)[1];
            Assert.Contains(",\"-1\",\"17\",", row);
            Assert.DoesNotContain("'-1", row);
        }

        [Theory]
        [InlineData("=HYPERLINK(\"x\")")]
        [InlineData("+1")]
        [InlineData("-1")]
        [InlineData("@SUM(A1)")]
        public void Text_that_starts_like_a_formula_keeps_the_apostrophe(string statement)
        {
            var csv = AuditCsv.Build(new[] { Entry(1, statement) }, Array.Empty<DirectoryUserDto>());

            var row = csv.Split(new[] { "\r\n" }, StringSplitOptions.None)[1];
            Assert.Contains("\"'" + statement.Replace("\"", "\"\"") + "\"", row);
        }
    }
}
