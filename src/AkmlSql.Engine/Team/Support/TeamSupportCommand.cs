using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using AkmlSql.Core.Ipc.Messages;
using AkmlSql.Core.Team;
using AkmlSql.Engine.Team.Accounts;
using AkmlSql.Engine.Team.Audit;
using AkmlSql.Engine.Team.Backup;
using AkmlSql.Engine.Team.Secrets;
using Microsoft.Data.Sqlite;

namespace AkmlSql.Engine.Team.Support;

/// <summary>Spec 048 (T063): starts and stops the AkmlSqlWebEngine service. Only <c>restore</c> uses it.</summary>
public interface IServiceControl
{
    bool Exists();

    Task StopAsync(TimeSpan wait);

    Task StartAsync(TimeSpan wait);
}

/// <summary><see cref="IServiceControl"/> over <c>sc.exe</c>, waiting up to the given time for the state to change.</summary>
public sealed class ScServiceControl(string serviceName = "AkmlSqlWebEngine") : IServiceControl
{
    public bool Exists() => Sc("query " + serviceName).ExitCode == 0;

    public Task StopAsync(TimeSpan wait) => ChangeAsync("stop", "STOPPED", wait);

    public Task StartAsync(TimeSpan wait) => ChangeAsync("start", "RUNNING", wait);

    private async Task ChangeAsync(string verb, string state, TimeSpan wait)
    {
        Sc(verb + " " + serviceName);
        var until = DateTime.UtcNow + wait;
        while (DateTime.UtcNow < until)
        {
            if (Sc("query " + serviceName).Output.Contains(state, StringComparison.OrdinalIgnoreCase)) return;
            await Task.Delay(500).ConfigureAwait(false);
        }
        throw new TimeoutException($"The {serviceName} service did not reach {state} within {wait.TotalSeconds:0} s.");
    }

    private static (int ExitCode, string Output) Sc(string arguments)
    {
        using var process = Process.Start(new ProcessStartInfo("sc.exe", arguments)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        })!;
        var output = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        return (process.ExitCode, output);
    }
}

/// <summary>
/// Spec 048 (T063, storage-and-backup.md §4, research R22, FR-006): <c>AkmlSql.Engine.exe team &lt;verb&gt; [--config path]</c>,
/// the way back in when no administrator can sign in. Every verb opens the Team store, writes <c>support.{verb}</c> with the
/// Windows account that ran it and bumps <c>store_epoch</c>; a running engine applies the change at its next poll. Only
/// <c>restore</c> (the Backups phase) stops and starts the service. Secrets are read from standard input, never arguments,
/// and the one secret printed — a temporary password — is printed once and never audited.
/// </summary>
public sealed class TeamSupportCommand
{
    public const string ElevationText = "Run this from an elevated command prompt on the AKML server.";

    public const string Usage =
        "Usage:\n" +
        "  AkmlSql.Engine team status [--config <path>]\n" +
        "  AkmlSql.Engine team on --owner <name> [--display <name>] [--config <path>]   (password, then passphrase, on standard input)\n" +
        "  AkmlSql.Engine team off --yes [--config <path>]\n" +
        "  AkmlSql.Engine team reset-password --user <name> [--config <path>]\n" +
        "  AkmlSql.Engine team unlock --user <name> [--config <path>]\n" +
        "  AkmlSql.Engine team restore --file <path> [--yes] [--config <path>]   (passphrase on standard input)";

    private const string TemporaryAlphabet = "ABCDEFGHJKLMNPQRSTUVWXYZabcdefghijkmnpqrstuvwxyz23456789";

    private readonly TextReader _in;
    private readonly TextWriter _out;
    private readonly TextWriter _err;
    private readonly Func<string?, TeamServices> _open;
    private readonly IServiceControl _service;
    private readonly Func<string> _windowsAccount;
    private readonly Func<(IKeyProtector Master, IKeyProtector Backup)> _restoreProtectors;

