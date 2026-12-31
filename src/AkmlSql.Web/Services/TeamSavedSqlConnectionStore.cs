using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using AkmlSql.Core;
using AkmlSql.Core.Ipc.Messages;

namespace AkmlSql.Web.Services;

/// <summary>
/// Spec 048 (T128, web-ui.md §8, research R19): the saved connections the Connect to database dialog lists. With Team mode off
/// they are this browser's (IndexedDB, as before). With Team mode on they are the account's on the AKML server: the shared
/// connections granted to it (read-only here: the administrator manages them) and its personal connections; list, add, update
/// and remove go to <see cref="ITeamConnections"/>, and nothing is written to the browser. The most recently used row is kept
/// for this page only.
/// </summary>
internal sealed class TeamSavedSqlConnectionStore : ISavedSqlConnectionStore
{
    /// <summary>The id a shared row has in the dialog, so it never meets a personal id.</summary>
    internal const string SharedPrefix = LibraryConnectionRefs.Shared;

    internal const string ManagedByAdministrator = "Shared connections are managed by your administrator.";

    private readonly ISavedSqlConnectionStore _local;
    private readonly ITeamAccount _account;
    private readonly ITeamConnections _team;
    private string? _activeId;

    public TeamSavedSqlConnectionStore(ISavedSqlConnectionStore local, ITeamAccount account, ITeamConnections team)
    {
        _local = local ?? throw new ArgumentNullException(nameof(local));
        _account = account ?? throw new ArgumentNullException(nameof(account));
        _team = team ?? throw new ArgumentNullException(nameof(team));
    }

    private bool TeamOn => _account.IsTeamOn;

    public async Task<IReadOnlyList<SavedSqlConnection>> ListAsync()
    {
        if (!TeamOn) return await _local.ListAsync().ConfigureAwait(false);
        await _team.RefreshAsync().ConfigureAwait(false);
        return Rows();
    }

    private List<SavedSqlConnection> Rows() => RowsOf(_team);

    /// <summary>The rows as last read, without asking the server: what a list shows when <see cref="ITeamConnections.Changed"/> says so.</summary>
    internal static List<SavedSqlConnection> RowsOf(ITeamConnections team) =>
        team.Shared.Select(FromShared).OrderBy(c => c.Name, StringComparer.OrdinalIgnoreCase)
            .Concat(team.Personal.Select(FromPersonal).OrderBy(c => c.Name, StringComparer.OrdinalIgnoreCase))
            .ToList();

    public async Task<SavedSqlConnection?> GetAsync(string id)
    {
        if (!TeamOn) return await _local.GetAsync(id).ConfigureAwait(false);
        if (string.IsNullOrEmpty(id)) return null;
        var row = Rows().FirstOrDefault(c => c.Id == id);
        if (row != null) return row;
        await _team.RefreshAsync().ConfigureAwait(false);
        return Rows().FirstOrDefault(c => c.Id == id);
    }

    public async Task AddAsync(SavedSqlConnection connection)
    {
        if (!TeamOn) { await _local.AddAsync(connection).ConfigureAwait(false); return; }
        ArgumentNullException.ThrowIfNull(connection);
        if (connection.IsShared) throw new InvalidOperationException(ManagedByAdministrator);
        var reply = await _team.SavePersonalAsync(PersonalConnectionActions.Add, ToPersonal(connection)).ConfigureAwait(false);
        if (!reply.Ok || reply.Connection == null) throw Refused(reply, "The connection was not saved.");
        connection.Id = reply.Connection.Id;
        TakeSaved(connection, reply.Connection);
    }

    public async Task UpdateAsync(SavedSqlConnection connection)
    {
        if (!TeamOn) { await _local.UpdateAsync(connection).ConfigureAwait(false); return; }
        ArgumentNullException.ThrowIfNull(connection);
        if (connection.IsShared || connection.Id.StartsWith(SharedPrefix, StringComparison.Ordinal))
            throw new InvalidOperationException(ManagedByAdministrator);
        var dto = ToPersonal(connection);
        dto.Id = connection.Id;
        var reply = await _team.SavePersonalAsync(PersonalConnectionActions.Update, dto).ConfigureAwait(false);
        if (!reply.Ok || reply.Connection == null) throw Refused(reply, "The connection was not saved.");
        TakeSaved(connection, reply.Connection);
    }

