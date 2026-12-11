using System;
using System.Collections.Generic;
using System.Data;
using System.Linq;
using System.Text;
using AkmlSql.Core.Ipc.Messages;
using Microsoft.Data.SqlClient;

namespace AkmlSql.Engine.Execution
{
    /// <summary>
    /// Spec 030 — Phase 5. Builds PARAMETERIZED <see cref="SqlCommand"/>s from a single
    /// <see cref="CrudEditDto"/>. Identifiers are wrapped with <see cref="QuoteName"/> (QUOTENAME
    /// semantics — the only <c>]</c>→<c>]]</c> escaper in the codebase); parameter NAMES are synthetic
    /// (<c>@p0</c>/<c>@k0</c>) because a real BaseColumnName can contain spaces/specials illegal in a
    /// <c>@identifier</c>. Every value is bound as a typed <see cref="SqlParameter"/> via
    /// <see cref="SqlScalarEncoder.Decode"/> — never inlined. UPDATE/DELETE with zero key cells are
    /// REFUSED (no safe WHERE → never a full-table write).
    /// </summary>
    public static class CrudWriteGenerator
    {
        /// <summary>Deliberate hard ceiling for a single CRUD command. Single-row writes finish instantly;
        /// this only bounds a runaway trigger (the ADO default would otherwise apply implicitly).</summary>
        private const int ApplyCommandTimeoutSeconds = 600;

        /// <summary>QUOTENAME-equivalent: wrap an identifier in brackets, doubling any embedded <c>]</c>.</summary>
        public static string QuoteName(string id)
        {
            return "[" + (id ?? string.Empty).Replace("]", "]]") + "]";
        }

        /// <summary>
        /// Build the three-part (or two-part) quoted table reference: [catalog].[schema].[table].
        /// A catalog is included only when non-empty so the command stays valid on the current DB.
        /// When a catalog is present but schema is empty the default-schema double-dot form
        /// <c>[catalog]..[table]</c> is emitted — a single dot would produce an invalid two-part
        /// name that SQL Server cannot resolve.
        /// </summary>
        public static string BuildQualifiedTable(string? catalog, string schema, string table)
        {
            var sb = new StringBuilder();
            if (!string.IsNullOrEmpty(catalog))
            {
                sb.Append(QuoteName(catalog!)).Append('.');
                // When catalog is present but schema is absent the T-SQL three-part name requires
                // an empty schema slot (double-dot notation): [catalog]..[table].
                if (string.IsNullOrEmpty(schema))
                {
                    sb.Append('.');
                }
            }
            // Schema may be empty (default schema) — emit it only when present.
            if (!string.IsNullOrEmpty(schema))
            {
                sb.Append(QuoteName(schema)).Append('.');
            }
            sb.Append(QuoteName(table));
            return sb.ToString();
        }

        /// <summary>
        /// Build a parameterized <see cref="SqlCommand"/> for one edit, attached to
        /// <paramref name="connection"/> and (optionally) <paramref name="transaction"/>. The caller
        /// owns disposal of the returned command.
        /// </summary>
        /// <param name="returnInserted">An INSERT returns the stored row's <see cref="ApplyChangesRequest.ReturnColumns"/> through
        /// <c>OUTPUT INSERTED</c> (re-review REV-06); only for a table without enabled triggers.</param>
        /// <param name="readBack">Review round 3: with a read-back key, an INSERT instead writes its key into a table variable and
        /// selects the stored row by it after the triggers ran (<see cref="InsertReadBack.BuildKeyedInsert"/>); its identity comes
        /// back in the <see cref="InsertReadBack.IdentityParameter"/> output parameter.</param>
        /// <exception cref="InvalidOperationException">
        /// Thrown for a keyless UPDATE/DELETE, or an empty table name — the
        /// handler converts this into a per-edit error rather than emitting unsafe SQL.
        /// </exception>
        public static SqlCommand BuildCommand(
            ApplyChangesRequest req,
            CrudEditDto edit,
            SqlConnection connection,
            SqlTransaction? transaction,
            bool returnInserted = false,
            InsertReadBack? readBack = null)
        {
            if (string.IsNullOrWhiteSpace(req.BaseTable))
                throw new InvalidOperationException("Cannot build a CRUD command without a base table name.");

            var table = BuildQualifiedTable(req.BaseCatalog, req.BaseSchema, req.BaseTable);
            var cmd = connection.CreateCommand();
            cmd.CommandTimeout = ApplyCommandTimeoutSeconds;
            if (transaction != null) cmd.Transaction = transaction;

            switch (edit.Op)
            {
                case CrudOp.Update:
                    BuildUpdate(cmd, table, edit);
                    break;
                case CrudOp.Insert:
                    if (readBack is { Key.Count: > 0 } && req.ReturnColumns is { Length: > 0 })
                        BuildKeyedInsert(cmd, table, edit, readBack, req.ReturnColumns);
                    else
                        BuildInsert(cmd, table, edit, returnInserted ? req.ReturnColumns : null);
                    break;
                case CrudOp.Delete:
                    BuildDelete(cmd, table, edit);
                    break;
                default:
                    cmd.Dispose();
                    throw new InvalidOperationException($"Unknown CRUD op {edit.Op}.");
            }

            return cmd;
        }

