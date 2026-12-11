using AkmlSql.Core.Ipc;
using AkmlSql.Core.Ipc.Messages;
using AkmlSql.Core.Team;
using AkmlSql.Formatting.Profiles;
using AkmlSql.Web.Services;
using AkmlSql.Web.Tests.Bridge;
using Bunit;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace AkmlSql.Web.Tests.Team;

public sealed class TeamContentPagesTests : BunitContext
{
    private readonly FakeTeamAccount _team = new();
    private readonly FakeTeamAdminClient _admin = new();
    private readonly FakeEngineBridge _bridge = new() { EngineCapabilities = new[] { "styles.sqlprompt.v1", "snippets.write" }, LastHandshake = new() { TeamMode = TeamStates.On } };
    public TeamContentPagesTests()
    {
        JSInterop.Mode = JSRuntimeMode.Loose; _bridge.SetState(BridgeState.Open);
        _bridge.RequestAnswer = (type, request) => type switch {
            MessageTypes.ProfileList => new ProfileListResponse { Profiles = new[] { new ProfileInfo { Name = "Mine style", Source = "user" }, new ProfileInfo { Name = "Shared style", Source = "team", IsReadOnly = true } } },
            MessageTypes.ProfileGet => Get(((ProfileGetRequest)request).Name),
            MessageTypes.SnippetList => new SnippetListResponse { Snippets = ((SnippetListRequest)request).Kind == 0 ? new[] { Snippet("mine", 1), Snippet("shared", 2) } : Array.Empty<SnippetInfo>() },
            _ => null };
        var db = new InMemoryIndexedDbAdapter();
        Services.AddSingleton<ITeamAccount>(_team); Services.AddSingleton<ITeamAdminClient>(_admin);
        Services.AddSingleton<IProfileStore>(new ProfileStore(db, _bridge)); Services.AddSingleton<ISnippetStore>(new SnippetStore(db, _bridge));
        Services.AddSingleton<IFormatterService>(new FormatterService()); Services.AddSingleton<IDiagnosticsRingBuffer>(new DiagnosticsRingBuffer(db));
        Services.AddSingleton<IDialogService>(new FakeDialogService());
    }
    private static ProfileGetResponse Get(string name)
    {
        var profile = new FormattingProfile(); profile.Metadata.Name = name;
        return new() { Success = true, Name = name, ProfileJson = ProfileSerializer.Serialize(profile), Source = name == "Shared style" ? "team" : "user", IsReadOnly = name == "Shared style" };
    }
    private static SnippetInfo Snippet(string id, int source) => new() { Id = id, Name = id + " snippet", Shortcode = id, Source = source,
        SnippetJson = "{\"metadata\":{\"id\":\"" + id + "\",\"shortcode\":\"" + id + "\"},\"body\":[\"SELECT 1;\"]}" };
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Styles_show_the_three_groups_keep_team_options_read_only_and_only_publishers_manage_them(bool publisher)
    {
        _team.As("ana", publisher ? TeamPermissions.TeamPublish : TeamPermissions.RunRead);
        var page = Render<AkmlSql.Web.Pages.Styles>();
        page.WaitForAssertion(() => Assert.Contains("Mine", page.Find("[data-testid=style-list]").TextContent));
        Assert.Contains("Team", page.Find("[data-testid=style-list]").TextContent);
        Assert.Contains("Built-in", page.Find("[data-testid=style-list]").TextContent);
        page.FindAll("[data-testid=style-row]").Single(r => r.GetAttribute("data-style") == "Shared style").Click();
        Assert.True(page.Find("[data-testid=style-save]").HasAttribute("disabled"));
        Assert.Equal("0", page.Find(".akml-styles-options.is-readonly").GetAttribute("tabindex"));
        Assert.Empty(page.FindAll("[data-testid=style-delete]"));
        Assert.Equal(publisher ? 1 : 0, page.FindAll("[data-testid=style-unpublish]").Count);
        if (publisher) { page.Find("[data-testid=style-unpublish]").Click(); Assert.Contains(_admin.ContentRequests, r => r.Action == TeamContentActions.UnpublishStyle && r.Name == "Shared style"); }
        page.FindAll("[data-testid=style-row]").Single(r => r.GetAttribute("data-style") == "Mine style").Click();
        Assert.Equal(publisher ? 1 : 0, page.FindAll("[data-testid=style-publish]").Count);
    }
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Snippets_show_the_three_groups_and_shared_bodies_are_visible_but_read_only(bool publisher)
    {
        _team.As("ana", publisher ? TeamPermissions.TeamPublish : TeamPermissions.RunRead);
        var page = Render<AkmlSql.Web.Pages.Snippets>();
        page.WaitForAssertion(() => Assert.NotEmpty(page.FindAll("[data-testid=snippets-group-team]")));
        Assert.Equal("DIV", page.Find("[data-testid=snippets-group-team]").TagName);
        Assert.NotEmpty(page.FindAll("[data-testid=snippets-group-mine]")); Assert.NotEmpty(page.FindAll("[data-testid=snippets-group-builtin]"));
        page.FindAll("[data-testid=snippet-row]").Single(r => r.GetAttribute("data-shortcode") == "shared").Click();
        Assert.Contains("SELECT 1;", page.Find("#akml-snippet-body").GetAttribute("value") ?? page.Find("#akml-snippet-body").TextContent);
        Assert.True(page.Find("#akml-snippet-body").HasAttribute("disabled"));
        Assert.Empty(page.FindAll("[data-testid=snippet-save]")); Assert.Empty(page.FindAll("[data-testid=snippet-delete]"));
        Assert.Equal(publisher ? 1 : 0, page.FindAll("[data-testid=snippet-unpublish]").Count);
        if (publisher) { page.Find("[data-testid=snippet-unpublish]").Click(); Assert.Contains(_admin.ContentRequests, r => r.Action == TeamContentActions.UnpublishSnippet && r.Name == "shared"); }
    }

    [Fact]
    public void A_publisher_can_remove_a_team_copy_while_the_private_style_of_the_same_name_is_selected()
    {
        _team.As("ana", TeamPermissions.TeamPublish);
        var published = false;
        _admin.ContentAnswer = r => {
            if (r.Action == TeamContentActions.PublishStyle) published = true;
            if (r.Action == TeamContentActions.UnpublishStyle) published = false;
            return new() { Ok = true, Styles = published ? new[] { "Mine style" } : Array.Empty<string>() };
        };
        var page = Render<AkmlSql.Web.Pages.Styles>();
        page.WaitForAssertion(() => Assert.NotEmpty(page.FindAll("[data-testid=style-row]")));
        page.FindAll("[data-testid=style-row]").Single(r => r.GetAttribute("data-style") == "Mine style").Click();
        page.Find("[data-testid=style-publish]").Click();
        page.WaitForAssertion(() => Assert.Single(page.FindAll("[data-testid=style-unpublish]")));
        page.Find("[data-testid=style-unpublish]").Click();
        Assert.Contains(_admin.ContentRequests, r => r.Action == TeamContentActions.UnpublishStyle && r.Name == "Mine style");
        Assert.Empty(page.FindAll("[data-testid=style-unpublish]"));
    }
}
