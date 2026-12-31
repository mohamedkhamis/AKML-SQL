using Microsoft.Data.Sqlite;

namespace AkmlSql.Engine.Team.Backup;

/// <summary>
/// UI test 2026-12-29, ER-6: why a folder cannot take the backups. The message is written for the administrator who typed the path: it
/// names the one thing that is wrong and what to do, and nothing about the server that was not typed.
/// </summary>
internal sealed class BackupFolderException(string message, Exception? cause = null) : ArgumentException(message, cause)
{
    internal const string NotFull = @"Type the full path of the folder with its drive, for example D:\AKML backups.";
    internal const string Quotes = "Type the path without the quotes around it.";
    internal const string Network = "Choose a folder on a disk of the computer the AKML server runs on, not a network share or drive.";
    internal const string Alias = @"Use the plain path: without \\?\ or \\.\ before it, and without a folder name that ends with a dot or a space.";
    internal const string Characters = "A folder name cannot contain < > : \" | ? or *.";
    internal const string TooLong = "That path is too long. Choose a shorter one.";
    internal const string Link = "The path goes through a link to another folder. Use the path of the real folder.";
    internal const string WebFiles = "That folder belongs to the files of the web page, which every browser can read. Choose a folder outside it.";
    internal const string TeamStore = "That folder is inside AKML's own Team folder, which a restore replaces. Choose a folder outside it.";
    /// <summary>The web folder or the Team folder itself is not a plain path, so what is inside it cannot be told.</summary>
    internal const string OwnFolders = "No backup folder can be used: the path of the AKML server's own data or web files goes through a link, so AKML cannot tell what is inside them.";
    internal const string NotAllowed = "The AKML server's Windows account may not write to that folder. Allow it to, or choose another folder.";
    internal const string WriteProtected = "The disk of that folder is write-protected. Choose a folder on another disk.";
    internal const string DiskFull = "The disk of that folder is full. Make space on it, or choose a folder on another disk.";
    internal const string Unusable = "Windows could not write to that folder. Check the folder and its disk, or choose another folder.";

    internal static string NoDrive(string drive) =>
        $"The AKML server has no drive {drive}, or the drive is not ready. Choose a folder on a disk of the server itself.";
    internal static string IsFile(string name) => $"{name} is a file, not a folder. Choose a folder.";

    /// <summary>What went wrong while the folder was made or written to.</summary>
    internal static BackupFolderException From(Exception ex) => ex as BackupFolderException ?? new(ex switch
    {
        UnauthorizedAccessException => NotAllowed,
        PathTooLongException => TooLong,
        IOException when IsDiskFull(ex) => DiskFull,
        IOException { HResult: WriteProtect } => WriteProtected,
        IOException { HResult: InvalidName } or ArgumentException or NotSupportedException => Characters,
        _ => Unusable,
    }, ex);

    // HRESULT_FROM_WIN32 of ERROR_WRITE_PROTECT, ERROR_HANDLE_DISK_FULL, ERROR_DISK_FULL and ERROR_INVALID_NAME.
    private const int WriteProtect = unchecked((int)0x80070013), HandleDiskFull = unchecked((int)0x80070027),
        DiskIsFull = unchecked((int)0x80070070), InvalidName = unchecked((int)0x8007007B);
    private const int SqliteFull = 13;

    internal static bool IsDiskFull(Exception ex) =>
        ex is IOException { HResult: HandleDiskFull or DiskIsFull } or SqliteException { SqliteErrorCode: SqliteFull };
}
