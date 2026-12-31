using System;
using System.Globalization;
using System.Text;
using AkmlSql.Core.Ipc.Messages;

namespace AkmlSql.Core.Text
{
    /// <summary>How one result value reads in the grid.</summary>
    public sealed class DisplayValue
    {
        public DisplayValue(string text, bool isNull = false, bool isEmptyString = false, bool isEngineCut = false, bool isPreview = false)
        {
            Text = text;
            IsNull = isNull;
            IsEmptyString = isEmptyString;
            IsEngineCut = isEngineCut;
            IsPreview = isPreview;
        }

        /// <summary>The text shown in the cell.</summary>
        public string Text { get; }

        /// <summary>SQL NULL (shown as <c>NULL</c> in a muted style).</summary>
        public bool IsNull { get; }

        /// <summary>An empty string — shown empty, told apart from NULL.</summary>
        public bool IsEmptyString { get; }

        /// <summary>The engine sent only the value's size (<c>[text N chars]</c> / <c>[binary N bytes]</c>).</summary>
        public bool IsEngineCut { get; }

        /// <summary>The value is longer than the cell shows (a large binary value's first bytes).</summary>
        public bool IsPreview { get; }
    }

    /// <summary>
    /// Spec 041 (research R11, FR-026) — formats a result value the way SSMS shows it, type by type:
    /// <c>date</c> as yyyy-MM-dd, <c>datetime</c> with milliseconds, <c>datetime2(n)</c>/<c>time(n)</c>/
    /// <c>datetimeoffset(n)</c> with the declared fractional digits (an offset after a space), binary as
    /// <c>0x</c> and upper-case hex, uniqueidentifier upper case, money with four decimals. Display only:
    /// the editor and Apply keep the engine's round-trip wire text, so nothing the user edits is lost.
    /// A value that will not parse is shown as it came.
    /// </summary>
    public static class SqlValueDisplay
    {
        /// <summary>Binary values up to this many bytes are shown in full.</summary>
        public const int BinaryFullBytes = 1024;

        /// <summary>Bytes shown for a larger binary value (followed by "…").</summary>
        public const int BinaryPreviewBytes = 512;

        private const int DefaultFraction = 7;

        /// <param name="fullText">Return the whole value even where the cell shows a preview (copy, save, View value).</param>
        public static DisplayValue Format(string? wire, SqlTypeName type, int clrHint, bool fullText = false)
        {
            if (wire == null) return new DisplayValue(GridTextFormats.NullText, isNull: true);

            var name = (type ?? SqlTypeName.Parse(null)).MatchName;
            // An empty binary value is "0x" in SSMS, not an empty string.
            if (wire.Length == 0 && !IsBinary(name, clrHint)) return new DisplayValue(string.Empty, isEmptyString: true);
            if (EngineCutIndicator.IsOnlyTheSize(wire, type)) return new DisplayValue(wire, isEngineCut: true);

            if (IsBinary(name, clrHint)) return BinaryText(wire, fullText);

            switch (name)
            {
                case "date": return new DisplayValue(DateOnly(wire));
                case "smalldatetime": return new DisplayValue(DateTimeText(wire, 0));
                case "datetime": return new DisplayValue(DateTimeText(wire, 3));
                case "datetime2": return new DisplayValue(DateTimeText(wire, type!.Scale ?? DefaultFraction));
                case "time": return new DisplayValue(TimeText(wire, type!.Scale ?? DefaultFraction));
                case "datetimeoffset": return new DisplayValue(OffsetText(wire, type!.Scale ?? DefaultFraction));
                case "uniqueidentifier": return new DisplayValue(wire.ToUpperInvariant());
                case "money":
                case "smallmoney": return new DisplayValue(MoneyText(wire));
                // PostgreSQL's boolean arrives as its text form t / f and reads true / false, as pgAdmin shows it. (SQL Server
                // has no type of this name: bit stays 1 / 0.)
                case "boolean":
                case "bool": return new DisplayValue(wire == "t" ? "true" : wire == "f" ? "false" : wire);
                case "":
                    break;
                default:
                    return new DisplayValue(wire);
            }

            // No declared type (an older engine, or a computed column): fall back to the CLR hint.
            switch (clrHint)
            {
                case ClrTypeHint.DateTime: return new DisplayValue(DateTimeText(wire, DefaultFraction));
                case ClrTypeHint.DateTimeOffset: return new DisplayValue(OffsetText(wire, DefaultFraction));
                case ClrTypeHint.Guid: return new DisplayValue(wire.ToUpperInvariant());
                default: return new DisplayValue(wire);
            }
        }

