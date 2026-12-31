using AkmlSql.Core.Ipc;
using AkmlSql.Core.Ipc.Messages;
using AkmlSql.Core.Team;
using AkmlSql.Engine.Team;
using AkmlSql.Engine.Team.Audit;
using AkmlSql.Engine.Tests.Pairing;
using AkmlSql.Engine.Tests.Team.Handlers;
using Xunit;

namespace AkmlSql.Engine.Tests.Team.Audit;

/// <summary>
/// UI test 2026-12-29, AD-5: an entry about a person, role, connection, folder or saved query carries its name. Everything is
/// read here without the Directory, as for a role or folder that is gone.
/// </summary>
[Collection(BridgeConnectionCollection.Name)]
public sealed class AuditNamesInEntriesTests : IDisposable
{
    private static readonly AuditNames NoDirectory = new(null, null);
    private readonly TeamEngineHarness _h = new(captureAudit: false);
    public void Dispose() => _h.Dispose();

    private T Reply<R, T>(int type, R request) where T : class => _h.Send<R, T>(_h.OwnerSession, type, request)!;
    private AuditEntryDto Newest(string name) => ((AuditLog)_h.Team.Audit).Search(new() { Limit = 1000 }).Entries.First(e => e.Event == name);
    private RoleDto Role(string name) => Reply<RoleAdminRequest, RoleAdminResponse>(MessageTypes.RoleAdminRequest,
        new() { Action = RoleAdminActions.Create, Role = new() { Name = name, Permissions = new[] { TeamPermissions.RunRead } } }).Roles[0];
    private UserAdminResponse Users(UserAdminRequest request) => Reply<UserAdminRequest, UserAdminResponse>(MessageTypes.UserAdminRequest, request);

    [Theory]
    [InlineData(UserAdminActions.Disable, AuditEvents.UserDisabled)]
    [InlineData(UserAdminActions.ResetPassword, AuditEvents.PasswordReset)]
    [InlineData(UserAdminActions.RequirePasswordChange, AuditEvents.PasswordChangeRequired)]
    [InlineData(UserAdminActions.SignOutEverywhere, AuditEvents.SessionEnded)]
    public void An_account_event_names_the_account_it_is_about(string action, string auditEvent)
    {
        var (id, _, _) = _h.SignedInUser("nora", BuiltInRoles.Analyst);
        _h.Kit.Exec("UPDATE users SET display_name = 'Nora Newbie' WHERE id = $id", ("$id", id));

        Assert.True(Users(new() { Action = action, UserId = id, TemporaryPassword = "another temporary phrase" }).Ok);

        var entry = ((AuditLog)_h.Team.Audit).Search(new() { Limit = 1000 }).Entries.First(e => e.Event == auditEvent && e.Target == "user:" + id);
        Assert.Equal("Nora Newbie (nora)", NoDirectory.Target(entry));
    }

    [Fact]
    public void Changed_roles_are_named_also_after_the_role_is_deleted()
    {
        var role = Role("Reporting");
        var created = Users(new() { Action = UserAdminActions.Create, TemporaryPassword = "temporary violet harbor",
            User = new() { Username = "ana", DisplayName = "Ana", RoleIds = new[] { role.Id } } }).Users[0];
        Assert.True(Users(new() { Action = UserAdminActions.Update, UserId = created.Id,
            User = new() { Username = "ana", DisplayName = "Ana", RoleIds = new[] { BuiltInRoles.Analyst }, RowVersion = created.RowVersion } }).Ok);
        Assert.True(Reply<RoleAdminRequest, RoleAdminResponse>(MessageTypes.RoleAdminRequest, new() { Action = RoleAdminActions.Delete, RoleId = role.Id }).Ok);

        Assert.Equal(new[] { "Role: Reporting" }, NoDirectory.Changes(Newest(AuditEvents.UserCreated)).Select(c => c.ToString()));
        Assert.Equal(new[] { "Role added: Analyst", "Role removed: Reporting" }, NoDirectory.Changes(Newest(AuditEvents.UserUpdated)).Select(c => c.ToString()));
        Assert.Equal("Reporting", NoDirectory.Target(Newest(AuditEvents.RoleDeleted)));
    }

