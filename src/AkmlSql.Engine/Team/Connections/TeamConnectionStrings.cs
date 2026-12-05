using System.Collections.Concurrent;
using AkmlSql.Core.Ipc.Messages;
using AkmlSql.Core.Connections;
using Microsoft.Data.SqlClient;
using Npgsql;

namespace AkmlSql.Engine.Team.Connections;

/// <summary>
/// Spec 048 (T122, research R13): the connection strings the engine builds from a stored definition (a shared connection, or a
/// personal one with a remembered password). The browser's string is never used for them, so a password can only go to the
/// server the definition names.
/// </summary>
public static class TeamConnectionStrings
{
    /// <summary>The application name of the web edition's SQL Server connections.</summary>
    public const string SqlServerApplicationName = "AKML SQL Web";

    /// <param name="engineAccount">Windows authentication as the engine's own account (a shared <c>engineWindows</c> connection).</param>
    /// <param name="windowsAuth">Windows authentication as whoever opens it (a personal connection; the browser's user).</param>
    public static string SqlServer(string server, int? port, string database, string? login, string? password, ConnectionOptions options,
        bool engineAccount = false, bool windowsAuth = false)
    {
        var builder = new SqlConnectionStringBuilder
        {
            DataSource = port is { } p ? $"{server.Trim()},{p}" : server.Trim(),
            InitialCatalog = database,
            Encrypt = options.Encrypt ? SqlConnectionEncryptOption.Mandatory : SqlConnectionEncryptOption.Optional,
            // As every web connection (spec 043, FR-026): a server on the engine's own computer is never validated.
            TrustServerCertificate = options.TrustServerCertificate
                || Pairing.BridgeSqlTargetGuard.IsLocalHost(Pairing.BridgeSqlTargetGuard.ParseDataSource(server).Host),
            ApplicationName = engineAccount ? EngineAccountConnections.ApplicationName : SqlServerApplicationName,
            ConnectTimeout = 15,
        };
        if (engineAccount || windowsAuth)
        {
            builder.IntegratedSecurity = true;
        }
        else
        {
            builder.UserID = login ?? string.Empty;
            if (!string.IsNullOrEmpty(password)) builder.Password = password;
        }
        var text = builder.ConnectionString;
        return engineAccount ? EngineAccountConnections.Register(text) : text;
    }

    public static string PostgreSql(string server, int? port, string database, string? login, string? password, ConnectionOptions options)
    {
        var builder = new NpgsqlConnectionStringBuilder
        {
            Host = server.Trim(),
            Port = port ?? 5432,
            Database = database,
            Username = login ?? string.Empty,
            ApplicationName = PgConnectionString.ApplicationName,
        };
        if (!string.IsNullOrEmpty(password)) builder.Password = password;
        builder.SslMode = Enum.Parse<SslMode>(PgConnectionString.DriverSslMode(options.SslMode));
        if (!string.IsNullOrWhiteSpace(options.RootCertificatePath))
        {
            if (!AkmlSql.Engine.PostgreSql.PgTargetGuard.IsLocalCanonicalPath(options.RootCertificatePath))
                throw new ArgumentException(AkmlSql.Engine.PostgreSql.PgTargetGuard.CertificatePathRefused);
            builder.RootCertificate = options.RootCertificatePath;
        }
        return builder.ConnectionString;
    }

    /// <summary>The string of a definition, of its kind.</summary>
    public static string For(string kind, string server, int? port, string database, string? login, string? password, ConnectionOptions options,
        bool engineAccount = false, bool windowsAuth = false) =>
        kind == ConnectionKinds.PostgreSql
            ? PostgreSql(server, port, database, login, password, options)
            : SqlServer(server, port, database, login, password, options, engineAccount, windowsAuth);
}

/// <summary>
/// Spec 048 (T125, authorization.md §7): the SQL Server connections that sign in as the engine's own Windows account — a shared
/// connection the administrator set to <c>engineWindows</c>. <c>SqlOpen</c> never impersonates the browser's user for one of
/// them, and only the engine makes them: such a string carries <see cref="ApplicationName"/> and is registered here when the
/// engine builds it (the key is its server, so a database switch keeps it). A string from a browser that names
/// <see cref="ApplicationName"/> is refused (<c>BridgeSqlTargetGuard</c>), so no browser can pass for one.
/// </summary>
public static class EngineAccountConnections
{
    public const string ApplicationName = "AKML SQL (shared connection, engine account)";

    private static readonly ConcurrentDictionary<string, byte> Keys = new(StringComparer.Ordinal);

    internal static string Register(string connectionString)
    {
        if (Key(connectionString) is { } key) Keys[key] = 0;
        return connectionString;
    }

    /// <summary>The string was built by the engine for a shared connection that signs in as the engine's account.</summary>
    public static bool IsEngineAccount(string? connectionString) =>
        Bears(connectionString) && Key(connectionString) is { } key && Keys.ContainsKey(key);

    /// <summary>The string names the engine-account application name (from a browser: refused).</summary>
    public static bool Bears(string? connectionString)
    {
        if (string.IsNullOrWhiteSpace(connectionString)) return false;
        try
        {
            return string.Equals(new SqlConnectionStringBuilder(connectionString).ApplicationName?.Trim(), ApplicationName, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is ArgumentException or FormatException or InvalidOperationException or KeyNotFoundException)
        {
            return false;
        }
    }

    /// <summary>Forgets every registered string (a Team mode transition clears the sessions that used them).</summary>
    public static void Clear() => Keys.Clear();

    private static string? Key(string? connectionString)
    {
        if (string.IsNullOrWhiteSpace(connectionString)) return null;
        // The server alone: the marker name (which only the engine writes) says the rest, and a database switch or another
        // timeout keeps the connection the engine's.
        try { return (new SqlConnectionStringBuilder(connectionString).DataSource ?? string.Empty).Trim().ToLowerInvariant(); }
        catch (Exception ex) when (ex is ArgumentException or FormatException or InvalidOperationException or KeyNotFoundException)
        {
            return null;
        }
    }
}