        /// <summary>A binary column by its CLR hint, which alone tells SQL Server's geography (bytes) from PostGIS's (text; UI test
        /// 2026-12-29, PO-1), else by its declared name (<see cref="SqlTypeName.IsBinaryType"/>).</summary>
        private static bool IsBinary(string name, int clrHint) =>
            clrHint == ClrTypeHint.Binary || SqlTypeName.IsBinaryType(name);

        private static string DateOnly(string wire)
        {
            return DateTime.TryParse(wire, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var dt)
                ? dt.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
                : wire;
        }

        private static string DateTimeText(string wire, int fraction)
        {
            if (!DateTime.TryParse(wire, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var dt)) return wire;
            return dt.ToString("yyyy-MM-dd HH:mm:ss" + FractionFormat(fraction), CultureInfo.InvariantCulture);
        }

        private static string OffsetText(string wire, int fraction)
        {
            if (!DateTimeOffset.TryParse(wire, CultureInfo.InvariantCulture, DateTimeStyles.None, out var dto)) return wire;
            // SSMS separates the offset with a space: 2025-10-01 23:57:23.8800000 +02:00.
            return dto.ToString("yyyy-MM-dd HH:mm:ss" + FractionFormat(fraction) + " zzz", CultureInfo.InvariantCulture);
        }

        private static string TimeText(string wire, int fraction)
        {
            if (!TimeSpan.TryParseExact(wire, "c", CultureInfo.InvariantCulture, out var ts)) return wire;
            var sb = new StringBuilder(ts.ToString(@"hh\:mm\:ss", CultureInfo.InvariantCulture));
            int f = Clamp(fraction);
            if (f > 0)
            {
                long ticks = ts.Ticks % TimeSpan.TicksPerSecond;   // 7 digits of fraction
                sb.Append('.').Append(ticks.ToString("0000000", CultureInfo.InvariantCulture).Substring(0, f));
            }
            return sb.ToString();
        }

        private static DisplayValue BinaryText(string wire, bool fullText)
        {
            byte[] bytes;
            try { bytes = Convert.FromBase64String(wire); }
            catch (FormatException) { return new DisplayValue(wire); }

            bool preview = !fullText && bytes.Length > BinaryFullBytes;
            int count = preview ? BinaryPreviewBytes : bytes.Length;
            var sb = new StringBuilder(2 + count * 2 + 1);
            sb.Append("0x");
            for (int i = 0; i < count; i++) sb.Append(bytes[i].ToString("X2", CultureInfo.InvariantCulture));
            if (preview) sb.Append('…');
            return new DisplayValue(sb.ToString(), isPreview: preview);
        }

        private static string MoneyText(string wire)
        {
            return decimal.TryParse(wire, NumberStyles.Float, CultureInfo.InvariantCulture, out var m)
                ? m.ToString("0.0000", CultureInfo.InvariantCulture)
                : wire;
        }

        private static string FractionFormat(int fraction)
        {
            int f = Clamp(fraction);
            return f == 0 ? string.Empty : "." + new string('f', f);
        }

        private static int Clamp(int fraction) => fraction < 0 ? 0 : fraction > 7 ? 7 : fraction;

        // ── Editing ────────────────────────────────────────────────────────────────────────────────

        private static readonly string[] DateTimeInputFormats = BuildDateTimeFormats(string.Empty);
        private static readonly string[] OffsetInputFormats = BuildOffsetFormats();

