using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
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

    public const string InputEncodingText = "Standard input is not UTF-8 text. Supply the password and the passphrase as UTF-8.";

    public const string Usage =
        "Usage:\n" +
        "  AkmlSql.Engine team status [--config <path>]\n" +
        "  AkmlSql.Engine team on --owner <name> [--display <name>] [--config <path>]   (password, then passphrase, on standard input)\n" +
        "  AkmlSql.Engine team off --yes [--config <path>]\n" +
        "  AkmlSql.Engine team reset-password --user <name> [--config <path>]\n" +
        "  AkmlSql.Engine team unlock --user <name> [--config <path>]\n" +
        "  AkmlSql.Engine team restore --file <path> [--yes] [--config <path>]   (passphrase on standard input)";

    private const string TemporaryAlphabet = "ABCDEFGHJKLMNPQRSTUVWXYZabcdefghijkmnpqrstuvwxyz23456789";

    /// <summary>The verbs that open the Team store (<c>restore</c> replaces it instead).</summary>
    private static readonly string[] StoreVerbs = { "status", "on", "off", "reset-password", "unlock" };

    private readonly TextReader _in;
    private readonly TextWriter _out;
    private readonly TextWriter _err;
    private readonly Func<string?, TeamServices> _open;
    private readonly IServiceControl _service;
    private readonly Func<string> _windowsAccount;
    private readonly Func<(IKeyProtector Master, IKeyProtector Backup)> _restoreProtectors;
    private bool _inputStarted;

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
    public static TeamSupportCommand ForConsole() => new(
        Console.IsInputRedirected ? RedirectedInput(Console.OpenStandardInput()) : Console.In, Console.Out, Console.Error,
        config => TeamServices.Create(TeamStoreLocator.Resolve(config ?? TeamStoreLocator.DefaultServiceConfigPath), webMode: true),
        new ScServiceControl());

    /// <summary>
    /// Standard input that comes from a pipe or a file (storage-and-backup.md §4): read as UTF-8, whatever the console's code
    /// page, with the UTF-8 byte-order mark skipped. <c>Console.In</c> decodes with the console's code page and keeps the mark
    /// as part of the first line — a password nobody typed. Bytes that are not UTF-8 are refused
    /// (<see cref="InputEncodingText"/>) rather than stored as replacement characters. The mark never chooses the encoding:
    /// detection would accept UTF-16, and after a UTF-8 mark it swaps in a decoder that refuses nothing. The reader skips the
    /// preamble of the encoding it is given, so that encoding declares one.
    /// </summary>
    internal static TextReader RedirectedInput(Stream standardInput) => new StreamReader(standardInput,
        new UTF8Encoding(encoderShouldEmitUTF8Identifier: true, throwOnInvalidBytes: true), detectEncodingFromByteOrderMarks: false);

    /// <summary>
    /// Reads one secret line: the owner's password or a backup passphrase. The first line read from the stream loses one
    /// leading U+FEFF — the byte-order mark PowerShell 5.1's pipe and "UTF-8 with BOM" files put in front of the text — and
    /// nothing else is changed: a secret may begin or end with a space.
    ///
    /// <para>A line that holds U+0000 is refused like bytes that are not UTF-8 (<see cref="DecoderFallbackException"/>,
    /// <see cref="InputEncodingText"/>). Nobody types that character: it is what UTF-16 without a mark (<c>cmd /u</c>) looks
    /// like to a UTF-8 reader, which finds nothing wrong with its bytes, and the password policy would count it as a
    /// character.</para>
    /// </summary>
    /// <param name="started">Whether a line has already been read from <paramref name="input"/>; set by the call.</param>
    internal static string ReadSecretLine(TextReader input, ref bool started)
    {
        var line = input.ReadLine() ?? string.Empty;
        var first = !started;
        started = true;
        if (line.Contains('\0')) throw new DecoderFallbackException("The line holds U+0000: it is not UTF-8 text.");
        return first && line.Length > 0 && line[0] == '\uFEFF' ? line[1..] : line;
    }

    private string ReadSecret() => ReadSecretLine(_in, ref _inputStarted);

    /// <summary>Runs one verb; <paramref name="args"/> are what follows <c>team</c>.</summary>
    public async Task<int> RunAsync(string[] args)
    {
        try
        {
            return await RunVerbAsync(args).ConfigureAwait(false);
        }
        catch (DecoderFallbackException)
        {
            _err.WriteLine(InputEncodingText);
            return 1;
        }
    }

    private async Task<int> RunVerbAsync(string[] args)
    {
        if (args.Length == 0) return UsageError();
        var verb = args[0];
        var options = ParseOptions(args.Skip(1).ToArray());
        if (verb == "restore") return await RestoreAsync(options).ConfigureAwait(false);
        // Asking how the tool is used needs no elevation: only a verb the tool has opens the store, and with it asks the ACL.
        if (!StoreVerbs.Contains(verb, StringComparer.Ordinal)) return UsageError();

        TeamServices team;
        try
        {
            team = _open(options.GetValueOrDefault("--config"));
            RequireAccess(team.Location);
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
        TeamStoreLocation location;
        try
        {
            var fullConfig = Path.GetFullPath(config);
            config = Path.Combine(BackupService.CanonicalFolder(Path.GetDirectoryName(fullConfig)), Path.GetFileName(fullConfig));
            location = TeamStoreLocator.Resolve(config);
            // The ACL is asked before the passphrase is (review R25): without elevation the answer is 5 whatever is typed,
            // not "the passphrase is not correct" for one that was mistyped.
            RequireAccess(location);
        }
        catch (UnauthorizedAccessException) { _err.WriteLine(ElevationText); return 5; }
        catch (Exception ex) when (ex is IOException or ArgumentException)
        { _err.WriteLine("The passphrase is not correct or the backup file is damaged."); return 6; }

        _out.WriteLine("Backup passphrase (standard input):");
        var passphrase = ReadSecret();
        RestoreOperation prepared;
        try
        {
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

        var password = ReadSecret();
        var passphrase = firstTime ? ReadSecret() : null;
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

    /// <summary>
    /// Storage-and-backup.md §4 (review R25): the folder ACL is the gate, and it has to be asked. For a store this account may
    /// not read, Windows answers "no such file" for <c>team.db</c> — which would read as "Team mode has never been turned on"
    /// and give exit codes 0, 3 and 4 where 5 is due. So the nearest folder that exists, from the store's own upwards, must be
    /// listable: on the installed server that is <c>%ProgramData%\AKML SQL Web</c> or the store inside it, which admit only an
    /// elevated administrator. Reads only; throws <see cref="UnauthorizedAccessException"/>.
    /// </summary>
    private static void RequireAccess(TeamStoreLocation location)
    {
        for (var folder = location.Root; !string.IsNullOrEmpty(folder); folder = Path.GetDirectoryName(folder))
        {
            if (!Directory.Exists(folder)) continue;   // also what Windows says of a folder inside one we may not list
            try
            {
                using var entries = Directory.EnumerateFileSystemEntries(folder).GetEnumerator();
                entries.MoveNext();
                return;
            }
            catch (DirectoryNotFoundException)
            {
                // Removed since the check above: the next one up decides.
            }
            catch (IOException)
            {
                return;   // Not a refusal (a share that went away, say): opening the store says what is wrong.
            }
        }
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
