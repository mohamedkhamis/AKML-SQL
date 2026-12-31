using AkmlSql.Core.Ipc;
using AkmlSql.Core.Ipc.Messages;
using AkmlSql.Core.Team;
using AkmlSql.Engine.Pairing;
using AkmlSql.Engine.Team;
using AkmlSql.Engine.Team.Audit;
using AkmlSql.Engine.Team.Connections;
using AkmlSql.Engine.Team.Sessions;
using AkmlSql.Engine.Tests.Pairing;
using AkmlSql.Engine.Tests.Team.Connections;
using AkmlSql.Engine.Tests.Team.Handlers;
using MessagePack;
using Xunit;

namespace AkmlSql.Engine.Tests.Team;

/// <summary>
/// UI test 2026-12-29, LE-1: what an administrator does takes as long with 500 accounts as with 10. Each opening of the store costs
/// 10 ms and more (closing the last connection to it folds the WAL file in), so a request that opened it once per person took half a
/// minute, and the browser had given up by then. Counted here, not timed: the time depends on what else the computer does.
/// </summary>
[Collection(BridgeConnectionCollection.Name)]
public sealed class ManyAccountsTests
{
    private const string Secret = "Shared-Password-7d1f";

    /// <summary>How often each request opens the store, with this many people who hold the grant, are signed in and have a tab on the connection.</summary>
    private static Dictionary<string, int> OpensWith(int people)
    {
        using var h = new TeamEngineHarness(captureAudit: false);
        var shared = h.Team.Connections.Shared;
        string Connection(string name)
        {
            var dto = SharedConnectionStoreTests.Sales(name);
            dto.Server = "nowhere.invalid";
            return shared.Create(dto, Secret).Connection!.Id;
        }
        string sales = Connection("Sales"), stock = Connection("Stock");
        var role = h.Kit.AddRole("Department", TeamPermissions.RunRead);
        var grants = new[] { new ConnectionGrantDto { PrincipalType = PrincipalTypes.Role, PrincipalId = role, Level = GrantLevels.Read } };
        foreach (var id in new[] { sales, stock }) Assert.True(shared.SetGrants(id, grants).Ok);

        var signedIn = Enumerable.Range(0, people).Select(i =>
        {
            var user = h.Kit.AddUser($"person{i:000}", role);
            return new TeamPrincipal(user, h.Team.Sessions.Create(user, null, null).SessionId);
        }).ToArray();
        void OpenTabs(string connection, string tab)
        {
            foreach (var p in signedIn)
                h.SendRaw(p, MessageTypes.ConnectionChanged, new ConnectionInfo { SessionId = tab + p.UserId, SharedConnectionId = connection });
        }
        OpenTabs(sales, "a");
        OpenTabs(stock, "b");
        int TabsOn(string connection) => h.Engine.Context.Sessions.AllSessionsForEngine().Count(s => s.IsConnected && s.SharedConnectionId == connection);
        Assert.Equal(people, TabsOn(sales));

        var audit = Assert.IsType<AuditLog>(h.Team.Audit);
        var opens = new Dictionary<string, int>();
        void Count(string what, Func<bool> act)
        {
            var (store, log) = (h.Team.Store.Opens, audit.Opens);
            Assert.True(act(), what);
            opens[what] = h.Team.Store.Opens - store;
            opens[what + ", the audit log"] = audit.Opens - log;
        }
        SharedConnectionAdminResponse Admin(SharedConnectionAdminRequest request) =>
            h.Send<SharedConnectionAdminRequest, SharedConnectionAdminResponse>(h.OwnerSession, MessageTypes.SharedConnectionAdminRequest, request)!;

        Count("accounts listed", () => h.Send<UserAdminRequest, UserAdminResponse>(h.OwnerSession, MessageTypes.UserAdminRequest,
            new UserAdminRequest { Action = UserAdminActions.List })!.Users.Length >= people);
        Count("role changed", () => h.Send<RoleAdminRequest, RoleAdminResponse>(h.OwnerSession, MessageTypes.RoleAdminRequest, new RoleAdminRequest
        {
            Action = RoleAdminActions.Update, RoleId = role,
            Role = new RoleDto { Id = role, Name = "Department", Permissions = new[] { TeamPermissions.RunRead, TeamPermissions.RunData }, RowVersion = 1 },
        })!.Ok);
        var renamed = shared.Get(sales)!.ToDto();
        renamed.Name = "Sales (production)";
        Count("connection renamed", () => Admin(new() { Action = SharedConnectionAdminActions.Update, Connection = renamed }).Ok);
        Assert.Equal(people, TabsOn(sales));
        Count("grants taken away", () => Admin(new() { Action = SharedConnectionAdminActions.SetGrants, ConnectionId = sales }).Ok);
        Assert.Equal(0, TabsOn(sales));
        Assert.Equal(people, TabsOn(stock));
        Count("connection deleted", () => Admin(new() { Action = SharedConnectionAdminActions.Delete, ConnectionId = stock }).Ok);
        Assert.Equal(0, TabsOn(stock));
        Count("Team mode turned off", () => h.Team.Mode.DisableAsync(new(TeamStore.OwnerUserId, true, TeamDisableRequest.ConfirmText)).GetAwaiter().GetResult().Ok);
        h.Team.Mode.LastClearing.GetAwaiter().GetResult();
        var ended = audit.Search(new AuditSearchRequest { Events = new[] { AuditEvents.SessionEnded }, Limit = 1000 }).Entries;
        Assert.All(signedIn, p => Assert.Contains("team_off",
            Assert.Single(ended, e => e.UserId == p.UserId && e.Target == "session:" + p.SessionId && e.Username.StartsWith("person")).Details));
        return opens;
    }

