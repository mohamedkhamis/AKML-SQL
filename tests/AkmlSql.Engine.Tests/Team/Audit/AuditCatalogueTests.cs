using System.Net;
using AkmlSql.Core.Ipc;
using AkmlSql.Core.Ipc.Messages;
using AkmlSql.Core.Team;
using AkmlSql.Engine.Pairing;
using AkmlSql.Engine.Team;
using AkmlSql.Engine.Team.Audit;
using AkmlSql.Engine.Team.Sessions;
using AkmlSql.Engine.Tests.Pairing;
using AkmlSql.Engine.Tests.Team.Handlers;
using Xunit;

namespace AkmlSql.Engine.Tests.Team.Audit;

[Collection(BridgeConnectionCollection.Name)]
public sealed class AuditCatalogueTests : IDisposable
{
    private readonly TeamEngineHarness _h = new(captureAudit: false);
    public void Dispose() => _h.Dispose();
    private T Reply<R,T>(int type, R request, TeamPrincipal? principal = null) where T : class =>
        _h.Send<R,T>(principal ?? _h.OwnerSession, type, request)!;
    private AuditSearchResponse Read(AuditSearchRequest? request = null)
    {
        var response = Reply<AuditSearchRequest,AuditSearchResponse>(MessageTypes.AuditSearchRequest, request ?? new() { Limit = 1000 });
        Assert.NotNull(response);
        return response;
    }
    private void Once(string name, Action action, string outcome = AuditOutcomes.Succeeded)
    {
        var before = Read().Entries.Count(e => e.Event == name);
        using (BridgeSourceIp.Set(IPAddress.Parse("10.4.5.6"))) action();
        var matching = Read().Entries.Where(e => e.Event == name).ToArray();
        Assert.Equal(before + 1, matching.Length);
        var latest = matching[0];
        Assert.Equal(outcome, latest.Outcome);
        Assert.Equal(_h.Kit.Now, latest.AtUtc);
        Assert.False(string.IsNullOrWhiteSpace(latest.Username));
        Assert.Equal("10.4.5.6", latest.SourceAddress);
    }

    [Fact]
    public async Task PostgreSQL_cancellation_completes_a_started_run_without_opening_the_server()
    {
        using var bridge = BridgeConnection.Set("audit-pg");
        BridgeConnection.SetPrincipal(_h.OwnerSession); BridgeConnection.SetAuthenticated(true);
        _h.Engine.Context.Sessions.UpdateSession(new ConnectionInfo { SessionId = "pg-audit", Kind = 1,
            ConnectionString = "Host=127.0.0.1;Port=1;Database=reports;Username=ana;Password=not-for-audit", DatabaseName = "reports" });
        using var cancel = new CancellationTokenSource(); cancel.Cancel();
        var reply = await _h.Engine.Router.RouteAsync(new RpcMessage { MessageType = MessageTypes.ExecuteQuery, RequestId = 10,
            Payload = MessagePack.MessagePackSerializer.Serialize(new ExecuteQueryRequest { SessionId = "pg-audit", Sql = "SELECT 1;", QueryId = "pg" }) }, _h.Engine.Context, cancel.Token);
        Assert.Equal(ExecuteStatus.Cancelled, MessagePack.MessagePackSerializer.Deserialize<ExecuteQueryResult>(reply!.Payload!).Status);
        var run = Assert.Single(Read().Entries, e => e.Event == AuditEvents.StatementRun);
        Assert.Equal(AuditOutcomes.Cancelled, run.Outcome);
        Assert.Equal("reports", run.Database);
        Assert.Equal("SELECT 1;", run.StatementText);
    }

