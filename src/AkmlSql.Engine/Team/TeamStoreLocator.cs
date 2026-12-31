using AkmlSql.Engine.Pairing;

namespace AkmlSql.Engine.Team;

/// <summary>
/// Spec 048 (research R2, contracts/storage-and-backup.md §1): where one engine's Team store lives. Everything Team mode keeps
/// is under <see cref="Root"/>, so a backup is one folder and a restore replaces one folder.
/// </summary>
/// <param name="Root">The <c>team</c> folder.</param>
/// <param name="ConfigPath">The canonical <c>--config</c> path the location was derived from; null for an engine without one.</param>
/// <param name="IsServiceDefault">The config is the installed service's own (<c>%ProgramData%\AKML SQL Web\config.json</c>):
/// only then may the support tool stop and start the <c>AkmlSqlWebEngine</c> service (restore).</param>
public sealed record TeamStoreLocation(string Root, string? ConfigPath, bool IsServiceDefault)
{
    public string TeamDbPath => Path.Combine(Root, "team.db");
    public string AuditDbPath => Path.Combine(Root, "audit.db");
    public string HistoryDbPath => Path.Combine(Root, "history.db");
    public string KeysFolder => Path.Combine(Root, "keys");
    public string UsersFolder => Path.Combine(Root, "users");
    public string SharedFolder => Path.Combine(Root, "shared");
    public string DefaultBackupFolder => Path.Combine(Root, "backups");
}

/// <summary>Spec 048 (T019): resolves a <see cref="TeamStoreLocation"/> from the engine's <c>--config</c>.</summary>
public static class TeamStoreLocator
{
    /// <summary>The installed service's config, <c>%ProgramData%\AKML SQL Web\config.json</c>.</summary>
    public static string DefaultServiceConfigPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "AKML SQL Web", "config.json");

    /// <summary>
    /// <c>&lt;directory of --config&gt;\team</c>; without a config, <c>Constants.AppDataPath\team</c> (an SSMS-started engine,
    /// which uses it for the saved-queries library only). Deriving it from the config gives every sandbox engine a test starts its
    /// own store with no new setting.
    /// </summary>
    public static TeamStoreLocation Resolve(string? configPath)
    {
        if (string.IsNullOrWhiteSpace(configPath))
            return new TeamStoreLocation(Path.Combine(AkmlSql.Core.Constants.AppDataPath, "team"), null, IsServiceDefault: false);

        var full = Path.GetFullPath(configPath);
        var directory = Path.GetDirectoryName(full) ?? throw new ArgumentException("The config path has no folder.", nameof(configPath));
        var isServiceDefault = string.Equals(full, Path.GetFullPath(DefaultServiceConfigPath), StringComparison.OrdinalIgnoreCase);
        return new TeamStoreLocation(Path.Combine(directory, "team"), full, isServiceDefault);
    }

    /// <summary>
    /// Creates the <c>team</c> folder. It inherits its parent's ACL: for the installed service that parent is
    /// <c>%ProgramData%\AKML SQL Web</c>, which the installer hardens to Administrators and SYSTEM; when that default parent is
    /// missing (a service started outside the installer) it is first created hardened, as the PIN file's folder is.
    /// </summary>
    public static void EnsureRoot(TeamStoreLocation location)
    {
        var parent = Path.GetDirectoryName(location.Root);
        if (location.IsServiceDefault && parent != null && !Directory.Exists(parent))
            SecureDirectory.EnsureSecured(parent);
        Directory.CreateDirectory(location.Root);
    }
}
