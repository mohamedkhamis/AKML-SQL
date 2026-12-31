using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AkmlSql.Core.Ipc;
using AkmlSql.Core.Ipc.Messages;
using AkmlSql.Formatting.Profiles;
using AkmlSql.Formatting.SqlPrompt;
using AkmlSql.Web.Services;

namespace AkmlSql.Web.Tests.Styles;

/// <summary>
/// A paired engine's styles folder, answering the profile messages the way the engine's
/// FormatRequestHandler does (list / get with the SQL Prompt document / save / delete / rename /
/// reset), so the web store can be tested against "the styles SSMS uses".
/// </summary>
internal sealed class FakeStylesEngine : IEngineBridge
{
    private readonly Dictionary<string, string> _custom = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _builtIn = new(StringComparer.OrdinalIgnoreCase);

    public FakeStylesEngine(bool advertiseStyles = true)
    {
        EngineCapabilities = advertiseStyles ? ["styles.sqlprompt.v1", "snippets.write"] : ["snippets.write"];
        var shipped = new FormattingProfile();
        shipped.Metadata.Name = "Engine Built-in";
        _builtIn[shipped.Metadata.Name] = ProfileSerializer.Serialize(shipped);
    }

    public List<int> Sent { get; } = new();

    /// <summary>A style already in the engine's folder (saved by SSMS), which the browser's save would refuse to
    /// duplicate — e.g. one named like a browser built-in.</summary>
    public void SeedCustom(string name)
    {
        var profile = new FormattingProfile();
        profile.Metadata.Name = name;
        _custom[name] = ProfileSerializer.Serialize(profile);
    }

