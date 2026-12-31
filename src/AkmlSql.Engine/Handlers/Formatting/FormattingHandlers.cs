using System;
using System.Threading;
using System.Threading.Tasks;
using AkmlSql.Core.Ipc;
using AkmlSql.Core.Ipc.Messages;
using AkmlSql.Engine.Formatter;
using AkmlSql.Engine.Transports;

namespace AkmlSql.Engine.Handlers.Formatting
{
    // Spec 021 (web edition) -- M0.3 task T013. Nine typed handlers that delegate to the
    // existing FormatRequestHandler. Each replaces a corresponding inline case from
    // NamedPipeTransport's switch and is registered into _pluggableHandlers via TypedHandlerAdapter.
    //
    // BulkFormat / BulkFormatCancel are deliberately NOT migrated here. BulkFormat uses a
    // streaming multi-response dispatch (BulkFormatDispatchAsync) that does not fit the
    // single-request/single-response IRpcRequestHandler<,> shape. Migration of those two
    // requires a streaming-response extension to the transport contract -- tracked as a
    // separate follow-up under spec 021.

    /// <summary>
    /// Spec 042 (FR-090, SC-010, US7). The formatter pipeline behind these handlers is T-SQL's: it parses with ScriptDom and
    /// lays out T-SQL, and a PostgreSQL session's text is never given to it. A request from a PostgreSQL session goes to the
    /// PostgreSQL formatter (<c>FormatRequestHandler.HandleFormat*PostgresAsync</c>) instead; this is the one place that decides.
    /// </summary>
    internal static class PostgresFormatDispatch
    {
        public static bool IsPostgres(RpcContext ctx, string? sessionId) =>
            ctx.Sessions.KindOf(sessionId) == AkmlSql.Core.DatabaseKind.PostgreSql;
    }

    public sealed class FormatDocumentHandler : IRpcRequestHandler<FormatRequest, FormatResponse>
    {
        private readonly Func<FormatRequestHandler> _provider;
        private FormatRequestHandler _inner => _provider();
        public FormatDocumentHandler(FormatRequestHandler inner) : this(inner != null ? () => inner : throw new ArgumentNullException(nameof(inner))) { }
        public FormatDocumentHandler(Func<FormatRequestHandler> provider) => _provider = provider ?? throw new ArgumentNullException(nameof(provider));
        public int RequestMessageType => MessageTypes.FormatDocument;
        public int ResponseMessageType => MessageTypes.FormatDocumentResult;
        public Task<FormatResponse> HandleAsync(FormatRequest request, RpcContext ctx, CancellationToken ct)
            => PostgresFormatDispatch.IsPostgres(ctx, request.SessionId)
                ? _inner.HandleFormatPostgresAsync(request, ctx.SchemaCache, ctx.Sessions)                              // spec 042: the PostgreSQL formatter
                : Task.FromResult(_inner.HandleFormat(request, ctx.SchemaCache, ctx.Sessions));   // spec 040: schema-aware Format SQL actions
    }

    public sealed class FormatSelectionHandler : IRpcRequestHandler<FormatSelectionRequest, FormatSelectionResponse>
    {
        private readonly Func<FormatRequestHandler> _provider;
        private FormatRequestHandler _inner => _provider();
        public FormatSelectionHandler(FormatRequestHandler inner) : this(inner != null ? () => inner : throw new ArgumentNullException(nameof(inner))) { }
        public FormatSelectionHandler(Func<FormatRequestHandler> provider) => _provider = provider ?? throw new ArgumentNullException(nameof(provider));
        public int RequestMessageType => MessageTypes.FormatSelection;
        public int ResponseMessageType => MessageTypes.FormatSelectionResult;
        public Task<FormatSelectionResponse> HandleAsync(FormatSelectionRequest request, RpcContext ctx, CancellationToken ct)
            => PostgresFormatDispatch.IsPostgres(ctx, request.SessionId)
                ? _inner.HandleFormatSelectionPostgresAsync(request, ctx.SchemaCache, ctx.Sessions)
                : Task.FromResult(_inner.HandleFormatSelection(request, ctx.SchemaCache, ctx.Sessions));
    }

