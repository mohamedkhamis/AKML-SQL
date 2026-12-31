using AkmlSql.Core;
using AkmlSql.Core.Ipc.Messages;
using AkmlSql.Core.Team;
using AkmlSql.Formatting.Profiles;
using AkmlSql.Web.Services;
using AkmlSql.Web.Services.Settings;
using AkmlSql.Web.Tests.Bridge;
using Xunit;

namespace AkmlSql.Web.Tests.Team;

public sealed class LegacyImportTests
{
    private sealed class ThemeApplier : IThemeApplier
    {
        public Task ApplyAsync(ThemeMode mode) => Task.CompletedTask;
        public Task ForgetAsync() => Task.CompletedTask;
    }
    /// <summary>The account's snippets as the engine keeps them; <see cref="OnSave"/> can refuse one or lose the link.</summary>
    private sealed class AccountSnippets(ISnippetStore inner) : ISnippetStore
    {
        internal Action<WebSnippet>? OnSave;
        public Task<IReadOnlyList<WebSnippet>> ListAsync() => inner.ListAsync();
        public Task<IReadOnlyList<WebSnippet>> ListAsync(DatabaseKind kind) => inner.ListAsync(kind);
        public Task<WebSnippet?> GetByIdAsync(string id) => inner.GetByIdAsync(id);
        public Task<WebSnippet?> GetByShortcodeAsync(string shortcode) => inner.GetByShortcodeAsync(shortcode);
        public Task<WebSnippet?> GetByShortcodeAsync(string shortcode, DatabaseKind kind) => inner.GetByShortcodeAsync(shortcode, kind);
        public Task SaveAsync(WebSnippet snippet) { OnSave?.Invoke(snippet); return inner.SaveAsync(snippet); }
        public Task DeleteAsync(string id) => inner.DeleteAsync(id);
        public event Action? Changed { add => inner.Changed += value; remove => inner.Changed -= value; }
    }
    private static WebSnippet Snippet(string shortcode, string title, string body, int kind = 0, string? id = null) =>
        new() { Metadata = new() { Id = id ?? Guid.NewGuid().ToString("N"), Shortcode = shortcode, Title = title, Kind = kind }, Body = new[] { body } };
    private sealed class NoDownloads : IFileDownloader
    {
        public Task DownloadTextAsync(string fileName, string mimeType, string text, bool withBom) => Task.CompletedTask;
    }
    private sealed class Setup : IDisposable
    {
        internal readonly InMemoryIndexedDbAdapter Db = new();
        internal readonly FakeTeamAccount Team = new();
        internal readonly FakeTeamAdminClient Admin = new();
        internal readonly FakeTeamConnections Connections = new() { CanAddPersonal = true };
        internal readonly ManualPreferenceTime Clock = new();
        internal readonly BrowserUserData User;
        internal ThemeService Theme = null!;
        internal ProfileStore Profiles = null!;
        internal AccountSnippets Snippets = null!;
        internal object Import = null!;
        internal QueryTabs Tabs = null!;
        internal readonly FakeEngineBridge Bridge = new();
        internal IDisposable Sync = null!;
        internal Setup() { Team.As("ana", TeamPermissions.ConnectionsPersonal); User = new(Db, new ConnectionStore(Db), new InMemoryWebCryptoWrapper()); }
        /// <summary>The account's styles are on the server, as in Team mode; it answers with what <see cref="Engine"/> says.</summary>
        internal bool StylesOnEngine;
        internal readonly StyleEngine Engine = new();
        /// <summary>The style that was active in this browser.</summary>
        internal string LegacyActive = "legacy-style";
        internal async Task Prepare()
        {
            await new ThemeService(Db, new ThemeApplier()).SetAsync(ThemeMode.Dark);
            var style = new FormattingProfile(); style.Metadata.Name = "Legacy style";
            var legacyProfiles = new ProfileStore(Db);
            await legacyProfiles.SaveAsync("legacy-style", style);
            await legacyProfiles.SetActiveIdAsync(LegacyActive);
            await new SnippetStore(Db).SaveAsync(new() { Metadata = new() { Id = "legacy-snippet", Shortcode = "legacy", Title = "Legacy snippet" }, Body = new[] { "SELECT 42;" } });
            await new SavedSqlConnectionStore(Db).AddAsync(new() { Name = "Legacy connection", Server = "sql01", Database = "Sales", WindowsAuth = false, Login = "ana", TrustServerCertificate = true });
            await Db.SelectUserDatabaseAsync("AkmlSqlWeb.u.0123456789abcdef");
            if (StylesOnEngine)
            {
                Bridge.EngineCapabilities = new[] { "styles.sqlprompt.v1" };
                Bridge.LastHandshake = new() { TeamMode = "on" };
                Bridge.RequestAnswer = Engine.Answer;
                Bridge.SetState(BridgeState.Open);
            }
            Theme = new(Db, new ThemeApplier()); var editor = new EditorSettingsStore(Db); Profiles = StylesOnEngine ? new(Db, Bridge) : new(Db); Snippets = new(new SnippetStore(Db));
            var queries = new ExecutionSettingsStore(Db); var analysis = new AnalysisSettingsStore(Db);
            var portability = new SettingsPortabilityService(new ISettingsSection[] { new GeneralSettingsSection(Theme), new EditorSettingsSection(editor),
                new FormatSettingsSection(Profiles), new QueriesSettingsSection(queries), new CodeAnalysisSettingsSection(analysis) });
            var syncType = typeof(ITeamAccount).Assembly.GetType("AkmlSql.Web.Services.PreferencesSync"); Assert.NotNull(syncType);
            Sync = (IDisposable)Activator.CreateInstance(syncType!, Admin, portability, Db, Theme, editor, queries, analysis, Profiles, Clock)!;
            await (Task)syncType!.GetMethod("StartAsync")!.Invoke(Sync, null)!;
            Bridge.SetState(BridgeState.Open);
            Tabs = OpenTabs(Db);
            var type = typeof(ITeamAccount).Assembly.GetType("AkmlSql.Web.Services.LegacyImport"); Assert.NotNull(type);
            Import = Activator.CreateInstance(type!, Db, User, Team, portability, Profiles, Snippets, Connections, Sync, Bridge, Tabs)!;
        }
        internal static QueryTabs OpenTabs(IIndexedDbAdapter db, EditorSessionStore? store = null) => new(store ?? new(db), new SqlConnectionService(new FakeEngineBridge(), new FakeDiagnosticsRingBuffer()),
            new FakeDialogService(), new FakeNotificationService(), new NoDownloads());
        internal async Task<object?> Offer()
        {
            var task = (Task)Import.GetType().GetMethod("PrepareAsync")!.Invoke(Import, null)!; await task;
            return task.GetType().GetProperty("Result")!.GetValue(task);
        }
        internal Task Act(string method) => (Task)Import.GetType().GetMethod(method)!.Invoke(Import, null)!;
        public void Dispose() => Sync?.Dispose();
    }
    private sealed class StyleEngine
    {
        internal readonly Dictionary<string, string> Saved = new(StringComparer.OrdinalIgnoreCase);
        /// <summary>Asked before the listing answers: what goes wrong with it, if anything.</summary>
        internal Func<Exception?> OnList = () => null;
        internal object? Answer(int type, object request)
        {
            switch (request)
            {
                case ProfileListRequest:
                    if (OnList() is { } wrong) throw wrong;
                    return new ProfileListResponse { Profiles = Saved.Keys.Select(n => new ProfileInfo { Name = n, IsSqlPromptStyle = true }).ToArray() };
                case ProfileGetRequest get:
                    return Saved.TryGetValue(get.Name, out var json)
                        ? new ProfileGetResponse { Success = true, Name = get.Name, ProfileJson = json, IsSqlPromptStyle = true }
                        : new ProfileGetResponse { Success = false };
                case ProfileSaveRequest save:
                    Saved[save.Name] = save.ProfileJson;
                    return new ProfileSaveResponse { Success = true };
                default:
                    return null;
            }
        }
    }

