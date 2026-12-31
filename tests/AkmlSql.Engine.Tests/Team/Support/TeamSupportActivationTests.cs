using AkmlSql.Core.Ipc.Messages;
using AkmlSql.Engine.History;
using AkmlSql.Engine.Team;
using AkmlSql.Engine.Team.Content;
using AkmlSql.Engine.Team.Support;
using AkmlSql.Engine.Tests.Pairing;
using AkmlSql.Engine.Tests.Team.Content;
using Microsoft.Data.Sqlite;
using Xunit;

namespace AkmlSql.Engine.Tests.Team.Support;

/// <summary>
/// Spec 048 (storage-and-backup.md §1 and §4, research R4/R22; review R02): the first activation copies the classic history, styles
/// and snippets <em>of the engine account</em> to the owner. The support tool runs as whoever started it, so its first
/// <c>team on</c> must copy nothing and record no step: the engine that hosts the store runs the steps itself, once — at its
/// next poll when it is running, when it starts when it was not.
/// </summary>
[Collection(BridgeConnectionCollection.Name)]
public sealed class TeamSupportActivationTests : IDisposable
{
    private const string OwnerPassword = "owner violet harbor lamp";
    private const string Passphrase = "backup passphrase long";

    private readonly TeamTestKit _kit = new(create: false);
    private readonly List<TeamServices> _opened = new();
    private readonly Profile _engineAccount;
    private readonly Profile _administrator;

    public TeamSupportActivationTests()
    {
        _engineAccount = new Profile(Path.Combine(_kit.Folder, "profile-engine-account"), "engine");
        _administrator = new Profile(Path.Combine(_kit.Folder, "profile-administrator"), "admin");
        UseProfile(_kit.Services, _engineAccount);
    }

    public void Dispose()
    {
        foreach (var services in _opened) services.Dispose();
        _kit.Dispose();
    }

    /// <summary>Another process on the same store: its own services, reading <paramref name="profile"/> as its account's.</summary>
    private TeamServices Open(Profile profile)
    {
        var services = TeamServices.Create(_kit.Location, webMode: true, keyProtector: new TeamTestKit.TestKeyProtector(),
            clock: () => _kit.Now, kdfIterations: 1_000);
        UseProfile(services, profile);
        _opened.Add(services);
        return services;
    }

    private static void UseProfile(TeamServices services, Profile profile)
    {
        services.ActivationSteps.Clear();
        services.ActivationSteps.Add(new CopyClassicHistoryStep(() => profile.HistoryPath));
        services.ActivationSteps.Add(new CopyClassicContentStep(() => profile.Styles, () => profile.Snippets));
    }

    /// <summary>The tool as an administrator runs it: its own process, so its own services over the same store.</summary>
    private async Task<int> RunToolAsync(string input, params string[] args)
    {
        var error = new StringWriter();
        var tool = new TeamSupportCommand(new StringReader(input), new StringWriter(), error, _ => Open(_administrator),
            new NoService(), () => @"SERVER\administrator");
        var code = await tool.RunAsync(args);
        Assert.True(code == 0, $"team {string.Join(' ', args)} exited {code}: {error}");
        return code;
    }

    private Task TurnOnWithTheToolAsync() => RunToolAsync($"{OwnerPassword}\n{Passphrase}\n", "on", "--owner", "khamis");

    [Fact]
    public async Task The_tools_first_on_copies_nothing_and_leaves_the_steps_to_the_engine()
    {
        await _engineAccount.SeedAsync();
        await _administrator.SeedAsync();

        await TurnOnWithTheToolAsync();

        Assert.Empty(ActivationRows());
        Assert.Empty(await HistoryTextsAsync());
        Assert.False(Directory.Exists(Path.Combine(_kit.Location.UsersFolder, TeamStore.OwnerUserId)));
    }