    /// <summary>
    /// R09/R28: a run's text is cleaned with its server's quoting rules. Read as T-SQL, the dollar-quoted password below would
    /// be kept; read as PostgreSQL it goes, and the statement after it stays.
    /// </summary>
    [Fact]
    public async Task A_PostgreSQL_run_is_cleaned_with_PostgreSQL_quoting()
    {
        using var bridge = BridgeConnection.Set("audit-pg-quoting");
        BridgeConnection.SetPrincipal(_h.OwnerSession); BridgeConnection.SetAuthenticated(true);
        _h.Engine.Context.Sessions.UpdateSession(new ConnectionInfo { SessionId = "pg-quoting", Kind = 1,
            ConnectionString = "Host=127.0.0.1;Port=1;Database=reports;Username=ana", DatabaseName = "reports" });
        using var cancel = new CancellationTokenSource(); cancel.Cancel();
        await _h.Engine.Router.RouteAsync(new RpcMessage { MessageType = MessageTypes.ExecuteQuery, RequestId = 11,
            Payload = MessagePack.MessagePackSerializer.Serialize(new ExecuteQueryRequest { SessionId = "pg-quoting", QueryId = "pg-q",
                Sql = "ALTER ROLE app PASSWORD $pw$two 'words'$pw$; DELETE FROM payments WHERE id = 5;" }) }, _h.Engine.Context, cancel.Token);
        var run = Assert.Single(Read().Entries, e => e.Event == AuditEvents.StatementRun);
        Assert.Equal("ALTER ROLE app PASSWORD [redacted]; DELETE FROM payments WHERE id = 5;", run.StatementText);
    }

    [SkippableFact]
    public async Task A_live_SQL_run_is_durable_while_running_then_succeeds_times_out_and_applies_a_grid_edit()
    {
        const string connection = "Server=(local);Database=tempdb;Integrated Security=true;TrustServerCertificate=true;Connect Timeout=15";
        try { using var probe = new Microsoft.Data.SqlClient.SqlConnection(connection); await probe.OpenAsync(); }
        catch (Microsoft.Data.SqlClient.SqlException) { Skip.If(true, "No local SQL Server for live audit outcomes."); }
        using var bridge = BridgeConnection.Set("audit-live");
        BridgeConnection.SetPrincipal(_h.OwnerSession); BridgeConnection.SetAuthenticated(true);
        BridgeConnection.SetBrowserIsTheEngineUser(true);
        try
        {
        _h.Engine.Context.Sessions.UpdateSession(new ConnectionInfo { SessionId = "live-audit", ConnectionString = connection, DatabaseName = "tempdb" });
        async Task<ExecuteQueryResult> Execute(string sql, int timeout = 30)
        {
            var reply = await _h.Engine.Router.RouteAsync(new RpcMessage { MessageType = MessageTypes.ExecuteQuery, RequestId = 12,
                Payload = MessagePack.MessagePackSerializer.Serialize(new ExecuteQueryRequest { SessionId = "live-audit", QueryId = Guid.NewGuid().ToString(), Sql = sql, CommandTimeoutSeconds = timeout }) }, _h.Engine.Context, CancellationToken.None);
            return MessagePack.MessagePackSerializer.Deserialize<ExecuteQueryResult>(reply!.Payload!);
        }
        var running = Execute("WAITFOR DELAY '00:00:05'; SELECT 1;");
        var started = Assert.Single(Read().Entries, e => e.Event == AuditEvents.StatementRun);
        if (running.IsCompleted)
        {
            var early = await running;
            Assert.Fail("The live command ended before it could be observed: " + early.ErrorMessage + " " + System.Text.Json.JsonSerializer.Serialize(early.Messages));
        }
        Assert.Equal(AuditOutcomes.Started, started.Outcome);
        Assert.False(running.IsCompleted);
        Assert.Equal(ExecuteStatus.Ok, (await running).Status);
        Assert.Equal(AuditOutcomes.Succeeded, Read().Entries.Single(e => e.Id == started.Id).Outcome);
        Assert.Equal(ExecuteStatus.TimedOut, (await Execute("WAITFOR DELAY '00:00:05';", 1)).Status);
        Assert.Single(Read().Entries, e => e.Event == AuditEvents.StatementRun && e.Outcome == AuditOutcomes.TimedOut);
        Assert.Equal(ExecuteStatus.Ok, (await Execute("CREATE TABLE #audit_grid_048 (id int PRIMARY KEY, v int); INSERT #audit_grid_048 VALUES(1,2);" )).Status);
        var applied = _h.Send<ApplyChangesRequest,ApplyChangesResult>(_h.OwnerSession, MessageTypes.ApplyChanges, new() { SessionId = "live-audit", BaseSchema = "dbo", BaseTable = "#audit_grid_048",
            Edits = new[] { new CrudEditDto { Op = CrudOp.Update,
                SetCells = new[] { new CrudCellDto { BaseColumnName = "v", ProviderType = (int)System.Data.SqlDbType.Int, Value = "3" } },
                KeyCells = new[] { new CrudCellDto { BaseColumnName = "id", ProviderType = (int)System.Data.SqlDbType.Int, Value = "1" } } } } }, afterBind: () => BridgeConnection.SetBrowserIsTheEngineUser(true));
        Assert.Equal(ExecuteStatus.Ok, applied!.Status);
        var grid = Assert.Single(Read().Entries, e => e.Event == AuditEvents.GridApplied);
        Assert.Equal((AuditOutcomes.Succeeded, 1L), (grid.Outcome, grid.RowsAffected));
        }
        finally { await _h.Engine.Context.SessionConnections!.DisposeAllAsync(); }
    }

