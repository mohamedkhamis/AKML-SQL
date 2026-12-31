using System;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using AkmlSql.Core.Config;
using AkmlSql.Core.Ipc;
using AkmlSql.Core.Logging;
using AkmlSql.Engine.Server;
using AkmlSql.Engine.Transports;
using AkmlSql.Formatting.Profiles;
using Serilog;

namespace AkmlSql.Engine
{
    /// <summary>
    /// Spec 021 (web edition) -- M0 task T022. Engine bootstrap facade. Consolidates the
    /// startup sequence (logger init, AI key-decryptor wiring, parent-process monitoring,
    /// pending-import processing, NamedPipeTransport construction + run, shutdown) into one
    /// reusable entry point. <c>Program.Main</c> parses CLI args and hands off to
    /// <see cref="RunAsync"/>; other consumers (tests, the future web-mode launcher) can
    /// call <see cref="RunAsync"/> directly without re-implementing the boilerplate.
    ///
    /// <para>
    /// Service construction and handler registration live in <see cref="EngineComposition"/> +
    /// <c>EngineHandlerRegistry</c> (spec 022 closure); <see cref="NamedPipeTransport"/> is now
    /// pure frame I/O. <see cref="RpcRouter.RegisterAllInAssembly"/> offers an additional
    /// reflective path for the dependency-free handler subset (used by in-process tests).
    /// </para>
    /// </summary>
    public static class EngineHost
    {
        /// <summary>
        /// Run the engine end-to-end against the given named pipe. Returns a process exit
        /// code: 0 = clean shutdown, 2 = crash. Caller is responsible for parsing CLI args.
        /// </summary>
        public static async Task<int> RunAsync(
            string pipeName,
            int parentPid,
            CancellationToken externalToken = default)
        {
            if (string.IsNullOrEmpty(pipeName)) throw new ArgumentException("pipeName is required.", nameof(pipeName));

            LoggerFactory.Initialize();
            Log.Information("AkmlSql.Engine starting. Pipe={Pipe}, ParentPid={ParentPid}", pipeName, parentPid);
            // Spec 041 (R29): started by SSMS over the pipe — it runs as the signed-in user.
            EngineIdentity.Set(EngineIdentity.Ide);

            // Spec 021 T121 -- wire the AkmlSql.AI provider factory's KeyDecryptor hook to
            // the Windows-only DPAPI CredentialManager so the named-pipe path keeps the
            // previous behaviour exactly. The web edition leaves the hook at its default
            // identity (Web Crypto unwraps the key before calling).
            Ai.Providers.AiProviderFactory.KeyDecryptor =
                encryptedKey => Ai.Security.CredentialManager.Decrypt(encryptedKey!);

            using var cts = CancellationTokenSource.CreateLinkedTokenSource(externalToken);
            var token = cts.Token;

            // Orphan protection: monitor parent process.
            if (parentPid > 0)
            {
                _ = Task.Run(async () =>
                {
                    try
                    {
                        using var parent = Process.GetProcessById(parentPid);
                        while (!parent.HasExited && !token.IsCancellationRequested)
                        {
                            await Task.Delay(2000, token);
                        }
                    }
                    catch (ArgumentException)
                    {
                        // Parent process not found -- already exited.
                    }
                    catch (OperationCanceledException)
                    {
                        return;
                    }
                    catch (Exception ex)
                    {
                        Log.Warning(ex, "Error monitoring parent process {Pid}", parentPid);
                    }

                    Log.Warning("Parent process {Pid} exited. Engine shutting down.", parentPid);
                    try { await cts.CancelAsync(); } catch (ObjectDisposedException) { }
                }, token);
            }

            try
            {
                // T035 -- process pending SQL Prompt import before starting the RPC server.
                ProcessPendingImports();

                // Spec 026 (M4 closure) FR-013a: load settings up front so the bridge-auth
                // composition can enforce the pairing PIN in LAN mode. ConfigManager.Load() is
                // idempotent -- the WebSocket transport below reuses the same settings instance.
                var settings = ConfigManager.Load();
                var bridgeAuth = BuildBridgeAuth(settings.Bridge);

                // Spec 048: an SSMS-started engine keeps only the owner's saved-queries library in its Team store (under the
                // user's app data); it never offers Team mode. Building the services creates nothing on disk.
                using var team = Team.TeamServices.Create(Team.TeamStoreLocator.Resolve(null), webMode: false);
                team.StartLibraryPurge(TimeSpan.FromDays(1));

                // Spec 022 (M0 closure). The composition root builds services, context and
                // router; the transport (T027) implements IRpcTransport -- it owns only pipe
                // lifecycle + frame I/O and forwards each decoded message to the router via the
                // RequestReceived event. Spec 026 FR-013a: the LAN-mode handshake handler (wired
                // to a live PairingService + BearerTokenStore) is supplied here; loopback / no-bridge
                // passes null and the registry falls back to the parameterless auto-accept handler.
                var composition = EngineComposition.Build(bridgeAuth.Handshake, bridgeAuth.Tokens, team);

                // Spec 026 (M4 closure) FR-008: in LAN mode, persist the minted PIN to
                // %CommonAppData%/AKML SQL Web/pairing-pin.txt so the installer's Web_PostInstall
                // can surface it in INSTALL-SUMMARY.txt. The one-shot publish captures the initial
                // PIN (minted inside the PairingService ctor, before this subscription attaches).
                if (bridgeAuth.Pairing != null)
                {
                    var pinFile = new Pairing.PairingPinFile(Path.Combine(
                        Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
                        "AKML SQL Web", "pairing-pin.txt"));
                    bridgeAuth.Pairing.PinChanged += (_, pin) => pinFile.Publish(pin);
                    pinFile.Publish(bridgeAuth.Pairing.CurrentPin);
                }

                async Task<RpcMessage?> RouteAsync(RpcMessage msg, CancellationToken ct)
                {
                    var response = await composition.Router.RouteAsync(msg, composition.Context, ct);
                    if (response == null && !composition.Router.IsRegistered(msg.MessageType))
                        Log.Warning("Unknown message type: {Type}", msg.MessageType);
                    return response;
                }

                await using var transport = new NamedPipeTransport(pipeName);
                transport.RequestReceived += RouteAsync;

                // Spec 025 (M3 closure) FR-027: when config.Bridge.Enabled, compose a
                // WebSocketTransport alongside the named pipe. Both share the same router,
                // so SSMS plugin (pipe) and web edition (WebSocket) serve identical
                // handler chains. When Bridge is absent or disabled, the engine behaves
                // exactly like the IDE-plugin-only deployment.
                var wsTransport = BuildWebSocketTransport(settings.Bridge);
                if (wsTransport != null)
                {
                    wsTransport.RequestReceived += RouteAsync;
                    await wsTransport.StartAsync(token).ConfigureAwait(false);
                    Log.Information("Bridge enabled: WebSocketTransport composed alongside named pipe.");
                }

                try
                {
                    await transport.RunAsync(token);
                }
                finally
                {
                    if (wsTransport != null)
                    {
                        await wsTransport.DisposeAsync().ConfigureAwait(false);
                    }
                }
            }
            catch (OperationCanceledException)
            {
                Log.Information("Engine shutdown requested.");
            }
            catch (Exception ex)
            {
                Log.Fatal(ex, "Engine crashed.");
                return 2;
            }
            finally
            {
                LoggerFactory.Shutdown();
            }

            return 0;
        }