    // UI test 2026-12-29, SI-4: a server that did not answer the list of styles for 15 s cost a style, and the question was over.
    [Theory]
    [InlineData("slow")]
    [InlineData("ended")]
    public async Task A_style_is_not_skipped_because_the_server_did_not_list_its_styles(string how)
    {
        using var s = new Setup { StylesOnEngine = true };
        await s.Prepare();
        var asked = 0;
        s.Engine.OnList = () => ++asked > 1 ? null : how == "slow" ? new TaskCanceledException() : new EngineRefusedException(TeamAccessTexts.SessionEnded);

        await Assert.ThrowsAsync<EngineLinkLostException>(() => ((ILegacyImport)s.Import).ImportAsync());
        Assert.Equal(LegacyImportRecord.InProgress, (await s.User.GetLegacyImportAsync())!.Decision);

        var result = await ((ILegacyImport)s.Import).ImportAsync();

        Assert.Equal(0, result.Skipped);
        Assert.Equal("Legacy style", Assert.Single(s.Engine.Saved).Key);
    }

    [Fact]
    public async Task An_unanswered_check_of_the_new_name_stops_the_import_as_well()
    {
        using var s = new Setup { StylesOnEngine = true };
        await s.Prepare();
        var asked = 0;
        s.Engine.OnList = () => ++asked == 2 ? new TaskCanceledException() : null;   // the store lists again before it saves

        await Assert.ThrowsAsync<EngineLinkLostException>(() => ((ILegacyImport)s.Import).ImportAsync());

        Assert.Equal(0, (await ((ILegacyImport)s.Import).ImportAsync()).Skipped);
        Assert.Single(s.Engine.Saved);
    }