        private static void BuildUpdate(SqlCommand cmd, string table, CrudEditDto edit)
        {
            if (edit.KeyCells.Length == 0)
                throw new InvalidOperationException("Refusing to UPDATE without a key column (would update the whole table).");
            if (edit.SetCells.Length == 0)
                throw new InvalidOperationException("UPDATE has no columns to set.");

            var sb = new StringBuilder();
            sb.Append("UPDATE ").Append(table).Append(" SET ");

            for (int i = 0; i < edit.SetCells.Length; i++)
            {
                if (i > 0) sb.Append(", ");
                var pName = "@p" + i;
                sb.Append(QuoteName(edit.SetCells[i].BaseColumnName)).Append(" = ").Append(pName);
                cmd.Parameters.Add(MakeParameter(pName, edit.SetCells[i]));
            }

            AppendWhereKeys(sb, cmd, edit.KeyCells);
            AppendWhereOriginals(sb, cmd, edit.OriginalCells);
            // SELECT @@ROWCOUNT so the handler reads the affected count via ExecuteScalar. Unlike
            // ExecuteNonQuery's return value, @@ROWCOUNT is NOT suppressed by SET NOCOUNT ON — which a
            // prior batch can leave active on the persistent session, making ExecuteNonQuery return -1.
            sb.Append("; SELECT @@ROWCOUNT;");
            cmd.CommandText = sb.ToString();
        }

        private static void BuildInsert(SqlCommand cmd, string table, CrudEditDto edit, string[]? returnColumns)
        {
            // Re-review REV-06: OUTPUT INSERTED.<columns> returns the row as the server stored it — identity, defaults,
            // computed values — so the grid shows it without running the query again. (The caller asks only when the table has
            // no enabled trigger: SQL Server refuses OUTPUT without INTO on such a table.)
            var output = returnColumns is { Length: > 0 }
                ? " OUTPUT " + string.Join(", ", returnColumns.Select(c => "INSERTED." + QuoteName(c)))
                : string.Empty;

            // Review WEB-20: the grid sends only the cells the user set, so a row left entirely to the table's defaults (and
            // identity) has none — every column takes its default.
            if (edit.SetCells.Length == 0)
            {
                cmd.CommandText = "INSERT INTO " + table + output + " DEFAULT VALUES; SELECT SCOPE_IDENTITY();";
                return;
            }

            var cols = new StringBuilder();
            var vals = new StringBuilder();
            for (int i = 0; i < edit.SetCells.Length; i++)
            {
                if (i > 0) { cols.Append(", "); vals.Append(", "); }
                var pName = "@p" + i;
                cols.Append(QuoteName(edit.SetCells[i].BaseColumnName));
                vals.Append(pName);
                cmd.Parameters.Add(MakeParameter(pName, edit.SetCells[i]));
            }

            // SELECT SCOPE_IDENTITY() lets the handler echo the new identity back to the grid.
            cmd.CommandText = "INSERT INTO " + table + " (" + cols + ")" + output + " VALUES (" + vals + "); SELECT SCOPE_IDENTITY();";
        }

