namespace AkmlSql.Web.E2E.Tests.Harness;

/// <summary>Opt-in installed binaries, still using the sandbox's private config, keys and browser contexts.</summary>
internal static class InstalledTestRoot
{
    public static string? Current
    {
        get
        {
            var root = Environment.GetEnvironmentVariable("AKML_E2E_INSTALLED_ROOT");
            if (string.IsNullOrWhiteSpace(root)) return null;
            if (!Path.IsPathFullyQualified(root)) throw new InvalidOperationException("AKML_E2E_INSTALLED_ROOT must be absolute.");
            root = Path.GetFullPath(root);
            if (!File.Exists(Path.Combine(root, "Engine", "AkmlSql.Engine.exe")) || !File.Exists(Path.Combine(root, "Web", "index.html")))
                throw new InvalidOperationException("AKML_E2E_INSTALLED_ROOT must contain the installed Engine and Web folders.");
            return root;
        }
    }
}
