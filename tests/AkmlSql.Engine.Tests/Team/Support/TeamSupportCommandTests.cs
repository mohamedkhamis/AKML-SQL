using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using AkmlSql.Core.Ipc.Messages;
using AkmlSql.Core.Team;
using AkmlSql.Engine.Team;
using AkmlSql.Engine.Team.Access;
using AkmlSql.Engine.Team.Accounts;
using AkmlSql.Engine.Team.Audit;
using AkmlSql.Engine.Team.Backup;
using AkmlSql.Engine.Team.Support;
using Xunit;

namespace AkmlSql.Engine.Tests.Team.Support;

/// <summary>
/// Spec 048 (T046, storage-and-backup.md §4, research R22): <c>AkmlSql.Engine.exe team &lt;verb&gt;</c>. Each verb opens the store,
/// writes <c>support.{verb}</c> to the audit log and bumps <c>store_epoch</c>, so a running engine applies it at its next poll;
/// only <c>restore</c> ever restarts the service. Exit codes: 2 policy problems, 3 already in that state, 4 no such user,
/// 5 access denied.
/// </summary>
public sealed class TeamSupportCommandTests : IDisposable
{
    private const string OwnerPassword = "owner violet harbor lamp";
    private const string Passphrase = "backup passphrase long";

    private readonly TeamTestKit _kit = new();
    private readonly TeamTestKit.CapturingAuditLog _audit = new();
    private readonly FakeServiceControl _service = new();
    private readonly StringWriter _out = new();
    private readonly StringWriter _err = new();

    public TeamSupportCommandTests() => _kit.Services.Audit = _audit;

    public void Dispose() => _kit.Dispose();

    private TeamSupportCommand Command(string input = "", Func<string?, TeamServices>? open = null) =>
        new(new StringReader(input), _out, _err, open ?? (_ => _kit.Services), _service, () => @"SERVER\admin");

    private Task<int> Run(string input, params string[] args) => Command(input).RunAsync(args);

    private long Epoch() => _kit.Services.Mode.StoreEpoch;

