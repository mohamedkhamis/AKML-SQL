using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;

namespace AkmlSql.Web.E2E.Tests.Harness;

/// <summary>
/// Spec 041 (T005, research R70) — the Debug engine of THIS working tree, started with the WebSocket
/// bridge on a free loopback port and an app-data root of its own (<c>AKML_APP_DATA_ROOT</c>), so a test
/// never touches the installed engine service or the user's styles and history. Loopback pairing needs
/// no PIN. The same recipe <see cref="FormatStylesSharedEngineTests"/> and <c>SqlServerAliasWebTests</c>
/// use, shared for the spec 041 suites.
/// </summary>
public sealed class SandboxEngine : IAsyncDisposable
{
    private SandboxEngine(Process process, string root, int port, string exe, string config, bool remote)
    {
        Process = process;
        Root = root;
        Port = port;
        _exe = exe;
        _config = config;
        _remote = remote;
    }

    private readonly string _exe;
    private readonly string _config;
    private readonly bool _remote;

    /// <summary>Spec 048: the engine's <c>--config</c> path; the Team store sits beside it (<c>{Root}\team</c>).</summary>
    public string ConfigPath => _config;

    public Process Process { get; private set; }

    /// <summary>The engine's private app-data root (deleted on dispose).</summary>
    public string Root { get; }

    /// <summary>The bridge port to pair with on 127.0.0.1.</summary>
    public int Port { get; }

    /// <param name="postgreSqlEnabled">
    /// Spec 042 (FR-093): false writes <c>"postgreSql": { "enabled": false }</c> into the engine's own config.json first, so the engine
    /// neither advertises <c>dialect.postgresql.v1</c> nor registers a PostgreSQL handler - an engine as it was before the feature.
    /// </param>
    /// <param name="remote">Spec 048 (research R23): every browser counts as remote (<c>AKML_TEST_PEERS_ARE_REMOTE=1</c>), as one on
    /// another computer would — it may not turn Team mode on or off.</param>
    public static Task<SandboxEngine> StartAsync(bool postgreSqlEnabled = true, string? webRoot = null, bool remote = false) =>
        StartCoreAsync(postgreSqlEnabled, webRoot, remote, beforeLaunch: null);

    /// <summary>
    /// Spec 048 (T049): a sandbox engine with Team mode already on — the support tool (<c>team on</c>) is run against the
    /// sandbox config first, with the owner's password and the backup passphrase on standard input, then the engine starts.
    /// </summary>
    public static Task<SandboxEngine> StartTeamAsync(string owner, string password, string passphrase, bool remote = false, string? webRoot = null) =>
        StartCoreAsync(true, webRoot, remote, async (exe, config, root) =>
        {
            var (code, output, error) = await RunToolAsync(exe, config, root, $"{password}\n{passphrase}\n", "on", "--owner", owner);
            if (code != 0) throw new InvalidOperationException($"team on exited {code}: {output} {error}");
        });

    /// <summary>Spec 048 (V10): runs <c>AkmlSql.Engine.exe team &lt;args&gt; --config &lt;sandbox config&gt;</c>.</summary>
    public Task<(int ExitCode, string Output, string Error)> RunTeamToolAsync(string? stdin, params string[] args) =>
        RunToolAsync(_exe, _config, Root, stdin, args);

    private static async Task<(int ExitCode, string Output, string Error)> RunToolAsync(string exe, string config, string root, string? stdin, params string[] args)
    {
        var psi = new ProcessStartInfo(exe)
        {
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            WorkingDirectory = Path.GetDirectoryName(exe)!,
        };
        psi.ArgumentList.Add("team");
        foreach (var arg in args) psi.ArgumentList.Add(arg);
        psi.ArgumentList.Add("--config");
        psi.ArgumentList.Add(config);
        psi.Environment["AKML_APP_DATA_ROOT"] = root;
        using var process = Process.Start(psi) ?? throw new InvalidOperationException("The support tool did not start.");
        if (stdin != null) await process.StandardInput.WriteAsync(stdin);
        process.StandardInput.Close();
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        await process.WaitForExitAsync(timeout.Token);
        return (process.ExitCode, await output, await error);
    }

