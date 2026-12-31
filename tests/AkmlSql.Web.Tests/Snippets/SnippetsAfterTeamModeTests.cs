using AkmlSql.Core.Ipc.Messages;
using AkmlSql.Web.Services;
using AkmlSql.Web.Tests.Bridge;
using Xunit;

namespace AkmlSql.Web.Tests.Snippets;

/// <summary>
/// UI test 2026-12-29, RT-14: the snippets of the owner's account wait on the server while Team mode is off. The browser shows its own again,
/// and saving or deleting one of those did the same to the account's.
/// </summary>
public sealed class SnippetsAfterTeamModeTests
{
    [Theory]
    [InlineData(TeamStates.Off, 0)]
    [InlineData(TeamStates.Never, 2)]   // no account whose snippets could be replaced
    [InlineData(null, 2)]
    public async Task A_save_and_a_delete_reach_the_server_only_before_Team_mode_was_used(string? state, int sent)
    {
        int requests = 0;
        var bridge = new FakeEngineBridge
        {
            EngineCapabilities = new[] { "snippets.write" },
            LastHandshake = new() { TeamMode = state },
            RequestAnswer = (_, request) =>
            {
                if (request is SnippetSaveRequest or SnippetDeleteRequest) requests++;
                return request is SnippetSaveRequest ? new SnippetSaveResponse { Success = true } : new SnippetDeleteResponse { Success = true };
            },
        };
        bridge.SetState(BridgeState.Open);
        var store = new SnippetStore(new InMemoryIndexedDbAdapter(), bridge);

        await store.SaveAsync(new WebSnippet { Metadata = new() { Id = "zza", Shortcode = "zza", Title = "First" }, Body = new[] { "SELECT 1;" } });
        Assert.NotNull(await store.GetByIdAsync("zza"));
        await store.DeleteAsync("zza");

        Assert.Null(await store.GetByIdAsync("zza"));
        Assert.Equal(sent, requests);
    }
}
