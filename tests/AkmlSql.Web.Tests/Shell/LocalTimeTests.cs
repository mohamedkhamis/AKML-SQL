using System.Text.RegularExpressions;
using AkmlSql.Web.Services;
using Xunit;

namespace AkmlSql.Web.Tests.Shell;

/// <summary>UI test 2026-12-29 (VA-3): one way to write a moment on the member pages, year first, in the reader's zone.</summary>
public sealed class LocalTimeTests
{
    private static readonly DateTimeOffset At = new(2026, 12, 3, 21, 5, 7, TimeSpan.Zero);

    [Fact]
    public void A_moment_is_written_in_the_given_zone_year_first()
    {
        var tokyo = TimeZoneInfo.CreateCustomTimeZone("t", TimeSpan.FromHours(9), "t", "t");
        Assert.Equal("2026-12-04 06:05", LocalTime.Write(At, "yyyy-MM-dd HH:mm", "", tokyo));
        Assert.Equal("2026-12-03 21:05", LocalTime.Write(At.ToOffset(TimeSpan.FromHours(-5)), "yyyy-MM-dd HH:mm", "", TimeZoneInfo.Utc));
    }

    [Fact]
    public void The_helpers_use_this_computers_zone()
    {
        var local = At.ToLocalTime().DateTime;
        Assert.Equal($"{local.Year:0000}-{local.Month:00}-{local.Day:00} {local.Hour:00}:{local.Minute:00}", LocalTime.Stamp(At));
        Assert.Equal(LocalTime.Stamp(At) + ":07", LocalTime.Seconds(At));
        Assert.Equal(LocalTime.Stamp(At)[..10], LocalTime.Day(At));
    }

    [Fact]
    public void Nothing_is_written_for_no_moment()
    {
        Assert.Equal("", LocalTime.Stamp(null));
        Assert.Equal("Never", LocalTime.Stamp(null, "Never"));
    }

    /// <summary>The culture formats ("g", "d", …) and month names: with the invariant culture they are month first for everybody.</summary>
    [Fact]
    public void No_page_writes_a_date_in_a_culture_format()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root != null && !Directory.Exists(Path.Combine(root.FullName, "src", "AkmlSql.Web"))) root = root.Parent;
        Assert.NotNull(root);
        var web = Path.Combine(root!.FullName, "src", "AkmlSql.Web");
        var culture = new Regex(@"ToString\(\s*""([dDfFgGmMtTyY]|[^""]*MMM[^""]*)""", RegexOptions.CultureInvariant);

        var found = new List<string>();
        foreach (var file in Directory.EnumerateFiles(web, "*.*", SearchOption.AllDirectories))
        {
            if (!file.EndsWith(".razor", StringComparison.Ordinal) && !file.EndsWith(".cs", StringComparison.Ordinal)) continue;
            var relative = Path.GetRelativePath(web, file);
            if (relative.StartsWith("obj", StringComparison.Ordinal) || relative.StartsWith("bin", StringComparison.Ordinal)) continue;
            var lines = File.ReadAllLines(file);
            for (var i = 0; i < lines.Length; i++)
                if (!lines[i].TrimStart().StartsWith("//", StringComparison.Ordinal) && culture.IsMatch(lines[i])) found.Add($"{relative}:{i + 1}: {lines[i].Trim()}");
        }
        Assert.True(found.Count == 0, "Use LocalTime (or AdminTime in Administration):\n" + string.Join("\n", found));
    }
}