    // A server that refuses the list answers the same at the next try: the style is skipped, and the rest goes on.
    [Fact]
    public async Task A_refused_list_of_styles_skips_the_style_and_goes_on()
    {
        using var s = new Setup { StylesOnEngine = true };
        await s.Prepare();
        s.Engine.OnList = () => new EngineRefusedException("You don't have permission to read styles.");

        var result = await ((ILegacyImport)s.Import).ImportAsync();

        Assert.Equal("style", Assert.Single(result.SkippedItems).Kind);
        Assert.Contains("permission", result.SkippedItems[0].Reason);
        Assert.Single(s.Connections.Saves);
    }

    // SI-4: "No code (A snippet shortcode cannot contain a path)", for a snippet without a shortcode.
    [Fact]
    public async Task A_snippet_without_a_usable_shortcode_is_skipped_with_the_real_reason()
    {
        using var s = new Setup();
        await new SnippetStore(s.Db).SaveAsync(Snippet("", "No code", "SELECT 1;"));
        await new SnippetStore(s.Db).SaveAsync(Snippet(new string('x', 161), "Long code", "SELECT 1;"));
        await s.Prepare();

        var result = await ((ILegacyImport)s.Import).ImportAsync();

        Assert.Equal(new[] { "it has no shortcode", "its shortcode is longer than 160 characters" }, result.SkippedItems.Select(i => i.Reason).Order());
        Assert.Contains(result.SkippedItems, i => i.Name == "No code" && i.Reason == "it has no shortcode");
        Assert.Equal(new[] { "legacy=Legacy snippet" }, await OwnShortcodes(s));
    }

    // SN-2: two snippets with the same text and other defaults counted as one, and what this browser had was not brought along.
    [Theory]
    [InlineData("default", 1)]
    [InlineData("tooltip", 1)]
    [InlineData("description", 1)]
    [InlineData("surrounds", 1)]
    [InlineData("variable description", 0)]   // the server does not keep that one
    [InlineData("nothing", 0)]
    public async Task A_snippet_that_differs_in_more_than_its_text_is_brought_along(string what, int added)
    {
        WebSnippet Vars(string id, string? d, string? tip, string? text, bool surrounds, string? note)
        {
            var x = Snippet("vsame", "Top rows", "SELECT TOP 10 * FROM $table$;", id: id);
            x.Variables = new[] { new WebSnippetVariable { Name = "table", Default = d, Tooltip = tip, Description = note } };
            x.Metadata.Description = text; x.Metadata.SurroundsWith = surrounds;
            return x;
        }
        using var s = new Setup();
        await new SnippetStore(s.Db).SaveAsync(Vars("old", what == "default" ? "dbo.Orders" : null, what == "tooltip" ? "which one" : null,
            what == "description" ? "My long description" : null, what == "surrounds", what == "variable description" ? "note" : null));
        await s.Prepare();
        await s.Snippets.SaveAsync(Vars("new", "", "", "", false, null));   // the server sends empty texts for missing ones

        var result = await ((ILegacyImport)s.Import).ImportAsync();

        Assert.Equal(1 - added, result.AlreadyThere);
        Assert.Equal(added, result.Renamed.Count);
    }

