using AkmlSql.Core.Ipc.Messages;
using AkmlSql.Core.Team;
using AkmlSql.Web.Services;

namespace AkmlSql.Web.Tests.Team;

/// <summary>Spec 048: an <see cref="ITeamAccount"/> whose state each test sets, recording what the page asked of it.</summary>
internal sealed class FakeTeamAccount : ITeamAccount
{
    public bool IsTeamOn { get; set; }
    public bool IsTeamKnown { get; set; }
    public bool IsSupported { get; set; } = true;
    public AccountDto? Account { get; set; }
    public bool CanManageTeamHere { get; set; }
    public string? SignInReason { get; set; }
    public bool ShowFirstSignInNotice { get; set; }

    public event Action? Changed;

    public List<(string User, string Password)> SignIns { get; } = new();
    public Func<string, string, Task<SignInAttempt>> SignInAnswer { get; set; } = (_, _) => Task.FromResult(new SignInAttempt(true, null));
    public List<(bool Everywhere, bool RemoveData)> SignOuts { get; } = new();
    public Func<PasswordChangeResponse> PasswordAnswer { get; set; } = () => new PasswordChangeResponse { Ok = true };
    public List<(string Current, string New)> PasswordChanges { get; } = new();
    public List<TeamEnableRequest> Enables { get; } = new();
    public Func<TeamEnableResponse> EnableAnswer { get; set; } = () => new TeamEnableResponse { Ok = true };
    public int NoticeDismissed { get; private set; }

    /// <summary>Signs in a user holding <paramref name="permissions"/>.</summary>
    public FakeTeamAccount As(string username, params string[] permissions)
    {
        IsTeamOn = true;
        IsTeamKnown = true;
        Account = new AccountDto
        {
            UserId = "id-" + username, Username = username, DisplayName = username.ToUpperInvariant(),
            Permissions = permissions, SignInSessionId = "session-1", PasswordMinLength = 12,
        };
        return this;
    }

    public bool HasPermission(string permission) => Account?.Permissions.Contains(permission) == true;

    public bool IsAdministrator => IsTeamOn && TeamPermissions.Administration.Any(HasPermission);

    public Task InitializeAsync() => Task.CompletedTask;

    /// <summary>Review R41: false for a page opened over plain HTTP from another computer.</summary>
    public bool CanSignInHere { get; set; } = true;

    public Task<bool> CanSignInHereAsync() => Task.FromResult(CanSignInHere);

    public Task<SignInAttempt> SignInAsync(string username, string password)
    {
        SignIns.Add((username, password));
        return SignInAnswer(username, password);
    }

    public Task<PasswordChangeResponse> ChangePasswordAsync(string currentPassword, string newPassword)
    {
        PasswordChanges.Add((currentPassword, newPassword));
        return Task.FromResult(PasswordAnswer());
    }

    public Task SignOutAsync(bool everywhere = false, bool removeData = false)
    {
        SignOuts.Add((everywhere, removeData));
        return Task.CompletedTask;
    }

    public Task DismissFirstSignInNoticeAsync()
    {
        NoticeDismissed++;
        ShowFirstSignInNotice = false;
        Changed?.Invoke();
        return Task.CompletedTask;
    }

    public Task<TeamEnableResponse> EnableTeamModeAsync(TeamEnableRequest request)
    {
        Enables.Add(request);
        return Task.FromResult(EnableAnswer());
    }

    public Task RefreshAsync() => Task.CompletedTask;

    public void RaiseChanged() => Changed?.Invoke();
}

/// <summary>Spec 048: an <see cref="ITeamAdminClient"/> with canned answers, recording every call.</summary>
internal sealed class FakeTeamAdminClient : ITeamAdminClient
{
    public List<BackupRequest> BackupRequests { get; } = new();
    public Func<BackupRequest, BackupResponse> BackupAnswer { get; set; } = _ => new() { Ok = true, Status = new() { HasPassphrase = true } };
    public Task<BackupResponse> BackupsAsync(BackupRequest request)
    {
        Calls.Add("Backup:" + request.Action); BackupRequests.Add(request); return Task.FromResult(BackupAnswer(request));
    }
    public List<string> Calls { get; } = new();
    public List<UserAdminRequest> UserRequests { get; } = new();
    public List<(string[] Ids, string? UserId)> EndedSessions { get; } = new();
    public List<TeamPolicyDto> PolicySets { get; } = new();
    public List<string> Disables { get; } = new();