        /// <summary>
        /// What the grid's editor starts with for <paramref name="wire"/>: the text the cell shows, when that text
        /// turns back into exactly the same wire value (<see cref="ToWire"/>) — a date as 2025-10-01, binary as
        /// 0x… — else the wire text itself, so an edit never loses precision.
        /// </summary>
        public static string? EditText(string? wire, SqlTypeName type, int clrHint)
        {
            if (wire == null) return null;
            var shown = Format(wire, type, clrHint, fullText: true);
            if (shown.IsNull || shown.IsEngineCut || shown.Text == wire) return wire;
            return string.Equals(ToWire(shown.Text, type, clrHint), wire, StringComparison.Ordinal) ? shown.Text : wire;
        }

        /// <summary>
        /// Spec 041 — the wire text Apply needs for a value the user typed. A date, time or binary value is accepted
        /// the way the grid shows it (<c>2025-10-02</c>, <c>2025-10-01 23:57:23.880</c>, <c>23:57:23</c>,
        /// <c>2025-10-01 23:57:23 +02:00</c>, <c>0x1F</c>) as well as in the engine's round-trip form, and is
        /// returned in the round-trip form (ISO-8601 "o", TimeSpan "c", Base64). Anything else, or a value that
        /// will not parse, comes back unchanged — Apply then reports it against the column.
        /// </summary>
        public static string? ToWire(string? text, SqlTypeName type, int clrHint)
        {
            if (text == null) return null;
            var name = (type ?? SqlTypeName.Parse(null)).MatchName;
            string trimmed = text.Trim();

            if (IsBinary(name, clrHint)) return HexToBase64(trimmed) ?? text;

            switch (name)
            {
                case "date":
                case "smalldatetime":
                case "datetime":
                case "datetime2":
                    return DateTimeToWire(trimmed) ?? text;
                case "datetimeoffset":
                    return OffsetToWire(trimmed) ?? text;
                case "time":
                    return TimeToWire(trimmed) ?? text;
                case "bit":
                    // SQL Server's bit: true / false travel as 1 / 0, the form the grid shows (W3). A PostgreSQL bit string is
                    // server text and stays as typed.
                    return IsServerText(clrHint) ? text : BitToWire(trimmed) ?? text;
                case "boolean":
                case "bool":
                    // PostgreSQL's boolean: every form the server reads (W3), stored as its text form t / f.
                    return BooleanToWire(trimmed) ?? text;
                case "":
                    break;
                default:
                    return text;
            }

            switch (clrHint)
            {
                case ClrTypeHint.DateTime: return DateTimeToWire(trimmed) ?? text;
                case ClrTypeHint.DateTimeOffset: return OffsetToWire(trimmed) ?? text;
                case ClrTypeHint.Bool: return BitToWire(trimmed) ?? text;
                default: return text;
            }
        }

        /// <summary>A PostgreSQL column (spec 042): the server prints and reads its text.</summary>
        private static bool IsServerText(int clrHint) => clrHint == ClrTypeHint.ServerText || clrHint == ClrTypeHint.ServerNumber;

        /// <summary>SQL Server's bit: 0 / 1, or true / false in any case (what <c>SqlScalarEncoder.Decode</c> reads) → "0" / "1".</summary>
        private static string? BitToWire(string text)
        {
            if (text == "0" || text == "1") return text;
            if (string.Equals(text, "true", StringComparison.OrdinalIgnoreCase)) return "1";
            if (string.Equals(text, "false", StringComparison.OrdinalIgnoreCase)) return "0";
            return null;
        }