    [Fact]
    public void What_an_administrator_does_opens_the_store_as_often_with_many_people_as_with_few()
    {
        var few = OpensWith(3);
        // On a busy computer a timer of the engine can open the store in between. Once per person would be 27 times more.
        Assert.All(OpensWith(30), many => Assert.InRange(many.Value, 0, few[many.Key] + 5));
    }

    /// <summary>The people who are told are the ones the old rule named, account by account: who has a level on the connection.</summary>
    [Fact]
    public void The_holders_of_a_connection_are_those_who_have_a_level_on_it()
    {
        using var kit = new TeamTestKit();
        var shared = kit.Services.Connections.Shared;
        string Connection(string name) => shared.Create(SharedConnectionStoreTests.Sales(name), Secret).Connection!.Id;
        string sales = Connection("Sales"), other = Connection("Other"), unused = Connection("Unused");
        var team = kit.AddRole("Team", TeamPermissions.RunRead);
        var second = kit.AddRole("Second", TeamPermissions.RunRead);
        var elsewhere = kit.AddRole("Elsewhere", TeamPermissions.RunRead);

        var ids = new Dictionary<string, string>
        {
            ["by user"] = kit.AddUser("a"),
            ["by role"] = kit.AddUser("b", team),
            ["by both, twice"] = kit.AddUser("c", team, second),
            ["by role, no grant for the other role"] = kit.AddUser("d", elsewhere, second),
            ["disabled, by user"] = kit.AddUser("e"),
            ["disabled, by role"] = kit.AddUser("f", team),
            ["deleted, by user"] = kit.AddUser("g"),
            ["deleted, by role"] = kit.AddUser("h", team),
            ["no roles, no grant"] = kit.AddUser("i"),
            ["another role"] = kit.AddUser("j", elsewhere),
            ["another connection"] = kit.AddUser("k"),
            ["a role named like the user"] = kit.AddUser("l"),
        };
        foreach (var (who, id) in ids)
            if (who.StartsWith("disabled") || who.StartsWith("deleted")) kit.Exec("UPDATE users SET status = $s WHERE id = $id", ("$s", who.Split(',')[0]), ("$id", id));
        // Straight into the table: a deleted account's rows and a grant with the id of the other kind are no longer written by the stores.
        void Grant(string connection, string type, string principal, string level = GrantLevels.Read) =>
            kit.Exec("INSERT INTO connection_grants (connection_id, principal_type, principal_id, level) VALUES ($c, $t, $p, $l)",
                ("$c", connection), ("$t", type), ("$p", principal), ("$l", level));
        foreach (var who in new[] { "by user", "by both, twice", "disabled, by user", "deleted, by user" }) Grant(sales, PrincipalTypes.User, ids[who], GrantLevels.Full);
        Grant(sales, PrincipalTypes.Role, team);
        Grant(sales, PrincipalTypes.Role, second);
        Grant(sales, PrincipalTypes.Role, ids["a role named like the user"]);
        Grant(sales, PrincipalTypes.User, elsewhere);
        Grant(other, PrincipalTypes.User, ids["another connection"]);

        string[] OldRule(string connection) => kit.Services.Accounts.List(includeDeleted: false)
            .Where(u => shared.LevelsFor(u.Id).ContainsKey(connection)).Select(u => u.Id).Order(StringComparer.Ordinal).ToArray();
        foreach (var connection in new[] { sales, other, unused, "no-such-connection" })
            Assert.Equal(OldRule(connection), shared.HoldersOf(connection).Order(StringComparer.Ordinal).ToArray());

        Assert.Equal(new[] { "by both, twice", "by role", "by role, no grant for the other role", "by user", "disabled, by role", "disabled, by user" },
            shared.HoldersOf(sales).Select(id => ids.Single(p => p.Value == id).Key).Order(StringComparer.Ordinal).ToArray());
    }

