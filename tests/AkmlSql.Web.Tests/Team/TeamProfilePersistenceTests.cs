using AkmlSql.Core.Ipc;
using AkmlSql.Core.Ipc.Messages;
using AkmlSql.Core.Team;
using AkmlSql.Formatting.Profiles;
using AkmlSql.Formatting.SqlPrompt;
using AkmlSql.Web.Services;
using AkmlSql.Web.Tests.Bridge;
using Xunit;

namespace AkmlSql.Web.Tests.Team;

public sealed class TeamProfilePersistenceTests
{
    private static FakeEngineBridge Engine()
    {
        var files = new Dictionary<string,string>();
        var engine = new FakeEngineBridge { LastHandshake = new() { TeamMode = TeamStates.On }, EngineCapabilities = new[] { "styles.sqlprompt.v1" } };
        engine.SetState(BridgeState.Open);
        engine.RequestAnswer = (type, request) =>
        {
            if (request is ProfileSaveRequest save) { files[save.Name] = save.ProfileJson; return new ProfileSaveResponse { Success = true }; }
            if (request is ProfileGetRequest get) return files.TryGetValue(get.Name, out var json)
                ? new ProfileGetResponse { Success = true, Name = get.Name, ProfileJson = json, Source = "user", HasBuiltIn = get.Name == "Khamis Style", IsCustomizedBuiltIn = get.Name == "Khamis Style" }
                : new ProfileGetResponse { Success = false };
            if (request is ProfileListRequest) return new ProfileListResponse { Profiles = files.Keys.Select(n => new ProfileInfo { Name = n, Source = "user", IsCustomizedBuiltIn = n == "Khamis Style" }).ToArray() };
            return null;
        };
        return engine;
    }
    [Fact]
    public async Task Editing_a_built_in_uses_an_engine_override_that_a_second_browser_reads()
    {
        var engine = Engine(); var db = new InMemoryIndexedDbAdapter(); var first = new ProfileStore(db, engine);
        var document = (await first.GetDocumentAsync("builtin.khamis"))!;
        document.Set("lists.placeCommasBeforeItems", "true");
        var saved = await first.SaveDocumentAsync("builtin.khamis", document);
        Assert.Equal("builtin.khamis", saved.Id);
        Assert.Contains(MessageTypes.ProfileSave, engine.Requests.Select(r => r.Type));
        Assert.Empty(await db.ListAsync(StoreNames.Profiles));
        var second = new ProfileStore(new InMemoryIndexedDbAdapter(), engine);
        Assert.Equal("true", (await second.GetDocumentAsync("builtin.khamis"))!.Get("lists.placeCommasBeforeItems"));
    }
    [Fact]
    public async Task The_profile_save_interface_stores_content_on_the_engine_and_normalizes_the_active_identifier()
    {
        var engine = Engine(); var db = new InMemoryIndexedDbAdapter(); var profiles = new ProfileStore(db, engine);
        var style = new FormattingProfile(); style.Metadata.Name = "Mine interface";
        await profiles.SaveAsync("local-id", style);
        Assert.Contains(MessageTypes.ProfileSave, engine.Requests.Select(r => r.Type));
        Assert.Empty(await db.ListAsync(StoreNames.Profiles));
        Assert.Equal("Mine interface", (await profiles.GetAsync("local-id"))!.Name);
        await profiles.SetActiveIdAsync("local-id");
        Assert.Equal("engine:Mine interface", await profiles.GetActiveIdAsync());
    }
}
