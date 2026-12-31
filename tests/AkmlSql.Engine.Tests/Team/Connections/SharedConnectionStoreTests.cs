using System.Security.Cryptography;
using System.Text;
using AkmlSql.Core.Ipc.Messages;
using AkmlSql.Core.Team;
using AkmlSql.Engine.Team.Connections;
using Xunit;

namespace AkmlSql.Engine.Tests.Team.Connections;

/// <summary>
/// Spec 048 (T113, data-model §1.6, research R13, FR-027–FR-029): shared connections keep their password only in the vault,
/// bound to their row; an edit without a password keeps it; no DTO carries it. Names are unique, the allowed databases are
/// kept as a list, a stale row version is a conflict, and grants resolve to the most generous level a user holds.
/// </summary>
public sealed class SharedConnectionStoreTests : IDisposable
{
    private const string Secret = "Shared-Password-7d1f";

    private readonly TeamTestKit _kit = new();
    private SharedConnectionStore Store => _kit.Services.Connections.Shared;

    public void Dispose() => _kit.Dispose();

    internal static SharedConnectionDto Sales(string name = "Sales (prod)") => new()
    {
        Name = name, Kind = ConnectionKinds.SqlServer, Server = "sql01", DefaultDatabase = "Sales",
        AllowedDatabases = new[] { "Sales", "SalesArchive" }, AuthMode = SharedConnectionAuthModes.Sql, Login = "reporting",
    };

    private byte[] RawSecret(string id)
    {
        using var conn = _kit.Store.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT secret FROM shared_connections WHERE id = $id";
        cmd.Parameters.AddWithValue("$id", id);
        return (byte[])cmd.ExecuteScalar()!;
    }

    private static bool Contains(byte[] haystack, byte[] needle) =>
        Enumerable.Range(0, Math.Max(0, haystack.Length - needle.Length + 1)).Any(i => haystack.AsSpan(i, needle.Length).SequenceEqual(needle));

    [Fact]
    public void The_table_holds_no_password_and_the_vault_gives_it_back()
    {
        var created = Store.Create(Sales(), Secret);

        Assert.True(created.Ok, created.Message);
        var raw = RawSecret(created.Connection!.Id);
        Assert.False(Contains(raw, Encoding.UTF8.GetBytes(Secret)));
        Assert.False(Contains(raw, Encoding.Unicode.GetBytes(Secret)));
        Assert.Equal(Secret, Store.Password(created.Connection.Id));
    }

    /// <summary>
    /// UI test 2026-12-29 (AD-17): the page says whom a change disconnects, and the certificate box of a server on the engine's own
    /// computer disconnects nobody. Only the engine knows its machine name; it reads a server name as its connection strings do.
    /// </summary>
    [Fact]
    public void A_definition_says_whether_its_server_is_the_engines_own_computer()
    {
        var name = Environment.MachineName;
        foreach (var (server, kind, here) in new[]
                 {
                     (name.ToLowerInvariant(), ConnectionKinds.SqlServer, true), (name + "\\SQLEXPRESS", ConnectionKinds.SqlServer, true),
                     ("tcp:127.0.0.1,1433", ConnectionKinds.SqlServer, true), ("np:.", ConnectionKinds.SqlServer, true), ("lpc:localhost", ConnectionKinds.SqlServer, true),
                     (name + ".example", ConnectionKinds.SqlServer, false), ("sql01", ConnectionKinds.SqlServer, false),
                     ("localhost", ConnectionKinds.PostgreSql, false),   // PostgreSQL checks what the TLS mode says everywhere
                 })
        {
            var dto = Sales("On " + server + kind);
            (dto.Server, dto.Kind, dto.OnEngineComputer) = (server, kind, !here);   // what a browser sends is not read
            var stored = Store.Create(dto, Secret).Connection!;

            Assert.True(here == stored.ToDto().OnEngineComputer, server);
            if (kind != ConnectionKinds.SqlServer) continue;
            var text = TeamConnectionStrings.SqlServer(server, null, "Sales", "login", "p", stored.Options);
            Assert.Equal(here, new Microsoft.Data.SqlClient.SqlConnectionStringBuilder(text).TrustServerCertificate);
        }
    }

