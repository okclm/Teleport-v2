# Teleport Mod v2 — Potential Changes

Running list of candidate changes for the Teleport mod (server side of the dynamic map),
maintained in parallel with the client's `V2-POTENTIAL-CHANGES.md`.

**Baseline:** `master` of this folder — clone of `okclm/Teleport` (v1) at `bbd563b`, plus
`2a7b59e` (snapshot of the working state at provisioning: mod version string
"Version 1.0 - 04/14/2026" + STBlade build config). Functionally identical to v1.
Line numbers below refer to that baseline unless noted.

**Repo:** push to the `v2` remote (`okclm/Teleport-v2`) only. `origin` (`okclm/Teleport`,
v1) is configured but must never receive pushes from this folder.

**Safety principle:** V1 (client + mod) stays installed and untouched. Every tier below is
independently shippable — if v2 stops paying off at any point, we simply stay on v1.

## Changelog

- *(no v2 changes yet — the Priority 0 baseline bump is the first pending change)*

## Decisions (deliberated, not planned)

- **Push transport: SSE over the existing HttpListener (recommended — awaiting approval).**
  HttpListener cannot do WebSocket protocol upgrades in this IL2CPP/Mono context; true
  WebSocket would need a raw `TcpListener` + hand-rolled RFC 6455 server (several hundred
  fiddly lines) plus hand-rolled client reconnect logic. SSE keeps the "client initiates,
  server responds" model (one request whose response streams indefinitely), reuses the
  existing listener/accept loop/CORS header, and gives free auto-reconnect via the
  browser's `EventSource`. The earlier `Teleport_Websockets` attempt (Jan 2026 repo) left
  no code behind — nothing to salvage or avoid.
- **Player position blip (arrow showing facing direction): user-requested feature** —
  see Priority 3. Staged: a polled `/position` endpoint first (works on the current
  transport), then it rides SSE push when that lands.
- **v1 fallback strategy:** all v2 work lives in this folder / the `Teleport-v2` repo;
  v1 remains the escape hatch at every step.

## Priority 0 — v2 coexistence baseline (prerequisites)

- [ ] **Rename the mod so v1 and v2 can coexist in the game's Mods folder.** Both copies
  currently build `Teleport.dll` with type `Teleport.TeleportMain` — MelonLoader cannot
  load two mods with the same assembly/type names. Proposal: assembly + `RootNamespace`
  → `TeleportV2` (class names unchanged; the full type name becomes unique), settings
  menu label → "Teleport v2". Note: renaming means v2 starts with **fresh settings**
  (separate JsonModSettings file) — teleport must be re-enabled in the v2 menu after
  first install.
- [ ] **Bump `MOD_VERSION_NUMBER`** (Teleport.cs:25–29) to a v2 string, e.g.
  "Version 2.0 – 12/28/2026", mirroring the client's 2.0.0 baseline bump.
