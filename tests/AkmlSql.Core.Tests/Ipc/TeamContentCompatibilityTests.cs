using System.Linq;
using AkmlSql.Core.Ipc.Messages;
using MessagePack;
using Xunit;

namespace AkmlSql.Core.Tests.Ipc;

public sealed class TeamContentCompatibilityTests
{
    [Fact]
    public void An_old_snippet_request_stays_compact_and_the_manager_flag_is_appended()
    {
        var old = MessagePackSerializer.Serialize(new object?[] { "q", "any", false, 0, null, 1 });
        var request = MessagePackSerializer.Deserialize<SnippetListRequest>(old);
        Assert.Equal("q", request.Query); Assert.Equal(1, request.Kind); Assert.False(request.IncludeContent);
        request.IncludeContent = true;
        var slots = MessagePackSerializer.Deserialize<object[]>(MessagePackSerializer.Serialize(request));
        Assert.Equal(7, slots.Length); Assert.Equal(true, slots[6]);
    }

    [Fact]
    public void An_old_snippet_summary_keeps_its_fields_and_content_is_appended_when_requested()
    {
        var summary = new SnippetInfo { Id = "s", Shortcode = "q", Name = "Shared", Source = 2,
            Variables = new[] { new SnippetVariableInfo { Name = "table", Default = "dbo.Example" } }, SnippetJson = "{}" };
        var slots = MessagePackSerializer.Deserialize<object[]>(MessagePackSerializer.Serialize(summary));
        Assert.Equal(11, slots.Length); Assert.Equal("{}", slots[10]);
        var old = MessagePackSerializer.Deserialize<SnippetInfo>(MessagePackSerializer.Serialize(slots.Take(10).ToArray()));
        Assert.Equal("s", old.Id); Assert.Equal("q", old.Shortcode); Assert.Equal("Shared", old.Name);
        Assert.Equal(2, old.Source); Assert.Equal("dbo.Example", Assert.Single(old.Variables).Default); Assert.Null(old.SnippetJson);
    }

    [Fact]
    public void A_pre_Team_profile_response_defaults_to_the_existing_editable_behavior()
    {
        var legacy = MessagePackSerializer.Serialize(new object?[] { true, null, "Mine", "{}", false, false, false, "{}", true });
        var response = MessagePackSerializer.Deserialize<ProfileGetResponse>(legacy);
        Assert.Equal("Mine", response.Name); Assert.True(response.IsSqlPromptStyle);
        Assert.Null(response.Source); Assert.False(response.IsReadOnly);
    }
}