    /// <summary>
    /// Review of R31 (2026-12-03): without an id the store read every row and answered with the first, so a form or a request
    /// without an id stood for whichever connection came first (its stored password for Test, its record as the "before" of
    /// an update, a delete that reported success).
    /// </summary>
    [Fact]
    public void No_id_names_no_connection()
    {
        var created = Store.Create(Sales(), Secret).Connection!;
        var form = created.ToDto();
        form.Id = null!;
        form.DefaultDatabase = "SalesArchive";

        Assert.Null(Store.Get(null!));
        Assert.Null(Store.Get(string.Empty));
        Assert.Equal(ConnectionTexts.NotFound, Store.Update(form, null).Message);
        Assert.Equal(ConnectionTexts.NotFound, Store.Delete(null!).Message);
        Assert.Equal(created.DefaultDatabase, Store.Get(created.Id)!.DefaultDatabase);
    }

    [Fact]
    public void A_secret_copied_to_another_row_does_not_open()
    {
        var a = Store.Create(Sales("A"), Secret).Connection!;
        var b = Store.Create(Sales("B"), "other password").Connection!;

        _kit.Exec("UPDATE shared_connections SET secret = $s WHERE id = $id", ("$s", RawSecret(a.Id)), ("$id", b.Id));

        Assert.ThrowsAny<CryptographicException>(() => Store.Password(b.Id));
    }

    [Fact]
    public void An_edit_without_a_password_keeps_it_and_a_new_one_replaces_it()
    {
        var created = Store.Create(Sales(), Secret).Connection!;
        var dto = created.ToDto();
        dto.DefaultDatabase = "SalesArchive";

        var kept = Store.Update(dto, newPassword: null);
        Assert.True(kept.Ok, kept.Message);
        Assert.Equal(Secret, Store.Password(created.Id));

        var replacement = kept.Connection!.ToDto();
        Assert.True(Store.Update(replacement, "new password 9").Ok);
        Assert.Equal("new password 9", Store.Password(created.Id));
    }

    /// <summary>Code review of PR #262 (second round): an edit that weakened the TLS checks kept the stored password.</summary>
    [Theory]
    [InlineData(true, true)]     // the certificate is no longer checked
    [InlineData(false, false)]   // the connection is no longer encrypted
    public void Weakening_the_encryption_settings_requires_the_password_again(bool encrypt, bool trust)
    {
        var original = Store.Create(Sales(), Secret).Connection!;
        var edit = original.ToDto();
        edit.Options = new ConnectionOptions(Encrypt: encrypt, TrustServerCertificate: trust).ToJson();

        var refused = Store.Update(edit, null);

        Assert.False(refused.Ok);
        Assert.Equal(ConnectionTexts.PasswordForChangedEndpoint, refused.Message);
        Assert.Equal(original.Options, Store.Get(original.Id)!.Options);
        Assert.True(Store.Update(edit, "typed again 4").Ok);
    }

    [Fact]
    public void Moving_a_shared_connection_requires_a_new_password()
    {
        var original = Store.Create(Sales(), Secret).Connection!;
        var edit = original.ToDto();
        edit.Server = "sql02";
        Assert.False(Store.Update(edit, null).Ok);
        Assert.Equal(original.Server, Store.Get(original.Id)!.Server);
        Assert.True(Store.Update(edit, "updated password").Ok);
        Assert.Null(Store.Password(original.Id, original.RowVersion));
    }

