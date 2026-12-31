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
    public string? LastUsername { get; set; }
    public bool ShowFirstSignInNotice { get; set; }

    public event Action? Changed;

    public bool IsLeaving { get; set; }

    public List<(string User, string Password)> SignIns { get; } = new();
    public Func<string, string, Task<SignInAttempt>> SignInAnswer { get; set; } = (_, _) => Task.FromResult(new SignInAttempt(true, null));
    /// <summary>UI test 2026-12-29, CD-2: who signed in in another tab; <see cref="LookAgainAsync"/> tells the page to look.</summary>
    public string? Elsewhere { get; set; }
    public int Continued { get; private set; }
    public bool ContinueFails { get; set; }
    public bool LookFails { get; set; }
    public Func<Task>? LookAgainAsync { get; private set; }

    public Task<string?> SignedInElsewhereAsync() =>
        LookFails ? throw new Microsoft.JSInterop.JSException("the storage did not answer") : Task.FromResult(Elsewhere);

    public Task<bool> ContinueElsewhereAsync()
    {
        if (ContinueFails) throw new Microsoft.JSInterop.JSException("no tab storage");
        if (Elsewhere == null) return Task.FromResult(false);
        Continued++;
        return Task.FromResult(true);
    }

    public Task<IAsyncDisposable?> WatchSignInsAsync(Func<Task> look)
    {
        LookAgainAsync = look;
        return Task.FromResult<IAsyncDisposable?>(null);
    }

    /// <summary>UI test 2026-12-29, FS-1: data that should be gone from this browser, and what a new try does.</summary>
    public UnremovedData? Unremoved { get; set; }
    public bool RemovalWorks { get; set; }
    public Action? OnRemoval { get; set; }
    public int Removals { get; private set; }

    public Task<UnremovedData?> UnremovedDataAsync() => Task.FromResult(Unremoved);

    public Task<bool> RemoveUnremovedDataAsync(UnremovedData data)
    {
        Removals++;
        OnRemoval?.Invoke();
        if (RemovalWorks) Unremoved = null;
        return Task.FromResult(RemovalWorks);
    }

    public List<(bool Everywhere, bool RemoveData)> SignOuts { get; } = new();
    public Func<PasswordChangeResponse> PasswordAnswer { get; set; } = () => new PasswordChangeResponse { Ok = true };

    /// <summary>In place of <see cref="PasswordAnswer"/>, for a change that takes a while.</summary>
    public Func<Task<PasswordChangeResponse>>? PasswordAnswerAsync { get; set; }
    public List<(string Current, string New)> PasswordChanges { get; } = new();
    public LostPasswordChange LostPasswordChange { get; set; }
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
        return PasswordAnswerAsync?.Invoke() ?? Task.FromResult(PasswordAnswer());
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

    /// <summary>While set to one that has not ended, the account is still being read (a slow link).</summary>
    public Task Refreshed { get; set; } = Task.CompletedTask;

    public Task RefreshAsync() => Refreshed;

    public void RaiseChanged() => Changed?.Invoke();
}

/// <summary>Spec 048: an <see cref="ITeamAdminClient"/> with canned answers, recording every call.</summary>
internal sealed class FakeTeamAdminClient : ITeamAdminClient
{
    /// <summary>UI test 2026-12-29 (AD-50): while set, every answer waits for it (a slow link).</summary>
    public TaskCompletionSource? Gate { get; set; }

    /// <summary>While set, every list is refused with these words, as the client answers when the server is out of reach.</summary>
    public string? Unreachable { get; set; }

    /// <summary>While set, only the names of the users and roles cannot be read.</summary>
    public bool DirectoryFails { get; set; }

    /// <summary>While set, only the names of the users and roles are still on their way.</summary>
    public TaskCompletionSource? DirectoryGate { get; set; }

    private async Task<T> Answer<T>(T value)
    {
        if (Gate is { } gate) await gate.Task;
        return value;
    }