    [Fact]
    public async Task A_running_engine_runs_the_steps_once_at_its_next_poll_from_its_own_account()
    {
        await _engineAccount.SeedAsync();
        await _administrator.SeedAsync();
        var engine = _kit.Services.Mode;
        Assert.Equal(TeamStates.Never, engine.State);

        await TurnOnWithTheToolAsync();
        await engine.PollAsync();
        await engine.LastClearing;

        Assert.Equal(TeamStates.On, engine.State);
        Assert.Equal(new[] { "activation:copy-classic-content", "activation:copy-classic-history" }, ActivationRows());
        Assert.Equal(new[] { _engineAccount.Sql }, await HistoryTextsAsync());
        Assert.Equal(new[] { "engine.akmlstyle" }, OwnerFiles("styles"));
        Assert.Equal(new[] { "engine.akmlsnippet" }, OwnerFiles("snippets"));

        // Later polls, and a later start of the engine, add nothing.
        await _engineAccount.AddHistoryAsync("SELECT 'after the copy'");
        await engine.PollAsync();
        await Open(_engineAccount).Mode.StartPollingAsync(TimeSpan.FromHours(1));
        Assert.Equal(new[] { _engineAccount.Sql }, await HistoryTextsAsync());
    }

    [Fact]
    public async Task An_engine_that_was_stopped_runs_the_steps_when_it_starts()
    {
        await _engineAccount.SeedAsync();
        await _administrator.SeedAsync();
        await TurnOnWithTheToolAsync();

        var engine = Open(_engineAccount);
        Assert.Empty(ActivationRows());   // building the services copies nothing: the tool builds them too
        await engine.Mode.StartPollingAsync(TimeSpan.FromHours(1));

        Assert.Equal(new[] { "activation:copy-classic-content", "activation:copy-classic-history" }, ActivationRows());
        Assert.Equal(new[] { _engineAccount.Sql }, await HistoryTextsAsync());
        Assert.Equal(new[] { "engine.akmlstyle" }, OwnerFiles("styles"));
        Assert.Equal(new[] { "engine.akmlsnippet" }, OwnerFiles("snippets"));
    }

    [Fact]
    public async Task The_steps_are_still_owed_after_the_tool_turned_team_mode_on_and_off_between_two_polls()
    {
        await _engineAccount.SeedAsync();
        var engine = _kit.Services.Mode;

        await TurnOnWithTheToolAsync();
        await RunToolAsync("", "off", "--yes");
        await engine.PollAsync();
        await engine.LastClearing;

        Assert.Equal(TeamStates.Off, engine.State);
        Assert.Equal(new[] { _engineAccount.Sql }, await HistoryTextsAsync());
    }

    [Fact]
    public async Task No_later_verb_of_the_tool_runs_a_step_the_engine_still_owes()
    {
        await _administrator.SeedAsync();
        await TurnOnWithTheToolAsync();

        await RunToolAsync("", "status");
        await RunToolAsync("", "unlock", "--user", "khamis");

        Assert.Empty(ActivationRows());
        Assert.False(Directory.Exists(Path.Combine(_kit.Location.UsersFolder, TeamStore.OwnerUserId)));
    }

    [Fact]
    public async Task A_step_that_fails_at_a_poll_is_tried_again_at_the_next()
    {
        await _engineAccount.SeedAsync();
        var flaky = new FlakyStep();
        _kit.Services.ActivationSteps.Add(flaky);
        var engine = _kit.Services.Mode;

        await TurnOnWithTheToolAsync();
        await engine.PollAsync();
        await engine.LastClearing;
        Assert.Equal(TeamStates.On, engine.State);   // the transition is applied whatever the copy does
        Assert.DoesNotContain("activation:" + flaky.Name, ActivationRows());

        await engine.PollAsync();

        Assert.Contains("activation:" + flaky.Name, ActivationRows());
        Assert.Equal(2, flaky.Runs);
        Assert.Equal(new[] { _engineAccount.Sql }, await HistoryTextsAsync());   // the steps before it ran once
    }

