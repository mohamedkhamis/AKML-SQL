using AkmlSql.Core.Ipc;
using AkmlSql.Core.Ipc.Messages;
using AkmlSql.Core.Team;
using AkmlSql.Engine.Team.Audit;
using AkmlSql.Engine.Team.Connections;
using AkmlSql.Engine.Team.Sessions;
using AkmlSql.Engine.Tests.Pairing;
using AkmlSql.Engine.Tests.Team.Connections;
using Xunit;

namespace AkmlSql.Engine.Tests.Team.Handlers;

/// <summary>
/// UI test 2026-12-29, AD-8: "Who can use it" and "Who has access" save the whole list, so a dialog that was open while someone
/// else took a person's access away gave it back. The list now carries its version; a change made from an older one is refused
/// and changes nothing. A page that names no version (one from before the key) is served as before.
/// </summary>
[Collection(BridgeConnectionCollection.Name)]
public sealed class GrantsVersionTests : IDisposable
{
    private readonly TeamEngineHarness _h = new();
    private readonly string _sales;
    private readonly string _amal;
    private readonly string _rami;
    private readonly TeamPrincipal _amalPrincipal;
    private readonly TeamPrincipal _admin2;

    public GrantsVersionTests()
    {
        var dto = SharedConnectionStoreTests.Sales();
        dto.Server = "nowhere.invalid";
        _sales = _h.Team.Connections.Shared.Create(dto, "Shared-Password-7d1f").Connection!.Id;
        (_amal, _amalPrincipal, _) = _h.SignedInUser("amal", BuiltInRoles.Analyst);
        _rami = _h.SignedInUser("rami", BuiltInRoles.Analyst).UserId;
        _admin2 = _h.SignedInUser("admin2", BuiltInRoles.Administrator).Principal;
    }

    public void Dispose() => _h.Dispose();

    private static ConnectionGrantDto User(string id, string level = GrantLevels.Read) => new() { PrincipalType = PrincipalTypes.User, PrincipalId = id, Level = level };

    private static ConnectionGrantDto Role(string id) => new() { PrincipalType = PrincipalTypes.Role, PrincipalId = id, Level = GrantLevels.Read };

    private SharedConnectionAdminResponse Send(TeamPrincipal me, string action, string? version = null, params ConnectionGrantDto[] grants) =>
        _h.Send<SharedConnectionAdminRequest, SharedConnectionAdminResponse>(me, MessageTypes.SharedConnectionAdminRequest,
            new SharedConnectionAdminRequest { Action = action, ConnectionId = _sales, Grants = grants, GrantsVersion = version })!;

    private SharedConnectionAdminResponse Read(TeamPrincipal me) => Send(me, SharedConnectionAdminActions.GetGrants);

    private SharedConnectionAdminResponse Save(TeamPrincipal me, string? version, params ConnectionGrantDto[] grants) =>
        Send(me, SharedConnectionAdminActions.SetGrants, version, grants);

    private string[] Stored() => _h.Team.Connections.Shared.Grants(_sales).Select(g => g.PrincipalId + ":" + g.Level).Order().ToArray();

    [Fact]
    public void A_change_made_from_an_older_list_is_refused_and_gives_no_access_back()
    {
        Save(_h.OwnerSession, null, User(_amal), Role(BuiltInRoles.Developer));
        var opened = Read(_admin2);
        Assert.False(string.IsNullOrEmpty(opened.GrantsVersion));

        Assert.True(Save(_h.OwnerSession, Read(_h.OwnerSession).GrantsVersion, Role(BuiltInRoles.Developer)).Ok);   // amal's goes
        var refused = Save(_admin2, opened.GrantsVersion, User(_amal), Role(BuiltInRoles.Developer), User(_rami));

        Assert.False(refused.Ok);
        Assert.True(refused.Conflict);
        Assert.Contains("nothing was saved", refused.Message);
        Assert.Equal(new[] { BuiltInRoles.Developer + ":read" }, Stored());
        var audited = _h.Audit.Entries.Last(e => e.Event == AuditEvents.ConnectionGrantsChanged);
        Assert.Equal(AuditOutcomes.Refused, audited.Outcome);
    }

    [Fact]
    public void After_reading_again_the_change_is_saved_and_the_answer_carries_the_new_version()
    {
        var first = Save(_h.OwnerSession, Read(_h.OwnerSession).GrantsVersion, User(_amal));
        Assert.True(first.Ok, first.Message);

        Assert.Equal(first.GrantsVersion, Read(_admin2).GrantsVersion);
        Assert.Equal(first.GrantsVersion, Send(_admin2, SharedConnectionAdminActions.Get).GrantsVersion);
        var second = Save(_admin2, first.GrantsVersion, User(_amal), User(_rami));

        Assert.True(second.Ok, second.Message);
        Assert.NotEqual(first.GrantsVersion, second.GrantsVersion);
        Assert.Equal(2, Stored().Length);
    }