    public List<BackupRequest> BackupRequests { get; } = new();
    public Func<BackupRequest, BackupResponse> BackupAnswer { get; set; } = _ => new() { Ok = true, Status = new() { HasPassphrase = true } };
    public Task<BackupResponse> BackupsAsync(BackupRequest request)
    {
        Calls.Add("Backup:" + request.Action); BackupRequests.Add(request);
        return Answer(Unreachable is { } lost ? new BackupResponse { Ok = false, Message = lost } : BackupAnswer(request));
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
        return Answer(PreferenceAnswer(request));
    }
    public Func<TeamContentRequest, TeamContentResponse> ContentAnswer { get; set; } = _ => new() { Ok = true };
    public List<TeamContentRequest> ContentRequests { get; } = new();
    public Task<TeamContentResponse> ContentAsync(TeamContentRequest request)
    {
        ContentRequests.Add(request);
        return Answer(ContentAnswer(request));
    }
    public Task<AuditSearchResponse> AuditAsync(AuditSearchRequest request)
    {
        Calls.Add("AuditSearch");
        if (Unreachable is { } lost) return Answer(new AuditSearchResponse { Message = lost });
        AuditRequests.Add(request);
        return Answer(AuditAnswer(request));
    }

    /// <summary>Each Directory call's IncludeDeleted, in order.</summary>
    public List<bool> DirectoryIncludeDeleted { get; } = new();

    public Task<SessionListResponse> ListSessionsAsync(string? userId = null)
    {
        Calls.Add("SessionList");
        return Answer(Unreachable is { } lost ? new SessionListResponse { Ok = false, Message = lost } : new SessionListResponse { Ok = true, Sessions = Sessions });
    }

    public Task<SessionEndResponse> EndSessionsAsync(string[] sessionIds, string? userId = null)
    {
        Calls.Add("SessionEnd");
        if (Unreachable is { } lost) return Answer(new SessionEndResponse { Ok = false, Message = lost });
        EndedSessions.Add((sessionIds, userId));
        var before = Sessions.Length;
        Sessions = Sessions.Where(s => !sessionIds.Contains(s.Id)).ToArray();
        return Answer(new SessionEndResponse { Ok = true, Ended = before - Sessions.Length });
    }

    public Task<TeamStatusResponse> TeamStatusAsync()
    {
        Calls.Add("TeamStatus");
        if (Unreachable is { } lost) return Answer(new TeamStatusResponse { Ok = false });
        return Answer(Status);
    }

    public Task<TeamEnableResponse> EnableTeamAsync(TeamEnableRequest request)
    {
        Calls.Add("TeamEnable");
        return Answer(new TeamEnableResponse { Ok = true });
    }

    public Task<TeamDisableResponse> DisableTeamAsync(string confirm)
    {
        Calls.Add("TeamDisable");
        Disables.Add(confirm);
        return Answer(DisableAnswer);
    }

    public Task<UserAdminResponse> UsersAsync(UserAdminRequest request)
    {
        Calls.Add("UserAdmin:" + request.Action);
        if (Unreachable is { } lost) return Answer(new UserAdminResponse { Ok = false, Message = lost, Problems = new[] { lost } });
        UserRequests.Add(request);
        if (UserAnswer?.Invoke(request) is { } answer) return Answer(answer);
        if (request.Action == UserAdminActions.List) return Answer(new UserAdminResponse { Ok = true, Users = Users.ToArray() });
        if (request.Action == UserAdminActions.Create)
        {
            var created = new UserDto
            {
                Id = "new-" + request.User!.Username, Username = request.User.Username, DisplayName = request.User.DisplayName,
                RoleIds = request.User.RoleIds, MustChangePassword = true, Status = UserStatuses.Active,
            };
            Users.Add(created);
            return Answer(new UserAdminResponse { Ok = true, Users = new[] { created } });
        }
        var user = Users.FirstOrDefault(u => u.Id == request.UserId);
        return Answer(new UserAdminResponse { Ok = user != null, Users = user == null ? Array.Empty<UserDto>() : new[] { user } });
    }

