using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using AkmlSql.Core.Ipc;
using AkmlSql.Core.Ipc.Messages;
using AkmlSql.Core.Team;
using AkmlSql.Engine.Team;
using AkmlSql.Engine.Team.Accounts;
using AkmlSql.Engine.Team.Access;
using AkmlSql.Engine.Tests.Pairing;
using AkmlSql.Engine.Transports;
using MessagePack;
using Microsoft.Data.SqlClient;
using Npgsql;
using Xunit;
using Xunit.Abstractions;

namespace AkmlSql.Engine.Tests.Team;

[Collection(BridgeConnectionCollection.Name)]
[Trait("Category", "TeamLoad")]
public sealed class TeamLoadTests(ITestOutputHelper output)
{
    private const string Password = "load river lantern password 048";

    [SkippableFact]
    public async Task Fifty_users_run_queries_while_sign_in_and_saved_query_open_stay_within_two_seconds_at_p95()
    {
        SharedConnectionDto connection; string? secret = null;
        if (Environment.GetEnvironmentVariable("AKML_PG_TEST_CONNECTION") is { Length: > 0 } configured)
        {
            var pg = new NpgsqlConnectionStringBuilder(configured);
            await using var probe = new NpgsqlConnection(configured); await probe.OpenAsync();
            connection = new() { Name = "Load database", Kind = ConnectionKinds.PostgreSql, Server = pg.Host!, Port = pg.Port,
                DefaultDatabase = pg.Database!, Login = pg.Username, AuthMode = SharedConnectionAuthModes.Sql }; secret = pg.Password;
        }
        else
        {
            try { await using var probe = new SqlConnection("Server=(local);Database=tempdb;Integrated Security=true;TrustServerCertificate=true;Connect Timeout=3"); await probe.OpenAsync(); }
            catch (SqlException) { Skip.If(true, "Enable the PostgreSQL test server or a local SQL Server for the 50-user load check."); }
            connection = new() { Name = "Load database", Server = "(local)", DefaultDatabase = "tempdb", AuthMode = SharedConnectionAuthModes.EngineWindows };
        }
        var root = Directory.CreateTempSubdirectory("akml-team-load-").FullName;
        var clients = new List<Client>(); var measured = new List<Client>();
        using var stop = new CancellationTokenSource(); var loops = Array.Empty<Task>();
        using var team = TeamServices.Create(TeamStoreLocator.Resolve(Path.Combine(root, "config.json")), true,
            keyProtector: new TeamTestKit.TestKeyProtector(), kdfIterations: PasswordHasher.Iterations);
        team.ActivationSteps.Clear();
        var engine = EngineComposition.Build(team: team);
        var listener = new TcpListener(IPAddress.Loopback, 0); listener.Start(); var port = ((IPEndPoint)listener.LocalEndpoint).Port; listener.Stop();
        await using var transport = new WebSocketTransport(new() { BindAddress = "127.0.0.1", Port = port,
            RequireSignIn = () => team.Mode.IsOn, LocalAddresses = new LocalAddresses(), WindowsSignInAsBrowserUser = false });
        transport.RequestReceived += (message, ct) => engine.Router.RouteAsync(message, engine.Context, ct);
        try
        {
            Assert.True((await team.Mode.EnableAsync(new("khamis", "Owner", "owner violet harbor lamp", "backup passphrase long", true))).Ok);
            await team.Mode.LastClearing;
            var shared = team.Connections.Shared.Create(connection, secret); Assert.True(shared.Ok, shared.Message);
            Assert.True(team.Connections.Shared.SetGrants(shared.Connection!.Id, new[] { new ConnectionGrantDto { PrincipalType = PrincipalTypes.Role, PrincipalId = BuiltInRoles.Developer, Level = GrantLevels.Read } }).Ok);
            var queries = new string[50];
            for (var i = 0; i < 50; i++)
            {
                var created = team.Accounts.Create(new() { Username = "load" + i.ToString("D2"), DisplayName = "Load " + i, RoleIds = new[] { BuiltInRoles.Developer } }, Password, "owner");
                Assert.True(created.Ok, string.Join(" ", created.Problems));
                using var db = team.Store.Open(); TeamStore.Exec(db, "UPDATE users SET must_change_password=0 WHERE id=$id", null, ("$id", created.User!.Id));
                var query = team.Library.Act(new(created.User.Id, false), new() { Action = LibraryActions.SaveAs, Name = "Load query", SqlText = "SELECT 1;" });
                Assert.True(query.Ok, query.Message); queries[i] = query.Query!.Id;
            }
            await transport.StartAsync(CancellationToken.None);
            for (var i = 0; i < 50; i++)
            {
                var client = new Client(port); clients.Add(client); await client.SignInAsync("load" + i.ToString("D2"));
                await client.NotifyAsync(MessageTypes.ConnectionChanged, new ConnectionInfo { SessionId = "load-session-" + i,
                    SharedConnectionId = shared.Connection.Id, DatabaseName = connection.DefaultDatabase, Kind = connection.Kind == ConnectionKinds.PostgreSql ? 1 : 0 });
                Assert.Equal(ExecuteStatus.Ok, (await client.SendAsync<ExecuteQueryResult>(MessageTypes.ExecuteQuery,
                    new ExecuteQueryRequest { SessionId = "load-session-" + i, QueryId = Guid.NewGuid().ToString(), Sql = "SELECT 1;" })).Status);
            }
            var iterations = new int[50];
            loops = clients.Select((client, index) => Task.Run(async () =>
            {
                try
                {
                    while (!stop.IsCancellationRequested)
                    {
                        Assert.Equal(ExecuteStatus.Ok, (await client.SendAsync<ExecuteQueryResult>(MessageTypes.ExecuteQuery,
                            new ExecuteQueryRequest { SessionId = "load-session-" + index, QueryId = Guid.NewGuid().ToString(), Sql = "SELECT 1;" })).Status);
                        Interlocked.Increment(ref iterations[index]); await Task.Delay(250, stop.Token);
                    }
                }
                catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
            })).ToArray();
            var deadline = Stopwatch.StartNew();
            while (iterations.Any(n => n == 0) && deadline.Elapsed < TimeSpan.FromSeconds(30)) await Task.Delay(25);
            Assert.All(iterations, n => Assert.True(n > 0));
            for (var i = 0; i < 50; i++) measured.Add(new Client(port));
            // A second session for each of the same 50 users measures re-sign-in under sustained query traffic.
            // SC-008 measures a sign-in while 50 accounts are running queries. Sample 50 such sign-ins;
            // a simultaneous burst of 50 additional password derivations is a different capacity check.
            var signIn = new double[50];
            for (var i = 0; i < measured.Count; i++)
            {
                var watch = Stopwatch.StartNew(); await measured[i].SignInAsync("load" + i.ToString("D2"));
                signIn[i] = watch.Elapsed.TotalMilliseconds;
            }
            var opened = await Task.WhenAll(measured.Select((client, index) => Task.Run(async () => {
                var watch = Stopwatch.StartNew(); var result = await client.SendAsync<LibraryResponse>(MessageTypes.LibraryRequest,
                    new LibraryRequest { Action = LibraryReadActions.Get, QueryId = queries[index] });
                Assert.Equal("SELECT 1;", result.Query!.SqlText); return watch.Elapsed.TotalMilliseconds;
            })));
            static double P95(double[] values) => values.Order().ElementAt((int)Math.Ceiling(values.Length * .95) - 1);
            output.WriteLine($"SC-008: 50 unique users, production PBKDF2 {PasswordHasher.Iterations} iterations; sign-in p95 {P95(signIn):0} ms; saved-query open p95 {P95(opened):0} ms; completed SELECT loops {iterations.Sum()}.");
            Assert.True(P95(signIn) <= 2000, $"Sign-in p95 was {P95(signIn):0} ms.");
            Assert.True(P95(opened) <= 2000, $"Saved-query open p95 was {P95(opened):0} ms.");
        }
        finally
        {
            stop.Cancel();
            try { if (loops.Length > 0) await Task.WhenAll(loops); }
            finally
            {
                foreach (var client in measured.Concat(clients)) client.Dispose();
                await engine.Context.SessionConnections!.DisposeAllAsync(); await transport.DisposeAsync(); team.Dispose();
                Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); Directory.Delete(root, recursive: true);
            }
        }
    }

    private sealed class Client(int port) : IDisposable
    {
        private readonly ClientWebSocket _socket = new(); private int _next;
        public async Task SignInAsync(string username)
        {
            await _socket.ConnectAsync(new Uri($"ws://127.0.0.1:{port}/"), CancellationToken.None);
            await SendAsync<HandshakeResponse>(MessageTypes.HandshakeRequest, new HandshakeRequest { ProtocolVersionMin = 1, ProtocolVersionMax = 1, ClientInstanceId = Guid.NewGuid().ToString("N") });
            Assert.Equal(SignInStatus.Ok, (await SendAsync<SignInResponse>(MessageTypes.SignInRequest, new SignInRequest { Username = username, Password = Password })).Status);
        }
        public async Task NotifyAsync(int type, object request)
        {
            var bytes = MessagePackSerializer.Serialize(new RpcMessage { MessageType = type, RequestId = 0, Payload = MessagePackSerializer.Serialize(request.GetType(), request) });
            await _socket.SendAsync(bytes, WebSocketMessageType.Binary, true, CancellationToken.None);
        }
        public async Task<T> SendAsync<T>(int type, object request, CancellationToken ct = default)
        {
            var id = Interlocked.Increment(ref _next); var bytes = MessagePackSerializer.Serialize(new RpcMessage { MessageType = type, RequestId = id, Payload = MessagePackSerializer.Serialize(request.GetType(), request) });
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct); timeout.CancelAfter(TimeSpan.FromSeconds(60));
            await _socket.SendAsync(bytes, WebSocketMessageType.Binary, true, timeout.Token);
            while (true)
            {
                using var body = new MemoryStream(); var buffer = new byte[16384]; WebSocketReceiveResult received;
                do { received = await _socket.ReceiveAsync(buffer, timeout.Token); if (received.MessageType == WebSocketMessageType.Close) throw new InvalidOperationException("Load client closed: " + _socket.CloseStatusDescription); body.Write(buffer, 0, received.Count); } while (!received.EndOfMessage);
                var reply = MessagePackSerializer.Deserialize<RpcMessage>(body.ToArray()); if (reply.RequestId != id) continue;
                Assert.NotEqual(MessageTypes.Error, reply.MessageType); return MessagePackSerializer.Deserialize<T>(reply.Payload!);
            }
        }
        public void Dispose() { _socket.Abort(); _socket.Dispose(); }
    }
}