    /// <summary>UI test 2026-12-29, GR-6: when the connection drops during the commit, the changes may have been saved. Activity said
    /// "Failed", while the page of the person who applied them said that nobody knows.</summary>
    [Theory]
    [InlineData(ExecuteStatus.Disconnected, AuditOutcomes.Unknown)]
    [InlineData(ExecuteStatus.Error, AuditOutcomes.Failed)]
    [InlineData(ExecuteStatus.Ok, AuditOutcomes.Succeeded)]
    public void Grid_edits_whose_commit_was_lost_are_recorded_with_an_unknown_outcome(int status, string outcome)
    {
        var id = _h.Team.Audit.Write(new() { Event = AuditEvents.GridApplied, Outcome = AuditOutcomes.Started, Target = "dbo.Orders" });

        new AkmlSql.Engine.Execution.ExecutionAudit(_h.Team).CompleteApply(id, new ApplyChangesResult { Status = status }, 5);

        Assert.Equal(outcome, Assert.Single(Read().Entries, e => e.Event == AuditEvents.GridApplied).Outcome);
    }

    [Fact]
    public void Execution_and_grid_attempts_are_persisted_once_and_parse_is_excluded()
    {
        var session = "audit-execute";
        void Connect() => _h.Engine.Context.Sessions.UpdateSession(new ConnectionInfo { SessionId = session,
            ConnectionString = "Server=127.0.0.1,1;Initial Catalog=tempdb;Integrated Security=true;Connect Timeout=1;Encrypt=false", DatabaseName = "tempdb" });
        Once(AuditEvents.StatementRun, () =>
        {
            var reply = _h.Send<ExecuteQueryRequest,ExecuteQueryResult>(_h.OwnerSession, MessageTypes.ExecuteQuery,
                new() { SessionId = session, QueryId = "failed", Sql = "SELECT 1;" }, afterBind: Connect)!;
            Assert.NotEqual(ExecuteStatus.Ok, reply.Status);
        }, AuditOutcomes.Failed);
        var run = Assert.Single(Read().Entries.Where(e => e.Event == AuditEvents.StatementRun));
        Assert.Equal("SELECT 1;", run.StatementText);
        Assert.Equal("tempdb", run.Database);
        Assert.NotNull(run.DurationMs);
        _h.Send<ExecuteQueryRequest,ExecuteQueryResult>(_h.OwnerSession, MessageTypes.ExecuteParse, new() { SessionId = session, Sql = "SELECT 1;" });
        Assert.Single(Read().Entries.Where(e => e.Event == AuditEvents.StatementRun));
        Once(AuditEvents.GridApplied, () => _h.Send<ApplyChangesRequest,ApplyChangesResult>(_h.OwnerSession, MessageTypes.ApplyChanges,
            new() { SessionId = session, BaseTable = "NeverCreated", BaseSchema = "dbo", Edits = new[] { new CrudEditDto { Op = CrudOp.Delete } } }), AuditOutcomes.Failed);
    }

