using System.Text;
using System.Text.Json.Nodes;
using AkmlSql.Core.Ipc;
using AkmlSql.Core.Ipc.Messages;
using AkmlSql.Core.Team;
using AkmlSql.Engine.Team.Content;
using AkmlSql.Engine.Tests.Pairing;
using AkmlSql.Engine.Tests.Team.Handlers;
using Xunit;

namespace AkmlSql.Engine.Tests.Team.Content;

[Collection(BridgeConnectionCollection.Name)]
public sealed class PreferenceStoreTests : IDisposable
{
    private readonly TeamEngineHarness _h = new();
    public void Dispose() => _h.Dispose();
    private PreferencesResponse Call(PreferencesRequest request, AkmlSql.Engine.Team.Sessions.TeamPrincipal? caller = null)
    {
        var result = _h.Send<PreferencesRequest,PreferencesResponse>(caller ?? _h.OwnerSession, MessageTypes.PreferencesRequest, request);
        Assert.NotNull(result); return result;
    }
    [Fact]
    public void A_document_round_trips_and_the_last_writer_wins_even_with_an_old_base()
    {
        Assert.Null(Call(new()).Json);
        const string first = "{\"sections\":{\"general\":{\"theme\":\"Dark\"}}}";
        const string second = "{\"sections\":{\"queries\":{\"maxRows\":25}}}";
        var one = Call(new() { Action = "set", Json = first });
        Assert.True(one.Ok); Assert.Equal(first, one.Json); Assert.Equal(_h.Kit.Now, one.UpdatedUtc);
        _h.Kit.Advance(TimeSpan.FromSeconds(1));
        var two = Call(new() { Action = "set", Json = second, BaseUpdatedUtc = one.UpdatedUtc - TimeSpan.FromDays(1) });
        Assert.True(two.Ok); Assert.Equal(second, two.Json); Assert.Equal(two.UpdatedUtc, Call(new()).UpdatedUtc);
        Assert.Equal(second, Call(new()).Json);
    }
    [Fact]
    public async Task Concurrent_writers_receive_the_document_and_timestamp_each_committed()
    {
        var preferences = _h.Team.Preferences;
        var documents = Enumerable.Range(1, 16).Select(i => $"{{\"writer\":{i}}}").ToArray();
        var saves = documents.Select(json => Task.Run(() =>
            preferences.Set("owner", PreferenceKeys.Settings, json))).ToArray();
        var replies = await Task.WhenAll(saves);

        Assert.All(replies, reply => Assert.True(reply.Ok));
        Assert.Equal(documents, replies.Select(reply => reply.Json));
        Assert.Equal(replies.Length, replies.Select(reply => reply.UpdatedUtc).Distinct().Count());
        var latest = replies.MaxBy(reply => reply.UpdatedUtc)!;
        Assert.Equal(latest.Json, preferences.Get("owner").Json);
    }

    // ---- UI test 2026-12-29, ST-1: a browser saves only the settings that were changed in it.

