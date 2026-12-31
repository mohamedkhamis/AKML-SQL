using System.Diagnostics.CodeAnalysis;

namespace AkmlSql.Formatting.Profiles;

/// <summary>
/// Manages loading, saving, listing, and deleting formatting profiles (.akmlstyle files).
/// Built-in profiles come from an install directory; custom profiles live in %AppData%.
/// </summary>
[SuppressMessage("ReSharper", "GrammarMistakeInComment")]
public partial class ProfileManager
{
    private const string ProfileExtension = ".akmlstyle";

    private readonly string _builtInProfilesPath;
    private readonly string _customProfilesPath;

    /// <summary>
    /// Number of profile files opened while scanning for a <c>metadata.name</c> match.
    /// Diagnostic seam: this scan sits on the format request path (the shipped default style
    /// resolves only through it), so its cost is pinned by tests rather than left to drift.
    /// </summary>
    internal int MetadataScanFileReads => _metadataScanFileReads;
    private int _metadataScanFileReads;

    /// <summary>
    /// Memo of the file each metadata name last resolved to. Concurrent because format requests
    /// share one manager and the engine dispatches several at a time.
    /// </summary>
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, CachedResolution>
        _nameResolutionCache = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Spec 031 FR-006 — directory where custom (non-built-in) profile files are written.
    /// Exposed so callers can place sibling artifacts next to a saved profile
    /// (e.g. <c>&lt;name&gt;.source.json</c>, the verbatim import source).
    /// </summary>
    public string CustomProfilesPath => _customProfilesPath;

    /// <summary>
    /// Creates a new <see cref="ProfileManager"/>.
    /// </summary>
    /// <param name="builtInProfilesPath">
    /// Directory containing built-in (read-only) profile files shipped with the installer.
    /// </param>
    /// <param name="customProfilesPath">
    /// Directory for user-created/modified profiles (typically %AppData%/AKML SQL/profiles).
    /// </param>
    /// <param name="teamFolderProvider">
    /// Spec 040 (STY-10) — returns the shared team style folder (empty or null = none). Read on
    /// every use, so a changed setting applies without a restart.
    /// </param>
    public ProfileManager(string builtInProfilesPath, string customProfilesPath, Func<string?>? teamFolderProvider = null, bool teamReadOnly = false)
    {
        _builtInProfilesPath = builtInProfilesPath ?? throw new ArgumentNullException(nameof(builtInProfilesPath));
        _customProfilesPath = customProfilesPath ?? throw new ArgumentNullException(nameof(customProfilesPath));
        _teamFolderProvider = teamFolderProvider;
        _teamReadOnly = teamReadOnly;
    }

    private readonly Func<string?>? _teamFolderProvider;
    private readonly bool _teamReadOnly;

    /// <summary>
    /// Creates a <see cref="ProfileManager"/> using the default paths.
    /// </summary>
    /// <param name="teamFolderProvider">Spec 040 — the team style folder setting (see the constructor).</param>
    public static ProfileManager CreateDefault(Func<string?>? teamFolderProvider = null)
    {
        // AKML_APP_DATA_ROOT redirects the styles folder with the rest of AKML's app data
        // (AkmlSql.Core Constants.AppDataPath), so a test engine never writes the user's styles.
        var overrideRoot = Environment.GetEnvironmentVariable("AKML_APP_DATA_ROOT");
        var appData = Path.Combine(
            string.IsNullOrEmpty(overrideRoot)
                ? Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData)
                : overrideRoot,
            "AKML SQL");

        var customPath = Path.Combine(appData, "profiles");

        // Built-in profiles are next to the assembly
        var assemblyDir = Path.GetDirectoryName(typeof(ProfileManager).Assembly.Location) ?? string.Empty;
        var builtInPath = Path.Combine(assemblyDir, "profiles");