    public Task<RoleAdminResponse> RolesAsync()
    {
        Calls.Add("RoleAdmin:list");
        if (Unreachable is { } lost) return Answer(new RoleAdminResponse { Ok = false, Message = lost });
        return Answer(new RoleAdminResponse { Ok = true, Roles = Roles });
    }

    /// <summary>Spec 048 (US4): role changes, recorded; answered by <see cref="RoleAnswer"/> or as the engine would for simple cases.</summary>
    public List<RoleAdminRequest> RoleRequests { get; } = new();

    public Func<RoleAdminRequest, RoleAdminResponse?>? RoleAnswer { get; set; }

    public Task<RoleAdminResponse> RoleActionAsync(RoleAdminRequest request)
    {
        Calls.Add("RoleAdmin:" + request.Action);
        RoleRequests.Add(request);
        if (RoleAnswer?.Invoke(request) is { } answer) return Answer(answer);
        switch (request.Action)
        {
            case RoleAdminActions.Create:
            {
                var role = new RoleDto { Id = "r" + RoleRequests.Count, Name = request.Role!.Name, Permissions = request.Role.Permissions, RowVersion = 1 };
                Roles = Roles.Append(role).ToArray();
                return Answer(new RoleAdminResponse { Ok = true, Roles = new[] { role } });
            }
            case RoleAdminActions.Update:
            {
                var role = Roles.Single(r => r.Id == request.RoleId);
                role.Name = request.Role!.Name;
                role.Permissions = request.Role.Permissions;
                role.RowVersion++;
                return Answer(new RoleAdminResponse { Ok = true, Roles = new[] { role } });
            }
            case RoleAdminActions.Copy:
            {
                var from = Roles.Single(r => r.Id == (request.CopyFromRoleId ?? request.RoleId));
                var copy = new RoleDto { Id = "copy-" + from.Id, Name = "Copy of " + from.Name, Permissions = from.Permissions, RowVersion = 1 };
                Roles = Roles.Append(copy).ToArray();
                return Answer(new RoleAdminResponse { Ok = true, Roles = new[] { copy } });
            }
            case RoleAdminActions.Delete:
                Roles = Roles.Where(r => r.Id != request.RoleId).ToArray();
                return Answer(new RoleAdminResponse { Ok = true });
        }
        return Answer(new RoleAdminResponse { Ok = false, Message = "Unknown." });
    }

    public Task<TeamPolicyResponse> GetPolicyAsync()
    {
        Calls.Add("TeamPolicy:get");
        if (Unreachable is { } lost) return Answer(new TeamPolicyResponse { Ok = false, Problems = new[] { lost } });
        return Answer(new TeamPolicyResponse { Ok = true, Policy = Policy });
    }

    public Task<TeamPolicyResponse> SetPolicyAsync(TeamPolicyDto policy)
    {
        Calls.Add("TeamPolicy:set");
        PolicySets.Add(policy);
        return Answer(PolicyAnswer?.Invoke(policy) ?? new TeamPolicyResponse { Ok = true, Policy = policy });
    }

    public async Task<DirectoryResponse> DirectoryAsync(bool includeDeleted = false)
    {
        Calls.Add("Directory");
        if (DirectoryGate is { } gate) await gate.Task;
        if (Unreachable != null || DirectoryFails) return await Answer(new DirectoryResponse());
        DirectoryIncludeDeleted.Add(includeDeleted);
        return await Answer(new DirectoryResponse
        {
            Users = includeDeleted ? DirectoryUsers : DirectoryUsers.Where(u => !u.IsDeleted).ToArray(),
            Roles = Roles.Select(r => new RoleDto { Id = r.Id, Name = r.Name }).ToArray(),
        });
    }