        /// <summary>PostgreSQL's boolean input (<c>boolin</c>): 1 / 0, any case-insensitive prefix of true / false / yes / no, and of
        /// on / off from two letters ("o" alone is ambiguous and refused, as the server refuses it) → "t" / "f".</summary>
        private static string? BooleanToWire(string text)
        {
            if (text.Length == 0) return null;
            if (text == "1") return "t";
            if (text == "0") return "f";
            var lower = text.ToLowerInvariant();
            if ("true".StartsWith(lower, StringComparison.Ordinal) || "yes".StartsWith(lower, StringComparison.Ordinal)) return "t";
            if ("false".StartsWith(lower, StringComparison.Ordinal) || "no".StartsWith(lower, StringComparison.Ordinal)) return "f";
            if (lower.Length >= 2 && "on".StartsWith(lower, StringComparison.Ordinal)) return "t";
            if (lower.Length >= 2 && "off".StartsWith(lower, StringComparison.Ordinal)) return "f";
            return null;
        }

        private static string? DateTimeToWire(string text)
        {
            if (DateTime.TryParseExact(text, "o", CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var rt)) return rt.ToString("o", CultureInfo.InvariantCulture);
            return DateTime.TryParseExact(text, DateTimeInputFormats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var dt)
                ? dt.ToString("o", CultureInfo.InvariantCulture)
                : null;
        }

        private static string? OffsetToWire(string text)
        {
            if (DateTimeOffset.TryParseExact(text, "o", CultureInfo.InvariantCulture, DateTimeStyles.None, out var rt)) return rt.ToString("o", CultureInfo.InvariantCulture);
            return DateTimeOffset.TryParseExact(text, OffsetInputFormats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var dto)
                ? dto.ToString("o", CultureInfo.InvariantCulture)
                : null;
        }

        private static string? TimeToWire(string text)
        {
            if (!TimeSpan.TryParseExact(text, new[] { "c", @"hh\:mm", @"h\:mm" }, CultureInfo.InvariantCulture, out var ts)) return null;
            return ts >= TimeSpan.Zero && ts < TimeSpan.FromDays(1) ? ts.ToString("c", CultureInfo.InvariantCulture) : null;
        }

        // ── Validation ─────────────────────────────────────────────────────────────────────────────

