using System.Text.Json;
using System.Text;
using System.Runtime.InteropServices;
using AkmlSql.Core.Ipc.Messages;
using AkmlSql.Engine.Team.Audit;
using Microsoft.Data.Sqlite;

namespace AkmlSql.Engine.Team.Backup;

/// <summary>One install's serialized backup work, persisted status, daily schedule and bounded downloads.</summary>
public sealed class BackupService(TeamServices team) : IDisposable
{
    private readonly SemaphoreSlim _work = new(1, 1);
    // Downloads in progress, by user and archive: the archive's length and the offset the next chunk starts at.
    private readonly Dictionary<(string User, string Name), (long Length, long Next)> _downloads = new();
    private Timer? _timer;
    public string? WebRoot { get; set; }
    /// <summary>
    /// Storage-and-backup.md §3 (review R27): the install's public bundle, <c>&lt;engine folder&gt;\..\Web</c>, where
    /// <see cref="PageManifest.ForThisEngine"/> looks. IIS and "Don't host" installs publish the page from it while
    /// <c>bridge.webRoot</c> is empty, so the folder rule treats it as a web root too. Tests set their own.
    /// </summary>
    public string? InstallWebFolder { get; set; }
    internal static string SiblingWebFolder(string engineFolder) => Path.GetFullPath(Path.Combine(engineFolder, "..", "Web"));
    public TimeZoneInfo TimeZone { get; set; } = TimeZoneInfo.Local;
    private const string MissingPassphrase = "Set a backup passphrase before making a backup.";
    public void Start(string? webRoot)
    {
        WebRoot = webRoot;
        InstallWebFolder ??= SiblingWebFolder(AppContext.BaseDirectory);
        _timer ??= new Timer(_ => _ = ScheduledSafelyAsync(), null, TimeSpan.Zero, TimeSpan.FromMinutes(15));
    }
    private async Task ScheduledSafelyAsync() { try { await RunScheduledAsync().ConfigureAwait(false); } catch (Exception) { /* MakeAsync persists failures. */ } }
    private sealed record State(string Folder, DateTimeOffset? Success, DateTimeOffset? Scheduled, DateTimeOffset? Failure, string? Error);
    private State ReadState()
    {
        using var connection = team.Store.OpenIfExists();
        if (connection == null) return new(team.Location.DefaultBackupFolder, null, null, null, null);
        using var cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT folder,last_success_utc,last_scheduled_utc,last_failure_utc,last_error FROM backup_status WHERE id=1";
        using var row = cmd.ExecuteReader();
        if (!row.Read()) return new(team.Location.DefaultBackupFolder, null, null, null, null);
        DateTimeOffset? Stamp(int i) => row.IsDBNull(i) ? null : TeamStore.ParseIso(row.GetString(i));
        return new(row.IsDBNull(0) ? team.Location.DefaultBackupFolder : row.GetString(0), Stamp(1), Stamp(2), Stamp(3), row.IsDBNull(4) ? null : row.GetString(4));
    }
    public BackupStatusDto Status()
    {
        var state = ReadState(); var hasKey = team.BackupKey.HasPassphrase;
        return new() { Folder = state.Folder, HasPassphrase = hasKey, LastSuccessUtc = state.Success,
            LastFailureUtc = state.Failure, LastError = state.Error ?? (hasKey ? null : MissingPassphrase),
            NextDueUtc = team.Mode.IsActivated && hasKey ? NextDue(state.Scheduled) : null };
    }
    private DateTimeOffset NextDue(DateTimeOffset? last)
    {
        var now = team.Store.Now(); var local = TimeZoneInfo.ConvertTime(now, TimeZone);
        var day = local.Date;
        if (last.HasValue && TimeZoneInfo.ConvertTime(last.Value, TimeZone).Date >= day) day = day.AddDays(1);
        var localDue = DateTime.SpecifyKind(day.AddHours(2), DateTimeKind.Unspecified);
        while (TimeZone.IsInvalidTime(localDue)) localDue = localDue.AddMinutes(30);
        var due = new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(localDue, TimeZone));
        if (last.HasValue && due < last.Value.AddHours(20)) due = last.Value.AddHours(20);
        return due < now ? now : due;
    }
    public async Task<bool> RunScheduledAsync()
    {
        if (!team.WebMode || !team.Mode.IsActivated || !team.BackupKey.HasPassphrase || NextDue(ReadState().Scheduled) > team.Store.Now()) return false;
        return (await MakeAsync("scheduled", null).ConfigureAwait(false)).Ok;
    }
    public async Task<BackupResponse> HandleAsync(BackupRequest request, string userId)
    {
        switch (request.Action)
        {
            case BackupActions.Status: return new() { Ok = true, Status = Status() };
            case BackupActions.List: return new() { Ok = true, Status = Status(), Backups = List() };
            case BackupActions.SetPassphrase:
                var had = team.BackupKey.HasPassphrase;
                var problems = team.BackupKey.SetPassphrase(request.Passphrase);
                // UI test 2026-12-29, AD-18: that it changed, never the passphrase (a flag passes AuditSanitizer).
                if (problems.Count == 0) AuditSetting(AuditEvents.BackupPassphraseChanged, userId, new { hadPassphrase = had });
                return new() { Ok = problems.Count == 0, Message = problems.FirstOrDefault(), Status = Status() };
            case BackupActions.SetFolder:
                try
                {
                    var folder = ValidateFolder(request.Folder);
                    var archives = ListArchives(folder); var before = ReadState().Folder;
                    Update("folder=$folder", ("$folder", folder));
                    if (!string.Equals(before, folder, StringComparison.OrdinalIgnoreCase))
                        AuditSetting(AuditEvents.BackupFolderChanged, userId, new { before = new { folder = before }, after = new { folder } });
                    var status = Status();
                    status.Folder = folder;
                    return new() { Ok = true, Status = status, Backups = archives };
                }
                // UI test 2026-12-29, ER-6: one sentence for every reason left the administrator to guess.
                catch (BackupFolderException ex) { return new() { Ok = false, Message = ex.Message, Status = Status() }; }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
                { return new() { Ok = false, Message = BackupFolderException.From(ex).Message, Status = Status() }; }
                catch (SqliteException ex) when (BackupFolderException.IsDiskFull(ex))
                { return new() { Ok = false, Message = "The folder was not saved, because the disk with the AKML server's own data is full.", Status = Status() }; }
            case BackupActions.BackupNow: return await MakeAsync("manual", userId).ConfigureAwait(false);
            case BackupActions.Download: return Download(request, userId);
            default: return new() { Ok = false, Message = "Unknown backup action." };
        }
    }
    /// <exception cref="BackupFolderException">Why the folder cannot take the backups, in words for the page.</exception>
    public string ValidateFolder(string? path)
    {
        var full = CanonicalFolder(path);
        bool inStore, inWebFiles;
        try
        {
            inStore = Within(full, team.Location.Root) && !string.Equals(full, CanonicalFolder(team.Location.DefaultBackupFolder), StringComparison.OrdinalIgnoreCase);
            inWebFiles = (!string.IsNullOrEmpty(WebRoot) && Within(full, WebRoot)) || WithinInstallWebFolder(full);
        }
        catch (ArgumentException ex) { throw new BackupFolderException(BackupFolderException.OwnFolders, ex); }   // not about the folder that was typed
        if (inStore) throw new BackupFolderException(BackupFolderException.TeamStore);
        if (inWebFiles) throw new BackupFolderException(BackupFolderException.WebFiles);
        // ER-6: what this check makes on the way to a folder that cannot be used does not stay on the server. The deepest first.
        var made = new List<string>();
        for (var at = full; at != null && !Directory.Exists(at); at = Path.GetDirectoryName(at)) made.Add(at);
        try
        {
            Directory.CreateDirectory(full); var probe = Path.Combine(full, ".akml-write-" + Guid.NewGuid().ToString("N") + ".tmp");
            try { using var stream = new FileStream(probe, FileMode.CreateNew, FileAccess.Write, FileShare.None); stream.WriteByte(0); }
            finally { if (File.Exists(probe)) File.Delete(probe); }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            foreach (var folder in made)
            {
                try { Directory.Delete(folder); }   // an empty one only
                catch (Exception left) when (left is IOException or UnauthorizedAccessException) { }
            }
            throw BackupFolderException.From(ex);
        }
        return full;
    }

    /// <summary>What Windows would refuse with an error that does not say which: a name it does not allow, or a too long one.</summary>
    private static void CheckNames(string full)
    {
        foreach (var name in full[(Path.GetPathRoot(full) ?? string.Empty).Length..].Split(Path.DirectorySeparatorChar))
        {
            if (name.IndexOfAny(['<', '>', ':', '"', '|', '?', '*']) >= 0 || name.Any(char.IsControl)) throw new BackupFolderException(BackupFolderException.Characters);
            if (name.Length > 255) throw new BackupFolderException(BackupFolderException.TooLong);
        }
    }

    internal static string CanonicalFolder(string? path)
    {
        // "Copy as path" in Windows gives the path in quotes, and it does start with its drive.
        if (path?.Trim() is { Length: > 0 } typed && (typed[0] is '"' or '\'' or '\u201C' || typed[^1] == '"')) throw new BackupFolderException(BackupFolderException.Quotes);
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path)) throw new BackupFolderException(BackupFolderException.NotFull);
        if (path.Contains('\0')) throw new BackupFolderException(BackupFolderException.Characters);
        // Code review of PR #262 (second round): checked before anything touches the path. A share (\\host\share) or a network
        // drive would have the engine — LocalSystem — authenticate to that host as the computer account at every check and every
        // scheduled backup: the NTLM relay BridgeSqlTargetGuard refuses for SQL connections.
        if (IsNetworkPath(path)) throw new BackupFolderException(NetworkFolderText);
        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        // Reject Win32 aliases that could make a safe-looking path refer to the store or web root.
        if (OperatingSystem.IsWindows() && (DevicePrefixes.Any(p => full.StartsWith(p, StringComparison.Ordinal)) ||
            full.Split(Path.DirectorySeparatorChar).Any(part => part.EndsWith('.') || part.EndsWith(' '))))
            throw new BackupFolderException(BackupFolderException.Alias);
        // Before the parts are put together again below: Path.Combine takes a part such as "D:x" for a path of its own.
        if (OperatingSystem.IsWindows()) CheckNames(full);
        // From the top down: a link may lead to another computer, so nothing below one is opened (UI test 2026-12-29, AD-24).
        var chain = new Stack<DirectoryInfo>();
        for (var folder = new DirectoryInfo(full); folder != null; folder = folder.Parent) chain.Push(folder);
        foreach (var folder in chain)
        {
            if (!folder.Exists)
            {
                if (File.Exists(folder.FullName)) throw new BackupFolderException(BackupFolderException.IsFile(folder.Name));
                break;
            }
            if ((folder.Attributes & FileAttributes.ReparsePoint) != 0) throw new BackupFolderException(BackupFolderException.Link);
        }
        if (OperatingSystem.IsWindows())
        {
            // TEMP commonly contains ADMINI~1. Expand existing short names before comparing protected roots.
            var missing = new Stack<string>(); var existing = new DirectoryInfo(full);
            while (!existing.Exists && existing.Parent is { } parent) { missing.Push(existing.Name); existing = parent; }
            if (!existing.Exists) throw new BackupFolderException(BackupFolderException.NoDrive(existing.Name.TrimEnd('\\')));
            var longName = new StringBuilder(32768);
            var length = GetLongPathName(existing.FullName, longName, (uint)longName.Capacity);
            if (length == 0 || length >= longName.Capacity) throw new BackupFolderException(existing.FullName.Length >= 260 ? BackupFolderException.TooLong : BackupFolderException.Unusable);
            full = longName.ToString(); foreach (var part in missing) full = Path.Combine(full, part);
        }
        return full;
    }
    internal const string NetworkFolderText = BackupFolderException.Network;

    /// <summary>The prefixes that hand a path to Windows past the usual rules.</summary>
    private static readonly string[] DevicePrefixes = { @"\\?\", @"\\.\", @"\??\" };

    /// <summary>A UNC path (<c>\\host\share</c>, <c>\\?\UNC\host\share</c>) or a path on a network drive, judged as Windows reads
    /// it: either slash, in any mix (UI test 2026-12-29, AD-24: <c>/\host\share</c> passed). Only the text is looked at. The
    /// other device forms are left to the alias check.</summary>
    internal static bool IsNetworkPath(string path)
    {
        var full = path.Trim();
        if (Path.IsPathFullyQualified(full)) full = Path.GetFullPath(full);
        if (OperatingSystem.IsWindows()) full = full.Replace('/', '\\');
        if (DevicePrefixes.FirstOrDefault(p => full.StartsWith(p, StringComparison.Ordinal)) is { } device)
            return full.AsSpan(device.Length).StartsWith(@"UNC\", StringComparison.OrdinalIgnoreCase);
        if (full.StartsWith(@"\\", StringComparison.Ordinal) || full.StartsWith("//", StringComparison.Ordinal)) return true;
        if (!OperatingSystem.IsWindows() || Path.GetPathRoot(full) is not { Length: > 0 } root) return false;
        try { return new DriveInfo(root).DriveType == DriveType.Network; }
        catch (ArgumentException) { return false; }
    }

    /// <summary>The stored folder, or null when it is not one a backup may use (a share kept from before the check).</summary>
    private static string? UsableFolder(string folder)
    {
        try { return CanonicalFolder(folder); }
        catch (ArgumentException) { return null; }
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint GetLongPathName(string shortPath, StringBuilder longPath, uint capacity);
    private static bool Within(string path, string root) => IsOrUnder(path, CanonicalFolder(root));
    private static bool IsOrUnder(string path, string root) =>
        string.Equals(path, root, StringComparison.OrdinalIgnoreCase) || path.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    private bool WithinInstallWebFolder(string full)
    {
        if (string.IsNullOrEmpty(InstallWebFolder)) return false;
        // Nobody chose this folder, so one that cannot be canonicalised (a junction above a hand-run engine) is compared as
        // written: it must not fail every backup, the default folder's included. Setup refuses such an install tree.
        try { return Within(full, InstallWebFolder); }
        catch (ArgumentException) { return IsOrUnder(full, Path.TrimEndingDirectorySeparator(Path.GetFullPath(InstallWebFolder))); }
    }
    private async Task<BackupResponse> MakeAsync(string kind, string? userId)
    {
        await _work.WaitAsync().ConfigureAwait(false);
        try
        {
            if (!team.Mode.IsActivated) return new() { Ok = false, Message = "Turn on Team mode before making a backup." };
            if (kind == "scheduled" && NextDue(ReadState().Scheduled) > team.Store.Now()) return new() { Ok = false, Status = Status() };
            string? name = null; long? size = null; var retaining = false;
            try
            {
                if (!team.BackupKey.HasPassphrase) throw new InvalidOperationException(MissingPassphrase);
                var folder = ValidateFolder(ReadState().Folder);
                var stamp = TimeZoneInfo.ConvertTime(team.Store.Now(), TimeZone).ToString("yyyyMMdd-HHmmss");
                name = $"AKML-Team-{stamp}-{kind}.akmlbackup";
                // Preserve the specified naming pattern if two manual requests share a clock second.
                var suffix = 0;
                while (File.Exists(Path.Combine(folder, name))) name = $"AKML-Team-{TimeZoneInfo.ConvertTime(team.Store.Now(), TimeZone).AddSeconds(++suffix):yyyyMMdd-HHmmss}-{kind}.akmlbackup";
                var path = Path.Combine(folder, name);
                await Task.Run(() => BackupArchive.CreateSnapshotAsync(team, path, kind)).ConfigureAwait(false);
                size = new FileInfo(path).Length;
                var at = TeamStore.Iso(team.Store.Now());
                Update("last_success_utc=$at,last_failure_utc=NULL,last_error=NULL" + (kind == "scheduled" ? ",last_scheduled_utc=$at" : ""), ("$at", at));
                var kept = ListArchives(folder); retaining = true;
                foreach (var old in kept.Skip(14)) File.Delete(Path.Combine(folder, old.Name));
                retaining = false;
                Audit(AuditEvents.BackupMade, AuditOutcomes.Succeeded, userId, name, size);
                return new() { Ok = true, Status = Status(), Backups = List() };
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or InvalidOperationException or ArgumentException or System.Security.Cryptography.CryptographicException or SqliteException)
            {
                var message = retaining ? "The backup was made, but older backups could not be removed. Check the backup folder."
                    : ex is InvalidDataException ? "The backup data could not be stored in the archive format."
                    // A share that was stored before it was refused: name the reason, not the space on the disk (AD-24).
                    : ex.Message == NetworkFolderText ? "The backup folder is on another computer. " + NetworkFolderText
                    // ER-6: the same reasons as when the folder was chosen, read perhaps the morning after.
                    : ex is BackupFolderException ? "The backup folder cannot be used. " + ex.Message
                    : BackupFolderException.IsDiskFull(ex) ? "A disk is full. A backup needs space in the backup folder and, while it is made, on the disk with the AKML server's own data."
                    : team.BackupKey.HasPassphrase ? "The backup could not be completed. Check the backup folder and available space." : MissingPassphrase;
                Update("last_failure_utc=$at,last_error=$error", ("$at", TeamStore.Iso(team.Store.Now())), ("$error", message));
                Audit(AuditEvents.BackupFailed, AuditOutcomes.Failed, userId, name, size, message);
                return new() { Ok = false, Message = message, Status = Status() };
            }
        }
        finally { _work.Release(); }
    }
    public BackupFileDto[] List() => ListArchives(ReadState().Folder);

    private static BackupFileDto[] ListArchives(string folder)
    {
        if (UsableFolder(folder) == null || !Directory.Exists(folder)) return [];
        var files = new List<BackupFileDto>();
        foreach (var path in Directory.EnumerateFiles(folder, "AKML-Team-*.akmlbackup"))
        {
            try
            {
                if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) continue;
                using var stream = File.OpenRead(path); var header = BackupArchive.ReadHeader(stream);
                files.Add(new() { Name = Path.GetFileName(path), CreatedUtc = header.CreatedUtc, SizeBytes = stream.Length, Kind = header.Kind, AkmlVersion = header.AkmlVersion });
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or JsonException or FormatException) { }
        }
        return files.OrderByDescending(f => f.CreatedUtc).ThenByDescending(f => f.Name, StringComparer.Ordinal).ToArray();
    }
    private BackupResponse Download(BackupRequest request, string userId)
    {
        if (string.IsNullOrEmpty(request.BackupName) || Path.GetFileName(request.BackupName) != request.BackupName || request.Offset < 0 || request.Length < 0)
            return new() { Ok = false, Message = "Choose a backup from the list." };
        var folder = ReadState().Folder;
        if (UsableFolder(folder) == null) return new() { Ok = false, Message = "That backup is not available." };
        var listed = ListArchives(folder); var file = listed.FirstOrDefault(f => f.Name == request.BackupName);
        if (file == null || request.Offset > file.SizeBytes) return new() { Ok = false, Message = "That backup is not available." };
        try
        {
            using var input = File.OpenRead(Path.Combine(folder, file.Name));
            if (input.Length != file.SizeBytes || request.Offset > input.Length) return new() { Ok = false, Message = "That backup changed. Refresh the list and try again." };
            input.Position = request.Offset;
            var bytes = new byte[(int)Math.Min(input.Length - request.Offset, request.Length == 0 ? 4 * 1024 * 1024 : Math.Min(request.Length, 4 * 1024 * 1024))];
            input.ReadExactly(bytes);
            if (StartsDownload(userId, listed, file, request.Offset, bytes.Length)) Audit(AuditEvents.BackupDownloaded, AuditOutcomes.Succeeded, userId, file.Name, input.Length);
            return new() { Ok = true, Chunk = bytes, TotalLength = input.Length };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return new() { Ok = false, Message = "That backup could not be read." }; }
    }
    /// <summary>
    /// Ipc-team.md (Backup, review R26): whether this chunk gets the download's one <c>backup.downloaded</c>. The caller chooses the
    /// offset, so the event belongs to the first chunk a user is served from an archive, wherever it starts. A chunk that carries
    /// on where that user's previous chunk of the archive ended is the same download; offset zero is always a new attempt.
    /// </summary>
    private bool StartsDownload(string userId, BackupFileDto[] listed, BackupFileDto file, long offset, int served)
    {
        if (served == 0) return false;
        var key = (userId, file.Name);
        lock (_downloads)
        {
            foreach (var gone in _downloads.Keys.Where(k => !listed.Any(f => f.Name == k.Name)).ToList()) _downloads.Remove(gone);
            var continues = offset != 0 && _downloads.TryGetValue(key, out var open) && open.Length == file.SizeBytes && open.Next == offset;
            if (offset + served >= file.SizeBytes) _downloads.Remove(key); else _downloads[key] = (file.SizeBytes, offset + served);
            return !continues;
        }
    }
    private void Update(string set, params (string Name, object Value)[] values)
    {
        using var connection = team.Store.Open(); using var cmd = connection.CreateCommand();
        cmd.CommandText = "UPDATE backup_status SET " + set + ",row_version=row_version+1 WHERE id=1";
        foreach (var (name, value) in values) cmd.Parameters.AddWithValue(name, value); cmd.ExecuteNonQuery();
    }
    private void Audit(string name, string outcome, string? userId, string? file, long? size, string? error = null) => team.Audit.Write(new()
    { Event = name, Outcome = outcome, UserId = userId, Target = file, Details = JsonSerializer.Serialize(new { name = file, sizeBytes = size, error }) });
    private void AuditSetting(string name, string userId, object details) => team.Audit.Write(new()
    { Event = name, Outcome = AuditOutcomes.Succeeded, UserId = userId, Details = JsonSerializer.Serialize(details) });
    public void Dispose() => _timer?.Dispose();
}