    [Fact]
    public async Task The_offer_counts_the_global_data_and_not_now_is_remembered_without_copying_or_deleting_it()
    {
        using var s = new Setup(); await s.Prepare(); var offer = await s.Offer(); Assert.NotNull(offer);
        Assert.Equal(1, offer!.GetType().GetProperty("Styles")!.GetValue(offer));
        Assert.Equal(1, offer.GetType().GetProperty("Snippets")!.GetValue(offer));
        Assert.Equal(1, offer.GetType().GetProperty("Connections")!.GetValue(offer));
        Assert.Equal("AkmlSqlWeb.u.0123456789abcdef", s.Db.SelectedUserDatabase);
        await s.Act("DeclineAsync");
        Assert.Equal(LegacyImportRecord.Declined, (await s.User.GetLegacyImportAsync())!.Decision);
        Assert.Null(await s.Offer());
        Assert.Empty((await s.Profiles.ListAsync()).Where(p => p.Origin != ProfileOrigin.BuiltIn));
        Assert.Equal(1, s.Db.Count(StoreNames.SharedDatabase, StoreNames.Snippets));
        Assert.Empty(s.Connections.Saves);
    }
    [Fact]
    public async Task Import_copies_the_counted_items_to_this_account_and_pushes_only_allowed_settings()
    {
        using var s = new Setup(); await s.Prepare(); await s.Offer();
        Assert.Equal(new LegacyImportResult(5, 0), await ((ILegacyImport)s.Import).ImportAsync());
        Assert.Equal(LegacyImportRecord.Imported, (await s.User.GetLegacyImportAsync())!.Decision);
        Assert.Null(await s.Offer()); Assert.Equal(ThemeMode.Dark, s.Theme.Current);
        Assert.Contains(await s.Profiles.ListAsync(), p => p.Name == "Legacy style");
        var importedStyle = Assert.Single(await s.Profiles.ListAsync(), p => p.Name == "Legacy style");
        Assert.Equal(importedStyle.Id, await s.Profiles.GetActiveIdAsync());
        Assert.Contains(await s.Snippets.ListAsync(), p => p.Metadata.Title == "Legacy snippet");
        Assert.Equal("Legacy connection", Assert.Single(s.Connections.Saves).Connection.Name);
        using var options = System.Text.Json.JsonDocument.Parse(Assert.Single(s.Connections.Saves).Connection.Options!);
        Assert.True(options.RootElement.GetProperty("trustServerCertificate").GetBoolean());
        Assert.Contains(s.Admin.PreferenceRequests, r => r.Action == "set");
        Assert.Equal(1, s.Db.Count(StoreNames.SharedDatabase, StoreNames.Snippets));
    }
    /// <summary>UI test 2026-12-29, RT-22: the active style was one of the engine's, which is not among the imported ones, and Khamis Style became the active one.</summary>
    [Theory]
    [InlineData("engine:Compact", "engine:Compact")]
    [InlineData("engine:Not here", ProfileStore.DefaultActiveId)]
    public async Task An_active_style_of_the_engine_stays_active(string before, string after)
    {
        using var s = new Setup { StylesOnEngine = true, LegacyActive = before };
        s.Engine.Saved["Compact"] = "{}";
        await s.Prepare();
        await s.Offer();

        await ((ILegacyImport)s.Import).ImportAsync();

        Assert.Equal(after, await s.Profiles.GetActiveIdAsync());
    }

    [Fact]
    public async Task Retrying_after_the_last_write_keeps_each_item_and_the_active_style_once()
    {
        using var s = new Setup();
        await s.Prepare();
        var existing = new FormattingProfile();
        existing.Metadata.Name = "Legacy style";
        await s.Profiles.SaveAsync("existing", existing);
        var import = (ILegacyImport)s.Import;
        await import.ImportAsync();
        var active = await s.Profiles.GetActiveIdAsync();
        Assert.Single(await s.Profiles.ListAsync(), p => p.Name == "Legacy style (imported 2)");
        await s.Profiles.RenameAsync(active!, "My renamed style");
        await s.Db.DeleteAsync(StoreNames.TeamAuth, "legacyImport");

        await import.ImportAsync();

        Assert.DoesNotContain(await s.Profiles.ListAsync(), p => p.Name == "Legacy style (imported 2)");
        Assert.Single(await s.Profiles.ListAsync(), p => p.Name == "My renamed style");
        Assert.Equal(active, await s.Profiles.GetActiveIdAsync());
        Assert.Single(await s.Snippets.ListAsync(), p => p.Metadata.Title == "Legacy snippet");
        Assert.Single(s.Connections.PersonalList);
    }