    [Theory]
    [InlineData("verify-ca", Npgsql.SslMode.VerifyCA)]
    [InlineData("verify-full", Npgsql.SslMode.VerifyFull)]
    public void PostgreSql_preserves_the_verification_mode_and_root_certificate(string mode, Npgsql.SslMode expected)
    {
        var path = Path.GetFullPath("team-ca.crt");
        var text = TeamConnectionStrings.PostgreSql("pg01", 5432, "sales", "ana", null,
            new ConnectionOptions(SslMode: mode, RootCertificatePath: path));
        var parsed = new Npgsql.NpgsqlConnectionStringBuilder(text);
        Assert.Equal(expected, parsed.SslMode);
        Assert.Equal(path, parsed.RootCertificate);
    }

    /// <summary>UI test 2026-12-29 (CN-16): the people of Team mode know an AKML server, not an engine machine.</summary>
    [Fact]
    public void A_refused_certificate_path_names_the_AKML_server()
    {
        var options = new ConnectionOptions(SslMode: "verify-ca", RootCertificatePath: @"..\root.crt");

        var refused = ConnectionOptions.ValidatePostgreSql(options.ToJson());
        var thrown = Assert.Throws<ArgumentException>(() => TeamConnectionStrings.PostgreSql("pg01", 5432, "sales", "ana", null, options));

        Assert.Contains("on the AKML server", refused);
        Assert.Equal(refused, thrown.Message);
    }

    [Fact]
    public void Dtos_carry_only_that_a_password_is_stored()
    {
        var created = Store.Create(Sales(), Secret).Connection!;

        var dto = created.ToDto();

        Assert.True(dto.HasPassword);
        var bytes = MessagePack.MessagePackSerializer.Serialize(dto);
        Assert.False(Contains(bytes, Encoding.UTF8.GetBytes(Secret)));
        Assert.DoesNotContain(Secret, System.Text.Json.JsonSerializer.Serialize(dto));
    }

    [Fact]
    public void The_engine_windows_account_needs_no_password_and_keeps_none()
    {
        var dto = Sales();
        dto.AuthMode = SharedConnectionAuthModes.EngineWindows;
        dto.Login = "ignored";

        var created = Store.Create(dto, Secret);

        Assert.True(created.Ok, created.Message);
        Assert.False(created.Connection!.HasPassword);
        Assert.Null(created.Connection.Login);
        Assert.True(created.Connection.UsesEngineWindowsAccount);
        Assert.Null(Store.Password(created.Connection.Id));
    }

    [Fact]
    public void Only_sql_server_signs_in_with_the_engine_account()
    {
        var dto = Sales();
        dto.Kind = ConnectionKinds.PostgreSql;
        dto.AuthMode = SharedConnectionAuthModes.EngineWindows;

        Assert.Equal(ConnectionTexts.EngineWindowsSqlServerOnly, Store.Create(dto, null).Message);
    }

    [Fact]
    public void Names_are_unique_whatever_their_case()
    {
        Assert.True(Store.Create(Sales("Sales (prod)"), Secret).Ok);

        Assert.Equal(ConnectionTexts.NameTaken, Store.Create(Sales("SALES (PROD)"), Secret).Message);
    }

    [Fact]
    public void A_new_sql_login_connection_needs_its_password()
    {
        Assert.Equal(ConnectionTexts.PasswordRequired, Store.Create(Sales(), null).Message);
    }

    [Fact]
    public void The_allowed_databases_are_kept_trimmed_and_without_repeats()
    {
        var dto = Sales();
        dto.AllowedDatabases = new[] { " Sales ", "SalesArchive", "sales", "" };

        var created = Store.Create(dto, Secret).Connection!;

        Assert.Equal(new[] { "Sales", "SalesArchive" }, Store.Get(created.Id)!.AllowedDatabases);
    }

    [Fact]
    public void The_default_database_must_be_one_of_the_allowed_ones()
    {
        var dto = Sales();
        dto.DefaultDatabase = "master";

        Assert.Equal(ConnectionTexts.DefaultNotAllowed, Store.Create(dto, Secret).Message);
    }

