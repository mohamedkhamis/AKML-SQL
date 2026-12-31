using AkmlSql.Core.Ipc;
using AkmlSql.Core.Ipc.Messages;
using AkmlSql.Core.Team;
using AkmlSql.Engine.Team;
using AkmlSql.Engine.Team.Sessions;
using AkmlSql.Engine.Tests.Pairing;
using AkmlSql.Engine.Tests.Team.Handlers;
using Xunit;

namespace AkmlSql.Engine.Tests.Team.Content;

[Collection(BridgeConnectionCollection.Name)]
public sealed class TeamContentServiceTests : IDisposable
{
    private readonly TeamEngineHarness _h = new();
    public void Dispose() => _h.Dispose();
    [Fact]
    public void Publishing_and_removing_need_team_publish_and_readers_cannot_change_shared_files_through_old_messages()
    {
        var (_, reader, _) = _h.SignedInUser("ana", BuiltInRoles.Analyst);
        var name = "Published " + Guid.NewGuid().ToString("N");
        Assert.True(_h.Send<ProfileSaveRequest,ProfileSaveResponse>(_h.OwnerSession, MessageTypes.ProfileSave,
            new() { Name = name, ProfileJson = UserContentTests.Style(name) })!.Success);
        Assert.True(_h.Send<SnippetSaveRequest,SnippetSaveResponse>(_h.OwnerSession, MessageTypes.SnippetSave,
            new() { SnippetJson = UserContentTests.Snippet("published", "pub_" + Guid.NewGuid().ToString("N")) })!.Success);
        foreach (var action in new[] { TeamContentActions.PublishStyle, TeamContentActions.PublishSnippet, TeamContentActions.UnpublishStyle, TeamContentActions.UnpublishSnippet })
            Assert.False(_h.Send<TeamContentRequest,TeamContentResponse>(reader, MessageTypes.TeamContentRequest, new() { Action = action, Name = name })!.Ok);
        TeamContentResponse Call(string action, string? item = null)
        {
            var reply = _h.Send<TeamContentRequest,TeamContentResponse>(_h.OwnerSession, MessageTypes.TeamContentRequest, new() { Action = action, Name = item });
            Assert.NotNull(reply); Assert.True(reply.Ok, reply.Message); return reply;
        }
        Call(TeamContentActions.PublishStyle, name); Call(TeamContentActions.PublishSnippet, "published");
        var listed = _h.Send<TeamContentRequest,TeamContentResponse>(reader, MessageTypes.TeamContentRequest, new());
        Assert.NotNull(listed); Assert.Contains(name, listed!.Styles); var sharedId = Assert.Single(listed.Snippets);
        var profile = Assert.Single(_h.Send<ProfileListRequest,ProfileListResponse>(reader, MessageTypes.ProfileList, new())!.Profiles, p => p.Name == name);
        Assert.Equal("team", profile.Source); Assert.True(profile.IsReadOnly);
        Assert.False(_h.Send<ProfileSaveRequest,ProfileSaveResponse>(reader, MessageTypes.ProfileSave, new() { Name = name, ProfileJson = UserContentTests.Style(name) })!.Success);
        Assert.False(_h.Send<ProfileDeleteRequest,ProfileDeleteResponse>(reader, MessageTypes.ProfileDelete, new() { Name = name })!.Success);
        Assert.False(_h.Send<SnippetDeleteRequest,SnippetDeleteResponse>(reader, MessageTypes.SnippetDelete, new() { SnippetId = sharedId })!.Success);
        Assert.False(_h.Send<SnippetSaveRequest,SnippetSaveResponse>(reader, MessageTypes.SnippetSave,
            new() { SnippetJson = UserContentTests.Snippet(sharedId, "cannot_edit_shared") })!.Success);
        Call(TeamContentActions.UnpublishStyle, name); Call(TeamContentActions.UnpublishSnippet, sharedId);
        Assert.Empty(Call(TeamContentActions.List).Styles); Assert.Empty(Call(TeamContentActions.List).Snippets);
        Assert.DoesNotContain(_h.Send<ProfileListRequest,ProfileListResponse>(reader, MessageTypes.ProfileList, new())!.Profiles, p => p.Name == name);
    }

    /// <summary>UI test 2026-12-29, SN-5: the rename used to leave the old file behind, and publishing took that one.</summary>
    [Theory]
    [InlineData("apub", "zpub")]
    [InlineData("zpub", "apub")]
    public void Publishing_after_a_changed_shortcode_gives_the_team_the_snippet_as_saved(string before, string after)
    {
        void Save(string shortcode) => Assert.True(_h.Send<SnippetSaveRequest,SnippetSaveResponse>(_h.OwnerSession, MessageTypes.SnippetSave,
            new() { SnippetJson = UserContentTests.Snippet("renamed", shortcode).Replace("SELECT ", "SELECT " + shortcode + " = ") })!.Success);
        TeamContentResponse Publish() => _h.Send<TeamContentRequest,TeamContentResponse>(_h.OwnerSession, MessageTypes.TeamContentRequest,
            new() { Action = TeamContentActions.PublishSnippet, Name = "renamed" })!;
        SnippetInfo[] Shared() => _h.Send<SnippetListRequest,SnippetListResponse>(_h.OwnerSession, MessageTypes.SnippetList,
            new() { SourceFilter = 2, IncludeContent = true })!.Snippets;

        Save(before);
        Assert.True(Publish().Ok);
        Save(after);
        Assert.True(Publish().Ok);

        var shared = Assert.Single(Shared());
        Assert.Equal(after, shared.Shortcode);
        Assert.Contains("SELECT " + after + " = ", shared.SnippetJson);
    }