    [Fact]
    public void Users_passwords_sign_in_lockout_sign_out_and_policy_are_persisted_once_per_action()
    {
        UserAdminResponse Admin(UserAdminRequest r) => Reply<UserAdminRequest,UserAdminResponse>(MessageTypes.UserAdminRequest, r);
        UserDto? user = null;
        Once(AuditEvents.UserCreated, () => user = Assert.Single(Admin(new() { Action = UserAdminActions.Create,
            User = new() { Username = "ana", DisplayName = "Ana", RoleIds = new[] { BuiltInRoles.Developer } }, TemporaryPassword = "temporary violet harbor" }).Users));
        Once(AuditEvents.UserUpdated, () => Assert.True(Admin(new() { Action = UserAdminActions.Update, UserId = user!.Id,
            User = new() { Username = "ana", DisplayName = "Ana updated", RoleIds = user.RoleIds, RowVersion = user.RowVersion } }).Ok));
        foreach (var (action, name) in new[] { (UserAdminActions.Disable, AuditEvents.UserDisabled), (UserAdminActions.Enable, AuditEvents.UserEnabled),
                     (UserAdminActions.RequirePasswordChange, AuditEvents.PasswordChangeRequired), (UserAdminActions.ResetPassword, AuditEvents.PasswordReset) })
            Once(name, () => Assert.True(Admin(new() { Action = action, UserId = user!.Id, TemporaryPassword = "another temporary phrase" }).Ok));
        for (var i = 0; i < 4; i++)
            Once(AuditEvents.SignIn, () => Reply<SignInRequest,SignInResponse>(MessageTypes.SignInRequest, new() { Username = "ana", Password = "wrong" }), AuditOutcomes.Failed);
        Once(AuditEvents.AccountLocked, () => Reply<SignInRequest,SignInResponse>(MessageTypes.SignInRequest, new() { Username = "ana", Password = "wrong" }));
        Once(AuditEvents.AccountUnlocked, () => Assert.True(Admin(new() { Action = UserAdminActions.Unlock, UserId = user!.Id }).Ok));
        var (_, principal, _) = _h.SignedInUser("ben", BuiltInRoles.Developer);
        Once(AuditEvents.SignIn, () => Assert.Equal(SignInStatus.Ok, Reply<SignInRequest,SignInResponse>(MessageTypes.SignInRequest,
            new() { Username = "ben", Password = TeamEngineHarness.UserPassword }).Status));
        Once(AuditEvents.PasswordChanged, () => Assert.True(Reply<PasswordChangeRequest,PasswordChangeResponse>(MessageTypes.PasswordChangeRequest,
            new() { CurrentPassword = TeamEngineHarness.UserPassword, NewPassword = "another violet river lantern" }, principal).Ok));
        Once(AuditEvents.SignOut, () => Reply<SignOutRequest,SignOutResponse>(MessageTypes.SignOutRequest, new(), principal));
        Once(AuditEvents.UserDeleted, () => Assert.True(Admin(new() { Action = UserAdminActions.Delete, UserId = user!.Id, DeletePrivateQueries = true }).Ok));
        var policy = Reply<TeamPolicyRequest,TeamPolicyResponse>(MessageTypes.TeamPolicyRequest, new()).Policy!;
        policy.AuditRetentionDays = 180;
        var minimum = policy.PasswordMinLength;
        policy.PasswordMinLength = minimum + 2;
        Once(AuditEvents.PolicyChanged, () => Assert.True(Reply<TeamPolicyRequest,TeamPolicyResponse>(MessageTypes.TeamPolicyRequest, new() { Action = "set", Policy = policy }).Ok));
        // R10: the entry shows what the password policy was and what it became.
        using (var changed = System.Text.Json.JsonDocument.Parse(Read().Entries.First(e => e.Event == AuditEvents.PolicyChanged).Details!))
        {
            Assert.Equal(minimum, changed.RootElement.GetProperty("before").GetProperty("PasswordMinLength").GetInt32());
            Assert.Equal(minimum + 2, changed.RootElement.GetProperty("after").GetProperty("PasswordMinLength").GetInt32());
            Assert.Equal(180, changed.RootElement.GetProperty("after").GetProperty("AuditRetentionDays").GetInt32());
        }
        Assert.Contains(Read().Entries, e => e.Event == AuditEvents.SessionEnded);
        Assert.Single(Read().Entries.Where(e => e.Event == AuditEvents.TeamEnabled));
    }