- [ ] **Fix `BaseOutputPath`** (Teleport.csproj:61) — it currently points into the **v1**
  project's tree (`...\Mods\Teleport\bin`). Point it at this copy's own `bin\` (or make
  it relative) so building v2 never writes into v1's folder.
- [ ] Decide the v2 DLL build/deploy flow (manual copy to `Mods\`? post-build event?) —
  with the rename above, it can no longer overwrite the v1 DLL.

## Priority 1 — Bugs that affect behaviour

- [ ] **Teleport snaps the player's facing to identity** (Teleport.cs:223–229):
  `currentRotation = Quaternion.identity` is passed to `TeleportPlayer`, so every
  teleport resets where the player faces — despite the README promising "preserving
  player rotation value". The adjacent comment "Old (crashes in IL2CPP sometimes)"
  (line 231) suggests an earlier attempt to read/preserve the real rotation was
  abandoned; investigate what crashed and re-add rotation preservation safely.
- [ ] **Startup race: listener can bind the wrong port** (Teleport.cs:47–50 vs :71).
  `OnInitializeMelon()` queues `Task.Run(StartListener)` *before* `Settings.OnLoad()`
  runs, but `StartListener` reads `Settings.portNumber` (static, default 8080). If the
  pool thread wins the race, a mod configured for e.g. 8085 binds 8080 anyway. Fix:
  call `Settings.OnLoad()` before `Task.Run(...)`.
- [ ] **`/getconfig` reports the configured port, not the actual listening port — and
  port changes never rebind.** The listener prefix is set once at startup
  (Teleport.cs:71); changing the port in the in-game menu updates the static that
  `/getconfig` reports (TeleportSettings.cs:56 → Teleport.cs:427) while the server keeps
  serving the old port. Client v2.0.4 now *follows* `portNumber`, so after an in-game
  port change (or the race above) the client switches to a dead port and loses
  connectivity until a page reload. Fix: report the actual bound port (from
  `_listener.Prefixes`) and/or rebind the listener when the port setting changes.
- [ ] **`enableTeleport` gate blocks read-only endpoints** (Teleport.cs:124–131): with
  teleport disabled, `/scene` and `/getconfig` also return 503, so the map client cannot
  load at all ("Cannot connect to game"). *Design decision needed:* gate only
  `/teleport` and let read-only endpoints through, with the client disabling POI clicks
  (mirrors the client task list's "enableTeleport logged but unused" item).
- [ ] **Requests arriving before `Settings.OnLoad()` completes hang the client**
  (Teleport.cs:125 reads `Settings.options`, null until OnLoad runs): the NRE is thrown
  inside an unobserved `Task.Run`, no response is ever written or closed, and the
  browser's `fetch` (no default timeout) hangs. Fix: try/catch around the whole
  `ProcessRequest` body that always closes the response. The OnLoad-ordering fix above
  shrinks the window but doesn't eliminate it.

## Priority 2 — Robustness / API contract

- [ ] **Serialize config values as proper JSON types** (Teleport.cs:427–449): every
  value is `.ToString()`-ed (`"8080"`, `"True"`, `"30"`). The client survives via JS
  coercion, but typed values (numbers, bools) are the correct contract — and a real
  `enableTeleport` boolean is what the client needs to disable POI clicks when teleport
  is off (note: the string `"False"` is *truthy* in JS). Coordinated change with the
  client; old clients keep working via coercion.
- [ ] **Single source of truth for settings** — the gate reads `Settings.options.enableTeleport`
  (live instance, Teleport.cs:125) while `/getconfig` reports the static copy, synced
  only on `OnLoad`/`OnConfirm` (TeleportSettings.cs:51–61); `OnChange` is empty. Sync
  the statics in `OnChange` (or read the instance everywhere) so gate and report can't
  briefly disagree.
- [ ] **Listener failure is terminal** (Teleport.cs:78–87): a port conflict (two mod
  copies, another app) logs and gives up — the client then sees connection-refused until
  the game restarts. Add a retry with backoff, or at least a re-attempt path.
- [ ] **`experienceMode` "Error" fallback** (Teleport.cs:406–410): on exception the mod
  returns the string `"Error"`; the client treats it as a difficulty change and reloads
  once (self-stabilising, but noisy). Consider a distinct retryable signal instead.

## Priority 3 — New feature: player position blip (user-requested)

Arrow (or dot + heading) showing where the player is and which way they face, drawn on
the current scene map.

- [ ] **Server: expose player state.** Position (`transform.position` — already read at
  Teleport.cs:275) and facing (yaw in degrees from `transform.rotation`), plus the scene
  name. Phase 1: `GET /position` REST endpoint (client polls ~1 Hz while the map page is
  open). Phase 2: push at 1–2 Hz over SSE when that lands (client change: event source
  only). Prerequisite: the facing-preservation bug (Priority 1) should be fixed first,
  or the arrow snaps on every teleport.
- [ ] **Open question — map north alignment:** the arrow's on-map rotation depends on how
  each map image is oriented relative to world axes. Options: derive it from the
  per-region affine transforms (`affine/*_affine.json` in the client repo, cf.
  `test_affine*.html`) if they encode rotation, or use a per-region north-offset
  constant. Decide before rendering.
- [ ] **Client: render the blip** (tracked in the client task list): map live game coords
  → SVG via the same affine pipeline as POIs, draw + rotate the arrow, keep it across
  scene reloads, optionally clamp to the map edge when the player is outside the current
  region's mapped area.
- [ ] Nice-to-have later: blip colour/state from health or temperature; recent-position
  trail; blip visible even when teleport is disabled (probably yes — viewing ≠ teleporting).

## Priority 4 — Maintainability

- [ ] **Dead files:** `Teleport.cs.old` (61 KB, pre-split v1) and `MapGenerator.cs`
  (excluded from build via `<Compile Remove>`, Teleport.csproj:71 — and it declares a
  second `MelonMod` class that would clash if ever compiled). Git history preserves
  both; consider deleting in v2.
- [ ] **`LogMessage` is DEBUG-only** (Teleport.cs:31–38): release builds log nothing to
  MelonLoader, making the client's console the only observability. Consider a
  config-driven log level later.
- [ ] **Hardcoded constants:** MineTransitionZone entrance distances (Teleport.cs:302,
  313) and the Z>80 section hack (:289, with its known bug noted at :278–280) —
  candidates for named constants/config once the section-detection bug is addressed.
- [ ] **README.md describes v1 behaviour** (fixed port 8080; no `/scene`, `/getconfig`,
  or config docs) — refresh for v2 once the endpoint set stabilises.

## Future / architectural

- [ ] **Replace polling with SSE push** (the workspace namesake; analysis in Decisions).
  Scope:
  - Server: `GET /events` — `Content-Type: text/event-stream`, response held open, named
    events (`hello`, `scene`, `config`, `position`); `hello` carries full current state
    on every (re)connect so clients resync for free; keepalive comment every ~15 s;
    multi-tab safe (connection registry with disconnect detection — a failed write
    removes the connection); main-thread evaluator coroutine (~2 s) computes the
    effective scene (incl. `MineTransitionZone_*` synthesis), difficulty and config and
    pushes only on change.
  - Client (`map2.html`): `EventSource` + typed handlers replace `processPolling`; keep
    polling as automatic fallback for the first release, delete once trusted.
  - Instant scene changes also make the "Wrong region" teleport recovery (client alert +
    reload) largely unnecessary — the client always knows the current scene.
- [ ] **True WebSocket** — only if a bidirectional/binary/multi-channel need ever
  appears; would require raw `TcpListener` + RFC 6455. Not on the roadmap.

## Coordination with the client task list

- Server typed JSON ↔ client P2 "enableTeleport config is logged but unused" (needs a
  real boolean).
- Server actual-port reporting ↔ client v2.0.4 port-following (makes it strictly safe).
- SSE ↔ client Future item "Replace polling with WebSockets (or SSE)".
- Position blip ↔ client "New feature — player position blip" section.
- Client P4 "data URLs hardcoded to `okclm/TLD-Map-Client/master`": when the client v2
  data origin moves to `TLD-Map-Client-v2`, region/POI JSON edits land there, not v1.