        /// <summary>
        /// UI scan 2026-11-03 (W3) — why the text typed into a cell cannot be written to a column of this type, as the short
        /// title the grid shows ("Not a valid money value (a number such as 12.50)"), or null when it can — or when only the
        /// server can judge it: character types, a PostgreSQL date, timestamp, interval, array, json or bit string, a
        /// user-defined type. Judged are the integer kinds (with their range), decimal / numeric, SQL Server's money
        /// (PostgreSQL's reads lc_monetary forms), float / real / double precision, bit, boolean, the SQL Server date and time
        /// kinds <see cref="ToWire"/> converts, uniqueidentifier / uuid and binary. <paramref name="typed"/> is the text as the
        /// user typed it — what <see cref="ToWire"/> was given, not what it stored — judged once when the cell is committed:
        /// a date or time counts only in the form the grid shows, binary only as <c>0x</c> and hex digits (a Base64-shaped word
        /// such as <c>test</c> is not a value, though the wire form is Base64), numbers parse invariant with a sign, a decimal
        /// point and an exponent and never a thousands separator (stricter than SqlClient's <c>NumberStyles.Number</c>, which
        /// reads 1,5 as 15; the same as PostgreSQL, whose numeric is judged by shape alone, whatever its size), bit is 0 / 1 or
        /// true / false and boolean any form the server reads. An empty value and an engine-cut indicator are the caller's to
        /// judge (FR-014). Never throws.
        /// </summary>
        public static string? InvalidReason(string? typed, SqlTypeName type, int clrHint)
        {
            if (typed == null || typed.Length == 0 || EngineCutIndicator.IsIndicator(typed)) return null;
            // A PostgreSQL array ("{1.5,2.5}" in numeric(10,2)[]) is the server's to judge, whatever its element type.
            if (type != null && type.IsArray) return null;
            var name = (type ?? SqlTypeName.Parse(null)).MatchName;
            bool server = IsServerText(clrHint);
            string text = typed.Trim();

            if (IsBinary(name, clrHint)) return HexToBase64(text) != null ? null : "Not a valid binary value (0x and hex digits)";

            switch (name)
            {
                case "tinyint": return WholeNumber(text, name, byte.MinValue, byte.MaxValue);
                case "smallint":
                case "int2": return WholeNumber(text, name, short.MinValue, short.MaxValue);
                case "int":
                case "integer":
                case "int4": return WholeNumber(text, name, int.MinValue, int.MaxValue);
                case "bigint":
                case "int8": return WholeNumber(text, name, long.MinValue, long.MaxValue);
                // PostgreSQL's numeric has no fixed size: judged by shape, where .NET's decimal would refuse 1e30 the server takes.
                case "decimal": return server ? ServerNumber(text, "numeric") : DecimalNumber(text, "decimal");
                case "money":
                case "smallmoney": return server ? null : DecimalNumber(text, name);
                case "float":
                case "real":
                case "double precision":
                case "float4":
                case "float8": return FloatingPoint(text, name, allowSpecial: server);
                case "bit": return server || BitToWire(text) != null ? null : "Not a valid bit value (0/1/true/false)";
                case "boolean":
                case "bool": return BooleanToWire(text) != null ? null : "Not a valid boolean value (true/false)";
                case "uniqueidentifier":
                case "uuid": return Guid.TryParse(text, out _) ? null : "Not a valid " + name + " value (8-4-4-4-12 hex digits)";
                // PostgreSQL's date reads what its timestamp does (today, epoch, infinity, 20260203): the server's to judge.
                case "date": return server || DateTimeToWire(text) != null ? null : "Not a valid date value (yyyy-MM-dd)";
                case "smalldatetime":
                case "datetime":
                case "datetime2": return DateTimeToWire(text) != null ? null : "Not a valid " + name + " value (yyyy-MM-dd HH:mm:ss)";
                case "datetimeoffset": return OffsetToWire(text) != null ? null : "Not a valid datetimeoffset value (yyyy-MM-dd HH:mm:ss +HH:mm)";
                case "time": return server || TimeToWire(text) != null ? null : "Not a valid time value (HH:mm:ss)";
                case "":
                    break;
                default:
                    return null;
            }

            // No declared type (an older engine): the CLR hint says what the engine will parse the text as.
            switch (clrHint)
            {
                case ClrTypeHint.Int64: return WholeNumber(text, "integer", long.MinValue, long.MaxValue);
                case ClrTypeHint.Decimal: return DecimalNumber(text, "decimal");
                case ClrTypeHint.Double: return FloatingPoint(text, "floating point", allowSpecial: false);
                case ClrTypeHint.Bool: return BitToWire(text) != null ? null : "Not a valid bit value (0/1/true/false)";
                case ClrTypeHint.Guid: return Guid.TryParse(text, out _) ? null : "Not a valid uniqueidentifier value (8-4-4-4-12 hex digits)";
                case ClrTypeHint.DateTime: return DateTimeToWire(text) != null ? null : "Not a valid date/time value (yyyy-MM-dd HH:mm:ss)";
                case ClrTypeHint.DateTimeOffset: return OffsetToWire(text) != null ? null : "Not a valid datetimeoffset value (yyyy-MM-dd HH:mm:ss +HH:mm)";
                default: return null;
            }
        }

        private static string? WholeNumber(string text, string name, long min, long max)
        {
            if (!System.Numerics.BigInteger.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var n))
                return "Not a valid " + name + " value (a whole number)";
            return n >= min && n <= max
                ? null
                : "Out of range for " + name + " (" + min.ToString(CultureInfo.InvariantCulture) + " to " + max.ToString(CultureInfo.InvariantCulture) + ")";
        }