    [Fact]
    public void Roles_connections_and_shared_folders_use_their_real_handlers_and_before_after_details()
    {
        RoleAdminResponse Role(RoleAdminRequest r) => Reply<RoleAdminRequest,RoleAdminResponse>(MessageTypes.RoleAdminRequest, r);
        RoleDto? role = null;
        Once(AuditEvents.RoleCreated, () => role = Assert.Single(Role(new() { Action = RoleAdminActions.Create, Role = new() { Name = "Reporting", Permissions = new[] { TeamPermissions.RunRead } } }).Roles));
        role!.Name = "Reporting updated";
        Once(AuditEvents.RoleUpdated, () => Assert.True(Role(new() { Action = RoleAdminActions.Update, RoleId = role.Id, Role = role }).Ok));
        Once(AuditEvents.RoleDeleted, () => Assert.True(Role(new() { Action = RoleAdminActions.Delete, RoleId = role.Id }).Ok));
        SharedConnectionAdminResponse Connection(SharedConnectionAdminRequest r) => Reply<SharedConnectionAdminRequest,SharedConnectionAdminResponse>(MessageTypes.SharedConnectionAdminRequest, r);
        SharedConnectionDto? connection = null;
        Once(AuditEvents.ConnectionCreated, () => connection = Assert.Single(Connection(new() { Action = SharedConnectionAdminActions.Create,
            Connection = new() { Name = "Reports", Server = "localhost", DefaultDatabase = "tempdb", AuthMode = SharedConnectionAuthModes.EngineWindows } }).Connections));
        // R10: whether a password is stored is part of the definition; the password itself never is.
        using (var created = System.Text.Json.JsonDocument.Parse(Read().Entries.First(e => e.Event == AuditEvents.ConnectionCreated).Details!))
            Assert.False(created.RootElement.GetProperty("after").GetProperty("HasPassword").GetBoolean());
        connection!.Name = "Reports updated";
        Once(AuditEvents.ConnectionUpdated, () => Assert.True(Connection(new() { Action = SharedConnectionAdminActions.Update, ConnectionId = connection.Id, Connection = connection }).Ok));
        Once(AuditEvents.ConnectionGrantsChanged, () => Assert.True(Connection(new() { Action = SharedConnectionAdminActions.SetGrants, ConnectionId = connection.Id,
            Grants = new[] { new ConnectionGrantDto { PrincipalId = BuiltInRoles.Analyst } } }).Ok));
        Once(AuditEvents.ConnectionDeleted, () => Assert.True(Connection(new() { Action = SharedConnectionAdminActions.Delete, ConnectionId = connection.Id }).Ok));
        FolderDto? folder = null;
        Once(AuditEvents.FolderCreated, () => folder = Reply<LibraryActionRequest,LibraryActionResponse>(MessageTypes.LibraryActionRequest,
            new() { Action = LibraryActions.CreateFolder, Shared = true, Name = "Reports" }).Folder!);
        Once(AuditEvents.FolderGrantsChanged, () => Assert.True(Reply<FolderGrantsRequest,FolderGrantsResponse>(MessageTypes.FolderGrantsRequest,
            new() { Action = "set", FolderId = folder!.Id, Grants = new[] { new FolderGrantDto { PrincipalId = BuiltInRoles.Analyst } } }).Ok));
        Once(AuditEvents.FolderDeleted, () => Assert.True(Reply<LibraryActionRequest,LibraryActionResponse>(MessageTypes.LibraryActionRequest,
            new() { Action = LibraryActions.DeleteFolder, FolderId = folder!.Id }).Ok));
        Assert.All(Read().Entries.Where(e => e.Event is AuditEvents.RoleUpdated or AuditEvents.ConnectionUpdated or AuditEvents.FolderGrantsChanged),
            e => { Assert.Contains("before", e.Details); Assert.Contains("after", e.Details); });
    }

