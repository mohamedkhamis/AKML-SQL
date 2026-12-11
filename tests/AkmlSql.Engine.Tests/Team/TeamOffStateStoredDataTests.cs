using AkmlSql.Core.Ipc;
using AkmlSql.Core.Ipc.Messages;
using AkmlSql.Core.Team;
using AkmlSql.Engine.Server;
using AkmlSql.Engine.Team;
using AkmlSql.Engine.Team.Connections;
using AkmlSql.Engine.Team.Library;
using AkmlSql.Engine.Team.Sessions;
using AkmlSql.Engine.Tests.Pairing;
using AkmlSql.Engine.Tests.Team.Connections;
using AkmlSql.Engine.Tests.Team.Handlers;
using Xunit;

namespace AkmlSql.Engine.Tests.Team;

/// <summary>
/// Spec 048 (contracts/authorization.md, introduction and §7; FR-033; review R01): the same question as
/// <see cref="TeamOffStateAccessTests"/>, for the requests that stay served while Team mode is off. The classic browser is
/// bound to the owner, and the store still holds the owner's Administrator role, every shared connection's password and
/// everybody's saved queries. A classic request that names Team data gets none of it: a shared connection's id opens
/// nothing with its stored password, and the library answers with the owner's own private queries only.
/// <para>What holds it: <c>TeamConnections.SignedInUser</c> and the library's <c>VisibleWhere</c> / <c>AccessFor</c> ask
/// whether Team mode is on; without those checks both tests fail (seen in the review of group a1, 2026-12-03).</para>
/// </summary>
[Collection(BridgeConnectionCollection.Name)]
public sealed class TeamOffStateStoredDataTests : IDisposable
{
    private const string Secret = "Shared-Password-7d1f";

    private readonly TeamEngineHarness _h = new(on: true, captureAudit: false);
    private readonly List<string> _opened = new();
    private readonly string _sales;
    private readonly string _anaId;
    private readonly string _anasQuery;
    private readonly string _sharedRoot;
    private readonly string _sharedQuery;
    private readonly string _ownersQuery;

    public TeamOffStateStoredDataTests()
    {
        // Team mode in use: a shared connection the owner holds in full, another user's private query and a shared folder.
        var dto = SharedConnectionStoreTests.Sales();
        dto.Server = "nowhere.invalid";
        _sales = Connections.Shared.Create(dto, Secret).Connection!.Id;
        Connections.Shared.SetGrants(_sales, new[]
        {
            new ConnectionGrantDto { PrincipalType = PrincipalTypes.User, PrincipalId = TeamStore.OwnerUserId, Level = GrantLevels.Full },
        });
        Connections.Resolver.Probe = (connectionString, _, _, _) =>
        {
            _opened.Add(connectionString);
            return Task.FromResult(new ConnectionProbe("SQL Server 16.0", false));
        };
        Connections.Resolver.ListDatabases = (connectionString, _, _) =>
        {
            _opened.Add(connectionString);
            return Task.FromResult(new List<string> { "Sales", "SalesArchive" });
        };

        var (anaId, ana, _) = _h.SignedInUser("ana", BuiltInRoles.Developer);
        _anaId = anaId;
        _anasQuery = Write(ana, new LibraryActionRequest { Action = LibraryActions.SaveAs, Name = "Private of ana", SqlText = "SELECT 'ana needle';" }).Query!.Id;
        _sharedRoot = Write(ana, new LibraryActionRequest { Action = LibraryActions.CreateFolder, Name = "Team reports", Shared = true }).Folder!.Id;
        _sharedQuery = Write(ana, new LibraryActionRequest
        {
            Action = LibraryActions.SaveAs, FolderId = _sharedRoot, Name = "Shared report", SqlText = "SELECT 'team needle';",
        }).Query!.Id;
        _ownersQuery = Write(_h.OwnerSession, new LibraryActionRequest { Action = LibraryActions.SaveAs, Name = "Private of the owner", SqlText = "SELECT 'owner';" }).Query!.Id;

        // With Team mode on the owner, an administrator, reaches all of it.
        Assert.True(Read(_h.OwnerSession, new LibraryRequest { Action = LibraryReadActions.Get, QueryId = _sharedQuery }).Ok);
        Assert.True(Read(_h.OwnerSession, new LibraryRequest { Action = LibraryReadActions.Get, ForUserId = _anaId, QueryId = _anasQuery }).Ok);
        Assert.True(_h.Send<TestSqlConnectionRequest, TestSqlConnectionResponse>(_h.OwnerSession, MessageTypes.TestSqlConnection,
            new TestSqlConnectionRequest { SharedConnectionId = _sales })!.Ok);
        Assert.Contains(_opened, connectionString => connectionString.Contains(Secret, StringComparison.Ordinal));
        _opened.Clear();

        var off = _h.Team.Mode.DisableAsync(new TeamDisableArgs(TeamStore.OwnerUserId, true, TeamDisableRequest.ConfirmText)).GetAwaiter().GetResult();
        Assert.True(off.Ok, off.Message);
        _h.Team.Mode.LastClearing.GetAwaiter().GetResult();
        Assert.Equal(TeamStates.Off, _h.Team.Mode.State);
    }