    /// <summary>UI test 2026-12-29, RT-16: styles this person can use and not change, such as the team's.</summary>
    public HashSet<string> ReadOnly { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The style file as the engine stores it (custom first), or null.</summary>
    public FormattingProfile? Stored(string name) =>
        _custom.TryGetValue(name, out var json) || _builtIn.TryGetValue(name, out json) ? ProfileSerializer.Deserialize(json) : null;

    public BridgeState State { get; private set; } = BridgeState.Open;
    public string[] EngineCapabilities { get; }
    public string? EngineVersion => "test";

    /// <summary>Spec 041 (R29): how the engine says it runs (the style group name follows it).</summary>
    public string? EngineHostKind { get; set; }

    public event Action<BridgeState>? StateChanged;
    public event Action<DateTimeOffset?>? RetryScheduled;
    public event Action<TlsFingerprintMismatch>? FingerprintMismatchDetected;

    public void SetState(BridgeState state)
    {
        State = state;
        StateChanged?.Invoke(state);
    }

    /// <summary>When set, ProfileList fails with it — an engine that is busy, slow or broken.</summary>
    public Exception? ListFailure { get; set; }

    /// <summary>When set, ProfileGet fails with it (after <see cref="GetsBeforeFailure"/> successes).</summary>
    public Exception? GetFailure { get; set; }

    /// <summary>How many ProfileGets still succeed before <see cref="GetFailure"/> applies.</summary>
    public int GetsBeforeFailure { get; set; }

    /// <summary>When set, ProfileGet waits for it: a slow engine the test releases.</summary>
    public TaskCompletionSource? GetGate { get; set; }

    /// <summary>The last ProfileSave request, as sent.</summary>
    public ProfileSaveRequest? LastSave { get; private set; }

    private (int Type, bool Made)? _cut;
    private int _timeOut;
    private (int Type, TaskCompletionSource Answer)? _held;

    /// <summary>UI test 2026-12-29, LN-1: the next request of this type is carried out or not, and the link is gone before the answer.</summary>
    public void Cut(int type, bool made) => _cut = (type, made);

    /// <summary>The next request of this type is not answered within the page's own limit.</summary>
    public void TimeOut(int type) => _timeOut = type;

    /// <summary>LN-2: the next request of this type is answered when the test says so.</summary>
    public TaskCompletionSource HoldNext(int type)
    {
        var answer = new TaskCompletionSource();
        _held = (type, answer);
        return answer;
    }

    public async Task<TResponse> SendAsync<TRequest, TResponse>(int requestMessageType, TRequest request, CancellationToken ct)
        where TRequest : class where TResponse : class
    {
        if (State != BridgeState.Open) throw new EngineLinkLostException();
        if (_held is { } held && held.Type == requestMessageType)
        {
            _held = null;
            await held.Answer.Task;
        }
        if (_timeOut == requestMessageType)
        {
            _timeOut = 0;
            throw new OperationCanceledException();
        }
        if (_cut is not { } cut || cut.Type != requestMessageType) return await AnswerAsync<TRequest, TResponse>(requestMessageType, request);
        _cut = null;
        if (cut.Made) await AnswerAsync<TRequest, TResponse>(requestMessageType, request);
        SetState(BridgeState.Reconnecting);
        throw new EngineLinkLostException(sent: true);
    }

    private Task<TResponse> AnswerAsync<TRequest, TResponse>(int requestMessageType, TRequest request)
        where TRequest : class where TResponse : class
    {
        Sent.Add(requestMessageType);
        if (request is ProfileListRequest && ListFailure != null) return Task.FromException<TResponse>(ListFailure);
        if (request is ProfileSaveRequest sent) LastSave = sent;
        if (request is ProfileGetRequest slowGet && (GetFailure != null || GetGate != null))
        {
            var fail = false;
            if (GetFailure != null)
            {
                if (GetsBeforeFailure > 0) GetsBeforeFailure--;
                else fail = true;
            }
            return SlowGetAsync<TResponse>(slowGet, fail);
        }
        if (request is ProfileSaveRequest { CreateOnly: true } create
            && (_custom.ContainsKey(create.Name.Trim()) || _builtIn.ContainsKey(create.Name.Trim())))
        {
            // What the engine's ProfileManager.SaveNew answers.
            object refused = new ProfileSaveResponse { Success = false, ErrorMessage = $"A style named '{create.Name.Trim()}' already exists." };
            return Task.FromResult((TResponse)refused);
        }
        object response = request switch
        {
            ProfileListRequest => new ProfileListResponse
            {
                Profiles = _builtIn.Keys.Union(_custom.Keys, StringComparer.OrdinalIgnoreCase)
                    .Select(name =>
                    {
                        var profile = Stored(name)!;
                        return new ProfileInfo
                        {
                            Name = name,
                            IsBuiltIn = _builtIn.ContainsKey(name) && !_custom.ContainsKey(name),
                            IsCustomizedBuiltIn = _builtIn.ContainsKey(name) && _custom.ContainsKey(name),
                            IsSqlPromptStyle = profile.SqlPrompt != null,
                            IsReadOnly = ReadOnly.Contains(name),
                        };
                    }).ToArray(),
            },
            ProfileGetRequest get => Get(get.Name),
            ProfileSaveRequest save => Save(save),
            ProfileDeleteRequest delete when ReadOnly.Contains(delete.Name) => new ProfileDeleteResponse { Success = false, ErrorMessage = "This is a team style." },
            ProfileDeleteRequest delete => _builtIn.ContainsKey(delete.Name)
                ? new ProfileDeleteResponse { Success = false, ErrorMessage = "built-in" }
                : new ProfileDeleteResponse { Success = _custom.Remove(delete.Name) },
            ProfileRenameRequest rename => Rename(rename),
            ProfileResetRequest reset => new ProfileResetResponse { Success = _builtIn.ContainsKey(reset.Name), ChangesDiscarded = _custom.Remove(reset.Name) },
            _ => throw new NotSupportedException($"Message {requestMessageType} is not modelled by the fake engine."),
        };
        return Task.FromResult((TResponse)response);
    }

    private async Task<TResponse> SlowGetAsync<TResponse>(ProfileGetRequest get, bool fail)
    {
        if (GetGate != null) await GetGate.Task.ConfigureAwait(false);
        if (fail) throw GetFailure!;
        return (TResponse)(object)Get(get.Name);
    }

    private ProfileGetResponse Get(string name)
    {
        var profile = Stored(name);
        if (profile == null) return new ProfileGetResponse { Success = false, ErrorMessage = "not found" };
        var json = _custom.TryGetValue(name, out var c) ? c : _builtIn[name];
        return new ProfileGetResponse
        {
            Success = true,
            Name = name,
            ProfileJson = json,
            IsBuiltIn = _builtIn.ContainsKey(name) && !_custom.ContainsKey(name),
            HasBuiltIn = _builtIn.ContainsKey(name),
            IsCustomizedBuiltIn = _builtIn.ContainsKey(name) && _custom.ContainsKey(name),
            SqlPromptJson = SqlPromptStyles.ToDocument(profile).ToJson(),
            IsSqlPromptStyle = profile.SqlPrompt != null,
        };
    }

    private ProfileSaveResponse Save(ProfileSaveRequest save)
    {
        var profile = ProfileSerializer.Deserialize(save.ProfileJson);
        if (profile.SqlPrompt != null)
        {
            var document = SqlPromptStyleDocument.FromNode(profile.SqlPrompt);
            document.Name = profile.Metadata.Name;
            profile = SqlPromptStyles.ToProfile(document, profile);
        }
        _custom[profile.Metadata.Name] = ProfileSerializer.Serialize(profile);
        return new ProfileSaveResponse { Success = true };
    }

    private ProfileRenameResponse Rename(ProfileRenameRequest rename)
    {
        if (!_custom.Remove(rename.OldName, out var json)) return new ProfileRenameResponse { Success = false, ErrorMessage = "not found" };
        var profile = ProfileSerializer.Deserialize(json);
        profile.Metadata.Name = rename.NewName;
        _custom[rename.NewName] = ProfileSerializer.Serialize(profile);
        return new ProfileRenameResponse { Success = true, NewName = rename.NewName };
    }

    public Task<HandshakeResponse> ConnectAsync(EngineConnection connection, string? bearerToken, string? pairingPin, CancellationToken ct) =>
        Task.FromResult(new HandshakeResponse { Status = HandshakeStatus.Ok });

    public Task SendNotificationAsync<TPayload>(int messageType, TPayload payload, CancellationToken ct) where TPayload : class => Task.CompletedTask;
    public Task DisconnectAsync() => Task.CompletedTask;
    public ValueTask DisposeAsync() => default;

    private void Unused()
    {
        RetryScheduled?.Invoke(null);
        FingerprintMismatchDetected?.Invoke(default!);
    }
}
