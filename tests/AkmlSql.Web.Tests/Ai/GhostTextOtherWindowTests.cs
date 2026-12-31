using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using AkmlSql.Web.Services;
using Xunit;

namespace AkmlSql.Web.Tests.Ai;

/// <summary>
/// UI test 2026-12-29 (CA-1): ghost text worked with the AI settings its window had read first. "Fully local", or ghost text turned off,
/// in another window of the browser did not stop it: this window went on sending SQL to the cloud agent. The choice that is stored when
/// a request leaves decides, and the same goes for the agent. Two stores over one database stand for the two windows.
/// </summary>
public sealed class GhostTextOtherWindowTests
{
    private readonly CountingAdapter _db = new();
    private readonly AiFeatureSettingsStore _here;
    private readonly AiFeatureSettingsStore _otherWindow;
    private readonly AiKeyVault _vault;
    private readonly AiPreference _preference;
    private readonly Provider _provider = new();
    private readonly SchemaByMode _schema;
    private readonly AiGhostTextService _ghost;
    private DateTimeOffset _now = DateTimeOffset.UnixEpoch;

    public GhostTextOtherWindowTests()
    {
        _here = new AiFeatureSettingsStore(_db);
        _otherWindow = new AiFeatureSettingsStore(_db);
        _vault = new AiKeyVault(_db, new InMemoryWebCryptoWrapper());
        _preference = new AiPreference(_db);
        _schema = new SchemaByMode(_here);
        var client = new AiClientFactory(_vault, new HttpClient(_provider), new FakeDiagnosticsRingBuffer());
        _ghost = new AiGhostTextService(client, _preference, _schema, _here, () => _now);
    }

    private async Task SetUpAsync(string provider = "anthropic")
    {
        await _vault.SaveAgentAsync(Agent("a1", provider), "test-key");
        await _vault.SaveAgentAsync(Agent("a2", provider), "test-key");
        await _preference.SetActiveAsync("a1");
        await _otherWindow.SetAsync(new AiFeatureSettings { GhostTextEnabled = true });
        Assert.NotNull(await _ghost.CompleteAsync("SELECT 1 FROM ", CancellationToken.None));   // this window has read it all
        Assert.Equal(1, _provider.Requests);
        _now = _now.AddSeconds(10);
    }

    private static AiProviderConfig Agent(string id, string provider, bool on = true) =>
        new() { Id = id, ProviderId = provider, DisplayName = id, Model = "m", Enabled = on };

    private Task<string?> TypeAsync(string text = "SELECT 2 FROM ")
    {
        _now = _now.AddSeconds(10);
        return _ghost.CompleteAsync(text, CancellationToken.None);
    }

