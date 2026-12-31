using AkmlSql.Core.Ipc.Messages;
using AkmlSql.Web.Services;
using AkmlSql.Web.Tests.Library;

namespace AkmlSql.Web.Tests.Team;

/// <summary>
/// The page fake as the Team dialog tests need it: the calls a dialog saves through can be held back while
/// <see cref="Gate"/> is set (to see the dialog while a save runs), and a shared-connection call can be refused.
/// </summary>
internal sealed class DialogAdminClient(FakeTeamAdminClient inner) : ITeamAdminClient
{
    public TaskCompletionSource? Gate { get; set; }

    /// <summary>While set, only the list of shared connections waits for it.</summary>
    public TaskCompletionSource? HoldList { get; set; }

    /// <summary>A reply to give instead of the fake's own; null lets the fake answer.</summary>
    public Func<SharedConnectionAdminRequest, SharedConnectionAdminResponse?>? ConnectionAnswer { get; set; }

    private async Task<T> HeldAsync<T>(Task<T> answer)
    {
        if (Gate is { } gate) await gate.Task;
        return await answer;
    }

    public Task<UserAdminResponse> UsersAsync(UserAdminRequest request) => HeldAsync(inner.UsersAsync(request));
    public Task<RoleAdminResponse> RoleActionAsync(RoleAdminRequest request) => HeldAsync(inner.RoleActionAsync(request));

    public async Task<SharedConnectionAdminResponse> ConnectionsAsync(SharedConnectionAdminRequest request)
    {
        if (HoldList is { } list && request.Action == SharedConnectionAdminActions.List) await list.Task;
        return ConnectionAnswer?.Invoke(request) ?? await HeldAsync(inner.ConnectionsAsync(request));
    }

    public Task<SessionListResponse> ListSessionsAsync(string? userId = null) => inner.ListSessionsAsync(userId);
    public Task<SessionEndResponse> EndSessionsAsync(string[] sessionIds, string? userId = null) => inner.EndSessionsAsync(sessionIds, userId);
    public Task<TeamStatusResponse> TeamStatusAsync() => inner.TeamStatusAsync();
    public Task<TeamEnableResponse> EnableTeamAsync(TeamEnableRequest request) => inner.EnableTeamAsync(request);
    public Task<TeamDisableResponse> DisableTeamAsync(string confirm) => inner.DisableTeamAsync(confirm);
    public Task<RoleAdminResponse> RolesAsync() => inner.RolesAsync();
    public Task<TeamPolicyResponse> GetPolicyAsync() => inner.GetPolicyAsync();
    public Task<TeamPolicyResponse> SetPolicyAsync(TeamPolicyDto policy) => inner.SetPolicyAsync(policy);
    public Task<DirectoryResponse> DirectoryAsync(bool includeDeleted = false) => inner.DirectoryAsync(includeDeleted);
    public Task<AuditSearchResponse> AuditAsync(AuditSearchRequest request) => inner.AuditAsync(request);
    public Task<PreferencesResponse> PreferencesAsync(PreferencesRequest request) => inner.PreferencesAsync(request);
    public Task<TeamContentResponse> ContentAsync(TeamContentRequest request) => inner.ContentAsync(request);
    public Task<BackupResponse> BackupsAsync(BackupRequest request) => inner.BackupsAsync(request);
}

/// <summary>The library fake, with a grants save held back while <see cref="Gate"/> is set.</summary>
internal sealed class DialogLibrary : ILibraryService
{
    public FakeLibrary Inner { get; } = new();
    public TaskCompletionSource? Gate { get; set; }

    public bool IsAvailable => Inner.IsAvailable;
    public Task<LibraryResponse> ReadAsync(LibraryRequest request) => Inner.ReadAsync(request);
    public Task<LibraryActionResponse> ActAsync(LibraryActionRequest request) => Inner.ActAsync(request);
    public Task<LibraryActionResponse> ImportAsync(string? folderId, IReadOnlyList<ImportFileDto> files) => Inner.ImportAsync(folderId, files);

    public async Task<FolderGrantsResponse> GrantsAsync(FolderGrantsRequest request)
    {
        if (Gate is { } gate && request.Action == "set") await gate.Task;
        return await Inner.GrantsAsync(request);
    }
}