    [Fact]
    public async Task On_reads_the_password_and_the_passphrase_from_standard_input()
    {
        var code = await Run($"{OwnerPassword}\n{Passphrase}\n", "on", "--owner", "khamis", "--display", "Mohamed Khamis");

        Assert.Equal(0, code);
        _kit.Services.Mode.Refresh();
        Assert.Equal(TeamStates.On, _kit.Services.Mode.State);
        var owner = _kit.Services.Accounts.Get(TeamStore.OwnerUserId)!;
        Assert.Equal("khamis", owner.Username);
        Assert.Equal("Mohamed Khamis", owner.DisplayName);
        Assert.True(_kit.Services.BackupKey.HasPassphrase);
        Assert.Equal(0, _kit.Services.Sessions.CountOf(TeamStore.OwnerUserId));   // the tool signs nobody in
        Assert.DoesNotContain(OwnerPassword, _out.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain(Passphrase, _out.ToString(), StringComparison.Ordinal);
    }

    // --- a byte-order mark in front of the first line (finding C1) --------------------------------------

    [Fact]
    public async Task On_drops_a_byte_order_mark_in_front_of_the_owners_password()
    {
        // PowerShell 5.1's pipe under a UTF-8 console, or a "UTF-8 with BOM" file, puts U+FEFF in front of the first line.
        Assert.Equal(0, await Run($"\uFEFF{OwnerPassword}\n{Passphrase}\n", "on", "--owner", "khamis"));

        var owner = _kit.Services.Accounts.Get(TeamStore.OwnerUserId)!;
        Assert.Equal(PasswordVerification.Succeeded, _kit.Services.Hasher.Verify(OwnerPassword, owner.PasswordHash));
        Assert.Equal(PasswordVerification.Failed, _kit.Services.Hasher.Verify("\uFEFF" + OwnerPassword, owner.PasswordHash));
    }

    [Fact]
    public async Task On_again_drops_a_byte_order_mark_in_front_of_the_owners_password()
    {
        Assert.Equal(0, await Run($"{OwnerPassword}\n{Passphrase}\n", "on", "--owner", "khamis"));
        Assert.Equal(0, await Run("", "off", "--yes"));

        Assert.Equal(0, await Run($"\uFEFF{OwnerPassword}\n", "on"));
    }

    [Fact]
    public async Task Only_a_mark_in_front_of_the_first_line_is_dropped_and_nothing_is_trimmed()
    {
        var password = $" {OwnerPassword} ";          // spaces are part of a secret
        var passphrase = "\uFEFF" + Passphrase;       // the second line is not the start of the stream

        Assert.Equal(0, await Run($"{password}\n{passphrase}\n", "on", "--owner", "khamis"));

        var owner = _kit.Services.Accounts.Get(TeamStore.OwnerUserId)!;
        Assert.Equal(PasswordVerification.Succeeded, _kit.Services.Hasher.Verify(password, owner.PasswordHash));
        Assert.Equal(PasswordVerification.Failed, _kit.Services.Hasher.Verify(OwnerPassword, owner.PasswordHash));
        var archive = await SnapshotAsync();
        Assert.ThrowsAny<Exception>(() => BackupArchive.ExtractVerified(archive, Passphrase, Path.Combine(_kit.Folder, "wrong-phrase")).Dispose());
        BackupArchive.ExtractVerified(archive, passphrase, Path.Combine(_kit.Folder, "right-phrase")).Dispose();
    }

    [Fact]
    public async Task Restore_drops_a_byte_order_mark_in_front_of_the_passphrase()
    {
        Assert.Equal(0, await Run($"{OwnerPassword}\n{Passphrase}\n", "on", "--owner", "khamis"));
        var archive = await SnapshotAsync();
        var destination = Path.Combine(_kit.Folder, "restored", "config.json");
        var tool = new TeamSupportCommand(new StringReader($"\uFEFF{Passphrase}\n"), _out, _err,
            _ => throw new InvalidOperationException("Restore must not open the old store."), _service, () => @"SERVER\admin",
            () => (new TeamTestKit.TestKeyProtector(), new TeamTestKit.TestKeyProtector()));

        var code = await tool.RunAsync(new[] { "restore", "--file", archive, "--config", destination, "--yes" });

        Assert.True(code == 0, _err.ToString());
        Assert.True(File.Exists(Path.Combine(_kit.Folder, "restored", "team", "team.db")));
    }

    [Fact]
    public void Redirected_standard_input_is_read_as_utf8_without_its_preamble()
    {
        var bytes = new byte[] { 0xEF, 0xBB, 0xBF }.Concat(Encoding.UTF8.GetBytes("pässwörd ünïcode \nsecond line\n")).ToArray();
        using var reader = TeamSupportCommand.RedirectedInput(new MemoryStream(bytes));
        var started = false;

        Assert.Equal("pässwörd ünïcode ", TeamSupportCommand.ReadSecretLine(reader, ref started));
        Assert.Equal("second line", TeamSupportCommand.ReadSecretLine(reader, ref started));
        Assert.Equal(string.Empty, TeamSupportCommand.ReadSecretLine(reader, ref started));   // the end of the input
    }

    [Fact]
    public async Task Standard_input_that_is_not_utf8_exits_1_and_changes_nothing()
    {
        // "pässwort …" as cmd.exe pipes it under code page 850: 0x84 is not UTF-8, and must not become U+FFFD in a password.
        var oem = Encoding.ASCII.GetBytes("p").Append((byte)0x84).Concat(Encoding.ASCII.GetBytes($"sswort violet harbor\n{Passphrase}\n")).ToArray();
        var command = new TeamSupportCommand(TeamSupportCommand.RedirectedInput(new MemoryStream(oem)), _out, _err, _ => _kit.Services,
            _service, () => @"SERVER\admin");

        Assert.Equal(1, await command.RunAsync(new[] { "on", "--owner", "khamis" }));

        Assert.Contains(TeamSupportCommand.InputEncodingText, _err.ToString(), StringComparison.Ordinal);
        Assert.Equal(TeamStates.Never, _kit.Services.Mode.State);
    }

    /// <summary>
    /// A mark never chooses the encoding: UTF-16 is refused with its mark (PowerShell 5.1's <c>&gt;</c> writes such files), and
    /// a UTF-8 preamble does not make the reader forgiving about the bytes behind it.
    /// </summary>
    [Theory]
    [InlineData(new byte[] { 0xFF, 0xFE, (byte)'p', 0, (byte)'w', 0, (byte)'\r', 0, (byte)'\n', 0 })]   // UTF-16, little endian
    [InlineData(new byte[] { 0xFE, 0xFF, 0, (byte)'p', 0, (byte)'w', 0, (byte)'\n' })]                    // UTF-16, big endian
    [InlineData(new byte[] { 0xEF, 0xBB, 0xBF, (byte)'p', 0xFF, (byte)'\n' })]                            // a UTF-8 preamble, then not UTF-8
    public void Redirected_standard_input_in_another_encoding_is_refused_whatever_mark_it_starts_with(byte[] bytes)
    {
        using var reader = TeamSupportCommand.RedirectedInput(new MemoryStream(bytes));
        var started = false;

        Assert.Throws<DecoderFallbackException>(() => TeamSupportCommand.ReadSecretLine(reader, ref started));
    }

    /// <summary>
    /// UTF-16 without a mark (what <c>cmd /u</c> pipes) is valid UTF-8 byte for byte: every other character is U+0000. Nobody
    /// types that character, and the password policy would count it, so a secret that holds one is refused as the wrong
    /// encoding instead of being stored.
    /// </summary>
    [Theory]
    [InlineData("\n")]
    [InlineData("\r\n")]
    public async Task Utf16_without_a_mark_is_refused_and_not_stored_with_its_nul_characters(string newline)
    {
        var utf16 = Encoding.Unicode.GetBytes($"{OwnerPassword}{newline}{Passphrase}{newline}");
        Assert.NotEqual(0xFF, utf16[0]);   // no mark
        var command = new TeamSupportCommand(TeamSupportCommand.RedirectedInput(new MemoryStream(utf16)), _out, _err, _ => _kit.Services,
            _service, () => @"SERVER\admin");

        Assert.Equal(1, await command.RunAsync(new[] { "on", "--owner", "khamis" }));

        Assert.Contains(TeamSupportCommand.InputEncodingText, _err.ToString(), StringComparison.Ordinal);
        _kit.Services.Mode.Refresh();
        Assert.Equal(TeamStates.Never, _kit.Services.Mode.State);
    }

    [Fact]
    public void A_secret_line_with_a_nul_character_in_it_is_refused()
    {
        var started = false;

        Assert.Throws<DecoderFallbackException>(() => TeamSupportCommand.ReadSecretLine(new StringReader("pass\0word\n"), ref started));
    }

    private async Task<string> SnapshotAsync()
    {
        var path = Path.Combine(_kit.Folder, "support-test.akmlbackup");
        await BackupArchive.CreateSnapshotAsync(_kit.Services, path, "manual");
        return path;
    }

    [Fact]
    public async Task On_with_a_weak_password_exits_2_and_prints_the_problems()
    {
        var code = await Run($"short\n{Passphrase}\n", "on", "--owner", "khamis");

        Assert.Equal(2, code);
        Assert.Contains(PasswordPolicy.TooShortText(12), _err.ToString(), StringComparison.Ordinal);
        Assert.Equal(TeamStates.Never, _kit.Services.Mode.State);
    }

    // UI test 2026-12-29, SI-9: every problem in one run, each with what it is about.
    [Fact]
    public async Task On_names_every_problem_of_the_first_turn_on()
    {
        Assert.Equal(2, await Run("plum tree\nabc\n", "on", "--owner", "my boss"));

        Assert.Equal(new[] { "Owner name: " + AccountTexts.UsernameRule, "Password: " + PasswordPolicy.TooShortText(12), "Backup passphrase: " + BackupKeyStore.TooShortText },
            _err.ToString().Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries));
    }

