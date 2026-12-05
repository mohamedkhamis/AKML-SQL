using AkmlSql.Core.Ipc;
using AkmlSql.Core.Ipc.Messages;
using AkmlSql.Web.Services;
using Xunit;

namespace AkmlSql.Web.Tests.Library;

/// <summary>
/// Spec 048 (T080, research R15): the browser's library calls. Reads and writes go to <c>Library</c> (261) and
/// <c>LibraryAction</c> (263); a refusal comes back as the reply's message, never as an exception; an import goes in
/// requests of at most 12 MB, and a file over 10 MB is skipped without being sent. Available only with <c>library.v1</c>.
/// </summary>
public sealed class LibraryServiceTests
{
    private sealed class Bridge : IEngineBridge
    {
        public BridgeState State => BridgeState.Open;
        public string[] EngineCapabilities { get; set; } = Array.Empty<string>();
        public string? EngineVersion => "1";
        public event Action<BridgeState>? StateChanged { add { } remove { } }
        public event Action<DateTimeOffset?>? RetryScheduled { add { } remove { } }
        public event Action<TlsFingerprintMismatch>? FingerprintMismatchDetected { add { } remove { } }
        public List<(int Type, object Request)> Sent { get; } = new();
        public Func<int, object, object?> Answer { get; set; } = (_, _) => null;

        public Task<HandshakeResponse> ConnectAsync(EngineConnection c, string? b, string? p, CancellationToken ct) => throw new NotSupportedException();

        public Task<TResponse> SendAsync<TRequest, TResponse>(int type, TRequest request, CancellationToken ct)
            where TRequest : class where TResponse : class
        {
            Sent.Add((type, request));
            return Task.FromResult((TResponse)Answer(type, request)!);
        }

        public Task SendNotificationAsync<TPayload>(int type, TPayload payload, CancellationToken ct) where TPayload : class => Task.CompletedTask;
        public Task DisconnectAsync() => Task.CompletedTask;
        public ValueTask DisposeAsync() => default;
    }

    [Fact]
    public void It_is_available_only_when_the_engine_advertises_library_v1()
    {
        var bridge = new Bridge();
        var library = new LibraryService(bridge);
        Assert.False(library.IsAvailable);

        bridge.EngineCapabilities = new[] { "team.v1", "library.v1" };

        Assert.True(library.IsAvailable);
    }

    [Fact]
    public async Task Reads_and_writes_go_to_their_message_types()
    {
        var bridge = new Bridge { Answer = (type, _) => type == MessageTypes.LibraryRequest ? new LibraryResponse { Ok = true } : new LibraryActionResponse { Ok = true } };
        ILibraryService library = new LibraryService(bridge);

        await library.SearchAsync("orders", forUserId: "ana");
        await library.ActAsync(new LibraryActionRequest { Action = LibraryActions.Delete, QueryId = "q1" });

        var read = Assert.IsType<LibraryRequest>(bridge.Sent[0].Request);
        Assert.Equal(MessageTypes.LibraryRequest, bridge.Sent[0].Type);
        Assert.Equal((LibraryReadActions.Search, "orders", "ana"), (read.Action, read.Text, read.ForUserId));
        Assert.Equal(MessageTypes.LibraryActionRequest, bridge.Sent[1].Type);
    }

    [Fact]
    public async Task A_refusal_or_a_lost_engine_is_a_message_not_an_exception()
    {
        var bridge = new Bridge { Answer = (_, _) => throw new EngineRefusedException("You don't have permission to review other users' saved queries.") };
        ILibraryService library = new LibraryService(bridge);

        var refused = await library.TreeAsync("ana");
        bridge.Answer = (_, _) => throw new InvalidOperationException("socket closed");
        var lost = await library.ActAsync(new LibraryActionRequest { Action = LibraryActions.Delete });

        Assert.False(refused.Ok);
        Assert.Equal("You don't have permission to review other users' saved queries.", refused.Message);
        Assert.False(lost.Ok);
        Assert.Equal("Can't reach the AKML server.", lost.Message);
    }

    [Fact]
    public void Import_batches_hold_at_most_the_limit_and_oversize_files_are_skipped()
    {
        var files = new[]
        {
            new ImportFileDto { Name = "a.sql", Content = new string('a', 600) },
            new ImportFileDto { Name = "b.sql", Content = new string('b', 600) },
            new ImportFileDto { Name = "big.sql", Content = new string('x', LibraryService.MaxTextLength + 1) },
            new ImportFileDto { Name = "c.sql", Content = new string('c', 100) },
        };

        var (batches, skipped) = LibraryService.Batch(files, maxBytes: 1_000);

        Assert.Equal(new[] { "big.sql (over 10 MB)" }, skipped);
        Assert.Equal(new[] { new[] { "a.sql" }, new[] { "b.sql", "c.sql" } }, batches.Select(b => b.Select(f => f.Name).ToArray()));
    }

    [Fact]
    public void A_text_over_10_MB_in_UTF8_bytes_is_skipped_too()
    {
        // 4 million characters of 3 bytes each: under the character limit, over it in bytes.
        var files = new[] { new ImportFileDto { Name = "wide.sql", Content = new string('€', 4 * 1024 * 1024) } };

        var (batches, skipped) = LibraryService.Batch(files, LibraryService.MaxImportBatchBytes);

        Assert.Empty(batches);
        Assert.Equal(new[] { "wide.sql (over 10 MB)" }, skipped);
    }

    [Fact]
    public async Task An_import_adds_up_every_request_and_says_what_was_skipped()
    {
        int call = 0;
        var bridge = new Bridge
        {
            Answer = (_, request) =>
            {
                var r = (LibraryActionRequest)request;
                call++;
                return new LibraryActionResponse { Ok = true, Imported = r.Files.Length, Skipped = call == 2 ? new[] { "odd.sql (The name is too long)" } : Array.Empty<string>() };
            },
        };
        var library = new LibraryService(bridge);
        var oneMb = new string('a', 1024 * 1024);
        var files = Enumerable.Range(0, 13).Select(i => new ImportFileDto { Name = $"f{i}.sql", Content = oneMb })
            .Append(new ImportFileDto { Name = "big.sql", Content = new string('x', LibraryService.MaxTextLength + 1) }).ToList();

        var reply = await library.ImportAsync("folder-1", files);

        Assert.Equal(2, bridge.Sent.Count);   // 13 × 1 MB does not fit one 12 MB request
        Assert.All(bridge.Sent, s => Assert.Equal("folder-1", ((LibraryActionRequest)s.Request).FolderId));
        Assert.Equal(13, reply.Imported);
        Assert.Equal(new[] { "big.sql (over 10 MB)", "odd.sql (The name is too long)" }, reply.Skipped);
        Assert.Equal("Imported 13. Skipped 2: big.sql (over 10 MB), odd.sql (The name is too long).", LibraryService.ImportSummary(reply));
    }
}
