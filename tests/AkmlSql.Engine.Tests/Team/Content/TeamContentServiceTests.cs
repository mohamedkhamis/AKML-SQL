using AkmlSql.Core.Ipc;
using AkmlSql.Core.Ipc.Messages;
using AkmlSql.Core.Team;
using AkmlSql.Engine.Team;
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
