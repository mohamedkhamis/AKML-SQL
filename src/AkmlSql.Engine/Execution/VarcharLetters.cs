using System;
using System.Collections.Generic;
using System.Data;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AkmlSql.Core.Ipc.Messages;
using AkmlSql.Core.Text;
using Microsoft.Data.SqlClient;

namespace AkmlSql.Engine.Execution
{
    /// <summary>
    /// UI test 2026-12-29, RT-25: a varchar, char or text column holds only the letters of its collation. SQL Server writes a question mark, or a letter
    /// that looks alike, for any other and reports a success, so Arabic text in a Latin column was lost with "Applied 1 change.". Such an edit is refused
    /// with its column. Asked only for a text with letters outside ASCII: every collation has those.
    /// </summary>
    internal static class VarcharLetters
    {
        internal static string Refused(string type) =>
            $"Contains characters that this {type} column cannot store. They would be saved as question marks or as other letters. Leave them out, or change the column to nvarchar.";

        /// <exception cref="CrudCellException">A text of this edit would not be stored as it was typed.</exception>
        internal static async Task CheckAsync(SqlConnection conn, SqlTransaction? tx, ApplyChangesRequest req, CrudEditDto edit, CancellationToken ct)
        {
            if (edit.Op == CrudOp.Delete) return;
            var cells = edit.SetCells.Where(cell => cell.Value != null && cell.Value.Any(letter => letter > '\u007F')
                && SqlTypeName.Parse(cell.TypeName).BaseName is "varchar" or "char" or "text").ToArray();
            if (cells.Length == 0) return;

            var columns = await ColumnsAsync(conn, tx, req, ct).ConfigureAwait(false);
            foreach (var cell in cells)
            {
                if (!columns.TryGetValue(cell.BaseColumnName, out var column)) continue;   // not to be found, such as a temporary table: written as before
                await using var cmd = Command(conn, tx, $"SELECT CASE WHEN {Kept("@v", column.Collation)} THEN 1 ELSE 0 END;");
                cmd.Parameters.Add(new SqlParameter("@v", SqlDbType.NVarChar, -1) { Value = cell.Value });
                if (Convert.ToInt32(await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false), CultureInfo.InvariantCulture) == 0)
                    throw new CrudCellException(cell.BaseColumnName, Refused(column.Type));
            }
        }

        /// <summary>The condition that a varchar of this collation holds the text <paramref name="name"/> letter for letter. Compared as bytes: "=" would
        /// not see a difference that the collation does not see.</summary>
        private static string Kept(string name, string collation) =>
            $"CONVERT(varbinary(max), CONVERT(nvarchar(max), CONVERT(varchar(max), {name} COLLATE {collation}))) = CONVERT(varbinary(max), {name})";

        /// <summary>The columns of the table that have a collation, by name.</summary>
        private static async Task<Dictionary<string, (string Collation, string Type)>> ColumnsAsync(
            SqlConnection conn, SqlTransaction? tx, ApplyChangesRequest req, CancellationToken ct)
        {
            var catalog = string.IsNullOrEmpty(req.BaseCatalog) ? string.Empty : CrudWriteGenerator.QuoteName(req.BaseCatalog!) + ".";
            await using var cmd = Command(conn, tx,
                $"SELECT name, collation_name, TYPE_NAME(system_type_id), max_length FROM {catalog}sys.columns WHERE object_id = OBJECT_ID(@t) AND collation_name IS NOT NULL;");
            cmd.Parameters.Add(new SqlParameter("@t", SqlDbType.NVarChar, 4000) { Value = CrudWriteGenerator.BuildQualifiedTable(req.BaseCatalog, req.BaseSchema, req.BaseTable) });
            var columns = new Dictionary<string, (string, string)>(StringComparer.OrdinalIgnoreCase);
            await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
            while (await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                var collation = reader.GetString(1);
                if (!collation.All(c => char.IsAsciiLetterOrDigit(c) || c == '_')) continue;   // it goes into the statement
                string type = reader.IsDBNull(2) ? "varchar" : reader.GetString(2);
                short length = reader.GetInt16(3);
                columns[reader.GetString(0)] = (collation, type == "text" ? type
                    : type + "(" + (length < 0 ? "max" : length.ToString(CultureInfo.InvariantCulture)) + ")");
            }
            return columns;
        }

        private static SqlCommand Command(SqlConnection conn, SqlTransaction? tx, string sql)
        {
            var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = sql;
            return cmd;
        }
    }
}