        private static void BuildKeyedInsert(SqlCommand cmd, string table, CrudEditDto edit, InsertReadBack readBack, string[] returnColumns)
        {
            string rest;
            string insert;
            if (edit.SetCells.Length == 0)
            {
                insert = "INSERT INTO " + table;
                rest = " DEFAULT VALUES";
            }
            else
            {
                var cols = new StringBuilder();
                var vals = new StringBuilder();
                for (int i = 0; i < edit.SetCells.Length; i++)
                {
                    if (i > 0) { cols.Append(", "); vals.Append(", "); }
                    var pName = "@p" + i;
                    cols.Append(QuoteName(edit.SetCells[i].BaseColumnName));
                    vals.Append(pName);
                    cmd.Parameters.Add(MakeParameter(pName, edit.SetCells[i]));
                }
                insert = "INSERT INTO " + table + " (" + cols + ")";
                rest = " VALUES (" + vals + ")";
            }
            cmd.CommandText = readBack.BuildKeyedInsert(table, insert, rest, returnColumns);
            cmd.Parameters.Add(new SqlParameter(InsertReadBack.IdentityParameter, SqlDbType.Decimal)
            {
                Precision = 38, Scale = 0, Direction = ParameterDirection.Output,
            });
        }

        private static void BuildDelete(SqlCommand cmd, string table, CrudEditDto edit)
        {
            if (edit.KeyCells.Length == 0)
                throw new InvalidOperationException("Refusing to DELETE without a key column (would delete the whole table).");

            var sb = new StringBuilder();
            sb.Append("DELETE FROM ").Append(table);
            AppendWhereKeys(sb, cmd, edit.KeyCells);
            sb.Append("; SELECT @@ROWCOUNT;");   // see BuildUpdate — read count via ExecuteScalar, NOCOUNT-safe.
            cmd.CommandText = sb.ToString();
        }

        private static void AppendWhereKeys(StringBuilder sb, SqlCommand cmd, IReadOnlyList<CrudCellDto> keys)
        {
            sb.Append(" WHERE ");
            for (int i = 0; i < keys.Count; i++)
            {
                if (i > 0) sb.Append(" AND ");
                var kName = "@k" + i;
                // A NULL key cell must use IS NULL, not = @kN (which never matches NULL).
                if (keys[i].Value is null)
                {
                    sb.Append(QuoteName(keys[i].BaseColumnName)).Append(" IS NULL");
                }
                else
                {
                    sb.Append(QuoteName(keys[i].BaseColumnName)).Append(" = ").Append(kName);
                    cmd.Parameters.Add(MakeParameter(kName, keys[i]));
                }
            }
        }

        /// <summary>
        /// Live QA cycle 2 (H3): the row must still hold the values the grid fetched for the columns being set, so a change
        /// another user applied in between is not silently overwritten (0 rows → <see cref="CrudTexts.RowChanged"/>). Types SQL
        /// Server cannot compare with <c>=</c> (text, ntext, image, xml, CLR types, sql_variant) are not compared.
        /// <para>Code review of PR #262: a cell the result set carried only as its size (<c>[text N chars]</c>,
        /// <c>[binary N bytes]</c>) was compared as if that were the value, so the edit never matched. The grid never had the
        /// value: only its size is compared, where <c>DATALENGTH</c> gives it exactly (binary, and Unicode text at two bytes a
        /// character); otherwise the cell is not compared.</para>
        /// </summary>
        private static void AppendWhereOriginals(StringBuilder sb, SqlCommand cmd, IReadOnlyList<CrudCellDto>? originals)
        {
            if (originals == null) return;
            for (int i = 0; i < originals.Count; i++)
            {
                var cell = originals[i];
                if (AkmlSql.Core.Text.EngineCutIndicator.TryParse(cell.Value, out var cut, out var size))
                {
                    if (CutLength(cut, size, cell.ProviderType) is { } bytes)
                        sb.Append(" AND DATALENGTH(").Append(QuoteName(cell.BaseColumnName)).Append(") = ")
                          .Append(bytes.ToString(System.Globalization.CultureInfo.InvariantCulture));
                    continue;
                }
                if (!IsComparable(cell.ProviderType)) continue;
                var column = QuoteName(cell.BaseColumnName);
                if (cell.Value is null)
                {
                    sb.Append(" AND ").Append(column).Append(" IS NULL");
                    continue;
                }
                var oName = "@o" + i;
                sb.Append(" AND ").Append(column).Append(" = ").Append(oName);
                cmd.Parameters.Add(MakeParameter(oName, cell));
            }
        }

        /// <summary>The stored size in bytes of a value the result set carried only as its size, when the type makes it exact.</summary>
        internal static long? CutLength(AkmlSql.Core.Text.EngineCutKind cut, long size, int providerType)
        {
            if (!Enum.IsDefined(typeof(SqlDbType), providerType)) return null;
            var type = (SqlDbType)providerType;
            if (cut == AkmlSql.Core.Text.EngineCutKind.Binary && type is SqlDbType.VarBinary or SqlDbType.Binary or SqlDbType.Image)
                return size;
            if (cut == AkmlSql.Core.Text.EngineCutKind.Text && type is SqlDbType.NVarChar or SqlDbType.NChar or SqlDbType.NText)
                return size * 2;
            return null;
        }

