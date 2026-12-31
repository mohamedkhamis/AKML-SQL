using AkmlSql.E2E.Tests.Analyzer;
using AkmlSql.E2E.Tests.Infrastructure;
using Xunit;

namespace AkmlSql.E2E.Tests.Engine;

[Trait("Category", "PublishedCli")]
[Collection(PublishedCliCollection.Name)]
public sealed class PublishedEngineTeamVerbTests
{
    [Fact]
    public async Task The_published_engine_runs_team_status_against_a_fresh_explicit_config()
    {
        var root = Directory.CreateTempSubdirectory("akml-published-team-").FullName;
        try
        {
            var repo = new DirectoryInfo(AppContext.BaseDirectory);
            while (repo != null && !File.Exists(Path.Combine(repo.FullName, "AKML-SQL.slnx"))) repo = repo.Parent;
            Assert.NotNull(repo);
            var publish = Path.Combine(root, "publish");
            var built = await CliRunner.RunAsync("dotnet", new[] { "publish", Path.Combine(repo!.FullName, "src", "AkmlSql.Engine", "AkmlSql.Engine.csproj"), "-c", "Release", "-r", "win-x64", "-o", publish, "--nologo", "-v", "q", "-nr:false" }, timeoutMs: 900000);
            Assert.True(built.ExitCode == 0, built.AllOutput);
            var config = Path.Combine(root, "state", "config.json"); Directory.CreateDirectory(Path.GetDirectoryName(config)!); File.WriteAllText(config, "{}");
            var result = await CliRunner.RunAsync(Path.Combine(publish, "AkmlSql.Engine.exe"), new[] { "team", "status", "--config", config }, timeoutMs: 60000,
                environment: new Dictionary<string,string> { ["AKML_APP_DATA_ROOT"] = Path.Combine(root, "appdata") });
            Assert.Equal(0, result.ExitCode); Assert.Contains("State: never", result.Stdout);
            Assert.False(Directory.Exists(Path.Combine(root, "state", "team")));
        }
        finally { Directory.Delete(root, recursive: true); }
    }
}
