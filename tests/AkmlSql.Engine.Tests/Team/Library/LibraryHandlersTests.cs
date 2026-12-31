using AkmlSql.Core.Ipc;
using AkmlSql.Core.Ipc.Messages;
using AkmlSql.Core.Team;
using AkmlSql.Engine.Pairing;
using AkmlSql.Engine.Team;
using AkmlSql.Engine.Team.Sessions;
using AkmlSql.Engine.Tests.Pairing;
using AkmlSql.Engine.Tests.Team.Handlers;
using MessagePack;
using Xunit;

namespace AkmlSql.Engine.Tests.Team.Library;

/// <summary>
/// Spec 048 (T075, ipc-team.md §4.4): the <c>Library</c> (261) and <c>LibraryAction</c> (263) handlers. They act for the
/// signed-in user with Team mode on and for the owner otherwise (also over the named pipe), answer with the store's
/// statuses, are served by every composition and advertised as <c>library.v1</c>. Shared roots need folders.share and Team mode.
/// </summary>
[Collection(BridgeConnectionCollection.Name)]
public sealed class LibraryHandlersTests : IDisposable
{
    private readonly TeamEngineHarness _h = new();

    public void Dispose() => _h.Dispose();

    private LibraryResponse Read(TeamPrincipal? who, LibraryRequest request) =>
        _h.Send<LibraryRequest, LibraryResponse>(who, MessageTypes.LibraryRequest, request)!;

    private LibraryActionResponse Write(TeamPrincipal? who, LibraryActionRequest request) =>
        _h.Send<LibraryActionRequest, LibraryActionResponse>(who, MessageTypes.LibraryActionRequest, request)!;

    [Fact]
    public void Every_action_reaches_the_store_for_the_signed_in_user()
    {
        var (_, ana, _) = _h.SignedInUser("ana", BuiltInRoles.Developer);

        var root = Read(ana, new LibraryRequest { Action = LibraryReadActions.Tree }).Folders.Single();
        var folder = Write(ana, new LibraryActionRequest { Action = LibraryActions.CreateFolder, FolderId = root.Id, Name = "Sales" }).Folder!;
        var saved = Write(ana, new LibraryActionRequest { Action = LibraryActions.SaveAs, FolderId = folder.Id, Name = "Orders", SqlText = "SELECT 1;" }).Query!;
        Assert.Equal(LibraryStatuses.Conflict,
            Write(ana, new LibraryActionRequest { Action = LibraryActions.Save, QueryId = saved.Id, SqlText = "SELECT 2;", BaseVersion = 7 }).Status);
        Assert.True(Write(ana, new LibraryActionRequest { Action = LibraryActions.Save, QueryId = saved.Id, SqlText = "SELECT 2;", BaseVersion = 1 }).Ok);

        Assert.Equal("SELECT 2;", Read(ana, new LibraryRequest { Action = LibraryReadActions.Get, QueryId = saved.Id }).Query!.SqlText);
        Assert.Equal(2, Read(ana, new LibraryRequest { Action = LibraryReadActions.Versions, QueryId = saved.Id }).Versions.Length);
        Assert.Equal("SELECT 1;", Read(ana, new LibraryRequest { Action = LibraryReadActions.GetVersion, QueryId = saved.Id, Version = 1 }).Versions.Single().SqlText);
        Assert.Single(Read(ana, new LibraryRequest { Action = LibraryReadActions.Search, Text = "orders" }).Queries);
        Assert.True(Write(ana, new LibraryActionRequest { Action = LibraryActions.Delete, QueryId = saved.Id }).Ok);
        Assert.Single(Read(ana, new LibraryRequest { Action = LibraryReadActions.Deleted }).Queries);
        Assert.Equal("SELECT 2;", Read(ana, new LibraryRequest { Action = LibraryReadActions.GetDeleted, QueryId = saved.Id }).Query!.SqlText);
    }

    [Fact]
    public void Another_users_query_is_not_found_and_a_review_without_the_permission_is_refused()
    {
        var (_, ana, _) = _h.SignedInUser("ana", BuiltInRoles.Developer);
        var (_, ben, _) = _h.SignedInUser("ben", BuiltInRoles.Developer);
        var anas = Write(ana, new LibraryActionRequest { Action = LibraryActions.SaveAs, Name = "Mine", SqlText = "SELECT 'ana';" }).Query!;

        var get = Read(ben, new LibraryRequest { Action = LibraryReadActions.Get, QueryId = anas.Id });
        Assert.False(get.Ok);
        Assert.Null(get.Query);
        Assert.Equal(LibraryStatuses.NotFound, Write(ben, new LibraryActionRequest { Action = LibraryActions.Delete, QueryId = anas.Id }).Status);
        Assert.False(Read(ben, new LibraryRequest { Action = LibraryReadActions.Tree, ForUserId = ana.UserId }).Ok);
    }

