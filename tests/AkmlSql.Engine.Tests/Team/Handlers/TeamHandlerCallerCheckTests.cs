using AkmlSql.Core.Ipc.Messages;
using AkmlSql.Core.Team;
using AkmlSql.Engine.Handlers.Team;
using AkmlSql.Engine.Pairing;
using AkmlSql.Engine.Team;
using AkmlSql.Engine.Team.Access;
using AkmlSql.Engine.Team.Audit;
using AkmlSql.Engine.Team.Sessions;
using AkmlSql.Engine.Tests.Pairing;
using Xunit;

namespace AkmlSql.Engine.Tests.Team.Handlers;

/// <summary>
/// Spec 048 (contracts/authorization.md §1; review R01, R05, R12): the Team handlers check the caller themselves and do not
/// lean on the access guard. Every test here calls a handler <b>directly</b>, as if the guard had let the request through:
/// the audit log, backups, preferences and team content need a signed-in user with the permission and Team mode on, and a
/// session that ended when Team mode was turned off counts as signed in for no handler.
/// </summary>
[Collection(BridgeConnectionCollection.Name)]
public sealed class TeamHandlerCallerCheckTests
{
    private const string NoReviewText = "You don't have permission to review activity. Ask an administrator.";
    private const string NoBackupText = "You don't have permission to manage backups. Ask an administrator.";
    private const string SessionEndedText = "Your session has ended. Sign in again.";

    /// <summary>Runs a handler on a bridge connection acting for <paramref name="principal"/>, past the access guard.</summary>
    private static T Direct<T>(TeamPrincipal? principal, Func<Task<T>> handle)
    {
        using (BridgeConnection.Set("sock-" + Guid.NewGuid().ToString("N")))
        {
            BridgeConnection.SetOnServer(true);
            BridgeConnection.SetPrincipal(principal);
            if (principal != null) BridgeConnection.SetAuthenticated(true);
            return handle().GetAwaiter().GetResult();
        }
    }

    private static AuditSearchResponse Audit(TeamEngineHarness h, TeamPrincipal? principal, AuditSearchRequest? request = null) =>
        Direct(principal, () => new AuditSearchHandler(h.Team).HandleAsync(request ?? new AuditSearchRequest { Limit = 100 }, h.Engine.Context, CancellationToken.None));

    private static BackupResponse Backup(TeamEngineHarness h, TeamPrincipal? principal, BackupRequest request) =>
        Direct(principal, () => new BackupHandler(h.Team).HandleAsync(request, h.Engine.Context, CancellationToken.None));

    private static void TurnOff(TeamEngineHarness h)
    {
        var off = h.Team.Mode.DisableAsync(new TeamDisableArgs(TeamStore.OwnerUserId, true, TeamDisableRequest.ConfirmText)).GetAwaiter().GetResult();
        Assert.True(off.Ok, off.Message);
        h.Team.Mode.LastClearing.GetAwaiter().GetResult();
        Assert.Equal(TeamStates.Off, h.Team.Mode.State);
    }

    private static int AuditCount(TeamEngineHarness h, string auditEvent) =>
        ((AuditLog)h.Team.Audit).Search(new AuditSearchRequest { Events = new[] { auditEvent }, Limit = 1 }).Total;

    private static string KeyFile(TeamEngineHarness h) => Path.Combine(h.Kit.Location.KeysFolder, "backup.key");

    private static int Archives(TeamEngineHarness h) =>
        Directory.Exists(h.Kit.Location.DefaultBackupFolder) ? Directory.GetFiles(h.Kit.Location.DefaultBackupFolder).Length : 0;

    // --- AuditSearch (259) ------------------------------------------------------------------------------

    [Fact]
    public void The_audit_handler_reads_nothing_for_anyone_once_team_mode_is_off()
    {
        using var h = new TeamEngineHarness(on: true, captureAudit: false);
        var admin = h.SignedInUser("alice", BuiltInRoles.Administrator);
        Assert.NotEmpty(Audit(h, h.OwnerSession).Entries);   // the owner reads it while Team mode is on
        TurnOff(h);

        foreach (var caller in new[] { null, TeamPrincipal.Owner, h.OwnerSession, admin.Principal })
        {
            var reply = Audit(h, caller, new AuditSearchRequest { Limit = 100, ForExport = true });

            Assert.Empty(reply.Entries);
            Assert.Equal(0, reply.Total);
            Assert.Equal(AccessGuard.TeamModeOffText, reply.Message);
        }
        Assert.Equal(0, AuditCount(h, AuditEvents.AuditExported));
    }

