# aiflow hub

Server for aiflow nodes: ASP.NET Core (.NET 10) minimal API with SQLite storage. It lives in `dotnet/` of
`claude-plugins` next to the plugin (`plugins/aiflow/`) and is built from the plugin files of the same commit; its
history came over from the former `aiflow-server` repository. The hub is the library `src/Aiflow.Web` (the C#
namespaces are still `Aiflow.Server`); the executable `aiflow` (`src/Aiflow`) starts it with
`aiflow up --foreground --hub`. The Python engine of the plugin is being ported into the same solution
(`docs/aiflow-dotnet-plan.md`); what is ported is listed in [`PORTED.md`](PORTED.md).
Done so far: settings, database schema, `GET /healthz`, Docker image and CI (S1); user sign-in through OIDC,
group policy, antiforgery and the audit log (S2); node authentication (S3); node snapshots, commands and the
user state/action API (S4); the server panel (S5); the end-to-end test with a real node (S6).

## Code

Solution `Aiflow.slnx`. A lower project never references a higher one; `Aiflow.Web` references only `Aiflow.Core`
and `Aiflow.View`. Each project has its test project `tests/<project>.Tests`. The class library `tests/Aiflow.Testing`
holds what the test projects share: `FakeClaude`, `FakeGh`, `RecordingRunner`, `TempProject`, `FixedClock`,
`RepoPaths`, `TestPython`, and the guard that makes a test fail when it would start a real `claude`, `gh`,
`opencode` or `opencode-cli`.

