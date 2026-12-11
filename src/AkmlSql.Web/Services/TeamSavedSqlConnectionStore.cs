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

    private List<SavedSqlConnection> Rows() =>
        _team.Shared.Select(FromShared).OrderBy(c => c.Name, StringComparer.OrdinalIgnoreCase)
            .Concat(_team.Personal.Select(FromPersonal).OrderBy(c => c.Name, StringComparer.OrdinalIgnoreCase))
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
        if (!reply.Ok || reply.Connection == null) throw new InvalidOperationException(reply.Problems.FirstOrDefault() ?? "The connection was not saved.");
        connection.Id = reply.Connection.Id;
        connection.PersonalConnectionId = reply.Connection.Id;
        connection.RowVersion = reply.Connection.RowVersion;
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
        if (!reply.Ok || reply.Connection == null) throw new InvalidOperationException(reply.Problems.FirstOrDefault() ?? "The connection was not saved.");
        connection.PersonalConnectionId = reply.Connection.Id;
        connection.RowVersion = reply.Connection.RowVersion;
    }

    public async Task RemoveAsync(string id)
    {
        if (!TeamOn) { await _local.RemoveAsync(id).ConfigureAwait(false); return; }
        if (string.IsNullOrEmpty(id)) return;
        if (id.StartsWith(SharedPrefix, StringComparison.Ordinal)) throw new InvalidOperationException(ManagedByAdministrator);
        var reply = await _team.SavePersonalAsync(PersonalConnectionActions.Remove, new PersonalConnectionDto { Id = id }).ConfigureAwait(false);
        if (!reply.Ok) throw new InvalidOperationException(reply.Problems.FirstOrDefault() ?? "The connection was not removed.");
        if (_activeId == id) _activeId = null;
    }

    public Task<string?> GetActiveIdAsync() => TeamOn ? Task.FromResult(_activeId) : _local.GetActiveIdAsync();

    public Task SetActiveIdAsync(string? id)
    {
        if (!TeamOn) return _local.SetActiveIdAsync(id);
        _activeId = id;
        return Task.CompletedTask;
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