    public SessionDto[] Sessions { get; set; } = Array.Empty<SessionDto>();
    public TeamStatusResponse Status { get; set; } = new() { Ok = true, State = TeamStates.Never, Supported = true };
    public List<UserDto> Users { get; } = new();
    public RoleDto[] Roles { get; set; } =
    {
        new() { Id = BuiltInRoles.Administrator, Name = "Administrator", IsBuiltIn = true },
        new() { Id = BuiltInRoles.Developer, Name = "Developer", IsBuiltIn = true },
        new() { Id = BuiltInRoles.Analyst, Name = "Analyst", IsBuiltIn = true },
    };
    public TeamPolicyDto Policy { get; set; } = new() { RowVersion = 1 };
    public Func<UserAdminRequest, UserAdminResponse?>? UserAnswer { get; set; }
    public Func<TeamPolicyDto, TeamPolicyResponse>? PolicyAnswer { get; set; }
    public TeamDisableResponse DisableAnswer { get; set; } = new() { Ok = true };

    /// <summary>Spec 048 (US2): the accounts the directory lists (the library's review picker).</summary>
    public DirectoryUserDto[] DirectoryUsers { get; set; } = Array.Empty<DirectoryUserDto>();

    public List<AuditSearchRequest> AuditRequests { get; } = new();
    public Func<AuditSearchRequest, AuditSearchResponse> AuditAnswer { get; set; } = _ => new();
    public List<PreferencesRequest> PreferenceRequests { get; } = new();
    public Func<PreferencesRequest, PreferencesResponse> PreferenceAnswer { get; set; } = _ => new() { Ok = true };
    public Task<PreferencesResponse> PreferencesAsync(PreferencesRequest request)
    {
        PreferenceRequests.Add(request);
        return Task.FromResult(PreferenceAnswer(request));
    }
    public Func<TeamContentRequest, TeamContentResponse> ContentAnswer { get; set; } = _ => new() { Ok = true };
    public List<TeamContentRequest> ContentRequests { get; } = new();
    public Task<TeamContentResponse> ContentAsync(TeamContentRequest request)
    {
        ContentRequests.Add(request);
        return Task.FromResult(ContentAnswer(request));
    }
    public Task<AuditSearchResponse> AuditAsync(AuditSearchRequest request)
    {
        Calls.Add("AuditSearch");
        AuditRequests.Add(request);
        return Task.FromResult(AuditAnswer(request));
    }

    /// <summary>Each Directory call's IncludeDeleted, in order.</summary>
    public List<bool> DirectoryIncludeDeleted { get; } = new();

    public Task<SessionListResponse> ListSessionsAsync(string? userId = null)
    {
        Calls.Add("SessionList");
        return Task.FromResult(new SessionListResponse { Ok = true, Sessions = Sessions });
    }

    public Task<SessionEndResponse> EndSessionsAsync(string[] sessionIds, string? userId = null)
    {
        Calls.Add("SessionEnd");
        EndedSessions.Add((sessionIds, userId));
        Sessions = Sessions.Where(s => !sessionIds.Contains(s.Id)).ToArray();
        return Task.FromResult(new SessionEndResponse { Ok = true, Ended = sessionIds.Length });
    }

    public Task<TeamStatusResponse> TeamStatusAsync()
    {
        Calls.Add("TeamStatus");
        return Task.FromResult(Status);
    }

    public Task<TeamEnableResponse> EnableTeamAsync(TeamEnableRequest request)
    {
        Calls.Add("TeamEnable");
        return Task.FromResult(new TeamEnableResponse { Ok = true });
    }

    public Task<TeamDisableResponse> DisableTeamAsync(string confirm)
    {
        Calls.Add("TeamDisable");
        Disables.Add(confirm);
        return Task.FromResult(DisableAnswer);
    }

    public Task<UserAdminResponse> UsersAsync(UserAdminRequest request)
    {
        Calls.Add("UserAdmin:" + request.Action);
        UserRequests.Add(request);
        if (UserAnswer?.Invoke(request) is { } answer) return Task.FromResult(answer);
        if (request.Action == UserAdminActions.List) return Task.FromResult(new UserAdminResponse { Ok = true, Users = Users.ToArray() });
        if (request.Action == UserAdminActions.Create)
        {
            var created = new UserDto
            {
                Id = "new-" + request.User!.Username, Username = request.User.Username, DisplayName = request.User.DisplayName,
                RoleIds = request.User.RoleIds, MustChangePassword = true, Status = UserStatuses.Active,
            };
            Users.Add(created);
            return Task.FromResult(new UserAdminResponse { Ok = true, Users = new[] { created } });
        }
        var user = Users.FirstOrDefault(u => u.Id == request.UserId);
        return Task.FromResult(new UserAdminResponse { Ok = user != null, Users = user == null ? Array.Empty<UserDto>() : new[] { user } });
    }