    public sealed class FormatPreviewHandler : IRpcRequestHandler<FormatPreviewRequest, FormatPreviewResponse>
    {
        private readonly Func<FormatRequestHandler> _provider;
        private FormatRequestHandler _inner => _provider();
        public FormatPreviewHandler(FormatRequestHandler inner) : this(inner != null ? () => inner : throw new ArgumentNullException(nameof(inner))) { }
        public FormatPreviewHandler(Func<FormatRequestHandler> provider) => _provider = provider ?? throw new ArgumentNullException(nameof(provider));
        public int RequestMessageType => MessageTypes.FormatPreview;
        public int ResponseMessageType => MessageTypes.FormatPreviewResult;
        public Task<FormatPreviewResponse> HandleAsync(FormatPreviewRequest request, RpcContext ctx, CancellationToken ct)
            => request.Dialect == (int)AkmlSql.Core.DatabaseKind.PostgreSql || PostgresFormatDispatch.IsPostgres(ctx, request.SessionId)
                ? _inner.HandleFormatPreviewPostgresAsync(request)
                : Task.FromResult(_inner.HandleFormatPreview(request));
    }

    public sealed class FormatActionHandler : IRpcRequestHandler<FormatActionRequest, FormatActionResponse>
    {
        private readonly Func<FormatRequestHandler> _provider;
        private FormatRequestHandler _inner => _provider();
        public FormatActionHandler(FormatRequestHandler inner) : this(inner != null ? () => inner : throw new ArgumentNullException(nameof(inner))) { }
        public FormatActionHandler(Func<FormatRequestHandler> provider) => _provider = provider ?? throw new ArgumentNullException(nameof(provider));
        public int RequestMessageType => MessageTypes.FormatAction;
        public int ResponseMessageType => MessageTypes.FormatActionResult;
        public Task<FormatActionResponse> HandleAsync(FormatActionRequest request, RpcContext ctx, CancellationToken ct)
            => PostgresFormatDispatch.IsPostgres(ctx, request.SessionId)
                ? _inner.HandleFormatActionPostgresAsync(request, ctx.SchemaCache, ctx.Sessions)
                : Task.FromResult(_inner.HandleFormatAction(request, ctx.SchemaCache, ctx.Sessions));
    }

    /// <summary>
    /// ProfileList is the one format handler whose IPC message carries no payload -- the
    /// shell sends it with a null Payload. <see cref="AllowsEmptyPayload"/> is overridden
    /// to <c>true</c> so <see cref="TypedHandlerAdapter{TReq,TResp}"/> tolerates the null.
    /// </summary>
    public sealed class ProfileListHandler : IRpcRequestHandler<ProfileListRequest, ProfileListResponse>
    {
        private readonly Func<FormatRequestHandler> _provider;
        private FormatRequestHandler _inner => _provider();
        public ProfileListHandler(FormatRequestHandler inner) : this(inner != null ? () => inner : throw new ArgumentNullException(nameof(inner))) { }
        public ProfileListHandler(Func<FormatRequestHandler> provider) => _provider = provider ?? throw new ArgumentNullException(nameof(provider));
        public int RequestMessageType => MessageTypes.ProfileList;
        public int ResponseMessageType => MessageTypes.ProfileListResult;
        public bool AllowsEmptyPayload => true;
        public Task<ProfileListResponse> HandleAsync(ProfileListRequest request, RpcContext ctx, CancellationToken ct)
            => Task.FromResult(_inner.HandleProfileList());
    }

    public sealed class ProfileSaveHandler : IRpcRequestHandler<ProfileSaveRequest, ProfileSaveResponse>
    {
        private readonly Func<FormatRequestHandler> _provider;
        private FormatRequestHandler _inner => _provider();
        public ProfileSaveHandler(FormatRequestHandler inner) : this(inner != null ? () => inner : throw new ArgumentNullException(nameof(inner))) { }
        public ProfileSaveHandler(Func<FormatRequestHandler> provider) => _provider = provider ?? throw new ArgumentNullException(nameof(provider));
        public int RequestMessageType => MessageTypes.ProfileSave;
        public int ResponseMessageType => MessageTypes.ProfileSaveResult;
        public Task<ProfileSaveResponse> HandleAsync(ProfileSaveRequest request, RpcContext ctx, CancellationToken ct)
            => Task.FromResult(_inner.HandleProfileSave(request));
    }

