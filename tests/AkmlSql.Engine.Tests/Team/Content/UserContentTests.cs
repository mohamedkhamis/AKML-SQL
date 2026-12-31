using AkmlSql.Core.Ipc;
using AkmlSql.Core.Ipc.Messages;
using AkmlSql.Core.Team;
using AkmlSql.Engine.Pairing;
using AkmlSql.Engine.Snippets;
using AkmlSql.Engine.Team.Sessions;
using AkmlSql.Engine.Tests.Pairing;
using AkmlSql.Engine.Tests.Team.Handlers;
using AkmlSql.Formatting.Profiles;
using Xunit;

namespace AkmlSql.Engine.Tests.Team.Content;

[Collection(BridgeConnectionCollection.Name)]
public sealed class UserContentTests : IDisposable
{
    private readonly TeamEngineHarness _h = new();
    public void Dispose() => _h.Dispose();
    internal static string Style(string name) { var p = new FormattingProfile(); p.Metadata.Name = name; return ProfileSerializer.Serialize(p); }
    internal static string Snippet(string id, string shortcode) => System.Text.Json.JsonSerializer.Serialize(new {
        metadata = new { id, shortcode, name = "Mine " + shortcode, title = "Mine " + shortcode, dialect = "sqlserver", context = new[] { "any" } }, body = new[] { "SELECT '" + id + "';" } });

    [Fact]
    public void A_classic_handler_can_still_save_a_private_override_of_a_built_in()
    {
        var root = Path.Combine(_h.Kit.Folder, "classic-override");
        var builtIn = Directory.CreateDirectory(Path.Combine(root, "built-in")).FullName;
        File.WriteAllText(Path.Combine(builtIn, "builtin.akmlsnippet"), Snippet("builtin", "builtin048"));
        var handler = new SnippetRequestHandler(Path.Combine(root, "personal"), builtIn);
        Assert.True(handler.HandleSave(new() { SnippetJson = Snippet("builtin", "builtin048") }).Success);
        Assert.True(File.Exists(Path.Combine(root, "personal", "builtin048.akmlsnippet")));
    }

    [Fact]
    public void A_classic_handler_keeps_the_existing_shared_folder_delete_behavior()
    {
        var root = Path.Combine(_h.Kit.Folder, "classic-delete");
        var shared = Directory.CreateDirectory(Path.Combine(root, "team")).FullName;
        var file = Path.Combine(shared, "shared.akmlsnippet");
        File.WriteAllText(file, Snippet("classic-shared", "classic048"));
        var handler = new SnippetRequestHandler(Path.Combine(root, "personal"), Path.Combine(root, "built-in"), shared);
        Assert.True(handler.HandleDelete(new() { SnippetId = "classic-shared" }).Success);
        Assert.False(File.Exists(file));
    }
    [Fact]
    public void Real_profile_and_snippet_handlers_write_only_the_callers_folder_and_keep_built_ins()
    {
        var (a, ana, _) = _h.SignedInUser("ana", BuiltInRoles.Developer);
        var (b, ben, _) = _h.SignedInUser("ben", BuiltInRoles.Developer);
        var name = "Private " + Guid.NewGuid().ToString("N");
        Assert.True(_h.Send<ProfileSaveRequest,ProfileSaveResponse>(ana, MessageTypes.ProfileSave,
            new() { Name = name, ProfileJson = Style(name), CreateOnly = true })!.Success);
        Assert.True(_h.Send<SnippetSaveRequest,SnippetSaveResponse>(ana, MessageTypes.SnippetSave,
            new() { SnippetJson = Snippet("s1", "test_" + a), IsNew = true })!.Success);
        Assert.Contains(_h.Send<ProfileListRequest,ProfileListResponse>(ana, MessageTypes.ProfileList, new())!.Profiles, p => p.Name == name);
        Assert.DoesNotContain(_h.Send<ProfileListRequest,ProfileListResponse>(ben, MessageTypes.ProfileList, new())!.Profiles, p => p.Name == name);
        Assert.Contains(_h.Send<ProfileListRequest,ProfileListResponse>(ben, MessageTypes.ProfileList, new())!.Profiles, p => p.IsBuiltIn);
        Assert.Contains(_h.Send<SnippetListRequest,SnippetListResponse>(ana, MessageTypes.SnippetList, new())!.Snippets, s => s.Id == "s1");
        Assert.DoesNotContain(_h.Send<SnippetListRequest,SnippetListResponse>(ben, MessageTypes.SnippetList, new())!.Snippets, s => s.Id == "s1");
        Assert.True(Directory.Exists(Path.Combine(_h.Kit.Location.UsersFolder, a, "styles")));
        Assert.True(Directory.Exists(Path.Combine(_h.Kit.Location.UsersFolder, a, "snippets")));
        Assert.False(Directory.Exists(Path.Combine(_h.Kit.Location.UsersFolder, b, "styles")));
        Assert.True(_h.Send<UserAdminRequest,UserAdminResponse>(_h.OwnerSession, MessageTypes.UserAdminRequest,
            new() { Action = UserAdminActions.Delete, UserId = a, DeletePrivateQueries = true })!.Ok);
        Assert.False(Directory.Exists(Path.Combine(_h.Kit.Location.UsersFolder, a)));
    }
    [Fact]
    public void Activated_but_off_uses_the_owners_content_while_the_named_pipe_and_never_activated_stay_classic()
    {
        var name = "Owner " + Guid.NewGuid().ToString("N");
        Assert.True(_h.Send<ProfileSaveRequest,ProfileSaveResponse>(_h.OwnerSession, MessageTypes.ProfileSave,
            new() { Name = name, ProfileJson = Style(name) })!.Success);
        Assert.True(_h.Team.Mode.DisableAsync(new("owner", true, TeamDisableRequest.ConfirmText)).GetAwaiter().GetResult().Ok);
        var owner = _h.Send<ProfileListRequest,ProfileListResponse>(TeamPrincipal.Owner, MessageTypes.ProfileList, new())!;
        Assert.Contains(owner.Profiles, p => p.Name == name);
        var pipe = _h.Send<ProfileListRequest,ProfileListResponse>(null, MessageTypes.ProfileList, new())!;
        Assert.DoesNotContain(pipe.Profiles, p => p.Name == name);
        using var never = new TeamEngineHarness(on: false);
        Assert.DoesNotContain(never.Send<ProfileListRequest,ProfileListResponse>(TeamPrincipal.Owner, MessageTypes.ProfileList, new())!.Profiles, p => p.Name == name);
        Assert.False(Directory.Exists(never.Kit.Location.UsersFolder));
    }
    [Fact]
    public void The_user_instance_cache_reuses_recent_entries_and_evicts_to_fifty()
    {
        var property = _h.Team.GetType().GetProperty("Content"); Assert.NotNull(property);
        var cache = property!.GetValue(_h.Team)!;
        var get = cache.GetType().GetMethod("For")!;
        var firstId = _h.Kit.AddUser("first", BuiltInRoles.Analyst);
        var first = get.Invoke(cache, new object[] { firstId });
        Assert.Same(first, get.Invoke(cache, new object[] { firstId }));
        for (var i = 0; i < 50; i++) get.Invoke(cache, new object[] { _h.Kit.AddUser("user" + i, BuiltInRoles.Analyst) });
        Assert.Equal(50, cache.GetType().GetProperty("Count")!.GetValue(cache));
        Assert.NotSame(first, get.Invoke(cache, new object[] { firstId }));
    }
}