    public void Dispose() => _h.Dispose();

    private TeamConnections Connections => _h.Team.Connections;

    private LibraryResponse Read(TeamPrincipal? who, LibraryRequest request) =>
        _h.Send<LibraryRequest, LibraryResponse>(who, MessageTypes.LibraryRequest, request)!;

    private LibraryActionResponse Write(TeamPrincipal? who, LibraryActionRequest request) =>
        _h.Send<LibraryActionRequest, LibraryActionResponse>(who, MessageTypes.LibraryActionRequest, request)!;

    private SessionState? Session(string id) => _h.Engine.Context.Sessions.AllSessionsForEngine().FirstOrDefault(s => s.SessionId == id);

    /// <summary>A browser before its handshake, the owner a classic handshake binds, and a connection that has not closed yet.</summary>
    private IEnumerable<(string Who, TeamPrincipal? Principal)> Callers() => new (string, TeamPrincipal?)[]
    {
        ("no principal", null), ("the classic owner", TeamPrincipal.Owner), ("the owner's ended session", _h.OwnerSession),
    };

    [Fact]
    public void A_shared_connection_id_opens_nothing_with_its_stored_password()
    {
        var tab = 0;
        foreach (var (who, principal) in Callers())
        {
            var sessionId = "off-tab-" + ++tab;
            if (principal is { SessionId: not null })
            {
                // A connection that still carries a Team sign-in after the turn-off is refused and closed (review R06).
                var refused = Assert.Throws<TeamEngineHarness.RefusedException>(() => _h.Send<TestSqlConnectionRequest, TestSqlConnectionResponse>(principal,
                    MessageTypes.TestSqlConnection, new TestSqlConnectionRequest { SharedConnectionId = _sales }));
                Assert.Contains("session has ended", refused.Message, StringComparison.OrdinalIgnoreCase);
                continue;
            }

            var test = _h.Send<TestSqlConnectionRequest, TestSqlConnectionResponse>(principal, MessageTypes.TestSqlConnection,
                new TestSqlConnectionRequest { SharedConnectionId = _sales })!;
            var list = _h.Send<ListDatabasesRequest, ListDatabasesResponse>(principal, MessageTypes.ListDatabases,
                new ListDatabasesRequest { SharedConnectionId = _sales })!;
            // The page of Team mode sends the id and a string without a password; the classic path takes the string as it is.
            _h.SendRaw(principal, MessageTypes.ConnectionChanged, new ConnectionInfo
            {
                SessionId = sessionId, SharedConnectionId = _sales, DatabaseName = "Sales",
                ConnectionString = "Server=nowhere.invalid;User ID=reporting;Encrypt=true",
            });

            Assert.False(test.Ok, $"{who}: the test of a shared connection was served");
            Assert.False(list.Ok, $"{who}: the database list of a shared connection was served");
            // Whatever the classic path made of the browser's own string, it is not the shared connection.
            var session = Session(sessionId);
            Assert.DoesNotContain(Secret, session?.ConnectionString ?? string.Empty, StringComparison.Ordinal);
            Assert.Null(session?.SharedConnectionId);
            Assert.Null(session?.GrantLevel);
        }
        Assert.Empty(_opened);
    }

