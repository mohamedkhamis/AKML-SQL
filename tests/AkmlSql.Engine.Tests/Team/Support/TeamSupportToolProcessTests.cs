using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using AkmlSql.Engine.History;
using AkmlSql.Engine.Tests.Team.Content;
using Microsoft.Data.Sqlite;
using Xunit;

namespace AkmlSql.Engine.Tests.Team.Support;

/// <summary>
/// Spec 048 (storage-and-backup.md §1 and §4): the support tool as an administrator runs it — the built
/// <c>AkmlSql.Engine.exe team …</c>, in its own process, with real bytes on standard input and its own
/// <c>AKML_APP_DATA_ROOT</c> standing for the profile of whoever started it. Everything lives under one temporary folder:
/// the config, the Team store beside it and both profiles.
/// </summary>
public sealed class TeamSupportToolProcessTests : IDisposable
{
    private const string OwnerPassword = "owner violet harbor lamp";
    private const string Passphrase = "backup passphrase long";

#if DEBUG
    private const string Configuration = "Debug";
#else
    private const string Configuration = "Release";
#endif

    private static readonly string Exe = Path.Combine(TestPaths.RepoRoot, "src", "AkmlSql.Engine", "bin", Configuration, "net10.0", "win-x64",
        "AkmlSql.Engine.exe");

    private readonly string _root = Directory.CreateTempSubdirectory("akml-team-tool-").FullName;
    private readonly string _config;
    private readonly int _port = FreePort();

    public TeamSupportToolProcessTests()
    {
        _config = Path.Combine(Directory.CreateDirectory(Path.Combine(_root, "state")).FullName, "engine-config.json");
        File.WriteAllText(_config, JsonSerializer.Serialize(new
        {
            configVersion = 1,
            bridge = new { enabled = true, bindAddress = "127.0.0.1", port = _port, webRoot = "", tokenStorePath = Path.Combine(_root, "state", "tokens.json"), tokenTtlDays = 1 },
        }));
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        try { Directory.Delete(_root, recursive: true); } catch { /* best effort */ }
    }

    private string TeamFolder => Path.Combine(_root, "state", "team");

    // --- finding C1 -------------------------------------------------------------------------------------

    [Fact]
    public async Task A_utf8_preamble_on_redirected_standard_input_is_not_part_of_the_owners_password()
    {
        var administrator = NewProfile("administrator");
        // What PowerShell 5.1 sends under a UTF-8 console, and what a "UTF-8 with BOM" file holds: EF BB BF, then the lines.
        var withPreamble = new byte[] { 0xEF, 0xBB, 0xBF }.Concat(Encoding.UTF8.GetBytes($"{OwnerPassword}\n{Passphrase}\n")).ToArray();
        await ExpectAsync(0, await RunToolAsync(administrator, withPreamble, "on", "--owner", "khamis"));
        await ExpectAsync(0, await RunToolAsync(administrator, null, "off", "--yes"));

        // Turning on again checks the owner's password: the one typed, without the mark.
        var again = await RunToolAsync(administrator, Encoding.UTF8.GetBytes(OwnerPassword + "\n"), "on");

        await ExpectAsync(0, again);
    }

    [Fact]
    public async Task Redirected_standard_input_that_is_not_utf8_is_refused_and_changes_nothing()
    {
        var administrator = NewProfile("administrator");
        // "pässwort …" as cmd.exe pipes it under code page 850: 0x84 is not UTF-8.
        var oem = Encoding.ASCII.GetBytes("p").Append((byte)0x84).Concat(Encoding.ASCII.GetBytes($"sswort violet harbor\n{Passphrase}\n")).ToArray();

        var result = await RunToolAsync(administrator, oem, "on", "--owner", "khamis");

        Assert.Equal(1, result.ExitCode);
        Assert.Contains("UTF-8", result.Error, StringComparison.Ordinal);
        Assert.False(File.Exists(Path.Combine(TeamFolder, "team.db")));
    }

    [Fact]
    public async Task Utf16_without_a_mark_on_redirected_standard_input_is_refused_and_changes_nothing()
    {
        var administrator = NewProfile("administrator");
        // What `cmd /u` pipes: no mark, and bytes that are all valid UTF-8 — every other one is 0.
        var utf16 = Encoding.Unicode.GetBytes($"{OwnerPassword}\n{Passphrase}\n");

        var result = await RunToolAsync(administrator, utf16, "on", "--owner", "khamis");

        Assert.Equal(1, result.ExitCode);
        Assert.Contains("UTF-8", result.Error, StringComparison.Ordinal);
        Assert.False(File.Exists(Path.Combine(TeamFolder, "team.db")));
    }

    [Fact]
    public async Task A_word_that_is_not_a_verb_prints_the_usage_and_creates_nothing()
    {
        var result = await RunToolAsync(NewProfile("administrator"), null, "help");

        Assert.Equal(1, result.ExitCode);
        Assert.Contains("team status", result.Error, StringComparison.Ordinal);
        Assert.False(Directory.Exists(TeamFolder));
    }

    // --- review R02 -------------------------------------------------------------------------------------