    [Fact]
    public void Reviews_are_persisted_and_an_export_is_audited_once_without_becoming_part_of_its_own_page()
    {
        var (id, _, _) = _h.SignedInUser("ana", BuiltInRoles.Developer);
        var mine = _h.Team.Library.Act(new(id, false), new() { Action = LibraryActions.SaveAs, Name = "Mine", SqlText = "SELECT 1;" }).Query!;
        Once(AuditEvents.ReviewLibrary, () => Reply<LibraryRequest,LibraryResponse>(MessageTypes.LibraryRequest, new() { ForUserId = id }));
        Once(AuditEvents.ReviewQuery, () => Reply<LibraryRequest,LibraryResponse>(MessageTypes.LibraryRequest, new() { Action = LibraryReadActions.Get, ForUserId = id, QueryId = mine.Id }));
        Once(AuditEvents.ReviewHistory, () => Reply<HistorySearchRequest,HistorySearchResponse>(MessageTypes.HistorySearch, new() { ForUserId = id }));
        var export = Read(new() { ForExport = true, Limit = 1000 });
        Assert.DoesNotContain(export.Entries, e => e.Event == AuditEvents.AuditExported);
        Assert.Single(Read().Entries.Where(e => e.Event == AuditEvents.AuditExported));
        // UI test 2026-12-29, AD-21: the record of an export has every filter it was made with.
        Read(new() { ForExport = true, FailedOnly = true });
        Assert.Contains("\"FailedOnly\":true", Read().Entries.First(e => e.Event == AuditEvents.AuditExported).Details);
        var (_, analyst, _) = _h.SignedInUser("not-admin", BuiltInRoles.Analyst);
        Assert.Throws<TeamEngineHarness.RefusedException>(() => Reply<AuditSearchRequest,AuditSearchResponse>(MessageTypes.AuditSearchRequest, new(), analyst));
        Once(AuditEvents.StatementRefused, () => _h.Send<ExecuteQueryRequest,ExecuteQueryResult>(analyst, MessageTypes.ExecuteQuery,
            new() { SessionId = "refused-analyst", Sql = "DELETE FROM dbo.NeverCreated;" }, afterBind: () =>
                _h.Engine.Context.Sessions.UpdateSession(new ConnectionInfo { SessionId = "refused-analyst", ConnectionString = "Server=127.0.0.1,1;Database=tempdb;Integrated Security=true", DatabaseName = "tempdb" })), AuditOutcomes.Refused);
    }