    [Fact]
    public async Task On_when_on_exits_3_and_off_when_off_exits_3()
    {
        Assert.Equal(0, await Run($"{OwnerPassword}\n{Passphrase}\n", "on", "--owner", "khamis"));
        Assert.Equal(3, await Run($"{OwnerPassword}\n{Passphrase}\n", "on", "--owner", "khamis"));

        Assert.Equal(0, await Run("", "off", "--yes"));
        Assert.Equal(3, await Run("", "off", "--yes"));
    }

    [Fact]
    public async Task Off_needs_yes_ends_every_session_and_turns_team_mode_off()
    {
        await Run($"{OwnerPassword}\n{Passphrase}\n", "on", "--owner", "khamis");
        var user = _kit.AddUser("dana", BuiltInRoles.Developer);
        var (session, _) = _kit.Services.Sessions.Create(user, null, null);

        Assert.Equal(1, await Run("", "off"));

        Assert.Equal(0, await Run("", "off", "--yes"));
        Assert.Equal(TeamStates.Off, _kit.Services.Mode.State);
        Assert.False(_kit.Services.Sessions.Check(session, user).IsValid);
    }

    [Fact]
    public async Task Status_prints_state_owner_users_administrators_and_store_path()
    {
        await Run($"{OwnerPassword}\n{Passphrase}\n", "on", "--owner", "khamis");
        _kit.AddUser("ada", BuiltInRoles.Administrator);
        _kit.AddUser("bo", BuiltInRoles.Developer);
        _out.GetStringBuilder().Clear();

        Assert.Equal(0, await Run("", "status"));

        var text = _out.ToString();
        Assert.Contains("State: on", text, StringComparison.Ordinal);
        Assert.Contains("Owner: khamis", text, StringComparison.Ordinal);
        Assert.Contains("Users: 3", text, StringComparison.Ordinal);
        Assert.Contains("Administrators: ada, khamis", text, StringComparison.Ordinal);
        Assert.Contains("Last backup: never", text, StringComparison.Ordinal);
        Assert.Contains(_kit.Location.Root, text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(12, 16)]
    [InlineData(128, 128)]
    public async Task Reset_password_respects_policy_requires_a_change_and_ends_sessions(int minimum, int expectedLength)
    {
        var user = _kit.AddUser("carl", BuiltInRoles.Developer);
        var (session, _) = _kit.Services.Sessions.Create(user, null, null);

        var policy = _kit.Services.Policy.Get();
        policy.PasswordMinLength = minimum;
        Assert.True(_kit.Services.Policy.Set(policy).Ok);

        Assert.Equal(0, await Run("", "reset-password", "--user", "CARL"));

        var lines = _out.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var temporary = Assert.Single(lines, l => l.StartsWith("Temporary password: ", StringComparison.Ordinal))["Temporary password: ".Length..];
        Assert.Equal(expectedLength, temporary.Length);
        Assert.DoesNotMatch("[0O1lI]", temporary);
        var after = _kit.Services.Accounts.Get(user)!;
        Assert.True(after.MustChangePassword);
        Assert.Equal(PasswordVerification.Succeeded, _kit.Services.Hasher.Verify(temporary, after.PasswordHash));
        Assert.Equal(SignInSessionCheck.Ended("password_reset"), _kit.Services.Sessions.Check(session, user));   // SI-13: the sign-in page asks for the temporary one
        Assert.DoesNotContain(_audit.Entries, e => (e.Details ?? string.Empty).Contains(temporary, StringComparison.Ordinal));
    }

    [Fact]
    public async Task Unlock_clears_the_lockout()
    {
        var user = _kit.AddUser("dina", BuiltInRoles.Developer);
        _kit.Exec("UPDATE users SET failed_count = 5, locked_until_utc = $t WHERE id = $u", ("$t", TeamStore.Iso(_kit.Now.AddMinutes(10))), ("$u", user));

        Assert.Equal(0, await Run("", "unlock", "--user", "dina"));

        Assert.Null(_kit.Services.Accounts.Get(user)!.LockedUntilUtc);
    }

    [Theory]
    [InlineData("reset-password")]
    [InlineData("unlock")]
    public async Task An_unknown_user_exits_4(string verb)
    {
        Assert.Equal(4, await Run("", verb, "--user", "nobody"));
    }

    [Fact]
    public async Task Access_denied_exits_5_with_the_elevation_text()
    {
        var command = Command(open: _ => throw new UnauthorizedAccessException("Access to the path is denied."));

        var code = await command.RunAsync(new[] { "status" });

        Assert.Equal(5, code);
        Assert.Contains("Run this from an elevated command prompt on the AKML server.", _err.ToString(), StringComparison.Ordinal);
    }

    // --- the installed server's folder ACL, for real (review R25) ---------------------------------------

    /// <summary>
    /// On the installed server the folder that holds the store admits only SYSTEM and Administrators. Without elevation
    /// Windows then answers "no such file" for <c>team.db</c>, which must not read as "Team mode was never turned on".
    /// </summary>
    [SkippableTheory]
    [InlineData("status")]
    [InlineData("off --yes")]
    [InlineData("unlock --user khamis")]
    [InlineData("reset-password --user khamis")]
    [InlineData("on --owner khamis")]
    [SupportedOSPlatform("windows")]
    public async Task Without_access_to_the_stores_folder_every_verb_exits_5_with_the_elevation_text(string commandLine)
    {
        var args = commandLine.Split(' ');
        Skip.IfNot(OperatingSystem.IsWindows(), "The folder ACL is a Windows one.");
        Assert.Equal(0, await Run($"{OwnerPassword}\n{Passphrase}\n", "on", "--owner", "khamis"));
        _out.GetStringBuilder().Clear();

        int code;
        using (AdministratorsOnly.Lock(_kit.Folder))
        {
            Skip.If(File.Exists(_kit.Location.TeamDbPath), "This account reads the folder whatever its ACL says (an elevated run).");
            // The tool's own process: its own services over the store it may not read.
            using var services = TeamServices.Create(_kit.Location, webMode: true, keyProtector: new TeamTestKit.TestKeyProtector(), kdfIterations: 1_000);
            code = await Command($"{OwnerPassword}\n{Passphrase}\n", open: _ => services).RunAsync(args);
        }

        Assert.Equal(5, code);
        Assert.Contains(TeamSupportCommand.ElevationText, _err.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("never", _out.ToString(), StringComparison.OrdinalIgnoreCase);
        _kit.Services.Mode.Refresh();
        Assert.Equal(TeamStates.On, _kit.Services.Mode.State);   // nothing was changed
    }

    [SkippableFact]
    [SupportedOSPlatform("windows")]
    public async Task Without_access_a_store_that_was_never_used_exits_5_too()
    {
        Skip.IfNot(OperatingSystem.IsWindows(), "The folder ACL is a Windows one.");
        using var fresh = new TeamTestKit(create: false);
        File.WriteAllText(Path.Combine(fresh.Folder, "probe.txt"), "x");

        int code;
        using (AdministratorsOnly.Lock(fresh.Folder))
        {
            Skip.If(File.Exists(Path.Combine(fresh.Folder, "probe.txt")), "This account reads the folder whatever its ACL says (an elevated run).");
            code = await Command(open: _ => fresh.Services).RunAsync(new[] { "status" });
        }

        Assert.Equal(5, code);
        Assert.Contains(TeamSupportCommand.ElevationText, _err.ToString(), StringComparison.Ordinal);
    }

    /// <summary>
    /// Restore asks the ACL first as well: without elevation the answer is 5 whatever was typed, not "the passphrase is not
    /// correct" (6) for a passphrase that is wrong or mistyped, and the passphrase is not even asked for.
    /// </summary>
    [SkippableTheory]
    [InlineData(Passphrase)]
    [InlineData("not the passphrase at all")]
    [SupportedOSPlatform("windows")]
    public async Task Without_access_restore_exits_5_before_it_touches_the_service(string typed)
    {
        Skip.IfNot(OperatingSystem.IsWindows(), "The folder ACL is a Windows one.");
        Assert.Equal(0, await Run($"{OwnerPassword}\n{Passphrase}\n", "on", "--owner", "khamis"));
        _out.GetStringBuilder().Clear();
        var elsewhere = Directory.CreateTempSubdirectory("akml-team-archive-").FullName;
        try
        {
            var archive = Path.Combine(elsewhere, "kept.akmlbackup");
            await BackupArchive.CreateSnapshotAsync(_kit.Services, archive, "manual");
            var tool = new TeamSupportCommand(new StringReader(typed + "\n"), _out, _err,
                _ => throw new InvalidOperationException("Restore must not open the old store."), _service, () => @"SERVER\admin",
                () => (new TeamTestKit.TestKeyProtector(), new TeamTestKit.TestKeyProtector()));

            int code;
            using (AdministratorsOnly.Lock(_kit.Folder))
            {
                Skip.If(File.Exists(_kit.Location.TeamDbPath), "This account reads the folder whatever its ACL says (an elevated run).");
                code = await tool.RunAsync(new[] { "restore", "--file", archive, "--config", _kit.Location.ConfigPath!, "--yes" });
            }

            Assert.Equal(5, code);
            Assert.Contains(TeamSupportCommand.ElevationText, _err.ToString(), StringComparison.Ordinal);
            Assert.DoesNotContain("passphrase", _out.ToString(), StringComparison.OrdinalIgnoreCase);
            Assert.Empty(_service.Calls);
            Assert.True(File.Exists(_kit.Location.TeamDbPath));   // the store is as it was
        }
        finally
        {
            Directory.Delete(elsewhere, recursive: true);
        }
    }

    [Fact]
    public async Task A_store_that_was_never_used_in_a_readable_folder_is_reported_as_never_and_nothing_is_created()
    {
        using var fresh = new TeamTestKit(create: false);

        var code = await Command(open: _ => fresh.Services).RunAsync(new[] { "status" });

        Assert.Equal(0, code);
        Assert.Contains("State: never", _out.ToString(), StringComparison.Ordinal);
        Assert.False(Directory.Exists(fresh.Location.Root));
    }

    /// <summary>
    /// Review R30 (storage-and-backup.md §1, SC-010): a classic install creates team.db at its first saved query, so setup's
    /// summary reads the state from this verb and not from the file. That store must still say <c>never</c>.
    /// </summary>
    [Fact]
    public async Task A_store_created_by_saved_queries_alone_is_reported_as_never()
    {
        Assert.True(_kit.Services.Library.Act(new(TeamStore.OwnerUserId, true),
            new() { Action = LibraryActions.SaveAs, Name = "Classic query", SqlText = "SELECT 30;" }).Ok);
        Assert.True(File.Exists(_kit.Location.TeamDbPath));

        Assert.Equal(0, await Run("", "status"));

        Assert.Contains("State: never" + Environment.NewLine, _out.ToString(), StringComparison.Ordinal);
    }

    /// <summary>
    /// Gives a folder the ACL setup gives <c>%ProgramData%\AKML SQL Web</c> — SYSTEM and Administrators only, nothing inherited —
    /// and puts the inherited one back on dispose (the folder's owner may always rewrite its ACL).
    /// </summary>
    [SupportedOSPlatform("windows")]
    private sealed class AdministratorsOnly : IDisposable
    {
        private readonly DirectoryInfo _folder;

        private AdministratorsOnly(DirectoryInfo folder) => _folder = folder;

        public static IDisposable Lock(string folder)
        {
            if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
            const InheritanceFlags inherit = InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit;
            var security = new DirectorySecurity();
            security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
            foreach (var sid in new[] { WellKnownSidType.BuiltinAdministratorsSid, WellKnownSidType.LocalSystemSid })
                security.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(sid, null), FileSystemRights.FullControl, inherit,
                    PropagationFlags.None, AccessControlType.Allow));
            var info = new DirectoryInfo(folder);
            info.SetAccessControl(security);
            return new AdministratorsOnly(info);
        }

        public void Dispose()
        {
            var inherited = new DirectorySecurity();
            inherited.SetAccessRuleProtection(isProtected: false, preserveInheritance: false);
            _folder.SetAccessControl(inherited);
        }
    }

