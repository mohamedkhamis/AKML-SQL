using Xunit;

namespace AkmlSql.Installer.Tests;

public sealed class TeamSummaryTests
{
    [Fact]
    public void The_summary_explains_setup_and_uninstall_always_keeps_the_team_store()
    {
        var source = File.ReadAllText(HostingTestTools.Script("web-installer.iss"));
        Assert.Contains("Team mode: off. Turn it on from Settings", source);
        Assert.Contains("Team store kept as machine data:", source);
        Assert.DoesNotContain("DelTree(State,", source);
        Assert.DoesNotContain("Delete AKML SQL Web data", source);
    }
}