    [Fact]
    public async Task Connections_are_skipped_when_the_account_cannot_add_personal_connections()
    {
        using var s = new Setup(); s.Team.As("ana", TeamPermissions.RunRead); s.Connections.CanAddPersonal = false;
        await s.Prepare(); await s.Offer(); await s.Act("ImportAsync");
        Assert.Empty(s.Connections.Saves);
        Assert.Equal(LegacyImportRecord.Imported, (await s.User.GetLegacyImportAsync())!.Decision);
    }

    private static async Task<List<string>> OwnShortcodes(Setup s) =>
        (await s.Snippets.ListAsync()).Where(p => !p.IsBuiltIn).Select(p => p.Metadata.Shortcode + "=" + p.Metadata.Title).OrderBy(p => p, StringComparer.Ordinal).ToList();

    // UI test 2026-12-29, SI-4: one refused snippet kept every later one, and all connections, from being imported.
    [Fact]
    public async Task A_refused_item_is_skipped_and_the_rest_is_imported()
    {
        using var s = new Setup();
        await new SnippetStore(s.Db).SaveAsync(Snippet("a/b", "Refused", "SELECT 1;"));
        await new SnippetStore(s.Db).SaveAsync(Snippet("zz", "After it", "SELECT 2;"));
        await s.Prepare();
        s.Snippets.OnSave = x => { if (x.Metadata.Shortcode.Contains('/')) throw new InvalidOperationException("A snippet shortcode cannot contain a path."); };

        var result = await ((ILegacyImport)s.Import).ImportAsync();

        Assert.Equal((6, 1), (result.Imported, result.Skipped));
        Assert.Equal(new[] { "legacy=Legacy snippet", "zz=After it" }, await OwnShortcodes(s));
        Assert.Single(s.Connections.Saves);
        Assert.Equal(LegacyImportRecord.Imported, (await s.User.GetLegacyImportAsync())!.Decision);
    }

    // SI-4: "Don't import" after an import that stopped was not remembered, so the question came back at every load.
    [Fact]
    public async Task Not_now_ends_the_question_after_an_import_that_stopped()
    {
        using var s = new Setup(); await s.Prepare();
        s.Snippets.OnSave = _ => throw new OperationCanceledException();
        await Assert.ThrowsAnyAsync<Exception>(() => ((ILegacyImport)s.Import).ImportAsync());
        Assert.Equal(LegacyImportRecord.InProgress, (await s.User.GetLegacyImportAsync())!.Decision);

        await s.Act("DeclineAsync");

        Assert.Equal(LegacyImportRecord.Declined, (await s.User.GetLegacyImportAsync())!.Decision);
        Assert.Null(await s.Offer());
    }

    // SN-2, case A: the account's own snippet was replaced by the old one of this browser.
    [Fact]
    public async Task A_snippet_whose_shortcode_the_account_uses_gets_a_free_one()
    {
        using var s = new Setup();
        await new SnippetStore(s.Db).SaveAsync(Snippet("MySel", "Old one from this PC", "SELECT 'old';"));
        await s.Prepare();
        await s.Snippets.SaveAsync(Snippet("mysel", "Current one", "SELECT 'current';"));

        await ((ILegacyImport)s.Import).ImportAsync();

        Assert.Equal(new[] { "MySel_2=Old one from this PC", "legacy=Legacy snippet", "mysel=Current one" }, await OwnShortcodes(s));
    }

    // SN-2, case B: of two snippets with one shortcode in this browser only one arrived.
    [Fact]
    public async Task Two_snippets_of_this_browser_with_one_shortcode_both_arrive()
    {
        using var s = new Setup();
        await new SnippetStore(s.Db).SaveAsync(Snippet("twin", "Twin one", "SELECT 1;", id: "t1"));
        await new SnippetStore(s.Db).SaveAsync(Snippet("twin", "Twin two", "SELECT 2;", id: "t2"));
        await new SnippetStore(s.Db).SaveAsync(Snippet("topn", "Top", "SELECT TOP 5 1;", id: "k0"));
        await new SnippetStore(s.Db).SaveAsync(Snippet("topn", "Limit", "SELECT 1 LIMIT 5;", kind: 1, id: "k1"));
        await s.Prepare();

        var result = await ((ILegacyImport)s.Import).ImportAsync();

        // WD-2: "topn" for SQL Server and "topn" for PostgreSQL are no clash: the editor offers those of the tab's own kind.
        var codes = (await s.Snippets.ListAsync()).Where(p => !p.IsBuiltIn).Select(p => p.Metadata.Shortcode).OrderBy(p => p, StringComparer.Ordinal);
        Assert.Equal(new[] { "legacy", "topn", "topn", "twin", "twin_2" }, codes);
        Assert.Equal(new[] { "twin_2" }, result.Renamed.Select(r => r.To));
    }