    [Fact]
    public async Task A_step_that_keeps_failing_does_not_hold_back_the_steps_after_it()
    {
        await _engineAccount.SeedAsync();
        var broken = new BrokenStep();
        _kit.Services.ActivationSteps.Insert(0, broken);   // in front of the history and the content copies
        var engine = _kit.Services.Mode;

        await TurnOnWithTheToolAsync();
        await engine.PollAsync();
        await engine.LastClearing;

        Assert.Equal(1, broken.Runs);
        Assert.Equal(new[] { "activation:copy-classic-content", "activation:copy-classic-history" }, ActivationRows());
        Assert.Equal(new[] { _engineAccount.Sql }, await HistoryTextsAsync());
        Assert.Equal(new[] { "engine.akmlstyle" }, OwnerFiles("styles"));
        Assert.Equal(new[] { "engine.akmlsnippet" }, OwnerFiles("snippets"));
    }

    [Fact]
    public async Task A_step_that_keeps_failing_is_tried_at_the_next_poll_and_then_less_and_less_often()
    {
        var broken = new BrokenStep();
        _kit.Services.ActivationSteps.Add(broken);
        var engine = _kit.Services.Mode;
        await TurnOnWithTheToolAsync();

        await engine.PollAsync();                               // applies the change: the first try
        await engine.LastClearing;
        await engine.PollAsync();                               // the next poll: the second
        Assert.Equal(2, broken.Runs);

        await engine.PollAsync();                               // the polls go on every 5 s; the step now waits 10 s
        Assert.Equal(2, broken.Runs);
        _kit.Advance(TimeSpan.FromSeconds(10));
        await engine.PollAsync();
        Assert.Equal(3, broken.Runs);
        _kit.Advance(TimeSpan.FromSeconds(19));      // then 20 s
        await engine.PollAsync();
        Assert.Equal(3, broken.Runs);
        _kit.Advance(TimeSpan.FromSeconds(1));
        await engine.PollAsync();
        Assert.Equal(4, broken.Runs);

        // The wait stops growing at 10 minutes: a store that cannot be completed costs one try and one warning per step then.
        for (var i = 0; i < 12; i++)
        {
            _kit.Advance(TeamModeService.ActivationRetryLimit);
            await engine.PollAsync();
        }
        Assert.Equal(16, broken.Runs);
        Assert.DoesNotContain("activation:" + broken.Name, ActivationRows());

        // Once it succeeds it is recorded, and nothing is owed any more.
        broken.Repaired = true;
        _kit.Advance(TeamModeService.ActivationRetryLimit);
        await engine.PollAsync();
        Assert.Contains("activation:" + broken.Name, ActivationRows());
        Assert.True(await engine.RunPendingActivationAsync());
        Assert.Equal(17, broken.Runs);
    }

    [Fact]
    public async Task An_engine_whose_store_was_never_used_owes_nothing_and_creates_nothing()
    {
        var engine = _kit.Services.Mode;   // this kit's store does not exist yet

        await engine.StartPollingAsync(TimeSpan.FromHours(1));
        await engine.PollAsync();

        Assert.False(await engine.RunPendingActivationAsync());
        Assert.False(Directory.Exists(_kit.Location.Root));
    }

    [Fact]
    public async Task An_engine_that_does_not_host_the_web_edition_never_runs_a_step()
    {
        await _engineAccount.SeedAsync();
        await TurnOnWithTheToolAsync();
        // An SSMS-started engine opened over the same store: it keeps the classic paths and never offers Team mode.
        var desktop = TeamServices.Create(_kit.Location, webMode: false, keyProtector: new TeamTestKit.TestKeyProtector(),
            clock: () => _kit.Now, kdfIterations: 1_000);
        UseProfile(desktop, _engineAccount);
        _opened.Add(desktop);

        await desktop.Mode.StartPollingAsync(TimeSpan.FromHours(1));
        await desktop.Mode.PollAsync();

        Assert.False(await desktop.Mode.RunPendingActivationAsync());
        Assert.Empty(ActivationRows());
        Assert.Empty(await HistoryTextsAsync());
    }

