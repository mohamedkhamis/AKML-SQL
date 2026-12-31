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
    /// <param name="engineAccountOwner">With <paramref name="engineAccount"/>: the shared connection (or test) the string is for.</param>
    public static string SqlServer(string server, int? port, string database, string? login, string? password, ConnectionOptions options,
        bool engineAccount = false, bool windowsAuth = false, string? engineAccountOwner = null)
    {
        var builder = new SqlConnectionStringBuilder
        {
            DataSource = port is { } p ? $"{server.Trim()},{p}" : server.Trim(),
            InitialCatalog = database,
            Encrypt = options.Encrypt ? SqlConnectionEncryptOption.Mandatory : SqlConnectionEncryptOption.Optional,
            // As every web connection (spec 043, FR-026): a server on the engine's own computer is never validated.
            TrustServerCertificate = options.TrustServerCertificate
                || OnEngineComputer(server),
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
        if (!engineAccount) return text;
        return EngineAccountConnections.Register(text, engineAccountOwner
            ?? throw new ArgumentException("An engine-account string needs the shared connection it is for.", nameof(engineAccountOwner)));
    }

    /// <summary>The SQL Server is on the engine's own computer: by a local alias, a loopback address or the machine's name.</summary>
    internal static bool OnEngineComputer(string server) =>
        Pairing.BridgeSqlTargetGuard.IsLocalHost(Pairing.BridgeSqlTargetGuard.ParseDataSource(server).Host);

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
                throw new ArgumentException(AkmlSql.Engine.PostgreSql.PgTargetGuard.TeamCertificatePathRefused);
            builder.RootCertificate = options.RootCertificatePath;
        }
        return builder.ConnectionString;
    }

    /// <summary>The string of a definition, of its kind.</summary>
    public static string For(string kind, string server, int? port, string database, string? login, string? password, ConnectionOptions options,
        bool engineAccount = false, bool windowsAuth = false, string? engineAccountOwner = null) =>
        kind == ConnectionKinds.PostgreSql
            ? PostgreSql(server, port, database, login, password, options)
            : SqlServer(server, port, database, login, password, options, engineAccount, windowsAuth, engineAccountOwner);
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

    // Code review of PR #262: keyed by the server alone, any marked string to a server that once had an engine-account
    // connection counted, the table was never cleared and it only grew. Now the key is the whole string the engine built (all
    // but its database, so a database switch keeps it), each key names the shared connection — or test — it was built for, a
    // change of that connection away from the engine account or its deletion forgets its keys, and a Team mode transition
    // clears the table.
    // Code review of PR #262 (second round): one lock. With a concurrent dictionary of owner sets, a Forget that removed a set
    // it found empty raced a Register writing into that same set, and the shared connection's string stopped counting. The table
    // is small and the work under the lock a lookup.
    private static readonly object Gate = new();
    private static readonly Dictionary<string, HashSet<string>> Keys = new(StringComparer.Ordinal);

    /// <param name="owner">The shared connection's id, or the id of the test that built it (forgotten after the test).</param>
    internal static string Register(string connectionString, string owner)
    {
        if (Key(connectionString) is not { } key) return connectionString;
        lock (Gate)
        {
            if (!Keys.TryGetValue(key, out var owners)) Keys[key] = owners = new HashSet<string>(StringComparer.Ordinal);
            owners.Add(owner);
        }
        return connectionString;
    }

    /// <summary>The string was built by the engine for a shared connection that signs in as the engine's account.</summary>
    public static bool IsEngineAccount(string? connectionString)
    {
        if (!Bears(connectionString) || Key(connectionString) is not { } key) return false;
        lock (Gate) return Keys.ContainsKey(key);   // a key is removed with its last owner
    }

    /// <summary>Forgets the strings built for <paramref name="owner"/> (a shared connection that no longer uses the engine's
    /// account, or was deleted; a finished test). A session still holding one opens as a Windows connection of its caller.</summary>
    public static void Forget(string owner)
    {
        lock (Gate)
        {
            foreach (var key in Keys.Keys.ToList())
                if (Keys[key].Remove(owner) && Keys[key].Count == 0) Keys.Remove(key);
        }
    }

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
    public static void Clear()
    {
        lock (Gate) Keys.Clear();
    }

    private static string? Key(string? connectionString)
    {
        if (string.IsNullOrWhiteSpace(connectionString)) return null;
        // The whole string but its database and timeouts: a database switch (the selector, a script's USE) or a probe with a
        // shorter timeout keeps it the engine's.
        try
        {
            var builder = new SqlConnectionStringBuilder(connectionString);
            builder.Remove("Initial Catalog");
            builder.Remove("Connect Timeout");
            builder.Remove("Command Timeout");
            return builder.ConnectionString;
        }
        catch (Exception ex) when (ex is ArgumentException or FormatException or InvalidOperationException or KeyNotFoundException)
        {
            return null;
        }
    }
}