    [Fact]
    public async Task The_tool_copies_nothing_of_its_own_profile_and_the_engine_then_copies_its_own_once()
    {
        var administrator = NewProfile("administrator");
        var engineAccount = NewProfile("engine");
        await SeedAsync(administrator, "admin");
        await SeedAsync(engineAccount, "engine");

        await ExpectAsync(0, await RunToolAsync(administrator, Encoding.UTF8.GetBytes($"{OwnerPassword}\n{Passphrase}\n"), "on", "--owner", "khamis"));
        await ExpectAsync(0, await RunToolAsync(administrator, null, "status"));

        Assert.Empty(ActivationRows());
        Assert.Empty(HistoryTexts());
        Assert.False(Directory.Exists(Path.Combine(TeamFolder, "users", "owner")));

        // The engine that hosts the store, under its own account, finishes the activation when it starts.
        using (var engine = StartEngine(engineAccount))
        {
            try
            {
                await WaitForAsync(() => ActivationRows().Length == 2, engine);
            }
            finally
            {
                engine.Kill(entireProcessTree: true);
                await engine.WaitForExitAsync();
            }
        }

        Assert.Equal(new[] { "activation:copy-classic-content", "activation:copy-classic-history" }, ActivationRows());
        Assert.Equal(new[] { "SELECT 'history of the engine account'" }, HistoryTexts());
        Assert.Equal(new[] { "engine.akmlstyle" }, Names(Path.Combine(TeamFolder, "users", "owner", "styles")));
        Assert.Equal(new[] { "engine.akmlsnippet" }, Names(Path.Combine(TeamFolder, "users", "owner", "snippets")));
    }

    // --- helpers ---------------------------------------------------------------------------------------

    /// <summary>An <c>AKML_APP_DATA_ROOT</c>: one Windows account's <c>%AppData%</c>, with AKML's folder in it.</summary>
    private string NewProfile(string name)
    {
        var profile = Directory.CreateDirectory(Path.Combine(_root, "profile-" + name)).FullName;
        var appData = Directory.CreateDirectory(Path.Combine(profile, "AKML SQL")).FullName;
        File.WriteAllText(Path.Combine(appData, "config.json"), "{\"telemetryEnabled\":false}");
        return profile;
    }

    private static async Task SeedAsync(string profile, string name)
    {
        var appData = Path.Combine(profile, "AKML SQL");
        var classic = new HistoryDatabase(Path.Combine(appData, "history", "sqlhistory.db"));
        await classic.InitializeAsync();
        await classic.InsertEntryAsync($"SELECT 'history of the {name} account'", false, "srv", "db", null, 1, 1, 0, null, null, null, sessionKey: "tab-" + name);
        SqliteConnection.ClearAllPools();
        var styles = Directory.CreateDirectory(Path.Combine(appData, "profiles")).FullName;
        File.WriteAllText(Path.Combine(styles, name + ".akmlstyle"), UserContentTests.Style(name));
        var snippets = Directory.CreateDirectory(Path.Combine(appData, "snippets", "personal")).FullName;
        File.WriteAllText(Path.Combine(snippets, name + ".akmlsnippet"), UserContentTests.Snippet(name, name));
    }

    private async Task<(int ExitCode, string Output, string Error)> RunToolAsync(string profile, byte[]? stdin, params string[] args)
    {
        Assert.True(File.Exists(Exe), "Build the engine first: " + Exe);
        var info = new ProcessStartInfo(Exe)
        {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
        };
        info.ArgumentList.Add("team");
        foreach (var arg in args) info.ArgumentList.Add(arg);
        info.ArgumentList.Add("--config");
        info.ArgumentList.Add(_config);
        info.Environment["AKML_APP_DATA_ROOT"] = profile;
        using var process = Process.Start(info)!;
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        // The raw bytes: Process.StandardInput's writer would choose its own encoding and preamble.
        if (stdin != null) await process.StandardInput.BaseStream.WriteAsync(stdin);
        process.StandardInput.Close();
        try
        {
            await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(90));
        }
        finally
        {
            if (!process.HasExited) { process.Kill(entireProcessTree: true); await process.WaitForExitAsync(); }
        }
        return (process.ExitCode, await output, await error);
    }

    private static Task ExpectAsync(int code, (int ExitCode, string Output, string Error) result)
    {
        Assert.True(result.ExitCode == code, $"exit {result.ExitCode}: {result.Output} {result.Error}");
        return Task.CompletedTask;
    }

    private Process StartEngine(string profile)
    {
        var info = new ProcessStartInfo(Exe)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
        };
        foreach (var arg in new[] { "--web", "--config", _config }) info.ArgumentList.Add(arg);
        info.Environment["AKML_APP_DATA_ROOT"] = profile;
        var process = Process.Start(info)!;
        // Drained, or the engine blocks on a full pipe.
        _ = process.StandardOutput.ReadToEndAsync();
        _ = process.StandardError.ReadToEndAsync();
        return process;
    }

    private static async Task WaitForAsync(Func<bool> condition, Process engine)
    {
        var until = DateTime.UtcNow + TimeSpan.FromSeconds(90);
        while (DateTime.UtcNow < until && !engine.HasExited && !condition()) await Task.Delay(250);
        Assert.True(condition(), engine.HasExited ? $"The engine exited with code {engine.ExitCode}." : "The engine did not finish the activation in 90 s.");
    }

    private string[] ActivationRows() => Read(Path.Combine(TeamFolder, "team.db"), "SELECT key FROM metadata WHERE key LIKE 'activation:%' ORDER BY key");

    private string[] HistoryTexts() => Read(Path.Combine(TeamFolder, "history.db"), "SELECT sql_text FROM history WHERE user_id = 'owner' ORDER BY id");

    private static string[] Read(string database, string sql)
    {
        if (!File.Exists(database)) return Array.Empty<string>();
        using var conn = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = database, Pooling = false }.ToString());
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        using var reader = cmd.ExecuteReader();
        var values = new List<string>();
        while (reader.Read()) values.Add(reader.GetString(0));
        return values.ToArray();
    }

    private static string[] Names(string folder) => Directory.Exists(folder)
        ? Directory.GetFiles(folder).Select(f => Path.GetFileName(f)).OrderBy(n => n, StringComparer.Ordinal).ToArray()
        : Array.Empty<string>();

    private static int FreePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }
}