    /// <summary>Through the request: everyone who had it or has it now is told, once, and nobody else.</summary>
    [Fact]
    public void A_change_of_the_grants_tells_who_had_it_and_who_has_it()
    {
        using var h = new TeamEngineHarness();
        var sales = h.Team.Connections.Shared.Create(SharedConnectionStoreTests.Sales(), Secret).Connection!.Id;
        var role = h.Kit.AddRole("Department", TeamPermissions.RunRead);
        var people = new[] { "had", "has", "keeps", "never" }.ToDictionary(n => n, n => h.SignedInUser(n, n is "had" or "keeps" ? role : BuiltInRoles.Analyst).Principal);
        ConnectionGrantDto Grant(string type, string id) => new() { PrincipalType = type, PrincipalId = id, Level = GrantLevels.Read };
        SharedConnectionAdminResponse Admin(string action, params ConnectionGrantDto[] grants) =>
            h.Send<SharedConnectionAdminRequest, SharedConnectionAdminResponse>(h.OwnerSession, MessageTypes.SharedConnectionAdminRequest,
                new SharedConnectionAdminRequest { Action = action, ConnectionId = sales, Grants = grants })!;
        Assert.True(Admin(SharedConnectionAdminActions.SetGrants, Grant(PrincipalTypes.Role, role)).Ok);

        string[] Told(Action act)
        {
            var told = new List<string>();
            void Within(IEnumerable<KeyValuePair<string, TeamPrincipal>> rest)
            {
                if (!rest.Any()) { act(); return; }
                var (name, principal) = rest.First();
                using (BridgeConnection.Set("sock-" + name))
                {
                    BridgeConnection.SetPrincipal(principal);
                    BridgeConnection.SetNotifier(m =>
                    {
                        if (MessagePackSerializer.Deserialize<AccountNoticeMessage>(m.Payload!).Kind == AccountNoticeKinds.PermissionsChanged) lock (told) told.Add(name);
                        return Task.CompletedTask;
                    });
                    Within(rest.Skip(1));
                }
            }
            Within(people);
            return told.Order(StringComparer.Ordinal).ToArray();
        }

        Assert.Equal(new[] { "had", "has", "keeps" }, Told(() => Assert.True(Admin(SharedConnectionAdminActions.SetGrants,
            Grant(PrincipalTypes.User, people["has"].UserId), Grant(PrincipalTypes.User, people["keeps"].UserId)).Ok)));
        Assert.Equal(new[] { "has", "keeps" }, Told(() => Assert.True(Admin(SharedConnectionAdminActions.Delete).Ok)));
    }
}