| Project | Contents | Python modules |
| --- | --- | --- |
| `src/Aiflow.Core` | `Lang` (interface language, `L(ru, en)`), `LDict`, `AiflowPaths` (aiflow home, plugin paths), `BuildInfo` (`BUILD`); `Time`, `PyJson` (JSON byte for byte as Python writes it), `ProcessInfo`, `ProcessRunner`, `Globs`, `AiflowError`; `TaskStates`, `Settings`, `Models`, `TaskKeys`, `TaskIntake`; `Store`, `FileLock`, `Reports`; `Events` (event routing and the seen file), `ServeFile` (`serve.json` of a task, `Alive`, `View`: the dev servers of a task, read-only), `Deps` (dependencies between tasks and projects), `Goals` (`Rounds`), `PanelLinks` with `IPanelLinks` (the panel links of the service: its URL, the link of a task, the registered protocol), `PyPath` (Python `Path.resolve` and `is_relative_to`), `Ci` (CI summaries), `Amendments`, `PlanApproval` with `IPlanGh`, `ProtectedPaths`, `HumanCodes`, `Comments` (markers, bot logins, the limit regex), `AfterMerge`, `VersionInfo` (plugin version and marketplace source); `BuildInfo.Version`, `ProcessRunner.Need`/`RepoRoot`, `Models.UnknownModelNote`, `Py.CloseMatches`; `RunProcess` (the injectable process run), `GhAccount` (the `gh` account of a project and its token), `GhRetry` (retries of `gh` after network failures), `Opencode` (which opencode, its major version, its own server), `Labels` (queue labels) | `aiflow_core.py`, `aiflow_task.py`, `aiflow_store.py`, `aiflow_events.py`, `aiflow_serve.py` (`alive`, `view`), `aiflow_service.py` (the panel links) |
| `src/Aiflow.Tools` | `IClaude`/`Claude` (Claude Code background sessions), `ClaudeEnv`, `AttachProbe`, `PluginUpdate`; `IGh`/`GH` (`gh` calls, PR GraphQL batches, CI runs, labels), `PrGraphql`, `FailedTests` (the failed tests of a CI log); `Prices` (model prices and the cost of usage), `Usage` (token usage of tasks, the reviewer and the coordinator), `Transcripts` (Claude transcripts: usage, the conversation, background commands), `ApiErrors` (the usage limit and API errors at the end of a session), `OpencodeMessages` (the reviewer's conversation from opencode's database) | `aiflow_tools.py`, `aiflow_usage.py` |
| `src/Aiflow.Queue` | `Prompts` (the texts of every session: planner, worker, review, CI fix, resume, amendments, goals, the search rule, dependencies between tasks and projects, `set_after`); `MergeWorkflows` (the workflows of a merge commit); `Review`: `ReviewContext` (the state of a review run and `phase.json`), `ReviewRunner` (`gh` and opencode of the reviewer), `ReviewerProcess` (the event stream of `opencode run`), `Reviewer` (the opencode reviewer: config, prompt, usage records, repair and resumed sessions), `ReviewTexts` (markers, human comments, amendments in the brief), `PlanReview` (`aiflow review-plan`), `CiChecks` (the checks of CI, the wait, `CiWatch`, infrastructure failures, logs), `MergeHelpers` (merge, `patch_id`, `diff_lines`, the final verdict, the streak of equal outcomes), `Threads` (the bot's reviews, the code threads and their verdicts), `ReviewPublish` (findings, the review body and its comments), `ReviewRound` (`aiflow review`: one round with CI, the reviewer, the verdict and the merge); `Dispatcher` (the queue pass, sessions, reports, the planner and implementation stages, the scheduler, needs_human and the retry, discussions and questions, goals, the review queue and the review stages, the merge, PR states and lines, the GitHub outage check, the finished tasks, the worktrees and after_merge, the base branch: whether it is on origin, its CI, the CI runners, the red-branch pause and its repair), `DispatchSpawners`, `MissingTool`, `Coordinator` (the coordinator chat); `Dispatch/ServeProcesses` (the dev servers of `aiflow serve`: check, stop, spawn, and the start part `ServeProcesses.Start.cs`: `Start`, `WaitReady`, `FreePort`, `CheckName`, `JoinCommand`) | `aiflow_prompts.py`, `aiflow_dispatcher.py`, `review.py`, `aiflow.py` (`open_orchestrator`) |
| `src/Aiflow.View` | the statistics (`Stats`, `Daily`), the formatters (`Formats`), the panel state (`ViewState`) and the text of `aiflow status` (`Status`) | `aiflow_view.py` |
| `src/Aiflow.Web` | one web server in two modes (see "Web server modes"): the hub (panel, `/api/*`, `/node/v1/*`, sign-in, audit, database; entry `HubHost.Run(args)`) and the local mode of the service; the action registry `ActionRegistry`; the GET routes of the local panel `Modes/LocalRoutes` (tray, daily, script log, version, transcript, the chat app preview and data) and the interface `IPanelTools` that the service implements | `aiflow_ui.py` (HTTP part), the action registry and `run` of `aiflow_actions.py` |
| `src/Aiflow.Service` | `ServiceClient` (the client of the commands: aiflow home, the registered projects, the global config, the panel and notify tokens, `PanelAction`, `Poke`, `Forget`, `NewestInstall`, `CompareVersions`); `Agentation` (the agentation source: its webhook and its event stream) and `EventAdapters` (the event sources of the service); `Mcp/` (`McpServer`, `McpTools`, `McpProjects`: the MCP server of the Claude app, run by `aiflow mcp`); the local service (`dotnet-service`): `ServiceState` (lock, info, spawn, stop, ensure), `ServiceHost` (the loop, the panel host `PanelHost`, the event sink), `ToastTexts`/`ToastQueue`, `SessionCache`, `ServiceSeams`; the panel actions (`dotnet-service-panel`): `Actions/` (`PanelActions`, `PanelContext`, `ActionTexts`, `RemoteState`) and `Desktop/` (`SessionTabs`, `WindowFocus`, `Opener`, `OpencodeModels`, `Launcher`); `PanelTools` (`IPanelTools` of the local panel: transcripts, the MCP tools, the chat app page; `dotnet-service-routes`); the node of a hub (`dotnet-node`): `Node/` (`NodeFiles`, `NodeIdentity`, `NodeHttp`, `NodeCli`, `PanelNode`: the key, `aiflow node join|status|leave`, the node in the panel); later the node client threads | `aiflow_service.py`, `aiflow_actions.py` (handlers), `aiflow_serve.py`, `aiflow_pwa.py`, `aiflow_tray.py`, `aiflow_mcp.py`, `aiflow_agentation.py`, `aiflow_node.py` |
| `src/Aiflow` | the executable `aiflow`: `Cli.Run` with `CliSeams`, the argparse-compatible parser `Args/` (every command of `aiflow.py`, its help in both languages and its usage errors); `--version`, `up --hub`, `review-plan --pr N`, `review --pr N`, `setup-worktree`, `after-merge`, `drop-worktree` (`WorktreeCommands`); `Commands/`: `report`, `status`, `stats`, `tick`, `after`, `approve`, `reply`, `model`, `amend`, `enqueue`, `init`, `doctor`, `gh-env`, `intake-rules` (and `status --intake-rules`), `chat`, `run`, `service`, `up`, `down`, `stop`, `ui`, `projects`, `forget` (`ServiceCommands`), `serve` (`ServeCommand`); `mcp` (`McpServer`); `Hooks/`: the hooks of Claude Code `aiflow hook search-guard` (the search guard and the write fence), `aiflow hook prompt`, `aiflow hook inbox`; other commands answer "not ported" (exit 1), see `PORTED.md` | `aiflow.py`, `search_guard.py`, `write_fence.py`, `prompt_hook.py`, `inbox_hook.py` |

`aiflow --version` prints `aiflow <BUILD>`: the version from `.claude-plugin/plugin.json` of the plugin root, else the
install folder name in the Claude Code plugin cache, else `dev`. The plugin root is `AIFLOW_PLUGIN_ROOT`, else the
nearest folder above the executable with `.claude-plugin/plugin.json`.

### Binaries and start time

`dotnet publish src/Aiflow -c Release -r <rid>` builds a self-contained single-file ReadyToRun `aiflow` for `win-x64`,
`linux-x64` and `linux-arm64`; macOS is not built (the settings apply only with a runtime identifier; the Docker image
publishes without one and runs on the runtime of its base image). The CI job `publish` builds the three on native
runners, runs each with `--version`, measures the start time and packs each binary alone at the root of its archive
(`aiflow-win-x64.zip`, `aiflow-<rid>.tar.gz` for the others, with the exec bit), uploaded as the workflow artifact
`aiflow-<rid>`.

On a push to `master` the job `release` publishes the three archives and `SHA256SUMS` (`sha256sum` format) as the
GitHub prerelease `build-<first 12 hex of the commit>`, never marked latest; the tag is the folder name Claude Code
gives the plugin install, which is all the wrappers know. `build-*` releases older than 30 days are deleted with
their tags, except the newest one.

The plugin wrappers in `plugins/aiflow/bin/` (`lib/engine.sh`, `lib/engine.cmd`) run this binary when the engine is
`dotnet` (`AIFLOW_ENGINE` or `engine` in `~/.aiflow/config.json`, see the plugin README): from
`~/.aiflow/bin/<sha>/`, downloaded and verified on first use, with `AIFLOW_PLUGIN_ROOT` set to the newest plugin
install. In the repository working copy they take the local build instead, made from `dotnet/` with

```
dotnet publish src/Aiflow -c Release -r <rid> -o artifacts/aiflow
```

(`dotnet/artifacts/` is ignored by git). The hooks call the binary as `aiflow hook search-guard`,
`aiflow hook prompt` and `aiflow hook inbox` (`src/Aiflow/Hooks`).

Start time of `aiflow --version` (median of 20 runs after 2 warm-up runs):

| Platform | .NET `aiflow --version` | Python `aiflow.py --version` |
| --- | --- | --- |
| Windows 11, x64 (local machine) | 28 ms | 90 ms (Python 3.12) |
| Linux x64 (Docker on the same machine, `python:3.12-slim`) | 16 ms | 62 ms (Python 3.12) |
| Windows x64 (CI `windows-latest`) | 85 ms | 164 ms (Python 3.12) |
| Linux x64 (CI `ubuntu-latest`) | 37 ms | 125 ms (Python 3.12) |
| Linux arm64 (CI `ubuntu-24.04-arm`) | 32 ms | 109 ms (Python 3.12) |

The CI numbers come from the job `publish` (its step summary has them for every run); shared runners vary from run
to run.

## Web server modes

`WebHost.Build(builder, mode)` builds the one web server of `Aiflow.Web`. A mode has three parts: the sign-in mode
(`AuthMode`), the project sources (every `IProjectSource` in DI; `GET /api/state` lists their projects in the order
of registration) and the action target (`IActionTarget`, one per mode; `POST /api/action` and `GET /api/settings`
only read the request and call it).

- Hub (`AuthMode.Oidc`, `HubHost.Run`): OIDC, cookies, antiforgery, the database, `/node/v1/*`; the projects come
  from the node snapshots (`NodeProjects`), the actions become node commands (`NodeCommands`). Everything below.
- Local (`AuthMode.Local(token, port)`, for the local service of `dotnet-service`): Kestrel listens on
  `127.0.0.1:<port>` only. A request whose `Host` (without the port) is not `127.0.0.1` or `localhost` gets `403`
  (`{"error":"forbidden"}` on `/api/*`, the text `forbidden` elsewhere); a `POST` without the header `X-Aiflow-Token`
  equal to the token of the service gets `403 {"error":"forbidden"}`. `GET /` is anonymous: `ui.html` in `local` mode
  with the token, the language of this machine (`AIFLOW_LANG`, else `lang` of `~/.aiflow/config.json`) and the CSP
  with `worker-src 'self'`. No sign-in, database, health check, rate limits or node routes: they answer `404`. The
  body of `/api/action` has no 64 KB cap; bad JSON is `400 {"error": "<parser message>"}`. The projects come from
  their folders (`LocalProjects`, the panel state of `Aiflow.View`), the actions run in-process (`LocalActions`:
  errors are `{"error": "<text>"}` in the language of the machine; the handlers are `PanelActions` of
  `Aiflow.Service`, every action of the registry). `GET /api/state` of the local mode has `node` (between `now` and
  `projects`): the link of this machine to a hub from `IPanelNode`, or `null`; the hub state has no such key. A call that does not come from the panel (`origin` is not `panel`, a node relay) gets fixed
  codes: `400 bad_command` (not an object, unknown action), `403 local_only` (an action the hub may not send),
  `404 unknown_project` (unknown, not initialized or `remote: false` in its config), the same for `tick`.
  `open_session`, `open_orchestrator` and `open_reviewer` open a terminal tab (Windows Terminal window `aiflow`, else
  `cmd`; Terminal on macOS; `x-terminal-emulator`, `gnome-terminal`, `konsole` or `xterm` on Linux); `open_url` opens only
  `http`/`https` links; `open_folder` opens the project root in the file manager.
  `GET /api/wait?gen=N` answers `{"gen": M}` after a change of the panel state or after 25 s (at once when `gen` is
  not an integer). The service panel (`AuthMode.Local(token, port)`, `service: true` in `/api/state`) also has
  `POST /api/notify` (and its `OPTIONS` preflight, CORS `*`): the notify token in `X-Aiflow-Token` or `?token=`
  (else `403`), one event or a list, the query fields added to each; the panel token is not accepted there. The
  one-project panel of `aiflow ui` passes `service: false`: no `/api/notify`. The service runs the panel in its own
  process (`PanelHost`, `127.0.0.1:<ui_port>`); a busy port leaves the service without a panel, `panel_error` in
  `service.json` says why, and it tries again every 30 s.

The registry of the panel actions (`ActionRegistry`, 36 names in the order of `aiflow_actions.py`) says for each
whether the hub may send it to a node (`RemoteOk`) and what it needs locally (nothing, a known project, an initialized
project).

## Node protocol v1

The contract is [`plugins/aiflow/protocol/`](../plugins/aiflow/protocol). The test project links it by a relative
path; tests validate every example and every server response against the schemas.

The panel comes from the plugin too: [`plugins/aiflow/scripts/ui.html`](../plugins/aiflow/scripts/ui.html) and the PWA
files `web/icon-192.png`, `web/icon-512.png`, `web/manifest.{ru,en}.webmanifest`, and the fonts folder `web/fonts/*`
(woff2 files and their OFL texts) of [`plugins/aiflow/web/`](../plugins/aiflow/web). `Aiflow.Web.csproj` embeds them
from there at build time, so a plugin change to the panel or the protocol runs the hub tests in the same PR.

## Panel

`GET /` serves `ui.html` in `server` mode to a signed-in user of the allowed group (others: OIDC redirect or `403`).
The server replaces `__AIFLOW_MODE__`, `__AIFLOW_TOKEN__` (antiforgery request token), `__AIFLOW_LANG__`
(`Aiflow__Lang`) and `__AIFLOW_NONCE__` (16 random bytes per request, base64) and sends a strict
`Content-Security-Policy` with the same nonce (`script-src 'nonce-…'`, `frame-ancestors 'none'`). The start fails
if `ui.html` lacks one of the placeholders. `/manifest.webmanifest` (language of `Aiflow__Lang`), `/icon-192.png` and
`/icon-512.png` are anonymous, and so is `GET /fonts/{file}` (the fonts folder of the plugin: `font/woff2` and
`text/plain` for the OFL texts, cached for 30 days; any other name is `404`). Every response carries `X-Content-Type-Options: nosniff`, `Referrer-Policy: no-referrer`
and `X-Frame-Options: DENY`. There is no service worker: `/sw.js` is `404`.

Every node request carries `X-Aiflow-Protocol: 1`; without it, or with another version, the server answers
`426 {"error":"unsupported_protocol","supported":[1]}`. Errors are `{"error","message"}`.

| Endpoint | Auth | Answers |
| --- | --- | --- |
| `POST /node/v1/challenge` `{"node_id"}` | none | `200 {"challenge","expires_at"}`: 32 random bytes, valid 60 s, one use, only for this `node_id` |
| `POST /node/v1/enroll` `{"public_key","name","plugin_version","challenge","signature"}` | signature, `purpose=enroll` | `202 {"node_id","status":"pending"}` (also for a repeat), `409 {"status":"approved"}`, `403 {"status":"revoked"}`, `429 too_many_pending` (20 pending) |
| `POST /node/v1/token` `{"node_id","challenge","signature"}` | signature, `purpose=token` | `200 {"token","expires_at"}` (1 hour), `403 {"status":"pending"\|"revoked"}`, `401 unknown_node` |
| `GET /node/v1/ping` | `Authorization: Bearer <token>` | `204`: lets a node check its token |
| `PUT /node/v1/state` `{"seq", "projects": [{"key", ...}], ...}` | bearer | `204` (also when `seq` is not newer: ignored); `400 bad_request`, `413 too_large`, `415 unsupported_encoding` |
| `GET /node/v1/commands?wait=<s>` | bearer | `200 {"commands": [...]}` at once when there are commands, else `204` after the wait |
| `POST /node/v1/commands/{id}/result` `{"ok", "data", "error"}` | bearer | `204`; `404 not_found` for an unknown id or a command of another node |

- The key is ECDSA P-256 (SPKI PEM). `node_id` is base64url (no padding) of SHA-256 over the SPKI DER.
- The signature is `openssl dgst -sha256 -sign` (DER, base64url) over
  `aiflow-node-v1\n<purpose>\n<Aiflow:PublicOrigin>\n<node_id>\n<challenge>` (no trailing newline).
  Without `Aiflow__PublicOrigin` the three endpoints answer `503 not_configured`.
- All other `/node/v1/*` endpoints use the `NodeBearer` scheme only: cookies are ignored; an unknown,
  expired or revoked token gets `401 {"error":"invalid_token"}` with `WWW-Authenticate: Bearer`.
  The server stores only SHA-256 of tokens; revoking a node deletes all its tokens at once.
- Rate limits (fixed window of one minute, `429 rate_limited` with `Retry-After`): per client IP —
  challenge 30, enroll 10, token 20; per `node_id` — challenge 6, enroll 3, token 6. Bodies are capped at 16 KB.
- A background service deletes expired tokens and pending requests older than 24 hours every 5 minutes.
- Audit actions: `node.enroll`, `node.enroll_expired`, `node.approve`, `node.revoke`, `node.auth_failed`,
  `node.rate_limited` (once per limit and window).
- Every authenticated node request updates the node's `last_seen` (at most once per 10 s).

### Snapshots

`PUT /node/v1/state` takes a JSON object, plain or with `Content-Encoding: gzip`; the body is capped at 10 MB
before and after decompression. `seq` is an integer ≥ 0, `projects` an array of objects whose `key` matches
`^[A-Za-z0-9_-]{1,64}$`. The server keeps one snapshot per node, as sent, and replaces it only with a greater
`seq`; `plugin_version`, when present, updates the node.

### Commands

`GET /node/v1/commands?wait=N` waits up to N seconds (default 25, at most 30; not an integer ≥ 0: `400`) and wakes
at once when a user issues a command for the node. One answer has at most 20 commands, oldest first:

```json
{"commands": [{"id": "<uuid>", "project": "<project_key>", "action": "approve", "task": "<task id or null>",
  "value": null, "later": false, "created_at": "...Z", "expires_at": "...Z", "issued_by": "<user>"}]}
```

- Life cycle: `queued` → `delivered` → `done` | `failed` | `expired`. A delivered command without a result is
  delivered again with the same `id` after 2 minutes; a command lives 10 minutes, then it is `expired` and never
  delivered.
- The node answers `POST /node/v1/commands/{id}/result` (body ≤ 1 MB): `ok: true` → `done`, `ok: false` →
  `failed` (`error: "expired"` → `expired`). The first result wins; a result for an expired command is only
  written to the audit log.
- Commands live in memory signals of one process: run one server instance.
- The cleanup service expires overdue commands and deletes final commands older than 7 days.

## Build and test

From `dotnet/`:

```
dotnet build -warnaserror
dotnet format --verify-no-changes
dotnet test
```

The image builds from the repository root (it needs the plugin panel); `Dockerfile.dockerignore` lets in only the
build inputs. Its entrypoint is `dotnet aiflow.dll up --foreground --hub`:

```
docker build -f dotnet/Dockerfile .
```

CI: [`.github/workflows/dotnet.yml`](../.github/workflows/dotnet.yml) runs format, build and tests on Ubuntu and
Windows, `docker build` and the end-to-end test on every PR and push to `master` (GitHub-hosted runners).
[`.github/workflows/hub-image.yml`](../.github/workflows/hub-image.yml) publishes `ghcr.io/tabacat/aiflow` on a push to
`master` (tags `edge` and `sha-<short>`) and on `v*` tags (`<version>`, `<major>.<minor>`, `latest`).

## End-to-end test

`e2e/` runs the whole chain in docker compose: the server image behind nginx with TLS, and a real aiflow node
(the plugin from `plugins/aiflow/` of the working tree, with Python, `git`, `openssl` and a stub project).
The scenario: `aiflow node join` → approve through `/api/nodes/<id>/approve` → the snapshot in `/api/state` →
`pause` through `/api/action` and the node's queue is paused → `enqueue` and the task is in the snapshot → stop the
server, the node keeps making queue passes → start the server, the node reconnects → revoke the node, it reports
`revoked` and makes no more requests (checked in the nginx access log for 30 s). CI job `e2e` runs it on every PR.

Prerequisites: Docker with compose v2, Python 3.10+ (standard library only). Run from the repository root:

```
python3 dotnet/e2e/run.py
```

It builds the images (both from the repository root context), runs every step with a deadline (a failure names the
step), prints `docker compose logs` of all services on failure and always ends with `docker compose down -v` and the
removal of the node image. A run takes a few minutes. `E2E_PORT` changes the host port of nginx (default `8443`, bound
to `127.0.0.1`; in GitHub Actions a free port); `E2E_KEEP=1` leaves the containers and the node image for a look around
(then `docker compose -p aiflow-e2e down -v --rmi local` and `docker image rm aiflow-e2e-node`). The test network takes
a `/24` of `10.213.0.0/16` that no Docker network on the host uses, and in GitHub Actions the compose project is named
after the run, so parallel runs on one Docker host do not collide.

The protocol contract, the panel and the node of the end-to-end test all come from `plugins/aiflow/` of the same
commit: there is nothing to bump.

Test sign-in: the server in the test runs with `ASPNETCORE_ENVIRONMENT=E2E` and `Aiflow__TestAuth=true`.
`POST /e2e/login {"user": "<name>", "groups": ["aiflow"]}` then signs in the normal cookie session (`204`); the rest is
the real path: the group policy, `GET /api/session` and the antiforgery token, the `login` audit entry. OIDC is not
registered, and a page without a session answers `401`. It is safe because it cannot be turned on by accident: the
flag works only together with the `E2E` environment, the flag in any other environment stops the start, a loud
warning is logged at start, and without the flag `/e2e/login` does not exist and the OIDC settings stay required.

## Deployment

### Settings (environment variables)

| Variable | Default | Meaning |
| --- | --- | --- |
| `Aiflow__PublicOrigin` | none | Public origin, `https://host` without path and trailing `/`. Validated at start when set. |
| `Aiflow__KnownProxies` | empty | Comma-separated IPs or CIDRs of reverse proxies whose `X-Forwarded-For` / `X-Forwarded-Proto` are trusted. Empty: only loopback is trusted. An invalid entry stops the start. |
| `Aiflow__DataDir` | `/data` in the image, `./data` otherwise | Folder with the SQLite file `aiflow.db` and the DataProtection keys in `keys/`. |
| `Aiflow__Lang` | `en` | Panel language (`ru` or `en`; another value stops the start): the page, the manifest and `lang` of `GET /api/state`; never taken from a node. |
| `ConnectionStrings__Aiflow` | `Data Source=<DataDir>/aiflow.db` | Overrides the database connection string. |
| `Oidc__Authority` | none, **required** | OIDC issuer URL (Authelia), absolute `https://` URI. |
| `Oidc__ClientId` | none, **required** | OIDC client id. |
| `Oidc__ClientSecretFile` | none, **required** | Path to a readable file with the client secret, never the secret itself. Read once at start, surrounding whitespace trimmed. |
| `Oidc__AllowedGroups` | `aiflow` | Comma-separated groups; a user needs at least one of them. Compared case-sensitively. |
| `Oidc__GroupsClaim` | `groups` | Claim with the user's groups (ID token or userinfo). |
| `Aiflow__TestAuth` | `false` | Test sign-in for the end-to-end test instead of OIDC (see "End-to-end test"). Allowed only with `ASPNETCORE_ENVIRONMENT=E2E`; in any other environment the start fails. Never set it on a real server. |
| `ASPNETCORE_URLS` | `http://+:8080` (image) | Listen address. |

On start the app creates the data folder and applies all pending EF Core migrations. If a migration fails, the process exits.
The app also refuses to start when an OIDC setting marked required is missing or the secret file cannot be read.

Persist `/data`: it holds the database and the DataProtection keys (`/data/keys`). The container runs as the non-root user `app` (UID 1654).

### docker compose

```
printf '%s' '<client secret>' > oidc_client_secret.txt   # readable by UID 1654 in the container; do not commit it
docker compose up -d
curl http://127.0.0.1:8080/healthz
```

See [`docker-compose.yml`](docker-compose.yml). It runs the published image `ghcr.io/tabacat/aiflow:edge` (the latest
build of `master`); put a `sha-<short>` tag there to pin one build. It publishes the port on `127.0.0.1` only: put a reverse proxy in front. `AIFLOW_PORT` changes the host port.
The image has no shell and no curl, so the compose file has no `healthcheck`; use `/healthz` from the proxy or a monitor.

### nginx

```nginx
server {
    listen 443 ssl;
    server_name aiflow.example.com;

    # ssl_certificate ...; ssl_certificate_key ...;

    client_max_body_size 11m;

    location / {
        proxy_pass http://127.0.0.1:8080;
        proxy_set_header Host $host;
        proxy_set_header X-Forwarded-For $remote_addr;
        proxy_set_header X-Forwarded-Proto $scheme;
    }
}
```

Set `Aiflow__KnownProxies` to the address nginx connects from (for nginx on the host and a published port, the Docker bridge gateway, for example `172.16.0.0/12`). Headers from other addresses are ignored.

### Authelia OIDC client

Add a client to the Authelia configuration (`identity_providers.oidc.clients`):

```yaml
- client_id: aiflow
  client_name: aiflow
  client_secret: '$pbkdf2-sha512$...'   # hash of the secret stored in Oidc__ClientSecretFile
  public: false
  authorization_policy: two_factor
  redirect_uris:
    - https://aiflow.example.com/signin-oidc
  scopes: [openid, profile, email, groups]
```

Users in a group listed in `Oidc__AllowedGroups` (default `aiflow`) are allowed in.

The cookies are `Secure`: sign-in works only over HTTPS (behind nginx with `X-Forwarded-Proto: https` from a known proxy),
not on a plain `http://` local run.

## Sign-in and the user API

- Sign-in: OIDC authorization code with PKCE (`S256`), callback `/signin-oidc`. Claims come from the ID token and the
  userinfo endpoint; tokens are not stored. The session is the cookie `__Host-aiflow` (`HttpOnly`, `Secure`,
  `SameSite=Lax`), 12 hours with sliding renewal. Group membership is read at sign-in only: a user removed from the
  group in Authelia keeps access until the session ends.
- Access: policy `user` — signed in and at least one group from `Oidc__AllowedGroups`. On `/api/*` without a session:
  `401 {"error":"unauthorized"}` (no redirect); without an allowed group: `403 {"error":"forbidden"}`. Pages without a
  session redirect to Authelia; without a group they answer `403`.
- Path split: `/node/v1/*` never reads the user cookie; `/api/*` and pages accept only the cookie session.
  `/healthz` is anonymous.
- Antiforgery: every `/api/*` request other than `GET`, `HEAD`, `OPTIONS` needs the header `X-Aiflow-Token` with the
  token from `GET /api/session` (bound to the user and to the cookie `__Host-aiflow-af`); otherwise
  `400 {"error":"antiforgery"}`.

| Endpoint | Answer |
| --- | --- |
| `GET /api/session` | `{"user": "<preferred_username>", "name": "<name or null>", "token": "<antiforgery token>"}`. The panel calls it at load and sends `token` as `X-Aiflow-Token` on every `POST`. |
| `POST /api/logout` | `200 {}`; ends the session. |
| `GET /api/audit?before=<id>&limit=<n>` | `{"entries": [{"id", "at", "actor", "ip", "action", "details"}], "next": <id or null>}`. Newest first; `before` is an exclusive entry-id cursor; `limit` defaults to 50 and is clamped to 1..200; pass `next` as `before` for the next page. Invalid values: `400`. |
| `GET /api/nodes` | `{"nodes": [{"id", "fingerprint", "name", "status", "created_at", "approved_at", "approved_by", "last_seen", "online", "plugin_version"}]}`; `fingerprint` = first 20 characters of `id` in groups of 4. Order: pending, approved, revoked, then name. Expired pending requests are not listed. |
| `POST /api/nodes/{id}/approve` · `/revoke` · `/rename` `{"name"}` | `200` with the node. `404 not_found` (unknown or expired); `409 conflict` (approve: not pending; revoke: already revoked); rename: name trimmed, 1–64 characters, no control characters, else `400 bad_request`. A revoked node's tokens are deleted at once. Audit: `node.approve`, `node.revoke` (`{node_id, name}`), `node.rename` (`{node_id, from, to}`) with the user and IP. |
| `GET /api/state` | `{"version", "lang", "service": true, "now", "projects": [...]}`: the projects of every approved node with a snapshot, `key` = `<node_id>/<project_key>`, each with `node: {"id", "name", "online", "last_seen", "plugin_version", "snapshot_at"}`; `online` = seen within 90 s. An offline node keeps its last snapshot. |
| `POST /api/action` `{"project": "<node_id>/<key>", "action", "id", "value", "later"}` | Only the actions `tick, pause, resume, retry, approve, undo, cancel, hold, unhold, amend, after, set_description, set_explorer, set_reviewer_model, enqueue, get_settings` (the remote actions of the registry that the node protocol v1 carries); others: `400 local_only`. `enqueue` needs `value.title` and `value.text`. Unknown node or project: `404 unknown_project`. Waits up to 15 s for the node: `200` with the node's data, `400 {"error": "<node error>"}`, or `202 {"queued": true, "command": "<id>"}`. Body ≤ 64 KB. |
| `GET /api/commands/{id}` | `{"id", "status", "project", "action", "task", "created_at", "expires_at", "delivered_at", "issued_by", "result"}`; `result` is `{"ok", "data", "error"}` or `null`. |
| `GET /api/settings?project=<node_id>/<key>` | `get_settings` through the node, answered like `POST /api/action`. `test_command` and `worktree_setup` are always removed. |

Errors of the user API: `{"error": "<code>", "message": "<text>"}`.

The audit log records `login` (details `{"allowed": true|false}`, also for users without a group) and `logout`;
the actor is `preferred_username` (or `sub`), the IP is the client address after the forwarded headers.
Commands add `command.issue`, `command.rejected`, `command.result` (actor `node:<id>`) and `command.expired`
(actor `server`, exactly once per command).

> **Warning:** do not put Authelia forward-auth (`auth_request`) on the aiflow host. The server authenticates users through OIDC and nodes through their own tokens; a forward-auth gate in front would block the node requests.
