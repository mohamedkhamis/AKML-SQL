using System.Text;
using Xunit;

namespace AkmlSql.Installer.Tests;

public sealed class TeamSummaryTests
{
    private static string Web => File.ReadAllText(HostingTestTools.Script("web-installer.iss"));

    private static (int ExitCode, string Output) RunStateScript(params string[] arguments) =>
        HostingTestTools.Run(
            Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe"),
            new[] { "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File",
                    HostingTestTools.Script("web-team-state.ps1") }.Concat(arguments).ToArray());

    private static string NewWork()
    {
        var work = Path.Combine(Path.GetTempPath(), "akml-team-state-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(work);
        return work;
    }

    /// <summary>
    /// A stand-in for AkmlSql.Engine.exe: it records its arguments and prints <paramref name="lines"/>. It is a batch file, so
    /// its own folder stays free of spaces (cmd.exe mishandles a quoted program path followed by a quoted argument); the real
    /// engine under a path with spaces was checked by hand.
    /// </summary>
    private static string StandInEngine(string work, int exitCode, params string[] lines)
    {
        var path = Path.Combine(work, "engine.cmd");
        File.WriteAllText(path, "@echo off\r\n>\"%~dp0args.txt\" echo %*\r\n" +
            string.Concat(lines.Select(line => line + "\r\n")) + "exit /b " + exitCode + "\r\n");
        return path;
    }

    [Fact]
    public void The_summary_explains_setup_and_uninstall_always_keeps_the_team_store()
    {
        var source = Web;
        Assert.Contains("Team mode: off. Turn it on from Settings", source);
        Assert.Contains("Team store kept as machine data:", source);
        Assert.DoesNotContain("DelTree(State,", source);
        Assert.DoesNotContain("Delete AKML SQL Web data", source);
    }

    /// <summary>
    /// Review R30: team.db exists on a classic install as soon as Saved queries was used, so the line follows the Team state
    /// (on, off after an earlier use, never) and claims nothing when setup could not read it.
    /// </summary>
    [Fact]
    public void The_team_line_follows_the_team_state_and_claims_nothing_when_it_was_not_read()
    {
        var lines = WebHostingProbeTests.ProbeThinCode("Web_TeamSummaryLine('on')", "Web_TeamSummaryLine('off')",
            "Web_TeamSummaryLine('never')", "Web_TeamSummaryLine('unknown')", "Web_TeamSummaryLine('')");
        Assert.Equal("Team mode: on. The Team store was kept. Manage it from Settings or Administration in the browser.", lines[0]);
        Assert.Equal("Team mode: off. The Team store from its earlier use was kept. Turn it on again from Settings › Team mode in a browser on this computer, or with AkmlSql.Engine.exe team on.", lines[1]);
        Assert.Equal("Team mode: off. Turn it on from Settings › Team mode in a browser on this computer, or with AkmlSql.Engine.exe team on.", lines[2]);
        Assert.Equal("Team mode: setup could not read its state. See Settings › Team mode in the browser, or run AkmlSql.Engine.exe team status.", lines[3]);
        Assert.Equal(lines[3], lines[4]);
    }

    [Fact]
    public void Setup_takes_the_state_from_the_engine_and_not_from_the_presence_of_team_db()
    {
        var source = Web;
        Assert.DoesNotContain(@"\team\team.db", source);
        Assert.Contains("Summary.Add(Web_TeamSummaryLine(Web_ReadTeamState(State)));", source);
        Assert.Matches("Source: \"web-team-state\\.ps1\"; DestDir: \"\\{app\\}\\\\Support\";[^\r\n]*Components: web", source);
        Assert.Contains("Web_Support('web-team-state.ps1', '-EnginePath \"' + ExpandConstant('{app}\\Engine\\AkmlSql.Engine.exe')", source);
        Assert.Contains("-ConfigPath \"' + StateDir + '\\config.json\"", source);
    }

    [Theory]
    [InlineData("State: on\r\nStore: C:\\ProgramData\\AKML SQL Web\\team\r\nOwner: khamis\r\nUsers: 3", "on")]
    [InlineData("State: off\nStore: C:\\x\\team\nOwner: khamis", "off")]
    [InlineData("State: never\r\nStore: C:\\x\\team\r\nTeam mode has never been turned on.", "never")]
    [InlineData("State: never\r\nStore: C:\\x\\team\r\nOwner: (not set up)\r\nUsers: 0", "never")]
    [InlineData("", "unknown")]
    [InlineData("Run this from an elevated command prompt on the AKML server.", "unknown")]
    [InlineData("State: paused", "unknown")]
    [InlineData("Owner: State: on", "unknown")]
    public void The_state_is_the_state_line_of_team_status(string status, string expected)
    {
        var encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(status));
        Assert.Equal(expected, HostingTestTools.DotSource("web-team-state.ps1",
            $"Get-TeamStateToken -StatusText ([Text.Encoding]::Unicode.GetString([Convert]::FromBase64String('{encoded}')))"));
    }