    public sealed class ProfileDeleteHandler : IRpcRequestHandler<ProfileDeleteRequest, ProfileDeleteResponse>
    {
        private readonly Func<FormatRequestHandler> _provider;
        private FormatRequestHandler _inner => _provider();
        public ProfileDeleteHandler(FormatRequestHandler inner) : this(inner != null ? () => inner : throw new ArgumentNullException(nameof(inner))) { }
        public ProfileDeleteHandler(Func<FormatRequestHandler> provider) => _provider = provider ?? throw new ArgumentNullException(nameof(provider));
        public int RequestMessageType => MessageTypes.ProfileDelete;
        public int ResponseMessageType => MessageTypes.ProfileDeleteResult;
        public Task<ProfileDeleteResponse> HandleAsync(ProfileDeleteRequest request, RpcContext ctx, CancellationToken ct)
            => Task.FromResult(_inner.HandleProfileDelete(request));
    }

    public sealed class ProfileImportHandler : IRpcRequestHandler<ProfileImportRequest, ProfileImportResponse>
    {
        private readonly Func<FormatRequestHandler> _provider;
        private FormatRequestHandler _inner => _provider();
        public ProfileImportHandler(FormatRequestHandler inner) : this(inner != null ? () => inner : throw new ArgumentNullException(nameof(inner))) { }
        public ProfileImportHandler(Func<FormatRequestHandler> provider) => _provider = provider ?? throw new ArgumentNullException(nameof(provider));
        public int RequestMessageType => MessageTypes.ProfileImport;
        public int ResponseMessageType => MessageTypes.ProfileImportResult;
        public Task<ProfileImportResponse> HandleAsync(ProfileImportRequest request, RpcContext ctx, CancellationToken ct)
            => Task.FromResult(_inner.HandleProfileImport(request));
    }

    /// <summary>
    /// Spec 020 T031 — Format Styles editor "Export to SQL Prompt" handler. Routes
    /// <see cref="MessageTypes.ProfileExportSqlPrompt"/> (29) to
    /// <see cref="FormatRequestHandler.HandleProfileExportSqlPrompt"/> and responds on
    /// <see cref="MessageTypes.ProfileExportSqlPromptResult"/> (129).
    /// </summary>
    public sealed class ProfileExportSqlPromptHandler : IRpcRequestHandler<ProfileExportSqlPromptRequest, ProfileExportSqlPromptResponse>
    {
        private readonly Func<FormatRequestHandler> _provider;
        private FormatRequestHandler _inner => _provider();
        public ProfileExportSqlPromptHandler(FormatRequestHandler inner) : this(inner != null ? () => inner : throw new ArgumentNullException(nameof(inner))) { }
        public ProfileExportSqlPromptHandler(Func<FormatRequestHandler> provider) => _provider = provider ?? throw new ArgumentNullException(nameof(provider));
        public int RequestMessageType => MessageTypes.ProfileExportSqlPrompt;
        public int ResponseMessageType => MessageTypes.ProfileExportSqlPromptResult;
        public Task<ProfileExportSqlPromptResponse> HandleAsync(ProfileExportSqlPromptRequest request, RpcContext ctx, CancellationToken ct)
            => Task.FromResult(_inner.HandleProfileExportSqlPrompt(request));
    }

    public sealed class StyleEditorSchemaHandler : IRpcRequestHandler<StyleEditorSchemaRequest, StyleEditorSchemaResponse>
    {
        private readonly Func<FormatRequestHandler> _provider;
        private FormatRequestHandler _inner => _provider();
        public StyleEditorSchemaHandler(FormatRequestHandler inner) : this(inner != null ? () => inner : throw new ArgumentNullException(nameof(inner))) { }
        public StyleEditorSchemaHandler(Func<FormatRequestHandler> provider) => _provider = provider ?? throw new ArgumentNullException(nameof(provider));
        public int RequestMessageType => MessageTypes.RequestStyleEditorSchema;
        public int ResponseMessageType => MessageTypes.StyleEditorSchemaResult;
        public Task<StyleEditorSchemaResponse> HandleAsync(StyleEditorSchemaRequest request, RpcContext ctx, CancellationToken ct)
            => Task.FromResult(_inner.HandleStyleEditorSchema(request));
    }

