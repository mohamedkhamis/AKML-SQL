using System.Diagnostics;
using AkmlSql.Engine.Transports;
using Xunit;

namespace AkmlSql.Engine.Tests.Transports;

public sealed class StaticWebResponderCspTests
{
    [Fact]
    public void Policy_equals_only_the_two_AST_extracted_IIS_assignments()
    {
        var path = Path.Combine(TestPaths.RepoRoot, "src", "AkmlSql.Installer", "web-iis-setup.ps1").Replace("'", "''");
        var command = "$ErrorActionPreference='Stop'; $tokens=$null; $errors=$null; " +
            $"$ast=[System.Management.Automation.Language.Parser]::ParseFile('{path}',[ref]$tokens,[ref]$errors); " +
            "if($errors.Count) {throw $errors[0]}; " +
            "$assignments=@($ast.FindAll({param($n) $n -is [System.Management.Automation.Language.AssignmentStatementAst] " +
            "-and $n.Left -is [System.Management.Automation.Language.VariableExpressionAst] " +
            "-and $n.Left.VariablePath.UserPath -in @('bridgeConnectSrc','csp')},$true)); " +
            "if($assignments.Count -ne 2) {throw 'Expected exactly two CSP assignments'}; " +
            "$assignments | ForEach-Object {Invoke-Expression $_.Extent.Text}; Write-Output $csp";
        var info = new ProcessStartInfo("powershell.exe")
            { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var arg in new[] { "-NoProfile", "-NonInteractive", "-Command", command }) info.ArgumentList.Add(arg);
        using var process = Process.Start(info)!;
        var output = process.StandardOutput.ReadToEnd();
        var errors = process.StandardError.ReadToEnd();
        process.WaitForExit();
        Assert.True(process.ExitCode == 0, errors);
        Assert.Equal(StaticWebResponder.ContentSecurityPolicy, output.Trim());
    }

    /// <summary>
    /// 2026-12: the browser calls AI providers directly, so the policy must admit every agent template's endpoint and the
    /// standard ones — the provider list it had blocked Groq, OpenRouter and the rest before they left the page, and the
    /// browser only said "Could not reach the provider". Plain http stays on this computer.
    /// </summary>
    [Theory]
    [InlineData("https://api.groq.com/openai/v1/chat/completions", true)]
    [InlineData("https://api.anthropic.com/v1/messages", true)]
    [InlineData("https://generativelanguage.googleapis.com/v1beta/openai/chat/completions", true)]
    [InlineData("https://llm.internal.example:8443/v1/chat/completions", true)]   // a Custom server the user names
    [InlineData("http://localhost:8000/v1/chat/completions", true)]
    [InlineData("http://127.0.0.1:1234/v1/chat/completions", true)]
    [InlineData("http://10.0.0.5:8000/v1/chat/completions", false)]
    [InlineData("http://api.groq.com/openai/v1/chat/completions", false)]
    public void Connect_src_admits_the_ai_endpoints_the_app_allows(string url, bool admitted)
    {
        Assert.Equal(admitted, ConnectSrcAdmits(url));
    }

    [Fact]
    public void Connect_src_admits_every_agent_templates_endpoint()
    {
        foreach (var template in AkmlSql.Core.Config.AiProviderTemplates.All.Where(t => t.Endpoint.Length > 0))
            Assert.True(ConnectSrcAdmits(template.Endpoint + "/chat/completions"), $"{template.Name}: {template.Endpoint}");
    }

    /// <summary>The CSP host-source matching this policy needs: scheme-only sources, and scheme://host:* sources.</summary>
    private static bool ConnectSrcAdmits(string url)
    {
        var uri = new Uri(url);
        var directive = StaticWebResponder.ContentSecurityPolicy.Split(';').Select(d => d.Trim())
            .Single(d => d.StartsWith("connect-src ", StringComparison.Ordinal));
        foreach (var source in directive.Split(' ', StringSplitOptions.RemoveEmptyEntries).Skip(1))
        {
            if (source == uri.Scheme + ":") return true;
            if (source.EndsWith(":*", StringComparison.Ordinal)
                && string.Equals(source[..^2], uri.Scheme + "://" + uri.Host, StringComparison.OrdinalIgnoreCase)) return true;
        }
        return false;
    }

    [Fact]
    public void Every_composed_Debug_and_existing_Release_bundle_extension_has_a_contract_mapping()
    {
        var allowed = new[] { ".html", ".js", ".css", ".wasm", ".json", ".map", ".svg", ".txt", ".sql", ".pdb" };
        var web = Path.Combine(TestPaths.RepoRoot, "src", "AkmlSql.Web");
        var roots = new[] { Path.Combine(web, "wwwroot"), Path.Combine(web, "bin", "Debug", "net10.0", "wwwroot", "_framework"),
            Path.Combine(web, "bin", "Release", "net10.0", "publish", "wwwroot") };
        Assert.True(Directory.Exists(roots[1]), "Build AkmlSql.Web Debug before the extension coverage check.");
        foreach (var root in roots.Where(Directory.Exists))
        foreach (var file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
        {
            var extension = Path.GetExtension(file).ToLowerInvariant();
            if (extension is ".br" or ".gz" or ".config") continue;
            Assert.True(allowed.Contains(extension), "Unmapped bundle extension: " + file);
        }
    }
}