    private async Task ChooseInTheOtherWindowAsync(Action<AiFeatureSettings> change)
    {
        await _otherWindow.ReloadAsync();
        var settings = await _otherWindow.GetAsync();
        change(settings);
        await _otherWindow.SetAsync(settings);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Fully_local_chosen_in_another_window_stops_the_cloud_agent(bool forGhostTextOnly)
    {
        await SetUpAsync();
        await ChooseInTheOtherWindowAsync(s =>
        {
            if (forGhostTextOnly) s.FeatureModeOverrides["ghosttext"] = AiPrivacyMode.FullyLocal;
            else s.GlobalDefaultMode = AiPrivacyMode.FullyLocal;
        });

        Assert.Null(await TypeAsync());
        Assert.Null(await TypeAsync("SELECT 3 FROM "));

        Assert.Equal(1, _provider.Requests);
        Assert.Equal(1, _ghost.SessionRequestCount);

        await ChooseInTheOtherWindowAsync(s => { s.FeatureModeOverrides.Clear(); s.GlobalDefaultMode = AiPrivacyMode.FullSchema; });
        await TypeAsync("SELECT 4 FROM ");
        Assert.NotNull(await TypeAsync("SELECT 5 FROM "));   // allowed again: this window needs no reload for it
    }

    [Fact]
    public async Task Ghost_text_turned_off_in_another_window_sends_nothing_and_turned_on_again_it_works_again()
    {
        await SetUpAsync();
        await ChooseInTheOtherWindowAsync(s => s.GhostTextEnabled = false);

        Assert.Null(await TypeAsync());
        Assert.Null(await TypeAsync("SELECT 3 FROM "));
        Assert.Equal(1, _provider.Requests);

        await ChooseInTheOtherWindowAsync(s => s.GhostTextEnabled = true);
        await TypeAsync("SELECT 4 FROM ");
        Assert.NotNull(await TypeAsync("SELECT 5 FROM "));
    }

    /// <summary>This window kept a setting its browser refused (full storage): the other window's later choice counts here all the same.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Fully_local_chosen_after_this_window_kept_a_refused_setting_stops_the_cloud_agent(bool forGhostTextOnly)
    {
        await SetUpAsync();
        var here = new AiFeatureSettingsStore(new AkmlSql.Web.Services.Settings.SettingsStorage(_db, new NotificationService()));
        var client = new AiClientFactory(_vault, new HttpClient(_provider), new FakeDiagnosticsRingBuffer());
        var ghost = new AiGhostTextService(client, _preference, new SchemaByMode(here), here, () => _now);
        _db.IsFull = true;
        await here.UpdateAsync(s => s.FeatureModeOverrides["chat"] = AiPrivacyMode.SchemaNamesOnly);
        _db.IsFull = false;
        await ChooseInTheOtherWindowAsync(s =>
        {
            if (forGhostTextOnly) s.FeatureModeOverrides["ghosttext"] = AiPrivacyMode.FullyLocal;
            else s.GlobalDefaultMode = AiPrivacyMode.FullyLocal;
        });

        _now = _now.AddSeconds(10);
        Assert.Null(await ghost.CompleteAsync("SELECT 2 FROM ", CancellationToken.None));
        _now = _now.AddSeconds(10);
        Assert.Null(await ghost.CompleteAsync("SELECT 3 FROM ", CancellationToken.None));

        Assert.Equal(1, _provider.Requests);
    }

    /// <summary>How much of the schema leaves is a privacy choice too: a text built under the old one is not sent.</summary>
    [Fact]
    public async Task Less_schema_chosen_in_another_window_counts_for_the_next_request()
    {
        await SetUpAsync();
        await ChooseInTheOtherWindowAsync(s => s.GlobalDefaultMode = AiPrivacyMode.NoSchema);

        await TypeAsync();
        Assert.NotNull(await TypeAsync("SELECT 3 FROM "));   // from the next pause on it goes on, without the schema

        Assert.Contains("schema:FullSchema", _provider.Bodies[0]);
        Assert.All(_provider.Bodies.GetRange(1, _provider.Bodies.Count - 1), b => Assert.DoesNotContain("schema:FullSchema", b));
    }

    [Fact]
    public async Task An_agent_turned_off_in_another_window_is_not_asked()
    {
        await SetUpAsync();
        await _vault.SaveAgentAsync(Agent("a1", "anthropic", on: false), null);
        Assert.Null(await TypeAsync());
        Assert.Equal(1, _provider.Requests);
    }

    [Fact]
    public async Task An_agent_deleted_or_made_inactive_in_another_window_is_not_asked()
    {
        await SetUpAsync();
        await _preference.SetActiveAsync(string.Empty);
        Assert.Null(await TypeAsync());

        await _preference.SetActiveAsync("a1");
        await _vault.RemoveAsync("a1");
        Assert.Null(await TypeAsync("SELECT 3 FROM "));
        Assert.Equal(1, _provider.Requests);
    }

    [Fact]
    public async Task The_choice_is_read_once_per_request_and_not_for_an_answer_that_is_here_already()
    {
        await SetUpAsync();
        _db.SettingsReads = 0;

        Assert.NotNull(await TypeAsync());
        Assert.Equal(1, _db.SettingsReads);
        Assert.NotNull(await TypeAsync());   // the same text: answered from the cache
        Assert.NotNull(await _ghost.CompleteAsync("SELECT 3 FROM ", CancellationToken.None));
        Assert.Equal(2, _db.SettingsReads);
        Assert.Null(await _ghost.CompleteAsync("SELECT 4 FROM ", CancellationToken.None));   // too soon: nothing is sent
        Assert.Equal(2, _db.SettingsReads);
    }

    private sealed class SchemaByMode(IAiFeatureSettings settings) : IAiSchemaContextProvider
    {
        public async Task<string> GetSchemaTextAsync(string featureId, string? promptOrSql, CancellationToken ct) =>
            "schema:" + await settings.ResolveModeAsync(featureId);
    }

    private sealed class Provider : HttpMessageHandler
    {
        public List<string> Bodies { get; } = new();
        public int Requests => Bodies.Count;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Bodies.Add(await request.Content!.ReadAsStringAsync(ct));
            return new(HttpStatusCode.OK) { Content = new StringContent("""{"content":[{"type":"text","text":"Orders o"}]}""") };
        }
    }

    private sealed class CountingAdapter : IIndexedDbAdapter
    {
        private readonly InMemoryIndexedDbAdapter _inner = new();
        public int SettingsReads { get; set; }

        public Task<string?> GetAsync(string store, string key)
        {
            if (store == StoreNames.AiFeatureSettings) SettingsReads++;
            return _inner.GetAsync(store, key);
        }
        public bool IsFull { get; set; }
        public Task SetAsync(string store, string key, string valueJson) => IsFull
            ? Task.FromException(new Microsoft.JSInterop.JSException("QuotaExceededError: full"))
            : _inner.SetAsync(store, key, valueJson);
        public Task DeleteAsync(string store, string key) => _inner.DeleteAsync(store, key);
        public Task<IReadOnlyList<KeyValuePair<string, string>>> ListAsync(string store) => _inner.ListAsync(store);
        public Task ClearAsync(string store) => _inner.ClearAsync(store);
    }
}