    private const string Stored = """{"format":"akmlsql-web-settings","version":2,"sections":{"editor":{"fontSize":14,"wordWrap":false},"queries":{"maxRows":777,"newer":true},"codeAnalysis":{"ruleOverrides":{"PE001":"off","BP001":"error"}},"laterSection":{"x":1}},"later":[1]}""";
    private const string OldCopy = """{"format":"akmlsql-web-settings","version":1,"sections":{"editor":{"fontSize":14,"wordWrap":true},"queries":{"maxRows":1000}}}""";
    private static void SameJson(string expected, string? actual) =>
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(expected), JsonNode.Parse(actual!)), $"expected {expected}\ngot {actual}");

    [Fact]
    public void A_patch_changes_only_what_it_names_and_the_reply_is_the_stored_document()
    {
        var before = Call(new() { Action = "set", Json = Stored });
        _h.Kit.Advance(TimeSpan.FromSeconds(1));
        var reply = Call(new() { Action = "set", Json = OldCopy, Patch = """{"editor":{"wordWrap":true},"codeAnalysis":{"ruleOverrides":{"PE001":null}}}""" });
        Assert.True(reply.Ok);
        SameJson("""{"format":"akmlsql-web-settings","version":2,"sections":{"editor":{"fontSize":14,"wordWrap":true},"queries":{"maxRows":777,"newer":true},"codeAnalysis":{"ruleOverrides":{"BP001":"error"}},"laterSection":{"x":1}},"later":[1]}""", reply.Json);
        Assert.True(reply.UpdatedUtc > before.UpdatedUtc);
        var stored = Call(new());
        Assert.Equal(reply.Json, stored.Json); Assert.Equal(reply.UpdatedUtc, stored.UpdatedUtc);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("""{"mine":true}""")]
    public void A_patch_with_no_settings_document_to_go_into_stores_the_whole_one(string? stored)
    {
        if (stored != null) Assert.True(Call(new() { Action = "set", Json = stored }).Ok);
        var reply = Call(new() { Action = "set", Json = OldCopy, Patch = """{"editor":{"wordWrap":true}}""" });
        Assert.True(reply.Ok); Assert.Equal(OldCopy, reply.Json); Assert.Equal(OldCopy, Call(new()).Json);
    }

    [Fact]
    public void A_patch_that_is_no_object_or_makes_the_document_too_large_keeps_the_previous_document()
    {
        Assert.True(Call(new() { Action = "set", Json = Stored }).Ok);
        foreach (var patch in new[] { "{broken", "[]", "null", "", """{"editor":{"a":1,"a":2}}""", "{\"editor\":{\"x\":\"" + new string('x', PreferenceStore.MaxBytes - 30) + "\"}}" })
        {
            var reply = Call(new() { Action = "set", Json = OldCopy, Patch = patch });
            Assert.False(reply.Ok); Assert.Equal(Stored, reply.Json);
        }
        Assert.Equal(Stored, Call(new()).Json);
    }

    [Fact]
    public async Task Patches_sent_at_the_same_time_are_all_kept()
    {
        var preferences = _h.Team.Preferences;
        Assert.True(preferences.Set("owner", PreferenceKeys.Settings, Stored).Ok);
        var replies = await Task.WhenAll(Enumerable.Range(1, 16).Select(i => Task.Run(() =>
            preferences.Set("owner", PreferenceKeys.Settings, OldCopy, $"{{\"codeAnalysis\":{{\"ruleOverrides\":{{\"R{i}\":\"off\"}}}}}}"))));
        Assert.All(replies, reply => Assert.True(reply.Ok));
        var rules = JsonNode.Parse(preferences.Get("owner").Json!)!["sections"]!["codeAnalysis"]!["ruleOverrides"]!.AsObject();
        Assert.Equal(18, rules.Count);
    }

    [Fact]
    public void The_limit_counts_UTF8_bytes_and_invalid_writes_keep_the_previous_document()
    {
        var json = "{\"value\":\"" + new string('x', 1_048_564) + "\"}";
        Assert.Equal(1_048_576, Encoding.UTF8.GetByteCount(json));
        Assert.True(Call(new() { Action = "set", Json = json }).Ok);
        Assert.False(Call(new() { Action = "set", Json = json + " " }).Ok);
        Assert.False(Call(new() { Action = "set", Json = "{\"value\":\"" + new string('€', 400_000) + "\"}" }).Ok);
        Assert.False(Call(new() { Action = "set", Json = "{broken" }).Ok);
        Assert.False(Call(new() { Action = "set", Key = "aiKeys", Json = "{}" }).Ok);
        Assert.Equal(json, Call(new()).Json);
    }
    [Fact]
    public void Accounts_are_isolated_and_deletion_removes_their_document()
    {
        var (id, ana, _) = _h.SignedInUser("ana", BuiltInRoles.Developer);
        Assert.True(Call(new() { Action = "set", Json = "{\"mine\":true}" }, ana).Ok);
        Assert.Null(Call(new()).Json);
        Assert.True(_h.Send<UserAdminRequest,UserAdminResponse>(_h.OwnerSession, MessageTypes.UserAdminRequest,
            new() { Action = UserAdminActions.Delete, UserId = id, DeletePrivateQueries = true })!.Ok);
        using var connection = _h.Team.Store.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM preferences WHERE user_id=$u";
        command.Parameters.AddWithValue("$u", id);
        Assert.Equal(0L, command.ExecuteScalar());
    }
}