    // --- UI test 2026-12-29, AD-47: the answer names the problem ----------------------------------------

    /// <summary>A mistyped <c>--config</c> meant another store was used, so nothing may be opened before the options are read.</summary>
    [Theory]
    [InlineData("unlock --usr dev", "'--usr' is not an option of team unlock.")]
    [InlineData("status --confg C:\\x\\config.json", "'--confg' is not an option of team status.")]
    [InlineData("off --yes now", "'now' is not an option of team off.")]
    [InlineData("reset-password --user=dev", "'--user=dev' is not an option of team reset-password.")]
    [InlineData("status --config", "--config needs a value.")]
    [InlineData("unlock --user --config C:\\x\\config.json", "--user needs a value.")]
    [InlineData("unlock --user a --user b", "--user is given twice.")]
    [InlineData("unlock", "Name the account with --user <name>.")]
    [InlineData("reset-password", "Name the account with --user <name>.")]
    [InlineData("restore --fil C:\\x.akmlbackup", "'--fil' is not an option of team restore.")]
    public async Task A_command_that_is_not_understood_names_the_problem_and_opens_nothing(string commandLine, string problem)
    {
        var tool = Command(open: _ => throw new InvalidOperationException("The store must not be opened."));

        Assert.Equal(1, await tool.RunAsync(commandLine.Split(' ')));

        Assert.Contains(problem, _err.ToString(), StringComparison.Ordinal);
        Assert.Contains("AkmlSql.Engine.exe team " + commandLine.Split(' ')[0], _err.ToString(), StringComparison.Ordinal);
        Assert.Empty(_service.Calls);
    }