    /// <param name="open">Opens the Team services for a <c>--config</c> path (null: the service's default).</param>
    public TeamSupportCommand(TextReader stdin, TextWriter stdout, TextWriter stderr, Func<string?, TeamServices> open,
        IServiceControl service, Func<string>? windowsAccount = null,
        Func<(IKeyProtector Master, IKeyProtector Backup)>? restoreProtectors = null)
    {
        _in = stdin;
        _out = stdout;
        _err = stderr;
        _open = open;
        _service = service;
        _windowsAccount = windowsAccount ?? (() => Environment.UserDomainName + "\\" + Environment.UserName);
        _restoreProtectors = restoreProtectors ?? (() => OperatingSystem.IsWindows()
            ? (new DpapiMachineKeyProtector(TeamSecretVault.MasterKeyEntropy), new DpapiMachineKeyProtector(BackupKeyStore.Entropy))
            : throw new PlatformNotSupportedException("The Team store protects its keys with Windows DPAPI."));
    }

    /// <summary>The engine's tool: the real store (the service's config by default), DPAPI and <c>sc.exe</c>.</summary>
    public static TeamSupportCommand ForConsole() => new(Console.In, Console.Out, Console.Error,
        config => TeamServices.Create(TeamStoreLocator.Resolve(config ?? TeamStoreLocator.DefaultServiceConfigPath), webMode: true),
        new ScServiceControl());

    /// <summary>Runs one verb; <paramref name="args"/> are what follows <c>team</c>.</summary>
    public async Task<int> RunAsync(string[] args)
    {
        if (args.Length == 0) return UsageError();
        var verb = args[0];
        var options = ParseOptions(args.Skip(1).ToArray());
        if (verb == "restore") return await RestoreAsync(options).ConfigureAwait(false);

        TeamServices team;
        try
        {
            team = _open(options.GetValueOrDefault("--config"));
            team.Mode.Refresh();
        }
        catch (Exception ex) when (IsAccessDenied(ex))
        {
            _err.WriteLine(ElevationText);
            return 5;
        }

        try
        {
            return verb switch
            {
                "status" => Status(team),
                "on" => await OnAsync(team, options).ConfigureAwait(false),
                "off" => await OffAsync(team, options).ConfigureAwait(false),
                "reset-password" => ResetPassword(team, options),
                "unlock" => Unlock(team, options),
                _ => UsageError(),
            };
        }
        catch (Exception ex) when (IsAccessDenied(ex))
        {
            _err.WriteLine(ElevationText);
            return 5;
        }
    }

    private int Status(TeamServices team)
    {
        var state = team.Mode.State;
        _out.WriteLine("State: " + state);
        _out.WriteLine("Store: " + team.Location.Root);
        if (!team.Store.Exists)
        {
            _out.WriteLine("Team mode has never been turned on.");
            Audit(team, "status", null);
            return 0;
        }

        var users = team.Accounts.List();
        var owner = users.FirstOrDefault(u => u.IsOwner);
        _out.WriteLine("Owner: " + (state == TeamStates.Never ? "(not set up)" : owner?.Username ?? "(missing)"));
        _out.WriteLine("Users: " + users.Count);
        var admins = users.Where(u => u.IsActive && u.RoleIds.Contains(BuiltInRoles.Administrator))
            .Select(u => u.Username).OrderBy(n => n, StringComparer.OrdinalIgnoreCase);
        _out.WriteLine("Administrators: " + string.Join(", ", admins));
        _out.WriteLine("Last backup: " + (LastBackup(team) ?? "never"));
        Audit(team, "status", null);
        return 0;
    }