    /// <summary>WD-2: a shortcode taken for both kinds of server was named twice with the same words.</summary>
    [Fact]
    public async Task A_shortcode_taken_for_both_kinds_of_server_is_told_apart_in_the_message()
    {
        using var s = new Setup();
        await new SnippetStore(s.Db).SaveAsync(Snippet("both", "Old one", "SELECT TOP 1 1;"));
        await new SnippetStore(s.Db).SaveAsync(Snippet("both", "Old one for PostgreSQL", "SELECT 1 LIMIT 1;", kind: 1));
        await new SnippetStore(s.Db).SaveAsync(Snippet("one", "Old single", "SELECT 3;"));
        await s.Prepare();
        await s.Snippets.SaveAsync(Snippet("both", "Current one", "SELECT 'current';"));
        await s.Snippets.SaveAsync(Snippet("both", "Current for PostgreSQL", "SELECT 2;", kind: 1));
        await s.Snippets.SaveAsync(Snippet("one", "Current single", "SELECT 4;"));

        var text = LegacyImportText.For(await ((ILegacyImport)s.Import).ImportAsync()).Replace("\u2068", "").Replace("\u2069", "");

        Assert.Contains("both (SQL Server) is now both_2", text);
        Assert.Contains("both (PostgreSQL) is now both_2", text);
        Assert.Contains("one is now one_2", text);   // one kind only: nothing to tell apart
    }

    /// <summary>UI test 2026-12-29, WD-2: a free shortcode is looked for among the snippets of the same kind of server only.</summary>
    [Fact]
    public async Task A_shortcode_the_account_uses_for_the_other_kind_of_server_is_kept()
    {
        using var s = new Setup();
        await new SnippetStore(s.Db).SaveAsync(Snippet("mysel", "PostgreSQL one", "SELECT 1 LIMIT 1;", kind: 1));
        await new SnippetStore(s.Db).SaveAsync(Snippet("other", "SQL Server one", "SELECT TOP 1 1;"));
        await s.Prepare();
        await s.Snippets.SaveAsync(Snippet("mysel", "Current one", "SELECT 'current';"));
        await s.Snippets.SaveAsync(Snippet("other", "Current for PostgreSQL", "SELECT 2;", kind: 1));

        var result = await ((ILegacyImport)s.Import).ImportAsync();

        Assert.Empty(result.Renamed);
        Assert.Equal(new[] { "legacy=Legacy snippet", "mysel=Current one", "mysel=PostgreSQL one", "other=Current for PostgreSQL", "other=SQL Server one" }, await OwnShortcodes(s));
    }

    // SI-4: a lost link stops the import, says so, and the next try adds nothing twice.
    [Fact]
    public async Task A_lost_link_stops_the_import_and_the_next_try_adds_nothing_twice()
    {
        using var s = new Setup();
        await new SnippetStore(s.Db).SaveAsync(Snippet("zz", "Second", "SELECT 2;"));
        await s.Prepare();
        // The answer to the first snippet is lost: it was saved, the browser never heard of it. The link is back at once.
        s.Snippets.OnSave = x =>
        {
            s.Snippets.OnSave = null;
            s.Snippets.SaveAsync(x).GetAwaiter().GetResult();
            s.Bridge.SetState(BridgeState.Reconnecting);
            s.Bridge.SetState(BridgeState.Open);
            throw new InvalidOperationException("No engine is connected.");
        };
        await Assert.ThrowsAsync<EngineLinkLostException>(() => ((ILegacyImport)s.Import).ImportAsync());
        Assert.Empty(s.Connections.Saves);

        var result = await ((ILegacyImport)s.Import).ImportAsync();

        Assert.Equal((6, 0), (result.Imported, result.Skipped));
        Assert.Equal(new[] { "legacy=Legacy snippet", "zz=Second" }, await OwnShortcodes(s));
        Assert.Single(await s.Profiles.ListAsync(), p => p.Name == "Legacy style");
        Assert.Equal(LegacyImportRecord.Imported, (await s.User.GetLegacyImportAsync())!.Decision);
    }

