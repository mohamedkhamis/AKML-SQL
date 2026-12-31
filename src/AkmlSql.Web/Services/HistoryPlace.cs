using System;
using System.Globalization;
using AkmlSql.Core;
using AkmlSql.Core.Ipc.Messages;

namespace AkmlSql.Web.Services;

/// <summary>
/// UI test 2026-12-29, GR-1: the server and database a query in History ran on. Re-execute runs it there and nowhere else: an
/// UPDATE meant for one database must never reach the one that happens to be open.
/// </summary>
public sealed record HistoryPlace(DatabaseKind Kind, string Server, string Database)
{
    /// <summary>Where <paramref name="entry"/> ran; null when History does not hold both names.</summary>
    public static HistoryPlace? Of(HistoryEntryDto entry) =>
        string.IsNullOrWhiteSpace(entry.Server) || string.IsNullOrWhiteSpace(entry.Database)
            ? null
            : new HistoryPlace(DatabaseKindNames.FromInt(entry.Kind), entry.Server.Trim(), entry.Database.Trim());

    public bool Is(DatabaseKind kind, string? server, string? database) => IsServer(kind, server) && IsDatabase(database);

    /// <summary>The database, compared as its server does: PostgreSQL names are case-sensitive.</summary>
    public bool IsDatabase(string? database) => string.Equals(Database, database?.Trim(),
        Kind == DatabaseKind.PostgreSql ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// The server. A PostgreSQL one is compared by host and port, however it is written (<c>host:port</c>, <c>host,port</c> as a shared
    /// connection says it, or the host alone, which is port 5432): another port is another server.
    /// </summary>
    public bool IsServer(DatabaseKind kind, string? server)
    {
        if (kind != Kind || string.IsNullOrWhiteSpace(server)) return false;
        if (string.Equals(Server, server.Trim(), StringComparison.OrdinalIgnoreCase)) return true;
        if (kind != DatabaseKind.PostgreSql) return false;
        return PgAddress(Server) is { } mine && PgAddress(server) is { } theirs
            && string.Equals(mine.Host, theirs.Host, StringComparison.OrdinalIgnoreCase)
            && (mine.Port ?? SavedSqlConnection.DefaultPostgresPort) == (theirs.Port ?? SavedSqlConnection.DefaultPostgresPort);
    }

    /// <summary>
    /// A PostgreSQL entry that names no port. A connection of one's own used to be recorded so whatever its port was, so nothing is run
    /// on port 5432 without asking.
    /// </summary>
    public bool IsPortUnknown => Kind == DatabaseKind.PostgreSql && PgAddress(Server) is not { Port: not null };

    /// <summary>
    /// How a connection's server is written in the status bar and in History: PostgreSQL always with its port, in one form
    /// (<c>host:port</c>, <c>[ipv6]:port</c>); a SQL Server name as it was typed.
    /// </summary>
    public static string? ServerText(DatabaseKind kind, string? server, int? port = null)
    {
        if (kind != DatabaseKind.PostgreSql || PgAddress(server) is not { } address) return server?.Trim();
        var host = address.Host.Contains(':') ? $"[{address.Host}]" : address.Host;
        return FormattableString.Invariant($"{host}:{address.Port ?? port ?? SavedSqlConnection.DefaultPostgresPort}");
    }

    private static (string Host, int? Port)? PgAddress(string? server)
    {
        var text = (server ?? string.Empty).Trim();
        int comma = text.LastIndexOf(',');
        if (comma > 0 && int.TryParse(text.AsSpan(comma + 1).Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out int port))
            return (text[..comma].Trim().Trim('[', ']'), port);
        var (host, inText, _) = SqlConnectionService.ParseHostAndPort(text, null);
        if (host == null) return null;
        return (host, text.Trim('[', ']') == host ? null : inText);
    }

    public override string ToString() => $"{WebHistoryLogic.KindLabel((int)Kind)} {Server}/{Database}";
}