    [Fact]
    public async Task Support_commands_write_their_real_events_and_team_transitions_to_the_same_durable_log()
    {
        using var kit = new TeamTestKit();
        async Task Run(string input, params string[] args)
        {
            var tool = new AkmlSql.Engine.Team.Support.TeamSupportCommand(new StringReader(input), new StringWriter(), new StringWriter(),
                _ => TeamServices.Create(kit.Location, true, keyProtector: new TeamTestKit.TestKeyProtector(), clock: () => kit.Now, kdfIterations: 1000),
                new NoServiceControl(), () => "SERVER\\admin");
            Assert.Equal(0, await tool.RunAsync(args));
        }
        await Run(TeamEngineHarness.OwnerPassword + "\nbackup passphrase long\n", "on", "--owner", "khamis");
        kit.Services.Mode.Refresh();
        var user = kit.Services.Accounts.Create(new AkmlSql.Engine.Team.Accounts.UserEdit { Username = "ana", DisplayName = "Ana", RoleIds = new[] { BuiltInRoles.Analyst } }, TeamEngineHarness.UserPassword, "owner");
        Assert.True(user.Ok);
        await Run("", "status");
        await Run("", "unlock", "--user", "ana");
        await Run("", "reset-password", "--user", "ana");
        await Run("", "off", "--yes");
        var log = (AkmlSql.Engine.Team.Audit.AuditLog)kit.Services.Audit;
        var entries = log.Search(new() { Limit = 1000 }).Entries;
        foreach (var verb in new[] { "on", "off", "status", "unlock", "reset-password" })
        {
            var entry = Assert.Single(entries, e => e.Event == AuditEvents.Support(verb));
            Assert.Equal("SERVER\\admin", entry.Username);
            Assert.Equal(kit.Now, entry.AtUtc);
            Assert.Equal(AuditOutcomes.Succeeded, entry.Outcome);
        }
        Assert.Single(entries, e => e.Event == AuditEvents.TeamEnabled);
        Assert.Single(entries, e => e.Event == AuditEvents.TeamDisabled);
    }
    private sealed class NoServiceControl : AkmlSql.Engine.Team.Support.IServiceControl
    {
        public bool Exists() => false;
        public Task StopAsync(TimeSpan wait) => throw new InvalidOperationException("No installed service belongs to this test.");
        public Task StartAsync(TimeSpan wait) => throw new InvalidOperationException("No installed service belongs to this test.");
    }

    [Fact]
    public void Backup_producers_write_one_event_per_action_and_no_extra_download_event_for_continuations()
    {
        var name = "";
        Once(AuditEvents.BackupMade, () => name = Assert.Single(Reply<BackupRequest,BackupResponse>(MessageTypes.BackupRequest,
            new() { Action = BackupActions.BackupNow }).Backups).Name);
        Once(AuditEvents.BackupDownloaded, () => Assert.True(Reply<BackupRequest,BackupResponse>(MessageTypes.BackupRequest,
            new() { Action = BackupActions.Download, BackupName = name, Length = 1 }).Ok));
        Assert.True(Reply<BackupRequest,BackupResponse>(MessageTypes.BackupRequest,
            new() { Action = BackupActions.Download, BackupName = name, Offset = 1, Length = 1 }).Ok);
        Assert.Single(Read().Entries, e => e.Event == AuditEvents.BackupDownloaded);
        File.Delete(Path.Combine(_h.Team.Location.KeysFolder, "backup.key"));
        Once(AuditEvents.BackupFailed, () => Assert.False(Reply<BackupRequest,BackupResponse>(MessageTypes.BackupRequest,
            new() { Action = BackupActions.BackupNow }).Ok), AuditOutcomes.Failed);
        Assert.Contains("Set a backup passphrase", Read().Entries.Single(e => e.Event == AuditEvents.BackupFailed).Details);
    }

