namespace AkmlSql.Web.E2E.Tests.Harness;

/// <summary>Acceptance captures may go to a private artifact folder instead of replacing committed images.</summary>
internal static class ScreenshotOutput
{
    public static string Resolve(string fallback, string group)
    {
        var root = Environment.GetEnvironmentVariable("AKML_E2E_SCREENSHOT_ROOT");
        if (string.IsNullOrWhiteSpace(root)) return fallback;
        if (!Path.IsPathFullyQualified(root)) throw new InvalidOperationException("AKML_E2E_SCREENSHOT_ROOT must be absolute.");
        return Path.Combine(Path.GetFullPath(root), group);
    }
}