        /// <summary>
        /// Spec 026 (M4 closure) C2. Web-edition entry point used by the <c>AkmlSqlWebEngine</c>
        /// Windows service (<c>Program.Main --web --config &lt;path&gt;</c>). Runs ONLY the WebSocket
        /// bridge — no named pipe, no parent-process monitoring — against the config at
        /// <paramref name="configPath"/> (the installer points the service at
        /// <c>%CommonAppData%\AKML SQL Web\config.json</c>, which is also where
        /// <c>web-config-bridge.ps1</c> writes the bridge section, so they agree).
        ///
        /// <para>Returns 0 on clean shutdown; 2 on crash OR when the config has no enabled bridge —
        /// a misconfigured service must FAIL (so the SCM shows it stopped) rather than run idle but
        /// apparently healthy.</para>
        /// </summary>
        public static async Task<int> RunWebAsync(string? configPath, CancellationToken externalToken = default)
        {
            LoggerFactory.Initialize();
            Log.Information("AkmlSql.Engine starting in WEB mode. Config={Config}",
                string.IsNullOrWhiteSpace(configPath) ? "(default)" : configPath);
            // Spec 041 (R29): the Windows service, or an interactive --web.
            EngineIdentity.Set(Microsoft.Extensions.Hosting.WindowsServices.WindowsServiceHelpers.IsWindowsService()
                ? EngineIdentity.Service : EngineIdentity.Console);

            using var cts = CancellationTokenSource.CreateLinkedTokenSource(externalToken);
            var token = cts.Token;

            WebSocketTransport? wsTransport = null;
            try
            {
                // C2/C3: read the web-edition config explicitly. ConfigManager.Load(path) never
                // falls back to (or creates) the per-user IDE-plugin config.
                var settings = ConfigManager.Load(configPath!);

                var bridgeAuth = BuildBridgeAuth(settings.Bridge);
                // Spec 048 (T062): the web-mode engine hosts Team mode; its store sits beside the config (research R2). It exists
                // before the transport, whose gate asks it whether a browser must sign in.
                using var team = Team.TeamServices.Create(
                    Team.TeamStoreLocator.Resolve(configPath), webMode: true, bridgeAuth.Tokens, bridgeAuth.Pairing);

                // FR-013a guard (LAN without cert) throws here and is caught below -> exit 2.
                wsTransport = BuildWebSocketTransport(settings.Bridge, serveWebEdition: true, configPath: configPath,
                    requireSignIn: () => team.Mode.IsOn, localAddresses: Team.Access.LocalAddresses.FromEnvironment());
                if (wsTransport == null)
                {
                    Log.Fatal(
                        "Web mode requires an enabled Bridge section in the engine config ({Config}); " +
                        "none found. Engine exiting so the service reports failure.",
                        string.IsNullOrWhiteSpace(configPath) ? "default user config" : configPath);
                    return 2;
                }

                var composition = EngineComposition.Build(bridgeAuth.Handshake, bridgeAuth.Tokens, team);

                // FR-008: persist the minted PIN so the installer's Web_PostInstall can surface it
                // (identical wiring to RunAsync's LAN path). Spec 048 (research R5): while Team mode is on the file says
                // sign-in is required, and no PIN is ever published.
                if (bridgeAuth.Pairing != null)
                {
                    var pinFile = new Pairing.PairingPinFile(Path.Combine(
                        Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
                        "AKML SQL Web", "pairing-pin.txt"));
                    team.PinFile = pinFile;
                    bridgeAuth.Pairing.PinChanged += (_, pin) =>
                    {
                        if (team.Mode.IsOn) pinFile.PublishTeamText();
                        else pinFile.Publish(pin);
                    };
                    team.PublishPairingFile();
                }

                // Spec 048 (T062): the page manifest says whether this engine's page shows the sign-in gate; the sessions are
                // swept and flushed, and changes the support tool makes are noticed within 5 s (research R22).
                // A turn-on the support tool made while the engine was stopped revokes the pairings here (research R5).
                if (team.Mode.IsOn) bridgeAuth.Tokens?.RevokeAll();
                team.PageManifest = Team.PageManifest.ForThisEngine();
                team.PageManifest.Update(team.Mode.IsOn);
                team.Sessions.StartBackground(TimeSpan.FromSeconds(15), TimeSpan.FromSeconds(60));
                await team.Mode.StartPollingAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
                team.StartLibraryPurge(TimeSpan.FromDays(1));
                Log.Information("Team mode: {State}", team.Mode.State);

                async Task<RpcMessage?> RouteAsync(RpcMessage msg, CancellationToken ct)
                {
                    var response = await composition.Router.RouteAsync(msg, composition.Context, ct);
                    if (response == null && !composition.Router.IsRegistered(msg.MessageType))
                        Log.Warning("Unknown message type: {Type}", msg.MessageType);
                    return response;
                }

                wsTransport.RequestReceived += RouteAsync;
                await wsTransport.StartAsync(token).ConfigureAwait(false);
                team.Backups.Start(settings.Bridge.WebRoot);
                Log.Information("Web edition bridge listening. Awaiting connections.");

                // Run until the service is stopped / cancelled.
                try
                {
                    await Task.Delay(Timeout.Infinite, token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    // Logged, not swallowed. This used to be a bare comment, so a normal stop left
                    // no trace at all: the log went straight from "Awaiting connections" to the next
                    // start, and there was no way to tell a requested stop from a process that
                    // simply vanished. The distinction is the first question when the service is
                    // found stopped.
                    Log.Information("Engine (web mode) stopping: stop requested by the service control manager.");
                }
            }
            catch (OperationCanceledException)
            {
                Log.Information("Engine (web mode) shutdown requested.");
            }
            catch (Exception ex)
            {
                Log.Fatal(ex, "Engine (web mode) crashed: {Reason}", ex.Message);
                return 2;
            }
            finally
            {
                if (wsTransport != null)
                {
                    await wsTransport.DisposeAsync().ConfigureAwait(false);
                }
                LoggerFactory.Shutdown();
            }

            return 0;
        }

        /// <summary>
        /// Spec 025 (M3 closure) FR-027: builds the optional <see cref="WebSocketTransport"/>
        /// composed alongside the named pipe. Returns <c>null</c> when the bridge is disabled
        /// or the config section is absent — preserving IDE-plugin-only behaviour. Exposed
        /// <c>internal</c> for <c>EngineHostTests</c>.
        /// </summary>
        /// <param name="requireSignIn">Spec 048: true while Team mode is on (the transport's sign-in gate).</param>
        /// <param name="localAddresses">Spec 048 (R23): tells whether a browser runs on this computer.</param>
        internal static WebSocketTransport? BuildWebSocketTransport(BridgeOptions bridge, bool serveWebEdition = false, string? configPath = null,
            Func<bool>? requireSignIn = null, Team.Access.ILocalAddresses? localAddresses = null)
        {
            if (bridge == null || !bridge.Enabled)
            {
                return null;
            }

            var options = new WebSocketTransportOptions
            {
                BindAddress = bridge.BindAddress,
                Port = bridge.Port,
                TlsCertPath = bridge.TlsCertPath,
                TlsCertPasswordRef = bridge.TlsCertPasswordRef,
                TokenStorePath = bridge.TokenStorePath,
                TokenTtl = TimeSpan.FromDays(bridge.TokenTtlDays),
                RequirePairingToken = !bridge.IsLoopback,
                WebRoot = serveWebEdition ? bridge.WebRoot : null,
                ConfigFilePath = serveWebEdition ? configPath : null,
                WindowsSignInAsBrowserUser = bridge.WindowsSignInAsBrowserUser,
                RequireSignIn = requireSignIn,
                LocalAddresses = localAddresses,
            };
            return new WebSocketTransport(options);
        }

        /// <summary>
        /// Spec 026 (M4 closure) FR-013a / FR-013b. Builds the bridge handshake handler:
        /// LAN mode enforces the pairing PIN; loopback / disabled / absent auto-accepts.
        /// Exposed <c>internal</c> for <c>EngineHostTests</c>.
        /// </summary>
        /// <remarks>
        /// LAN mode (bridge enabled + non-loopback) constructs a live <see cref="Pairing.PairingService"/>
        /// + <see cref="Pairing.BearerTokenStore"/> and wires the full
        /// <see cref="Handlers.Handshake.HandshakeHandler"/> constructor (FR-013a). The
        /// <c>pinValidator</c> keys <see cref="Pairing.PairingService"/>'s per-source rate limit on the
        /// transport-published remote IP (<see cref="Pairing.BridgeSourceIp"/>). Loopback / disabled /
        /// absent returns the parameterless auto-accept handler (FR-013b) with a null
        /// <see cref="BridgeAuth.Pairing"/>, so no PIN file is written and localhost needs no PIN.
        /// </remarks>
        internal static BridgeAuth BuildBridgeAuth(Core.Config.BridgeOptions? bridge)
        {
            if (bridge == null || !bridge.Enabled || bridge.IsLoopback)
            {
                return new BridgeAuth { Handshake = new Handlers.Handshake.HandshakeHandler() };
            }

            var tokenStorePath = string.IsNullOrWhiteSpace(bridge.TokenStorePath)
                ? Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
                    "AKML SQL Web", "tokens.json")
                : bridge.TokenStorePath;
            var ttlDays = bridge.TokenTtlDays > 0 ? bridge.TokenTtlDays : 90;

            var pairing = new Pairing.PairingService();
            var tokens = new Pairing.BearerTokenStore(tokenStorePath, TimeSpan.FromDays(ttlDays));

            var handshake = new Handlers.Handshake.HandshakeHandler(
                pairingRequired: () => true,
                pinValidator: pin => pairing.ValidatePin(
                    Pairing.BridgeSourceIp.Current?.ToString() ?? "ws", pin) == Pairing.PinAttemptResult.Valid,
                bearerValidator: token => tokens.Validate(token),
                // Spec 026 (M4 closure) L2: the handshake handler only calls bearerMinter after a
                // valid PIN (which PairingService consumes single-use). Mint the bearer, then
                // immediately regenerate the PIN so a second machine can still pair -- otherwise the
                // PIN is dead for the rest of the process lifetime and an installer re-run surfaces a
                // consumed PIN. RegeneratePin re-fires PinChanged, refreshing pairing-pin.txt.
                bearerMinter: label =>
                {
                    var token = tokens.Mint(label);
                    pairing.RegeneratePin();
                    return token;
                },
                serverCanonicalIdentityProvider: () => null);

            return new BridgeAuth { Handshake = handshake, Pairing = pairing, Tokens = tokens };
        }

