using AkmlSql.Core;
using AkmlSql.Core.Ipc.Messages;
using AkmlSql.Core.Team;
using AkmlSql.Web.Services;
using AkmlSql.Web.Tests.Bridge;
using Xunit;

namespace AkmlSql.Web.Tests.Team;

/// <summary>
/// Spec 048 (T119, T128, web-ui.md §8, research R19): the saved connections the Connect to database dialog lists. With Team
/// mode off they are this browser's, as before. With it on they are the account's on the AKML server — the shared ones granted
/// to it (read-only here) and its personal ones — and nothing is written to the browser.
/// </summary>
public sealed class TeamSavedConnectionStoreTests
{
    private readonly InMemoryIndexedDbAdapter _db = new();
    private readonly FakeTeamAccount _account = new();
    private readonly FakeTeamConnections _team = new();
    private readonly TeamSavedSqlConnectionStore _store;

    public TeamSavedConnectionStoreTests()
    {
        _store = new TeamSavedSqlConnectionStore(new SavedSqlConnectionStore(_db), _account, _team);
        _team.SharedList.Add(new SharedConnectionSummaryDto
        {
            Id = "s1", Name = "Sales (prod)", Kind = ConnectionKinds.SqlServer, Server = "sql01", DefaultDatabase = "Sales",
            AllowedDatabases = new[] { "Sales", "SalesArchive" }, Level = GrantLevels.Read,
        });
        _team.PersonalList.Add(new PersonalConnectionDto
        {
            Id = "p9", Name = "My dev box", Kind = ConnectionKinds.SqlServer, Server = "devbox", Port = 1444, Database = "Scratch",
            Login = "me", HasRememberedPassword = true, Options = "{\"encrypt\":true,\"trustServerCertificate\":true}", RowVersion = 4,
        });
    }

    private static SavedSqlConnection Typed() => new() { Name = "Laptop", Server = "localhost", Database = "master", WindowsAuth = false, Login = "sa" };

    [Fact]
    public async Task Saving_and_reopening_a_PostgreSql_connection_preserves_its_TLS_settings()
    {
        _account.As("ana", TeamPermissions.ConnectionsPersonal);
        var row = new SavedSqlConnection { Kind = DatabaseKind.PostgreSql, Name = "Analytics", Server = "pg01",
            Login = "ana", SslMode = "verify-full", RootCertificatePath = @"C:\certs\team-ca.crt" };
        await _store.AddAsync(row);
        var saved = await _store.GetAsync(row.Id);
        Assert.Equal(row.SslMode, saved!.SslMode);
        Assert.Equal(row.RootCertificatePath, saved.RootCertificatePath);
    }

    [Fact]
    public async Task Without_team_mode_the_rows_are_the_browsers()
    {
        await _store.AddAsync(Typed());

        Assert.Single(await _store.ListAsync());
        Assert.NotEmpty(await _db.ListAsync(StoreNames.SavedSqlConnections));
        Assert.Empty(_team.Saves);
    }

    [Fact]
    public async Task With_team_mode_the_shared_and_personal_connections_are_listed()
    {
        _account.As("ana", TeamPermissions.RunRead);

        var rows = await _store.ListAsync();

        var shared = Assert.Single(rows, r => r.IsShared);
        Assert.Equal(("shared:s1", "s1", GrantLevels.Read), (shared.Id, shared.SharedConnectionId, shared.GrantLevel));
        Assert.Equal(new[] { "Sales", "SalesArchive" }, shared.AllowedDatabases);
        Assert.Null(shared.Login);
        var personal = Assert.Single(rows, r => !r.IsShared);
        Assert.Equal(("p9", "p9", "devbox,1444", "me"), (personal.Id, personal.PersonalConnectionId, personal.Server, personal.Login));
        Assert.True(personal.RememberPassword);
        Assert.True(personal.TrustServerCertificate);
    }

    [Fact]
    public async Task With_team_mode_nothing_is_written_to_the_browser()
    {
        _account.As("dev", TeamPermissions.ConnectionsPersonal);
        var row = Typed();

        await _store.AddAsync(row);
        await _store.SetActiveIdAsync(row.Id);

        Assert.Empty(await _db.ListAsync(StoreNames.SavedSqlConnections));
        var (action, dto, password, _) = Assert.Single(_team.Saves);
        Assert.Equal(PersonalConnectionActions.Add, action);
        Assert.Null(password);
        Assert.Equal(("Laptop", "localhost", "sa", ConnectionKinds.SqlServer), (dto.Name, dto.Server, dto.Login, dto.Kind));
        Assert.Equal(row.Id, row.PersonalConnectionId);
        Assert.Equal(row.Id, await _store.GetActiveIdAsync());
    }

    [Fact]
    public async Task A_shared_connection_cannot_be_changed_or_removed_from_the_browser()
    {
        _account.As("ana", TeamPermissions.RunRead);
        var shared = (await _store.ListAsync()).Single(r => r.IsShared);

        var update = await Assert.ThrowsAsync<InvalidOperationException>(() => _store.UpdateAsync(shared));
        var remove = await Assert.ThrowsAsync<InvalidOperationException>(() => _store.RemoveAsync(shared.Id));

        Assert.Equal(TeamSavedSqlConnectionStore.ManagedByAdministrator, update.Message);
        Assert.Equal(TeamSavedSqlConnectionStore.ManagedByAdministrator, remove.Message);
        Assert.Empty(_team.Saves);
    }

    [Fact]
    public async Task A_personal_connection_is_updated_with_its_row_version_and_removed_on_the_server()
    {
        _account.As("dev", TeamPermissions.ConnectionsPersonal);
        var personal = (await _store.ListAsync()).Single(r => !r.IsShared);
        _team.PersonalList.Single().RowVersion++; // Another tab updated the cached definition after the form opened.
        personal.Database = "Other";

        await _store.UpdateAsync(personal);
        await _store.RemoveAsync(personal.Id);

        Assert.Equal(PersonalConnectionActions.Update, _team.Saves[0].Action);
        Assert.Equal((4, "Other"), (_team.Saves[0].Connection.RowVersion, _team.Saves[0].Connection.Database));
        Assert.Equal(PersonalConnectionActions.Remove, _team.Saves[1].Action);
        Assert.Empty(_team.PersonalList);
    }

    [Fact]
    public void A_binding_of_a_shared_row_needs_no_password_and_names_the_connection()
    {
        var shared = TeamSavedSqlConnectionStore.FromShared(_team.SharedList[0]);

        var binding = ConnectionBinding.FromSaved(shared, "SalesArchive");

        Assert.True(binding.NeedsNoPassword);
        Assert.Equal("s1", binding.SharedConnectionId);
        var target = binding.ToTarget();
        Assert.Equal(("s1", "SalesArchive"), (target.SharedConnectionId, target.Database));
        Assert.True(target.IsTeamConnection);
    }
}
