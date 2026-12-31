using AkmlSql.Core;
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
    private readonly FakeDialogService _dialogs = new();
    private readonly FakeNotificationService _notifications = new();
    private readonly List<string> _saved = new();   // the body or style JSON of every save that reached the engine
    private ProfileInfo[] _styles = { new() { Name = "Mine style", Source = "user" }, new() { Name = "Shared style", Source = "team", IsReadOnly = true } };
    private SnippetInfo[] _snippets = { Snippet("mine", 1), Snippet("shared", 2) };
    private readonly FakeEngineBridge _bridge = new() { EngineCapabilities = new[] { "styles.sqlprompt.v1", "snippets.write" }, LastHandshake = new() { TeamMode = TeamStates.On } };
    public TeamContentPagesTests()
    {
        JSInterop.Mode = JSRuntimeMode.Loose; _bridge.SetState(BridgeState.Open);
        _bridge.RequestAnswer = (type, request) => type switch {
            MessageTypes.ProfileList => new ProfileListResponse { Profiles = _styles },
            MessageTypes.ProfileGet => Get(((ProfileGetRequest)request).Name),
            MessageTypes.SnippetList => new SnippetListResponse { Snippets = ((SnippetListRequest)request).Kind == 0 ? _snippets : Array.Empty<SnippetInfo>() },
            MessageTypes.SnippetSave => Saved((SnippetSaveRequest)request),
            MessageTypes.ProfileSave => Saved((ProfileSaveRequest)request),
            MessageTypes.RequestCompletion => new CompletionResponse(),
            _ => null };
        var db = new InMemoryIndexedDbAdapter();
        Services.AddSingleton<ITeamAccount>(_team); Services.AddSingleton<ITeamAdminClient>(_admin);
        Services.AddSingleton<IProfileStore>(new ProfileStore(db, _bridge, _notifications)); Services.AddSingleton<ISnippetStore>(new SnippetStore(db, _bridge));
        Services.AddSingleton<IFormatterService>(new FormatterService()); Services.AddSingleton<IDiagnosticsRingBuffer>(new DiagnosticsRingBuffer(db));
        Services.AddSingleton<IDialogService>(_dialogs);
    }
    private bool _saveWorks = true;
    private SnippetSaveResponse Saved(SnippetSaveRequest request)
    {
        if (!_saveWorks) return new() { Success = false, ErrorMessage = "The disk is full." };
        using var json = System.Text.Json.JsonDocument.Parse(request.SnippetJson);
        var id = json.RootElement.GetProperty("metadata").GetProperty("id").GetString()!;
        _saved.Add(json.RootElement.GetProperty("body")[0].GetString()!);
        _snippets = _snippets.Where(s => s.Id != id).Append(new SnippetInfo { Id = id, Source = 1, SnippetJson = request.SnippetJson,
            Shortcode = json.RootElement.GetProperty("metadata").GetProperty("shortcode").GetString()!, Name = json.RootElement.GetProperty("metadata").GetProperty("name").GetString()! }).ToArray();
        return new() { Success = true };
    }
    private ProfileSaveResponse Saved(ProfileSaveRequest request)
    {
        if (!_saveWorks) return new() { Success = false, ErrorMessage = "The disk is full." };
        _saved.Add(request.ProfileJson);
        return new() { Success = true };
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

    /// <summary>UI test 2026-12-29, VA-4: a group with nothing in it was a heading alone.</summary>
    [Fact]
    public void A_group_with_nothing_in_it_is_left_out()
    {
        _team.As("ana", TeamPermissions.RunRead);
        _snippets = new[] { Snippet("mine", 1) };
        _styles = new[] { new ProfileInfo { Name = "Shared style", Source = "team", IsReadOnly = true } };

        var snippets = Render<AkmlSql.Web.Pages.Snippets>();
        snippets.WaitForAssertion(() => Assert.NotEmpty(snippets.FindAll("[data-testid=snippets-group-mine]")));
        Assert.Empty(snippets.FindAll("[data-testid=snippets-group-team]"));
        Assert.Contains("akml-list-group", snippets.Find("[data-testid=snippets-group-mine] > :first-child").ClassList);

        var styles = Render<AkmlSql.Web.Pages.Styles>();
        styles.WaitForAssertion(() => Assert.NotEmpty(styles.FindAll("[data-testid=style-row]")));
        Assert.Equal(new[] { "Team", "Built-in" }, styles.FindAll("[data-testid=style-list] .akml-list-group").Select(g => g.TextContent.Trim()));
    }

    /// <summary>VA-4: the buttons of the page header look like those of Saved queries.</summary>
    [Fact]
    public void The_header_buttons_have_their_icons()
    {
        _team.As("ana", TeamPermissions.RunRead);
        var snippets = Render<AkmlSql.Web.Pages.Snippets>();
        var styles = Render<AkmlSql.Web.Pages.Styles>();

        foreach (var id in new[] { "snippet-new", "snippet-import-label", "snippet-refresh" }) Assert.NotNull(snippets.Find($"[data-testid={id}] svg"));
        foreach (var id in new[] { "style-new", "style-import-label" }) Assert.NotNull(styles.Find($"[data-testid={id}] svg"));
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
        // WD-4: the list says why there is something to remove, although it shows no team style of that name.
        // Another publisher may have put it there, so the mark says what the team has and not who did what.
        var mark = page.Find("[data-testid=style-row][data-style='Mine style'] [data-testid=style-published]");
        Assert.Equal("In the team", mark.TextContent);
        Assert.Equal("The team has a style with this name. What you change here reaches the team only when you publish it, which replaces the team's style.", mark.GetAttribute("title"));
        Assert.Single(page.FindAll("[data-testid=style-published]"));
        page.Find("[data-testid=style-unpublish]").Click();
        Assert.Contains(_admin.ContentRequests, r => r.Action == TeamContentActions.UnpublishStyle && r.Name == "Mine style");
        Assert.Empty(page.FindAll("[data-testid=style-unpublish]"));
        Assert.Empty(page.FindAll("[data-testid=style-published]"));
    }

    // ── UI test 2026-12-29, SN-4: the team gets what is on the screen ─────────────────────────────────────────

    private IRenderedComponent<AkmlSql.Web.Pages.Snippets> SnippetsPage(string? open = null)
    {
        _team.As("ana", TeamPermissions.TeamPublish);
        var page = Render<AkmlSql.Web.Pages.Snippets>();
        page.WaitForAssertion(() => Assert.NotEmpty(page.FindAll("[data-testid=snippets-group-team] [data-testid=snippet-row]")));
        if (open != null) page.Find($"[data-testid=snippet-row][data-shortcode={open}]").Click();
        return page;
    }
    private static string Status(IRenderedComponent<AkmlSql.Web.Pages.Snippets> page) => page.Find("[data-testid=snippet-status]").TextContent;
    private IEnumerable<string?> Sent(string action) => _admin.ContentRequests.Where(r => r.Action == action).Select(r => r.Name);

    [Fact]
    public void Publishing_a_snippet_with_unsaved_changes_asks_then_saves_and_publishes_them()
    {
        var page = SnippetsPage("mine");
        page.Find("#akml-snippet-body").Input("SELECT 2;");
        _dialogs.ConfirmAnswer = _ => false;

        page.Find("[data-testid=snippet-publish]").Click();
        Assert.Contains("“mine” has unsaved changes", Assert.Single(_dialogs.Confirms).Message);
        Assert.Empty(Sent(TeamContentActions.PublishSnippet));
        Assert.Empty(_saved);

        _dialogs.ConfirmAnswer = _ => true;
        page.Find("[data-testid=snippet-publish]").Click();
        page.WaitForAssertion(() => Assert.Equal("Published 'mine' to the team.", Status(page)));
        Assert.Equal(new[] { "SELECT 2;" }, _saved);
        Assert.Equal(new string?[] { "mine" }, Sent(TeamContentActions.PublishSnippet));

        page.Find("[data-testid=snippet-publish]").Click();   // nothing unsaved now: no question
        Assert.Equal(2, _dialogs.Confirms.Count);
        Assert.Equal(2, Sent(TeamContentActions.PublishSnippet).Count());
    }

    [Fact]
    public void Publishing_a_new_snippet_saves_it_first_and_needs_a_shortcode()
    {
        var page = SnippetsPage();
        page.Find("[data-testid=snippet-new]").Click();
        page.Find("[data-testid=snippet-publish]").Click();
        Assert.Equal("A shortcode is required.", page.Find("[data-testid=snippet-shortcode-error]").TextContent.Trim());
        Assert.Empty(_dialogs.Confirms);

        page.Find("#akml-snippet-shortcode").Input("fresh");
        page.Find("#akml-snippet-body").Input("SELECT 3;");
        page.Find("[data-testid=snippet-publish]").Click();

        page.WaitForAssertion(() => Assert.Equal("Published 'fresh' to the team.", Status(page)));
        Assert.Equal(_snippets.Single(s => s.Shortcode == "fresh").Id, Assert.Single(Sent(TeamContentActions.PublishSnippet)));
    }

    [Fact]
    public void A_snippet_that_could_not_be_saved_is_not_published()
    {
        var page = SnippetsPage("mine");
        page.Find("#akml-snippet-body").Input("SELECT 2;");
        _saveWorks = false;
        page.Find("[data-testid=snippet-publish]").Click();
        page.WaitForAssertion(() => Assert.Equal("Save failed: The disk is full.", Status(page)));
        Assert.Empty(Sent(TeamContentActions.PublishSnippet));
    }

    [Fact]
    public void A_connection_lost_right_after_publishing_does_not_break_the_page()
    {
        var page = SnippetsPage("mine");
        var answer = _bridge.RequestAnswer;
        _bridge.RequestAnswer = (type, request) => type == MessageTypes.SnippetList ? throw new InvalidOperationException("Bridge is not open.") : answer!(type, request);
        page.Find("[data-testid=snippet-publish]").Click();
        page.WaitForAssertion(() => Assert.Equal("Published 'mine' to the team.", Status(page)));
    }

    private IRenderedComponent<AkmlSql.Web.Pages.Styles> StylesPage(string open)
    {
        _team.As("ana", TeamPermissions.TeamPublish);
        var page = Render<AkmlSql.Web.Pages.Styles>();
        page.WaitForAssertion(() => Assert.NotEmpty(page.FindAll("[data-testid=style-row]")));
        page.FindAll("[data-testid=style-row]").Single(r => r.GetAttribute("data-style") == open).Click();
        page.WaitForAssertion(() => Assert.Equal(open, page.Find("[data-testid=style-name]").TextContent));
        return page;
    }

    [Theory]
    [InlineData(false, true)]   // the question is answered with Cancel
    [InlineData(true, false)]   // the save fails
    [InlineData(true, true)]
    public void Publishing_a_style_with_unsaved_changes_saves_them_first(bool confirm, bool saveWorks)
    {
        var page = StylesPage("Mine style");
        page.Find("[data-testid='option-whitespace.numberOfSpacesInTabs']").Change("7");
        Assert.NotEmpty(page.FindAll("[data-testid=style-dirty]"));
        _dialogs.ConfirmAnswer = _ => confirm; _saveWorks = saveWorks;

        page.Find("[data-testid=style-publish]").Click();

        Assert.Contains("“Mine style” has unsaved changes", Assert.Single(_dialogs.Confirms).Message);
        var published = confirm && saveWorks;
        Assert.Equal(published ? new string?[] { "Mine style" } : Array.Empty<string?>(), Sent(TeamContentActions.PublishStyle));
        Assert.Equal(published ? 1 : 0, _saved.Count(s => s.Contains("numberOfSpacesInTabs")));
        if (published) page.WaitForAssertion(() => Assert.Equal("Published “Mine style” to the team.", page.Find("[data-testid=styles-status]").TextContent));
    }

    /// <summary>The team's style of that name may be another publisher's: his was replaced for everyone, and neither of them was told.</summary>
    [Fact]
    public void Another_style_of_the_team_with_the_same_name_is_replaced_only_after_a_question()
    {
        var page = StylesPage("Mine style");
        _admin.ContentAnswer = r => r.Action == TeamContentActions.PublishStyle && r.Replace == false
            ? new() { Ok = false, Exists = true, Message = "The team already has another style with this name." }
            : new() { Ok = true, Styles = new[] { "Mine style" } };
        _dialogs.ConfirmAnswer = _ => false;

        page.Find("[data-testid=style-publish]").Click();

        var question = Assert.Single(_dialogs.Confirms);
        Assert.Equal("Replace the team's style", question.Title);
        Assert.Contains("“Mine style”, and it is not the same as yours", question.Message);
        Assert.DoesNotContain(_admin.ContentRequests, r => r.Replace == true);
        Assert.Empty(page.FindAll("[data-testid=styles-status]"));
        page.WaitForAssertion(() => Assert.Single(page.FindAll("[data-testid=style-unpublish]")));   // now the page knows

        _dialogs.ConfirmAnswer = _ => true;
        page.Find("[data-testid=style-publish]").Click();
        page.WaitForAssertion(() => Assert.Equal("Published “Mine style” to the team.", page.Find("[data-testid=styles-status]").TextContent));
        Assert.True(_admin.ContentRequests.Last(r => r.Action == TeamContentActions.PublishStyle).Replace);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Unsaved_changes_to_a_style_the_team_has_ask_one_question(bool known)
    {
        // Known: the list says that the team has it. Not known: another publisher published it since.
        _admin.ContentAnswer = r => r.Action == TeamContentActions.PublishStyle && r.Replace == false
            ? new() { Ok = false, Exists = true }
            : new() { Ok = true, Styles = known ? new[] { "Mine style" } : Array.Empty<string>() };
        var page = StylesPage("Mine style");
        page.Find("[data-testid='option-whitespace.numberOfSpacesInTabs']").Change("7");
        _dialogs.ConfirmAnswer = _ => known || _dialogs.Confirms.Count == 1;

        page.Find("[data-testid=style-publish]").Click();

        Assert.Single(_saved);
        if (known)
        {
            Assert.Contains("Save your changes and replace it with this version?", Assert.Single(_dialogs.Confirms).Message);
            page.WaitForAssertion(() => Assert.Equal("Published “Mine style” to the team.", page.Find("[data-testid=styles-status]").TextContent));
        }
        else
        {
            Assert.Equal(new[] { "Publish to team", "Replace the team's style" }, _dialogs.Confirms.Select(c => c.Title));
            page.WaitForAssertion(() => Assert.Equal("Saved “Mine style”. It was not published: the team keeps the style it has.", page.Find("[data-testid=styles-status]").TextContent));
        }
    }

    /// <summary>CC-2: "but it was not published" is not known when the connection broke before the answer.</summary>
    [Fact]
    public void A_save_and_publish_without_an_answer_does_not_say_that_it_was_not_published()
    {
        const string lost = "The connection was lost before the AKML server answered. It may have been published. Publish it again to be sure.";
        var styles = StylesPage("Mine style");
        _admin.ContentAnswer = r => r.Action == TeamContentActions.List ? new() { Ok = true } : new() { Ok = false, Message = lost };
        styles.Find("[data-testid='option-whitespace.numberOfSpacesInTabs']").Change("7");
        styles.Find("[data-testid=style-publish]").Click();
        styles.WaitForAssertion(() => Assert.Equal("Saved “Mine style”. " + lost, styles.Find("[data-testid=styles-status]").TextContent));

        var snippets = SnippetsPage("mine");
        snippets.Find("#akml-snippet-body").Input("SELECT 3;");
        snippets.Find("[data-testid=snippet-publish]").Click();
        snippets.WaitForAssertion(() => Assert.Equal("Saved 'mine'. " + lost, Status(snippets)));
    }

    // ── SN-6: taking something from the whole team asks, and the people who used a style are told ──────────────

    [Fact]
    public void Removing_a_snippet_from_the_team_asks_and_names_it()
    {
        var page = SnippetsPage("shared");
        _dialogs.ConfirmAnswer = _ => false;
        page.Find("[data-testid=snippet-unpublish]").Click();
        var question = Assert.Single(_dialogs.Confirms);
        Assert.True(question.Destructive);
        Assert.Contains("“shared”", question.Message);
        Assert.Contains("everyone", question.Message);
        Assert.Empty(Sent(TeamContentActions.UnpublishSnippet));

        _dialogs.ConfirmAnswer = _ => true;
        _admin.ContentAnswer = _ => { _snippets = _snippets.Where(s => s.Source == 1).ToArray(); return new() { Ok = true }; };
        page.Find("[data-testid=snippet-unpublish]").Click();
        page.WaitForAssertion(() => Assert.Equal("Removed 'shared' from the team.", Status(page)));
        Assert.NotEmpty(page.FindAll("[data-testid=snippet-editor-empty]"));
    }

    private async Task<string[]> OfferedAsync(CompletionService completion) =>
        (await completion.CompleteAsync(new() { CursorOffset = 1 }, CancellationToken.None, "s")).Items
            .Where(i => i.ObjectType == (int)CompletionObjectType.Snippet).Select(i => i.DisplayText).OrderBy(s => s).ToArray();

    [Fact]
    public async Task The_editor_stops_offering_a_snippet_removed_from_the_team_at_once()
    {
        var completion = new CompletionService(_bridge, snippets: Services.GetRequiredService<ISnippetStore>());
        Assert.Equal(new[] { "mine", "shared" }, await OfferedAsync(completion));
        var page = SnippetsPage("shared");
        _admin.ContentAnswer = _ => { _snippets = _snippets.Where(s => s.Source == 1).ToArray(); return new() { Ok = true }; };

        page.Find("[data-testid=snippet-unpublish]").Click();
        page.WaitForAssertion(() => Assert.Equal("Removed 'shared' from the team.", Status(page)));

        Assert.Equal(new[] { "mine" }, await OfferedAsync(completion));
    }

    [Fact]
    public async Task What_another_member_removed_goes_from_an_open_editor_within_a_minute()
    {
        var clock = new ManualPreferenceTime();
        var completion = new CompletionService(_bridge, snippets: Services.GetRequiredService<ISnippetStore>(), clock: clock);
        Assert.Equal(new[] { "mine", "shared" }, await OfferedAsync(completion));
        _snippets = _snippets.Where(s => s.Source == 1).ToArray();
        int Lists() => _bridge.Requests.Count(s => s.Type == MessageTypes.SnippetList);
        var before = Lists();

        for (var second = 0; second < 56; second += 4)
        {
            clock.Advance(TimeSpan.FromSeconds(4));
            await OfferedAsync(completion);
        }
        Assert.Equal(before, Lists());   // typing does not ask the engine each time

        clock.Advance(TimeSpan.FromSeconds(4));
        Assert.Equal(new[] { "mine" }, await OfferedAsync(completion));

        // an engine that does not answer leaves the list as it was
        var answer = _bridge.RequestAnswer;
        _bridge.RequestAnswer = (type, request) => type == MessageTypes.SnippetList ? throw new InvalidOperationException("away") : answer!(type, request);
        clock.Advance(TimeSpan.FromMinutes(2));
        await OfferedAsync(completion);
        Assert.Equal(new[] { "mine" }, await OfferedAsync(completion));
    }

    /// <summary>UI test 2026-12-29, CB-5: a snippet somebody just published was offered on the second try only.</summary>
    [Fact]
    public async Task What_another_member_published_is_offered_on_the_first_try_after_a_pause()
    {
        var clock = new ManualPreferenceTime();
        var all = _snippets;
        _snippets = all.Where(s => s.Source == 1).ToArray();
        var completion = new CompletionService(_bridge, snippets: Services.GetRequiredService<ISnippetStore>(), clock: clock);
        Assert.Equal(new[] { "mine" }, await OfferedAsync(completion));
        _snippets = all;

        clock.Advance(TimeSpan.FromSeconds(6));   // long before the minute is over
        Assert.Equal(new[] { "mine", "shared" }, await OfferedAsync(completion));
    }

    /// <summary>CB-5: the next key while the list is being read waits for the same answer; it does not ask again, or show the old list.</summary>
    [Fact]
    public async Task Keys_typed_while_the_list_is_read_share_one_reading()
    {
        var clock = new ManualPreferenceTime();
        var store = new SlowSnippets();
        var completion = new CompletionService(_bridge, snippets: store, clock: clock);
        store.Answer.SetResult(new[] { Named("old") });
        Assert.Equal(new[] { "old" }, await OfferedAsync(completion));

        store.Answer = new();
        clock.Advance(TimeSpan.FromSeconds(6));
        var first = OfferedAsync(completion);
        var second = OfferedAsync(completion);
        store.Answer.SetResult(new[] { Named("new"), Named("old") });
        Assert.Equal(new[] { "new", "old" }, await first);
        Assert.Equal(new[] { "new", "old" }, await second);
        Assert.Equal(2, store.Reads);
    }

    /// <summary>CB-5: an engine that is slow to list them does not hold the popup.</summary>
    [Fact]
    public async Task A_slow_list_leaves_the_popup_with_what_was_known()
    {
        var clock = new ManualPreferenceTime();
        var store = new SlowSnippets();
        var completion = new CompletionService(_bridge, snippets: store, clock: clock);
        store.Answer.SetResult(new[] { Named("old") });
        await OfferedAsync(completion);
        store.Answer = new();
        clock.Advance(TimeSpan.FromSeconds(6));
        Assert.Equal(new[] { "old" }, await OfferedAsync(completion).WaitAsync(TimeSpan.FromSeconds(10)));
    }

    /// <summary>Review of CB-5: after a pause the list of tables behind "dbo." waited for the snippets too, which do not belong there.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]   // the very first list
    public async Task Only_a_place_where_a_snippet_belongs_waits_for_the_list(bool known)
    {
        const string text = "SELECT * FROM dbo.";
        var clock = new ManualPreferenceTime();
        var store = new SlowSnippets();
        var completion = new CompletionService(_bridge, snippets: store, clock: clock);
        if (known)
        {
            store.Answer.SetResult(new[] { Named("old") });
            await OfferedAsync(completion);
            store.Answer = new();
            clock.Advance(TimeSpan.FromSeconds(6));
        }
        var before = store.Reads;

        var popup = completion.CompleteAsync(new() { CursorOffset = text.Length }, CancellationToken.None, text);

        Assert.True(popup.IsCompleted);
        Assert.DoesNotContain((await popup).Items ?? Array.Empty<CompletionItem>(), i => i.ObjectType == (int)CompletionObjectType.Snippet);
        Assert.Equal(before + 1, store.Reads);   // read all the same: the next statement start has the new list
        store.Answer.SetResult(new[] { Named("new") });
        Assert.Equal(new[] { "new" }, await OfferedAsync(completion));
        Assert.Equal(before + 1, store.Reads);
    }

    /// <summary>CB-5: the list is asked for together with the completions, not after them.</summary>
    [Fact]
    public async Task The_list_is_read_while_the_engine_completes()
    {
        var store = new SlowSnippets();
        store.Answer.SetResult(new[] { Named("mine") });
        var readBefore = -1;
        var answer = _bridge.RequestAnswer!;
        _bridge.RequestAnswer = (type, request) => { if (type == MessageTypes.RequestCompletion) readBefore = store.Reads; return answer(type, request); };

        Assert.Equal(new[] { "mine" }, await OfferedAsync(new CompletionService(_bridge, snippets: store)));

        Assert.Equal(1, readBefore);
        Assert.Equal(1, store.Reads);
    }

    private static WebSnippet Named(string shortcode) => new() { Metadata = new() { Id = shortcode, Shortcode = shortcode, Title = shortcode } };

    private sealed class SlowSnippets : ISnippetStore
    {
        public TaskCompletionSource<IReadOnlyList<WebSnippet>> Answer { get; set; } = new();
        public int Reads { get; private set; }
        public Task<IReadOnlyList<WebSnippet>> ListAsync(DatabaseKind kind) { Reads++; return Answer.Task; }
        public Task<IReadOnlyList<WebSnippet>> ListAsync() => Answer.Task;
        public Task<WebSnippet?> GetByIdAsync(string id) => Task.FromResult<WebSnippet?>(null);
        public Task<WebSnippet?> GetByShortcodeAsync(string shortcode) => Task.FromResult<WebSnippet?>(null);
        public Task<WebSnippet?> GetByShortcodeAsync(string shortcode, DatabaseKind kind) => Task.FromResult<WebSnippet?>(null);
        public Task SaveAsync(WebSnippet snippet) => Task.CompletedTask;
        public Task DeleteAsync(string id) => Task.CompletedTask;
        public event Action? Changed { add { } remove { } }
    }

    [Fact]
    public void Removing_a_style_names_the_style_people_go_back_to()
    {
        // "the default style" could be read as the built-in styles Default and AKML Default.
        var page = StylesPage("Shared style");
        _dialogs.ConfirmAnswer = _ => false;
        page.Find("[data-testid=style-unpublish]").Click();
        Assert.Contains("whoever formats with it goes back to Khamis Style.", Assert.Single(_dialogs.Confirms).Message);
    }

    [Fact]
    public void Save_keeps_the_keyboard_when_there_is_nothing_left_to_save()
    {
        // A button that becomes disabled drops the focus to the page body.
        var page = StylesPage("Mine style");
        var save = page.Find("[data-testid=style-save]");
        Assert.False(save.HasAttribute("disabled"));
        Assert.Equal("true", save.GetAttribute("aria-disabled"));
        save.Click();
        Assert.Empty(_saved);

        page.Find("[data-testid='option-whitespace.numberOfSpacesInTabs']").Change("7");
        Assert.Null(page.Find("[data-testid=style-save]").GetAttribute("aria-disabled"));
        page.Find("[data-testid=style-save]").Click();
        page.WaitForAssertion(() => Assert.Equal("true", page.Find("[data-testid=style-save]").GetAttribute("aria-disabled")));
        Assert.Single(_saved);
    }

    [Fact]
    public void Removing_a_style_from_the_team_asks_then_opens_the_active_style()
    {
        var page = StylesPage("Shared style");
        _dialogs.ConfirmAnswer = _ => false;
        page.Find("[data-testid=style-unpublish]").Click();
        Assert.Contains("“Shared style”", Assert.Single(_dialogs.Confirms).Message);
        Assert.Empty(Sent(TeamContentActions.UnpublishStyle));

        _dialogs.ConfirmAnswer = _ => true;
        _admin.ContentAnswer = r => { if (r.Action == TeamContentActions.UnpublishStyle) _styles = _styles.Take(1).ToArray(); return new() { Ok = true }; };
        page.Find("[data-testid=style-unpublish]").Click();
        page.WaitForAssertion(() => Assert.Equal("Removed “Shared style” from the team.", page.Find("[data-testid=styles-status]").TextContent));
        Assert.Equal("Khamis Style", page.Find("[data-testid=style-name]").TextContent);
    }

    [Fact]
    public async Task Whoever_used_a_removed_team_style_goes_back_to_the_default_and_is_told_once()
    {
        var store = Services.GetRequiredService<IProfileStore>();
        await store.ListAsync();
        await store.SetActiveIdAsync("engine:Shared style");
        var changes = 0;
        store.ActiveStyleChanged += () => changes++;
        Assert.Equal("engine:Shared style", await store.GetActiveIdAsync());

        // a listing that fails proves nothing
        var answer = _bridge.RequestAnswer;
        _bridge.RequestAnswer = (type, request) => type == MessageTypes.ProfileList ? new ProfileListResponse { Profiles = null! } : answer!(type, request);
        await store.ListAsync();
        Assert.Equal("engine:Shared style", await store.GetActiveIdAsync());
        _bridge.RequestAnswer = answer;

        _styles = _styles.Take(1).ToArray();
        await store.ListAsync();
        var both = await Task.WhenAll(store.GetActiveIdAsync(), store.GetActiveIdAsync());
        Assert.Equal(new[] { "builtin.khamis", "builtin.khamis" }, both);
        Assert.Equal("builtin.khamis", await store.GetActiveIdAsync());
        var (text, kind) = Assert.Single(_notifications.Sent);
        Assert.Equal("The style “Shared style” is gone: it was removed from the team or deleted. Format now uses “Khamis Style”.", text);
        Assert.Equal(NotificationKind.Warning, kind);
        Assert.Equal(1, changes);   // the choice follows the account, so the account hears of it
    }

    [Fact]
    public async Task Outside_Team_mode_the_chosen_style_is_kept_for_the_engine_that_has_it()
    {
        _bridge.LastHandshake = new();
        var store = Services.GetRequiredService<IProfileStore>();
        await store.SetActiveIdAsync("engine:On another engine");
        await store.ListAsync();
        Assert.Equal("engine:On another engine", await store.GetActiveIdAsync());
        Assert.Empty(_notifications.Sent);
    }
}
