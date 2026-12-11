using System.Text.Json;
using AkmlSql.Core.Ipc;
using AkmlSql.Core.Ipc.Messages;
using AkmlSql.Core.Team;
using AkmlSql.Engine.Team.Audit;
using AkmlSql.Engine.Tests.Pairing;
using AkmlSql.Engine.Tests.Team.Handlers;
using Microsoft.Data.Sqlite;
using Xunit;
using Serilog;
using Serilog.Core;
using Serilog.Events;
using Serilog.Formatting.Json;

namespace AkmlSql.Engine.Tests.Team.Audit;

[Collection(BridgeConnectionCollection.Name)]
public sealed class SecretLeakScanTests
{
    [Fact]
    public void Real_account_connection_and_token_flows_leave_no_secret_in_plaintext_stores_responses_or_export()
    {
        using var logs = new EngineLogCapture();
        using var h = new TeamEngineHarness(on: false, captureAudit: false);
        AkmlSql.Engine.Team.Sessions.TeamPrincipal? owner = AkmlSql.Engine.Team.Sessions.TeamPrincipal.Owner;
        var responses = new List<string>();
        T Send<R,T>(int type, R request) where T : class
        {
            var response = h.Send<R,T>(owner, type, request)!;
            // Only the intentional token handoff field is exempt, never the entire reply.
            var node = JsonSerializer.SerializeToNode(response)!;
            if (response is SignInResponse) node.AsObject().Remove("SessionToken");
            if (response is TeamEnableResponse) node.AsObject().Remove("SessionToken");
            responses.Add(node.ToJsonString());
            return response;
        }
        var enabled = Send<TeamEnableRequest,TeamEnableResponse>(MessageTypes.TeamEnableRequest, new() { OwnerUsername = "khamis", OwnerDisplayName = "Owner",
            OwnerPassword = TeamEngineHarness.OwnerPassword, BackupPassphrase = "backup passphrase long" });
        Assert.True(enabled.Ok, enabled.Message);
        owner = new("owner", enabled.Account!.SignInSessionId);
        h.Team.Mode.LastClearing.GetAwaiter().GetResult();
        const string temporary = "unique temporary river 048", shared = "unique shared credential 048", personal = "unique personal credential 048";
        var user = Send<UserAdminRequest,UserAdminResponse>(MessageTypes.UserAdminRequest, new() { Action = UserAdminActions.Create,
            User = new() { Username = "ana", DisplayName = "Ana", RoleIds = new[] { BuiltInRoles.Developer } }, TemporaryPassword = temporary });
        Assert.True(user.Ok);
        var signin = Send<SignInRequest,SignInResponse>(MessageTypes.SignInRequest, new() { Username = "ana", Password = temporary });
        Assert.NotNull(signin.SessionToken);
        const string chosen = "unique chosen violet password 048", unknown = "unknown-private-name-048";
        var principal = new AkmlSql.Engine.Team.Sessions.TeamPrincipal(signin.Account!.UserId, signin.Account.SignInSessionId);
        var changed = h.Send<PasswordChangeRequest,PasswordChangeResponse>(principal, MessageTypes.PasswordChangeRequest,
            new() { CurrentPassword = temporary, NewPassword = chosen })!;
        Assert.True(changed.Ok, changed.Message);
        responses.Add(JsonSerializer.Serialize(changed));
        Send<SignInRequest,SignInResponse>(MessageTypes.SignInRequest, new() { Username = unknown, Password = chosen });
        Assert.True(Send<SharedConnectionAdminRequest,SharedConnectionAdminResponse>(MessageTypes.SharedConnectionAdminRequest,
            new() { Action = SharedConnectionAdminActions.Create, NewPassword = shared, Connection = new() { Name = "Reports", Server = "sql01", DefaultDatabase = "Sales", Login = "report", AuthMode = SharedConnectionAuthModes.Sql } }).Ok);
        Assert.True(Send<PersonalConnectionRequest,PersonalConnectionResponse>(MessageTypes.PersonalConnectionRequest,
            new() { Action = PersonalConnectionActions.Add, Password = personal, Remember = true,
                Connection = new() { Name = "Mine", Server = "sql02", Database = "Sales", Login = "report", WindowsAuth = false } }).Ok);
        Assert.True(h.Team.BackupKey.TryGetKey(out var key, out _, out _));
        var backup = Send<BackupRequest,BackupResponse>(MessageTypes.BackupRequest, new() { Action = BackupActions.BackupNow });
        Assert.True(backup.Ok);
        var archive = File.ReadAllBytes(Path.Combine(backup.Status!.Folder, Assert.Single(backup.Backups).Name));
        responses.Add(System.Text.Encoding.UTF8.GetString(archive));
        var download = Send<BackupRequest,BackupResponse>(MessageTypes.BackupRequest, new() { Action = BackupActions.Download, BackupName = backup.Backups[0].Name });
        Assert.True(download.Ok);
        using var pairing = new TeamTestKit(lan: true);
        var bearer = pairing.PairingTokens!.Mint("browser");
        Assert.True(pairing.PairingTokens.Validate(bearer));
        var secrets = new[] { TeamEngineHarness.OwnerPassword, temporary, chosen, unknown, shared, personal, "backup passphrase long", Convert.ToBase64String(key!), Convert.ToHexString(key!), enabled.SessionToken!, signin.SessionToken!, bearer };
        h.Team.Audit.Write(new() { Event = AuditEvents.StatementRun, Outcome = AuditOutcomes.Succeeded,
            StatementText = "SELECT 1; -- Password='" + shared + "'", Details = JsonSerializer.Serialize(new { Password = temporary, SessionToken = signin.SessionToken, Passphrase = "backup passphrase long", safe = "kept" }) });
        var audit = Send<AuditSearchRequest,AuditSearchResponse>(MessageTypes.AuditSearchRequest, new() { ForExport = true, Limit = 1000 });
        Assert.NotEmpty(audit.Entries);
        var csvType = typeof(TeamPermissions).Assembly.GetType("AkmlSql.Core.Team.AuditCsv");
        Assert.NotNull(csvType);
        var csv = (string)csvType!.GetMethod("Build")!.Invoke(null, new object[] { audit.Entries, Array.Empty<DirectoryUserDto>() })!;
        var text = new List<string>(responses) { csv, logs.Read() };
        Assert.Contains("Team mode turned on", logs.Read());
        foreach (var db in new[] { h.Kit.Location.TeamDbPath, h.Kit.Location.AuditDbPath })
        {
            using var conn = new SqliteConnection("Data Source=" + db); conn.Open();
            using var tables = conn.CreateCommand(); tables.CommandText = "SELECT name FROM sqlite_master WHERE type='table'";
            var names = new List<string>(); using (var rd = tables.ExecuteReader()) while (rd.Read()) names.Add(rd.GetString(0));
            foreach (var name in names)
            {
                using var cmd = conn.CreateCommand(); cmd.CommandText = "SELECT * FROM \"" + name.Replace("\"", "\"\"") + "\"";
                using var rd = cmd.ExecuteReader();
                while (rd.Read()) for (var i = 0; i < rd.FieldCount; i++)
                    if (!rd.IsDBNull(i) && rd.GetValue(i) is string s && rd.GetName(i) is not ("password_hash" or "secret_envelope")) text.Add(s);
            }
        }
        foreach (var file in Directory.GetFiles(h.Kit.Folder, "*.log", SearchOption.AllDirectories)) text.Add(File.ReadAllText(file));
        foreach (var secret in secrets) Assert.DoesNotContain(secret, string.Join("\n", text), StringComparison.Ordinal);
    }

    private sealed class EngineLogCapture : ILogEventSink, IDisposable
    {
        private readonly Serilog.ILogger _previous = Log.Logger;
        private readonly Logger _logger;
        private readonly string _folder = Directory.CreateTempSubdirectory("akml-audit-log-scan-").FullName;
        private readonly object _sync = new();
        private int _disposed;
        private string Path => System.IO.Path.Combine(_folder, "engine.log");
        internal EngineLogCapture() { _logger = new LoggerConfiguration().MinimumLevel.Debug().WriteTo.Sink(this).CreateLogger(); Log.Logger = _logger; }
        public void Emit(LogEvent logEvent)
        {
            lock (_sync) { using var writer = File.AppendText(Path); new JsonFormatter().Format(logEvent, writer); }
        }
        internal string Read() { lock (_sync) return File.ReadAllText(Path); }
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
            Log.Logger = _previous; _logger.Dispose(); Directory.Delete(_folder, true);
        }
    }
}