    [Fact]
    public void The_audit_handler_needs_a_signed_in_reviewer_while_team_mode_is_on()
    {
        using var h = new TeamEngineHarness(on: true, captureAudit: false);
        var analyst = h.SignedInUser("anna", BuiltInRoles.Analyst);

        var noPermission = Audit(h, analyst.Principal, new AuditSearchRequest { Limit = 100, ForExport = true });
        var classicOwner = Audit(h, TeamPrincipal.Owner);
        var nobody = Audit(h, null);

        Assert.Empty(noPermission.Entries);
        Assert.Equal(NoReviewText, noPermission.Message);
        Assert.Empty(classicOwner.Entries);
        Assert.Equal(SessionEndedText, classicOwner.Message);
        Assert.Empty(nobody.Entries);
        Assert.Equal(SessionEndedText, nobody.Message);
        Assert.Equal(0, AuditCount(h, AuditEvents.AuditExported));
        Assert.NotEmpty(Audit(h, h.OwnerSession).Entries);
    }

    // --- Backup (257) -----------------------------------------------------------------------------------

    [Fact]
    public void The_backup_handler_does_nothing_for_anyone_once_team_mode_is_off()
    {
        using var h = new TeamEngineHarness(on: true, captureAudit: false);
        var made = Backup(h, h.OwnerSession, new BackupRequest { Action = BackupActions.BackupNow });
        Assert.True(made.Ok, made.Message);
        var archive = Assert.Single(made.Backups).Name;
        TurnOff(h);
        var key = File.ReadAllBytes(KeyFile(h));

        foreach (var caller in new[] { null, TeamPrincipal.Owner, h.OwnerSession })
        {
            foreach (var request in new[]
                     {
                         new BackupRequest { Action = BackupActions.Status },
                         new BackupRequest { Action = BackupActions.List },
                         new BackupRequest { Action = BackupActions.SetPassphrase, Passphrase = "a passphrase only the caller knows" },
                         new BackupRequest { Action = BackupActions.SetFolder, Folder = Path.Combine(h.Kit.Folder, "elsewhere") },
                         new BackupRequest { Action = BackupActions.BackupNow },
                         new BackupRequest { Action = BackupActions.Download, BackupName = archive, Length = 16 },
                     })
            {
                var reply = Backup(h, caller, request);

                Assert.False(reply.Ok, $"{request.Action} was served");
                Assert.Equal(AccessGuard.TeamModeOffText, reply.Message);
                Assert.Null(reply.Status);
                Assert.Empty(reply.Backups);
                Assert.Null(reply.Chunk);
            }
        }
        Assert.Equal(key, File.ReadAllBytes(KeyFile(h)));
        Assert.Equal(1, Archives(h));
        Assert.False(Directory.Exists(Path.Combine(h.Kit.Folder, "elsewhere")));
        Assert.Equal(1, AuditCount(h, AuditEvents.BackupMade));
        Assert.Equal(0, AuditCount(h, AuditEvents.BackupDownloaded));
    }

    [Fact]
    public void The_backup_handler_needs_a_signed_in_manager_while_team_mode_is_on()
    {
        using var h = new TeamEngineHarness(on: true, captureAudit: false);
        var analyst = h.SignedInUser("anna", BuiltInRoles.Analyst);
        var key = File.ReadAllBytes(KeyFile(h));
        var passphrase = new BackupRequest { Action = BackupActions.SetPassphrase, Passphrase = "a passphrase only the caller knows" };

        // A classic connection that outlived the turn-on still carries the owner without a session.
        var classicOwner = Backup(h, TeamPrincipal.Owner, passphrase);
        var noPermission = Backup(h, analyst.Principal, passphrase);
        var nobody = Backup(h, null, passphrase);

        Assert.False(classicOwner.Ok);
        Assert.Equal(SessionEndedText, classicOwner.Message);
        Assert.False(noPermission.Ok);
        Assert.Equal(NoBackupText, noPermission.Message);
        Assert.False(nobody.Ok);
        Assert.Equal(SessionEndedText, nobody.Message);
        Assert.Equal(key, File.ReadAllBytes(KeyFile(h)));
        Assert.True(Backup(h, h.OwnerSession, new BackupRequest { Action = BackupActions.Status }).Ok);
    }