    [Fact]
    public void An_administrator_reviews_read_only()
    {
        var (_, ana, _) = _h.SignedInUser("ana", BuiltInRoles.Developer);
        var anas = Write(ana, new LibraryActionRequest { Action = LibraryActions.SaveAs, Name = "Mine", SqlText = "SELECT 'ana';" }).Query!;

        var review = Read(_h.OwnerSession, new LibraryRequest { Action = LibraryReadActions.Get, ForUserId = ana.UserId, QueryId = anas.Id });

        Assert.Equal("SELECT 'ana';", review.Query!.SqlText);
        Assert.Equal(LibraryStatuses.NotFound, Write(_h.OwnerSession, new LibraryActionRequest { Action = LibraryActions.Delete, QueryId = anas.Id }).Status);
    }

    [Fact]
    public void A_developer_can_create_a_shared_root()
    {
        var (_, ana, _) = _h.SignedInUser("ana", BuiltInRoles.Developer);

        var reply = Write(ana, new LibraryActionRequest { Action = LibraryActions.CreateFolder, Name = "Team", Shared = true });

        Assert.True(reply.Ok, reply.Message);
        Assert.Equal(FolderKinds.Shared, reply.Folder!.Kind);
    }

    [Fact]
    public void With_team_mode_never_on_a_bridge_request_acts_for_the_owner()
    {
        using var h = new TeamEngineHarness(on: false);

        var saved = h.Send<LibraryActionRequest, LibraryActionResponse>(TeamPrincipal.Owner, MessageTypes.LibraryActionRequest,
            new LibraryActionRequest { Action = LibraryActions.SaveAs, Name = "Owner's", SqlText = "SELECT 1;" })!;
        var bare = h.Send<LibraryRequest, LibraryResponse>(null, MessageTypes.LibraryRequest, new LibraryRequest { Action = LibraryReadActions.Tree })!;

        Assert.True(saved.Ok, saved.Message);
        Assert.Contains(bare.Queries, q => q.Id == saved.Query!.Id);
        Assert.Equal(TeamStore.OwnerUserId, bare.Folders.Single().OwnerUserId);
    }

    [Fact]
    public async Task Over_the_named_pipe_the_library_is_the_owners()
    {
        using var kit = new TeamTestKit(webMode: false);
        var engine = EngineComposition.Build(team: kit.Services);

        var reply = await engine.Router.RouteAsync(new RpcMessage
        {
            MessageType = MessageTypes.LibraryActionRequest,
            RequestId = 1,
            Payload = MessagePackSerializer.Serialize(new LibraryActionRequest { Action = LibraryActions.SaveAs, Name = "From SSMS", SqlText = "SELECT 1;" }),
        }, engine.Context, CancellationToken.None);

        var response = MessagePackSerializer.Deserialize<LibraryActionResponse>(reply!.Payload!);
        Assert.True(response.Ok, response.Message);
        Assert.Equal(TeamStore.OwnerUserId, new AkmlSql.Engine.Team.Library.LibraryStore(kit.Store, AkmlSql.Engine.Team.Audit.NullAuditLog.Instance)
            .Tree(new AkmlSql.Engine.Team.Library.LibraryCaller(TeamStore.OwnerUserId, false), null).Folders.Single().OwnerUserId);
    }

    [Fact]
    public void Both_compositions_serve_and_advertise_the_library()
    {
        using var desktop = new TeamTestKit(webMode: false);
        var desktopEngine = EngineComposition.Build(team: desktop.Services);

        Assert.True(desktopEngine.Router.IsRegistered(MessageTypes.LibraryRequest));
        Assert.True(desktopEngine.Router.IsRegistered(MessageTypes.LibraryActionRequest));
        Assert.True(_h.Engine.Router.IsRegistered(MessageTypes.LibraryRequest));

        var desktopHandshake = Handshake(desktopEngine);
        Assert.Contains(Capabilities.LibraryV1, desktopHandshake.EngineCapabilities);
        Assert.DoesNotContain(Capabilities.TeamV1, desktopHandshake.EngineCapabilities);

        var (reply, _, _) = _h.SendAndInspect<HandshakeRequest, HandshakeResponse>(null, MessageTypes.HandshakeRequest,
            new HandshakeRequest { ProtocolVersionMin = 1, ProtocolVersionMax = 1 });
        Assert.Contains(Capabilities.LibraryV1, reply!.EngineCapabilities);
        Assert.Contains(Capabilities.TeamV1, reply.EngineCapabilities);
    }

    private static HandshakeResponse Handshake(EngineComposition engine)
    {
        using (BridgeConnection.Set("sock-desktop"))
        {
            var reply = engine.Router.RouteAsync(new RpcMessage
            {
                MessageType = MessageTypes.HandshakeRequest,
                RequestId = 1,
                Payload = MessagePackSerializer.Serialize(new HandshakeRequest { ProtocolVersionMin = 1, ProtocolVersionMax = 1 }),
            }, engine.Context, CancellationToken.None).GetAwaiter().GetResult();
            return MessagePackSerializer.Deserialize<HandshakeResponse>(reply!.Payload!);
        }
    }
}
