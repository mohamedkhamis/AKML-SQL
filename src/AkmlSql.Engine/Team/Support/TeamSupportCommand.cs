using System.Diagnostics;
using System.Globalization;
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

    /// <summary>One verb: its line of the usage, the options that take a value and those that stand alone. <paramref name="Needs"/>
    /// is the option it cannot do without, with what to say when it is missing.</summary>
    private sealed record Verb(string Name, string Usage, string[] Values, string[] Flags, (string Option, string Text)? Needs = null);

    private static readonly Verb[] Verbs =
    {
        new("status", "[--config <path>]", new[] { "--config" }, Array.Empty<string>()),
        new("on", "[--owner <name> [--display <name>]] [--config <path>]   (password on standard input; the first time --owner too, and the passphrase after the password)",
            new[] { "--owner", "--display", "--config" }, Array.Empty<string>()),
        new("off", "--yes [--config <path>]", new[] { "--config" }, new[] { "--yes" }),
        new("reset-password", "--user <name> [--config <path>]", new[] { "--user", "--config" }, Array.Empty<string>(),
            ("--user", "Name the account with --user <name>.")),
        new("unlock", "--user <name> [--config <path>]", new[] { "--user", "--config" }, Array.Empty<string>(),
            ("--user", "Name the account with --user <name>.")),
        new("restore", "--file <path> [--yes] [--config <path>]   (passphrase on standard input)", new[] { "--file", "--config" }, new[] { "--yes" },
            ("--file", "Give the backup file with --file <path>.")),
    };

    public static readonly string Usage = "Usage:\n" + string.Join("\n", Verbs.Select(UsageLine));

    private const string PassphraseOrDamageText = "The passphrase is not correct or the backup file is damaged. Nothing was changed.";

    // UI test 2026-12-29, CC-3: said only when the passphrase opened a part of the file.
    private const string DamagedText = "The passphrase is correct, but the backup file is damaged and cannot be restored. Nothing was changed. " +
        "Copy the file again from where it was made, or use another backup.";

    private const string TemporaryAlphabet = "ABCDEFGHJKLMNPQRSTUVWXYZabcdefghijkmnpqrstuvwxyz23456789";

    private readonly TextReader _in;
    private readonly TextWriter _out;
    private readonly TextWriter _err;
    private readonly Func<string?, TeamServices> _open;
    private readonly IServiceControl _service;
    private readonly Func<string> _windowsAccount;
    private readonly Func<(IKeyProtector Master, IKeyProtector Backup)> _restoreProtectors;
    private readonly string _currentFolder;
    private bool _inputStarted;

    /// <param name="open">Opens the Team services for a <c>--config</c> path (null: the service's default).</param>
    /// <param name="currentFolder">The folder the command was started in (null: the process's own).</param>
    public TeamSupportCommand(TextReader stdin, TextWriter stdout, TextWriter stderr, Func<string?, TeamServices> open,
        IServiceControl service, Func<string>? windowsAccount = null,
        Func<(IKeyProtector Master, IKeyProtector Backup)>? restoreProtectors = null, string? currentFolder = null)
    {
        _in = stdin;
        _out = stdout;
        _err = stderr;
        _open = open;
        _service = service;
        _currentFolder = currentFolder ?? Environment.CurrentDirectory;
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
        // Asking how the tool is used needs no elevation: only a verb the tool has opens the store, and with it asks the ACL.
        if (args.Length == 0 || Verbs.FirstOrDefault(v => v.Name == args[0]) is not { } verb)
        {
            _err.WriteLine(Usage);
            return 1;
        }
        // UI test 2026-12-29, AD-47: before anything is opened. An option that was dropped without a word meant, for a mistyped
        // --config, that the command changed the installed service's store.
        if (ParseOptions(verb, args.AsSpan(1), out var options) is { } problem) return Misused(verb, problem);
        if (verb.Name == "restore") return await RestoreAsync(verb, options).ConfigureAwait(false);

        TeamServices team;
        var config = options.GetValueOrDefault("--config");
        try
        {
            team = _open(config);
            RequireAccess(team.Location);
            // Asked after the ACL: Windows calls a file missing that this account may not see.
            if (config != null && !File.Exists(config)) return Misused(verb, "The config file was not found: " + Path.GetFullPath(config));
            team.Mode.Refresh();
        }
        catch (Exception ex) when (config != null && (ex is ArgumentException or NotSupportedException or PathTooLongException))
        {
            return Misused(verb, $"The config file (--config) cannot be used: {config}");
        }
        catch (Exception ex) when (IsAccessDenied(ex))
        {
            _err.WriteLine(ElevationText);
            return 5;
        }

        try
        {
            return verb.Name switch
            {
                "status" => Status(team),
                "on" => await OnAsync(team, verb, options).ConfigureAwait(false),
                "off" => await OffAsync(team, options).ConfigureAwait(false),
                "reset-password" => ResetPassword(team, options),
                "unlock" => Unlock(team, options),
                _ => throw new InvalidOperationException("No such verb: " + verb.Name),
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
        _out.WriteLine("Last backup: " + (LastBackup(team) is { } last ? Stamp(last) : "never"));
        Audit(team, "status", null);
        return 0;
    }

    private async Task<int> RestoreAsync(Verb verb, Dictionary<string, string> options)
    {
        var file = Path.GetFullPath(options["--file"], _currentFolder);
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
        { return Misused(verb, $"The folder of the config file (--config) cannot be used: {config}\n{ex.Message}"); }

        // UI test 2026-12-29, AD-23: a wrong file name was answered with "the passphrase is not correct", after asking for it.
        if (CheckArchive(file) is { } wrong) return wrong;
        if (IsInside(_currentFolder, location.Root))
        {
            // Changing this process's own folder would not help: the console window that started it holds the folder too.
            _err.WriteLine("This command was started inside the Team store, in the folder that a restore replaces: " + _currentFolder);
            _err.WriteLine($"Nothing was changed. Go to another folder, such as {Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory)}, and run the command again with the full path of the backup: --file \"{file}\"");
            return 1;
        }

        _out.WriteLine("Backup passphrase (standard input):");
        var passphrase = ReadSecret();
        RestoreOperation prepared;
        try
        {
            prepared = RestoreOperation.Prepare(location, file, passphrase);
        }
        catch (NewerBackupSchemaException) { _err.WriteLine("This backup needs a newer AKML SQL build."); return 7; }
        catch (DamagedBackupException) { _err.WriteLine(DamagedText); return 6; }
        catch (UnauthorizedAccessException) { _err.WriteLine(ElevationText); return 5; }
        catch (Exception ex) when (ex is EndOfStreamException or InvalidDataException or CryptographicException or JsonException or FormatException or OverflowException)
        { _err.WriteLine(PassphraseOrDamageText); return 6; }
        catch (Exception ex) when (ex is IOException or ArgumentException or SqliteException)
        { _err.WriteLine("The backup could not be unpacked. Nothing was changed. Reason: " + ex.Message); return 6; }
        using (prepared)
        {
            _out.WriteLine($"Backup: {Stamp(prepared.Header.CreatedUtc)} ({prepared.Header.Kind})");
            // UI test 2026-12-29, AD-47: a mistyped --config made a new store elsewhere and reported this server as restored.
            var replaces = Directory.Exists(location.Root);
            if (!File.Exists(config))
                _out.WriteLine($"The config file does not exist: {config}\nIf this server already has a Team store, check --config.");
            _out.WriteLine((replaces ? "This Team store will be replaced: " : "A new Team store will be created: ") + location.Root);
            if (replaces) _out.WriteLine("Everything in Team mode after this date will be lost, including audit entries.");
            if (!options.ContainsKey("--yes"))
            {
                _out.WriteLine("Type RESTORE to continue:");
                if (_in.ReadLine() != "RESTORE")
                {
                    _err.WriteLine("The answer was not RESTORE, in capital letters. Nothing was changed.");
                    return 1;
                }
            }
            var kept = replaces ? "The previous Team store has been kept." : "Nothing was changed.";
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
                // UI test 2026-12-29, AD-45: a folder of one's own is not carried over (RestoreOperation.Apply).
                _out.WriteLine($"Backups are now kept in {location.DefaultBackupFolder}. To use another folder, choose it in Administration > Backups.");
            }
            catch (Exception ex) when (IsAccessDenied(ex)) { _err.WriteLine(ElevationText); code = 5; }
            catch (TeamStoreInUseException)
            {
                _err.WriteLine("The Team store could not be replaced, because something still has it open: " + location.Root);
                _err.WriteLine("Most likely the AKML engine is still running, or a command prompt or File Explorer window is in this folder. " +
                    "Stop the engine, close those windows, and run the command again. " + kept);
                code = 6;
            }
            catch (TimeoutException)
            { _err.WriteLine("The AKML service did not stop in time. Stop AkmlSqlWebEngine from Services on this server, and run the command again. " + kept); code = 6; }
            catch (Exception ex) when (ex is IOException or InvalidDataException or InvalidOperationException or SqliteException)
            { _err.WriteLine($"Restore could not be completed. {kept} Reason: {ex.Message}"); code = 6; }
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

    /// <summary>Whether <paramref name="folder"/> is <paramref name="root"/> or below it, whichever way it is written.</summary>
    private static bool IsInside(string folder, string root)
    {
        try { folder = BackupService.CanonicalFolder(folder); }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException) { folder = Path.GetFullPath(folder); }
        return (Path.TrimEndingDirectorySeparator(folder) + Path.DirectorySeparatorChar).StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// What is wrong with the file, before the passphrase is asked for: the exit code after saying it, or null for a file that
    /// begins as a backup does and is all there. 1 for a name that is not a file's, 5 for no access, 6 for a file that is no
    /// backup or is cut off.
    /// </summary>
    private int? CheckArchive(string file)
    {
        if (Directory.Exists(file))
        {
            _err.WriteLine("That is a folder, not a backup file: " + file);
            return 1;
        }
        try
        {
            using var stream = File.OpenRead(file);
            BackupArchive.CheckLayout(stream);
            return null;
        }
        catch (DamagedBackupException)
        {
            _err.WriteLine("This backup file is incomplete or damaged, and cannot be restored: " + file);
            _err.WriteLine("Copy it again from where it was made, or use another backup.");
            return 6;
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            _err.WriteLine("The backup file was not found: " + file);
            _err.WriteLine("Give its full path, in quotation marks when it has spaces.");
            return 1;
        }
        catch (UnauthorizedAccessException) { _err.WriteLine(ElevationText); return 5; }
        catch (Exception ex) when (ex is EndOfStreamException or InvalidDataException or JsonException or FormatException)
        {
            _err.WriteLine("This file is not a backup that this version of AKML SQL can read, or it is damaged: " + file);
            return 6;
        }
        catch (IOException ex) { _err.WriteLine("The backup file could not be read. Reason: " + ex.Message); return 6; }
    }

    private async Task<int> OnAsync(TeamServices team, Verb verb, Dictionary<string, string> options)
    {
        if (team.Mode.IsOn)
        {
            _err.WriteLine(TeamModeTexts.AlreadyOn);
            return 3;
        }
        var firstTime = team.Mode.State == TeamStates.Never;
        if (firstTime && !options.ContainsKey("--owner")) return Misused(verb, "The first time, name the owner with --owner <name>.");

        // UI test 2026-12-29, AD-47: another owner was passed over without a word. The same command as the first time still works.
        var owner = firstTime ? null : team.Accounts.Get(TeamStore.OwnerUserId);
        if (owner != null && ((options.TryGetValue("--owner", out var name) && team.Accounts.FindByUsername(name)?.IsOwner != true) ||
                              (options.TryGetValue("--display", out var display) && display != owner.DisplayName)))
        {
            _err.WriteLine($"The owner is {owner.Username}. --owner and --display are only for the first time. Leave them out.");
            return 1;
        }

        // Without these the command looked frozen while it waited.
        _out.WriteLine($"Owner password{(owner == null ? null : " for " + owner.Username)} (standard input):");
        var password = ReadSecret();
        if (firstTime) _out.WriteLine("Backup passphrase (standard input):");
        var passphrase = firstTime ? ReadSecret() : null;
        var result = await team.Mode.EnableAsync(new TeamEnableArgs(
            options.GetValueOrDefault("--owner"), options.GetValueOrDefault("--display"), password, passphrase,
            IsOnServer: true, BySupport: true)).ConfigureAwait(false);
        if (!result.Ok)
        {
            // UI test 2026-12-29, SI-9: every problem at once, so each says what it is about.
            for (var i = 0; i < result.Problems.Count; i++)
            {
                var about = !firstTime ? null : result.ProblemFields?[i] switch
                {
                    TeamEnableFields.Username => "Owner name: ",
                    TeamEnableFields.DisplayName => "Display name: ",
                    TeamEnableFields.Password => "Password: ",
                    TeamEnableFields.Passphrase => "Backup passphrase: ",
                    _ => null,
                };
                _err.WriteLine(about + result.Problems[i]);
            }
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
        team.Sessions.EndAllOf(user.Id, "password_reset");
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
        _out.WriteLine(user.IsLocked(team.Store.Now()) ? $"{user.Username} is unlocked."
            : user.FailedCount > 0 ? $"{user.Username} was not locked. The count of failed sign-ins was cleared."
            : $"{user.Username} was not locked.");
        if (user.Status == UserStatuses.Disabled)
            _out.WriteLine("The account is disabled, so it still cannot sign in. Enable it in Administration > Users.");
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

    private static DateTimeOffset? LastBackup(TeamServices team)
    {
        using var conn = team.Store.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT last_success_utc FROM backup_status WHERE id = 1";
        return TeamStore.ParseIso(cmd.ExecuteScalar());
    }

    /// <summary>As the Administration pages write a moment: <c>2026-12-29 18:28 UTC</c>.</summary>
    private static string Stamp(DateTimeOffset at) => at.UtcDateTime.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) + " UTC";

    private static string UsageLine(Verb verb) => $"  AkmlSql.Engine.exe team {verb.Name} {verb.Usage}";

    /// <summary>What is wrong with the command, then how this verb is written.</summary>
    private int Misused(Verb verb, string problem)
    {
        _err.WriteLine(problem);
        _err.WriteLine("Usage:");
        _err.WriteLine(UsageLine(verb));
        return 1;
    }

    /// <summary>Reads what follows the verb. Returns the first thing that is not as its usage says, or null.</summary>
    private static string? ParseOptions(Verb verb, ReadOnlySpan<string> args, out Dictionary<string, string> options)
    {
        options = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < args.Length; i++)
        {
            var key = args[i];
            var takesValue = verb.Values.Contains(key, StringComparer.OrdinalIgnoreCase);
            if (!takesValue && !verb.Flags.Contains(key, StringComparer.OrdinalIgnoreCase))
                return $"'{key}' is not an option of team {verb.Name}." +
                       (key.StartsWith('-') ? string.Empty : " Put a value that has spaces in quotation marks.");
            var value = string.Empty;
            if (takesValue)
            {
                if (i + 1 >= args.Length || args[i + 1].StartsWith("--", StringComparison.Ordinal) || string.IsNullOrWhiteSpace(args[i + 1]))
                    return key + " needs a value.";
                value = args[++i];
            }
            if (!options.TryAdd(key, value)) return key + " is given twice.";
        }
        return verb.Needs is { } needs && !options.ContainsKey(needs.Option) ? needs.Text : null;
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
