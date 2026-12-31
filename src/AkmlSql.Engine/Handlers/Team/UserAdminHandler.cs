using System.Text.Json;
using AkmlSql.Core.Ipc;
using AkmlSql.Core.Ipc.Messages;
using AkmlSql.Core.Team;
using AkmlSql.Engine.Team;
using AkmlSql.Engine.Team.Accounts;
using AkmlSql.Engine.Team.Audit;
using AkmlSql.Engine.Transports;

namespace AkmlSql.Engine.Handlers.Team;

/// <summary>
/// Spec 048 (T061, ipc-team.md §4.3, FR-006–FR-015): <c>UserAdmin</c> (249), <c>users.manage</c> (checked by the access guard).
/// Disabling, deleting, resetting a password and "sign out everywhere" end the account's sessions — their browsers' connections
/// and their running queries — within the call. A change of roles invalidates the account's permissions and tells its browsers;
/// a new name and a required password change tell them too.
/// </summary>
public sealed class UserAdminHandler(TeamServices team) : TeamHandlerBase(team), IRpcRequestHandler<UserAdminRequest, UserAdminResponse>
{
    public int RequestMessageType => MessageTypes.UserAdminRequest;
    public int ResponseMessageType => MessageTypes.UserAdminResponse;

    public Task<UserAdminResponse> HandleAsync(UserAdminRequest request, RpcContext ctx, CancellationToken ct)
    {
        if (SignedIn is not { } me) return Task.FromResult(new UserAdminResponse { Ok = false, Message = NotSignedInText });
        // The access guard has asked for users.manage already; the handler asks again and does not lean on it (review R01).
        if (!Holds(me.UserId, TeamPermissions.UsersManage))
            return Task.FromResult(new UserAdminResponse { Ok = false, Message = NoPermissionText("manage users") });
        var id = request.UserId ?? string.Empty;
        if (Delegation(request, me.UserId, id) is { } refusal) return Task.FromResult(Refuse(request.Action, me.UserId, id, refusal));
        return Task.FromResult(request.Action switch
        {
            UserAdminActions.List => new UserAdminResponse { Ok = true, Users = Team.Accounts.List().Select(u => TeamDtos.User(Team, u)).ToArray() },
            UserAdminActions.Get => One(Team.Accounts.Get(id)),
            UserAdminActions.Create => Answer(Team.Accounts.Create(Edit(request.User), request.TemporaryPassword ?? string.Empty, me.UserId), id),
            UserAdminActions.Update => Update(id, request.User, me.UserId),
            UserAdminActions.Disable => After(Team.Accounts.Disable(id, me.UserId), id, () => Team.Sessions.EndAllOf(id, "disabled")),
            UserAdminActions.Enable => Answer(Team.Accounts.Enable(id, me.UserId), id),
            UserAdminActions.Unlock => Answer(Team.Accounts.Unlock(id, me.UserId), id),
            UserAdminActions.ResetPassword => After(Team.Accounts.ResetPassword(id, request.TemporaryPassword ?? string.Empty, me.UserId), id,
                () => Team.Sessions.EndAllOf(id, "password_reset")),
            // The guard refuses its requests from now on, so its open pages are told and ask for the new password (UI test 2026-12-29, AD-2).
            UserAdminActions.RequirePasswordChange => After(Team.Accounts.RequirePasswordChange(id, me.UserId), id,
                () => Team.Notifier.PermissionsChanged(id)),
            UserAdminActions.SignOutEverywhere => SignOutEverywhere(id, me.UserId),
            UserAdminActions.Delete => Answer(TeamUserDeletion.Delete(Team, id,
                new UserDeletionChoice(me.UserId, request.TransferQueriesToUserId, request.DeletePrivateQueries)), id),
            _ => new UserAdminResponse { Ok = false, Message = "Unknown action." },
        });
    }

    /// <summary>Live QA cycle 2 (C1, C2): <see cref="DelegationGuard"/> before anything changes.</summary>
    private string? Delegation(UserAdminRequest request, string actorId, string id)
    {
        var action = request.Action ?? string.Empty;
        if (action is UserAdminActions.List or UserAdminActions.Get) return null;
        IReadOnlyList<string>? newRoles = action is UserAdminActions.Create or UserAdminActions.Update ? request.User?.RoleIds : null;
        return DelegationGuard.CheckUserAction(Team, action, actorId, id, newRoles);
    }