    /// <summary>UI test 2026-12-29: a second publisher's style of the same name replaced the first one's for everyone, without a word.</summary>
    [Fact]
    public void A_style_the_team_has_under_that_name_is_replaced_only_on_request()
    {
        var (_, second, _) = _h.SignedInUser("bea", BuiltInRoles.Administrator);
        var name = "Shared " + Guid.NewGuid().ToString("N");
        void Save(TeamPrincipal? session, string json) => Assert.True(_h.Send<ProfileSaveRequest,ProfileSaveResponse>(session, MessageTypes.ProfileSave,
            new() { Name = name, ProfileJson = json })!.Success);
        TeamContentResponse Publish(TeamPrincipal? session, bool? replace = false) => _h.Send<TeamContentRequest,TeamContentResponse>(session, MessageTypes.TeamContentRequest,
            new() { Action = TeamContentActions.PublishStyle, Name = name, Replace = replace })!;
        var file = Path.Combine(_h.Kit.Location.SharedFolder, "styles", name + ".akmlstyle");

        // Both have a style of that name before the team has one; later the name is taken.
        Save(_h.OwnerSession, UserContentTests.Style(name));
        Save(second, UserContentTests.Style(name).Replace("}", " }"));
        Assert.True(Publish(_h.OwnerSession).Ok);
        Assert.True(Publish(_h.OwnerSession).Ok);   // the same again: nothing to ask
        var first = File.ReadAllText(file);

        var refused = Publish(second);
        Assert.False(refused.Ok);
        Assert.True(refused.Exists);
        Assert.Equal("The team already has another style with this name.", refused.Message);
        Assert.Equal(first, File.ReadAllText(file));

        Assert.True(Publish(second, replace: true).Ok);
        Assert.NotEqual(first, File.ReadAllText(file));

        // A page that was open before the update does not know the question and sends no answer to it.
        Assert.True(Publish(_h.OwnerSession, replace: null).Ok);
        Assert.Equal(first, File.ReadAllText(file));
    }

    /// <summary>UI test 2026-12-29, SN-4: a snippet that was never saved has no id yet; the answer used to talk about paths.</summary>
    [Fact]
    public void Publishing_something_never_saved_says_to_save_it_first()
    {
        var reply = _h.Send<TeamContentRequest,TeamContentResponse>(_h.OwnerSession, MessageTypes.TeamContentRequest,
            new() { Action = TeamContentActions.PublishSnippet, Name = null });
        Assert.False(reply!.Ok);
        Assert.Equal("Save it first, then publish it.", reply.Message);
    }

    [Theory]
    [InlineData("../escape")]
    [InlineData("C:\\escape")]
    [InlineData("..")]
    public void Publishing_rejects_paths(string name)
    {
        var response = _h.Send<TeamContentRequest,TeamContentResponse>(_h.OwnerSession, MessageTypes.TeamContentRequest,
            new() { Action = TeamContentActions.PublishStyle, Name = name });
        Assert.NotNull(response); Assert.False(response!.Ok);
    }
    [Fact]
    public async Task The_activation_copy_runs_once_and_never_replaces_the_owners_newer_files()
    {
        using var kit = new TeamTestKit();
        var type = typeof(TeamServices).Assembly.GetType("AkmlSql.Engine.Team.Content.CopyClassicContentStep"); Assert.NotNull(type);
        var styles = Directory.CreateDirectory(Path.Combine(_h.Kit.Folder, "classic-styles")).FullName;
        var snippets = Directory.CreateDirectory(Path.Combine(_h.Kit.Folder, "classic-snippets")).FullName;
        File.WriteAllText(Path.Combine(styles, "Legacy.akmlstyle"), UserContentTests.Style("Legacy"));
        File.WriteAllText(Path.Combine(snippets, "legacy.akmlsnippet"), UserContentTests.Snippet("legacy", "legacy"));
        var step = (ITeamActivationStep)Activator.CreateInstance(type!, (Func<string>)(() => styles), (Func<string>)(() => snippets))!;
        await TeamActivation.RunPendingAsync(kit.Services, new[] { step });
        var dest = Path.Combine(kit.Location.UsersFolder, "owner", "styles", "Legacy.akmlstyle");
        Assert.True(File.Exists(dest)); File.WriteAllText(dest, "new owner data");
        Assert.Empty(await TeamActivation.RunPendingAsync(kit.Services, new[] { step }));
        Assert.Equal("new owner data", File.ReadAllText(dest));
    }
}
