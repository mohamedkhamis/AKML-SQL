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
        public BridgeState State { get; set; } = BridgeState.Open;
        public string[] EngineCapabilities { get; set; } = Array.Empty<string>();
        public string? EngineVersion => "1";
        public string? TeamMode { get; set; }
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

    // UI test 2026-12-29, LQ-39: one person, whom the engine calls Owner. The dialogs and messages leave "by" out when there is no name.
    [Theory]
    [InlineData(null, null)]
    [InlineData(TeamStates.Off, null)]
    [InlineData(TeamStates.On, "Owner")]
    public async Task Nobody_is_named_as_the_author_without_Team_mode(string? teamMode, string? named)
    {
        var bridge = new Bridge
        {
            TeamMode = teamMode,
            Answer = (type, _) => type == MessageTypes.LibraryRequest
                ? new LibraryResponse
                {
                    Ok = true, Query = new QueryDto { ModifiedBy = "Owner" }, Queries = new[] { new QueryHeaderDto { ModifiedBy = "Owner" } },
                    Versions = new[] { new VersionDto { SavedBy = "Owner" } },
                }
                : new LibraryActionResponse { Ok = true, Query = new QueryHeaderDto { ModifiedBy = "Owner" } },
        };
        ILibraryService library = new LibraryService(bridge);

        var read = await library.TreeAsync();
        var done = await library.ActAsync(new LibraryActionRequest { Action = LibraryActions.Rename });

        Assert.Equal(new[] { named, named, named, named }, new[] { read.Query!.ModifiedBy, read.Queries[0].ModifiedBy, read.Versions[0].SavedBy, done.Query!.ModifiedBy });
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
        Assert.Equal((false, LibraryService.NoAnswer, LostAnswer.OfLibrary(LibraryActions.Delete)), (lost.Ok, lost.Status, lost.Message));   // LN-1: it may have been made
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
        Assert.Equal("Imported 13 to My queries. Skipped 2: big.sql (over 10 MB), odd.sql (The name is too long).", LibraryService.ImportSummary(reply, "My queries"));
    }

    /// <summary>UI test 2026-12-29 (LQ-22): "Nothing was imported." was said of files that were in the library, because only the answer was lost.</summary>
    [Fact]
    public async Task An_import_whose_answer_was_lost_does_not_claim_that_nothing_was_imported()
    {
        var bridge = new Bridge { Answer = (_, _) => throw new InvalidOperationException("Bridge disconnected.") };
        var library = new LibraryService(bridge);
        var oneMb = new string('a', 1024 * 1024);
        var files = Enumerable.Range(0, 13).Select(i => new ImportFileDto { Name = $"f{i}.sql", Content = oneMb }).ToList();

        var lost = await library.ImportAsync("folder-1", files);

        Assert.False(lost.Ok);
        Assert.Equal("The connection was lost before the AKML server answered. Look in Sales before you import the files again: they may be there already.",
            LibraryService.ImportSummary(lost, "Sales"));
        Assert.Single(bridge.Sent);   // the rest is not sent after it

        // The second request of two.
        bridge.Answer = (_, r) => bridge.Sent.Count == 2
            ? new LibraryActionResponse { Ok = true, Imported = ((LibraryActionRequest)r).Files.Length }
            : throw new InvalidOperationException("Bridge disconnected.");
        var second = await library.ImportAsync("folder-1", files);
        Assert.StartsWith($"Imported {second.Imported} to Sales. The connection was lost before the AKML server answered for the rest. Look in Sales before you import it again: some of it may be there already.",
            LibraryService.ImportSummary(second, "Sales"));

        // An answer without a reply in it says as little.
        bridge.Answer = (_, _) => null;
        Assert.StartsWith("The connection was lost", LibraryService.ImportSummary(await library.ImportAsync("folder-1", files), "Sales"));
    }

    [Fact]
    public async Task An_import_that_was_refused_or_never_sent_did_import_nothing()
    {
        var bridge = new Bridge { Answer = (_, _) => throw new EngineRefusedException("You don't have permission to do that.") };
        var library = new LibraryService(bridge);
        var files = new[] { new ImportFileDto { Name = "a.sql", Content = "SELECT 1;" } };
        Assert.Equal("Nothing was imported. You don't have permission to do that.", LibraryService.ImportSummary(await library.ImportAsync(null, files), "Sales"));

        bridge.State = BridgeState.Reconnecting;
        bridge.Answer = (_, _) => throw new InvalidOperationException("Bridge is not open.");
        Assert.Equal("Nothing was imported. Can't reach the AKML server.", LibraryService.ImportSummary(await library.ImportAsync(null, files), "Sales"));
    }

    /// <summary>UI test 2026-12-29 (LQ-22, LQ-23): nothing imported is said as that, and 120 names do not fill the window.</summary>
    [Fact]
    public void The_summary_of_an_import_that_did_not_work_or_skipped_many()
    {
        var gone = new LibraryActionResponse { Ok = false, Message = "The saved query or folder was deleted, or you no longer have access to it." };
        Assert.Equal("Nothing was imported. " + gone.Message, LibraryService.ImportSummary(gone, "Sales"));

        var lost = new LibraryActionResponse { Ok = false, Imported = 12, Message = "Can't reach the AKML server." };
        Assert.Equal("Imported 12 to Sales. The rest was not imported. Can't reach the AKML server.", LibraryService.ImportSummary(lost, "Sales"));

        var many = new LibraryActionResponse { Ok = true, Skipped = Enumerable.Range(1, 12).Select(i => $"f{i}.sql (over 10 MB)").ToArray() };
        var said = LibraryService.ImportSummary(many, "Sales");
        Assert.StartsWith("Nothing was imported. Skipped 12: f1.sql (over 10 MB), ", said);
        Assert.EndsWith("f10.sql (over 10 MB) and 2 more.", said);
    }
}