        /// <summary>
        /// Code review of PR #262: the row an UPDATE wrote, read back by its key (the new value of a key column it set) in the same
        /// transaction, so the grid holds what a trigger made of it and the next edit's check compares with that. Null when the
        /// grid asked for no columns.
        /// </summary>
        public static SqlCommand? BuildUpdateReadBack(ApplyChangesRequest req, CrudEditDto edit, SqlConnection connection, SqlTransaction? transaction)
        {
            if (edit.Op != CrudOp.Update || req.ReturnColumns is not { Length: > 0 } columns || edit.KeyCells.Length == 0) return null;
            var table = BuildQualifiedTable(req.BaseCatalog, req.BaseSchema, req.BaseTable);
            var cmd = connection.CreateCommand();
            cmd.CommandTimeout = ApplyCommandTimeoutSeconds;
            if (transaction != null) cmd.Transaction = transaction;
            var keys = edit.KeyCells.Select(key =>
                edit.SetCells.FirstOrDefault(set => string.Equals(set.BaseColumnName, key.BaseColumnName, StringComparison.OrdinalIgnoreCase)) ?? key)
                .ToArray();
            var sb = new StringBuilder("SELECT ").Append(string.Join(", ", columns.Select(QuoteName))).Append(" FROM ").Append(table);
            AppendWhereKeys(sb, cmd, keys);
            sb.Append(';');
            cmd.CommandText = sb.ToString();
            return cmd;
        }

        /// <summary>Whether a column of this type can be compared with <c>=</c> in a WHERE.</summary>
        internal static bool IsComparable(int providerType) =>
            Enum.IsDefined(typeof(SqlDbType), providerType)
            && (SqlDbType)providerType is not (SqlDbType.Text or SqlDbType.NText or SqlDbType.Image or SqlDbType.Xml
                or SqlDbType.Udt or SqlDbType.Structured or SqlDbType.Variant);

        private static SqlParameter MakeParameter(string name, CrudCellDto cell)
        {
            // ProviderType is fully client-supplied (the bridge peer is a WASM browser). Reject a
            // bogus/tampered enum value with a clear per-edit error rather than casting to an undefined
            // SqlDbType (which yields an unpredictable parameter and a confusing driver exception).
            if (!Enum.IsDefined(typeof(SqlDbType), cell.ProviderType))
                throw new InvalidOperationException(
                    $"Column '{cell.BaseColumnName}' carried an invalid SQL type code ({cell.ProviderType}).");

            var sqlDbType = (SqlDbType)cell.ProviderType;
            object value;
            try
            {
                value = SqlScalarEncoder.Decode(cell.Value, sqlDbType);
            }
            catch (Exception ex) when (ex is FormatException || ex is OverflowException)
            {
                // UI scan 2026-11-03 (W3): the text is not a value of the column's type. Name the column, so the apply result can
                // point the grid at the cell (CrudEditResult.Column); the message stays the converter's own.
                throw new CrudCellException(cell.BaseColumnName, ex.Message, ex);
            }
            var p = new SqlParameter(name, sqlDbType) { Value = value };

            // Do NOT pin Size for length-bearing types: Microsoft.Data.SqlClient SILENTLY TRUNCATES the
            // value to a client-echoed column width. Leaving Size unset sizes the parameter to the actual
            // value, so SQL Server raises a real truncation error if it overflows the column instead.
            bool lengthBearing = sqlDbType is SqlDbType.NVarChar or SqlDbType.VarChar or SqlDbType.VarBinary
                                          or SqlDbType.Char or SqlDbType.NChar or SqlDbType.Binary
                                          or SqlDbType.Text or SqlDbType.NText or SqlDbType.Image or SqlDbType.Xml;
            if (!lengthBearing && cell.Size is int sz && sz > 0) p.Size = sz;
            // Spec 041 (N2): 255 is SqlClient's "not applicable" sentinel; an older web bundle may still send
            // it, and as a parameter Scale it fails a date edit and overflows a money one. Never apply it.
            if (cell.Precision is int pr && pr > 0 && pr < 255) p.Precision = (byte)pr;
            if (cell.Scale is int sc && sc >= 0 && sc < 255) p.Scale = (byte)sc;
            return p;
        }
    }
}