    private async Task<int> RestoreAsync(Dictionary<string, string> options)
    {
        if (!options.TryGetValue("--file", out var file) || !Path.IsPathFullyQualified(file)) return UsageError();
        var config = options.GetValueOrDefault("--config") ?? TeamStoreLocator.DefaultServiceConfigPath;
        _out.WriteLine("Backup passphrase (standard input):");
        var passphrase = _in.ReadLine() ?? string.Empty;
        RestoreOperation prepared;
        TeamStoreLocation location;
        try
        {
            var fullConfig = Path.GetFullPath(config);
            config = Path.Combine(BackupService.CanonicalFolder(Path.GetDirectoryName(fullConfig)), Path.GetFileName(fullConfig));
            location = TeamStoreLocator.Resolve(config);
            prepared = RestoreOperation.Prepare(location, file, passphrase);
        }
        catch (NewerBackupSchemaException) { _err.WriteLine("This backup needs a newer AKML SQL build."); return 7; }
        catch (UnauthorizedAccessException) { _err.WriteLine(ElevationText); return 5; }
        catch (Exception ex) when (ex is IOException or InvalidDataException or CryptographicException or JsonException or FormatException or SqliteException or ArgumentException or OverflowException)
        { _err.WriteLine("The passphrase is not correct or the backup file is damaged."); return 6; }
        using (prepared)
        {
            _out.WriteLine($"Backup: {prepared.Header.CreatedUtc:O} ({prepared.Header.Kind})");
            _out.WriteLine("Everything in Team mode after this date will be lost, including audit entries.");
            if (!options.ContainsKey("--yes"))
            {
                _out.WriteLine("Type RESTORE to continue:");
                if (_in.ReadLine() != "RESTORE") return 1;
            }
            var restart = false;
            var code = 0;
            try
            {
                if (location.IsServiceDefault && _service.Exists())
                {
                    restart = true;
                    await _service.StopAsync(TimeSpan.FromSeconds(30)).ConfigureAwait(false);
                }
                var protectors = _restoreProtectors();
                var old = prepared.Apply(protectors.Master, protectors.Backup, passphrase, _windowsAccount());
                _out.WriteLine(old == null ? "Team store restored." : "Team store restored. Previous store: " + old);
            }
            catch (Exception ex) when (IsAccessDenied(ex)) { _err.WriteLine(ElevationText); code = 5; }
            catch (Exception ex) when (ex is IOException or InvalidDataException or InvalidOperationException or TimeoutException or SqliteException)
            { _err.WriteLine("Restore could not be completed. The previous Team store has been kept."); code = 6; }
            finally
            {
                if (restart)
                {
                    try { await _service.StartAsync(TimeSpan.FromSeconds(30)).ConfigureAwait(false); }
                    catch (Exception ex) when (ex is IOException or InvalidOperationException or TimeoutException or UnauthorizedAccessException)
                    { _err.WriteLine("The AKML service could not be started. Start AkmlSqlWebEngine from Services on this server."); code = 6; }
                }
            }
            return code;
        }
    }

    private async Task<int> OnAsync(TeamServices team, Dictionary<string, string> options)
    {
        if (team.Mode.IsOn)
        {
            _err.WriteLine(TeamModeTexts.AlreadyOn);
            return 3;
        }
        var firstTime = team.Mode.State == TeamStates.Never;
        if (firstTime && !options.ContainsKey("--owner"))
        {
            _err.WriteLine("The first time, name the owner with --owner <name>.");
            return 1;
        }

        var password = _in.ReadLine() ?? string.Empty;
        var passphrase = firstTime ? _in.ReadLine() ?? string.Empty : null;
        var result = await team.Mode.EnableAsync(new TeamEnableArgs(
            options.GetValueOrDefault("--owner"), options.GetValueOrDefault("--display"), password, passphrase,
            IsOnServer: true, BySupport: true)).ConfigureAwait(false);
        if (!result.Ok)
        {
            foreach (var problem in result.Problems) _err.WriteLine(problem);
            return result.Message == TeamModeTexts.AlreadyOn ? 3 : 2;
        }

        Audit(team, "on", null);
        _out.WriteLine("Team mode is on. A running engine applies it within 5 seconds; running statements get 30 seconds to finish.");
        return 0;
    }

    private async Task<int> OffAsync(TeamServices team, Dictionary<string, string> options)
    {
        if (!options.ContainsKey("--yes"))
        {
            _err.WriteLine("Turning Team mode off signs everyone out. Add --yes to confirm.");
            return 1;
        }
        if (!team.Mode.IsOn)
        {
            _err.WriteLine(TeamModeTexts.NotOn);
            return 3;
        }

        var result = await team.Mode.DisableAsync(new TeamDisableArgs(null, true, TeamDisableRequest.ConfirmText, BySupport: true))
            .ConfigureAwait(false);
        if (!result.Ok)
        {
            _err.WriteLine(result.Message);
            return 3;
        }

        Audit(team, "off", null);
        _out.WriteLine("Team mode is off. Every session has ended.");
        return 0;
    }

