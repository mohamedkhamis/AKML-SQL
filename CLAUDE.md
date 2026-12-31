# AKML-SQL Development Guidelines

AI-powered SQL development assistance for SSMS 22. (Visual Studio 2026 support was removed 2026-09-24 — the `AkmlSql.VS2026` project is gone; setup deletes the extension earlier releases put into VS.)
Author: Mohamed Khamis | License: MIT | Version: stamped per build as 1.YY.MMDD.HHmm (UTC+2; src/Directory.Build.props, build.ps1)

## Project Structure

Spec 048 (`048-web-user-management`, implemented and locally deployed; physical LAN/hallway checks pending) adds optional Team
mode to the web engine: AKML accounts, roles, shared connections and folders,
per-user library/history/settings, audit and encrypted recovery. The desktop shell keeps its classic account and
named-pipe behavior. Public setup and recovery: `doc/topics/team-mode.md`; acceptance evidence:
`specs/048-web-user-management/baseline.md`.

```text
AKML-SQL.slnx                          # Solution file (.slnx format)
src/
  AkmlSql.Core/                        # Shared library (netstandard2.0 + net10.0)
  AkmlSql.Engine/                      # Out-of-process engine (net10.0, win-x64): IntelliSense, formatting, analysis, refactoring, AI, history
  AkmlSql.IntelliSense/                # Shared IntelliSense library (net10.0) — consumed by Engine + Web
  AkmlSql.Formatting/                  # Formatter pipeline + .akmlstyle profile system (net10.0)
  AkmlSql.Analysis/                    # Shared analysis rule library (net10.0) — consumed by Engine + Web
  AkmlSql.PostgreSql/                  # PostgreSQL language library (net10.0, ENGINE-ONLY — the web project does not reference it): parser wrapper (libpg_query), completion, formatter, 52 analysis rules, manual-derived reference (spec 042)
  AkmlSql.AI/                          # Shared AI assistance library (net10.0) — consumed by Engine + Web
  AkmlSql.Formatter/                   # akmlsql-format CLI (net10.0, win-x64, single-file, trimmed)
  AkmlSql.Analyzer/                    # CLI static analyzer (net10.0, win-x64, single-file, trimmed)
  AkmlSql.Shell.Shared/                # Shared project (.projitems) for the shell extensions
  AkmlSql.Ssms22/                      # SSMS 22 extension (net472, x64, VS SDK 17.14.x)
  AkmlSql.Web/                         # Blazor WASM web edition (net10.0)
  AkmlSql.Web.Shared/                  # Web contracts (netstandard2.0)
  AkmlSql.Site/                        # Blazor static-SSR product site (net10.0) — landing/features/download + docs auto-ingested from doc/ (spec 034); Settings/ + Consent/ + admin portal (spec 038)
  AkmlSql.Updater/                     # Self-contained updater (net10.0, win-x64, trimmed)
  AkmlSql.Installer/                   # Inno Setup 7 installer scripts
tests/
  AkmlSql.Core.Tests/                  # xunit tests (net10.0) — one project per src library (12 total) + E2E/Web.E2E/Installer
  AkmlSql.Site.Tests/                  # xunit + bunit (net10.0) — site components, docs pipeline, releases manifest (spec 034)
  AkmlSql.PostgreSql.Tests/            # xunit (net10.0) — PostgreSQL language, reference, completion + format corpora, rules (spec 042; `Category=Rules|FormatCorpus|CompletionCorpus|Reference|Parse`)
  format-parity/                       # SQL Prompt parity corpus + golden outputs
  completion-corpus/                   # 1,376-case autocomplete corpus (33 excluded) + CorpusGateTests ratchet (~97.5% gate)
  pg-completion-corpus/ , pg-format-corpus/   # PostgreSQL autocomplete cases (95% gate) and 151 format scripts × 8 styles with committed goldens (spec 042)
doc/                                   # All project documentation (architecture, ipc-api, progress, WEB/ milestone docs)
specs/                                 # Specify framework feature specs (001–034)
tools/pg-reference/                    # Generates the PostgreSQL reference from the manual and catalogs into src/AkmlSql.PostgreSql/Reference (spec 042)
```

## Technologies

- **Shell Extensions**: C# / .NET Framework 4.7.2, LangVersion latest
- **Core Library**: netstandard2.0 (for shell) + net10.0 (for updater), dual-target
- **Engine**: .NET 10, self-contained, win-x64 (out-of-process IntelliSense) — single-file and trimming are OFF: Microsoft.Data.SqlClient native SNI interop is incompatible with single-file extraction
- **Updater**: .NET 10, self-contained single-file, win-x64, PublishTrimmed
- **Installer**: Inno Setup 7 Pascal Script
- **Tests**: xunit 2.x, Microsoft.NET.Test.Sdk 18.x (tests/AkmlSql.UiTests pins 17.11.1)
- **Logging**: Serilog 4.x + Serilog.Sinks.File 7.x
- **PostgreSQL (spec 042)**: Npgsql 10 for the data path (in `src/AkmlSql.Engine/PostgreSql/`); `pgsqlparser` 2.1 over libpg_query (PostgreSQL 18 grammar, native) for the language (in `AkmlSql.PostgreSql`)
- **JSON**: System.Text.Json 10.x (netstandard2.0 polyfill; net10.0 targets use the inbox STJ)

## VS SDK Versions (Critical)

| Target   | VS SDK Version | VSSDK.BuildTools | Platform | Shell Assembly Version |
|----------|---------------|------------------|----------|----------------------|
| SSMS 22  | 17.14.*       | 17.*             | x64      | 17.0.0.0             |

## Build Commands

The full solution can be built in one pass (the CTO cross-contamination is fixed — see Build Gotchas):

```bash
MSBUILD="/c/Program Files/Microsoft Visual Studio/18/Enterprise/MSBuild/Current/Bin/MSBuild.exe"

# Whole solution (restore first, then build)
"$MSBUILD" AKML-SQL.slnx -t:Restore -v:quiet
"$MSBUILD" AKML-SQL.slnx -t:Build -p:Configuration=Release -m -v:minimal

# Shell projects may still be built individually with MSBuild (never `dotnet build`)
"$MSBUILD" "src/AkmlSql.Ssms22/AkmlSql.Ssms22.csproj" -t:Restore -p:Configuration=Release -v:quiet
"$MSBUILD" "src/AkmlSql.Ssms22/AkmlSql.Ssms22.csproj" -t:Build -p:Configuration=Release -v:minimal

# Engine (out-of-process IntelliSense, must publish before installer)
dotnet publish src/AkmlSql.Engine/AkmlSql.Engine.csproj -c Release -r win-x64

# Updater (uses dotnet)
dotnet publish src/AkmlSql.Updater/AkmlSql.Updater.csproj -c Release

# Installer (Inno Setup 7)
"/c/Program Files/Inno Setup 7/ISCC.exe" src/AkmlSql.Installer/AkmlSqlSetup.iss

# Tests
dotnet test tests/AkmlSql.Core.Tests/AkmlSql.Core.Tests.csproj

# Web Playwright: build Debug prerequisites, run serially, open HTML results
powershell -ExecutionPolicy Bypass -File scripts/run-playwright.ps1
# Add -Headed to watch browsers; -IncludeNative for native keys;
# -IncludeScreenshots also regenerates repository images (requires deployed Web/Northwind).

# Web edition JS unit tests (Node 24 needs the glob, not the folder)
node --test "tests/AkmlSql.Web.Tests/js/*.test.mjs"

# Browser verification by hand (Playwright MCP): Debug web app + a sandboxed Debug engine
dotnet build src/AkmlSql.Web/AkmlSql.Web.csproj -c Debug
dotnet build src/AkmlSql.Engine/AkmlSql.Engine.csproj -c Debug
# Run a COPY of src/AkmlSql.Engine/bin/Debug/net10.0/win-x64 (robocopy it to the scratchpad) so test builds never meet a locked bin;
# loopback pairing needs no PIN; redirect stdout/stderr to files or the engine blocks on a full pipe:
#   AKML_APP_DATA_ROOT=<root>  <copy>\AkmlSql.Engine.exe --web --config <root>\engine-config.json
#   (config: {"configVersion":1,"bridge":{"enabled":true,"bindAddress":"127.0.0.1","port":47391,"webRoot":"","tokenStorePath":"<root>\\tokens.json","tokenTtlDays":1}})
dotnet run --project src/AkmlSql.Web/AkmlSql.Web.csproj --no-build -c Debug --no-launch-profile --urls http://localhost:5000
# PostgreSQL for the web checks and the live PG tests: scripts/pg-test-server.ps1 -Action Start|Status|Stop (localhost:55432, postgres/akml; a cold start can take minutes)
```

## Build Gotchas

