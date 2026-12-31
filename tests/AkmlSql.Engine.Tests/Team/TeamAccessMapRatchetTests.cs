using System.Reflection;
using AkmlSql.Core.Ipc;
using AkmlSql.Engine.Team.Access;
using Xunit;

namespace AkmlSql.Engine.Tests.Team;

/// <summary>
/// Spec 048 (T029, contracts/authorization.md §3, Principle III): every message type the engine routes has a Team access
/// rule, so a new handler cannot reach a Team-mode bridge without someone deciding who may call it. The map's refused rows
/// are exactly the ✗ rows of the contract.
/// </summary>
public class TeamAccessMapRatchetTests
{
    private static int[] TeamRequests() => typeof(MessageTypes).GetFields(BindingFlags.Public | BindingFlags.Static)
        .Where(f => f.IsLiteral && f.FieldType == typeof(int) && f.Name.EndsWith("Request", StringComparison.Ordinal))
        .Select(f => (int)f.GetRawConstantValue()!).Where(t => t is >= 231 and <= 275).Order().ToArray();

    [Fact]
    public void All_team_requests_are_registered_for_web_and_only_library_requests_for_desktop()
    {
        using var kit = new TeamTestKit(webMode: true, create: false);
        using var desktopKit = new TeamTestKit(webMode: false, create: false);
        var web = EngineComposition.Build(team: kit.Services).Router.RegisteredMessageTypes;
        var desktop = EngineComposition.Build(team: desktopKit.Services).Router.RegisteredMessageTypes;
        Assert.All(TeamRequests(), type => Assert.Contains(type, web));
        Assert.Equal(new[] { MessageTypes.LibraryRequest, MessageTypes.LibraryActionRequest }, TeamRequests().Where(desktop.Contains));
        var test = typeof(TeamAccessMapRatchetTests).Assembly.GetType("AkmlSql.Engine.Tests.InProcess.AllMessageTypesInProcessTests")!;
        var expected = (Dictionary<int,string>)test.GetField("ExpectedUnwired", BindingFlags.NonPublic | BindingFlags.Static)!.GetValue(null)!;
        Assert.Equal(TeamRequests().Except(desktop), expected.Keys.Where(t => t is >= 231 and <= 275).Order());
    }
    /// <summary>authorization.md §3, the ✗ rows: the server's files or process, the server's AI, or no meaning in Team mode.</summary>
    private static readonly int[] RefusedOverTheBridge =
    {
        MessageTypes.Shutdown,
        MessageTypes.BulkFormat, MessageTypes.BulkFormatCancel,
        MessageTypes.AnalysisSettingsChanged,
        MessageTypes.ProfileExportSqlPrompt,
        MessageTypes.SessionSuppression,
        MessageTypes.GridExport,
        MessageTypes.AiTextToSql, MessageTypes.AiExplain, MessageTypes.AiFix, MessageTypes.AiOptimize,
        MessageTypes.AiIndexAnalysis, MessageTypes.AiChat, MessageTypes.AiGhostText,
        MessageTypes.AiProviderTest, MessageTypes.AiStreamCancel,
        MessageTypes.FindUnusedVariables, MessageTypes.EncryptedObjectDecryption,
        MessageTypes.PairingListRequest, MessageTypes.PairingRevokeRequest,
    };

    [Fact]
    public void Every_type_a_desktop_composition_routes_has_a_rule()
    {
        var composition = EngineComposition.Build();

        var missing = composition.Router.RegisteredMessageTypes.Where(t => TeamAccessMap.For(t) == null).OrderBy(t => t).ToList();

        Assert.True(missing.Count == 0, "No TeamAccessMap row for: " + string.Join(", ", missing.Select(Describe)));
    }

    [Fact]
    public void Every_type_a_web_mode_composition_routes_has_a_rule()
    {
        using var kit = new TeamTestKit(webMode: true);
        var composition = EngineComposition.Build(team: kit.Services);

        var missing = composition.Router.RegisteredMessageTypes.Where(t => TeamAccessMap.For(t) == null).OrderBy(t => t).ToList();

        Assert.True(missing.Count == 0, "No TeamAccessMap row for: " + string.Join(", ", missing.Select(Describe)));
    }

    [Fact]
    public void Every_row_is_a_request_type()
    {
        var names = RequestTypeNames();

        var notRequests = TeamAccessMap.Rules.Keys.Where(t => !names.ContainsKey(t)).OrderBy(t => t).ToList();

        Assert.True(notRequests.Count == 0, "Rows that are not request constants: " + string.Join(", ", notRequests.Select(Describe)));
    }

    [Fact]
    public void The_refused_rows_are_exactly_the_contracts_list()
    {
        var refused = TeamAccessMap.Rules.Where(r => r.Value.Kind == TeamAccessKind.NotOverBridge).Select(r => r.Key).OrderBy(t => t);

        Assert.Equal(RefusedOverTheBridge.OrderBy(t => t), refused);
    }

    [Fact]
    public void Only_handshake_and_sign_in_are_public()
    {
        var publicTypes = TeamAccessMap.Rules.Where(r => r.Value.Kind == TeamAccessKind.Public).Select(r => r.Key).OrderBy(t => t);

        Assert.Equal(new[] { MessageTypes.HandshakeRequest, MessageTypes.SignInRequest }, publicTypes);
    }

    [Fact]
    public void Only_sign_out_account_and_password_change_are_allowed_while_a_change_is_due()
    {
        var allowed = TeamAccessMap.Rules.Where(r => r.Value.AllowedWhilePasswordChangeDue).Select(r => r.Key).OrderBy(t => t);

        Assert.Equal(new[] { MessageTypes.SignOutRequest, MessageTypes.AccountGetRequest, MessageTypes.PasswordChangeRequest }, allowed);
    }

    [Fact]
    public void Every_permission_a_row_names_is_a_known_permission()
    {
        var unknown = TeamAccessMap.Rules
            .SelectMany(r => r.Value.Permissions.Select(p => (r.Key, p)))
            .Where(x => !AkmlSql.Core.Team.TeamPermissions.IsKnown(x.p))
            .ToList();

        Assert.Empty(unknown);
    }

    [Fact]
    public void Every_permission_row_names_an_action_for_the_refusal_text()
    {
        var silent = TeamAccessMap.Rules
            .Where(r => r.Value.Kind == TeamAccessKind.Permission && string.IsNullOrWhiteSpace(r.Value.Action))
            .Select(r => r.Key)
            .ToList();

        Assert.Empty(silent);
    }

    private static Dictionary<int, string> RequestTypeNames() =>
        typeof(MessageTypes).GetFields(BindingFlags.Public | BindingFlags.Static)
            .Where(f => f.IsLiteral && f.FieldType == typeof(int))
            .Where(f => !IsReplyOrNotice(f.Name))
            .GroupBy(f => (int)f.GetRawConstantValue()!)
            .ToDictionary(g => g.Key, g => g.First().Name);

    private static bool IsReplyOrNotice(string name) =>
        name.EndsWith("Result", StringComparison.Ordinal)
        || name.EndsWith("Response", StringComparison.Ordinal)
        || name is "Pong" or "Error" or "SchemaRefreshComplete" or "AccountNotice" or "AnswerComing";

    private static string Describe(int type)
    {
        var name = typeof(MessageTypes).GetFields(BindingFlags.Public | BindingFlags.Static)
            .FirstOrDefault(f => f.IsLiteral && f.FieldType == typeof(int) && (int)f.GetRawConstantValue()! == type)?.Name;
        return $"{type} {name ?? "(unnamed)"}";
    }
}