    /// <summary>LN-1: a change without an answer is no refusal; what became of it is known later.</summary>
    private InvalidOperationException Refused(PersonalConnectionResponse reply, string otherwise)
    {
        var problem = reply.Problems.FirstOrDefault() ?? otherwise;
        return LostAnswer.Is(problem) && _team.Unsettled is { } settled ? new UnsettledChangeException(problem, settled) : new InvalidOperationException(problem);
    }

    /// <summary>The two say the same of a connection, whatever its id and version: its name, database, server, sign-in and security.</summary>
    internal static bool SameDefinition(PersonalConnectionDto one, PersonalConnectionDto other)
    {
        SavedSqlConnection a = FromPersonal(one), b = FromPersonal(other);
        // The server fills in the database that was left out.
        static string Database(SavedSqlConnection c) =>
            !string.IsNullOrWhiteSpace(c.Database) ? c.Database.Trim() : c.Kind == DatabaseKind.PostgreSql ? "postgres" : "master";
        return string.Equals(a.Name?.Trim(), b.Name?.Trim(), StringComparison.Ordinal)
               && string.Equals(Database(a), Database(b), StringComparison.OrdinalIgnoreCase)
               && ConnectionBinding.FromSaved(a).SameConnectionAs(b);
    }

    // What the server says of the row it saved. A changed server or login takes the remembered password with it (CN-16).
    private static void TakeSaved(SavedSqlConnection connection, PersonalConnectionDto saved)
    {
        connection.PersonalConnectionId = saved.Id;
        connection.RowVersion = saved.RowVersion;
        connection.RememberPassword = saved.HasRememberedPassword;
    }

    public async Task RemoveAsync(string id)
    {
        if (!TeamOn) { await _local.RemoveAsync(id).ConfigureAwait(false); return; }
        if (string.IsNullOrEmpty(id)) return;
        if (id.StartsWith(SharedPrefix, StringComparison.Ordinal)) throw new InvalidOperationException(ManagedByAdministrator);
        var reply = await _team.SavePersonalAsync(PersonalConnectionActions.Remove, new PersonalConnectionDto { Id = id }).ConfigureAwait(false);
        if (!reply.Ok) throw Refused(reply, "The connection was not removed.");
        if (_activeId == id) _activeId = null;
    }

    public Task<string?> GetActiveIdAsync() => TeamOn ? Task.FromResult(_activeId) : _local.GetActiveIdAsync();

    public Task SetActiveIdAsync(string? id)
    {
        if (!TeamOn) return _local.SetActiveIdAsync(id);
        _activeId = id;
        return Task.CompletedTask;
    }

    // ── a remembered password of the account's own connection ────────────────────────────────────────────────

    /// <summary>What became of a Forget: whether the server keeps no password now, what to say, and the connection as it is saved
    /// now (null when it was removed, or the server did not say).</summary>
    internal sealed record ForgetOutcome(bool Forgotten, string Message, SavedSqlConnection? Row);

    internal const string ChangedInAnotherWindow = "This connection was changed in another window.";
    internal const string RemovedInAnotherWindow = "This connection was removed in another window.";
    internal const string PasswordForgotten = "The remembered password was forgotten.";
    internal const string ForgetUnanswered =
        "The AKML server did not confirm that it forgot the password; it may still be remembered on the AKML server.";

    /// <summary>
    /// UI test 2026-12-29, CN-13: the server forgets the password of the version it is asked about, so a connection that was
    /// changed in another window meanwhile is refused. The list is read again then: the same server and login is still what the
    /// user meant, and is forgotten as it is now; one that leads somewhere else is only shown.
    /// </summary>
    internal static async Task<ForgetOutcome> ForgetPasswordAsync(ITeamConnections team, SavedSqlConnection row)
    {
        var reply = await team.SavePersonalAsync(PersonalConnectionActions.ForgetPassword, ToPersonal(row)).ConfigureAwait(false);
        if (reply is { Ok: true, Connection: not null }) return new ForgetOutcome(true, PasswordForgotten, FromPersonal(reply.Connection));

        if (await team.RefreshAsync().ConfigureAwait(false) == null) return new ForgetOutcome(false, ForgetUnanswered, null);
        if (team.Personal.FirstOrDefault(p => p.Id == row.Id) is not { } dto) return new ForgetOutcome(true, RemovedInAnotherWindow, null);
        var now = FromPersonal(dto);
        if (now.RowVersion == row.RowVersion)
            return new ForgetOutcome(false, (reply.Problems.FirstOrDefault() ?? "The AKML server refused.") + " The password is still remembered.", now);
        if (!now.RememberPassword) return new ForgetOutcome(true, ChangedInAnotherWindow + " No password is remembered for it now.", now);
        if (!ConnectionBinding.FromSaved(row).SameConnectionAs(now))
            return new ForgetOutcome(false, ChangedInAnotherWindow + " Check it, then try again.", now);

        reply = await team.SavePersonalAsync(PersonalConnectionActions.ForgetPassword, ToPersonal(now)).ConfigureAwait(false);
        return reply is { Ok: true, Connection: not null }
            ? new ForgetOutcome(true, ChangedInAnotherWindow + " " + PasswordForgotten, FromPersonal(reply.Connection))
            : new ForgetOutcome(false, ChangedInAnotherWindow + " Try again.", now);
    }

