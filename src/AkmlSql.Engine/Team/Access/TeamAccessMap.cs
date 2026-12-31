using AkmlSql.Core.Ipc;
using AkmlSql.Core.Team;

namespace AkmlSql.Engine.Team.Access;

/// <summary>Spec 048 (contracts/authorization.md §3): how a message type is guarded with Team mode on.</summary>
public enum TeamAccessKind
{
    /// <summary>P: allowed before sign-in (the handshake and sign-in).</summary>
    Public,

    /// <summary>S: any signed-in user.</summary>
    SignedIn,

    /// <summary>S+: any signed-in user; the handler applies data rules (own session, grants, library access, history).</summary>
    SignedInScoped,

    /// <summary>A permission: the user must hold at least one of <see cref="TeamAccessRule.Permissions"/>.</summary>
    Permission,

    /// <summary>✗: refused over the bridge in Team mode (the server's files, process or AI, or no meaning in Team mode).</summary>
    NotOverBridge,

    /// <summary>—: cannot be reached while Team mode is on (TeamEnable).</summary>
    NotWhileOn,
}

/// <summary>
/// One row of the access map. <see cref="Permissions"/> are alternatives (any one is enough); a handler may narrow further by
/// the request's action. <see cref="Action"/> completes "You don't have permission to {action}."
/// <see cref="TeamOnly"/> says what the type answers while Team mode is <b>not</b> on (authorization.md, introduction): a
/// Team-only type — an account, session or administration request, or anything else that exists only for Team mode — is
/// refused with "Team mode is off."; every other type is served as it was before Team mode existed.
/// </summary>
public sealed record TeamAccessRule(
    TeamAccessKind Kind,
    IReadOnlyList<string> Permissions,
    string? Action = null,
    bool Scoped = false,
    bool AllowedWhilePasswordChangeDue = false,
    bool TeamOnly = false)
{
    /// <summary>This rule for a request that exists only for Team mode: refused while Team mode is never activated or off.</summary>
    public TeamAccessRule OnlyInTeamMode() => this with { TeamOnly = true };

    public static TeamAccessRule Public { get; } = new(TeamAccessKind.Public, Array.Empty<string>());

    public static TeamAccessRule SignedIn { get; } = new(TeamAccessKind.SignedIn, Array.Empty<string>());

    public static TeamAccessRule SignedInScoped { get; } = new(TeamAccessKind.SignedInScoped, Array.Empty<string>(), Scoped: true);

    public static TeamAccessRule NotOverBridge { get; } = new(TeamAccessKind.NotOverBridge, Array.Empty<string>());

    public static TeamAccessRule NotWhileOn { get; } = new(TeamAccessKind.NotWhileOn, Array.Empty<string>());

    /// <summary>The account requests a user may send while a password change is due (authorization.md §1, step 2.2).</summary>
    public static TeamAccessRule Account { get; } = new(TeamAccessKind.SignedIn, Array.Empty<string>(), AllowedWhilePasswordChangeDue: true);

    public static TeamAccessRule Needs(string action, params string[] anyOf) => new(TeamAccessKind.Permission, anyOf, action);

    /// <summary>A permission and the S+ handler rules (ApplyChanges: <c>grid.edit</c> on the caller's own session).</summary>
    public static TeamAccessRule NeedsScoped(string action, params string[] anyOf) => new(TeamAccessKind.Permission, anyOf, action, Scoped: true);
}

/// <summary>
/// Spec 048 (T030, contracts/authorization.md §3): the rule for every message type the engine routes. The ratchet
/// (<c>TeamAccessMapRatchetTests</c>) fails when a registered type has no row, so a new handler cannot reach a Team-mode
/// bridge before someone decides who may call it. A type with no row is refused.
/// </summary>
public static class TeamAccessMap
{
    private static readonly string[] AnyAdministration = TeamPermissions.Administration.ToArray();

    public static IReadOnlyDictionary<int, TeamAccessRule> Rules { get; } = Build();

    /// <summary>The rule for <paramref name="messageType"/>, or null when it has none (and is therefore refused).</summary>
    public static TeamAccessRule? For(int messageType) => Rules.TryGetValue(messageType, out var rule) ? rule : null;

    /// <summary>
    /// UI test 2026-12-29, SI-21: what a page nobody touches sends on its own — the schema check every 30 seconds with the reads
    /// that follow it, and settings, account and connection reads after a notice or a retry. It does not count as activity; a
    /// person at the page is told by the requests they make and by <c>Ping</c>, which the page sends for keys and clicks. What a page
    /// reads anew after a notice needs no entry here (CD-4: <c>BridgeConnection.IsReadingAfterNotice</c>).
    /// </summary>
    public static bool IsSentByThePageItself(int messageType) => messageType is MessageTypes.SchemaChecksumRequest
        or MessageTypes.SchemaPhaseARequest or MessageTypes.SchemaPhaseBRequest or MessageTypes.PreferencesRequest or MessageTypes.AccountGetRequest
        or MessageTypes.ConnectionsListRequest;

