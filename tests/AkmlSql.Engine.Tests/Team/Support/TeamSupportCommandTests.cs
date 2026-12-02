using AkmlSql.Core.Ipc.Messages;
using AkmlSql.Core.Team;
using AkmlSql.Engine.Team;
using AkmlSql.Engine.Team.Accounts;
using AkmlSql.Engine.Team.Audit;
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

    [Fact]
    public async Task On_with_a_weak_password_exits_2_and_prints_the_problems()
    {
        var code = await Run($"short\n{Passphrase}\n", "on", "--owner", "khamis");

        Assert.Equal(2, code);
        Assert.Contains(PasswordPolicy.TooShortText(12), _err.ToString(), StringComparison.Ordinal);
        Assert.Equal(TeamStates.Never, _kit.Services.Mode.State);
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
        Assert.False(_kit.Services.Sessions.Check(session, user).IsValid);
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

    [Fact]
    public async Task An_unknown_verb_prints_the_usage()
    {
        Assert.Equal(1, await Run("", "frobnicate"));
        Assert.Contains("team status", _err.ToString(), StringComparison.Ordinal);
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