    [Fact]
    public void In_a_store_that_was_never_activated_a_classic_browser_sets_no_backup_passphrase()
    {
        using var h = new TeamEngineHarness(on: false, captureAudit: false);

        var reply = Backup(h, TeamPrincipal.Owner, new BackupRequest { Action = BackupActions.SetPassphrase, Passphrase = "a passphrase only the caller knows" });

        Assert.False(reply.Ok);
        Assert.Equal(AccessGuard.TeamModeOffText, reply.Message);
        Assert.False(h.Team.BackupKey.HasPassphrase);
        Assert.False(File.Exists(KeyFile(h)));
    }

    // --- Preferences (271) and TeamContent (273) ----------------------------------------------------------

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Preferences_and_team_content_are_for_a_signed_in_user_of_team_mode_only(bool turnedOff)
    {
        using var h = new TeamEngineHarness(on: true, captureAudit: false);
        if (turnedOff) TurnOff(h);
        var set = new PreferencesRequest { Action = "set", Key = PreferenceKeys.Settings, Json = "{\"theme\":\"dark\"}" };

        // The owner a classic handshake binds (Team mode off), or a classic connection that outlived the turn-on.
        var stored = Direct(TeamPrincipal.Owner, () => new PreferencesHandler(h.Team).HandleAsync(set, h.Engine.Context, CancellationToken.None));
        var read = Direct(TeamPrincipal.Owner, () => new PreferencesHandler(h.Team).HandleAsync(new PreferencesRequest(), h.Engine.Context, CancellationToken.None));
        var listed = Direct(TeamPrincipal.Owner, () => new TeamContentHandler(h.Team).HandleAsync(new TeamContentRequest(), h.Engine.Context, CancellationToken.None));
        var published = Direct(TeamPrincipal.Owner, () => new TeamContentHandler(h.Team).HandleAsync(
            new TeamContentRequest { Action = TeamContentActions.PublishStyle, Name = "Anything" }, h.Engine.Context, CancellationToken.None));

        Assert.False(stored.Ok);
        Assert.False(read.Ok);
        Assert.False(listed.Ok);
        Assert.False(published.Ok);
        Assert.Null(h.Team.Preferences.Get(TeamStore.OwnerUserId).Json);
    }

    [Fact]
    public void Preferences_and_team_content_still_serve_a_signed_in_user()
    {
        using var h = new TeamEngineHarness(on: true, captureAudit: false);
        var set = new PreferencesRequest { Action = "set", Key = PreferenceKeys.Settings, Json = "{\"theme\":\"dark\"}" };

        var stored = Direct(h.OwnerSession, () => new PreferencesHandler(h.Team).HandleAsync(set, h.Engine.Context, CancellationToken.None));
        var listed = Direct(h.OwnerSession, () => new TeamContentHandler(h.Team).HandleAsync(new TeamContentRequest(), h.Engine.Context, CancellationToken.None));

        Assert.True(stored.Ok);
        Assert.True(listed.Ok, listed.Message);
        Assert.Equal("{\"theme\":\"dark\"}", h.Team.Preferences.Get(TeamStore.OwnerUserId).Json);
    }

    // --- A session that ended with Team mode ---------------------------------------------------------------