    private static async Task<SandboxEngine> StartCoreAsync(bool postgreSqlEnabled, string? webRoot, bool remote,
        Func<string, string, string, Task>? beforeLaunch)
    {
        var exe = InstalledTestRoot.Current is { } installed
            ? Path.Combine(installed, "Engine", "AkmlSql.Engine.exe")
            : Path.Combine(RepoRoot(), "src", "AkmlSql.Engine", "bin", "Debug", "net10.0", "win-x64", "AkmlSql.Engine.exe");
        if (!File.Exists(exe)) throw new Xunit.SkipException($"Build the engine first (Debug): {exe}");

        var root = Directory.CreateTempSubdirectory("akml-e2e-engine-").FullName;
        if (InstalledTestRoot.Current is { } installedRoot)
        {
            // The engine rewrites its sibling Web manifest. Stage its installed bytes so a Team sandbox cannot
            // change discovery state for the real IIS/files-only installation.
            var staged = Path.Combine(root, "Engine");
            CopyInstalledEngine(Path.Combine(installedRoot, "Engine"), staged);
            exe = Path.Combine(staged, "AkmlSql.Engine.exe");
        }
        var appData = Directory.CreateDirectory(Path.Combine(root, "AKML SQL")).FullName;
        File.WriteAllText(Path.Combine(appData, "config.json"), JsonSerializer.Serialize(new
        {
            telemetryEnabled = false,
            postgreSql = new { enabled = postgreSqlEnabled },
        }));
        var port = FreePort();
        var config = Path.Combine(root, "engine-config.json");
        File.WriteAllText(config, JsonSerializer.Serialize(new
        {
            configVersion = 1,
            bridge = new { enabled = true, bindAddress = "127.0.0.1", port, webRoot = webRoot ?? "", tokenStorePath = Path.Combine(root, "tokens.json"), tokenTtlDays = 1 },
        }));

        if (beforeLaunch != null) await beforeLaunch(exe, config, root);
        var engine = new SandboxEngine(Launch(exe, config, root, remote), root, port, exe, config, remote);
        try
        {
            await engine.WaitListeningAsync();
            return engine;
        }
        catch
        {
            await engine.DisposeAsync();
            throw;
        }
    }

    /// <summary>
    /// Spec 043 (review of US1): stop the engine and start it again on the same port, app-data root and token store, as a service
    /// restart does. The engine forgets every session; a paired browser reconnects without pairing again.
    /// </summary>
    public async Task RestartAsync()
    {
        await StopAsync();
        Process.Dispose();
        Process = Launch(_exe, _config, Root, _remote);
        await WaitListeningAsync();
    }

    private static void CopyInstalledEngine(string source, string destination)
    {
        Directory.CreateDirectory(destination);
        foreach (var file in Directory.EnumerateFiles(source)) File.Copy(file, Path.Combine(destination, Path.GetFileName(file)));
        foreach (var child in Directory.EnumerateDirectories(source)) CopyInstalledEngine(child, Path.Combine(destination, Path.GetFileName(child)));
    }

    /// <summary>Stops this sandbox process before an offline restore; never controls the installed service.</summary>
    public async Task StopAsync()
    {
        if (!Process.HasExited) Process.Kill(entireProcessTree: true);
        await Process.WaitForExitAsync();
    }

    private static Process Launch(string exe, string config, string root, bool remote)
    {
        var psi = new ProcessStartInfo(exe, $"--web --config \"{config}\"")
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            WorkingDirectory = Path.GetDirectoryName(exe)!,
        };
        psi.Environment["AKML_APP_DATA_ROOT"] = root;
        if (remote) psi.Environment["AKML_TEST_PEERS_ARE_REMOTE"] = "1";
        var process = Process.Start(psi) ?? throw new InvalidOperationException("Engine did not start.");
        // Drain the pipes so a chatty engine can never block on a full stdout buffer.
        process.OutputDataReceived += (_, _) => { };
        process.ErrorDataReceived += (_, _) => { };
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        return process;
    }

    private async Task WaitListeningAsync()
    {
        var deadline = DateTime.UtcNow.AddSeconds(60);
        while (DateTime.UtcNow < deadline)
        {
            if (Process.HasExited) throw new InvalidOperationException($"Engine exited with code {Process.ExitCode}.");
            try
            {
                using var client = new TcpClient();
                await client.ConnectAsync(IPAddress.Loopback, Port);
                return;
            }
            catch (SocketException) { await Task.Delay(300); }
        }
        throw new TimeoutException("Engine bridge did not start listening.");
    }

    /// <summary>True when a default SQL Server instance answers on localhost:1433.</summary>
    public static async Task<bool> LocalSqlServerAnswersAsync()
    {
        try
        {
            using var client = new TcpClient();
            var connect = client.ConnectAsync(IPAddress.Loopback, 1433);
            var done = await Task.WhenAny(connect, Task.Delay(2_000));
            return done == connect && client.Connected;
        }
        catch (SocketException) { return false; }
    }

    internal static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "AKML-SQL.slnx"))) dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("Repo root (AKML-SQL.slnx) not found.");
    }

    private static int FreePort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    public async ValueTask DisposeAsync()
    {
        try { if (!Process.HasExited) Process.Kill(entireProcessTree: true); } catch { /* already gone */ }
        try { await Process.WaitForExitAsync(); } catch { /* ignore */ }
        Process.Dispose();
        try { Directory.Delete(Root, recursive: true); } catch { /* files still locked: leave the temp folder */ }
    }
}