    // ── mapping ──────────────────────────────────────────────────────────────────────────────────────────────

    private static DatabaseKind KindOf(string kind) => kind == ConnectionKinds.PostgreSql ? DatabaseKind.PostgreSql : DatabaseKind.SqlServer;

    internal static SavedSqlConnection FromShared(SharedConnectionSummaryDto s) => new()
    {
        Id = SharedPrefix + s.Id,
        Name = s.Name,
        Kind = KindOf(s.Kind),
        Server = s.Server,
        Database = s.DefaultDatabase,
        WindowsAuth = s.UsesEngineWindowsAccount,
        Login = null,
        SharedConnectionId = s.Id,
        GrantLevel = s.Level,
        AllowedDatabases = s.AllowedDatabases ?? Array.Empty<string>(),
        UsesEngineWindowsAccount = s.UsesEngineWindowsAccount,
    };

    internal static SavedSqlConnection FromPersonal(PersonalConnectionDto p)
    {
        var options = Options.Parse(p.Options);
        var kind = KindOf(p.Kind);
        return new SavedSqlConnection
        {
            Id = p.Id,
            Name = p.Name,
            Kind = kind,
            Server = kind == DatabaseKind.SqlServer && p.Port is { } port ? $"{p.Server},{port}" : p.Server,
            Port = kind == DatabaseKind.PostgreSql ? p.Port : null,
            Database = p.Database,
            WindowsAuth = kind == DatabaseKind.SqlServer && p.WindowsAuth,
            Login = p.Login,
            TrustServerCertificate = options.TrustServerCertificate,
            SslMode = kind == DatabaseKind.PostgreSql ? options.SslMode : null,
            RootCertificatePath = kind == DatabaseKind.PostgreSql ? options.RootCertificatePath : null,
            RememberPassword = p.HasRememberedPassword,
            PersonalConnectionId = p.Id,
            RowVersion = p.RowVersion,
        };
    }

    internal static PersonalConnectionDto ToPersonal(SavedSqlConnection c) => new()
    {
        Id = c.PersonalConnectionId ?? (c.Id ?? string.Empty),
        Name = c.Name,
        Kind = c.Kind == DatabaseKind.PostgreSql ? ConnectionKinds.PostgreSql : ConnectionKinds.SqlServer,
        Server = c.Server,
        Port = c.Kind == DatabaseKind.PostgreSql ? c.Port : null,
        Database = c.Database,
        WindowsAuth = c.Kind == DatabaseKind.SqlServer && c.WindowsAuth,
        Login = c.WindowsAuth && c.Kind == DatabaseKind.SqlServer ? null : c.Login,
        Options = new Options(true, c.TrustServerCertificate, c.Kind == DatabaseKind.PostgreSql ? c.SslMode : null,
            c.Kind == DatabaseKind.PostgreSql ? c.RootCertificatePath : null).ToJson(),
        RowVersion = c.RowVersion,
    };

    /// <summary>The definition's options as the engine stores them (camelCase JSON).</summary>
    internal sealed record Options(bool Encrypt = true, bool TrustServerCertificate = false, string? SslMode = null, string? RootCertificatePath = null)
    {
        private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

        public static Options Parse(string? json)
        {
            if (string.IsNullOrWhiteSpace(json)) return new Options();
            try { return JsonSerializer.Deserialize<Options>(json!, Json) ?? new Options(); }
            catch (JsonException) { return new Options(); }
        }

        public string ToJson() => JsonSerializer.Serialize(this, Json);
    }
}