    [Fact]
    public void A_changed_level_alone_is_a_change()
    {
        Save(_h.OwnerSession, null, User(_amal, GrantLevels.Full));
        var opened = Read(_admin2);
        Save(_h.OwnerSession, opened.GrantsVersion, User(_amal, GrantLevels.Read));

        Assert.True(Save(_admin2, opened.GrantsVersion, User(_amal, GrantLevels.Full), User(_rami)).Conflict);
        Assert.Equal(new[] { _amal + ":read" }, Stored());
    }

    [Fact]
    public void A_role_deleted_meanwhile_counts_as_a_change()
    {
        var role = _h.Kit.AddRole("Night shift", TeamPermissions.RunRead);
        Save(_h.OwnerSession, null, Role(role), User(_amal));
        var opened = Read(_admin2);
        Assert.True(_h.Team.Roles.Delete(role).Ok);

        Assert.True(Save(_admin2, opened.GrantsVersion, Role(role), User(_amal), User(_rami)).Conflict);
    }

    /// <summary>The answer to a save was lost with the link and the same save is pressed again: that is not someone else's change.</summary>
    [Fact]
    public void The_same_save_sent_twice_succeeds_twice()
    {
        var version = Read(_h.OwnerSession).GrantsVersion;

        Assert.True(Save(_h.OwnerSession, version, User(_amal), User(_rami)).Ok);
        Assert.True(Save(_h.OwnerSession, version, User(_rami), User(_amal)).Ok);

        Assert.Equal(2, Stored().Length);
    }

    [Fact]
    public void A_page_that_sends_no_version_replaces_the_list_as_before()
    {
        Save(_h.OwnerSession, null, User(_amal));

        Assert.True(Save(_admin2, null, User(_rami)).Ok);

        Assert.Equal(new[] { _rami + ":read" }, Stored());
    }

    [Fact]
    public void A_refused_change_disconnects_nobody_and_a_saved_one_leaves_the_connections_own_version()
    {
        Save(_h.OwnerSession, null, User(_amal));
        var row = _h.Team.Connections.Shared.Get(_sales)!.RowVersion;
        _h.SendRaw(_amalPrincipal, MessageTypes.ConnectionChanged, new ConnectionInfo { SessionId = "amal-tab", SharedConnectionId = _sales });
        var session = _h.Engine.Context.Sessions.AllSessionsForEngine().Single(s => s.SessionId == "amal-tab");
        Assert.True(session.IsConnected);

        Assert.True(Save(_admin2, "an older version", User(_rami)).Conflict);
        Assert.True(session.IsConnected);

        Assert.True(Save(_admin2, Read(_admin2).GrantsVersion, User(_amal), User(_rami)).Ok);
        Assert.True(session.IsConnected);                                               // an added person cuts nobody off
        Assert.Equal(row, _h.Team.Connections.Shared.Get(_sales)!.RowVersion);          // an editor open meanwhile still saves
    }

    // ── folders: the same dialog over FolderGrants ───────────────────────────────────────────────────────

    private FolderGrantsResponse Folder(TeamPrincipal me, string id, string action, string? version = null, params FolderGrantDto[] grants) =>
        _h.Send<FolderGrantsRequest, FolderGrantsResponse>(me, MessageTypes.FolderGrantsRequest,
            new FolderGrantsRequest { Action = action, FolderId = id, Grants = grants, GrantsVersion = version })!;

    [Fact]
    public void A_change_of_a_folders_access_made_from_an_older_list_is_refused_too()
    {
        var id = _h.Send<LibraryActionRequest, LibraryActionResponse>(_h.OwnerSession, MessageTypes.LibraryActionRequest,
            new LibraryActionRequest { Action = LibraryActions.CreateFolder, Shared = true, Name = "Payroll" })!.Folder!.Id;
        var amal = new FolderGrantDto { PrincipalType = PrincipalTypes.User, PrincipalId = _amal, Access = FolderAccessLevels.View };
        var rami = new FolderGrantDto { PrincipalType = PrincipalTypes.User, PrincipalId = _rami, Access = FolderAccessLevels.View };
        Assert.True(Folder(_h.OwnerSession, id, "set", null, amal).Ok);
        var opened = Folder(_admin2, id, "get");
        Assert.False(string.IsNullOrEmpty(opened.GrantsVersion));
        Assert.True(Folder(_h.OwnerSession, id, "set", opened.GrantsVersion).Ok);        // amal's access goes

        var refused = Folder(_admin2, id, "set", opened.GrantsVersion, amal, rami);

        Assert.False(refused.Ok);
        Assert.True(refused.Conflict);
        Assert.Contains("nothing was saved", refused.Message);
        var now = Folder(_admin2, id, "get");
        Assert.Empty(now.Grants);
        var saved = Folder(_admin2, id, "set", now.GrantsVersion, rami);
        Assert.True(saved.Ok, saved.Message);
        Assert.True(Folder(_admin2, id, "set", now.GrantsVersion, rami).Ok);             // the same save again
        Assert.Equal(saved.GrantsVersion, Folder(_h.OwnerSession, id, "get").GrantsVersion);
        Assert.True(Folder(_h.OwnerSession, id, "set", null).Ok);                        // an older page
    }
}