    [Theory]
    [InlineData("on")]
    [InlineData("off")]
    [InlineData("never")]
    public void The_script_runs_team_status_on_the_given_config_and_leaves_the_state(string state)
    {
        var work = NewWork();
        try
        {
            var engine = StandInEngine(work, 0, "echo State: " + state, "echo Store: C:\\somewhere\\team");
            // As installed, the config is under a folder with spaces ("AKML SQL Web" in ProgramData).
            var config = Path.Combine(Directory.CreateDirectory(Path.Combine(work, "AKML SQL Web")).FullName, "config.json");
            var result = RunStateScript("-EnginePath", engine, "-ConfigPath", config, "-OutPath", Path.Combine(work, "team-state.txt"));
            Assert.True(result.ExitCode == 0, result.Output);
            Assert.Equal(state, File.ReadAllText(Path.Combine(work, "team-state.txt")));
            // Always --config, and the whole path: without it, or with a broken one, the tool reads another store.
            Assert.Equal($"team status --config \"{config}\"", File.ReadAllText(Path.Combine(work, "args.txt")).Trim());
        }
        finally { Directory.Delete(work, recursive: true); }
    }

    [Fact]
    public void A_state_that_cannot_be_read_is_unknown_and_never_stops_setup()
    {
        var work = NewWork();
        try
        {
            var outPath = Path.Combine(work, "team-state.txt");
            var config = Path.Combine(work, "config.json");

            // No engine at that path.
            var result = RunStateScript("-EnginePath", Path.Combine(work, "missing.exe"), "-ConfigPath", config, "-OutPath", outPath);
            Assert.True(result.ExitCode == 0, result.Output);
            Assert.Equal("unknown", File.ReadAllText(outPath));

            // The tool refused (exit code 5 is "not elevated"), whatever it printed.
            var engine = StandInEngine(work, 5, "echo State: on");
            result = RunStateScript("-EnginePath", engine, "-ConfigPath", config, "-OutPath", outPath);
            Assert.True(result.ExitCode == 0, result.Output);
            Assert.Equal("unknown", File.ReadAllText(outPath));

            // No config: the tool is not run at all.
            File.Delete(Path.Combine(work, "args.txt"));
            engine = StandInEngine(work, 0, "echo State: on");
            result = RunStateScript("-EnginePath", engine, "-OutPath", outPath);
            Assert.True(result.ExitCode == 0, result.Output);
            Assert.Equal("unknown", File.ReadAllText(outPath));
            Assert.False(File.Exists(Path.Combine(work, "args.txt")));

            // A tool that does not answer in time.
            engine = StandInEngine(work, 0, "ping -n 4 127.0.0.1 >nul", "echo State: on");
            result = RunStateScript("-EnginePath", engine, "-ConfigPath", config, "-OutPath", outPath, "-TimeoutSeconds", "1");
            Assert.True(result.ExitCode == 0, result.Output);
            Assert.Equal("unknown", File.ReadAllText(outPath));
        }
        finally { DeleteWhenReleased(work); }
    }

    private static void DeleteWhenReleased(string work)
    {
        // The stand-in that was left to time out may still be finishing its last lines.
        for (var attempt = 0; ; attempt++)
        {
            try { Directory.Delete(work, recursive: true); return; }
            catch (IOException) when (attempt < 20) { Thread.Sleep(500); }
            catch (UnauthorizedAccessException) when (attempt < 20) { Thread.Sleep(500); }
        }
    }
}