    [Fact]
    public async Task A_config_file_that_does_not_exist_is_named_instead_of_using_an_empty_store()
    {
        using var fresh = new TeamTestKit(create: false);

        Assert.Equal(1, await Command($"{OwnerPassword}\n{Passphrase}\n", open: _ => fresh.Services).RunAsync(
            new[] { "on", "--owner", "khamis", "--config", fresh.Location.ConfigPath! }));

        Assert.Contains("The config file was not found: " + fresh.Location.ConfigPath, _err.ToString(), StringComparison.Ordinal);
        Assert.False(Directory.Exists(fresh.Location.Root));
    }

    [Fact]
    public async Task A_config_that_is_not_a_file_path_is_named()
    {
        var tool = Command(open: config => TeamServices.Create(TeamStoreLocator.Resolve(config), webMode: true));

        Assert.Equal(1, await tool.RunAsync(new[] { "status", "--config", @"C:\" }));

        Assert.Contains(@"The config file (--config) cannot be used: C:\", _err.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task On_says_which_secret_it_waits_for()
    {
        Assert.Equal(0, await Run($"{OwnerPassword}\n{Passphrase}\n", "on", "--owner", "khamis"));
        var first = _out.ToString();
        Assert.True(first.IndexOf("Owner password (standard input):", StringComparison.Ordinal) >= 0);
        Assert.True(first.IndexOf("Backup passphrase (standard input):", StringComparison.Ordinal) > first.IndexOf("Owner password", StringComparison.Ordinal));

        await Run("", "off", "--yes");
        _out.GetStringBuilder().Clear();
        Assert.Equal(0, await Run($"{OwnerPassword}\n", "on"));
        Assert.Contains("Owner password for khamis (standard input):", _out.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("passphrase", _out.ToString(), StringComparison.OrdinalIgnoreCase);

        // Nothing is asked for when the answer is known already.
        _out.GetStringBuilder().Clear();
        Assert.Equal(3, await Run("", "on"));
        Assert.Equal(string.Empty, _out.ToString());
    }

    /// <summary><c>on</c> turned Team mode on with the owner it had and did not say that another one was asked for.</summary>
    [Theory]
    [InlineData("--owner", "somebodyelse")]
    [InlineData("--owner", "dina")]
    [InlineData("--display", "Somebody Else")]
    public async Task On_refuses_another_owner_once_there_is_one(string option, string value)
    {
        Assert.Equal(0, await Run($"{OwnerPassword}\n{Passphrase}\n", "on", "--owner", "khamis", "--display", "Mohamed Khamis"));
        _kit.AddUser("dina", BuiltInRoles.Developer);
        await Run("", "off", "--yes");
        _out.GetStringBuilder().Clear();

        Assert.Equal(1, await Run($"{OwnerPassword}\n", "on", option, value));

        Assert.Contains("The owner is khamis. --owner and --display are only for the first time.", _err.ToString(), StringComparison.Ordinal);
        Assert.Equal(string.Empty, _out.ToString());
        _kit.Services.Mode.Refresh();
        Assert.Equal(TeamStates.Off, _kit.Services.Mode.State);

        // The command of the first time, run again, asks for nothing else than what is there.
        Assert.Equal(0, await Run($"{OwnerPassword}\n", "on", "--owner", "KHAMIS", "--display", "Mohamed Khamis"));
    }

    [Theory]
    [InlineData(5, 10, "active", "dina is unlocked.")]
    [InlineData(5, -10, "active", "dina was not locked. The count of failed sign-ins was cleared.")]
    [InlineData(0, null, "active", "dina was not locked.")]
    [InlineData(0, null, "disabled", "The account is disabled")]
    public async Task Unlock_says_what_it_found(int failed, int? lockedForMinutes, string status, string answer)
    {
        var user = _kit.AddUser("dina", BuiltInRoles.Developer);
        _kit.Exec("UPDATE users SET failed_count = $f, locked_until_utc = $t, status = $s WHERE id = $u", ("$f", failed),
            ("$t", lockedForMinutes is { } m ? TeamStore.Iso(_kit.Now.AddMinutes(m)) : (object)DBNull.Value), ("$s", status), ("$u", user));

        Assert.Equal(0, await Run("", "unlock", "--user", "dina"));

        Assert.Contains(answer, _out.ToString(), StringComparison.Ordinal);
        Assert.Equal(answer.Contains("is unlocked"), _out.ToString().Contains("is unlocked"));
        Assert.Contains(_audit.Entries, e => e.Event == AuditEvents.Support("unlock"));
    }

    [Fact]
    public async Task Status_writes_the_last_backup_as_the_administration_pages_do()
    {
        _kit.Exec("UPDATE backup_status SET last_success_utc = '2026-12-29T18:28:38.2197012+00:00' WHERE id = 1");

        Assert.Equal(0, await Run("", "status"));

        Assert.Contains("Last backup: 2026-12-29 18:28 UTC" + Environment.NewLine, _out.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_unknown_verb_prints_the_usage()
    {
        Assert.Equal(1, await Run("", "frobnicate"));
        Assert.Contains("team status", _err.ToString(), StringComparison.Ordinal);
    }

    /// <summary>Asking how the tool is used needs no elevation: only a verb the tool has opens the store (review R25).</summary>
    [Theory]
    [InlineData("help")]
    [InlineData("--help")]
    [InlineData("frobnicate")]
    public async Task What_is_not_a_verb_prints_the_usage_and_never_opens_the_store(string word)
    {
        var tool = Command(open: _ => throw new UnauthorizedAccessException("The store must not be opened."));

        Assert.Equal(1, await tool.RunAsync(new[] { word, "--config", @"C:\somewhere\config.json" }));

        Assert.Contains("team status", _err.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain(TeamSupportCommand.ElevationText, _err.ToString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("on")]
    [InlineData("off")]
    [InlineData("reset-password")]
    [InlineData("unlock")]
    public async Task No_verb_but_restore_touches_the_service(string verb)
    {
        var user = _kit.AddUser("eli", BuiltInRoles.Developer);
        if (verb == "off") await Run($"{OwnerPassword}\n{Passphrase}\n", "on", "--owner", "khamis");

        var args = verb switch
        {
            "on" => new[] { "on", "--owner", "khamis" },
            "off" => new[] { "off", "--yes" },
            _ => new[] { verb, "--user", "eli" },
        };
        await Run($"{OwnerPassword}\n{Passphrase}\n", args);

        Assert.Empty(_service.Calls);
        Assert.NotNull(user);
    }

    [Fact]
    public async Task Every_verb_is_audited_as_support_and_bumps_the_epoch()
    {
        var user = _kit.AddUser("finn", BuiltInRoles.Developer);

        var before = Epoch();
        await Run($"{OwnerPassword}\n{Passphrase}\n", "on", "--owner", "khamis");
        _kit.Services.Mode.Refresh();
        Assert.True(Epoch() > before);
        Assert.Contains(_audit.Entries, e => e.Event == AuditEvents.Support("on") && e.Username == @"SERVER\admin");
        Assert.Contains(_audit.Entries, e => e.Event == AuditEvents.TeamEnabled && e.Username == TeamModeService.SupportActor);

        before = Epoch();
        await Run("", "unlock", "--user", "finn");
        _kit.Services.Mode.Refresh();
        Assert.True(Epoch() > before);
        Assert.Contains(_audit.Entries, e => e.Event == AuditEvents.Support("unlock") && e.Target == "user:" + user);

        await Run("", "off", "--yes");
        Assert.Contains(_audit.Entries, e => e.Event == AuditEvents.Support("off"));
        Assert.Contains(_audit.Entries, e => e.Event == AuditEvents.TeamDisabled && e.Username == TeamModeService.SupportActor);
    }

    private sealed class FakeServiceControl : IServiceControl
    {
        public List<string> Calls { get; } = new();

        public bool Exists() => true;

        public Task StopAsync(TimeSpan wait) { Calls.Add("stop"); return Task.CompletedTask; }

        public Task StartAsync(TimeSpan wait) { Calls.Add("start"); return Task.CompletedTask; }
    }
}
