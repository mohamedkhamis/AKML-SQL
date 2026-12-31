using AkmlSql.Core.Text;
using Xunit;

namespace AkmlSql.Core.Tests.Text;

/// <summary>
/// Spec 041 (T035, research R8) — the engine replaces a very large text or binary cell with an
/// in-band indicator (<c>[text N chars]</c> / <c>[binary N bytes]</c>, emitted only by
/// <c>ResultSetReader.EncodeCell</c>). The grid must recognise exactly those forms so it can say
/// the value was cut by the engine, copy it verbatim and count it — and must never mistake an
/// ordinary value for one.
/// </summary>
public class EngineCutIndicatorTests
{
    [Fact]
    public void Text_indicator_is_recognised_with_its_size()
    {
        Assert.True(EngineCutIndicator.TryParse("[text 123 chars]", out var kind, out var size));
        Assert.Equal(EngineCutKind.Text, kind);
        Assert.Equal(123, size);
    }

    [Fact]
    public void Binary_indicator_is_recognised_with_its_size()
    {
        Assert.True(EngineCutIndicator.TryParse("[binary 9 bytes]", out var kind, out var size));
        Assert.Equal(EngineCutKind.Binary, kind);
        Assert.Equal(9, size);
    }

    [Fact]
    public void Large_sizes_fit()
    {
        Assert.True(EngineCutIndicator.TryParse("[text 5000000000 chars]", out _, out var size));
        Assert.Equal(5_000_000_000L, size);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("hello")]
    [InlineData("[text 12 chars] and more")]
    [InlineData("x[text 12 chars]")]
    [InlineData("[text 12 chars")]
    [InlineData("[text  12 chars]")]
    [InlineData("[ text 12 chars]")]
    [InlineData("[TEXT 12 CHARS]")]
    [InlineData("[text 12 bytes]")]
    [InlineData("[binary 12 chars]")]
    [InlineData("[text -1 chars]")]
    [InlineData("[text 1.5 chars]")]
    [InlineData("[binary bytes]")]
    public void Anything_else_is_not_an_indicator(string? value)
    {
        Assert.False(EngineCutIndicator.TryParse(value, out var kind, out var size));
        Assert.Equal(EngineCutKind.None, kind);
        Assert.Equal(0, size);
        Assert.False(EngineCutIndicator.IsIndicator(value));
    }

    [Fact]
    public void IsIndicator_matches_TryParse()
    {
        Assert.True(EngineCutIndicator.IsIndicator("[text 70000 chars]"));
        Assert.True(EngineCutIndicator.IsIndicator("[binary 70000 bytes]"));
    }

    /// <summary>UI test 2026-12-29, GR-4: a stored text that reads like a size was taken for one, whatever its column could hold.</summary>
    [Theory]
    [InlineData("[text 70000 chars]", "nvarchar(max)", true)]
    [InlineData("[text 70000 chars]", "varchar(max)", true)]
    [InlineData("[text 70000 chars]", "ntext", true)]
    [InlineData("[text 70000 chars]", "xml", true)]
    [InlineData("[text 70000 chars]", "text", true)]
    [InlineData("[text 70000 chars]", "nvarchar", true)]                       // an older engine names no length
    [InlineData("[text 70000 chars]", "", true)]
    [InlineData("[text 70000 chars]", "character varying(100000)", true)]
    [InlineData("[text 70000 chars]", "character varying", true)]
    [InlineData("[text 70000 chars]", "text[]", true)]
    [InlineData("[binary 70000 bytes]", "varbinary(max)", true)]
    [InlineData("[binary 70000 bytes]", "image", true)]
    [InlineData("[text 65536 chars]", "nvarchar(max)", false)]                 // sent whole
    [InlineData("[text 70000 chars]", "nvarchar(50)", false)]
    [InlineData("[text 70000 chars]", "varchar(8000)", false)]
    [InlineData("[text 70000 chars]", "sql_variant", false)]
    [InlineData("[text 70000 chars]", "character varying(50)", false)]
    [InlineData("[binary 70000 bytes]", "nvarchar(max)", false)]
    [InlineData("[text 70000 chars]!", "nvarchar(max)", false)]
    [InlineData(null, "nvarchar(max)", false)]
    public void A_size_counts_only_where_a_value_that_long_fits(string? value, string type, bool expected) =>
        Assert.Equal(expected, EngineCutIndicator.IsOnlyTheSize(value, SqlTypeName.Parse(type)));
}