        return new ProfileManager(builtInPath, customPath, teamFolderProvider);
    }

    /// <summary>
    /// Loads a profile by name. Searches custom profiles first, then built-in.
    /// </summary>
    /// <param name="name">Profile name (without extension).</param>
    /// <returns>The deserialized profile.</returns>
    /// <exception cref="FileNotFoundException">Thrown when no profile with the given name exists.</exception>
    public FormattingProfile Load(string name)
    {
        ArgumentNullException.ThrowIfNull(name);

        // Re-expressed over TryReadRaw (spec 033 simplify pass) so the custom-first resolution
        // lives in exactly one place — the doc-comment promise of identical semantics is now
        // structural rather than parallel-copy.
        if (!TryReadRaw(name, out var json, out var isBuiltIn))
            throw new FileNotFoundException($"Profile '{name}' not found.", name);

        var profile = ProfileSerializer.Deserialize(json);
        if (isBuiltIn) profile.Metadata.IsBuiltIn = true;
        return profile;
    }

    /// <summary>
    /// Spec 033 (ProfileGet) — reads the stored profile file text VERBATIM, custom-first then
    /// built-in, without deserializing. Serializing a loaded profile bumps
    /// <c>Metadata.Modified</c> and drops unknown fields nested inside option groups, so the
    /// raw text is the only faithful merge base for edit-save flows.
    /// </summary>
    /// <param name="name">Profile display name (same resolution semantics as <see cref="Load"/>).</param>
    /// <param name="json">The exact file text, or empty when not found.</param>
    /// <param name="isBuiltIn">
    /// True only when the name resolved from the built-in directory with no custom shadow —
    /// derived from the resolving directory, never from the JSON's own <c>isBuiltIn</c> field
    /// (a custom file claiming built-in status must stay editable).
    /// </param>
    /// <returns>True when a stored profile with the given name exists.</returns>
    public bool TryReadRaw(string name, out string json, out bool isBuiltIn) =>
        TryReadRaw(name, out json, out isBuiltIn, out _);

    /// <summary>
    /// <see cref="TryReadRaw(string, out string, out bool)"/>, also saying which folder the style
    /// resolved from: <see cref="SourceUser"/>, <see cref="SourceTeam"/> or <see cref="SourceBuiltIn"/>
    /// (spec 040: names resolve user &gt; team &gt; built-in).
    /// </summary>
    public bool TryReadRaw(string name, out string json, out bool isBuiltIn, out string? source)
    {
        ArgumentNullException.ThrowIfNull(name);
        json = string.Empty;
        isBuiltIn = false;
        source = null;

        // Tier 1 — exact filename match, custom first (the shadowing precedence both this
        // method and Load() promise). Fast path: one File.Exists per directory.
        var customFile = GetCustomFilePath(name);
        if (File.Exists(customFile))
        {
            json = File.ReadAllText(customFile);
            source = SourceUser;
            return true;
        }

        // Spec 040 — the team folder sits between the user's styles and the built-ins, by file
        // name or stored name. Off (no cost) unless a team folder is set; bounded when it is.
        if (_teamFolderProvider != null && TryResolveTeamOwner(name, probeWrite: false, out var team, out _))
        {
            json = team.Json;
            source = SourceTeam;
            return true;
        }

        var builtInFile = GetBuiltInFilePath(name);
        if (File.Exists(builtInFile))
        {
            json = File.ReadAllText(builtInFile);
            isBuiltIn = true;
            source = SourceBuiltIn;
            return true;
        }

        // Tier 2 — resolve by the profile's OWN metadata.name. List() reports metadata names,
        // so a name that came from List() (or from Formatter.ActiveProfile, which the styles
        // editor writes from that list) is the only key callers ever have — but the shipped
        // built-ins use kebab-case FILENAMES with Title-Case metadata names
        // ("khamis-style.akmlstyle" → "Khamis Style"). Tier 1 alone therefore missed every
        // multi-word built-in, and FormatRequestHandler.LoadProfile swallowed the resulting
        // FileNotFoundException into POCO defaults — so "Khamis Style" (the shipped default
        // ActiveProfile) silently never applied. Single-word styles only worked by accident of
        // case-insensitive filesystems. Same custom-first precedence as tier 1.
        if (TryResolveByMetadataName(name, out json, out isBuiltIn))
        {
            source = isBuiltIn ? SourceBuiltIn : SourceUser;
            return true;
        }

        json = string.Empty;
        isBuiltIn = false;
        return false;
    }

    /// <summary>
    /// Tier-2 resolution with a memo of the file each name last resolved to.
    ///
    /// <para>The scan is not the rare path it reads like: the shipped default
    /// <c>"Khamis Style"</c> lives in <c>khamis-style.akmlstyle</c>, so the filename probe can
    /// never hit it and every format request paid a full directory scan. The memo is only
    /// honoured while the resolved file AND both directories are byte-for-byte unchanged, so an
    /// edit, a delete, or a newly dropped-in style is picked up without a restart.</para>
    /// </summary>
    private bool TryResolveByMetadataName(string name, out string json, out bool isBuiltIn)
    {
        json = string.Empty;
        isBuiltIn = false;

        var custom = DirectoryStamp(_customProfilesPath);
        var builtIn = DirectoryStamp(_builtInProfilesPath);

        if (_nameResolutionCache.TryGetValue(name, out var cached) &&
            cached.CustomDirStamp == custom && cached.BuiltInDirStamp == builtIn &&
            TryReadUnchanged(cached.Path, cached.FileStamp, out json))
        {
            isBuiltIn = cached.IsBuiltIn;
            return true;
        }

        _nameResolutionCache.TryRemove(name, out _);

        // Negative results are deliberately NOT memoised — a style the user drops into the
        // profiles folder must resolve on the next format, not the next restart.
        if (TryReadByMetadataName(_customProfilesPath, name, out json, out var customPath))
        {
            Memoise(name, customPath, isBuiltIn: false, custom, builtIn);
            return true;
        }

        if (TryReadByMetadataName(_builtInProfilesPath, name, out json, out var builtInPath))
        {
            isBuiltIn = true;
            Memoise(name, builtInPath, isBuiltIn: true, custom, builtIn);
            return true;
        }

        return false;
    }

    private void Memoise(string name, string path, bool isBuiltIn, DateTime customDir, DateTime builtInDir)
    {
        try
        {
            _nameResolutionCache[name] =
                new CachedResolution(path, isBuiltIn, File.GetLastWriteTimeUtc(path), customDir, builtInDir);
        }
        catch (IOException)
        {
            // Losing the memo only costs a rescan.
        }
    }

    private static DateTime DirectoryStamp(string directory)
    {
        try
        {
            return Directory.Exists(directory) ? Directory.GetLastWriteTimeUtc(directory) : DateTime.MinValue;
        }
        catch (IOException)
        {
            return DateTime.MinValue;
        }
    }

    private static bool TryReadUnchanged(string path, DateTime stamp, out string json)
    {
        json = string.Empty;
        try
        {
            if (!File.Exists(path) || File.GetLastWriteTimeUtc(path) != stamp) return false;
            json = File.ReadAllText(path);
            return true;
        }
        catch (IOException)
        {
            return false;
        }
    }

    private readonly record struct CachedResolution(
        string Path, bool IsBuiltIn, DateTime FileStamp, DateTime CustomDirStamp, DateTime BuiltInDirStamp);

    /// <summary>
    /// Scans <paramref name="directory"/> for a profile file whose <c>metadata.name</c> equals
    /// <paramref name="name"/> (case-insensitive), returning its verbatim text. Only reached when
    /// the filename-derived lookup misses, so the per-call cost is bounded by the profile count.
    /// Unreadable/corrupt files are skipped rather than failing the whole resolution.
    /// </summary>
    private bool TryReadByMetadataName(string directory, string name, out string json, out string path)
    {
        json = string.Empty;
        path = string.Empty;
        if (!Directory.Exists(directory)) return false;

        foreach (var file in Directory.GetFiles(directory, "*" + ProfileExtension))
        {
            System.Threading.Interlocked.Increment(ref _metadataScanFileReads);
            if (!TryPeekMetadataName(file, out var candidate)) continue;
            if (!string.Equals(candidate?.Trim(), name.Trim(), StringComparison.OrdinalIgnoreCase)) continue;

            try
            {
                json = File.ReadAllText(file);
                path = file;
                return true;
            }
            catch (IOException)
            {
                return false;
            }
        }

        return false;
    }

    /// <summary>
    /// Reads just <c>metadata.name</c> out of a profile file. The scan only needs that one
    /// string to decide whether a file is the one being asked for, so it must not pay for
    /// materialising the whole <see cref="FormattingProfile"/> graph per candidate.
    /// Unreadable/corrupt files are skipped rather than failing the whole resolution.
    /// </summary>
    private static bool TryPeekMetadataName(string filePath, out string? name)
    {
        name = null;
        try
        {
            using var stream = File.OpenRead(filePath);
            using var document = System.Text.Json.JsonDocument.Parse(stream);
            if (!document.RootElement.TryGetProperty("metadata", out var metadata)) return false;
            if (!metadata.TryGetProperty("name", out var nameElement)) return false;
            name = nameElement.GetString();
            return name != null;
        }
        catch (Exception e) when (e is IOException or System.Text.Json.JsonException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>
    /// Saves a profile to the custom profiles directory. Uses atomic write (temp file + rename)
    /// to prevent corruption.
    /// <para>
    /// Saving under a BUILT-IN's name is allowed and writes a custom override that shadows it —
    /// see <see cref="TryReadRaw"/>, where the custom directory is probed first. The shipped file
    /// is never written to, which is what makes <see cref="ResetToBuiltIn"/> able to restore it
    /// exactly and what keeps a bad edit from being unrecoverable.
    /// </para>
    /// <para>
    /// This used to throw for built-ins, and the only way to change one was to duplicate it under
    /// a new name. That left people with "Khamis Style copy" as their real style while the style
    /// they actually wanted to adjust sat untouched beside it.
    /// </para>
    /// </summary>
    public void Save(FormattingProfile profile)
    {
        ArgumentNullException.ThrowIfNull(profile);

        var name = profile.Metadata.Name;
        if (string.IsNullOrWhiteSpace(name))
            throw new ArgumentException("Profile metadata must have a non-empty Name.", nameof(profile));
        // The file name is trimmed (SanitizeFileName); keep the stored name the same, or
        // "Khamis Style " would be a second name for the file "Khamis Style.akmlstyle".
        profile.Metadata.Name = name = name.Trim();

        // Spec 040 — a team style is edited where it lives (that is what sharing it means), and a
        // read-only one is refused rather than quietly turned into a personal copy.
        if (_teamFolderProvider != null && !File.Exists(GetCustomFilePath(name)) && TeamWriteTarget(name) is { } team)
        {
            WriteTeamStyle(team, profile);
            return;
        }

        Directory.CreateDirectory(_customProfilesPath);

        var filePath = GetCustomFilePath(name);
        ValidatePathWithinBase(filePath, _customProfilesPath);

        // The file about to be written lives in the CUSTOM directory, so it is by definition not
        // a built-in. The incoming JSON is usually derived from a built-in's text and carries
        // `"isBuiltIn": true` with it; persisting that would put a false statement in the file.
        // Readers derive the flag from the directory anyway, so this is about the file not lying.
        profile.Metadata.IsBuiltIn = false;

        var json = ProfileSerializer.Serialize(profile);

        WriteAtomic(filePath, json);
    }

    /// <summary>
    /// Saves a NEW style. Unlike <see cref="Save"/>, which overwrites (that is how a style — or a
    /// built-in — is edited), it refuses a built-in's name and a name already taken, whether the
    /// taken name is a file name or only a style's stored name. Every create path (Duplicate, the
    /// editors' New / Save as through ProfileSave's CreateOnly) goes through here, so none has to
    /// remember its own check.
    /// </summary>
    public void SaveNew(FormattingProfile profile)
    {
        ArgumentNullException.ThrowIfNull(profile);
        var name = profile.Metadata.Name?.Trim();
        if (string.IsNullOrWhiteSpace(name))
            throw new ArgumentException("Profile metadata must have a non-empty Name.", nameof(profile));
        if (HasBuiltIn(name))
            throw new InvalidOperationException($"'{name}' is a built-in style name. Choose a different name.");
        if (File.Exists(GetCustomFilePath(name)) || TryReadByMetadataName(_customProfilesPath, name, out _, out _)
            || (_teamFolderProvider != null && TeamHasName(name)))
            throw new InvalidOperationException($"A style named '{name}' already exists.");
        profile.Metadata.Name = name;
        Save(profile);
    }

    /// <summary>
    /// True when a shipped built-in style with this name exists, whether or not the user has
    /// overridden it. Surrounding spaces do not count: "Khamis Style " saves to the file
    /// "Khamis Style.akmlstyle", which shadows the built-in exactly as "Khamis Style" does.
    /// </summary>
    /// <remarks>
    /// Checks the filename AND the metadata name, because the shipped built-ins use kebab-case
    /// filenames with Title-Case metadata names ("khamis-style.akmlstyle" → "Khamis Style"). A
    /// filename-only check answers "no" for every multi-word built-in.
    /// </remarks>
    public bool HasBuiltIn(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        name = name.Trim();
        if (name.Length == 0) return false;
        return File.Exists(GetBuiltInFilePath(name))
            || TryReadByMetadataName(_builtInProfilesPath, name, out _, out _);
    }

    /// <summary>
    /// True when this name is a built-in that the user has edited — a custom file shadows a
    /// shipped one. This is the only state in which <see cref="ResetToBuiltIn"/> does anything.
    /// </summary>
    public bool IsCustomizedBuiltIn(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        if (!HasBuiltIn(name)) return false;
        return File.Exists(GetCustomFilePath(name))
            || TryReadByMetadataName(_customProfilesPath, name, out _, out _);
    }

    /// <summary>
    /// Discards the user's edits to a built-in style by deleting the custom file that shadows it,
    /// so the shipped style resolves again. The built-in file itself is never touched by anything
    /// in this class, so what comes back is exactly what shipped.
    /// </summary>
    /// <returns>
    /// True when an override was removed; false when the style was already the shipped one — that
    /// is a no-op worth reporting rather than an error, because the end state is what was asked
    /// for either way.
    /// </returns>
    /// <exception cref="InvalidOperationException">
    /// There is no built-in of this name, so there is nothing to reset TO. A purely custom style
    /// has no shipped state to return to; deleting it is a different action with a different
    /// consequence, and silently doing that here would destroy work.
    /// </exception>
    public bool ResetToBuiltIn(string name)
    {
        ArgumentNullException.ThrowIfNull(name);

        // Spec 040 — a read-only team style is refused like every other write to it.
        if (_teamFolderProvider != null && !File.Exists(GetCustomFilePath(name))) _ = TeamWriteTarget(name);

        if (!HasBuiltIn(name))
            throw new InvalidOperationException(
                $"'{name}' is not a built-in style, so there is no original to reset to. Delete it instead.");

        var removed = false;

        // Both resolution tiers, because either can be the file that shadows the built-in: an
        // override saved through Save() takes the sanitized filename, but a style the user
        // dropped into the folder themselves may carry the name only in its metadata.
        var exact = GetCustomFilePath(name);
        ValidatePathWithinBase(exact, _customProfilesPath);
        if (File.Exists(exact))
        {
            File.Delete(exact);
            removed = true;
        }

        if (TryReadByMetadataName(_customProfilesPath, name, out _, out var byMetadataName))
        {
            ValidatePathWithinBase(byMetadataName, _customProfilesPath);
            if (File.Exists(byMetadataName))
            {
                File.Delete(byMetadataName);
                removed = true;
            }
        }

        if (removed)
            _nameResolutionCache.Clear();   // same reason as WriteAtomic — do not trust the clock alone

        return removed;
    }

    /// <summary>
    /// Lists all available profiles (custom + built-in), returning metadata only.
    /// Custom profiles with the same name shadow built-in ones.
    /// </summary>
    public IReadOnlyList<ProfileMetadata> List() => List(out _);

    /// <summary>
    /// <see cref="List()"/>, also saying whether a team folder is set but can't be reached
    /// (spec 040: the other styles are still listed, within the 2 s budget). Each entry's
    /// <see cref="ProfileMetadata.Source"/> says where it came from; team styles in a folder that
    /// can't be written to are <see cref="ProfileMetadata.IsReadOnly"/>. Names resolve
    /// user &gt; team &gt; built-in.
    /// </summary>
    public IReadOnlyList<ProfileMetadata> List(out bool teamFolderUnavailable)
    {
        var profiles = new Dictionary<string, ProfileMetadata>(StringComparer.OrdinalIgnoreCase);

        // Which names shipped with the product. Needed to tell an overridden built-in apart from
        // a style the user created outright: both are custom files, and only the first has an
        // original to reset to.
        var shipped = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // Built-in first (will be overridden by custom if same name)
        if (Directory.Exists(_builtInProfilesPath))
        {
            foreach (var file in Directory.GetFiles(_builtInProfilesPath, "*" + ProfileExtension))
            {
                var profile = TryLoadMetadata(file, isBuiltIn: true);
                if (profile != null)
                {
                    profile.Source = SourceBuiltIn;
                    profiles[profile.Name] = profile;
                    shipped.Add(profile.Name);
                }
            }
        }

        // Spec 040 — team styles override built-in ones of the same name, and are overridden by
        // the user's own. Off unless a team folder is set; an unreachable one lists nothing here.
        teamFolderUnavailable = false;
        if (_teamFolderProvider != null)
        {
            var team = CurrentTeam(probeWrite: true, out teamFolderUnavailable);
            if (team != null)
            {
                foreach (var profile in TeamListEntries(team))
                    profiles[profile.Name] = profile;
            }
        }
        _teamFolderUnavailable = teamFolderUnavailable;

        // Custom profiles override built-in
        if (Directory.Exists(_customProfilesPath))
        {
            foreach (var file in Directory.GetFiles(_customProfilesPath, "*" + ProfileExtension))
            {
                var profile = TryLoadMetadata(file, isBuiltIn: false);
                if (profile != null)
                {
                    profile.IsCustomizedBuiltIn = shipped.Contains(profile.Name);
                    profile.Source = SourceUser;
                    profiles[profile.Name] = profile;
                }
            }
        }

        return profiles.Values.OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>
    /// Deletes a custom profile by name.
    /// Built-in profiles cannot be deleted, overridden or not.
    /// </summary>
    /// <returns>True if the file was deleted; false if it did not exist.</returns>
    /// <exception cref="InvalidOperationException">Thrown when attempting to delete a built-in profile.</exception>
    public bool Delete(string name)
    {
        ArgumentNullException.ThrowIfNull(name);

        // Spec 040 — a writable team style is deleted from the team folder; a read-only one is refused.
        if (_teamFolderProvider != null && !File.Exists(GetCustomFilePath(name)) && TeamWriteTarget(name) is { } team)
        {
            File.Delete(team.Path);
            ForgetTeamSnapshot();
            _nameResolutionCache.Clear();
            return true;
        }

        // Checked BEFORE looking for a custom file, and by name rather than by filename. Once
        // built-ins became editable, an overridden built-in IS a custom file, so the old
        // "no custom file? then check built-in" order would have deleted the override and
        // reported a successful delete -- after which the built-in reappears, looking like the
        // delete silently failed. Removing an override is ResetToBuiltIn, which says so.
        if (HasBuiltIn(name))
            throw new InvalidOperationException(
                IsCustomizedBuiltIn(name)
                    ? $"'{name}' is a built-in style. Reset it to discard your changes; it cannot be deleted."
                    : $"Cannot delete built-in profile '{name}'.");

        var customFile = GetCustomFilePath(name);
        ValidatePathWithinBase(customFile, _customProfilesPath);
        if (!File.Exists(customFile))
        {
            return false;
        }

        File.Delete(customFile);
        _nameResolutionCache.Clear();   // same reason as WriteAtomic — do not trust the clock alone
        return true;
    }

    /// <summary>
    /// Spec 033 (ProfileRename) — renames a CUSTOM profile: rewrites <c>metadata.name</c>
    /// (+<c>modified</c>) via a raw JsonNode edit (no full round-trip, so unknown nested
    /// fields survive), writes the new file atomically, removes the old one, and moves the
    /// <c>&lt;name&gt;.source.json</c> import sidecar. <c>List()</c> keys on the JSON name
    /// while <c>Load()</c> resolves by filename — this keeps them consistent in one operation.
    /// </summary>
    /// <returns>The final display name persisted in the profile metadata.</returns>
    /// <exception cref="InvalidOperationException">Built-in source, or name collision.</exception>
    /// <exception cref="FileNotFoundException">No custom profile with <paramref name="oldName"/>.</exception>
    public string Rename(string oldName, string newName)
    {
        ArgumentNullException.ThrowIfNull(oldName);
        ArgumentNullException.ThrowIfNull(newName);

        var finalName = newName.Trim();
        var sanitizedNew = SanitizeFileName(finalName); // throws on empty/hostile
        var sanitizedOld = SanitizeFileName(oldName);

        var oldFile = GetCustomFilePath(oldName);
        ValidatePathWithinBase(oldFile, _customProfilesPath);

        // Spec 040 — a writable team style is renamed in the team folder; a read-only one is refused.
        if (_teamFolderProvider != null && !File.Exists(oldFile) && TeamWriteTarget(oldName) is { } team)
            return RenameTeamStyle(team, oldName, finalName);

        if (!File.Exists(oldFile))
        {
            if (File.Exists(GetBuiltInFilePath(oldName)))
                throw new InvalidOperationException($"Cannot rename built-in profile '{oldName}'. Duplicate it first.");
            throw new FileNotFoundException($"Profile '{oldName}' not found.", oldName);
        }

        // NTFS File.Exists is case-insensitive: a case-only rename would see its own source as
        // the "existing" target — allow it; everything else collides.
        var caseOnly = string.Equals(sanitizedOld, sanitizedNew, StringComparison.OrdinalIgnoreCase);
        if (!caseOnly)
        {
            if (File.Exists(GetCustomFilePath(finalName)))
                throw new InvalidOperationException($"A profile named '{finalName}' already exists.");
            if (File.Exists(GetBuiltInFilePath(finalName)))
                throw new InvalidOperationException($"'{finalName}' is a built-in style name and cannot be used.");
            if (_teamFolderProvider != null && TeamHasName(finalName))
                throw new InvalidOperationException($"A team style named '{finalName}' already exists.");
        }

        var newFile = GetCustomFilePath(finalName);
        ValidatePathWithinBase(newFile, _customProfilesPath);

        // Rewrite metadata.name/modified on the RAW text (never Deserialize→Serialize: that
        // bumps nothing we want and drops unknown nested fields).
        var root = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(oldFile)) as System.Text.Json.Nodes.JsonObject
                   ?? throw new InvalidOperationException($"Profile '{oldName}' is not a JSON object.");
        if (root["metadata"] is not System.Text.Json.Nodes.JsonObject metadata)
        {
            metadata = new System.Text.Json.Nodes.JsonObject();
            root["metadata"] = metadata;
        }
        metadata["name"] = finalName;
        metadata["modified"] = DateTime.UtcNow;
        var updated = root.ToJsonString(IndentedJson);

        if (caseOnly)
        {
            // Direct move fixes the filename casing; then rewrite content atomically in place.
            if (!string.Equals(oldFile, newFile, StringComparison.Ordinal))
                File.Move(oldFile, newFile);
            WriteAtomic(newFile, updated);
        }
        else
        {
            // New name appears complete before the old disappears — a crash in between leaves
            // both files present (recoverable), never zero.
            WriteAtomic(newFile, updated);
            File.Delete(oldFile);
        }

        // Move the verbatim import sidecar so lossless re-import keeps working (spec 031).
        // GetCustomArtifactPath owns the sanitize + ValidatePathWithinBase pairing for both ends.
        var oldSidecar = GetCustomArtifactPath(oldName, ".source.json");
        if (File.Exists(oldSidecar))
        {
            var newSidecar = GetCustomArtifactPath(finalName, ".source.json");
            if (!string.Equals(oldSidecar, newSidecar, StringComparison.Ordinal))
                File.Move(oldSidecar, newSidecar);
        }

        return finalName;
    }

    private static readonly System.Text.Json.JsonSerializerOptions IndentedJson =
        new() { WriteIndented = true };

    private const int MaxFileNameChars = 255;   // NTFS

    /// <summary>
    /// The corruption-prevention idiom this class advertises as a design decision, in ONE
    /// place: write to a sibling temp file, then atomically move over the destination.
    /// </summary>
    /// <summary>
    /// Every profile write funnels through here (save, rename, import), so it is also where the
    /// name-resolution memo is dropped. The memo's timestamp check would usually catch a write on
    /// its own, but "usually" depends on filesystem clock granularity — profiles can sit on a
    /// redirected AppData share with 2-second resolution, where a save immediately followed by a
    /// format would fall inside a single tick. Clearing at the choke point removes that class of
    /// staleness entirely, and cannot be forgotten by a future write path.
    /// </summary>
    private void WriteAtomic(string path, string text)
    {
        var tempPath = path + ".tmp";
        // UI test 2026-12-29, SI-4: Windows' own words for a file name that is too long name the whole path.
        if (path.EndsWith(ProfileExtension, StringComparison.OrdinalIgnoreCase) && Path.GetFileName(tempPath).Length > MaxFileNameChars)
            throw new ArgumentException($"A style name can have up to {MaxFileNameChars - ProfileExtension.Length - ".tmp".Length} characters.");
        File.WriteAllText(tempPath, text);
        File.Move(tempPath, path, overwrite: true);
        _nameResolutionCache.Clear();
    }

    /// <summary>
    /// Duplicates an existing profile under a new name.
    /// </summary>
    public FormattingProfile Duplicate(string sourceName, string newName)
    {
        ArgumentNullException.ThrowIfNull(sourceName);
        ArgumentNullException.ThrowIfNull(newName);

        var source = Load(sourceName);

        // Create a fresh copy with new identity
        var json = ProfileSerializer.Serialize(source);
        var copy = ProfileSerializer.Deserialize(json);

        copy.Metadata.Id = Guid.NewGuid().ToString();
        copy.Metadata.Name = newName;
        copy.Metadata.IsBuiltIn = false;
        copy.Metadata.BasedOn = sourceName;
        copy.Metadata.Created = DateTime.UtcNow;
        copy.Metadata.Modified = DateTime.UtcNow;

        // A duplicate is a NEW style: never a silent edit of a built-in, never an overwrite.
        SaveNew(copy);
        return copy;
    }

    /// <summary>
    /// Builds a validated path for a sibling artifact of a custom profile (e.g. "&lt;name&gt;.source.json").
    /// Pairs SanitizeFileName with the canonical ValidatePathWithinBase check — the same two-layer
    /// invariant Save/Delete use — so external callers cannot accidentally reintroduce a single-layer write.
    /// </summary>
    public string GetCustomArtifactPath(string profileName, string suffix)
    {
        var path = Path.Combine(_customProfilesPath, SanitizeFileName(profileName) + suffix);
        ValidatePathWithinBase(path, _customProfilesPath);
        return path;
    }

    /// <summary>
    /// Returns all built-in profiles.
    /// </summary>
    public IReadOnlyList<FormattingProfile> GetBuiltIn()
    {
        var results = new List<FormattingProfile>();

        if (!Directory.Exists(_builtInProfilesPath))
            return results;

        foreach (var file in Directory.GetFiles(_builtInProfilesPath, "*" + ProfileExtension))
        {
            try
            {
                var json = File.ReadAllText(file);
                var profile = ProfileSerializer.Deserialize(json);
                profile.Metadata.IsBuiltIn = true;
                results.Add(profile);
            }
            catch
            {
                // Skip malformed built-in profiles
            }
        }

        return results;
    }

    /// <summary>
    /// Exports a profile to the specified destination path as a .akmlstyle file.
    /// </summary>
    /// <param name="profileName">Name of the profile to export.</param>
    /// <param name="destinationPath">Full file path where the .akmlstyle file will be written.</param>
    public void Export(string profileName, string destinationPath)
    {
        ArgumentNullException.ThrowIfNull(profileName);
        ArgumentNullException.ThrowIfNull(destinationPath);

        var profile = Load(profileName);
        var json = ProfileSerializer.Serialize(profile);

        var dir = Path.GetDirectoryName(destinationPath);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        WriteAtomic(destinationPath, json);
    }

    /// <summary>
    /// Imports a profile from an .akmlstyle file.
    /// Assigns a new GUID and saves it under the given name (or the name inside the file).
    /// </summary>
    /// <param name="sourcePath">Full path to the .akmlstyle file to import.</param>
    /// <param name="newName">
    /// Optional new name for the imported profile. If null, the name from the file is used.
    /// </param>
    /// <returns>The imported profile.</returns>
    public FormattingProfile Import(string sourcePath, string? newName = null)
    {
        ArgumentNullException.ThrowIfNull(sourcePath);

        if (!File.Exists(sourcePath))
            throw new FileNotFoundException($"Import source file not found: '{sourcePath}'", sourcePath);

        var json = File.ReadAllText(sourcePath);
        var profile = ProfileSerializer.Deserialize(json);

        // Assign new identity
        profile.Metadata.Id = Guid.NewGuid().ToString();
        profile.Metadata.IsBuiltIn = false;
        profile.Metadata.Created = DateTime.UtcNow;
        profile.Metadata.Modified = DateTime.UtcNow;

        if (!string.IsNullOrWhiteSpace(newName))
        {
            profile.Metadata.BasedOn = profile.Metadata.Name;
            profile.Metadata.Name = newName;
        }

        Save(profile);
        return profile;
    }

    // -----------------------------------------------------------------------
    // Helpers
    // -----------------------------------------------------------------------

    private string GetCustomFilePath(string name)
    {
        return Path.Combine(_customProfilesPath, SanitizeFileName(name) + ProfileExtension);
    }

    private string GetBuiltInFilePath(string name)
    {
        return Path.Combine(_builtInProfilesPath, SanitizeFileName(name) + ProfileExtension);
    }

    private static ProfileMetadata? TryLoadMetadata(string filePath, bool isBuiltIn)
    {
        try
        {
            var json = File.ReadAllText(filePath);
            var profile = ProfileSerializer.Deserialize(json);
            profile.Metadata.IsBuiltIn = isBuiltIn;
            profile.Metadata.IsSqlPromptStyle = profile.SqlPrompt is not null;
            return profile.Metadata;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// Removes invalid filename characters from a profile name and prevents path traversal.
    /// Public so callers can derive sibling artifact filenames (e.g. Spec 031's
    /// <c>&lt;name&gt;.source.json</c>) using the exact same sanitization the profile file itself uses.
    /// </summary>
    public static string SanitizeFileName(string name)
    {
        // Strip directory separators and path traversal sequences first
        var stripped = name.Replace("..", "").Replace("/", "").Replace("\\", "");
        var invalid = Path.GetInvalidFileNameChars();
        var sanitized = string.Concat(stripped.Select(c => Array.IndexOf(invalid, c) >= 0 ? '_' : c));
        var result = sanitized.Trim();
        if (string.IsNullOrWhiteSpace(result))
            throw new ArgumentException("Profile name results in an empty filename after sanitization.", nameof(name));
        return result;
    }

    /// <summary>
    /// Validates that a resolved file path stays within the expected base directory.
    /// Prevents path traversal attacks.
    /// </summary>
    private static void ValidatePathWithinBase(string filePath, string baseDirectory)
    {
        var fullPath = Path.GetFullPath(filePath);
        var fullBase = Path.GetFullPath(baseDirectory);
        if (!fullPath.StartsWith(fullBase, StringComparison.OrdinalIgnoreCase))
            throw new UnauthorizedAccessException(
                $"Path '{fullPath}' is outside the allowed directory '{fullBase}'.");
    }
}