    public Task<RoleAdminResponse> RolesAsync()
    {
        Calls.Add("RoleAdmin:list");
        return Task.FromResult(new RoleAdminResponse { Ok = true, Roles = Roles });
    }

    /// <summary>Spec 048 (US4): role changes, recorded; answered by <see cref="RoleAnswer"/> or as the engine would for simple cases.</summary>
    public List<RoleAdminRequest> RoleRequests { get; } = new();

    public Func<RoleAdminRequest, RoleAdminResponse?>? RoleAnswer { get; set; }

    public Task<RoleAdminResponse> RoleActionAsync(RoleAdminRequest request)
    {
        Calls.Add("RoleAdmin:" + request.Action);
        RoleRequests.Add(request);
        if (RoleAnswer?.Invoke(request) is { } answer) return Task.FromResult(answer);
        switch (request.Action)
        {
            case RoleAdminActions.Create:
            {
                var role = new RoleDto { Id = "r" + RoleRequests.Count, Name = request.Role!.Name, Permissions = request.Role.Permissions, RowVersion = 1 };
                Roles = Roles.Append(role).ToArray();
                return Task.FromResult(new RoleAdminResponse { Ok = true, Roles = new[] { role } });
            }
            case RoleAdminActions.Update:
            {
                var role = Roles.Single(r => r.Id == request.RoleId);
                role.Name = request.Role!.Name;
                role.Permissions = request.Role.Permissions;
                role.RowVersion++;
                return Task.FromResult(new RoleAdminResponse { Ok = true, Roles = new[] { role } });
            }
            case RoleAdminActions.Copy:
            {
                var from = Roles.Single(r => r.Id == (request.CopyFromRoleId ?? request.RoleId));
                var copy = new RoleDto { Id = "copy-" + from.Id, Name = "Copy of " + from.Name, Permissions = from.Permissions, RowVersion = 1 };
                Roles = Roles.Append(copy).ToArray();
                return Task.FromResult(new RoleAdminResponse { Ok = true, Roles = new[] { copy } });
            }
            case RoleAdminActions.Delete:
                Roles = Roles.Where(r => r.Id != request.RoleId).ToArray();
                return Task.FromResult(new RoleAdminResponse { Ok = true });
        }
        return Task.FromResult(new RoleAdminResponse { Ok = false, Message = "Unknown." });
    }

    public Task<TeamPolicyResponse> GetPolicyAsync()
    {
        Calls.Add("TeamPolicy:get");
        return Task.FromResult(new TeamPolicyResponse { Ok = true, Policy = Policy });
    }

    public Task<TeamPolicyResponse> SetPolicyAsync(TeamPolicyDto policy)
    {
        Calls.Add("TeamPolicy:set");
        PolicySets.Add(policy);
        return Task.FromResult(PolicyAnswer?.Invoke(policy) ?? new TeamPolicyResponse { Ok = true, Policy = policy });
    }

    public Task<DirectoryResponse> DirectoryAsync(bool includeDeleted = false)
    {
        Calls.Add("Directory");
        DirectoryIncludeDeleted.Add(includeDeleted);
        return Task.FromResult(new DirectoryResponse
        {
            Users = includeDeleted ? DirectoryUsers : DirectoryUsers.Where(u => !u.IsDeleted).ToArray(),
            Roles = Roles.Select(r => new RoleDto { Id = r.Id, Name = r.Name }).ToArray(),
        });
    }

    /// <summary>Spec 048 (US5): the shared connections the admin page lists, their grants, and every request, in order.</summary>
    public List<SharedConnectionDto> SharedConnections { get; } = new();
    public Dictionary<string, ConnectionGrantDto[]> SharedGrants { get; } = new();
    public List<SharedConnectionAdminRequest> ConnectionRequests { get; } = new();
    public ConnectionTestDto TestAnswer { get; set; } = new() { Ok = true, Message = "SQL Server 16.0", LoginCanWrite = false };

