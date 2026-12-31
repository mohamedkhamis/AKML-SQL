using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using AkmlSql.Web.Services;
using Xunit;

namespace AkmlSql.Web.Tests.Ai;

/// <summary>
/// UI test 2026-12-29 (AI-5, AI-6): HTTP 200 is not an answer. Test connection says Connected only for a reply in the provider's
/// own shape, and a call that gets a login page, no text or no reply at all fails with a sentence the user can act on.
/// The body itself is never quoted (review WEB-21).
/// </summary>
public sealed class AiNoAnswerTests
{
    private const string Html = "<html><body>Welcome to the proxy login page</body></html>";
    private const string ErrorBody = "{\"error\":\"Unexpected endpoint or method. (POST /chat/completions). Returning 200 anyway\"}";
    private const string CodedErrorBody = "{\"error\":{\"message\":\"echoed prompt\",\"code\":\"model_not_loaded\"}}";

    /// <summary>Answers every request with one body, or never answers.</summary>
    private sealed class Handler : HttpMessageHandler
    {
        private readonly string? _body;
        public Handler(string? body) => _body = body;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            if (_body == null) await Task.Delay(Timeout.Infinite, ct);
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(_body!, Encoding.UTF8, "text/html") };
        }
    }

    private static async Task<(AiClientFactory Client, AiProviderConfig Agent)> ClientAsync(string? body, string provider = "custom", TimeSpan? timeout = null)
    {
        var vault = new AiKeyVault(new InMemoryIndexedDbAdapter(), new InMemoryWebCryptoWrapper());
        var agent = new AiProviderConfig
        {
            Id = "a1", ProviderId = provider, DisplayName = "Mine", Model = "m",
            Endpoint = provider == "custom" ? "http://127.0.0.1:8000/v1" : null,
        };
        await vault.SaveAgentAsync(agent, "key");
        var http = new HttpClient(new Handler(body));
        if (timeout != null) http.Timeout = timeout.Value;
        return (new AiClientFactory(vault, http, new DiagnosticsRingBuffer(new InMemoryIndexedDbAdapter())), agent);
    }

    private static async Task<AiStreamException> StreamFailureAsync(AiClientFactory client, CancellationToken ct = default) =>
        await Assert.ThrowsAsync<AiStreamException>(async () =>
        {
            await foreach (var _ in client.StreamAsync("a1", new AiChatRequest { UserPrompt = "q" }, ct)) { }
        });

    // ── AI-5: Test connection ───────────────────────────────────────────────────────

    [Theory]
    [InlineData("custom", Html)]
    [InlineData("custom", ErrorBody)]
    [InlineData("custom", CodedErrorBody)]
    [InlineData("custom", "{\"choices\":[{\"mess")]
    [InlineData("custom", "")]
    [InlineData("custom", "{\"status\":\"ok\"}")]
    [InlineData("custom", "{\"choices\":[]}")]
    [InlineData("custom", "[1,2]")]
    [InlineData("custom", "\"OK\"")]
    [InlineData("anthropic", Html)]
    [InlineData("anthropic", "")]
    [InlineData("anthropic", "{\"choices\":[{\"message\":{\"content\":\"OK\"}}]}")]
    public async Task A_reply_that_is_not_an_AI_answer_fails_the_test(string provider, string body)
    {
        var (client, agent) = await ClientAsync(body, provider);

        var result = await client.TestAsync(agent, null, CancellationToken.None);

        Assert.False(result.Success, result.Message);
        Assert.Contains(provider == "custom" ? "http://127.0.0.1:8000" : "https://api.anthropic.com", result.Message);
        Assert.Contains("Check the endpoint", result.Message);
        Assert.DoesNotContain("proxy login", result.Message);
        Assert.DoesNotContain("echoed prompt", result.Message);
    }

    [Fact]
    public async Task The_error_code_of_a_200_error_is_named()
    {
        var (client, agent) = await ClientAsync(CodedErrorBody);
        Assert.Contains("model_not_loaded", (await client.TestAsync(agent, null, CancellationToken.None)).Message);
    }

    [Theory]
    [InlineData("custom", "{\"choices\":[{\"message\":{\"content\":\"OK\"},\"finish_reason\":\"stop\"}]}")]
    [InlineData("custom", "{\"error\":null,\"choices\":[{\"message\":{\"content\":\"OK\"}}]}")]
    [InlineData("custom", "{\"choices\":[{\"message\":{\"content\":[{\"type\":\"text\",\"text\":\"OK\"}]}}]}")]
    // The test asks for a few tokens only: a reasoning model spends them on thinking and has no text yet. It works all the same.
    [InlineData("custom", "{\"choices\":[{\"message\":{\"role\":\"assistant\",\"content\":null},\"finish_reason\":\"length\"}]}")]
    [InlineData("custom", "{\"choices\":[{\"finish_reason\":\"length\"}]}")]
    [InlineData("anthropic", "{\"content\":[{\"type\":\"text\",\"text\":\"OK\"}],\"stop_reason\":\"end_turn\"}")]
    [InlineData("anthropic", "{\"content\":[],\"stop_reason\":\"max_tokens\"}")]
    public async Task An_AI_answer_passes_the_test(string provider, string body)
    {
        var (client, agent) = await ClientAsync(body, provider);

        var result = await client.TestAsync(agent, null, CancellationToken.None);

        Assert.True(result.Success, result.Message);
        Assert.StartsWith("Connected", result.Message);
    }

    [Theory]
    [InlineData("custom", "{\"choices\":[{\"message\":{\"content\":\" \"},\"finish_reason\":\"stop\"}]}")]
    [InlineData("anthropic", "{\"content\":[],\"stop_reason\":\"end_turn\"}")]
    public async Task A_finished_answer_with_no_text_fails_the_test(string provider, string body)
    {
        var (client, agent) = await ClientAsync(body, provider);

        var result = await client.TestAsync(agent, null, CancellationToken.None);

        Assert.False(result.Success);
        Assert.Contains("empty answer", result.Message);
    }

    [Fact]
    public async Task A_buffered_call_never_returns_a_page_as_the_answer()
    {
        // Ghost text would have offered the login page as SQL.
        var (client, _) = await ClientAsync(Html);
        var ex = await Assert.ThrowsAsync<AiStreamException>(() => client.SendAsync("a1", new AiChatRequest { UserPrompt = "q" }, CancellationToken.None));
        Assert.Equal(AiStreamFailure.NotAnAnswer, ex.Failure);
    }

    // ── AI-6: Chat and Actions ──────────────────────────────────────────────────────

    [Theory]
    [InlineData("custom", Html)]
    [InlineData("custom", ErrorBody)]
    [InlineData("custom", "")]
    [InlineData("anthropic", Html)]
    public async Task A_stream_without_a_single_event_is_not_an_AI_answer(string provider, string body)
    {
        var (client, _) = await ClientAsync(body, provider);
        var ex = await StreamFailureAsync(client);
        Assert.Equal(AiStreamFailure.NotAnAnswer, ex.Failure);
        Assert.Contains("Check the endpoint", ex.Message);
    }

    [Theory]
    [InlineData("custom", "data: {\"choices\":[{\"delta\":{},\"finish_reason\":\"stop\"}]}\n\ndata: [DONE]\n\n")]
    [InlineData("custom", "data: {\"choices\":[{\"delta\":{\"content\":\"\\n\"}}]}\n\ndata: [DONE]\n\n")]
    [InlineData("anthropic", "data: {\"type\":\"message_stop\"}\n\n")]
    public async Task A_stream_that_ends_without_text_is_an_empty_answer(string provider, string body)
    {
        var (client, _) = await ClientAsync(body, provider);
        var ex = await StreamFailureAsync(client);
        Assert.Equal(AiStreamFailure.Empty, ex.Failure);
        Assert.Equal("The provider sent an empty answer.", ex.Message);
    }

    // Three servers with a reply of their own. Test connection says what Chat will do (review of the fixes).
    private const string AlwaysStreams = "data: {\"choices\":[{\"delta\":{\"content\":\"An \"}}]}\n\ndata: {\"choices\":[{\"delta\":{\"content\":\"answer\"},\"finish_reason\":\"stop\"}]}\n\ndata: [DONE]\n\n";
    private const string NeverStreams = "{\n  \"choices\": [ { \"message\": { \"content\": \"An answer\" }, \"finish_reason\": \"stop\" } ]\n}";
    private const string NullError = "data: {\"error\":null,\"choices\":[{\"delta\":{\"content\":\"An answer\"},\"finish_reason\":\"stop\"}]}\n\ndata: [DONE]\n\n";
    private const string NullParts = "data: {\"choices\":null}\n\ndata: {\"choices\":[{\"delta\":null}]}\n\ndata: {\"choices\":[{\"delta\":{\"content\":\"An answer\"},\"finish_reason\":\"stop\"}]}\n\n";

    [Theory]
    [InlineData("custom", AlwaysStreams)]
    [InlineData("custom", NeverStreams)]
    [InlineData("custom", NullError)]
    [InlineData("custom", NullParts)]
    [InlineData("anthropic", "event: content_block_delta\ndata: {\"type\":\"content_block_delta\",\"delta\":{\"type\":\"text_delta\",\"text\":\"An answer\"}}\n\ndata: {\"type\":\"message_stop\"}\n\n")]
    public async Task The_test_the_stream_and_the_buffered_call_agree_on_what_an_answer_is(string provider, string body)
    {
        var (client, agent) = await ClientAsync(body, provider);
        var request = new AiChatRequest { UserPrompt = "q" };

        var test = await client.TestAsync(agent, null, CancellationToken.None);
        Assert.True(test.Success, test.Message);
        var text = string.Empty;
        await foreach (var token in client.StreamAsync("a1", request, CancellationToken.None)) text += token;
        Assert.Equal("An answer", text);
        Assert.Equal("An answer", await client.SendAsync("a1", request, CancellationToken.None));
    }

    [Theory]
    [InlineData("data: {\"choices\":[{\"delta\":{\"content\":\"An \"}}]}\n\n", false, "broke off")]   // Chat calls it incomplete
    [InlineData("data: {\"error\":{\"code\":\"overloaded\"}}\n\n", false, "overloaded")]
    [InlineData("data: {\"choices\":[{\"delta\":{},\"finish_reason\":\"stop\"}]}\n\n", false, "empty answer")]
    [InlineData("data: {\"choices\":[{\"delta\":{},\"finish_reason\":\"length\"}]}\n\n", true, "Connected")]   // the tokens went into its reasoning
    public async Task The_test_reads_a_stream_as_strictly_as_Chat_does(string body, bool success, string says)
    {
        var (client, agent) = await ClientAsync(body);
        var test = await client.TestAsync(agent, null, CancellationToken.None);
        Assert.Equal(success, test.Success);
        Assert.Contains(says, test.Message);
    }

    [Fact]
    public async Task A_provider_that_never_answers_times_out_as_a_failure_not_as_a_cancellation()
    {
        var (client, _) = await ClientAsync(body: null, timeout: TimeSpan.FromSeconds(1));

        var ex = await StreamFailureAsync(client);

        Assert.Equal(AiStreamFailure.TimedOut, ex.Failure);
        Assert.StartsWith("No answer from the provider after 1 second.", ex.Message);
        var buffered = await Assert.ThrowsAsync<AiStreamException>(() => client.SendAsync("a1", new AiChatRequest { UserPrompt = "q" }, CancellationToken.None));
        Assert.Equal(AiStreamFailure.TimedOut, buffered.Failure);
    }

    [Fact]
    public async Task A_call_the_user_stops_is_a_cancellation()
    {
        var (client, _) = await ClientAsync(body: null);
        using var cts = new CancellationTokenSource(50);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
        {
            await foreach (var _ in client.StreamAsync("a1", new AiChatRequest { UserPrompt = "q" }, cts.Token)) { }
        });
    }
}
