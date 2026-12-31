using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using AkmlSql.Core;
using Serilog;

namespace AkmlSql.Engine.Execution
{
    /// <summary>
    /// Ties an editable result to the connection it was read through. Every execute reply carries the stamp of the
    /// session's connection after the run (<see cref="Core.Ipc.Messages.ExecuteQueryResult.ConnectionStamp"/>), the
    /// grid sends it back with its edits, and <see cref="ApplyChangesHandler"/> refuses edits whose stamp is not the
    /// session's current one. The connection string names the server, the login and the database (a database switch
    /// rewrites it), so a different server, login, database or kind changes the stamp.
    ///
    /// <para>The stamp is an HMAC under this installation's own random key: it says nothing about the connection string to the
    /// browser, and a stamp from another engine never matches. The key is kept over a restart, protected for the engine's Windows
    /// account (UI test 2026-12-29, GR-7): a new key per process refused every edit that was pending while the engine restarted,
    /// although the tab was back on the very same connection.</para>
    /// </summary>
    public static class ConnectionStamp
    {
        private const int KeySize = 32;
        private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("AKML SQL connection stamp v1");
        private static readonly Lazy<byte[]> Key = new(() => LoadOrCreateKey(Path.Combine(Constants.AppDataPath, "connection-stamp.key")));

        /// <summary>The key in <paramref name="path"/>, made there when it is missing or cannot be read. When it cannot be kept, a key
        /// for this process alone: stamps then end with the engine, as they did before.</summary>
        internal static byte[] LoadOrCreateKey(string path)
        {
            try
            {
                bool unreadable = File.Exists(path);
                if (ReadKey(path) is { } kept) return kept;
                var key = RandomNumberGenerator.GetBytes(KeySize);
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
                try
                {
                    File.WriteAllBytes(temp, ProtectedData.Protect(key, Entropy, DataProtectionScope.CurrentUser));
                    File.Move(temp, path, overwrite: unreadable);
                    return key;
                }
                catch (IOException) when (ReadKey(path) is not null)
                {
                    return ReadKey(path)!;   // another engine of this account made it at the same moment
                }
                finally
                {
                    if (File.Exists(temp)) File.Delete(temp);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException)
            {
                Log.Warning(ex, "ConnectionStamp: the key could not be kept; results of this engine process can be edited until it stops");
                return RandomNumberGenerator.GetBytes(KeySize);
            }
        }

        private static byte[]? ReadKey(string path)
        {
            if (!File.Exists(path)) return null;
            try
            {
                var key = ProtectedData.Unprotect(File.ReadAllBytes(path), Entropy, DataProtectionScope.CurrentUser);
                return key.Length == KeySize ? key : null;
            }
            catch (CryptographicException) { return null; }   // damaged, or copied from another account
        }

        /// <summary>The stamp of a session connected to <paramref name="connectionString"/>; null when there is no connection.</summary>
        public static string? Of(DatabaseKind kind, string? connectionString)
        {
            if (string.IsNullOrEmpty(connectionString)) return null;
            var data = Encoding.UTF8.GetBytes(((int)kind).ToString(System.Globalization.CultureInfo.InvariantCulture) + "\n" + InOneForm(kind, connectionString));
            return Convert.ToHexString(HMACSHA256.HashData(Key.Value, data));
        }

        /// <summary>
        /// UI test 2026-12-29, GR-7: the same connection in one spelling, every setting of it included. A switch of database rewrites
        /// the session's string (<c>Data Source</c> for <c>Server</c>, <c>True</c> for <c>true</c>, another order); after an engine
        /// restart the page connects with its own spelling again, and the edits were refused as "a different connection".
        /// </summary>
        private static string InOneForm(DatabaseKind kind, string connectionString)
        {
            try
            {
                var provider = kind == DatabaseKind.PostgreSql
                    ? new Npgsql.NpgsqlConnectionStringBuilder(connectionString).ConnectionString
                    : new Microsoft.Data.SqlClient.SqlConnectionStringBuilder(connectionString).ConnectionString;
                var settings = new System.Data.Common.DbConnectionStringBuilder { ConnectionString = provider };
                var sorted = new System.Data.Common.DbConnectionStringBuilder();
                foreach (var name in settings.Keys.Cast<string>().Order(StringComparer.Ordinal)) sorted[name] = settings[name];
                return sorted.ConnectionString;
            }
            catch (Exception ex) when (ex is ArgumentException or FormatException or InvalidOperationException or OverflowException)
            {
                return connectionString;   // nothing can be opened with it either
            }
        }

        /// <summary>
        /// True when edits stamped <paramref name="stamp"/> may be written through the session's current connection. An
        /// empty stamp comes from an older web bundle that does not send one, and is accepted as before.
        /// </summary>
        public static bool Allows(string? stamp, DatabaseKind kind, string? connectionString)
        {
            if (string.IsNullOrEmpty(stamp)) return true;
            var current = Of(kind, connectionString);
            return current != null
                && CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(stamp), Encoding.ASCII.GetBytes(current));
        }

        /// <summary>What the grid shows when the engine refuses stale edits.</summary>
        public const string StaleMessage =
            "These results came from a different connection (another server, login, database or engine). " +
            "Nothing was written. Run the query again on the current connection to edit its rows.";
    }
}