        /// <summary>SQL Server's decimal and money: what .NET's decimal holds (the engine parses the text into one).</summary>
        private static string? DecimalNumber(string text, string name) =>
            decimal.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out _)
                ? null
                : "Not a valid " + name + " value (a number such as 12.50)";

        /// <summary>PostgreSQL's numeric: a number by shape, of any size, or NaN / Infinity.</summary>
        private static string? ServerNumber(string text, string name) =>
            IsNumberText(text) || IsSpecialNumber(text)
                ? null
                : "Not a valid " + name + " value (a number such as 12.50)";

        /// <summary>A sign, digits with at most one decimal point (at least one digit in all), an optional exponent — the
        /// shape PostgreSQL's numeric input reads, without .NET's decimal range (review of W3: an unbounded numeric takes 1e30).</summary>
        private static bool IsNumberText(string text)
        {
            int i = 0, n = text.Length, digits = 0;
            if (i < n && (text[i] == '+' || text[i] == '-')) i++;
            while (i < n && IsAsciiDigit(text[i])) { i++; digits++; }
            if (i < n && text[i] == '.')
            {
                i++;
                while (i < n && IsAsciiDigit(text[i])) { i++; digits++; }
            }
            if (digits == 0) return false;
            if (i < n && (text[i] == 'e' || text[i] == 'E'))
            {
                i++;
                if (i < n && (text[i] == '+' || text[i] == '-')) i++;
                int exponent = 0;
                while (i < n && IsAsciiDigit(text[i])) { i++; exponent++; }
                if (exponent == 0) return false;
            }
            return i == n;
        }

        private static bool IsAsciiDigit(char c) => c >= '0' && c <= '9';

        private static string? FloatingPoint(string text, string name, bool allowSpecial)
        {
            if (double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var d)
                && (allowSpecial || !(double.IsNaN(d) || double.IsInfinity(d))))
                return null;
            if (allowSpecial && IsSpecialNumber(text)) return null;
            return "Not a valid " + name + " value (a number)";
        }

        /// <summary>PostgreSQL's numeric and floating-point types hold NaN, Infinity and -Infinity (any case; <c>inf</c> too).</summary>
        private static bool IsSpecialNumber(string text)
        {
            switch (text.ToLowerInvariant())
            {
                case "nan":
                case "infinity":
                case "+infinity":
                case "-infinity":
                case "inf":
                case "+inf":
                case "-inf":
                    return true;
                default:
                    return false;
            }
        }

        /// <summary><c>0x</c> and hex digits (an odd count gets a leading zero, as SQL Server reads it) → Base64.</summary>
        private static string? HexToBase64(string text)
        {
            if (text.Length < 2 || text[0] != '0' || (text[1] != 'x' && text[1] != 'X')) return null;
            string hex = text.Substring(2);
            if (hex.Length % 2 == 1) hex = "0" + hex;
            var bytes = new byte[hex.Length / 2];
            for (int i = 0; i < bytes.Length; i++)
            {
                int hi = HexDigit(hex[2 * i]), lo = HexDigit(hex[2 * i + 1]);
                if (hi < 0 || lo < 0) return null;
                bytes[i] = (byte)(hi * 16 + lo);
            }
            return Convert.ToBase64String(bytes);
        }

        private static int HexDigit(char c) =>
            c >= '0' && c <= '9' ? c - '0'
            : c >= 'a' && c <= 'f' ? c - 'a' + 10
            : c >= 'A' && c <= 'F' ? c - 'A' + 10
            : -1;

        /// <summary>yyyy-MM-dd, then a time to the minute or second with 1–7 fractional digits, space- or T-separated.</summary>
        private static string[] BuildDateTimeFormats(string suffix)
        {
            var formats = new System.Collections.Generic.List<string> { "yyyy-MM-dd" + suffix };
            foreach (var sep in new[] { " ", "'T'" })
            {
                formats.Add("yyyy-MM-dd" + sep + "HH:mm" + suffix);
                formats.Add("yyyy-MM-dd" + sep + "HH:mm:ss" + suffix);
                for (int f = 1; f <= 7; f++) formats.Add("yyyy-MM-dd" + sep + "HH:mm:ss." + new string('f', f) + suffix);
            }
            return formats.ToArray();
        }

        private static string[] BuildOffsetFormats()
        {
            var formats = new System.Collections.Generic.List<string>();
            formats.AddRange(BuildDateTimeFormats(" zzz"));
            formats.AddRange(BuildDateTimeFormats("zzz"));
            return formats.ToArray();
        }
    }
}