    // SI-4: a session that ends during the import is no refused item. The engine answers on the open link and closes it after that.
    [Fact]
    public async Task A_session_that_ends_at_the_last_item_does_not_end_the_question()
    {
        using var s = new Setup(); await s.Prepare();
        s.Snippets.OnSave = _ => throw new EngineRefusedException(TeamAccessTexts.SessionEnded);

        await Assert.ThrowsAsync<EngineLinkLostException>(() => ((ILegacyImport)s.Import).ImportAsync());

        Assert.Equal(LegacyImportRecord.InProgress, (await s.User.GetLegacyImportAsync())!.Decision);
        Assert.NotNull(await s.Offer());
    }

    // SI-4: a second tab that still shows the question after the first one answered it.
    [Fact]
    public async Task An_import_answered_in_another_tab_says_so_and_copies_nothing()
    {
        using var s = new Setup(); await s.Prepare(); await s.Offer();
        await s.User.SaveLegacyImportAsync(new() { Decision = LegacyImportRecord.Declined, UserId = s.Team.Account!.UserId, UserDb = s.Db.SelectedUserDatabase });

        var result = await ((ILegacyImport)s.Import).ImportAsync();

        Assert.True(result.AnsweredElsewhere);
        Assert.Empty(s.Connections.Saves);
    }

    // SI-4: and it need not wait for a press: the tab looks when it is shown again.
    [Fact]
    public async Task A_question_that_is_open_in_a_second_tab_learns_of_the_answer()
    {
        using var s = new Setup(); await s.Prepare(); await s.Offer();
        int told = 0;
        await ((ILegacyImport)s.Import).WatchAnswerAsync(() => { told++; return Task.CompletedTask; });

        await s.Team.LookAgainAsync!();
        Assert.Equal(0, told);   // nobody has answered
        await s.User.SaveLegacyImportAsync(new() { Decision = LegacyImportRecord.InProgress, UserId = s.Team.Account!.UserId, UserDb = s.Db.SelectedUserDatabase });
        await s.Team.LookAgainAsync!();
        Assert.Equal(0, told);   // an import that is running, or stopped, can still be gone on with here
        await s.User.SaveLegacyImportAsync(new() { Decision = LegacyImportRecord.Declined, UserId = s.Team.Account!.UserId, UserDb = s.Db.SelectedUserDatabase });
        await s.Team.LookAgainAsync!();
        Assert.Equal(1, told);
    }

    // SN-2: the owner's account starts with a copy of the single user's snippets; importing them again must not double them.
    [Fact]
    public async Task A_snippet_the_account_has_word_for_word_is_not_added_again()
    {
        using var s = new Setup(); await s.Prepare();
        await s.Snippets.SaveAsync(Snippet("legacy", "Legacy snippet", "SELECT 42;", id: "copied-by-the-server"));

        var result = await ((ILegacyImport)s.Import).ImportAsync();

        Assert.Equal((4, 0, 1), (result.Imported, result.Skipped, result.AlreadyThere));
        Assert.Equal(new[] { "legacy=Legacy snippet" }, await OwnShortcodes(s));
    }

    // SI-2: the open query tabs were not offered, and gone after Team mode was turned on.
    private static async Task ClassicTabs(Setup s, params (string? Name, string Text)[] documents)
    {
        using var store = new EditorSessionStore(s.Db);
        var tabs = Setup.OpenTabs(s.Db, store);
        await tabs.LoadAsync();
        foreach (var (name, text) in documents)
        {
            var tab = tabs.Active is { IsEmpty: true } empty ? empty : (await tabs.NewAsync(null, null, name))!;
            tab.Text = text;
            tab.Document.OnTextChanged(text);
            await tabs.PersistAsync(tab);
        }
        await store.FlushAsync();
    }