    private int ResetPassword(TeamServices team, Dictionary<string, string> options)
    {
        if (FindUser(team, options) is not { } user) return 4;

        var minimum = PasswordPolicy.EffectiveMinLength(team.Policy.Get().PasswordMinLength);
        string temporary;
        do
        {
            temporary = RandomNumberGenerator.GetString(TemporaryAlphabet, Math.Max(16, minimum));
        }
        while (PasswordPolicy.Check(temporary, user.Username, minimum).Count > 0);

        var result = team.Accounts.ResetPassword(user.Id, temporary, TeamModeService.SupportActor);
        if (!result.Ok)
        {
            foreach (var problem in result.Problems) _err.WriteLine(problem);
            return 2;
        }
        team.Sessions.EndAllOf(user.Id, "password_changed");
        Audit(team, "reset-password", user.Id);
        BumpEpoch(team);
        _out.WriteLine("Temporary password: " + temporary);
        _out.WriteLine($"{user.Username} must change it at the next sign-in. It is shown only this once.");
        return 0;
    }

    private int Unlock(TeamServices team, Dictionary<string, string> options)
    {
        if (FindUser(team, options) is not { } user) return 4;
        team.Accounts.Unlock(user.Id, TeamModeService.SupportActor);
        Audit(team, "unlock", user.Id);
        BumpEpoch(team);
        _out.WriteLine($"{user.Username} is unlocked.");
        return 0;
    }

    private UserRecord? FindUser(TeamServices team, Dictionary<string, string> options)
    {
        var name = options.GetValueOrDefault("--user");
        var user = string.IsNullOrEmpty(name) || !team.Store.Exists ? null : team.Accounts.FindByUsername(name!);
        if (user == null) _err.WriteLine($"No account is named '{name}'.");
        return user;
    }

    private void Audit(TeamServices team, string verb, string? targetUserId)
    {
        if (!team.Store.Exists) return;
        team.Audit.Write(new AuditEvent
        {
            Event = AuditEvents.Support(verb),
            Outcome = AuditOutcomes.Succeeded,
            Username = _windowsAccount(),
            Target = targetUserId == null ? null : "user:" + targetUserId,
            Details = JsonSerializer.Serialize(new { tool = "AkmlSql.Engine team " + verb }),
        });
    }

    private static void BumpEpoch(TeamServices team)
    {
        using var conn = team.Store.Open();
        TeamStore.Exec(conn, "UPDATE team_state SET store_epoch = store_epoch + 1 WHERE id = 1");
    }

    private static string? LastBackup(TeamServices team)
    {
        using var conn = team.Store.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT last_success_utc FROM backup_status WHERE id = 1";
        return cmd.ExecuteScalar() as string;
    }

    private int UsageError()
    {
        _err.WriteLine(Usage);
        return 1;
    }

    private static Dictionary<string, string> ParseOptions(string[] args)
    {
        var options = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < args.Length; i++)
        {
            var key = args[i];
            if (!key.StartsWith("--", StringComparison.Ordinal)) continue;
            var value = i + 1 < args.Length && !args[i + 1].StartsWith("--", StringComparison.Ordinal) ? args[++i] : string.Empty;
            options[key] = value;
        }
        return options;
    }

    private static bool IsAccessDenied(Exception ex) => ex switch
    {
        UnauthorizedAccessException => true,
        // SQLITE_CANTOPEN, SQLITE_PERM, SQLITE_READONLY: the folder ACL admits only an elevated administrator.
        SqliteException sqlite => sqlite.SqliteErrorCode is 14 or 3 or 8,
        CryptographicException => true,   // DPAPI LocalMachine refused the key
        _ => ex.InnerException != null && IsAccessDenied(ex.InnerException),
    };
}
