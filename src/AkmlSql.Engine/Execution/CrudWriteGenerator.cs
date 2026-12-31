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
        /// <param name="variants">An UPDATE writes these cells with the type they hold (<see cref="VariantTypes"/>).</param>
        /// <exception cref="InvalidOperationException">
        /// Thrown for a keyless UPDATE/DELETE, or an empty table name — the
        /// handler converts this into a per-edit error rather than emitting unsafe SQL.
        /// </exception>
        internal static SqlCommand BuildCommand(
            ApplyChangesRequest req,
            CrudEditDto edit,
            SqlConnection connection,
            SqlTransaction? transaction,
            bool returnInserted = false,
            InsertReadBack? readBack = null,
            IReadOnlyDictionary<string, VariantTypes.Value>? variants = null)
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
                    BuildUpdate(cmd, table, edit, variants);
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

        private static void BuildUpdate(SqlCommand cmd, string table, CrudEditDto edit, IReadOnlyDictionary<string, VariantTypes.Value>? variants)
        {
            if (edit.KeyCells.Length == 0)
                throw new InvalidOperationException("Refusing to UPDATE without a key column (would update the whole table).");
            if (edit.SetCells.Length == 0)
                throw new InvalidOperationException("UPDATE has no columns to set.");
            RefuseTextAroundASize(edit);

            var sb = new StringBuilder();
            sb.Append("UPDATE ").Append(table).Append(" SET ");

            for (int i = 0; i < edit.SetCells.Length; i++)
            {
                if (i > 0) sb.Append(", ");
                var pName = "@p" + i;
                sb.Append(QuoteName(edit.SetCells[i].BaseColumnName)).Append(" = ");
                if (variants != null && variants.TryGetValue(edit.SetCells[i].BaseColumnName, out var variant))
                {
                    sb.Append(variant.SqlFor(pName));
                    cmd.Parameters.Add(variant.Parameter(pName));
                }
                else sb.Append(Written(cmd, pName, edit.SetCells[i]));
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
                cols.Append(QuoteName(edit.SetCells[i].BaseColumnName));
                vals.Append(Written(cmd, "@p" + i, edit.SetCells[i]));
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
                    cols.Append(QuoteName(edit.SetCells[i].BaseColumnName));
                    vals.Append(Written(cmd, "@p" + i, edit.SetCells[i]));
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

        /// <summary>
        /// Adds the parameter of a cell to write and returns its SQL. UI test 2026-12-29, PO-1: SQL Server stores any bytes in a
        /// hierarchyid column and fails only when somebody reads the value, so they pass through its text form, which refuses bytes that
        /// are none. A CLR type of the database may do the same and is not known here: only NULL is written to it.
        /// </summary>
        private static string Written(SqlCommand cmd, string name, CrudCellDto cell)
        {
            var declared = DeclaredType(cell);
            if ((SqlDbType)cell.ProviderType == SqlDbType.Udt && cell.Value != null && !IsSystemClrType(declared))
                throw new CrudCellException(cell.BaseColumnName, CrudTexts.TypeOfTheDatabase(declared.Length == 0 ? "a CLR type" : declared));
            cmd.Parameters.Add(MakeParameter(name, cell));
            return declared == "hierarchyid" ? "CONVERT(hierarchyid, CONVERT(hierarchyid, " + name + ").ToString())" : name;
        }

        private static bool IsSystemClrType(string declared) => declared is "hierarchyid" or "geography" or "geometry";

        /// <summary>
        /// PO-1: the words for a write that failed because SQL Server could not read the bytes of a hierarchyid, geography or geometry (error 6522, whose
        /// message is a .NET stack); names the cell when only one can be meant. Null for any other failure.
        /// </summary>
        public static Exception? InvalidClrValue(CrudEditDto edit, Exception failure)
        {
            if (failure is not SqlException { Number: 6522 } sql) return null;
            var lines = sql.Message.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
            var typed = edit.SetCells.Where(cell => cell.Value != null && IsSystemClrType(DeclaredType(cell))
                && lines[0].Contains('"' + DeclaredType(cell) + '"', StringComparison.Ordinal)).ToArray();
            if (typed.Length == 0) return null;
            // "System.FormatException: 24204: The spatial reference identifier (SRID) is not valid. …"
            var reason = lines.Length < 2 ? string.Empty
                : System.Text.RegularExpressions.Regex.Replace(lines[1], @"^[\w.]+Exception: (\d+: )?", string.Empty);
            var text = CrudTexts.InvalidClrValue(DeclaredType(typed[0]), reason);
            return typed.Length == 1 ? new CrudCellException(typed[0].BaseColumnName, text, sql) : new InvalidOperationException(text, sql);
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
                    cmd.Parameters.Add(MakeParameter(kName, keys[i], compared: true));
                }
            }
        }

        /// <summary>
        /// Live QA cycle 2 (H3): the row must still hold the values the grid fetched for the columns being set, so a change
        /// another user applied in between is not silently overwritten (0 rows → <see cref="CrudTexts.RowChanged"/>).
        /// <see cref="ComparedAs"/> says how a column is compared; one SQL Server cannot compare is left out, unless it was NULL
        /// (<see cref="BuildOriginalsRead"/> compares it).
        /// <para>Code review of PR #262: a cell the result set carried only as its size (<c>[text N chars]</c>,
        /// <c>[binary N bytes]</c>) was compared as if that were the value, so the edit never matched. The grid never had the
        /// value: only its size is compared (<see cref="AsStoredLength"/>).</para>
        /// </summary>
        private static void AppendWhereOriginals(StringBuilder sb, SqlCommand cmd, IReadOnlyList<CrudCellDto>? originals)
        {
            if (originals == null) return;
            for (int i = 0; i < originals.Count; i++)
            {
                var cell = originals[i];
                if (cell.Value is null)
                {
                    sb.Append(" AND ").Append(QuoteName(cell.BaseColumnName)).Append(" IS NULL");
                    continue;
                }
                if (IsOnlyTheSize(cell, out var cut, out var size))
                {
                    if (AsStoredLength(cell, cut, size) is { } length) sb.Append(" AND ").Append(length);
                    continue;
                }
                if (ComparedAs(cell) is not { } compared) continue;
                var oName = "@o" + i;
                sb.Append(" AND ").Append(compared).Append(" = ").Append(ByItsBytes(cell) ? SameBytes(oName) : oName);
                cmd.Parameters.Add(MakeParameter(oName, cell, compared: true));
            }
        }

        /// <summary>
        /// UI test 2026-12-29, GR-5: the fetched cells the UPDATE's WHERE cannot compare (xml, json, vector, sql_variant and CLR types,
        /// a long xml value sent as its size), read again from the row and locked until the transaction ends. The caller encodes them
        /// as the result set did and compares the texts, so another user's change is noticed there too and no difference in how
        /// SQL Server writes such a value can pass for one. Null when there is none.
        /// </summary>
        public static SqlCommand? BuildOriginalsRead(ApplyChangesRequest req, CrudEditDto edit, SqlConnection connection, SqlTransaction? transaction,
            out IReadOnlyList<CrudCellDto> cells)
        {
            cells = edit.Op != CrudOp.Update || edit.OriginalCells == null || edit.KeyCells.Length == 0
                ? Array.Empty<CrudCellDto>()
                : edit.OriginalCells.Where(cell => cell.Value is not null
                    && (IsOnlyTheSize(cell, out var cut, out var size) ? AsStoredLength(cell, cut, size) : ComparedAs(cell)) is null).ToArray();
            return cells.Count == 0 ? null : BuildRowRead(req, edit, connection, transaction, cells.Select(cell => QuoteName(cell.BaseColumnName)));
        }

        /// <summary>Reads expressions from the row an edit is about to write, locked until the transaction ends.</summary>
        internal static SqlCommand BuildRowRead(ApplyChangesRequest req, CrudEditDto edit, SqlConnection connection, SqlTransaction? transaction,
            IEnumerable<string> expressions)
        {
            var cmd = connection.CreateCommand();
            cmd.CommandTimeout = ApplyCommandTimeoutSeconds;
            if (transaction != null) cmd.Transaction = transaction;
            var sb = new StringBuilder("SELECT ").Append(string.Join(", ", expressions)).Append(" FROM ").Append(BuildQualifiedTable(req.BaseCatalog, req.BaseSchema, req.BaseTable)).Append(" WITH (UPDLOCK)");
            AppendWhereKeys(sb, cmd, edit.KeyCells);
            sb.Append(';');
            cmd.CommandText = sb.ToString();
            return cmd;
        }

        /// <summary>The cell holds the size the result set sent in place of a value too long for it. A shorter "size", or one in a
        /// column too short for such a value, is a text somebody stored.</summary>
        private static bool IsOnlyTheSize(CrudCellDto cell, out AkmlSql.Core.Text.EngineCutKind cut, out long size) =>
            AkmlSql.Core.Text.EngineCutIndicator.TryParse(cell.Value, out cut, out size)
            && AkmlSql.Core.Text.EngineCutIndicator.IsOnlyTheSize(cell.Value, AkmlSql.Core.Text.SqlTypeName.Parse(cell.TypeName));

        /// <summary>
        /// UI test 2026-12-29, GR-11 and GR-4: a cell fetched only as its size is edited as "[text 70000 chars]", and what was typed
        /// around that would replace the value. Refused while the start or the end of the size is still there; a whole new value and
        /// NULL are written.
        /// </summary>
        private static void RefuseTextAroundASize(CrudEditDto edit)
        {
            foreach (var original in edit.OriginalCells ?? Array.Empty<CrudCellDto>())
            {
                if (!IsOnlyTheSize(original, out var cut, out var size)) continue;
                var typed = edit.SetCells.FirstOrDefault(set => string.Equals(set.BaseColumnName, original.BaseColumnName, StringComparison.OrdinalIgnoreCase))?.Value;
                if (typed == null) continue;
                var shown = original.Value!;
                var digits = shown.IndexOf(' ') + 1;   // "[text 7" and "70000 chars]"
                if (typed.Contains(shown[..(digits + 1)], StringComparison.Ordinal) || typed.Contains(shown[digits..], StringComparison.Ordinal))
                    throw new CrudCellException(original.BaseColumnName, CrudTexts.OnlyTheSize(shown));
            }
        }

        /// <summary>
        /// The column's declared type (<c>datetime</c>, <c>varchar</c>), or empty when the client sent none. UI test 2026-12-29,
        /// GR-3, GR-5 and GR-11: <see cref="CrudCellDto.ProviderType"/> is read off the CLR type, so a <c>datetime</c> column says
        /// DateTime2, and <c>varchar</c>, <c>text</c>, <c>xml</c> and <c>sql_variant</c> all say NVarChar. What a comparison needs
        /// is only in the declared type.
        /// </summary>
        private static string DeclaredType(CrudCellDto cell) => AkmlSql.Core.Text.SqlTypeName.Parse(cell.TypeName).BaseName;

        /// <summary>
        /// The left side of <c>… = @oN</c> for a fetched value: the column, or for image, which has no <c>=</c>, the column
        /// converted to the type that replaced it. Text is compared by its UTF-16 bytes: with the column's collation another user's
        /// change of "Smith" to "SMITH", or of a space at the end, would be no change, and be overwritten. Null when SQL Server cannot compare it: xml, json, vector and CLR types
        /// have no <c>=</c> either, and the text of a sql_variant does not say which type the value had.
        /// </summary>
        private static string? ComparedAs(CrudCellDto cell)
        {
            var column = QuoteName(cell.BaseColumnName);
            var declared = DeclaredType(cell);
            switch (declared)
            {
                case "text" or "ntext":
                    return ByItsBytes(cell) ? SameBytes(column) : "CONVERT(nvarchar(max), " + column + ")";
                case "image":
                    return "CONVERT(varbinary(max), " + column + ")";
                case "xml" or "json" or "vector" or "sql_variant" or "geography" or "geometry" or "hierarchyid":
                    return null;
                default:
                    // A dotted name is a CLR type of its own (database.schema.type).
                    return declared.Contains('.') || !IsComparable(cell.ProviderType) ? null : ByItsBytes(cell) ? SameBytes(column) : column;
            }
        }

        /// <summary>A text, unless it holds U+FFFD: the wire puts that for half a surrogate pair, whose bytes the grid never had.</summary>
        private static bool ByItsBytes(CrudCellDto cell) =>
            (SqlDbType)cell.ProviderType is SqlDbType.NVarChar or SqlDbType.VarChar or SqlDbType.NChar or SqlDbType.Char or SqlDbType.Text or SqlDbType.NText
            && cell.Value?.Contains('\uFFFD') != true;

        private static string SameBytes(string text) => "CONVERT(varbinary(max), CONVERT(nvarchar(max), " + text + "))";

        /// <summary>
        /// The condition that a value carried only as its size still has that size; null when the type does not make it exact. Text
        /// is counted in UTF-16 characters, so a varchar or text column is measured as nvarchar: its own bytes per character
        /// depend on the collation.
        /// </summary>
        private static string? AsStoredLength(CrudCellDto cell, AkmlSql.Core.Text.EngineCutKind cut, long size)
        {
            var column = QuoteName(cell.BaseColumnName);
            var declared = DeclaredType(cell);
            if (declared.Length == 0 && Enum.IsDefined(typeof(SqlDbType), cell.ProviderType))
                declared = ((SqlDbType)cell.ProviderType).ToString().ToLowerInvariant();
            var (measured, bytes) = (cut, declared) switch
            {
                (AkmlSql.Core.Text.EngineCutKind.Binary, "varbinary" or "binary" or "image") => (column, size),
                (AkmlSql.Core.Text.EngineCutKind.Text, "nvarchar" or "nchar" or "ntext") => (column, size * 2),
                (AkmlSql.Core.Text.EngineCutKind.Text, "varchar" or "char" or "text") => ("CONVERT(nvarchar(max), " + column + ")", size * 2),
                _ => (null, 0L),
            };
            return measured == null ? null
                : "DATALENGTH(" + measured + ") = " + bytes.ToString(System.Globalization.CultureInfo.InvariantCulture);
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

        /// <summary>Whether a parameter of this type can be compared with <c>=</c> in a WHERE.</summary>
        private static bool IsComparable(int providerType) =>
            Enum.IsDefined(typeof(SqlDbType), providerType)
            && (SqlDbType)providerType is not (SqlDbType.Text or SqlDbType.NText or SqlDbType.Image or SqlDbType.Xml
                or SqlDbType.Udt or SqlDbType.Structured or SqlDbType.Variant);

        /// <param name="compared">The value stands in a WHERE. A <c>datetime</c> column is then compared as datetime: SQL Server
        /// (compatibility level 130 and up) widens it to datetime2 as 36.8266667, which is never the 36.827 the grid was given
        /// (UI test 2026-12-29, GR-3).</param>
        private static SqlParameter MakeParameter(string name, CrudCellDto cell, bool compared = false)
        {
            // ProviderType is fully client-supplied (the bridge peer is a WASM browser). Reject a
            // bogus/tampered enum value with a clear per-edit error rather than casting to an undefined
            // SqlDbType (which yields an unpredictable parameter and a confusing driver exception).
            if (!Enum.IsDefined(typeof(SqlDbType), cell.ProviderType))
                throw new InvalidOperationException(
                    $"Column '{cell.BaseColumnName}' carried an invalid SQL type code ({cell.ProviderType}).");

            var sqlDbType = (SqlDbType)cell.ProviderType;
            if (sqlDbType == SqlDbType.Udt) sqlDbType = SqlDbType.VarBinary;   // PO-1: its bytes; SQL Server converts them
            if (compared && sqlDbType == SqlDbType.DateTime2 && DeclaredType(cell) == "datetime") sqlDbType = SqlDbType.DateTime;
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