    [Fact]
    public void The_library_answers_with_the_owners_private_queries_only()
    {
        foreach (var (who, principal) in Callers().Take(2))
        {
            var tree = Read(principal, new LibraryRequest { Action = LibraryReadActions.Tree });
            Assert.True(tree.Ok, $"{who}: {tree.Message}");
            Assert.Contains(tree.Queries, q => q.Id == _ownersQuery);
            Assert.DoesNotContain(tree.Folders, f => f.Id == _sharedRoot || f.Kind == FolderKinds.Shared);
            Assert.DoesNotContain(tree.Queries, q => q.Id == _anasQuery || q.Id == _sharedQuery);

            foreach (var forUser in new[] { null, _anaId })
            {
                foreach (var id in new[] { _anasQuery, _sharedQuery })
                {
                    foreach (var action in new[] { LibraryReadActions.Get, LibraryReadActions.Versions, LibraryReadActions.GetVersion })
                    {
                        var read = Read(principal, new LibraryRequest { Action = action, ForUserId = forUser, QueryId = id, Version = 1 });

                        Assert.False(read.Ok, $"{who}: {action} of {id} for {forUser ?? "nobody"} was served");
                        Assert.Null(read.Query);
                        Assert.Empty(read.Versions);
                    }
                }

                foreach (var text in new[] { "needle", "ana", "Shared report" })
                {
                    var found = Read(principal, new LibraryRequest { Action = LibraryReadActions.Search, ForUserId = forUser, Text = text, Limit = 50 });
                    Assert.DoesNotContain(found.Queries, q => q.Id == _anasQuery || q.Id == _sharedQuery);
                }
            }

            var review = Read(principal, new LibraryRequest { Action = LibraryReadActions.Tree, ForUserId = _anaId });
            Assert.False(review.Ok, $"{who}: another user's library was listed");
            Assert.Empty(review.Queries);

            foreach (var id in new[] { _anasQuery, _sharedQuery })
            {
                Assert.False(Write(principal, new LibraryActionRequest { Action = LibraryActions.Save, QueryId = id, SqlText = "SELECT 'taken';", BaseVersion = 1, Force = true }).Ok,
                    $"{who}: {id} was saved");
                Assert.False(Write(principal, new LibraryActionRequest { Action = LibraryActions.Delete, QueryId = id }).Ok, $"{who}: {id} was deleted");
            }
            Assert.False(Write(principal, new LibraryActionRequest { Action = LibraryActions.SaveAs, FolderId = _sharedRoot, Name = "Planted", SqlText = "SELECT 1;" }).Ok,
                $"{who}: a query was saved into a shared folder");
        }

        // Back in Team mode everything is as its owners left it.
        _h.Kit.SetState(TeamStates.On);
        var ana = new LibraryCaller(_anaId, CanReview: false);
        Assert.Equal("SELECT 'ana needle';", _h.Team.Library.Get(ana, null, _anasQuery).Query!.SqlText);
        Assert.Equal("SELECT 'team needle';", _h.Team.Library.Get(ana, null, _sharedQuery).Query!.SqlText);
        Assert.Equal(new[] { _sharedQuery }, _h.Team.Library.Tree(ana, null).Queries.Where(q => q.FolderId == _sharedRoot).Select(q => q.Id));
    }
}
