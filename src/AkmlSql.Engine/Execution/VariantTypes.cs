using System;
using System.Collections.Generic;
using System.Data;
using System.Data.SqlTypes;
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
    /// UI test 2026-12-29, FS-6: a sql_variant cell travels as text, so the int 5 changed to 6 was stored as the nvarchar '6' and
    /// nobody was told. An UPDATE now keeps the type of the stored value and refuses a text that is no value of that type. Length,
    /// precision and scale belong to the value there and not to the column (the literal 1.5 is a numeric(2,1)): they stay, and grow
    /// when the new value needs more. A cell that was NULL and a new row have no type to keep: they are written as text.
    /// </summary>
    internal static class VariantTypes
    {
        private const int MostBytes = 8000, MostDigits = 38;

        internal const string TooLong = "Too long for a sql_variant column, which holds at most 8,000 bytes.";

        /// <summary>The type one cell holds; <paramref name="MaxLength"/> in bytes.</summary>
        internal sealed record Held(string BaseType, int Precision, int Scale, int MaxLength, string? Collation)
        {
            /// <summary>As SQL: <c>numeric(5,2)</c>.</summary>
            internal string Sql => BaseType switch
            {
                "decimal" or "numeric" => FormattableString.Invariant($"{BaseType}({Precision},{Scale})"),
                "datetime2" or "datetimeoffset" or "time" => FormattableString.Invariant($"{BaseType}({Scale})"),
                "nvarchar" or "nchar" => FormattableString.Invariant($"{BaseType}({MaxLength / 2})"),
                "varchar" or "char" or "varbinary" or "binary" => FormattableString.Invariant($"{BaseType}({MaxLength})"),
                _ => BaseType,
            };

            /// <summary>A text parameter in the collation of the stored text, which decides the letters a varchar can hold.</summary>
            internal string Text(string name) => Collation == null ? name : name + " COLLATE " + Collation;

            /// <summary>With room for all digits of <paramref name="number"/>; the 29 that .NET's decimal has always fit.</summary>
            internal Held WithRoomFor(decimal number)
            {
                var need = new SqlDecimal(number / 1.0000000000000000000000000000m);   // 1.50 needs one decimal place
                int scale = Math.Max(Scale, need.Scale), whole = Math.Max(Precision - Scale, need.Precision - need.Scale);
                return scale + whole <= MostDigits ? this with { Precision = scale + whole, Scale = scale }
                    : this with { Precision = MostDigits, Scale = need.Scale };
            }
        }

        /// <summary>A value to write: the data of its parameter, and the SQL that gives it the type of the cell.</summary>
        internal sealed record Value(SqlDbType ParameterType, object Data, Held Held)
        {
            internal SqlParameter Parameter(string name) => new(name, ParameterType) { Value = Data };

            internal string SqlFor(string name) => $"CONVERT({Held.Sql}, {Held.Text(name)})";
        }

        /// <summary>The words of a refusal; <paramref name="reason"/> is a sentence without its full stop.</summary>
        internal static string Refused(string reason, string type) =>
            $"{reason}. This sql_variant cell holds a value of type {type}, and an edit keeps the type. To store another type, use an UPDATE statement.";

        /// <summary>
        /// The values of the sql_variant cells this edit sets, by column name; empty when it sets none that holds a value. The row stays
        /// locked until the transaction ends, so the type cannot change before the UPDATE.
        /// </summary>
        /// <exception cref="CrudCellException">The text is no value of the type its cell holds.</exception>
        internal static async Task<IReadOnlyDictionary<string, Value>> ReadAsync(
            SqlConnection conn, SqlTransaction? tx, ApplyChangesRequest req, CrudEditDto edit, CancellationToken ct)
        {
            var values = new Dictionary<string, Value>(StringComparer.OrdinalIgnoreCase);
            if (edit.Op != CrudOp.Update || edit.KeyCells.Length == 0) return values;
            // Fetched as NULL: there was no type, and a value somebody else stored since then is the UPDATE's WHERE to notice.
            var cells = edit.SetCells.Where(cell => cell.Value != null && SqlTypeName.Parse(cell.TypeName).BaseName == "sql_variant"
                && edit.OriginalCells?.Any(o => o.Value == null && SameColumn(o, cell)) != true).ToArray();
            if (cells.Length == 0) return values;

            var held = await HeldAsync(conn, tx, req, edit, cells, ct).ConfigureAwait(false);
            for (int i = 0; i < cells.Length; i++)
                if (held[i] is { } type) values[cells[i].BaseColumnName] = await ConvertAsync(conn, tx, cells[i], type, ct).ConfigureAwait(false);
            return values;
        }

        private static bool SameColumn(CrudCellDto a, CrudCellDto b) =>
            string.Equals(a.BaseColumnName, b.BaseColumnName, StringComparison.OrdinalIgnoreCase);

        /// <summary>The type each cell holds now; null for a NULL, and for a row that is gone (the UPDATE then touches none).</summary>
        private static async Task<Held?[]> HeldAsync(SqlConnection conn, SqlTransaction? tx, ApplyChangesRequest req, CrudEditDto edit,
            CrudCellDto[] cells, CancellationToken ct)
        {
            var held = new Held?[cells.Length];
            await using var cmd = CrudWriteGenerator.BuildRowRead(req, edit, conn, tx, cells.SelectMany(cell =>
                new[] { "BaseType", "Precision", "Scale", "MaxLength", "Collation" }
                    .Select(property => $"SQL_VARIANT_PROPERTY({CrudWriteGenerator.QuoteName(cell.BaseColumnName)}, '{property}')")));
            await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
            if (!await reader.ReadAsync(ct).ConfigureAwait(false)) return held;
            for (int i = 0; i < cells.Length; i++)
            {
                int at = i * 5;
                if (reader.IsDBNull(at)) continue;
                int Number(int property) => reader.IsDBNull(at + property) ? 0 : Convert.ToInt32(reader.GetValue(at + property), CultureInfo.InvariantCulture);
                held[i] = new Held(reader.GetString(at), Number(1), Number(2), Number(3), reader.IsDBNull(at + 4) ? null : reader.GetString(at + 4));
            }
            return held;
        }

        /// <summary>
        /// The typed text as a value of <paramref name="held"/>. The grid's own check for a column of that type judges its form, in the
        /// same words; SQL Server judges what depends on the size and the collation (range, bytes per character, the characters a
        /// varchar has), before the UPDATE: its error for a size names no column, and it writes a character that a varchar does not
        /// have as a question mark.
        /// </summary>
        private static async Task<Value> ConvertAsync(SqlConnection conn, SqlTransaction? tx, CrudCellDto cell, Held held, CancellationToken ct)
        {
            CrudCellException Refuse(string reason, Exception? inner = null) => new(cell.BaseColumnName, Refused(reason, held.Sql), inner);

            var type = SqlTypeName.Parse(held.Sql);
            var parameterType = ParameterType(held.BaseType);
            object data = cell.Value!;
            if (parameterType != SqlDbType.NVarChar)
            {
                // An emptied cell is an empty text only where the value is a text.
                if (SqlValueDisplay.InvalidReason(string.IsNullOrWhiteSpace(cell.Value) ? " " : cell.Value, type, ClrTypeHint.Variant) is { } reason)
                    throw Refuse(reason);
                try { data = SqlScalarEncoder.Decode(SqlValueDisplay.ToWire(cell.Value, type, ClrTypeHint.Variant), parameterType); }
                catch (Exception ex) when (ex is FormatException or OverflowException) { throw Refuse($"Not a valid {type.BaseName} value", ex); }
            }

            if (held.BaseType is "decimal" or "numeric") held = held.WithRoomFor((decimal)data);
            bool sized = parameterType is SqlDbType.NVarChar or SqlDbType.VarBinary;
            var whole = $"CONVERT({(held.BaseType.StartsWith('n') ? "nvarchar" : "varchar")}(max), {held.Text("@v")})";
            var question = parameterType switch
            {
                SqlDbType.NVarChar => $"DATALENGTH({whole})",
                SqlDbType.VarBinary => "DATALENGTH(@v)",
                _ => $"CASE WHEN TRY_CONVERT({held.Sql}, @v) IS NULL THEN 0 ELSE 1 END",
            };
            // Compared as bytes: "=" would not see a difference that the collation does not see.
            if (held.BaseType is "varchar" or "char")
                question = $"CASE WHEN CONVERT(varbinary(max), CONVERT(nvarchar(max), {whole})) = CONVERT(varbinary(max), CONVERT(nvarchar(max), @v)) THEN {question} ELSE -1 END";
            await using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = $"SELECT {question};";
            cmd.Parameters.Add(new Value(parameterType, data, held).Parameter("@v"));
            long answer = Convert.ToInt64(await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false), CultureInfo.InvariantCulture);
            if (answer < 0) throw Refuse($"Contains characters that this {held.Sql} cannot store");
            if (sized && answer > MostBytes) throw new CrudCellException(cell.BaseColumnName, TooLong);
            if (sized) held = held with { MaxLength = Math.Max(held.MaxLength, (int)answer) };
            else if (answer == 0) throw Refuse((parameterType is SqlDbType.DateTime2 ? "Out of range for " : "Too large for ") + held.Sql);
            return new Value(parameterType, data, held);
        }

        /// <summary>The parameter each base type is sent as; the date types as datetime2, which holds what all of them do.</summary>
        private static SqlDbType ParameterType(string baseType) => baseType switch
        {
            "bit" => SqlDbType.Bit,
            "tinyint" => SqlDbType.TinyInt,
            "smallint" => SqlDbType.SmallInt,
            "int" => SqlDbType.Int,
            "bigint" => SqlDbType.BigInt,
            "decimal" or "numeric" or "money" or "smallmoney" => SqlDbType.Decimal,
            "float" or "real" => SqlDbType.Float,
            "date" or "datetime" or "datetime2" or "smalldatetime" => SqlDbType.DateTime2,
            "datetimeoffset" => SqlDbType.DateTimeOffset,
            "time" => SqlDbType.Time,
            "uniqueidentifier" => SqlDbType.UniqueIdentifier,
            "binary" or "varbinary" => SqlDbType.VarBinary,
            "char" or "varchar" or "nchar" or "nvarchar" => SqlDbType.NVarChar,
            _ => throw new InvalidOperationException($"A sql_variant cell holds a value of type {baseType}, which the grid cannot write. Use an UPDATE statement."),
        };
    }
}
