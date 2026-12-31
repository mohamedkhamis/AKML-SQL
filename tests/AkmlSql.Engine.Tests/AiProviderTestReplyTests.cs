using System.Net;
using System.Net.Sockets;
using System.Text;
using AkmlSql.Core.Ipc;
using AkmlSql.Core.Ipc.Messages;
using AkmlSql.Engine.Ai;
using MessagePack;
using Xunit;

namespace AkmlSql.Engine.Tests.Handlers.Ai;

/// <summary>
/// UI test 2026-12-29: SSMS's Test connection against a server that answers 200 with something else than an AI answer. It
/// showed an exception name ("unexpected error (JsonReaderException)"), and an answer without text counted as a success.
/// The server is on this computer; nothing leaves it.
/// </summary>
public sealed class AiProviderTestReplyTests
{
    private const string Hello = """{"id":"1","object":"chat.completion","created":1,"model":"m","choices":[{"index":0,"finish_reason":"REASON","message":{"role":"assistant","content":TEXT}}]}""";

    private static string Answer(string text, string reason = "stop") => Hello.Replace("TEXT", text).Replace("REASON", reason);

    /// <summary>Answers one request with <paramref name="body"/> and gives the test's reply.</summary>
    private static async Task<(AiProviderTestResponse Reply, string Endpoint)> TestAsync(string body, string contentType = "application/json")
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var endpoint = $"http://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}/v1";
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var server = ServeAsync(listener, body, contentType, stop.Token);

        var message = await new AiProviderTestHandler(() => 20).HandleAsync(new RpcMessage
        {
            MessageType = MessageTypes.AiProviderTest,
            RequestId = 1,
            Payload = MessagePackSerializer.Serialize(new AiProviderTestRequest
            { Provider = "custom", Model = "m", ApiKey = "k", Endpoint = endpoint, ServiceName = "My gateway" }),
        }, stop.Token);
        stop.Cancel();
        await server;
        return (MessagePackSerializer.Deserialize<AiProviderTestResponse>(message!.Payload!), endpoint);
    }

    private static async Task ServeAsync(TcpListener listener, string body, string contentType, CancellationToken stop)
    {
        try
        {
            while (true)   // the client may try again
            {
                using var client = await listener.AcceptTcpClientAsync(stop);
                var stream = client.GetStream();
                var buffer = new byte[65536];
                var read = new StringBuilder();
                int length = -1, head = -1;
                while (length < 0 || read.Length < head + length)
                {
                    var n = await stream.ReadAsync(buffer, stop);
                    if (n == 0) break;
                    read.Append(Encoding.Latin1.GetString(buffer, 0, n));
                    var text = read.ToString();
                    if (head >= 0 || (head = text.IndexOf("\r\n\r\n", StringComparison.Ordinal)) < 0) continue;
                    head += 4;
                    var at = text.IndexOf("content-length:", StringComparison.OrdinalIgnoreCase);
                    length = at < 0 ? 0 : int.Parse(text[(at + 15)..text.IndexOf('\r', at)].Trim());
                }
                var bytes = Encoding.UTF8.GetBytes(body);
                await stream.WriteAsync(Encoding.ASCII.GetBytes(
                    $"HTTP/1.1 200 OK\r\nContent-Type: {contentType}\r\nContent-Length: {bytes.Length}\r\nConnection: close\r\n\r\n"), stop);
                await stream.WriteAsync(bytes, stop);
            }
        }
        catch (Exception ex) when (ex is OperationCanceledException or IOException or SocketException) { }
    }

    [Theory]
    [InlineData("<!DOCTYPE html><html><body>Welcome</body></html>", "text/html")]
    [InlineData("", "application/json")]
    [InlineData("{\"id\":\"1\",", "application/json")]
    [InlineData("{\"error\":{\"message\":\"sk-secret-echo\"}}", "application/json")]
    [InlineData("{\"choices\":[]}", "application/json")]
    [InlineData("{}", "application/json")]
    [InlineData("[]", "application/json")]
    [InlineData("\"ok\"", "application/json")]
    [InlineData("{\"choices\":\"none\"}", "application/json")]
    public async Task A_reply_that_is_no_AI_answer_says_to_check_the_endpoint(string body, string contentType)
    {
        var (reply, endpoint) = await TestAsync(body, contentType);

        Assert.False(reply.Success);
        Assert.Equal($"My gateway replied, but not with an AI answer. Check the endpoint ('{endpoint}'): " +
                     "it is the service's OpenAI-compatible base URL, which often ends in /v1.", reply.ErrorMessage);
    }

    [Theory]
    [InlineData("\"\"")]
    [InlineData("\"  \\n\"")]
    [InlineData("null")]
    public async Task An_answer_without_text_is_no_success(string text)
    {
        var (reply, _) = await TestAsync(Answer(text));

        Assert.False(reply.Success);
        Assert.Equal("My gateway sent an empty answer. Try again, or check the model.", reply.ErrorMessage);
    }

    [Fact]
    public async Task An_answer_cut_at_the_token_limit_may_be_empty()
    {
        // A model that thinks first can use every token it may write before the first word.
        Assert.True((await TestAsync(Answer("\"\"", "length"))).Reply.Success);
    }

    [Fact]
    public async Task An_answer_is_a_success()
    {
        var (reply, _) = await TestAsync(Answer("\"Hello.\""));

        Assert.True(reply.Success, reply.ErrorMessage);
        Assert.Equal("m", reply.ModelName);
    }

    [Theory]
    [InlineData("openai", null, "'openai' replied, but not with an AI answer. Try again later, or check the model.")]
    [InlineData("ollama", null, "'ollama' replied, but not with an AI answer. Check the endpoint ('http://localhost:11434').")]
    public void Without_an_address_of_its_own_the_message_does_not_ask_for_one(string provider, string? endpoint, string expected) =>
        Assert.Equal(expected, AiFailureTaxonomy.Map(new System.Text.Json.JsonException("x"), provider, "m", endpoint, 30, "The AI request"));

    [Fact]
    public void A_wrong_value_in_a_request_is_not_taken_for_the_servers_reply()
    {
        var message = AiFailureTaxonomy.Map(new ArgumentOutOfRangeException("value"), "openai", "m", null, 30, "The AI request");

        Assert.Contains("unexpected error (ArgumentOutOfRangeException)", message);
    }
}