    [Fact]
    public void A_stale_row_version_is_a_conflict()
    {
        var created = Store.Create(Sales(), Secret).Connection!;
        var first = created.ToDto();
        var second = created.ToDto();
        first.Server = "sql02";
        Assert.True(Store.Update(first, "password for sql02").Ok);

        second.Server = "sql03";
        var result = Store.Update(second, null);

        Assert.True(result.Conflict);
        Assert.Equal("sql02", Store.Get(created.Id)!.Server);
    }

    [Fact]
    public void Deleting_removes_the_connection_and_its_grants()
    {
        var created = Store.Create(Sales(), Secret).Connection!;
        Store.SetGrants(created.Id, new[] { new ConnectionGrantDto { PrincipalType = PrincipalTypes.Role, PrincipalId = BuiltInRoles.Analyst, Level = GrantLevels.Read } });

        Assert.True(Store.Delete(created.Id).Ok);

        Assert.Null(Store.Get(created.Id));
        Assert.Empty(Store.Grants(created.Id));
    }

    [Fact]
    public void A_user_holds_the_most_generous_of_their_own_and_their_roles_grants()
    {
        var ana = _kit.AddUser("ana", BuiltInRoles.Analyst);
        var dev = _kit.AddUser("dev", BuiltInRoles.Developer);
        var sales = Store.Create(Sales(), Secret).Connection!;

        var set = Store.SetGrants(sales.Id, new[]
        {
            new ConnectionGrantDto { PrincipalType = PrincipalTypes.Role, PrincipalId = BuiltInRoles.Analyst, Level = GrantLevels.Read },
            new ConnectionGrantDto { PrincipalType = PrincipalTypes.User, PrincipalId = ana, Level = GrantLevels.ReadWrite },
        });

        Assert.True(set.Ok, set.Message);
        Assert.Equal(GrantLevels.ReadWrite, Store.LevelsFor(ana)[sales.Id]);
        Assert.False(Store.LevelsFor(dev).ContainsKey(sales.Id));
    }

    [Fact]
    public void Grants_to_unknown_principals_or_levels_are_refused()
    {
        var sales = Store.Create(Sales(), Secret).Connection!;

        Assert.False(Store.SetGrants(sales.Id, new[] { new ConnectionGrantDto { PrincipalType = PrincipalTypes.User, PrincipalId = "nobody", Level = GrantLevels.Read } }).Ok);
        Assert.False(Store.SetGrants(sales.Id, new[] { new ConnectionGrantDto { PrincipalType = PrincipalTypes.Role, PrincipalId = BuiltInRoles.Analyst, Level = "owner" } }).Ok);
        Assert.Empty(Store.Grants(sales.Id));
    }

    [Fact]
    public void A_deleted_role_takes_its_grants_with_it()
    {
        var role = _kit.AddRole("Auditors", TeamPermissions.RunRead);
        var sales = Store.Create(Sales(), Secret).Connection!;
        Store.SetGrants(sales.Id, new[] { new ConnectionGrantDto { PrincipalType = PrincipalTypes.Role, PrincipalId = role, Level = GrantLevels.Read } });

        Assert.True(_kit.Services.Roles.Delete(role).Ok);

        Assert.Empty(Store.Grants(sales.Id));
    }
}

/// <summary>
/// Spec 048 (T113, data-model §1.7, FR-031): a personal connection is seen and used by its owner only — the remembered
/// password included; forgetting it works; deleting the account removes its connections.
/// </summary>
public sealed class PersonalConnectionStoreTests : IDisposable
{
    private readonly TeamTestKit _kit = new();
    private readonly string _ana;
    private readonly string _dev;

    public PersonalConnectionStoreTests()
    {
        _ana = _kit.AddUser("ana", BuiltInRoles.Analyst);
        _dev = _kit.AddUser("dev", BuiltInRoles.Developer);
    }

    private PersonalConnectionStore Store => _kit.Services.Connections.Personal;

    public void Dispose() => _kit.Dispose();