        /// <summary>
        /// Spec 026 (M4 closure). The bridge's handshake handler plus the live pairing services it
        /// was wired to (both null in loopback / no-bridge mode). <c>EngineHost</c> uses
        /// <see cref="Pairing"/> to wire the PIN-file writer; <c>EngineHostTests</c> reads
        /// <c>Pairing.CurrentPin</c> to drive the auth-composition matrix.
        /// </summary>
        internal sealed class BridgeAuth
        {
            public required Handlers.Handshake.HandshakeHandler Handshake { get; init; }
            public Pairing.PairingService? Pairing { get; init; }
            public Pairing.BearerTokenStore? Tokens { get; init; }
        }

        /// <summary>
        /// T035: Checks for pending-import.json written by the installer, imports each
        /// SQL Prompt style file via SqlPromptImporter, saves the resulting profiles, and
        /// deletes the manifest file.
        /// </summary>
        private static void ProcessPendingImports()
        {
            try
            {
                var appDataFolder = AkmlSql.Core.Constants.AppDataPath;
                var pendingPath = Path.Combine(appDataFolder, "pending-import.json");

                if (!File.Exists(pendingPath))
                    return;

                Log.Information("Found pending-import.json -- processing SQL Prompt style imports.");

                var json = File.ReadAllText(pendingPath);
                var manifest = JsonSerializer.Deserialize<ImportManifest>(json);
                if (manifest?.Files == null || manifest.Files.Count == 0)
                {
                    Log.Warning("pending-import.json contains no files. Removing manifest.");
                    File.Delete(pendingPath);
                    return;
                }

                var profileManager = ProfileManager.CreateDefault();
                var importedCount = 0;
                var failedCount = 0;

                foreach (var filePath in manifest.Files)
                {
                    try
                    {
                        if (!Path.IsPathRooted(filePath))
                        {
                            Log.Warning("Skipping non-absolute import path: {Path}", filePath);
                            failedCount++;
                            continue;
                        }

                        if (!File.Exists(filePath))
                        {
                            Log.Warning("Staged import file not found: {Path}", filePath);
                            failedCount++;
                            continue;
                        }

                        // Derive a profile name from the file name (without extension).
                        var fileName = Path.GetFileNameWithoutExtension(filePath);
                        var profileName = $"SQL Prompt - {fileName}";

                        Log.Information("Importing SQL Prompt style: {File} as '{ProfileName}'",
                            filePath, profileName);

                        var result = SqlPromptImporter.ImportFromFile(filePath, profileName);
                        profileManager.Save(result.Profile);

                        Log.Information("Imported '{ProfileName}': {Mapped} options mapped, {Unmapped} unmapped",
                            profileName, result.MappedCount, result.UnmappedCount);

                        if (result.UnmappedOptions.Count > 0)
                        {
                            Log.Debug("Unmapped options for '{ProfileName}': {Options}",
                                profileName, string.Join(", ", result.UnmappedOptions));
                        }

                        importedCount++;
                    }
                    catch (Exception ex)
                    {
                        Log.Error(ex, "Failed to import SQL Prompt style: {Path}", filePath);
                        failedCount++;
                    }
                }

                // Clean up: delete the manifest and staging directory.
                File.Delete(pendingPath);
                Log.Information("Deleted pending-import.json.");

                var stagingDir = Path.Combine(appDataFolder, "import-staging");
                if (Directory.Exists(stagingDir))
                {
                    try
                    {
                        Directory.Delete(stagingDir, recursive: true);
                        Log.Information("Cleaned up import-staging directory.");
                    }
                    catch (Exception ex)
                    {
                        Log.Warning(ex, "Failed to clean up import-staging directory.");
                    }
                }

                Log.Information("SQL Prompt import complete: {Imported} imported, {Failed} failed.",
                    importedCount, failedCount);
            }
            catch (Exception ex)
            {
                Log.Error(ex, "Error processing pending SQL Prompt imports.");
                // Non-fatal -- don't prevent engine startup if import fails. Try to clean
                // up the manifest to avoid retrying on every startup.
                try
                {
                    var pendingPath = Path.Combine(AkmlSql.Core.Constants.AppDataPath, "pending-import.json");
                    if (File.Exists(pendingPath))
                        File.Delete(pendingPath);
                }
                catch
                {
                    // Best-effort cleanup.
                }
            }
        }

        /// <summary>
        /// JSON model for the pending-import.json manifest written by the installer.
        /// Example: {"source":"SQL Prompt","files":["C:\\...\\file.sqlpromptstylev2"]}
        /// </summary>
        private sealed class ImportManifest
        {
            [System.Text.Json.Serialization.JsonPropertyName("source")]
            public string? Source { get; set; }

            [System.Text.Json.Serialization.JsonPropertyName("files")]
            public System.Collections.Generic.List<string>? Files { get; set; }
        }
    }
}