    /// <summary>
    /// Spec 030 T020 — Format Styles editor New/Copy: server-side duplicate of a stored profile.
    /// Routes <see cref="MessageTypes.DuplicateProfile"/> (32) to
    /// <see cref="FormatRequestHandler.HandleDuplicateProfile"/>, responds on 132.
    /// </summary>
    public sealed class DuplicateProfileHandler : IRpcRequestHandler<DuplicateProfileRequest, DuplicateProfileResponse>
    {
        private readonly Func<FormatRequestHandler> _provider;
        private FormatRequestHandler _inner => _provider();
        public DuplicateProfileHandler(FormatRequestHandler inner) : this(inner != null ? () => inner : throw new ArgumentNullException(nameof(inner))) { }
        public DuplicateProfileHandler(Func<FormatRequestHandler> provider) => _provider = provider ?? throw new ArgumentNullException(nameof(provider));
        public int RequestMessageType => MessageTypes.DuplicateProfile;
        public int ResponseMessageType => MessageTypes.DuplicateProfileResult;
        public Task<DuplicateProfileResponse> HandleAsync(DuplicateProfileRequest request, RpcContext ctx, CancellationToken ct)
            => Task.FromResult(_inner.HandleDuplicateProfile(request));
    }

    /// <summary>
    /// Spec 033 — Format Styles editor load-on-select: raw profile read. Routes
    /// <see cref="MessageTypes.ProfileGet"/> (34) to
    /// <see cref="FormatRequestHandler.HandleProfileGet"/>, responds on 134.
    /// </summary>
    public sealed class ProfileGetHandler : IRpcRequestHandler<ProfileGetRequest, ProfileGetResponse>
    {
        private readonly Func<FormatRequestHandler> _provider;
        private FormatRequestHandler _inner => _provider();
        public ProfileGetHandler(FormatRequestHandler inner) : this(inner != null ? () => inner : throw new ArgumentNullException(nameof(inner))) { }
        public ProfileGetHandler(Func<FormatRequestHandler> provider) => _provider = provider ?? throw new ArgumentNullException(nameof(provider));
        public int RequestMessageType => MessageTypes.ProfileGet;
        public int ResponseMessageType => MessageTypes.ProfileGetResult;
        public Task<ProfileGetResponse> HandleAsync(ProfileGetRequest request, RpcContext ctx, CancellationToken ct)
            => Task.FromResult(_inner.HandleProfileGet(request));
    }

    /// <summary>
    /// Spec 033 — Format Styles editor Rename. Routes <see cref="MessageTypes.ProfileRename"/>
    /// (35) to <see cref="FormatRequestHandler.HandleProfileRename"/>, responds on 135.
    /// </summary>
    public sealed class ProfileRenameHandler : IRpcRequestHandler<ProfileRenameRequest, ProfileRenameResponse>
    {
        private readonly Func<FormatRequestHandler> _provider;
        private FormatRequestHandler _inner => _provider();
        public ProfileRenameHandler(FormatRequestHandler inner) : this(inner != null ? () => inner : throw new ArgumentNullException(nameof(inner))) { }
        public ProfileRenameHandler(Func<FormatRequestHandler> provider) => _provider = provider ?? throw new ArgumentNullException(nameof(provider));
        public int RequestMessageType => MessageTypes.ProfileRename;
        public int ResponseMessageType => MessageTypes.ProfileRenameResult;
        public Task<ProfileRenameResponse> HandleAsync(ProfileRenameRequest request, RpcContext ctx, CancellationToken ct)
            => Task.FromResult(_inner.HandleProfileRename(request));
    }

    /// <summary>
    /// Format Styles editor "Reset to built-in". Routes <see cref="MessageTypes.ProfileReset"/>
    /// (37) to <see cref="FormatRequestHandler.HandleProfileReset"/>, responds on 137.
    /// </summary>
    public sealed class ProfileResetHandler : IRpcRequestHandler<ProfileResetRequest, ProfileResetResponse>
    {
        private readonly Func<FormatRequestHandler> _provider;
        private FormatRequestHandler _inner => _provider();
        public ProfileResetHandler(FormatRequestHandler inner) : this(inner != null ? () => inner : throw new ArgumentNullException(nameof(inner))) { }
        public ProfileResetHandler(Func<FormatRequestHandler> provider) => _provider = provider ?? throw new ArgumentNullException(nameof(provider));
        public int RequestMessageType => MessageTypes.ProfileReset;
        public int ResponseMessageType => MessageTypes.ProfileResetResult;
        public Task<ProfileResetResponse> HandleAsync(ProfileResetRequest request, RpcContext ctx, CancellationToken ct)
            => Task.FromResult(_inner.HandleProfileReset(request));
    }
}