    [Fact]
    public void Moving_a_personal_connection_clears_the_password_and_rejects_a_late_remember()
    {
        var original = Store.Add(_ana, Mine(), "old password", true).Connection!;
        var edit = original.ToDto();
        edit.Server = "sql02";
        Assert.True(Store.Update(_ana, edit, null, false).Ok);
        Assert.False(Store.Remember(_ana, edit.Id, "old password", original.RowVersion));
        Assert.Null(Store.Password(_ana, edit.Id));
    }

    [Fact]
    public void Repeating_an_import_returns_the_owners_original_row()
    {
        var id = Guid.NewGuid();
        var first = Store.Add(_ana, Mine("first"), null, false, id).Connection!;
        Assert.Equal(first, Store.Add(_ana, Mine("second"), null, false, id).Connection);
        Assert.False(Store.Add(_dev, Mine(), null, false, id).Ok);
    }

    internal static PersonalConnectionDto Mine(string name = "My dev box") => new()
    {
        Name = name, Kind = ConnectionKinds.SqlServer, Server = "devbox", Database = "Scratch", Login = "ana_sql",
    };

    [Fact]
    public void Only_the_owner_sees_or_uses_it()
    {
        var added = Store.Add(_ana, Mine(), "Ana-Pass-1", remember: true);

        Assert.True(added.Ok, added.Message);
        Assert.Single(Store.List(_ana));
        Assert.Empty(Store.List(_dev));
        Assert.Null(Store.Get(_dev, added.Connection!.Id));
        Assert.Null(Store.Password(_dev, added.Connection.Id));
        Assert.Equal("Ana-Pass-1", Store.Password(_ana, added.Connection.Id));
        Assert.False(Store.Remove(_dev, added.Connection.Id).Ok);
        Assert.False(Store.Update(_dev, added.Connection.ToDto(), null, false).Ok);
        Assert.Single(Store.List(_ana));
    }

    [Fact]
    public void A_password_is_kept_only_when_asked_and_forgetting_it_works()
    {
        var notKept = Store.Add(_ana, Mine("A"), "Ana-Pass-1", remember: false).Connection!;
        var kept = Store.Add(_ana, Mine("B"), "Ana-Pass-2", remember: true).Connection!;

        Assert.False(notKept.HasRememberedPassword);
        Assert.Null(Store.Password(_ana, notKept.Id));
        Assert.True(kept.HasRememberedPassword);

        var forgotten = Store.ForgetPassword(_ana, kept.Id);

        Assert.True(forgotten.Ok);
        Assert.False(forgotten.Connection!.HasRememberedPassword);
        Assert.Null(Store.Password(_ana, kept.Id));
    }

    [Fact]
    public void Windows_authentication_keeps_no_password()
    {
        var dto = Mine();
        dto.WindowsAuth = true;

        var added = Store.Add(_ana, dto, "ignored", remember: true).Connection!;

        Assert.False(added.HasRememberedPassword);
        Assert.Null(added.Login);
    }

    [Fact]
    public void A_dto_never_carries_the_password()
    {
        var added = Store.Add(_ana, Mine(), "Ana-Pass-1", remember: true).Connection!;

        var bytes = MessagePack.MessagePackSerializer.Serialize(added.ToDto());

        Assert.DoesNotContain("Ana-Pass-1", Encoding.UTF8.GetString(bytes));
    }

    [Fact]
    public void Deleting_the_account_removes_its_connections()
    {
        Store.Add(_ana, Mine(), "Ana-Pass-1", remember: true);
        Store.Add(_dev, Mine(), "Dev-Pass-1", remember: true);

        var deleted = AkmlSql.Engine.Team.TeamUserDeletion.Delete(_kit.Services, _ana,
            new AkmlSql.Engine.Team.UserDeletionChoice(AkmlSql.Engine.Team.TeamStore.OwnerUserId, null, DeletePrivateQueries: true));

        Assert.True(deleted.Ok, string.Join(" ", deleted.Problems));
        Assert.Empty(Store.List(_ana));
        Assert.Single(Store.List(_dev));
    }
}
