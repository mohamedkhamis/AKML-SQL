using System.Data.Common;
using System.Security.Principal;
using AkmlSql.Engine.Pairing;
using Microsoft.Data.SqlClient;

namespace AkmlSql.Engine.Execution;

/// <summary>
/// Owner request of 2026-11-23 ("automatic like SSMS"): where the engine opens a SQL Server connection. A connection with
/// Windows authentication, opened for a browser connection that <see cref="BridgeCaller"/> names, signs in as that browser's
/// Windows user; everything else opens as before — SQL logins, PostgreSQL, the SSMS named pipe and any caller the engine could
/// not place (they sign in as the engine's own account). SqlClient keeps a pool per Windows identity for integrated security,
/// so one user's pooled connections are never handed to another.
/// </summary>
internal static class SqlOpen
{
    public static Task OpenAsync(DbConnection connection, CancellationToken ct)
    {
        // Code review of PR #262 (second round): a signed-in Team user never opens an Entra mode with an ambient identity — it
        // would sign in as the engine's own identity. BridgeSqlTargetGuard.CheckTeam refuses it first; this is the backstop.
        if (connection is SqlConnection entra && Team.Sessions.TeamPrincipal.Current is { SessionId: not null } && UsesEntraAmbient(entra.ConnectionString))
            throw new InvalidOperationException(Team.Connections.ConnectionTexts.EntraAmbientRefused);
        if (connection is not SqlConnection sql || !UsesWindowsIdentity(sql.ConnectionString)) return connection.OpenAsync(ct);

        // Spec 048 (T125): a shared connection the administrator set to the engine's Windows account opens as that account,
        // whoever's browser asked — never as the browser's Windows user.
        if (Team.Connections.EngineAccountConnections.IsEngineAccount(sql.ConnectionString)) return connection.OpenAsync(ct);

        var caller = BridgeCaller.Current;
        if (caller == null || !OperatingSystem.IsWindows())
        {
            // Spec 048 (FR-032): a signed-in Team user's own Windows connection signs in as their Windows user or not at all. It
            // was allowed from a browser on the server; a request from anywhere else (the same tab on another computer) must
            // not open it as the engine's account.
            if (Team.Sessions.TeamPrincipal.Current is { SessionId: not null } && !BridgeConnection.IsBrowserTheEngineUser)
                throw new InvalidOperationException(Team.Connections.ConnectionTexts.WindowsFromAnotherComputer);
            return connection.OpenAsync(ct);
        }
        return WindowsIdentity.RunImpersonatedAsync(caller.AccessToken, () => sql.OpenAsync(ct));
    }

    /// <summary>True for an Entra mode that signs in with the identity of the engine process (not Windows authentication).</summary>
    internal static bool UsesEntraAmbient(string? connectionString)
    {
        if (string.IsNullOrWhiteSpace(connectionString)) return false;
        try
        {
            var builder = new SqlConnectionStringBuilder(connectionString);
            return !builder.IntegratedSecurity && BridgeSqlTargetGuard.UsesAmbientIdentity(builder.Authentication);
        }
        catch (Exception ex) when (ex is ArgumentException or FormatException or InvalidOperationException or KeyNotFoundException)
        {
            return false;
        }
    }

    /// <summary>True for a SQL Server connection string that signs in with the Windows identity of whoever opens it.</summary>
    internal static bool UsesWindowsIdentity(string? connectionString)
    {
        if (string.IsNullOrWhiteSpace(connectionString)) return false;
        try { return new SqlConnectionStringBuilder(connectionString).IntegratedSecurity; }
        catch (Exception ex) when (ex is ArgumentException or FormatException or InvalidOperationException or KeyNotFoundException)
        {
            return false;
        }
    }
}