    /// <summary>
    /// Turning Team mode off ends every session, but a connection that has not closed yet still carries its principal. The
    /// administration handlers must not take that for a signed-in administrator.
    /// </summary>
    [Fact]
    public void A_session_that_ended_with_team_mode_signs_nobody_in_to_the_administration_handlers()
    {
        using var h = new TeamEngineHarness(on: true, captureAudit: false);
        var ended = h.OwnerSession;
        var users = h.Team.Accounts.List(includeDeleted: true).Count();
        TurnOff(h);
        var ctx = h.Engine.Context;

        var listedUsers = Direct(ended, () => new UserAdminHandler(h.Team).HandleAsync(new UserAdminRequest { Action = UserAdminActions.List }, ctx, CancellationToken.None));
        var createdUser = Direct(ended, () => new UserAdminHandler(h.Team).HandleAsync(new UserAdminRequest
        {
            Action = UserAdminActions.Create, TemporaryPassword = "temporary amber falcon",
            User = new UserEditDto { Username = "mallory", DisplayName = "Mallory", RoleIds = new[] { BuiltInRoles.Administrator } },
        }, ctx, CancellationToken.None));
        var roles = Direct(ended, () => new RoleAdminHandler(h.Team).HandleAsync(new RoleAdminRequest { Action = RoleAdminActions.List }, ctx, CancellationToken.None));
        var policy = Direct(ended, () => new TeamPolicyHandler(h.Team).HandleAsync(new TeamPolicyRequest { Action = "get" }, ctx, CancellationToken.None));
        var connection = Direct(ended, () => new SharedConnectionAdminHandler(h.Team).HandleAsync(new SharedConnectionAdminRequest
        {
            Action = SharedConnectionAdminActions.Create, NewPassword = "Shared-Password-7d1f",
            Connection = new SharedConnectionDto { Name = "Sales", Server = "sql01", DefaultDatabase = "Sales", Login = "reporting" },
        }, ctx, CancellationToken.None));

        Assert.False(listedUsers.Ok);
        Assert.Empty(listedUsers.Users);
        Assert.False(createdUser.Ok);
        Assert.False(roles.Ok);
        Assert.Empty(roles.Roles);
        Assert.False(policy.Ok);
        Assert.Null(policy.Policy);
        Assert.False(connection.Ok);
        Assert.Equal(users, h.Team.Accounts.List(includeDeleted: true).Count());
        Assert.Empty(h.Team.Connections.Shared.List());
    }

    // --- UserAdmin (249) -----------------------------------------------------------------------------------

    /// <summary>
    /// The most dangerous administration handler does not lean on the access guard for its permission either: called
    /// directly by a signed-in user without <c>users.manage</c>, with Team mode on, it lists, creates and resets nothing.
    /// </summary>
    [Fact]
    public void The_user_admin_handler_itself_needs_users_manage()
    {
        using var h = new TeamEngineHarness(on: true, captureAudit: false);
        var analyst = h.SignedInUser("anna", BuiltInRoles.Analyst);
        var ctx = h.Engine.Context;
        var users = h.Team.Accounts.List(includeDeleted: true).Count();
        var owner = h.Team.Accounts.Get(TeamStore.OwnerUserId)!;
        UserAdminResponse Ask(TeamPrincipal? who, UserAdminRequest request) =>
            Direct(who, () => new UserAdminHandler(h.Team).HandleAsync(request, ctx, CancellationToken.None));

        foreach (var attempt in new[]
                 {
                     new UserAdminRequest { Action = UserAdminActions.List },
                     new UserAdminRequest { Action = UserAdminActions.Get, UserId = TeamStore.OwnerUserId },
                     new UserAdminRequest
                     {
                         Action = UserAdminActions.Create, TemporaryPassword = "temporary amber falcon",
                         User = new UserEditDto { Username = "mallory", DisplayName = "Mallory", RoleIds = new[] { BuiltInRoles.Administrator } },
                     },
                     new UserAdminRequest { Action = UserAdminActions.ResetPassword, UserId = TeamStore.OwnerUserId, TemporaryPassword = "temporary amber falcon" },
                     new UserAdminRequest { Action = UserAdminActions.RequirePasswordChange, UserId = TeamStore.OwnerUserId },
                     new UserAdminRequest { Action = UserAdminActions.SignOutEverywhere, UserId = TeamStore.OwnerUserId },
                 })
        {
            var reply = Ask(analyst.Principal, attempt);

            Assert.False(reply.Ok, $"{attempt.Action} was served");
            Assert.Equal("You don't have permission to manage users. Ask an administrator.", reply.Message);
            Assert.Empty(reply.Users);
        }

        Assert.Equal(users, h.Team.Accounts.List(includeDeleted: true).Count());
        var ownerNow = h.Team.Accounts.Get(TeamStore.OwnerUserId)!;
        Assert.Equal((owner.PasswordHash, owner.MustChangePassword, owner.Status), (ownerNow.PasswordHash, ownerNow.MustChangePassword, ownerNow.Status));
        Assert.True(h.Team.SessionCheck.Check(h.OwnerSession!.SessionId!, TeamStore.OwnerUserId).IsValid);
        // The holder of the permission is served as before.
        Assert.True(Ask(h.OwnerSession, new UserAdminRequest { Action = UserAdminActions.List }).Ok);
    }
}