    /// <summary>UI test 2026-12-29, AD-18: who sent the backups elsewhere, or put them under another passphrase, could not be found out.</summary>
    [Fact]
    public void A_changed_backup_passphrase_or_folder_is_recorded_and_the_passphrase_itself_never_is()
    {
        BackupResponse Backup(BackupRequest r) => Reply<BackupRequest,BackupResponse>(MessageTypes.BackupRequest, r);
        const string phrase = "a passphrase only this test knows";
        Once(AuditEvents.BackupPassphraseChanged, () => Assert.True(Backup(new() { Action = BackupActions.SetPassphrase, Passphrase = phrase }).Ok));
        using (var details = System.Text.Json.JsonDocument.Parse(Read().Entries.Single(e => e.Event == AuditEvents.BackupPassphraseChanged).Details!))
            Assert.True(details.RootElement.GetProperty("hadPassphrase").GetBoolean());
        Assert.DoesNotContain(phrase, System.Text.Json.JsonSerializer.Serialize(Read().Entries));

        var before = Backup(new()).Status!.Folder;
        var folder = Path.Combine(_h.Kit.Folder, "elsewhere");
        Once(AuditEvents.BackupFolderChanged, () => Assert.True(Backup(new() { Action = BackupActions.SetFolder, Folder = folder }).Ok));
        using (var details = System.Text.Json.JsonDocument.Parse(Read().Entries.Single(e => e.Event == AuditEvents.BackupFolderChanged).Details!))
        {
            Assert.Equal(before, details.RootElement.GetProperty("before").GetProperty("folder").GetString());
            Assert.Equal(folder, details.RootElement.GetProperty("after").GetProperty("folder").GetString());
        }

        // Nothing changed: the same folder again, a refused folder, a passphrase that is too short.
        Assert.True(Backup(new() { Action = BackupActions.SetFolder, Folder = folder + Path.DirectorySeparatorChar }).Ok);
        Assert.False(Backup(new() { Action = BackupActions.SetFolder, Folder = "relative" }).Ok);
        Assert.False(Backup(new() { Action = BackupActions.SetPassphrase, Passphrase = "short" }).Ok);
        Assert.Single(Read().Entries, e => e.Event == AuditEvents.BackupFolderChanged);
        Assert.Single(Read().Entries, e => e.Event == AuditEvents.BackupPassphraseChanged);
    }

    [Fact]
    public async Task Restore_writes_backup_restored_then_support_restore_once_with_the_windows_actor()
    {
        var file = Path.Combine(_h.Kit.Folder, "catalogue.akmlbackup");
        await AkmlSql.Engine.Team.Backup.BackupArchive.CreateSnapshotAsync(_h.Team, file, "manual");
        var destination = TeamStoreLocator.Resolve(Path.Combine(_h.Kit.Folder, "restored", "config.json"));
        var tool = new AkmlSql.Engine.Team.Support.TeamSupportCommand(new StringReader("backup passphrase long\n"), new StringWriter(), new StringWriter(),
            _ => throw new InvalidOperationException("Restore must not open the old store."), new NoServiceControl(), () => @"SERVER\administrator",
            () => (new TeamTestKit.TestKeyProtector(), new TeamTestKit.TestKeyProtector()));
        Assert.Equal(0, await tool.RunAsync(new[] { "restore", "--config", destination.ConfigPath!, "--file", file, "--yes" }));
        using var restored = TeamServices.Create(destination, true, keyProtector: new TeamTestKit.TestKeyProtector(), kdfIterations: 1000);
        var events = ((AuditLog)restored.Audit).Search(new() { Limit = 1000 }).Entries;
        var backup = Assert.Single(events, e => e.Event == AuditEvents.BackupRestored);
        var support = Assert.Single(events, e => e.Event == AuditEvents.Support("restore"));
        Assert.Equal(backup.Id + 1, support.Id);
        using var details = System.Text.Json.JsonDocument.Parse(backup.Details!);
        Assert.Equal(Path.GetFileName(file), details.RootElement.GetProperty("name").GetString());
        Assert.Equal(new FileInfo(file).Length, details.RootElement.GetProperty("sizeBytes").GetInt64());
        Assert.All(new[] { backup, support }, e => { Assert.Equal(@"SERVER\administrator", e.Username); Assert.Equal(AuditOutcomes.Succeeded, e.Outcome); });
    }
}
