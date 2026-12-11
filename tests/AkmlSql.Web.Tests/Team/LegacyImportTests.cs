using AkmlSql.Core.Team;
using AkmlSql.Formatting.Profiles;
using AkmlSql.Web.Services;
using AkmlSql.Web.Services.Settings;
using Xunit;

namespace AkmlSql.Web.Tests.Team;

public sealed class LegacyImportTests
{
    private sealed class ThemeApplier : IThemeApplier
    {
        public Task ApplyAsync(ThemeMode mode) => Task.CompletedTask;
        public Task ForgetAsync() => Task.CompletedTask;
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
        internal SnippetStore Snippets = null!;
        internal object Import = null!;
        internal IDisposable Sync = null!;
        internal Setup() { Team.As("ana", TeamPermissions.ConnectionsPersonal); User = new(Db, new ConnectionStore(Db), new InMemoryWebCryptoWrapper()); }
        internal async Task Prepare()
        {
            await new ThemeService(Db, new ThemeApplier()).SetAsync(ThemeMode.Dark);
            var style = new FormattingProfile(); style.Metadata.Name = "Legacy style";
            var legacyProfiles = new ProfileStore(Db);
            await legacyProfiles.SaveAsync("legacy-style", style);
            await legacyProfiles.SetActiveIdAsync("legacy-style");
            await new SnippetStore(Db).SaveAsync(new() { Metadata = new() { Id = "legacy-snippet", Shortcode = "legacy", Title = "Legacy snippet" }, Body = new[] { "SELECT 42;" } });
            await new SavedSqlConnectionStore(Db).AddAsync(new() { Name = "Legacy connection", Server = "sql01", Database = "Sales", WindowsAuth = false, Login = "ana", TrustServerCertificate = true });
            await Db.SelectUserDatabaseAsync("AkmlSqlWeb.u.0123456789abcdef");
            Theme = new(Db, new ThemeApplier()); var editor = new EditorSettingsStore(Db); Profiles = new(Db); Snippets = new(Db);
            var queries = new ExecutionSettingsStore(Db); var analysis = new AnalysisSettingsStore(Db);
            var portability = new SettingsPortabilityService(new ISettingsSection[] { new GeneralSettingsSection(Theme), new EditorSettingsSection(editor),
                new FormatSettingsSection(Profiles), new QueriesSettingsSection(queries), new CodeAnalysisSettingsSection(analysis) });
            var syncType = typeof(ITeamAccount).Assembly.GetType("AkmlSql.Web.Services.PreferencesSync"); Assert.NotNull(syncType);
            Sync = (IDisposable)Activator.CreateInstance(syncType!, Admin, portability, Db, Theme, editor, queries, analysis, Profiles, Clock)!;
            await (Task)syncType!.GetMethod("StartAsync")!.Invoke(Sync, null)!;
            var type = typeof(ITeamAccount).Assembly.GetType("AkmlSql.Web.Services.LegacyImport"); Assert.NotNull(type);
            Import = Activator.CreateInstance(type!, Db, User, Team, portability, Profiles, Snippets, Connections, Sync)!;
        }
        internal async Task<object?> Offer()
        {
            var task = (Task)Import.GetType().GetMethod("PrepareAsync")!.Invoke(Import, null)!; await task;
            return task.GetType().GetProperty("Result")!.GetValue(task);
        }
        internal Task Act(string method) => (Task)Import.GetType().GetMethod(method)!.Invoke(Import, null)!;
        public void Dispose() => Sync?.Dispose();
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
}