    [Fact]
    public async Task The_open_query_tabs_are_named_in_the_offer_and_arrive_with_their_text()
    {
        using var s = new Setup();
        await ClassicTabs(s, (null, "SELECT 1 AS first_unsaved;"), (null, "   "), ("Orders", "SELECT 2 AS second_unsaved;"));
        await s.Prepare();
        await s.Tabs.LoadAsync();   // the editor is there already, under the question

        var offer = (LegacyImportOffer)(await s.Offer())!;
        Assert.Equal(new[] { "SQLQuery1", "Orders" }, offer.Tabs);
        var result = await ((ILegacyImport)s.Import).ImportAsync();

        Assert.Equal((7, 0), (result.Imported, result.Skipped));
        Assert.Equal(new[] { "SQLQuery1", "Orders" }, s.Tabs.Tabs.Select(t => t.Name));
        Assert.Equal(new[] { "SELECT 1 AS first_unsaved;", "SELECT 2 AS second_unsaved;" }, s.Tabs.Tabs.Select(t => t.Text));
        Assert.All(s.Tabs.Tabs, t => Assert.True(t.IsModified));
        Assert.All(s.Tabs.Tabs, t => Assert.Null(t.Session.Binding));
        Assert.Equal("SQLQuery1", s.Tabs.Active!.Name);
        Assert.True(s.Tabs.Next >= 3, "a number of before is not handed out again");
        // After the reload they are still there, and the originals too.
        var reopened = Setup.OpenTabs(s.Db);
        await reopened.LoadAsync();
        Assert.Equal(new[] { "SQLQuery1", "Orders" }, reopened.Tabs.Select(t => t.Name));
        Assert.Equal(4, s.Db.Count(StoreNames.SharedDatabase, StoreNames.EditorTabs));
    }

    [Fact]
    public async Task The_tabs_arrive_once_even_when_the_link_is_lost_during_the_import()
    {
        using var s = new Setup();
        await ClassicTabs(s, (null, "SELECT 1 AS first_unsaved;"));
        await s.Prepare();
        s.Snippets.OnSave = _ => throw new EngineLinkLostException();
        await Assert.ThrowsAsync<EngineLinkLostException>(() => ((ILegacyImport)s.Import).ImportAsync());
        Assert.Equal("SELECT 1 AS first_unsaved;", Assert.Single(s.Tabs.Tabs).Text);
        s.Snippets.OnSave = null;

        await ((ILegacyImport)s.Import).ImportAsync();

        Assert.Equal("SELECT 1 AS first_unsaved;", Assert.Single(s.Tabs.Tabs).Text);
    }

    [Fact]
    public async Task Not_now_brings_no_tab_and_keeps_the_originals()
    {
        using var s = new Setup();
        await ClassicTabs(s, (null, "SELECT 1 AS first_unsaved;"));
        await s.Prepare(); await s.Tabs.LoadAsync(); await s.Offer();

        await s.Act("DeclineAsync");

        Assert.True(Assert.Single(s.Tabs.Tabs).IsEmpty);
        Assert.Equal(2, s.Db.Count(StoreNames.SharedDatabase, StoreNames.EditorTabs));
    }

    // SI-2, decided by the owner on 2026-12-30: AI agents are never brought over; the offer only counts them.
    [Fact]
    public async Task Ai_agents_are_counted_and_stay_behind()
    {
        using var s = new Setup();
        var vault = new AiKeyVault(s.Db, new InMemoryWebCryptoWrapper());
        await vault.SaveAgentAsync(new() { Id = "a1", ProviderId = "openai", DisplayName = "Mine" }, "not-a-real-key");
        await s.Db.SetAsync(StoreNames.AiKeys, "_active", "\"a1\"");
        await s.Prepare();

        Assert.Equal(1, ((LegacyImportOffer)(await s.Offer())!).AiAgents);
        await ((ILegacyImport)s.Import).ImportAsync();

        Assert.Empty(await s.Db.ListAsync(StoreNames.AiKeys));
        Assert.Equal(2, s.Db.Count(StoreNames.SharedDatabase, StoreNames.AiKeys));
    }

    [Theory]
    [InlineData(1, "Imported 1 item.")]
    [InlineData(5, "Imported 5 items.")]
    public void The_result_counts_in_plain_words(int imported, string text) =>
        Assert.Equal(text, LegacyImportText.For(new LegacyImportResult(imported, 0)));

    [Fact]
    public void The_result_names_what_was_skipped_and_what_was_renamed()
    {
        var text = LegacyImportText.For(new LegacyImportResult(2, 2)
        {
            AlreadyThere = 1,
            SkippedItems = new[] { new LegacyImportSkip("snippet", "a/b", "A snippet shortcode cannot contain a path.") },
            Renamed = new[] { new LegacyImportRename("mysel", "mysel_2") },
        }).Replace("\u2068", "").Replace("\u2069", "");

        Assert.Equal("Imported 2 items. 1 item was already in your account. A shortcode was taken, so mysel is now mysel_2. " +
            "Skipped 2 items: snippet a/b (A snippet shortcode cannot contain a path); 1 setting that cannot be used here. The originals are kept in this browser.", text);
    }
}