    [Fact]
    public void Connection_access_says_who_was_given_what()
    {
        var (nora, _, _) = _h.SignedInUser("nora", BuiltInRoles.Analyst);
        var connection = Reply<SharedConnectionAdminRequest, SharedConnectionAdminResponse>(MessageTypes.SharedConnectionAdminRequest,
            new() { Action = SharedConnectionAdminActions.Create, Connection = new() { Name = "Reports", Server = "localhost", DefaultDatabase = "tempdb", AuthMode = SharedConnectionAuthModes.EngineWindows } }).Connections[0];
        void Grant(params ConnectionGrantDto[] grants) => Assert.True(Reply<SharedConnectionAdminRequest, SharedConnectionAdminResponse>(MessageTypes.SharedConnectionAdminRequest,
            new() { Action = SharedConnectionAdminActions.SetGrants, ConnectionId = connection.Id, Grants = grants }).Ok);
        Grant(new ConnectionGrantDto { PrincipalId = BuiltInRoles.Analyst, Level = GrantLevels.Read }, new ConnectionGrantDto { PrincipalId = BuiltInRoles.Developer, Level = GrantLevels.Read });
        Grant(new ConnectionGrantDto { PrincipalId = BuiltInRoles.Developer, Level = GrantLevels.Full },
            new ConnectionGrantDto { PrincipalType = PrincipalTypes.User, PrincipalId = nora, Level = GrantLevels.Read });

        var entry = Newest(AuditEvents.ConnectionGrantsChanged);
        Assert.Equal("Reports", NoDirectory.Target(entry));
        Assert.Contains(NoDirectory.Changes(entry), c => c.Kind == "Added" && c.Name.EndsWith("(nora)", StringComparison.Ordinal) && c.Detail == "read only");
        Assert.Contains("Changed: Developer (role), read only before, full access now", NoDirectory.Changes(entry).Select(c => c.ToString()));
        Assert.Contains("Removed: Analyst (role), read only before", NoDirectory.Changes(entry).Select(c => c.ToString()));
        Assert.Contains(nora, entry.Details);   // the record keeps the id
    }

    [Fact]
    public void Folder_access_names_the_folder_and_the_people()
    {
        var folder = Reply<LibraryActionRequest, LibraryActionResponse>(MessageTypes.LibraryActionRequest,
            new() { Action = LibraryActions.CreateFolder, Shared = true, Name = "Month end" }).Folder!;
        Assert.True(Reply<FolderGrantsRequest, FolderGrantsResponse>(MessageTypes.FolderGrantsRequest,
            new() { Action = "set", FolderId = folder.Id, Grants = new[] { new FolderGrantDto { PrincipalId = BuiltInRoles.Analyst } } }).Ok);

        var entry = Newest(AuditEvents.FolderGrantsChanged);
        Assert.Equal("Month end", NoDirectory.Target(entry));
        Assert.Equal(new[] { "Added: Analyst (role), can view" }, NoDirectory.Changes(entry).Select(c => c.ToString()));
    }

    [Fact]
    public void An_opened_saved_query_says_which_and_whose()
    {
        var (id, _, _) = _h.SignedInUser("ana", BuiltInRoles.Developer);
        var query = _h.Team.Library.Act(new(id, false), new() { Action = LibraryActions.SaveAs, Name = "Salaries", SqlText = "SELECT 1;" }).Query!;
        Reply<LibraryRequest, LibraryResponse>(MessageTypes.LibraryRequest, new() { Action = LibraryReadActions.Get, ForUserId = id, QueryId = query.Id });

        var entry = Newest(AuditEvents.ReviewQuery);
        Assert.Equal("Salaries", NoDirectory.Target(entry));
        Assert.EndsWith("(ana)", NoDirectory.TargetOwner(entry));
    }

    /// <summary>Details above 64 KB are left out whole. The names must never be what makes the record of a change disappear.</summary>
    [Fact]
    public void Names_that_do_not_fit_are_left_out_and_the_record_stays()
    {
        var (id, _, _) = _h.SignedInUser("nora", BuiltInRoles.Analyst);
        _h.Kit.Exec("UPDATE users SET display_name = $n WHERE id = $id", ("$n", new string('ل', 100)), ("$id", id));
        var grants = Enumerable.Range(0, 600).Select(_ => new { type = "user", id, level = "read" }).ToArray();
        _h.Team.Audit.Write(new() { Event = AuditEvents.ConnectionGrantsChanged, Outcome = AuditOutcomes.Succeeded, Target = "connection:none",
            Details = System.Text.Json.JsonSerializer.Serialize(new { before = Array.Empty<object>(), after = grants }) });

        var entry = Newest(AuditEvents.ConnectionGrantsChanged);
        Assert.NotNull(entry.Details);
        Assert.Contains(id, entry.Details);
    }