    /// <summary>Spec 048 (US5): the shared connections the admin page lists, their grants, and every request, in order.</summary>
    public List<SharedConnectionDto> SharedConnections { get; } = new();
    public Dictionary<string, ConnectionGrantDto[]> SharedGrants { get; } = new();
    public List<SharedConnectionAdminRequest> ConnectionRequests { get; } = new();
    /// <summary>The connections another administrator deleted: every request that names one is refused as the engine does.</summary>
    public HashSet<string> DeletedConnections { get; } = new();

    internal static SharedConnectionAdminResponse ConnectionRefused(string text, bool conflict = false) =>
        new() { Ok = false, Message = text, Problems = new[] { text }, Conflict = conflict };

    public ConnectionTestDto TestAnswer { get; set; } = new() { Ok = true, Message = "SQL Server 16.0", LoginCanWrite = false };

    public Task<SharedConnectionAdminResponse> ConnectionsAsync(SharedConnectionAdminRequest request)
    {
        Calls.Add("SharedConnectionAdmin:" + request.Action);
        if (Unreachable is { } lost) return Answer(new SharedConnectionAdminResponse { Ok = false, Message = lost, Problems = new[] { lost } });
        ConnectionRequests.Add(request);
        if (request.ConnectionId is { } id && DeletedConnections.Contains(id)) return Answer(ConnectionRefused("The connection was not found."));
        switch (request.Action)
        {
            case SharedConnectionAdminActions.List:
                return Answer(new SharedConnectionAdminResponse { Ok = true, Connections = SharedConnections.ToArray() });
            case SharedConnectionAdminActions.Get:
                return Answer(new SharedConnectionAdminResponse { Ok = true, Connections = SharedConnections.Where(c => c.Id == request.ConnectionId).ToArray() });
            case SharedConnectionAdminActions.Test:
                return Answer(new SharedConnectionAdminResponse { Ok = TestAnswer.Ok, Test = TestAnswer });
            case SharedConnectionAdminActions.Create:
            {
                var c = request.Connection!;
                c.Id = "c" + (SharedConnections.Count + 1);
                c.HasPassword = !string.IsNullOrEmpty(request.NewPassword);
                c.RowVersion = 1;
                SharedConnections.Add(c);
                return Answer(new SharedConnectionAdminResponse { Ok = true, Connections = new[] { c } });
            }
            case SharedConnectionAdminActions.Update:
            {
                var i = SharedConnections.FindIndex(x => x.Id == request.ConnectionId);
                var c = request.Connection!;
                if (c.RowVersion != SharedConnections[i].RowVersion)
                    return Answer(ConnectionRefused("Someone else changed this connection. Reload it and try again.", conflict: true));
                c = new SharedConnectionDto
                {
                    Id = c.Id, Name = c.Name, Kind = c.Kind, Server = c.Server, Port = c.Port, DefaultDatabase = c.DefaultDatabase,
                    AllowedDatabases = c.AllowedDatabases, AuthMode = c.AuthMode, Login = c.Login, Options = c.Options, RowVersion = c.RowVersion + 1,
                    HasPassword = SharedConnections[i].HasPassword || !string.IsNullOrEmpty(request.NewPassword),
                    OnEngineComputer = SharedConnections[i].OnEngineComputer,
                };
                SharedConnections[i] = c;
                return Answer(new SharedConnectionAdminResponse { Ok = true, Connections = new[] { c } });
            }
            case SharedConnectionAdminActions.Delete:
                SharedConnections.RemoveAll(x => x.Id == request.ConnectionId);
                return Answer(new SharedConnectionAdminResponse { Ok = true });
            case SharedConnectionAdminActions.GetGrants:
                return Answer(new SharedConnectionAdminResponse { Ok = true, Grants = SharedGrants.GetValueOrDefault(request.ConnectionId!) ?? Array.Empty<ConnectionGrantDto>() });
            case SharedConnectionAdminActions.SetGrants:
                SharedGrants[request.ConnectionId!] = request.Grants;
                return Answer(new SharedConnectionAdminResponse { Ok = true, Grants = request.Grants });
        }
        return Answer(new SharedConnectionAdminResponse { Ok = false, Message = "Unknown." });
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

    /// <summary>What reading the lists again finds changed.</summary>
    public Action? WhileRefreshing { get; set; }

    /// <summary>The lists were asked for this many times.</summary>
    public int Refreshes { get; private set; }

    /// <summary>The engine cannot be asked for the lists.</summary>
    public bool RefreshFails { get; set; }

    public Task<ConnectionsListResponse?> RefreshAsync()
    {
        Refreshes++;
        if (RefreshFails) return Task.FromResult<ConnectionsListResponse?>(null);
        WhileRefreshing?.Invoke();
        return Task.FromResult<ConnectionsListResponse?>(new ConnectionsListResponse
        {
            Shared = SharedList.ToArray(), Personal = PersonalList.ToArray(), CanAddPersonal = CanAddPersonal,
        });
    }

    /// <summary>UI test 2026-12-29 (CN-13): the connections' versions are checked, as the server does.</summary>
    public bool ChecksVersions { get; set; }

    /// <summary>What a change is refused with; null lets it through.</summary>
    public Func<string, PersonalConnectionDto, string?>? Refusal { get; set; }

    public Task<PersonalConnectionResponse> SavePersonalAsync(string action, PersonalConnectionDto connection, string? password = null, bool remember = false)
    {
        Saves.Add((action, connection, password, remember));
        var stored = PersonalList.FirstOrDefault(p => p.Id == connection.Id);
        var refused = Refusal?.Invoke(action, connection)
            ?? (!ChecksVersions || action is PersonalConnectionActions.Add or PersonalConnectionActions.Import ? null
                : stored == null ? "The connection was not found."
                : action != PersonalConnectionActions.Remove && stored.RowVersion != connection.RowVersion ? "Someone else changed this connection. Reload it and try again."
                : null);
        if (refused != null) return Task.FromResult(new PersonalConnectionResponse { Ok = false, Problems = new[] { refused } });
        switch (action)
        {
            case PersonalConnectionActions.ForgetPassword when ChecksVersions:
                stored!.HasRememberedPassword = false;
                stored.RowVersion++;
                return Task.FromResult(new PersonalConnectionResponse { Ok = true, Connection = stored });
            case PersonalConnectionActions.Import:
                if (!PersonalList.Any(p => p.Id == connection.Id)) PersonalList.Add(connection);
                break;
            case PersonalConnectionActions.Add:
                connection.Id = "p" + (PersonalList.Count + 1);
                connection.RowVersion = 1;
                PersonalList.Add(connection);
                break;
            case PersonalConnectionActions.Update:
                if (ChecksVersions)   // as the server: the version grows, and the password stays for the same server and login
                {
                    connection.RowVersion++;
                    connection.HasRememberedPassword = stored!.HasRememberedPassword && stored.Server == connection.Server && stored.Port == connection.Port && stored.Login == connection.Login;
                }
                PersonalList[PersonalList.FindIndex(p => p.Id == connection.Id)] = connection;
                break;
            case PersonalConnectionActions.Remove:
                PersonalList.RemoveAll(p => p.Id == connection.Id);
                break;
        }
        return Task.FromResult(new PersonalConnectionResponse { Ok = true, Connection = connection });
    }

    /// <summary>What the server says to a connect, test or list of a connection of the account's own, by its version.</summary>
    public string? RefuseToOpen(ConnectionTarget target) =>
        target.PersonalConnectionId is not { } id ? null
        : PersonalList.FirstOrDefault(p => p.Id == id) is not { } stored ? "The connection was not found."
        : stored.RowVersion != target.PersonalRowVersion ? "Someone else changed this connection. Reload it and try again."
        : null;

    public void RaiseRevoked(string text, params string[] sessionIds) => Revoked?.Invoke(text, sessionIds);

    public void RaiseChanged() => Changed?.Invoke();
}
