using System.Text;
using AkmlSql.Core.Ipc;
using AkmlSql.Core.Ipc.Messages;
using AkmlSql.Core.Team;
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