    /// <summary>
    /// The names of some hundred people took the folder's own name with them, and longer lists the whole record. What the entry is
    /// about always stays; then all ids; then who was given or lost access.
    /// </summary>
    [Theory]
    [InlineData(300, 1, false)]
    [InlineData(500, 1, true)]
    [InlineData(500, 100, true)]
    public void A_change_of_a_long_list_of_people_still_says_which_folder_and_who(int before, int removed, bool shortened)
    {
        var folder = Reply<LibraryActionRequest, LibraryActionResponse>(MessageTypes.LibraryActionRequest,
            new() { Action = LibraryActions.CreateFolder, Shared = true, Name = "Month end" }).Folder!;
        _h.Kit.Exec("""
            WITH RECURSIVE n(i) AS (SELECT 1 UNION ALL SELECT i + 1 FROM n WHERE i < $many)
            INSERT INTO users (id, username, username_key, display_name, created_utc)
            SELECT printf('%032d', i), 'member' || i, 'MEMBER' || i, $name, '2026-12-03T00:00:00Z' FROM n
            """, ("$many", before), ("$name", new string('ل', 40)));
        var had = Enumerable.Range(1, before).Select(i => new { PrincipalType = "user", PrincipalId = i.ToString("D32"), Access = "view" }).ToArray();
        _h.Team.Audit.Write(new() { Event = AuditEvents.FolderGrantsChanged, Outcome = AuditOutcomes.Succeeded, Target = "folder:" + folder.Id,
            Details = System.Text.Json.JsonSerializer.Serialize(new { before = had, after = had.Take(before - removed) }) });

        var entry = Newest(AuditEvents.FolderGrantsChanged);
        Assert.Equal("Month end", NoDirectory.Target(entry));
        Assert.Equal(removed, NoDirectory.Changes(entry).Count);
        Assert.All(NoDirectory.Changes(entry), c => Assert.Equal("Removed", c.Kind));
        // The ids of everybody while they fit; else only who is concerned, by name, and how many are not.
        Assert.Equal(!shortened, entry.Details!.Contains(had[0].PrincipalId));
        Assert.Contains(had[^1].PrincipalId, entry.Details);
        Assert.Equal(shortened, entry.Details.Contains("\"unchanged\":" + (before - removed)));
        Assert.Equal(shortened, NoDirectory.Changes(entry)[^1].Name.EndsWith($" (member{before})", StringComparison.Ordinal));
    }

    [Fact]
    public void A_change_too_long_for_the_log_keeps_the_name_and_the_reason()
    {
        var folder = Reply<LibraryActionRequest, LibraryActionResponse>(MessageTypes.LibraryActionRequest,
            new() { Action = LibraryActions.CreateFolder, Shared = true, Name = "Month end" }).Folder!;
        var grants = Enumerable.Range(0, 1200).Select(i => new { type = "user", id = Guid.NewGuid().ToString("N"), level = "read" });
        _h.Team.Audit.Write(new() { Event = AuditEvents.FolderGrantsChanged, Outcome = AuditOutcomes.Refused, Target = "folder:" + folder.Id,
            Details = System.Text.Json.JsonSerializer.Serialize(new { before = Array.Empty<object>(), after = grants, reason = "Not today." }) });

        var entry = Newest(AuditEvents.FolderGrantsChanged);
        Assert.Equal("Month end", NoDirectory.Target(entry));
        Assert.Contains("Not today.", entry.Details);
        Assert.Equal(new[] { "Details: too long to be kept" }, NoDirectory.Changes(entry).Select(c => c.ToString()));
    }

    [Fact]
    public void An_entry_about_nothing_nameable_is_stored_as_it_was()
    {
        _h.Team.Audit.Write(new() { Event = AuditEvents.GridApplied, Outcome = AuditOutcomes.Succeeded, Target = "dbo.Orders", Details = "{\"edits\":2}" });
        _h.Team.Audit.Write(new() { Event = AuditEvents.UserDisabled, Outcome = AuditOutcomes.Succeeded, Target = "user:nobody" });

        Assert.Equal("{\"edits\":2}", Newest(AuditEvents.GridApplied).Details);
        Assert.Null(Newest(AuditEvents.UserDisabled).Details);
    }
}