    private UserAdminResponse Refuse(string? action, string actor, string id, string refusal)
    {
        Team.Audit.Write(new AuditEvent
        {
            Event = action switch
            {
                UserAdminActions.Create => AuditEvents.UserCreated,
                UserAdminActions.Disable => AuditEvents.UserDisabled,
                UserAdminActions.Delete => AuditEvents.UserDeleted,
                UserAdminActions.ResetPassword => AuditEvents.PasswordReset,
                UserAdminActions.RequirePasswordChange => AuditEvents.PasswordChangeRequired,
                UserAdminActions.SignOutEverywhere => AuditEvents.SessionEnded,
                _ => AuditEvents.UserUpdated,
            },
            Outcome = AuditOutcomes.Refused,
            UserId = actor,
            Target = id.Length > 0 ? "user:" + id : null,
            Details = JsonSerializer.Serialize(new { action, reason = refusal }),
        });
        return new UserAdminResponse { Ok = false, Message = refusal, Problems = new[] { refusal } };
    }

    private UserAdminResponse Update(string id, UserEditDto? dto, string actor)
    {
        var before = Team.Accounts.Get(id);
        var result = Team.Accounts.Update(id, Edit(dto), actor);
        // A new name too: the person's open pages show it in the status bar (UI test 2026-12-29, AD-36).
        if (result.Ok && before != null && result.User is { } after
            && (!before.RoleIds.SequenceEqual(after.RoleIds) || before.Username != after.Username || before.DisplayName != after.DisplayName))
            Team.Notifier.PermissionsChanged(id);
        return Answer(result, id);
    }

    private UserAdminResponse SignOutEverywhere(string id, string actor)
    {
        var user = Team.Accounts.Get(id);
        if (user == null) return Answer(AccountResult.NotFound(), id);
        if (user.Status == UserStatuses.Deleted) return Answer(AccountResult.Refused(AccountTexts.Deleted), id);
        var ended = Team.Sessions.EndAllOf(id, "ended_by_admin");
        Team.Audit.Write(new AuditEvent
        {
            Event = AuditEvents.SessionEnded,
            Outcome = AuditOutcomes.Succeeded,
            UserId = actor,
            Target = "user:" + id,
            Details = JsonSerializer.Serialize(new { everywhere = true, ended }),
        });
        // Shown on the Users page after "Signed out ... everywhere." (UI test 2026-12-29, CC-9).
        var message = ended switch { 0 => "No session was open.", 1 => "1 session ended.", _ => $"{ended} sessions ended." };
        return new UserAdminResponse { Ok = true, Users = new[] { TeamDtos.User(Team, user) }, Message = message };
    }

    private UserAdminResponse After(AccountResult result, string id, Action then)
    {
        if (result.Ok) then();
        return Answer(result, id);
    }

    private UserAdminResponse Answer(AccountResult result, string id)
    {
        if (result.Ok) return new UserAdminResponse { Ok = true, Users = result.User == null ? Array.Empty<UserDto>() : new[] { TeamDtos.User(Team, result.User) } };
        // A conflict sends the current record, so the form can show what changed.
        var current = result.Conflict ? Team.Accounts.Get(id) : null;
        return new UserAdminResponse
        {
            Ok = false,
            Problems = result.Problems.ToArray(),
            Message = result.Message,
            Conflict = result.Conflict,
            Users = current == null ? Array.Empty<UserDto>() : new[] { TeamDtos.User(Team, current) },
        };
    }

    private UserAdminResponse One(UserRecord? user) => user == null
        ? new UserAdminResponse { Ok = false, Message = AccountTexts.NotFound }
        : new UserAdminResponse { Ok = true, Users = new[] { TeamDtos.User(Team, user) } };

    private static UserEdit Edit(UserEditDto? dto) => dto == null
        ? new UserEdit()
        : new UserEdit { Username = dto.Username?.Trim() ?? string.Empty, DisplayName = dto.DisplayName, Email = dto.Email, RoleIds = dto.RoleIds, RowVersion = dto.RowVersion };
}