    public Task<SharedConnectionAdminResponse> ConnectionsAsync(SharedConnectionAdminRequest request)
    {
        Calls.Add("SharedConnectionAdmin:" + request.Action);
        ConnectionRequests.Add(request);
        switch (request.Action)
        {
            case SharedConnectionAdminActions.List:
                return Task.FromResult(new SharedConnectionAdminResponse { Ok = true, Connections = SharedConnections.ToArray() });
            case SharedConnectionAdminActions.Test:
                return Task.FromResult(new SharedConnectionAdminResponse { Ok = TestAnswer.Ok, Test = TestAnswer });
            case SharedConnectionAdminActions.Create:
            {
                var c = request.Connection!;
                c.Id = "c" + (SharedConnections.Count + 1);
                c.HasPassword = !string.IsNullOrEmpty(request.NewPassword);
                c.RowVersion = 1;
                SharedConnections.Add(c);
                return Task.FromResult(new SharedConnectionAdminResponse { Ok = true, Connections = new[] { c } });
            }
            case SharedConnectionAdminActions.Update:
            {
                var i = SharedConnections.FindIndex(x => x.Id == request.ConnectionId);
                var c = request.Connection!;
                c.HasPassword = SharedConnections[i].HasPassword || !string.IsNullOrEmpty(request.NewPassword);
                SharedConnections[i] = c;
                return Task.FromResult(new SharedConnectionAdminResponse { Ok = true, Connections = new[] { c } });
            }
            case SharedConnectionAdminActions.Delete:
                SharedConnections.RemoveAll(x => x.Id == request.ConnectionId);
                return Task.FromResult(new SharedConnectionAdminResponse { Ok = true });
            case SharedConnectionAdminActions.GetGrants:
                return Task.FromResult(new SharedConnectionAdminResponse { Ok = true, Grants = SharedGrants.GetValueOrDefault(request.ConnectionId!) ?? Array.Empty<ConnectionGrantDto>() });
            case SharedConnectionAdminActions.SetGrants:
                SharedGrants[request.ConnectionId!] = request.Grants;
                return Task.FromResult(new SharedConnectionAdminResponse { Ok = true, Grants = request.Grants });
        }
        return Task.FromResult(new SharedConnectionAdminResponse { Ok = false, Message = "Unknown." });
    }
}

/// <summary>Spec 048 (US5): an <see cref="ITeamConnections"/> whose lists each test sets, recording what was saved.</summary>
internal sealed class FakeTeamConnections : ITeamConnections
{
    public List<SharedConnectionSummaryDto> SharedList { get; } = new();
    public List<PersonalConnectionDto> PersonalList { get; } = new();
    public bool CanAddPersonal { get; set; }
    public List<(string Action, PersonalConnectionDto Connection, string? Password, bool Remember)> Saves { get; } = new();

    public IReadOnlyList<SharedConnectionSummaryDto> Shared => SharedList;
    public IReadOnlyList<PersonalConnectionDto> Personal => PersonalList;

    public event Action<string, IReadOnlyList<string>>? Revoked;
    public event Action? Changed;

    public SharedConnectionSummaryDto? FindShared(string? id) => SharedList.FirstOrDefault(s => s.Id == id);

    public Task<ConnectionsListResponse?> RefreshAsync() => Task.FromResult<ConnectionsListResponse?>(new ConnectionsListResponse
    {
        Shared = SharedList.ToArray(), Personal = PersonalList.ToArray(), CanAddPersonal = CanAddPersonal,
    });

    public Task<PersonalConnectionResponse> SavePersonalAsync(string action, PersonalConnectionDto connection, string? password = null, bool remember = false)
    {
        Saves.Add((action, connection, password, remember));
        switch (action)
        {
            case PersonalConnectionActions.Import:
                if (!PersonalList.Any(p => p.Id == connection.Id)) PersonalList.Add(connection);
                break;
            case PersonalConnectionActions.Add:
                connection.Id = "p" + (PersonalList.Count + 1);
                connection.RowVersion = 1;
                PersonalList.Add(connection);
                break;
            case PersonalConnectionActions.Update:
                PersonalList[PersonalList.FindIndex(p => p.Id == connection.Id)] = connection;
                break;
            case PersonalConnectionActions.Remove:
                PersonalList.RemoveAll(p => p.Id == connection.Id);
                break;
        }
        return Task.FromResult(new PersonalConnectionResponse { Ok = true, Connection = connection });
    }

    public void RaiseRevoked(string text, params string[] sessionIds) => Revoked?.Invoke(text, sessionIds);

    public void RaiseChanged() => Changed?.Invoke();
}