- **Never use `dotnet build` for shell projects** — CodeTaskFactory in VSSDK requires full MSBuild
- **CTO cross-contamination root cause (FIXED 2026-08-23)**: `Microsoft.VsSDK.targets` defaults `ResourceManifest`/`CtoFileManifest`/`CtoCacheFile` from `$(IntermediateOutputPath)`, which is still empty when the import is evaluated in an SDK-style project — collapsing all three to drive-root paths (`C:\ctoFiles.json`, `C:\resources.json`, `C:\mergeCto.cache`) shared by every VSSDK project on the machine. Whichever shell project built first left its CTO name in `C:\ctoFiles.json` and the next project read it → `VSSDK1307: Could not read cto data ... AkmlSqlSsms22.cto`. Both shell csprojs now pin the three properties to `$(BaseIntermediateOutputPath)$(Configuration)\$(TargetFramework)\...` right after the VsSDK import. Solution builds (VS or MSBuild `-m`) work again. Symptom of a recurrence: `ctoFiles.json`/`resources.json`/`mergeCto.cache` reappearing at a drive root.
- **VSToolsPath / VS-restore doom loop (FIXED 2026-08-23)**: `$(VSToolsPath)` for the `Microsoft.VsSDK.targets` import is set by the `Microsoft.VSSDK.BuildTools` package's `build/*.props` (imported via `obj\*.nuget.g.props`), NOT by VS — the `MSBuild.exe.Config` fallback (`C:\Program Files (x86)\MSBuild\Microsoft\VisualStudio\v18.0`) has no VSSDK targets on this machine. If VS evaluates a shell project while restore assets are missing/broken (e.g. during an `obj` clean), the import fails (MSB4226) → project load fails → CPS nominates an EMPTY restore spec (assets show zero package refs) → VS auto-restore writes assets without the VSSDK packages → next evaluation fails again — a loop that overwrites healthy command-line restores. Both shell csprojs now carry a `VSToolsPath` fallback probe before the import (points at the NuGet cache when the normal resolution is invalid), so evaluation survives broken assets, the project loads, nomination is complete, and VS's restore self-heals. Recovery from a broken state: command-line `msbuild AKML-SQL.slnx -t:Restore`, then in VS close ALL instances and reopen the solution (do NOT rely on VS's "Restore NuGet Packages" while the loop is active).
- **Always clean obj/bin after SDK version changes** — stale NuGet cache causes wrong assembly version references
- **Installer size — empty `publish\` before publishing**: `dotnet publish` never deletes, so every old fingerprinted web bundle accumulated in `src/AkmlSql.Web/bin/Release/net10.0/publish/wwwroot` and the installer packed all of it (215 MB of web files for a 43 MB app; setup grew 104 → 120 MB over three releases). `build.ps1` and `doc/Deploy-Build-Release.ps1` now run `Clear-PublishOutput` before each publish, and `web-installer.iss` excludes `*.br`/`*.gz` (the IIS site never serves them). A manual `dotnet publish` of the web app before ISCC must clean that folder too.
- **Web E2E needs a DEBUG build of `AkmlSql.Web` — a Release-only build silently tests stale code**: `WebAppFixture` (tests/AkmlSql.Web.E2E.Tests/Harness) starts the app with `dotnet run --no-build -c Debug`. Build only Release and it serves whatever Debug bundle was last produced, so the Playwright tests exercise OLD code and report a *plausible* failure that looks exactly like a broken fix (symptom seen 2026-09-12: a chat-composer key fix appeared not to work; the handler was simply not in the running bundle). Run `dotnet build src/AkmlSql.Web/AkmlSql.Web.csproj -c Debug` before any `AkmlSql.Web.E2E.Tests` run. Quickest confirmation that you are testing the bundle you think: a temporary `Console.WriteLine` in the component shows up in Playwright's `page.Console`; no line = stale bundle. Run the suite **serially** (`dotnet test … -- xUnit.ParallelizeTestCollections=false`): every class starts the web app on :5000 (and the AI tests a mock on :11434), so parallel classes fail on the port. The spec 041 SQL tests (`WebAppFixture.WithSqlOrSkipAsync`) also need a Debug build of `AkmlSql.Engine` and a local SQL Server on localhost:1433.
- **`msbuild AKML-SQL.slnx -t:Build` without a prior `-t:Restore` fails both shell projects** with `NETSDK1004: Assets file ... project.assets.json not found` whenever `obj/` has been cleaned. Restore first (see the VSToolsPath entry above) — this is operator error, not the doom loop, and `ctoFiles.json`/`resources.json`/`mergeCto.cache` will NOT be at a drive root.
- **All shell targets use Schema 2011 v2.0 vsixmanifest** (`<PackageManifest>` root)
- **VSPackage.resx required for CTO embedding** — SDK-style projects need `VSPackage.resx` with `MergeWithCTO=true`; use `Update=` not `Include=` to avoid duplicate resource errors
- **SSMS 22 extension path is under `Release/`** — deploy to `<Root>/Release/Common7/IDE/Extensions/AkmlSql/`, not root-level
- **SSMS 22 custom menu bar** — `guidSHLMainMenu:IDG_VS_MM_TOOLSADDINS` is invisible in SSMS; use `CommandPlacement` with `IDG_VS_TOOLS_EXT_TOOLS` to place menus under Tools
- **Register commands before non-critical init** — `LoggerFactory.Initialize()` or `LoadValidator.Validate()` failures will prevent command registration if done first
- **The engine ships a native parser library (spec 042)**: `libpg_query` (via `pgsqlparser`) is in the engine publish, so single-file stays off and an engine redeploy is the whole publish folder. Parse-tree locations are UTF-8 byte offsets; map them to UTF-16 in one place (`PgScriptStatement.DocOffset`), never ad hoc.
- **PostgreSQL scripts run one command per statement (spec 042)**: the extended protocol wraps a batch in one implicit transaction, so an error in statement 3 would undo 1 and 2. `PgStatementSplitter` splits (no `GO`), the engine sends each statement alone, and `AKML_PG_TEST_CONNECTION` (see `scripts/pg-test-server.ps1`) points the live tests at a server.
- **A running `dotnet run --no-build` web dev server locks `src/AkmlSql.Web/bin`**: `dotnet test tests/AkmlSql.Web.Tests` builds the Web project and fails on it — stop the dev server first. While other suites build concurrently, rebuild only the web project with `dotnet build … -c Debug --no-dependencies --no-restore` (and `tests/AkmlSql.Web.Tests` the same way, then `dotnet test --no-build`). After every web rebuild restart the dev server AND clear the browser cache (CDP `Network.clearBrowserCache`), or the old boot manifest 404s on the new fingerprints. The console 404 for `_framework/dotnet-browser-tools/hot-reload-settings.json` is dev tooling, not the app.
- **Driving the web app from a Playwright script**: set editor text with `const m = await import('/js/akml-editor.js'); m.setText(document.querySelector('.cm-editor').closest('[id]').id, text)` (the module instance is shared with the app; `.cm-content.cmView` does not exist) and read lines from `.cm-line` elements (`innerText` doubles empty lines). Grid: scope to `[data-testid='results-pane']`; `results-cell-{r}-{c}` (dblclick → `results-cell-input`, Enter commits; an unchanged value is no commit), `results-cell-invalid-{r}-{c}` (title = the reason), `results-applybar`, `results-apply-blocked`, `results-apply`, `results-apply-message`. Connect dialog: `status-connection` → `conn-kind-sqlserver` / `conn-kind-postgresql`, `conn-server-input`, `conn-auth-windows`, `conn-database-refresh` + `conn-database-select`, `conn-pg-host/port/user/password/database`, `conn-connect-btn`; tabs are `doc-tab`. A grid with pending edits raises a `beforeunload` dialog on reload (NavigationLock) — handle it; the edits are discarded, never applied. Apply has one entry point (the button) and the engine does not log it: for write forensics read `sys.dm_exec_query_stats` BEFORE dropping the scratch table (dropping flushes its plans; Query Store is off on Northwind_AutoTest).
- **Parity goldens and autocrlf**: golden capture (`AKML_UPDATE_PARITY_GOLDEN=1`, Formatting.Tests) writes LF, so CRLF checkouts look modified — `git diff --quiet --ignore-space-at-eol -- <file>` separates EOL-only from real changes and `git diff --ignore-all-space --ignore-blank-lines --stat` proves a blank-line-only change. The web parity baselines `tests/format-parity/baselines/{default,ansi}/<corpus>.expected.sql` (first line is a marker) must move with the goldens: `AKML_REGEN_PARITY_BASELINE=1 dotnet test tests/AkmlSql.Web.Tests --filter "Category=ParityBaseline"`, or hand-edit the two files.
- **Load-sensitive suites**: `AiChatPanelCopyButtonTests` (Shell.Shared, WPF, net472) and `NotificationHostTests` (Web, timer-based) fail when other suites or a browser compete for the machine and pass alone — re-run the class before calling it a regression. `PerformanceBaselineTests.Capture_or_compare_M0_baseline` fails on this machine (FormatRequest p50 ~300 ms against the committed 150 ms) on an untouched HEAD too; recapture with `AKML_UPDATE_BASELINE=1` is a separate decision.
- **git here**: `git pull --ff-only origin master` fails with "Cannot fast-forward to multiple branches" — use `git fetch origin && git merge --ff-only origin/master`. PRs land with `gh pr merge <n> --merge` (no required checks); fast-forward local `master` afterwards. `src/AkmlSql.VS2026/` is an untracked leftover (bin/obj/.user only).

- **The Analyzer CLI is gated on its published exe (spec 047)**: `AkmlSql.Analyzer` ships trimmed and single-file, and `RuleRegistry` finds the rules by reflection with nothing referencing them statically, so trimming once removed every rule (the exe said "No issues found" for any SQL). The csproj roots `AkmlSql.Analysis` and `AkmlSql.Core` (`TrimmerRootAssembly`) and turns reflection-based System.Text.Json back on for `.casettings`. `build.ps1` and `doc/Deploy-Build-Release.ps1` run `scripts/test-analyzer-cli.ps1` against the published exe on the committed `tests/fixtures/cli` inputs and stop the release when it is silent.
- **`akml-engine.json` (spec 047)**: for IIS and Don't host, setup writes `{app}\Web\akml-engine.json` (`{"manifestVersion":1,"bridgePort":…,"scheme":"ws|wss"}`, `src/AkmlSql.Installer/web-engine-manifest.ps1`), so a static page can find the engine's port; Service hosting removes it (the engine serves the page and answers `HEAD /`). It never holds a host, PIN, token or path.
- **`codeAnalysis.squiggleStyle` is `marker` | `underline` (spec 047)**: `marker`, the default, shows Information and Hint findings as a margin marker only; warnings and errors keep their underline. `ConfigManager.MigrateSquiggleStyle` turns a stored `underline` into `marker` once and writes `squiggleStyleVersion: 1`, so an `underline` chosen afterwards stays. The web edition's equivalent is Settings › Code analysis › Advisory findings.
- **SSMS can run an engine other than the installed one (installed run 2026-11-22, F8)**: `EngineProcessManager.FindEnginePath` tries `…\Extensions\AkmlSql\Engine\AkmlSql.Engine.exe` before `{app}\Engine`. A hand-placed engine there (the 2026-10-10 private update) shadowed the 1.26.1122.1400 install, so SSMS ran the October formatter and Find Invalid Objects while the web service ran the new engine. Setup now deletes that folder (`[InstallDelete]`) and the shell prefers the engine of its own FileVersion, logging `Engine: <path> (<version>)` or a warning. When SSMS behaves like an older build, compare the two engine folders' versions first.
- **Browser Windows sign-in is the browser's user, like SSMS (owner request 2026-11-23)**: the installed engine service runs as LocalSystem, so Windows authentication from the web used to sign in as `NT AUTHORITY\SYSTEM` (in the owner's `aqmar` it saw none of the 4 tables). Now `WebSocketTransport` resolves a loopback browser with `Pairing/LoopbackCaller` (Windows' TCP table → the process at the browser's end → `WTSQueryUserToken` of its session, after checking the process runs as that user) and carries it as the `Pairing/BridgeCaller` ambient; every SQL Server open goes through `Execution/SqlOpen.OpenAsync`, which impersonates that user for Integrated Security. The periodic schema check keeps the identity it was registered under (`SchemaCacheManager`), and the handshake's `RunsAs` names the user (the Connect dialog says "Windows authentication signs in as …"). A browser on another computer, a caller that cannot be placed (session 0, a process of another user) and `bridge.windowsSignInAsBrowserUser: false` sign in as the engine's account, as before. The engine log says which: `browser process <pid> signs in to SQL Server as <user>` or `… uses the engine's account (<reason>)`. A Debug engine started by hand cannot read session tokens (no SeTcbPrivilege) and signs in as its own user, which is then the browser's too. Any new `SqlConnection` in the engine must open through `SqlOpen.OpenAsync`.
- **The axe gate (spec 047)**: `tests/AkmlSql.Web.E2E.Tests/AxeAccessibilityTests.cs` (package `Deque.AxeCore.Playwright`, test project only) runs axe with `wcag2a`, `wcag2aa` and `best-practice` on six routes in three themes and must report zero violations. It needs Debug builds of the web app and the engine (it pairs a sandbox engine for Settings › Connections). A browser test that presses Tab to accept a completion must wait for a settled list: CodeMirror ignores an accept key for a moment after the list changes (`interactionDelay`).

- **Team account content (spec 048, US8)**: once a web store is activated, formatting/snippet handlers resolve
  `TeamServices.Content.For(principal.UserId)` per request (the owner while Team mode is off). Named-pipe and
  never-activated handlers keep classic paths and mutation behavior. Enable shared read-only checks only on the
  Team instances; publishers use TeamContent (273). In Team mode browser styles/snippets are engine-authoritative,
  and PreferencesSync sends only General, Editor, Format, Queries and Code analysis through Preferences (271).
  LegacyImport reads global IndexedDB without switching the selected account database and preserves its originals.
  See spec 048's contracts and baseline before extending these paths.

- **Team backups (spec 048, Phase 11)**: `Team/Backup/BackupService` starts after the web listener, checks every
  15 minutes and makes encrypted online SQLite snapshots daily after 02:00, with a 20-hour interval between scheduled
  successes and newest-14 retention. Backup (257) and `/admin/backups` require `team.manage`. The exact default
  `team/backups` is the exception to the custom-folder exclusion rule. Restore is offline CLI work:
  `AkmlSql.Engine.exe team restore --file <archive> [--yes] [--config <path>]`, passphrase on standard input.
  It authenticates and stages before replacing the store, rewraps the key on this machine, ends sessions and keeps
  the previous folder. Only the canonical installed-service config may stop/start AkmlSqlWebEngine; tests use
  temporary configs and never that service. See `contracts/storage-and-backup.md` for path checks and restore rules.

Team-mode extension rules (spec 048): register each new request in `TeamAccessMap` as well as the router, and add
`ISessionScoped` to every engine-session payload. The reflection ratchets enforce both. Only Library 261/263 from
231–275 are wired in the desktop composition; `AllMessageTypesInProcessTests.ExpectedUnwired` contains exactly
the other Team-only requests. Any administration permission can manage every shared folder (owner clarification).
`AKML_TEST_PEERS_ARE_REMOTE` can only restrict local privileges; it must never grant them. CLI and browser tests
use explicit temporary configs/app-data roots, never the installed service's config. Setup keeps the manifest's
existing boolean `teamMode`; uninstall keeps all machine data, including the Team store. A published-engine test
uses `-nr:false` so MSBuild child nodes do not keep its redirected output pipe open.
The audit log keeps an idle SQLite connection until disposal to avoid a WAL checkpoint after every event;
per-operation connections and synchronous commits remain. The 50-user load test uses the production 600,000
password iterations and real WebSockets/SELECT loops. Installed Team acceptance can set `AKML_E2E_INSTALLED_ROOT`;
this selects installed Engine/Web bytes while retaining temporary configs, keys, stores and browser contexts.

## AutoLoad UI Contexts (Critical)

The SSMS 22 host autoloads the package on this UI context:

| Target   | AutoLoad Context GUID                          | Context Name        |
|----------|-------------------------------------------------|---------------------|
| SSMS 22  | `{B7B07F42-6013-4C67-A504-C771CBC7625A}`       | UICONTEXT_SSMS      |

## vsixmanifest InstallationTarget

| Target   | InstallationTarget Id              | Schema  |
|----------|------------------------------------|---------|
| SSMS 22  | `Microsoft.VisualStudio.Ssms`      | 2011    |

## Architecture

- **Shared Project Pattern**: `AkmlSql.Shell.Shared` (.projitems) is imported by the SSMS 22 shell project and by `AkmlSql.Shell.Shared.Tests`
- **Package GUID**: `{A1B2C3D4-1111-2222-3333-444455556666}` (shared across all targets)
- **Command Set GUID**: `{A1B2C3D4-1111-2222-3333-444455557777}`
- **Menu Commands**: About, Check for Updates, Options, Send Feedback, View Logs
- **Atomic Config Writes**: ConfigManager uses temp file + rename pattern
- **Thread-safe Logger Init**: LoggerFactory uses Interlocked.CompareExchange
- **Update Flow**: the `AKML SQL\Update Check` scheduled task (daily + at sign-in, as the user) and the shells' 24 h startup check run `AkmlSql.Updater.exe` → it writes `update-available.json`, downloads + SHA-256-verifies the installer, and shows one Windows notification per version (needs the `AKML.AKMLSQL` AppUserModelID Start-menu shortcut); SSMS offers a waiting update once at startup (`UpdateStartupPrompt`). Nothing installs without the user's click (`--install` re-verifies, then launches the installer with its UI)

### Process Boundary: Shell ↔ Engine

The shell runs inside the .NET Framework 4.7.2 VS/SSMS process. The engine is a separate `.NET 10` self-contained process. They communicate via a named pipe:

```
Pipe name: akmlsql-engine-{user-SID}-{shell-PID}
ACL: owner SID allowed, Network SID denied
Frame: [4-byte length][4-byte XOR CRC][MessagePack(RpcMessage)]
Max frame: 16 MB
```

`RpcMessage` carries: `MessageType` (int), `RequestId` (int, 0 for notifications), `Payload` (byte[]).

See [docs/ipc-api.md](docs/ipc-api.md) for all 30+ message types (the web execute family 212–220 is in `doc/ipc-api.md` › Query Execution).

### Engine Components

| Component | Class | Responsibility |
|-----------|-------|---------------|
| IPC server | `NamedPipeTransport` | Receives frames, routes them via `RpcRouter` to handlers |
| Session tracking | `SessionManager` | Holds active editor document text (10 MB limit per doc) |
| Parser | `TsqlParserService` | Thread-safe `TSql170Parser` wrapper |
| IntelliSense | `CompletionEngine` | Merges keywords + schema + snippets + functions |
| Formatter | `FormatRequestHandler` → `FormatterPipeline` | 7-stage formatting pipeline |
| Analysis | `AnalysisEngine` → `RuleRegistry` | 130+ rules across 8 categories |
| Snippets | `SnippetRequestHandler` → `SnippetLoader` | Expand/list/save/delete `.akmlsnippet` files |
| Refactoring | `RefactoringEngine` | Preview + apply (lightweight text + heavyweight schema-aware) |
| Schema cache | `SchemaCacheManager` → `SchemaMetadataService` | Phase A/B loading via `sys.*` views |
| Change detection | `ChangeDetector` | `CHECKSUM_AGG(BINARY_CHECKSUM(...))` over `sys.objects` |

### Schema Cache Lifecycle

1. **Phase A** (`PopulatePhaseAAsync`): `sys.objects` + `sys.schemas` + row-counts — target < 500ms
2. **Phase B** (`PopulatePhaseBAsync`): columns, FKs, parameters, descriptions — background task
3. **Change detection**: periodic `CHECKSUM_AGG` query; DDL regex triggers immediate Phase A refresh
4. **FK index**: `DatabaseCache.RebuildFkIndex()` builds `"schema.table"` → `List<ForeignKey>` for O(1) lookups
5. **LRU eviction**: `SchemaCacheManager` evicts least-recently-used caches when count exceeds `maxDatabases`

### Formatting Pipeline (7 stages)

```
NoformatScanner → SqlcmdPreprocessor → TSql170Parser → AstAnnotator
  → LayoutEngine → CasingEngine → TextEmitter → SemanticValidator → IdempotencyCheck
```

- A style written in SQL Prompt's model (`"sqlPrompt"` document in the `.akmlstyle`, spec 039) is laid out by `SqlPromptLayout` (`src/AkmlSql.Formatting/SqlPrompt/`) instead of LayoutEngine → rules → TextEmitter; all other stages are shared. Option semantics and where to correct them: `specs/039-sqlprompt-style-editor/spec.md`
- Stage 6 (SemanticValidator) failure → return original SQL unchanged
- Stage 7 (IdempotencyCheck) controlled by `profile.Metadata.EnableIdempotencyCheck`
- `ProfileMetadata.SkipValidation` allows test pipelines to bypass stage 6

### Analysis Engine

- `RuleRegistry` auto-discovers all `IAnalysisRule` implementations via reflection
- Rules are organized in 8 categories: Performance (PE), BestPractices (BP), Security (SE), Style (ST), Design (DE), Deprecated (DEP), Execution (EX), Naming (NM)
- Per-project overrides via `.casettings` JSON (searched upward from current file's directory)
- Inline suppressions: `-- akml-disable RuleId` / `-- akml-enable RuleId` / `-- akml-disable-line RuleId` (an `akml-disable` with no matching `akml-enable` runs to end of file — that is the whole-script scope). The original `-- noqa:` / `-- noqa-begin` / `-- noqa-end` forms still parse.
- Four disable scopes, offered narrowest-first by both the lightbulb and the warning-glyph menu (`SuppressionActions.ForIssue`): **line** and **script** write a directive into the buffer; **session** is engine-memory only (`SessionSuppressionStore`, IPC 36/136, cleared from the Manage Rules dialog); **everywhere** writes `config.json codeAnalysis.ruleOverrides`

See [docs/analysis-rules.md](docs/analysis-rules.md) for all rules.

## Key Paths at Runtime

- Config: `%AppData%/AKML SQL/config.json`
- Logs: `%AppData%/AKML SQL/logs/akmlsql-*.log`
- Update result: `%AppData%/AKML SQL/update-available.json`; downloaded installers: `%LocalAppData%/AKML SQL/cache/`
- Program files: `C:\Program Files\AKML SQL\` (64-bit installer); installs from before it stay in `C:\Program Files (x86)\AKML SQL\` — the installer takes them over in place (`MigrateLegacy32BitInstall`)
- Web machine state: `%ProgramData%\AKML SQL Web\` (config, PIN, tokens, certs, summary); public bundle: `{app}\Web`; scripts: `{app}\Support`.
- Hosting registry: `HKLM64\Software\AKML SQL\Web` (`Host`, `Exposure`, `BridgePort`, `WebRoot`; IIS-only `IisPort`, `HttpsPort`, `IisMode`), read with 32-bit fallback. Repair obtains `{app}` from the product uninstall key's `InstallLocation`.

### Extension Install Paths

| Target  | Extension Directory |
|---------|---------------------|
| SSMS 22 | `C:\Program Files\Microsoft SQL Server Management Studio 22\Release\Common7\IDE\Extensions\AkmlSql\` |

### Cache and Log Paths

| Target  | MEF/Component Cache | Activity Log | Private Registry |
|---------|---------------------|-------------|-----------------|
| SSMS 22 | `%LocalAppData%/Microsoft/SSMS/22.0_*/ComponentModelCache/` | `%AppData%/Microsoft/SSMS/22.0_*/ActivityLog.xml` | `%LocalAppData%/Microsoft/SSMS/22.0_*/privateregistry.bin` |

## Installer Details

- **Output**: `src/AkmlSql.Installer/Output/AKMLSQLSetup.exe`
- **Detection**: Registry + vswhere.exe + filesystem fallback (see `environment-scanner.iss`)
- **Post-install**: Clears MEF caches, writes config.json (only if absent)
- **Silent mode**: `/VERYSILENT /ACCEPTEULA /TARGETS=ssms22 /NOUPDATE /NOTELEMETRY` (`vs2026` from older scripts is accepted and ignored) (error reports and automatic updates are ON by default; a silent upgrade keeps the user's existing choices unless a flag is given)
- **Web hosting**: code-owned `Service` (default, automatic), `IIS` (only when ready), or `None` (files only); the engine service is installed for every choice. IIS/None use delayed automatic start. Legacy component names remain hidden behind `WebLegacyComponent` for compatibility pending S1.
- **Web flags**: `/WEB_HOST=SERVICE|IIS|NONE /WEB_EXPOSURE=LOCALHOST|LAN /BRIDGE_PORT=<p>`; `/WEB_PORT` and `/WEB_HTTPS_PORT` are IIS-only. No host flag preserves the previous host; unavailable previous IIS falls back to Service with a logged reason. Changing origin is announced before setup and in the summary.
- **Repair/uninstall**: permanent guarded Support helpers repair either host; setup hardens state/custom folders and retires legacy uninstall logs containing elevated temporary script actions. Silent uninstall keeps machine data and desktop settings without dialogs.
- **Installer tests**: real-installer smoke requires `AKML_INSTALLER_SMOKE=1` plus admin for Service or admin and IIS Ready for IIS. Set the opt-in only on disposable VMs. Routine checks use `--filter "Category!=InstallerSmoke"`.

## Key Design Decisions

| Decision | Rationale |
|----------|-----------|
| Out-of-process engine | .NET Framework ↔ .NET 10 isolation; crash safety; trimming/AOT |
| Shared `.projitems` | Shell source shared by the SSMS 22 extension and its test project |
| MessagePack for IPC | ~3× faster + smaller than JSON; strongly typed; binary-safe |
| `ConcurrentDictionary` for schema cache | Lock-free reads; multiple background writers safe |
| Phase A / Phase B loading | Phase A < 500ms for first completion; columns/FKs in background |
| `CHECKSUM_AGG(BINARY_CHECKSUM(...))` | Single scalar query for change detection; `modify_date` passed directly (not CAST to INT which truncates to day granularity) |
| Atomic config writes | `File.Replace` (netstandard2.0) / `File.Move(overwrite:true)` (.NET 10) prevents partial-write corruption |
| Named pipe + SID ACL | Local-only IPC; no network exposure; per-shell-process pipe |
| `FK index` in `DatabaseCache` | `RebuildFkIndex()` builds `"schema.table"` → list dict for O(1) vs O(N) scan |
| `LoggerFactory` reads config JSON directly | Avoids circular dependency — ConfigManager calls `Log.Error` before logger exists |
| `_cachedSettings` in `RpcContext` | Avoids per-request `ConfigManager.Load()` disk read; `EnsureSettings()` caches it, `InvalidateSettings()` drops it on `AnalysisSettingsChanged` |
| `SemanticValidator` accepts pre-parsed AST | Avoids re-parsing original SQL in stage 6 (only formatted SQL is parsed) |
| `EnableIdempotencyCheck` in `ProfileMetadata` | Lets bulk operations skip the expensive second parse pass |

## Code Conventions

### Async patterns

- All IPC handlers are `async Task<RpcMessage?>` — never use `.GetAwaiter().GetResult()` (deadlock risk in VS thread model)
- Background work uses `Task.Run(() => ...)` from `EngineProcessManager` or `SchemaCacheManager`
- `CancellationToken` is threaded through all async SQL operations

### Schema queries

- Remove `ORDER BY` from catalog queries — results are sorted in-memory after population
- Use direct JOINs to `sys.objects`/`sys.schemas` rather than scalar functions like `OBJECT_NAME()` / `OBJECT_SCHEMA_NAME()` (those cause per-row sub-lookups)
- Combine multiple `SERVERPROPERTY` or `HAS_PERMS_BY_NAME` calls into a single query returning multiple columns
- Always filter `is_ms_shipped = 0` when querying user objects

### Security

- Path validation: use `Path.GetFullPath()` canonical check, not `.Contains("..")`
- Document size limit: 10 MB per session (`MaxDocumentSizeChars` in `SessionManager`)
- Snippet JSON limit: 1 MB (`MaxSnippetJsonChars` in `SnippetRequestHandler`)
- All file paths accepted from IPC must be absolute (`Path.IsPathRooted`)

### Configuration

- `AppSettings` is the POCO for `config.json` — all sections are nested objects
- `ConfigManager.Load()` is idempotent and safe to call multiple times, but prefer caching the result
- Default log level is `"Debug"` — change via `logMinimumLevel` in `config.json`

### WPF UI conventions

The shell has three established WPF surfaces: tool-window controls, modal dialogs (`Window` subclasses), and editor margins/adornments (`IWpfTextViewMargin` / adornment layers). **New WPF UI must match these rules** or it will look out of place — especially in dark/blue theme.

- **Theme colors come from the token system** — never hardcode hex for chrome (background, foreground, border, muted text, card background, accent). Bind with `SetResourceReference(prop, ThemeTokens.X)` (or `SetResourceBinding` on a `FrameworkElementFactory`, `DynamicResourceExtension` in a `Setter`) so the colour follows theme changes; `ThemeRegistry` holds the live palette (`ThemePalette.Light` / `Dark` / `HighContrast`) and `ThemeAwareWindow` / `ThemeAwareUserControl` merge it. Options pages paint from the `PageTheme` snapshot they are handed (`PageTheme.Light` / `Dark` / `HighContrast`, chosen by `SettingsWindow.ResolvePageTheme`). The legacy `ThemeManager.Instance` is gone from new code. Semantic colors (amber for "confirm", red for "destructive", green for "success") are the only acceptable hardcoded hex — they should read the same in every theme.
- **Freeze brushes**. Use `private static SolidColorBrush Freeze(SolidColorBrush b) { b.Freeze(); return b; }` and wrap every `new SolidColorBrush(...)` in it. Frozen brushes are thread-safe, skip change notifications, and share cheaply.
- **Hoist `FontFamily` to `static readonly`**. `new FontFamily("Segoe UI")` / `new FontFamily("Consolas")` per call is a per-iteration allocation; make them class-level statics.
- **Set `Owner` via DTE HWND** before `ShowDialog()` so the dialog parents to the VS/SSMS main window and `WindowStartupLocation = CenterOwner` actually works. Reference pattern in `src/AkmlSql.Shell.Shared/History/HistoryDiffWindow.cs` — reads `EnvDTE.DTE.MainWindow.HWnd` inside a try/catch and assigns via `WindowInteropHelper.Owner`. Silent no-op when DTE is unreachable.
- **FR-005 safety dialogs**: Cancel must be `IsCancel = true` AND the `Loaded`-focused control; the "Execute/Drop/Proceed" button is *not* set as `AcceptButton`/default — it must be clicked deliberately. See `src/AkmlSql.Shell.Shared/Safety/SafetyWarningDialog.cs` for the canonical pattern.
- **Reference implementations** (study before writing new WPF code):
  - `src/AkmlSql.Shell.Shared/History/HistoryDiffWindow.cs` — minimal theme-aware `Window` with DTE owner
  - `src/AkmlSql.Shell.Shared/Safety/SafetyWarningDialog.cs` — multi-section modal dialog with cards, inline type-to-confirm, frozen brushes, extracted helper methods
  - `src/AkmlSql.Shell.Shared/Editor/SchemaProgress/SchemaProgressMargin.cs` — `IWpfTextViewMargin` with arc spinner (`Ellipse` + `StrokeDashArray { 10, 30 }` + rotating transform), fade-in/out animations, polling state machine
  - `src/AkmlSql.Shell.Shared/Formatting/FormatStylesEditorWindow.cs` (spec 020) — three-column `GridSplitter` editor modal with `ListBox` style list + `TreeView` settings tree + dynamic type-driven controls panel + live preview `TextBox`; settings tree built from a schema fetched via IPC; programmatic WPF only (no XAML); pairs with `FormatStylesEditorViewModel.cs` (debounced live preview, `ConcurrentDictionary` working values, atomic preview-sample persistence)

### Editor margin spinner pattern

For any editor-margin or adornment that needs a spinner: do **not** rotate a `Border` with a partial `BorderThickness` + `CornerRadius` (the old `SchemaProgressMargin` did this and it looked broken). Use an `Ellipse`:

```csharp
var spinner = new Ellipse {
    Width = 12, Height = 12,
    Stroke = accentBrush,
    StrokeThickness = 1.6,
    StrokeDashArray = new DoubleCollection { 10, 30 }, // ~90° arc, ~270° gap
    StrokeStartLineCap = PenLineCap.Round,
    StrokeEndLineCap = PenLineCap.Round,
    RenderTransformOrigin = new Point(0.5, 0.5),
    RenderTransform = new RotateTransform(0),
};
((RotateTransform)spinner.RenderTransform).BeginAnimation(
    RotateTransform.AngleProperty,
    new DoubleAnimation { From = 0, To = 360,
        Duration = TimeSpan.FromMilliseconds(1100),
        RepeatBehavior = RepeatBehavior.Forever });
```

The `StrokeDashArray` sum (`10 + 30 = 40`) must be ≥ the ellipse perimeter (`2πr ≈ 37.7` for a 12×12 ellipse) so only one arc segment is visible.

## Documentation

| File | Content |
|------|---------|
| [doc/architecture.md](doc/architecture.md) | Component map, startup sequence, data flows, design decisions |
| [doc/ipc-api.md](doc/ipc-api.md) | All IPC message types, request/response schemas, frame format |
| [doc/configuration.md](doc/configuration.md) | Full `config.json` schema, `.casettings`, logging, persistence markers |
| [doc/deployment.md](doc/deployment.md) | Build commands, install paths, MEF cache clearing, troubleshooting |
| [doc/analysis-rules.md](doc/analysis-rules.md) | All 130+ analysis rules with descriptions and severities |
| [doc/formatting.md](doc/formatting.md) | Formatting pipeline stages, profile schema, all options, SQL Prompt round-trip |
| [doc/progress.md](doc/progress.md) | Development log through spec 040 — per-phase task tables, clarifications, deferred follow-ups |
| [doc/WEB/](doc/WEB/) | Web edition milestone docs (M0 dispatcher/transport … M6 AI browser) + quickstarts |
| [docs/wpf-theming.md](docs/wpf-theming.md) | WPF theme token system contributor guide (introduced in spec 016) |

## Progress and Troubleshooting

See [doc/progress.md](doc/progress.md) for the full development progress log — issues, root causes, fixes, cache clearing procedures, and the per-spec progress tables.

**Latest merged work**: specs 021 → 033 merged to master through PR #249 (2026-08); specs 036 → 045 landed after (045 standalone web hosting via PR #258, 2026-11-03), then the 2026-11-03 UI scan fixes (PR #259, see the last bullet). Highlights:

- **Specs 021–028 — Web edition (Blazor WASM)**: dispatcher/transport (M0), WASM spike (M1), formatter/analyser MVP (M2), WebSocket LAN transport (M3), IIS installer (M4), IndexedDB schema cache (M5), AI in browser (M6). Shared libraries extracted for engine + web reuse: `AkmlSql.IntelliSense`, `AkmlSql.Analysis`, `AkmlSql.AI` (types keep their original `AkmlSql.Engine.*` namespaces).
- **Spec 029 — SQL-auth credentials**: DPAPI `SqlCredentialStore` (`%AppData%\AKML SQL\sql-credentials.json`), `AuthMode.SqlPassword` detection, `TestSqlConnection` IPC (93/193), `SqlCredentialDialog`, multi-window auto-resolve.
- **Spec 030 — SQL Prompt parity closure** (+ history query-session grouping follow-ups: one history entry per query session, `SessionKey` shell→engine over IPC).
- **Spec 031 — Redgate style import**: `.sqlpromptstylev2` → `.akmlstyle`; built-in "Khamis Style" + "Collapsed" styles ship in the web edition.
- **Spec 032 — Autocomplete remediation**: completion corpus gate (`tests/completion-corpus`, 1,342 cases, `CorpusGateTests` ratchet) **72.1% → 97.5%**; new `ParameterProvider`; `VariableTracker` wired; `CompletionItem.FilterText` (Key 7); FMTA-006 oscillation root-fixed (977/977 goldens green).
- **Spec 033 — Format Styles window promotion**: full style editor (load-on-select, dirty tracking, merge-save via `ProfileJsonMerger`, read-only built-ins), profile schema v2 (`parentId` hierarchy + `[SettingMeta]` on all 179 properties), new `ProfileGet` (34/134) + `ProfileRename` (35/135) IPC, Options → Format → Styles launcher page, legacy editor stack deleted.
- **Spec 037 — Multiple AI agents**: up to 20 named agents under `ai.agents` (flat `ai.provider`/`model`/`apiKey`/`endpoint` are now a derived mirror of the active agent, rewritten on every load and save — downgrade-safe); per-feature assignments (`ai.featureAgents`) + ordered fallback chain (`ai.fallbackOrder`); engine resolution seam in `AiHandlerBase` — resolve + project the feature's agent BEFORE the privacy-consent gate; additive `AiChatResponse.AgentName` (key 6) answer attribution; chat empty state deep-links into a guided add-agent flow; agent list + health badges on Options → AI Assistance.

- **Spec 039 — SQL Prompt style editor** (merged): styles are SQL Prompt documents formatted by a dedicated layout; web Format styles page (`/styles`, saves through a paired engine advertising `styles.sqlprompt.v1`, else IndexedDB); SSMS Format Styles window on SQL Prompt's model; `.json` import/export.
- **Spec 040 — SQL Prompt UI/UX parity (SSMS 22)** (merged): Options in SQL Prompt's tree and words (dead rows hidden, child options greyed under their master switch via `RowFactory`'s `parent`, number fields, options in the Command Palette, a tab-colour environments grid, the code analysis rules window in WPF, high contrast); SQL History like SQL Prompt's (full preview, open/closed state, search syntax + Advanced search, date groups, versions + compare, restore on start); Format Styles window (option search, change markers, Active Style menu, team style folder, Format SQL actions); the AKML SQL menu built from `AkmlMenuTable` (marker `akml-menu-v2`); `WindowTitles.For` titles; F1 help to `akml.khamis.work/docs` (`IPageBuilder.HelpTopic`, `HelpBinding`). Verification log: `specs/040-sqlprompt-ui-parity/baseline.md`.

- **Spec 042 — PostgreSQL support in the engine and the web edition** (merged; plan `specs/042-postgresql-support/tasks.md`; capability `dialect.postgresql.v1`, config `postgreSql.enabled`): a connection has a kind (`DatabaseKind`) carried on `ConnectionInfo.Kind` and the session; handlers dispatch by `SessionManager.KindOf` and the T-SQL parser never sees PostgreSQL text (`DialectGuard` in the engine, `IDialectGate` in the browser). The web edition connects, completes, runs one command per statement, edits results by key, formats and analyses PostgreSQL through the engine; the SSMS shell is untouched.

- **Spec 041 — SSMS-grade workspace for the web edition** (merged; plan `specs/041-web-ssms-ux-parity/tasks.md`): **US1 done** — the web results grid is `Shared/ResultSetGrid.razor` (one per result set, stacked by `Shared/ResultsPaneComponent.razor` — Results / Messages / Problems tabs, US2) over pure helpers in `Shared/Grid/` (`GridColumnLayout`, `GridSelection`, `GridSortComparer`, `GridClipboard`, `GridCellText`, `GridCellEditor`): content-fitted widths in ONE `--akml-grid-cols` track list on the grid root, drag / edge double-click / Shift+Alt+Arrow resize, spreadsheet selection with the root as the only tab stop (`aria-activedescendant`), Copy / Copy with headers / Copy as through Core `GridTextFormats` (the same formatters SSMS's Copy As now delegates to), sort that permutes display order only (edits stay keyed by fetched row), View value (`CellValueDialog`), Save results as CSV/TSV, click-to-select editing with Set to NULL (Ctrl+0) and invalid cells, pending-edit confirmations (`Editor.razor` `NavigationLock`). Values read as SSMS shows them (Core `SqlValueDisplay`; the editor and Apply keep the wire text). Engine: the 255 precision/scale sentinel is nulled (`ResultSetReader.ApplicableNumeric`), so Apply on `date`/`money` works. JS modules: `akml-results-grid.js`, `akml-ui.js` (focus stack, `copyText` with an http fallback), `akml-download.js` (`downloadText`), `akml-workspace.js` (page keys from `WorkspaceKeyMap`). **US2 done** — scripts run as SSMS runs them: `TsqlParserService.SplitBatches` splits on GO over ScriptDom's token stream (`SqlBatchSpan`, `GO n`, a bad GO line refuses the script), `ExecuteQueryHandler` runs each batch as its own command inside the session gate (errors ≤ 16 as info messages so the sets around an error are kept; a closed connection skips the rest; a timeout stops), `ExecuteOutcome` aggregates messages / counts / batches / caps into the reply (append-only keys 8–12, `ExecuteMessageDto`, `ExecuteBatchDto`, statuses Skipped / Disconnected / NoReply), Parse is `ExecuteParse` 219 → 220 under `SET PARSEONLY` (capability `execute.v2`). Web: `ResultsPaneComponent` (Results / Messages / Problems tabs, stacked sets, running state), `MessagesView` (Core `SqlMessageText`; errors jump to their line through `ExecuteLineMapper`), `QueryExecutionService` reply deadline (NoReply / Disconnected), status bar outcome and rows segments, F5 / Ctrl+F5 registered as `editor:execute` / `editor:parse`. **US3 done** — the editor page is one `.akml-workspace` CSS grid (`Pages/Editor.razor`: Schema left and AI right full height, results under the editor; sizes are CSS variables written from `WorkspaceLayout.Fit`), `SplitterComponent` + `attachSplitter` (the host is the nearest `data-splitter-host` ancestor — a parent's `@ref` is unset on a child's first render), edge strips, folding (`WorkspaceLayout.Fold`; the panel opened by hand folds last), `WorkspaceViewActions` (View menu = palette = keys: F8, Ctrl+R, F6 / Shift+F6, maximise, Reset layout; `view:toggle-ai` replaced `editor:ai`), `WorkspaceNav` (hideable nav on the editor route), `IWorkspaceLayoutStore` (IndexedDB store `workspaceLayout`, DB version 4, one record per field). Side panels and the results host stay mounted while hidden — E2E asserts visibility, not presence. **US4 done** — one Settings page (`Pages/Settings.razor`: `/settings`, `/settings/{section}`, `/diagnostics`; the old AI / schema-cache / diagnostics pages are sections in `Shared/Settings/`, built from `SettingRow` + `Services/Settings/SettingsCatalog` with a cascading `SettingsFilter`); every preference store has `ResetAsync` / `ReloadAsync` that delete only their own key (the `analysisSettings` object store holds `current`, `executionSettings` and `editorSettings`); Restore all / Export / Import through `ISettingsSection` ×7 + `SettingsPortabilityService` (envelope built from preference stores only — no keys, tokens or connections by construction); the toolbar row limit / timeout are a session-only `SessionOverride`; `akml-theme-boot.js` is a classic script reading `localStorage['akml.theme']` before first paint; code analysis off returns no findings without running the analyser. **US5 done** — documents (`Services/EditorDocument.cs` pure, `Services/EditorDocumentFlow.cs`): `SQLQuery{n}` names never reused, modified = text ≠ baseline (a programmatic set-text moves the baseline first), New / Open (UTF-8/UTF-16 BOM, 10 MB in chars and UTF-8 bytes) / Save (asks only for a default name) / Save as, `{name}.sql` UTF-8 with BOM through `IFileDownloader`; New and Open mint a new history session key; the session record carries `DocumentName` / `IsModified` / `NextDefaultNumber` through both writers and `EditorSessionStore.RestoreAsync` returns a save still in its debounce; History `TabTitle` = the name unless it is a default one; the AI dock and the style preview use the shared `TabStrip`.

- **Spec 043 — web query tabs, one Connect to database dialog, editor polish** (merged; plan `specs/043-web-query-tabs-polish/tasks.md`; evidence `baseline.md`): **query tabs** — `Services/QueryTabs.cs` (`IQueryTabs` singleton, max 20; `QueryTab` holds the document flow, its `SqlSessionState`, text, result, findings, run state and `RunSnapshot`); every tab has its own engine session id (persisted, reused after a reload) and its own connection. `ISqlConnectionService` is a **facade over the active tab's session**: its plain members read the active tab; the overloads that take a `SqlSessionState` act on that tab whatever is shown — code that awaits must capture the tab and its session BEFORE the first await and never read the facade after it. **Reattach order** (R2): a restored tab (`NeedsReattach`) sends `SessionDisconnect` and AWAITS the reply, then `ConnectionChanged` (`SqlConnectionService.ConnectAsync` does it for any connect of such a session); it reconnects on activation only when no password is needed (`ConnectionBinding.NeedsNoPassword`), otherwise on its first run through the Connect to database dialog (`IConnectionManagerController.Open(session, prefill)` + `Closed`). Closing a tab sends `SessionDisconnect{Release=true}` (engine removes the session and its schema cache); a run that comes back `NoConnection` marks the tab lost (`MarkConnectionLost`), a link drop alone changes nothing. The engine's WebSocket transport answers requests concurrently (one send lock), so runs in two tabs overlap. One CodeMirror view with swapped per-tab states (`akml-editor.js` `switchTab` / `closeTab`; text reports carry the tab id → `EditorComponent.OnTabTextChanged`); one `ResultsPaneComponent` per tab, all mounted, inactive ones hidden with `results-pane-inactive` (only the active pane carries `results-pane` / `results-tab-*`; grid ids `akml-grid-{tab}-{set}`) — browser tests that look up grid cells with two tabs holding results must scope to `[data-testid='results-pane']`. Tab strip = shared `TabStrip` with `Closable` (div tabs, `doc-tab`, `doc-tab-close`, Delete, middle click). Keys: Ctrl+Alt+PageDown / PageUp / W (`editor:next-tab` / `previous-tab` / `close-tab`; the browser owns Ctrl+Tab, Ctrl+W, Ctrl+F4). IndexedDB **version 5**: store `editorTabs` (`tab:{id}` records + one `set`); the old `editorSession/current` record migrates once into tab 1. History Open / Re-execute → `IQueryTabs.OpenInNewTabAsync` (no `?autorun`; the flag is the tab's). Also: typography token `Akml.Type.Editor.lineHeight` 1.25 → `--akml-type-editor-line-height`; Settings › Editor font; writing-assistant opt-out attributes on `.cm-content`; `color-scheme` per theme; the trust-certificate choice saved with a connection; `IDialogService.ChooseAsync` (a third button). Review of US1: a second app window gets its own engine session per tab (`ISessionLeases`, a Web Lock per session id); the Connect to database dialog opens on the tab it connects (that tab's binding as the prefill, SQL Server when it has none), so browser tests that change kind click `conn-kind-*` first; `SandboxEngine.RestartAsync` restarts the sandbox engine on the same port and token store (engine-loss tests). Second review round: where a page has no Web Locks the windows ask each other over a BroadcastChannel, and a window keeps the sessions it uses instead of the stored ones in sessionStorage (`ISessionLeases.WindowSessionAsync`), so its reload takes them back; **Cancel interrupts a running statement** (the transport reads `ExecuteCancel` mid-run, R3) — toolbar label `Cancel`, running note "Cancel stops the running statement."; a SQL Server tab is asked about an open transaction only when it closes (`IQueryExecutionService.ProbeTransactionStateAsync`, `SELECT XACT_STATE()`; never after each run, which would reset `@@ROWCOUNT`); the user's Disconnect is kept with the tab (`DisconnectedByUser`) so a reload does not reconnect it.

- **UI scan 2026-11-03 (PR #259, merged 2026-11-03)** — report with per-item status and the test sweep: `doc/WEB/ui-test-report-2026-11-03.md` §5. Design points that stay: the editor's completion opens only when `completionWanted` (`akml-editor.js`) says so from the text before the caret (CodeMirror's inherited `explicit` flag counts only at the position it was requested; Ctrl+Space records it); the shell ranks an exact match first (`CompletionItemModel.IsExactMatch`), a dot completes only a variable and leaves every other word as typed (`DotCommit`), an answer of the engine is shown only for the name it was asked for (`CompletionRequests`: a request has a place), and the box closes when the name ends (`CompletionTriggerPolicy.EndsName`) or its list was filtered by another text than the one at the caret (`CompletionRequests.FitsCaret`); grid validation is judged ONCE at commit from the text as typed and stored with the pending value (`ResultSetGrid.PendingRow`; `SqlValueDisplay.InvalidReason(typed, type, hint)` — binary only as `0x`+hex, PostgreSQL numeric by shape, PostgreSQL date left to the server, thousands separators refused on purpose), the editor reopens an invalid cell on the typed text; `SqlTypeName` keeps a PostgreSQL suffix and array marker (`MatchName`, `IsArray`) and offers the one `IsBinary` every reader uses; a server rejection names row and column (`CrudEditResult.Column`, key 6); the classic T-SQL layout honours `emptyLineBetweenStatements` (`LayoutNode.EmptyLineCount`) and puts the gap above a statement's leading comments (`LayoutNode.LeadsStatement`, structural for `WhitespaceRules`), text the parser cannot read is kept as written on its own lines (`UnparsedText`, both layouts, CRLF normalised); the explorer's `<li>` rows carry no `aria-expanded` (tree roles are a spec of their own); PostgreSQL completion offers no sequences after FROM/JOIN and key columns first. The live SSMS run of the `dbo.` fix (S1) passed on 2026-12-31. Still open from it: format on paste is not wired in SSMS 22 (S3).

- **AI agents master–detail (2026-11-04, owner chose SSMS layout B + web layout A)** — mockups: the private artifact "AI Agents Master–Detail Options" (source `artifacts/ai-agents-master-detail/`, git-ignored). **SSMS**: Options › AI assistance › Agents is a grid (`AiAgentListView`: toolbar Add…/Edit…/Duplicate/Delete/Set as active/Test, columns Name/Provider/Model/Status, empty state; double-click/Enter edits, Delete key deletes) over a selected-agent summary; Add…/Edit… open `AiAgentEditorDialog` hosting `AiAgentEditor` (the one-agent form, editing a draft copy; `TryAccept` validates with `AiAgentResolver.Validate` against the siblings). The dialog's OK only updates the working copy — the Options OK saves (Environment Variables model). An empty key box keeps the stored key; a provider switch drops it (for `custom`, a change of server too — `AiProviderTemplates.SameServer`). 2026-12 (owner request): **Show** reveals the stored key (SSMS: into the empty key box, never one this machine cannot decrypt; a revealed key OK'd unchanged keeps the stored `dpapi:` blob byte for byte; web: details Show/Copy/Hide and the form's Show, `UnwrapForCallAsync`); **Add starts from a template** — Core `AiProviderTemplates` (Groq, OpenRouter, DeepSeek, Mistral, xAI, Together, Fireworks, Cerebras, Perplexity, Qwen saved as `custom` + their OpenAI-compatible base URL; every template's CORS checked 2026-12-06), and the web has a `custom` provider (any https origin, http only on loopback; POST to base + `/chat/completions` via `AiProviders.ChatCompletionsUrl`, which also fixes a bare Ollama/LM Studio base URL; an import or edit that moves a custom agent to another server drops its key). The page CSP must admit every provider the browser calls: `connect-src` is `https:` + `http://localhost:* http://127.0.0.1:*` (`StaticWebResponder.ContentSecurityPolicy` = `web-iis-setup.ps1`, `StaticWebResponderCspTests` also checks every template endpoint); the earlier fixed provider list blocked the templates as "Could not reach the provider", and an IIS install only gets a new CSP when setup re-runs. No control but the web key box may have "API key" in its accessible name (E2E `GetByLabel("API key")`). No blank seed agent on an empty config any more (flat fields with a provider still become one). Tests drive the dialog through `AiAssistanceControls.EditorHost` (helpers in `tests/AkmlSql.Shell.Shared.Tests/AiPageTestKit.cs`); the shared test flow is `AiAgentTestFlow`; the deep link (`InitialAgentId`) opens the dialog on window `Loaded` (`OpenDeepLinkedEditor`, consumed once). **Web**: Settings › AI assistance is a list + detail panel (`AiAssistanceSection.razor`, styles `.akml-agents*` in `settings.css`); IndexedDB `aiKeys` records are AGENTS keyed by `AiProviderConfig.Id` (32-hex), several per provider; records from before keep their provider id as their id (no migration; AAD `akmlsql.aikey.{id}` unchanged for them). `IAiPreference` stores the active AGENT id; `GetActiveProviderAsync()` (default interface method) gives its provider for the privacy/browser-direct guards; `IAiClientFactory.SendAsync/StreamAsync` take the agent id. New `IAiKeyVault.SaveAgentAsync` (empty key keeps the stored one while the provider is unchanged) / `DuplicateAsync` (re-wraps); `IAiConnectionTester` (implemented by `AiClientFactory`, optional in the section) runs Test connection; `AiProviderConfig.Enabled` / `CreatedUtc` / `LastCheck`; settings export carries `agentId`/`enabled`. Browser tests: `ai-agent-add`, `ai-agent-item-{id}`, `ai-agent-form`, `ai-agent-set-active`, `ai-agent-delete` (dialog "Delete agent"), `ai-agent-needs-key-{id}`; the first agent saved becomes active.

- **Spec 047 — QA audit remediation (implemented 2026-11-22 on branch `047-qa-audit-remediation`, not merged yet)** — the 32 in-scope issues of `reports/AKML-QA-UX-Documentation-Audit.md` (WEB-006, SSMS-to-browser credential reuse, is deferred to its own spec). Decisions that stay: the published analyzer exe is smoke-tested (Build Gotchas); the web finds its engine from the page (`HEAD /` for Service hosting, `akml-engine.json` for IIS and Don't host) and Settings › Connections lists and revokes paired browsers (`pairing.manage.v1`, IPC 227–230); Save with Remember checks the login first and only then keeps the password on the engine machine; the classic formatter puts every statement on its own line, keeps procedure parameter lists as written, aligns block bodies (CASE-aware), shifts block comments as a whole and writes the line endings it was given (stage 9). A string literal or quoted identifier keeps its own line breaks and the spaces before them, through stage 9 and the trailing-whitespace pass, because they are its value; advisory findings are margin markers by default in both editions; the web reports SQL that does not parse as a `SYNTAX` Error and Parse works offline in the browser; user snippets complete (also online at a statement start, because the engine filters its list by the typed word); the Schema panel says when the engine's login cannot see every object (`SchemaPhasePayload` key 8); the Expand refactorings use the cached Phase B schema through `SchemaPhaseRehydrator`; the Refactor menu and preview are keyboard dialogs (`Shared/RefactorMenu.razor`); Find Invalid Objects reports the references checked; AI prompts say when no schema is shared; web Fix needs the server's error; the web chrome is in landmarks and axe-clean. Evidence and the fails-before log: `specs/047-qa-audit-remediation/baseline.md`.

- **Web toolbar and status bar (UX pass 2026-11-23, after the installed 1.26.1123.0537 run)**: the editor toolbar stays on ONE row from 1280 px. Button words drop out of sight in steps (`akml-tool-label--s1/--s2/--s3` at 1780 / 1580 / 1405 px; the style and database boxes narrow at 1335 px), measured connected, with engine styles listed and a query running. Execute always keeps its word. Every button keeps its aria-label and "Name (Keys)" tooltip, and Open's word is clipped, not `display:none`, because it names the file input. Viewport media queries are used, not container queries: a container would become the containing block of the toolbar's menus. Editor action messages ("Formatted.", "Already formatted: nothing to change.", "Applied: …") go to the status bar through `IWorkspaceStatus.SetNotice` (`status-notice`, shown for 12 s, cleared by a run) and never back into the toolbar, where they wrapped it. A query tab's run starts through `IWorkspaceStatus.Show(RunSnapshot.Running(…))` (`Editor.BeginRun`), the only way a run gets into the status bar, so what a run start does belongs in `Show`. The status bar:
  - names the Windows user for Windows authentication (`status-login` from `Bridge.EngineRunsAs`);
  - words the Failed pill by failure kind (Unreachable / Needs pairing / Failed);
  - drops the state words for Live and for a failure the issue strip explains;
  - shrinks the message first, then the versions and the login, never the outcome, rows, caret, kind or connection.

  `EngineAutoConnect` clears its failure whenever the bridge opens. A pairing made in Settings used to leave "No engine paired yet." to come back when that engine stopped.

- **UI test of Team mode 2026-12-29 (PR #262), fixes 2026-12-30 and 31** — report with the state of every issue: `doc/WEB/ui-test-report-2026-12-29.md` (code comments name its issue numbers, section 9 holds the ones found on the way, section 11 the open points). Shared parts that came out of it; use them instead of writing the same again:
  - **Lists**: `Shared/ListState.razor` tells loading, could not be read (Try again) and empty apart, and reads again by itself when the connection is back (`Stale` = a change got no answer). An Administration page sits in `Shared/Admin/AdminPage.razor` and reads its content from `OnAvailable`, which is also raised when a permission comes back; the list of pages is in `AdminLayout`. Rows that can come and go have a `@key`.
  - **Messages** that must be read use `INotificationService.NotifyUntilDismissed`; the four-second ones are for things that went well.
  - **Times**: `LocalTime` (the reader's zone) on member pages, `AdminTime` (UTC, and said so) in Administration and for another person's data.
  - **Names** typed by people carry `dir="auto"`: `NameList`, `MenuLabel`; `NameDirectionTests` holds the list of places.
  - **Focus**: the functions of `akml-ui.js` (`stashFocus` / `restoreFocus`, `trapTab`, `focusFirst`, `focusIfLost`, `focusFirstInvalid`, `showBesideFocus`, `holdDoubleClick`, `holdSecondPress`). A busy button stays focusable: `aria-disabled` and an early return in the handler, never `disabled`; `Shared/Admin/OnePress.cs` keeps the second click of a double click and a held Enter from being a second action.
  - **Leaving**: a command that ends in a reload (sign out, Team mode on or off) asks once, before it sends anything, through `Services/LeaveQuestion.cs`. What can be lost is registered in `IUnappliedEdits`: the grid with `Track`, a form with `<UnsavedLock What="the security policy" …>`, something that is only shown (a temporary password) with `Hold(owner, sentence, entry)`. `UnkeptTextGuard` warns when the browser cannot store the query tabs.
  - **Settings**: the preference stores change one value with `UpdateAsync(change)`, which reads the record right before it writes, so another window's change stays; `Services/Settings/SettingsStorage.cs` lets a setting work while it cannot be stored. The sync sends only the setting that changed. AI agents and their keys are never imported into an account; turning Team mode on moves only the open query tabs.
  - **Sessions**: `TeamGate` covers the page for the sign-in and for a due password and keeps it mounted below. Only input counts as use (`akml-idle.js` → `OnActivityAsync`); requests the page sends by itself carry no use.
  - **Wire**: `HandshakeResponse` key 13 `InstanceId` tells a restarted engine from a lost link. A request that never left the page throws `RequestNotSentException` or `EngineLinkLostException { Sent: false }`; after any other failure the outcome is unknown and the text must say so (`Services/LostAnswer.cs` has the sentences of the admin pages). Apply is bound to the connection the rows were read through (`Engine/Execution/ConnectionStamp.cs`, key file `connection-stamp.key` in the app-data folder). `TeamContentRequest.Replace` (key 2, none = replace as older pages do) and `TeamContentResponse.Exists` (key 4) ask before a team style is replaced.
  - **Lost answers**: a change that was sent and got no answer throws `UnansweredException` with a sentence of `LostAnswer`; the page then reads its list again and says what became of it, never "failed". A change that takes longer than a second says so (`SlowAnswer.SayAsync`). `Services/LineWatch.cs` finds a line that is dead but not closed: a request waits and no frame comes for 10 seconds, then the page asks for a sign of life, and 10 seconds later the socket is closed. The engine announces a frame above 256 KB with `AnswerComing` (278), so a big answer on a slow line does not count as dead.
  - **AI panel**: `AiPanel` stays mounted behind Chat, so a running action and its result are kept while the editor is on the screen (they are gone after a visit to another page, see section 11 of the report).
  - **History** rows are queries, not runs. What belongs to a row (the runs of one query session, or of one text without a session, on one kind of server and of one user) is defined once, in `HistoryDatabase` (`RowKey`, `RunsOf`, `InRowWith`): the list, counts, versions, star, Delete, drafts and retention all use it, and whatever acts on a row sends `GroupScope = true`. A version carries its kind and whether it is the one the row shows (`HistoryVersionDto` keys 5 and 6), and it runs where it ran (`AsShown` in `History.razor`). The question before Delete asks the engine what will go (`HistoryActions.CountDeletion`) and is worded by `HistoryDeletionText` in both editions.
  - Some tests (`SqlCredentialStoreTests`) write to the real `%AppData%\AKML SQL`: set `AKML_APP_DATA_ROOT` to a folder of your own before you run the suites.

**Open follow-ups** (see `doc/progress.md` and the spec tasks files for full lists):

Spec 041 US6 adds the session-preserving database selector (`session.database.v1`), engine host/account
identity on handshake, truthful style-source labels, grouped toolbar, schema filtering/refresh, caret and
version status, and in-app confirmation/notification paths. `akml-ui.js` also owns dismissible keyboard
toolbar help; `akml-editor.js` makes lint gutter tooltips keyboard-accessible. Browser acceptance lives in
`ShellPolishTests`, `WorkspaceAccessibilityTests`, `BrowserKeyCaptureTests` and the large-result test in
`ResultsGridTests`. `WorkspaceScreenshotTour` writes local three-theme captures under the spec's
`baseline/after/`; exclude it and `SiteScreenshotTour` from routine SC-008 runs. Release notes:
`doc/WEB/workspace-041-release-notes.md`. Run browser suites serially after all Debug builds finish;
rebuilding an engine while its sandbox is running locks the DLLs on Windows.

The final spec 041 grid checks include the cell border in auto-fit widths. `GridRowBoundary`
skips unchanged rows during pointer selection/resize; other renders invalidate all rows.
If pointer behavior changes, keep its selection/focus/clipped-title state key complete.
Web semantic `Badge` and `StatusText` tokens provide readable text/fills without
changing desktop hex values. High contrast uses inverse system colors for highlighted controls.
`QuickstartAcceptanceTests` covers width persistence, schema/navigation controls and engine loss
during execution. The baseline distinguishes these automated checks from pending manual variants.

- Spec 041: PR #255 review fix 759c6e5 accepts displayed date/time/binary text in grid edits and converts it to the engine wire format on commit; browser verification is recorded in baseline.md. US6 (T177–T208) passed its automated story gate; final SC-008 comparison has no regressions. T209 native Windows keyboard/layout checks passed in Chromium, Edge and Firefox on 2026-10-11 (3/3). Actual SSMS-started-engine grouping and Northwind checks also passed after the approved private Engine update to 1.26.1010.2224. T215 spreadsheet paste passed in Calc on 2026-10-12; all implementation tasks are checked. Workbook and cell evidence are under baseline/acceptance/. T216 is complete after the approved 2026-10-11 Web/Engine deployment (1.26.1010.2224 at http://localhost:59416/) and inspected Northwind screenshots. Edge Save as also uses Ctrl+K, Ctrl+A. The ten-user hallway study awaits participants. See `baseline.md` for results and precise manual variants. `QuerySessionStoreTests.Concurrent_creation_with_same_key_returns_one_session` is historically intermittent; it passed in the 2026-10-10 full engine run.

- Spec 040 (`tasks.md` › Deferred): commands with no handler stay off the menu (Text to SQL, AI Optimize, AI Index Analysis, Generate CRUD Procedures, Find in Results Grid, Split Table); the VSCT menu is still parented to `IDM_VS_MENU_BAR` and invisible in SSMS 22 (the runtime menu is what users see); Format SQL actions lack SQL Prompt's AS-keyword and column-alias options; History's "Record failed executions" / "Encrypt at rest" stay hidden; UI Automation walks only the first row of each group in grouped WPF lists; `ConfigManager.Save` swallows transient I/O errors (flaky `DisableRuleFixActionTests`).

- Spec 039: calibrate option interpretations against SQL Prompt's built-in style exports (user to send); manual SSMS window check. Web E2E needs `playwright.ps1 install chromium` (the Chromium build follows the restored Microsoft.Playwright 1.* package); `FormatStylesSharedEngineTests` also needs a Debug build of `AkmlSql.Engine` (it runs it sandboxed via `AKML_APP_DATA_ROOT`).

- Spec 032 pending live items: web deploy + keystroke E2E (T013), campaign re-run (T057/T058), desktop smoke (T059), final perf gate (T060), sandbox cleanup (T062). Known pre-existing red, NOT spec-032: `FormatterServiceTests`/`AnalyserServiceTests` sp031-* pending golden baselines; `PerformanceBaselineTests` environmental drift.
- Spec 033: T044/T045 (final gate + deploy/manual verification) pending user availability.
- Spec 037: Phase-9 polish items T103–T108 open (perf budgets, golden/corpus ratchets, key-leak grep, full quickstart, one-pass build); GUI-only quickstart scenarios 62/69a/70 stay manual.

## AI Chat (spec 046, implementation complete pending owner SSMS checks)

The SSMS chat binds to the ACTIVE DOCUMENT (the query window tab), not the text view that last
had the keyboard: `Ai/ChatBindingResolver.cs` (pure `Decide` + UI-thread `Resolve`, sticky last
window) feeds the header, schema poll, Send and Insert from one `ChatBinding`; refusals name the
window and log `AiChatPanel: refused to send — …` (Information). Editor-context AI commands keep
`RefactorCommandHelper.TryGetActiveRealSessionId`. Answers render through Core
`Text/ChatMarkdown.cs` (shared parser) → `Ai/ChatMessageRenderer.cs` (WPF: RichTextBox prose,
code panels with Copy/Insert) and `Shared/ChatMessageView.razor` (web). `AiAgentLabel.Format`
("Name · Provider · model") labels the SSMS picker (now in the composer bar), the web
`AiAgentSelector` (changes the one shared active agent) and answer captions; `AiChatResponse`
keys 7–8 (`AgentProvider`, `AgentModel`). New chat in both headers; `AiChatWelcomeCard` replaces
the greeting. Shell tests read answer text through `ChatPanelTestText` (answers are rich text).
Copy tests can fail with `CLIPBRD_E_CANT_OPEN` while the desktop holds the clipboard — rerun alone.

## Standalone web hosting (spec 045, merged 2026-11-03 via PR #258)

`EngineHost.RunWebAsync` serves an explicitly configured `bridge.webRoot` through
`StaticWebResponder` on the existing bridge listener. Desktop `RunAsync` ignores
the root. Keep the bundle separate from config/token state; invalid roots warn
and keep the plain page. The responder owns manifest/path validation, GET/HEAD,
ETag/Last-Modified, matching IIS CSP and bounded streams. `/akmlsql` stays plain.

Web `IPageEngine` detects the serving engine via `HEAD /`; an existing active
record wins. Page-derived HTTPS records persist `StrictScheme` and only use `wss`.
PIN pairing is prefilled from the page engine. No IndexedDB version or IPC change.
Installer source now implements the hosting wizard, persisted choices, switching,
silent matrix, state/custom-folder protection, repair and uninstall. Hidden legacy
component names and strict custom ownership checks are provisional pending VM
spikes. The owner's later continuation resumed T034: detection now uses native HEAD fetch
through `js/akml-page-engine.js`, avoiding WASM HttpClient's aborted HEAD disposal. Keep
the strict test and before/after evidence. No disposable VM or owner-upgrade acceptance is claimed.
Use `specs/045-web-standalone-hosting/baseline.md` and tasks.md for verified scope.

## Public site design (spec 044)

The owner selected Product Studio (concept A) for the marketing site. `Home.razor`
uses `wwwroot/css/product-studio.css` and progressively enhanced `product-tour.js`;
all screenshot panels remain visible without JS. `ProductScreenshot` accepts optional
`DarkPath`/`LightPath` while retaining its SSMS filename convention and existing viewer.
The viewer reads h2/h3 media headings. Marketing palette colors are additive tokens in
`docs/theme-tokens.json`, generated into both Site and Web themes to preserve the sync
gate; editor/desktop token values are unchanged. Preserve the existing visitor theme rules.
Browser setup is publicly documented at `/docs/topics/browser-setup`.

Verify this site against an isolated published local preview with a separate analytics
database/download directory. The existing Site E2E fixture targets deployed IIS; it is
not a safe source-preview command. Spec 044 has `verify.cjs` and screenshot evidence.

## Git Rules (MANDATORY)

- **NEVER commit, push, or create PRs automatically** — only when the user explicitly says "commit", "push", or "create PR"
- **NEVER run `git add`, `git commit`, `git push`, or `gh pr create`** unless directly instructed
- **NEVER amend existing commits** unless the user explicitly asks
- When asked to make code changes, ONLY make the code changes — do not stage, commit, or push them
- If you think a commit is needed, tell the user and wait for their explicit instruction