    // --- helpers ---------------------------------------------------------------------------------------

    private string[] ActivationRows()
    {
        using var conn = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = _kit.Location.TeamDbPath, Pooling = false }.ToString());
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT key FROM metadata WHERE key LIKE 'activation:%' ORDER BY key";
        using var reader = cmd.ExecuteReader();
        var keys = new List<string>();
        while (reader.Read()) keys.Add(reader.GetString(0));
        return keys.ToArray();
    }

    private async Task<string[]> HistoryTextsAsync()
    {
        if (!File.Exists(_kit.Location.HistoryDbPath)) return Array.Empty<string>();
        await using var conn = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = _kit.Location.HistoryDbPath, Pooling = false }.ToString());
        await conn.OpenAsync();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT sql_text FROM history WHERE user_id = 'owner' ORDER BY id";
        await using var reader = await cmd.ExecuteReaderAsync();
        var texts = new List<string>();
        while (await reader.ReadAsync()) texts.Add(reader.GetString(0));
        return texts.ToArray();
    }

    private string[] OwnerFiles(string kind)
    {
        var folder = Path.Combine(_kit.Location.UsersFolder, TeamStore.OwnerUserId, kind);
        return Directory.Exists(folder)
            ? Directory.GetFiles(folder).Select(file => Path.GetFileName(file)!).OrderBy(n => n, StringComparer.Ordinal).ToArray()
            : Array.Empty<string>();
    }

    /// <summary>One Windows account's classic AKML data: a history database, a custom style and a personal snippet.</summary>
    private sealed class Profile(string root, string name)
    {
        public string HistoryPath { get; } = Path.Combine(root, "history", "sqlhistory.db");

        public string Styles { get; } = Path.Combine(root, "profiles");

        public string Snippets { get; } = Path.Combine(root, "snippets", "personal");

        public string Sql { get; } = $"SELECT 'history of the {name} account'";

        public async Task SeedAsync()
        {
            await AddHistoryAsync(Sql);
            Directory.CreateDirectory(Styles);
            File.WriteAllText(Path.Combine(Styles, name + ".akmlstyle"), UserContentTests.Style(name));
            Directory.CreateDirectory(Snippets);
            File.WriteAllText(Path.Combine(Snippets, name + ".akmlsnippet"), UserContentTests.Snippet(name, name));
        }

        public async Task AddHistoryAsync(string sql)
        {
            var classic = new HistoryDatabase(HistoryPath);
            await classic.InitializeAsync();
            await classic.InsertEntryAsync(sql, false, "srv", "db", null, 1, 1, 0, null, null, null, sessionKey: "tab-" + name);
            SqliteConnection.ClearAllPools();
        }
    }

    /// <summary>Fails the first time it runs, as a classic database another process holds would.</summary>
    private sealed class FlakyStep : ITeamActivationStep
    {
        public int Runs { get; private set; }

        public string Name => "test.flaky";

        public void Run(TeamServices team)
        {
            if (++Runs == 1) throw new IOException("The classic database is in use.");
        }
    }

    /// <summary>Fails every time until it is repaired, as a classic database that cannot be read would.</summary>
    private sealed class BrokenStep : ITeamActivationStep
    {
        public int Runs { get; private set; }

        public bool Repaired { get; set; }

        public string Name => "test.broken";

        public void Run(TeamServices team)
        {
            Runs++;
            if (!Repaired) throw new InvalidDataException("The classic database cannot be read.");
        }
    }

    private sealed class NoService : IServiceControl
    {
        public bool Exists() => false;

        public Task StopAsync(TimeSpan wait) => Task.CompletedTask;

        public Task StartAsync(TimeSpan wait) => Task.CompletedTask;
    }
}
