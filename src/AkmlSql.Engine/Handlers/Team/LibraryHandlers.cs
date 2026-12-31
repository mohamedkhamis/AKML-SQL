using AkmlSql.Core.Ipc;
using AkmlSql.Core.Ipc.Messages;
using AkmlSql.Core.Team;
using AkmlSql.Engine.Team;
using AkmlSql.Engine.Team.Library;
using AkmlSql.Engine.Team.Sessions;
using AkmlSql.Engine.Transports;

namespace AkmlSql.Engine.Handlers.Team;

/// <summary>
/// Spec 048 (T079): who a library request is for. With Team mode on it is the signed-in user (the access guard has already
/// checked the session); otherwise it is the owner — a browser bound to the owner at its handshake, a request with no
/// principal, or SSMS over the named pipe — so the library works without Team mode (FR-033).
/// </summary>
internal static class LibraryCallers
{
    public static LibraryCaller For(TeamServices team)
    {
        if (team.Mode.IsOn && TeamPrincipal.Current is { SessionId: not null } principal)
        {
            var canReview = team.Permissions.Get(principal.UserId)?.Permissions.Contains(TeamPermissions.ActivityReview) == true;
            return new LibraryCaller(principal.UserId, canReview);
        }
        return new LibraryCaller(TeamStore.OwnerUserId, CanReview: false);
    }
}

/// <summary>Spec 048 (T079, ipc-team.md §4.4): <c>Library</c> (261) — tree, search, get, versions, getVersion, deleted, getDeleted.</summary>
public sealed class LibraryHandler(TeamServices team) : TeamHandlerBase(team), IRpcRequestHandler<LibraryRequest, LibraryResponse>
{
    public int RequestMessageType => MessageTypes.LibraryRequest;
    public int ResponseMessageType => MessageTypes.LibraryResponse;
    public bool AllowsEmptyPayload => true;

    public Task<LibraryResponse> HandleAsync(LibraryRequest request, RpcContext ctx, CancellationToken ct)
    {
        request ??= new LibraryRequest();
        var caller = LibraryCallers.For(Team);
        var library = Team.Library;
        return Task.FromResult(request.Action switch
        {
            LibraryReadActions.Tree => library.Tree(caller, request.ForUserId),
            LibraryReadActions.Search => library.Search(caller, request.ForUserId, request.Text, request.Offset, request.Limit),
            LibraryReadActions.Get => library.Get(caller, request.ForUserId, request.QueryId ?? string.Empty),
            LibraryReadActions.Versions => library.Versions(caller, request.ForUserId, request.QueryId ?? string.Empty),
            LibraryReadActions.GetVersion => library.GetVersion(caller, request.ForUserId, request.QueryId ?? string.Empty, request.Version),
            LibraryReadActions.Deleted => library.Deleted(caller, request.ForUserId),
            LibraryReadActions.GetDeleted => library.GetDeleted(caller, request.ForUserId, request.QueryId ?? string.Empty),
            _ => new LibraryResponse { Ok = false, Message = LibraryTexts.UnknownAction },
        });
    }
}

/// <summary>Spec 048 (T079, T138, ipc-team.md §4.4): writes to the caller's private library or a shared folder they may edit.</summary>
public sealed class LibraryActionHandler(TeamServices team) : TeamHandlerBase(team), IRpcRequestHandler<LibraryActionRequest, LibraryActionResponse>
{
    public int RequestMessageType => MessageTypes.LibraryActionRequest;
    public int ResponseMessageType => MessageTypes.LibraryActionResponse;

    public Task<LibraryActionResponse> HandleAsync(LibraryActionRequest request, RpcContext ctx, CancellationToken ct) =>
        Task.FromResult(Team.Library.Act(LibraryCallers.For(Team), request));
}

/// <summary>Spec 048 (T138): shared-root grants, web-mode engines only.</summary>
public sealed class FolderGrantsHandler(TeamServices team) : TeamHandlerBase(team), IRpcRequestHandler<FolderGrantsRequest, FolderGrantsResponse>
{
    public int RequestMessageType => MessageTypes.FolderGrantsRequest;
    public int ResponseMessageType => MessageTypes.FolderGrantsResponse;

    public Task<FolderGrantsResponse> HandleAsync(FolderGrantsRequest request, RpcContext ctx, CancellationToken ct) =>
        Task.FromResult(SignedIn == null ? new FolderGrantsResponse { Message = "Team mode is off." } : Team.Library.Grants(LibraryCallers.For(Team), request));
}
