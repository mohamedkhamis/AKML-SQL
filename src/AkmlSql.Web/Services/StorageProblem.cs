namespace AkmlSql.Web.Services;

/// <summary>UI test 2026-12-29, CN-20: why the browser does not open the app's database, as the browser words it.</summary>
public sealed record StorageProblem(string Name, string Message)
{
    /// <summary>The name <c>akml-indexeddb.js</c> gives an upgrade that another tab of the app holds up.</summary>
    public const string UpgradeBlocked = "UpgradeBlocked";

    /// <summary>The database was written by a newer version of this page.</summary>
    public const string NewerVersion = "VersionError";

    /// <summary>No room left, for this address or on the disk.</summary>
    public const string Full = "QuotaExceededError";
}