    private static Dictionary<int, TeamAccessRule> Build()
    {
        var s = TeamAccessRule.SignedIn;
        var scoped = TeamAccessRule.SignedInScoped;
        var refused = TeamAccessRule.NotOverBridge;

        var map = new Dictionary<int, TeamAccessRule>
        {
            // Editor and session (own session: §5)
            [MessageTypes.ConnectionChanged] = scoped,
            [MessageTypes.DocumentChanged] = scoped,
            [MessageTypes.RequestCompletion] = scoped,
            [MessageTypes.RequestSignatureHelp] = scoped,
            [MessageTypes.RequestQuickInfo] = scoped,
            [MessageTypes.SchemaRefreshRequest] = scoped,
            [MessageTypes.Ping] = s,
            [MessageTypes.Shutdown] = refused,

            // Formatting and styles (per-user + team + built-in styles; own styles only for changes: R18)
            [MessageTypes.FormatDocument] = s,
            [MessageTypes.FormatSelection] = s,
            [MessageTypes.FormatPreview] = s,
            [MessageTypes.FormatAction] = s,
            [MessageTypes.ProfileList] = s,
            [MessageTypes.RequestStyleEditorSchema] = s,
            [MessageTypes.ProfileGet] = s,
            [MessageTypes.ProfileSave] = s,
            [MessageTypes.ProfileDelete] = s,
            [MessageTypes.ProfileImport] = s,
            [MessageTypes.DuplicateProfile] = s,
            [MessageTypes.ProfileRename] = s,
            [MessageTypes.ProfileReset] = s,
            [MessageTypes.BulkFormat] = refused,
            [MessageTypes.BulkFormatCancel] = refused,
            [MessageTypes.ProfileExportSqlPrompt] = refused,

            // Snippets (own + team + built-in)
            [MessageTypes.SnippetExpand] = s,
            [MessageTypes.SnippetList] = s,
            [MessageTypes.SnippetSave] = s,
            [MessageTypes.SnippetDelete] = s,
            [MessageTypes.SnippetImport] = s,

            // Analysis and refactoring
            [MessageTypes.RequestAnalyze] = s,
            [MessageTypes.ListAnalysisRules] = s,
            [MessageTypes.AnalysisSettingsChanged] = refused,
            [MessageTypes.WildcardExpansion] = scoped,
            [MessageTypes.RequestRefactorPreview] = scoped,
            [MessageTypes.RequestRefactorApply] = scoped,
            [MessageTypes.SessionSuppression] = refused,

            // History (§6)
            [MessageTypes.HistoryRecord] = scoped,
            [MessageTypes.HistorySearch] = scoped,
            [MessageTypes.HistoryAction] = scoped,

            [MessageTypes.SafetyCheck] = s,
            [MessageTypes.GetObjectDefinition] = scoped,
            [MessageTypes.FindReferences] = scoped,
            [MessageTypes.ObjectSearch] = scoped,
            [MessageTypes.DocumentOutline] = s,
            [MessageTypes.StatementBoundary] = s,
            [MessageTypes.CrudGeneration] = scoped,
            [MessageTypes.ScriptAs] = scoped,
            [MessageTypes.GridExport] = refused,

            // Engine-side AI: the web calls providers from the browser (amendment A1)
            [MessageTypes.AiTextToSql] = refused,
            [MessageTypes.AiExplain] = refused,
            [MessageTypes.AiFix] = refused,
            [MessageTypes.AiOptimize] = refused,
            [MessageTypes.AiIndexAnalysis] = refused,
            [MessageTypes.AiChat] = refused,
            [MessageTypes.AiGhostText] = refused,
            [MessageTypes.AiProviderTest] = refused,
            [MessageTypes.AiStreamCancel] = refused,

            [MessageTypes.SchemaStatusRequest] = scoped,
            [MessageTypes.FindInvalidObjects] = scoped,
            [MessageTypes.FindUnusedVariables] = refused,
            [MessageTypes.EncryptedObjectDecryption] = refused,
            [MessageTypes.TestSqlConnection] = scoped,
            [MessageTypes.ListDatabases] = scoped,

            // Web bridge
            [MessageTypes.HandshakeRequest] = TeamAccessRule.Public,
            [MessageTypes.SchemaIdentifyRequest] = scoped,
            [MessageTypes.SchemaChecksumRequest] = scoped,
            [MessageTypes.SchemaPhaseARequest] = scoped,
            [MessageTypes.SchemaPhaseBRequest] = scoped,
            [MessageTypes.EngineLogTailRequest] = TeamAccessRule.Needs("read the engine log", TeamPermissions.TeamManage),
            [MessageTypes.ExecuteQuery] = scoped,
            [MessageTypes.ExecuteCancel] = scoped,
            [MessageTypes.ApplyChanges] = TeamAccessRule.NeedsScoped("edit data in the results grid", TeamPermissions.GridEdit),
            [MessageTypes.ChangeDatabase] = scoped,
            [MessageTypes.ExecuteParse] = scoped,
            [MessageTypes.CredentialRequest] = scoped,
            [MessageTypes.RedactRequest] = TeamAccessRule.Needs("use AI", TeamPermissions.AiUse),
            [MessageTypes.SessionDisconnect] = scoped,
            [MessageTypes.PairingListRequest] = refused,
            [MessageTypes.PairingRevokeRequest] = refused,

            // Accounts and sessions. From here on, every row but the five that are not marked exists only for Team mode
            // and is refused while it is not on (authorization.md, introduction; TeamOffStateAccessTests pins the five).
            [MessageTypes.SignInRequest] = TeamAccessRule.Public,   // not on: the handler's own "Team mode is not on."
            [MessageTypes.SignOutRequest] = TeamAccessRule.Account.OnlyInTeamMode(),
            [MessageTypes.AccountGetRequest] = TeamAccessRule.Account.OnlyInTeamMode(),
            [MessageTypes.PasswordChangeRequest] = TeamAccessRule.Account.OnlyInTeamMode(),
            [MessageTypes.SessionListRequest] = s.OnlyInTeamMode(),     // another user's: users.manage, in the handler
            [MessageTypes.SessionEndRequest] = s.OnlyInTeamMode(),      // another user's: users.manage, in the handler

            // Team mode
            [MessageTypes.TeamStatusRequest] = s,                   // not on: feeds Settings › Team mode
            [MessageTypes.TeamEnableRequest] = TeamAccessRule.NotWhileOn,   // not on: from a browser on the server (TeamModeService)
            [MessageTypes.TeamDisableRequest] = TeamAccessRule.Needs("turn off Team mode", TeamPermissions.TeamManage).OnlyInTeamMode(),

            // Administration (the handler narrows by action where the contract says so)
            [MessageTypes.UserAdminRequest] = TeamAccessRule.Needs("manage users", TeamPermissions.UsersManage).OnlyInTeamMode(),
            [MessageTypes.RoleAdminRequest] = TeamAccessRule.Needs("manage roles",
                TeamPermissions.RolesManage, TeamPermissions.UsersManage, TeamPermissions.ConnectionsManage, TeamPermissions.FoldersShare).OnlyInTeamMode(),
            [MessageTypes.SharedConnectionAdminRequest] =
                TeamAccessRule.Needs("manage shared connections", TeamPermissions.ConnectionsManage).OnlyInTeamMode(),
            [MessageTypes.TeamPolicyRequest] = TeamAccessRule.Needs("change Team settings", AnyAdministration).OnlyInTeamMode(),
            [MessageTypes.BackupRequest] = TeamAccessRule.Needs("manage backups", TeamPermissions.TeamManage).OnlyInTeamMode(),
            [MessageTypes.AuditSearchRequest] = TeamAccessRule.Needs("review activity", TeamPermissions.ActivityReview).OnlyInTeamMode(),

            // Library, connections, preferences
            [MessageTypes.LibraryRequest] = scoped,                 // not on: the owner's library (FR-033)
            [MessageTypes.LibraryActionRequest] = scoped,           // not on: the owner's library (FR-033)
            [MessageTypes.FolderGrantsRequest] = scoped.OnlyInTeamMode(),
            [MessageTypes.ConnectionsListRequest] = s.OnlyInTeamMode(),
            [MessageTypes.PersonalConnectionRequest] = s.OnlyInTeamMode(),   // add/update: connections.personal; remove/forgetPassword own rows always (handler)
            [MessageTypes.PreferencesRequest] = s.OnlyInTeamMode(),
            [MessageTypes.TeamContentRequest] = s.OnlyInTeamMode(),     // publish: team.publish, in the handler
            [MessageTypes.DirectoryRequest] = TeamAccessRule.Needs("see the list of users",
                new[] { TeamPermissions.FoldersShare }.Concat(AnyAdministration).ToArray()).OnlyInTeamMode(),
        };
        return map;
    }
}
