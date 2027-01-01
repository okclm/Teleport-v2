# Teleport Mod v2 — Potential Changes

Running list of candidate changes for the Teleport mod (server side of the dynamic map),
maintained in parallel with the client's `V2-POTENTIAL-CHANGES.md`.

**Baseline:** `master` of this folder — clone of `okclm/Teleport` (v1) at `bbd563b`, plus
`2a7b59e` (snapshot of the working state at provisioning: mod version string
"Version 1.0 - 04/14/2026" + STBlade build config). Functionally identical to v1.
Line numbers below refer to that baseline unless noted.

**Repo:** push to the `v2` remote (`okclm/Teleport-v2`) only. `origin` (`okclm/Teleport`,
v1) is configured but must never receive pushes from this folder.

**Safety principle (updated 2026-12-29):** v1 was the installed fallback throughout v2
development. The user is now removing v1 from the game's Mods folder — v2 replaces v1
long-term. Parity was verified before that decision: v2 serves every v1 endpoint plus
`/events`, the same config surface, the identical MineTransitionZone synthesis, and a
strictly better teleport (facing preserved). The v1 repos stay untouched as an archive —
re-copying `Teleport.dll` remains the escape hatch if ever needed.

## Changelog

- **v2.2.3** — Two fixes from the 2027-01-01 in-game field report (the MineTransitionZone
  wrong-map incident; full timeline in the client repo's V2-POTENTIAL-CHANGES.md v2.2.4).
  (1) **Stale-position debounce:** on the first evaluator tick after a cave transition into
  MineTransitionZone the FPS rig can still report the PRE-transition position (observed:
  z=1341.58 from the CoastalRegion landing, read while inside the mine) — the z-based
  section classifier (z>80 → AuroraMine) then broadcast the WRONG section to every client;
  the correct classification followed ~205 ms later, but clients mid-load dropped it
  (their in-flight guard — fixed client-side in v2.2.4). The evaluator now holds any
  MineTransitionZone_* section change until it has been seen on 3 consecutive ticks
  (~600 ms at the 5 Hz rate) before treating it as "the" scene; while held, sceneName
  stays null (no scene event, no baseline update, PendingHello clients stay pending). A
  stale one-tick read can never reach clients; a legitimate section switch (walking
  between the mine's two sections) is delayed ~400 ms — imperceptible. (2) **Classification
  log spam:** the two "Player is in MineTransitionZone … section (identified by Z
  coordinate)" lines logged unconditionally on EVERY GetEffectiveSceneName call — the
  evaluator ticks ~5 Hz and /scene polls add more (one session produced 317 CH->PV + 6
  AuroraMine lines). They now log only when the section CHANGES (the gate resets when
  leaving the mine, so re-entry re-logs). Build: Debug, 0 new compiler warnings (the 8
  CS86xx are pre-existing), version string "Version 2.2.3 - 01/01/2027 (DEBUG)", SHA256
  fcbfc3c1c19536a884a0a26d7945bc887ccffe7781b5cc3b5fb529a6babe552a. DEPLOY: staged —
  blocked while the game runs (the live Mods DLL is locked); swap on user's close.
- **v2.2.2** — PPB smoothness + log hygiene (user's in-game test, 2026-12-31: "The PPB
  moves. Magic!" — but with "obvious lag / jerkiness"). The evaluator tick is raised
  ~1 Hz → ~5 Hz (0.2 s): at 1 Hz the blip took one step per second and could be a full
  second stale. Every evaluator read is a cheap main-thread property read and the per-tick
  position write is unlogged, so the rate costs nothing meaningful; scene/config events
  stay change-driven and keepalives remain the fallback. To keep latest.log clean at 5 Hz,
  the MineTransitionZone per-call diagnostics ("scene seen" / player position / distances)
  now log only when the raw scene changes (entering/leaving) — at 5 Hz they would otherwise
  fire ~15 lines/second while in the mine. The mock mirrors the new cadence
  (default `--interval 0.2`). Debug build SHA256
  `d883752fd99f193fb207b6e754e3901df80f1489cc9b28a369fe4a61ba121524`, **staged** in the
  Mods folder as `TeleportV2-2.2.2-staging.dll` — the live DLL swap waits for the game to
  close (Windows locks the loaded DLL); in-game re-test: pending.
- **v2.2.1** — Player-state read fix (found by the user's first in-game PPB test,
  2026-12-30: blip drew once, then froze at a wrong spot — position AND facing never
  updated). Root cause: `BuildPositionObject()` read
  `GameManager.GetPlayerManagerComponent().transform` — **the wrong object**. In TLD the
  `PlayerManager` transform is NOT the moving transform; the rig that walks/turns is
  `vp_FPSPlayer` (it carries the FPSCamera + CharacterController). Every working position
  consumer in the ecosystem reads `GetVpFPSPlayer()`: this mod's own MineTransitionZone
  section detection (which always did — its local was misleadingly named `playerManager`),
  and the MotionTracker / Telemetry mods (verified by decompiling them with ilspycmd).
  The frozen read also meant the v2.0.0 teleport "facing preservation" had been preserving
  a frozen rotation since day one (it never threw — latest.log had no "Could not read
  player rotation" — it just returned a constant). Fixes: (1) `BuildPositionObject()` now
  reads `GetVpFPSPlayer().transform.position/.forward`; (2) the teleport facing read now
  uses `GetVpFPSPlayer().transform.forward` flattened to yaw (`LookRotation`) — a pitched
  camera can never tilt the landed player; (3) the MTZ detection local renamed
  (`playerManager` → `fpsPlayer`) and its null-case log message corrected (it named
  GetPlayerManagerComponent while calling GetVpFPSPlayer). Teleport LANDING was never
  affected (target coords come from the client; `TeleportPlayer` moves the rig internally).
  Also (4): the per-tick `Experience mode category` log — which the user flagged as spam
  (303 of 583 latest.log lines in the test session) — now fires only on change; the mode
  still rides the hello/scene payloads. Debug build SHA256
  `5a5e02cea9303664a452004ed003ec2b32dbff83463160c17e8aa0fe92af745c`, deployed;
  in-game re-test: pending.
- **v2.2.0** — Player position blip feed (PPB, user-requested; the client side is
  client v2.2.0). The SSE evaluator now pushes a `position` event every tick (~1 Hz):
  {x,y,z,fx,fy,fz} — the player's position + the player transform's FORWARD VECTOR (not
  a yaw number: the client places the blip by differential mapping, so no Euler-angle
  convention is needed on the wire) — or `null` when there is no player (main menu /
  loading / read failure), which doubles as an explicit "hide the blip" and as stream
  liveness. `hello` carries `position` too (reconnects resync the blip free). Reads
  `GameManager.GetPlayerManagerComponent()` — ~~the SAME object `TeleportPlayer` moves and
  rotates, so blip and teleport can never disagree~~ **(v2.2.1: wrong object — the blip
  froze in-game; the moving transform is `GetVpFPSPlayer().transform`, fixed there)** —
  on the main-thread tick, only while a client is connected. Per-tick success writes are NOT logged (1 Hz x clients would
  drown latest.log); failures log and drop the client as before; keepalives remain a
  fallback. The staged "REST /position first" plan was skipped (the client is SSE-only
  since v2.1.0). Version strings bumped (`AssemblyInfo` 2.2.0, `MOD_VERSION_NUMBER`).
  Sandbox build verified (Debug, SHA256 `7e5a854f…`, deployed to the Mods folder); the
  mock mirrors the feed (`/mock/position`, `/mock/player`); 7-driver sandbox suite
  ALL PASS; in-game verification: pending.
- **v2.1.2** — Port convention baked in (user decision, "V1 is 8080 and V2 is 8081"):
  default `portNumber` 8080 → 8081 (settings instance + synced static) and the slider
  range narrowed to **8081–8089** so the UI can no longer steer v2 into v1's port.
  Version strings bumped (`AssemblyInfo` 2.1.2, `MOD_VERSION_NUMBER`). The client's
  `DEFAULT_SERVER_PORT` and the mock server's default port moved to 8081 in the same
  pass (client v2.1.0 — see the client task list), so no-parameter testing and the
  no-parameter client both target v2 directly. The user is additionally removing v1
  from the game's Mods folder (v2 replaces v1 long-term); the 8081 default stays
  regardless so accidental coexistence remains harmless.
- **v2.1.1** — Fix: SSE evaluator was a coroutine yielding `WaitForSeconds(1.0f)`, which
  uses SCALED game time — it froze whenever `Time.timeScale == 0` (paused/settings menus)
  and silently stopped sending hello/events (found in the 2026-12-29 in-game test: SSE
  connected, registration logged, zero events, zero errors; the mod's SSE write pattern
  was separately proven sound with a sandbox probe reproducing it byte-for-byte). The
  evaluator is now `EvaluateSseState()`, driven from `OnUpdate()` with a ~1 Hz
  wall-clock throttle — immune to timeScale and to coroutine-resumption issues. Also:
  every successful SSE write (event + keepalive) now logs to latest.log, so the next
  in-game test can distinguish "never wrote" from "wrote but bytes didn't arrive".
  Version strings bumped in `AssemblyInfo.cs` (MelonInfo 2.1.1) and `MOD_VERSION_NUMBER`.
- **v2.1.0** — SSE push (the approved transport). `GET /events` streams:
  `hello` (full state — scene + difficulty + typed config — on every connect/reconnect,
  so clients resync free), `scene` (effective scene incl. MineTransitionZone synthesis
  + difficulty, only on change) and `config` (typed JSON, only on change). A
  main-thread evaluator coroutine (~1 s tick) is the single writer; keepalive comment
  every ~15 s doubles as dead-client detection; multi-tab safe. `/events` is
  read-only (not gated by `enableTeleport`, same policy as `/scene`//`/getconfig`).
  Scene detection extracted into a shared `GetEffectiveSceneName()` so the `/scene`
  endpoint and the evaluator can never disagree. Legacy polling endpoints unchanged
  (client keeps polling as fallback until SSE is trusted in-game). Compile-verified
  in the sandbox build; in-game verification pending.
- **v2.0.0** — Baseline + first bug fixes (Priority 0 + Priority 1). Coexistence:
  assembly/namespace renamed to `TeleportV2`, MelonInfo name + settings menu label
  "Teleport v2" (fresh settings on first run), `MOD_VERSION_NUMBER` → "Version 2.0 -
  12/28/2026", `BaseOutputPath` → this copy's own `bin\`. Bugs fixed: teleport
  preserves the player's facing (was `Quaternion.identity`); settings load before the
  listener starts (port race); `/getconfig` reports the actual listening port; the
  `enableTeleport` gate blocks only `/teleport` (the map loads while teleport is off);
  `ProcessRequest` always completes the response (a hung response stalls the client's
  fetch forever). Also: a failed `Settings.OnLoad()` degrades to defaults instead of
  killing startup; the gate reads the synced static (gate and `/getconfig` can never
  disagree); confirming the port setting rebinds the listener (and re-tries after a
  failed bind). Not build-tested here — verify in-game.

## Decisions (deliberated, not planned)

- **Push transport: SSE over the existing HttpListener — approved (user decision).**
  HttpListener cannot do WebSocket protocol upgrades in this IL2CPP/Mono context; true
  WebSocket would need a raw `TcpListener` + hand-rolled RFC 6455 server (several hundred
  fiddly lines) plus hand-rolled client reconnect logic. SSE keeps the "client initiates,
  server responds" model (one request whose response streams indefinitely), reuses the
  existing listener/accept loop/CORS header, and gives free auto-reconnect via the
  browser's `EventSource`. The earlier `Teleport_Websockets` attempt (Jan 2026 repo) left
  no code behind — nothing to salvage or avoid.
- **Player position blip (arrow showing facing direction): user-requested feature** —
  see Priority 3. Staged: a polled `/position` endpoint first (works on the current
  transport), then it rides SSE push when that lands. *(Superseded 2026-12-30: the client
  is SSE-only since v2.1.0 — polling was removed after in-game verification — so PPB went
  straight to the SSE `position` event (mod v2.2.0) and the REST phase was never built.)*
- **v1 fallback strategy (updated 2026-12-29):** all v2 work lives in this folder / the
  `Teleport-v2` repo; v1 remained the escape hatch through development. The user is now
  dropping v1 from the runtime (Mods folder) — the v1 repos remain the archive-level
  fallback (re-copy the DLL to revert).

## Priority 0 — v2 coexistence baseline (prerequisites)

- [x] **Rename the mod so v1 and v2 can coexist in the game's Mods folder.** *(done —
  assembly + `RootNamespace` + both files' namespaces → `TeleportV2`, class names
  unchanged; MelonInfo name, `AddToModSettings` label and menu section → "Teleport v2";
  `AssemblyVersion`/`FileVersion` → 2.0.0.)* Both copies used to build `Teleport.dll`
  with type `Teleport.TeleportMain` — MelonLoader cannot load two mods with the same
  assembly/type names. Note: renaming means v2 starts with **fresh settings** (separate
  JsonModSettings file) — teleport must be re-enabled in the v2 menu after first install.
- [x] **Bump `MOD_VERSION_NUMBER`** *(done — new v2 string in both DEBUG and release
  configs, matching the codebase's date format)* to a v2 string, e.g.
  "Version 2.0 – 12/28/2026", mirroring the client's 2.0.0 baseline bump.
- [x] **Fix `BaseOutputPath`** — *(done: now relative `bin\`, i.e. this copy's own bin
  folder)* it pointed into the **v1** project's tree
  (`...\Mods\Teleport\bin`); building v2 no longer writes into v1's folder.
- [ ] Decide the v2 DLL build/deploy flow (manual copy to `Mods\`? post-build event?) —
  with the rename above, it can no longer overwrite the v1 DLL.
  Update (2026-12-29): sandbox builds now always use **-c Debug** (see below — Release
  strips all logging); artifact at `bin\Debug\TeleportV2.dll`, verified by SHA256.

## Priority 1 — Bugs that affect behaviour

- [x] **Teleport snaps the player's facing to identity** *(done — teleport now reads the
  player rotation inside a try/catch; if the read throws (the old code's "crashes in
  IL2CPP sometimes" fear), it falls back to identity — the old behaviour — instead of
  failing the teleport. The orphaned "Old (crashes...)" comment was removed.
  **v2.2.1 correction:** the v2.0.0 read was `playerManager.transform.rotation` — the
  WRONG object (see the v2.2.1 changelog: `PlayerManager.transform` is not the moving
  transform), so facing "preservation" silently preserved a frozen rotation. Now reads
  `GetVpFPSPlayer().transform.forward`, flattened to yaw (`LookRotation`) so a pitched
  camera can never tilt the landed player. The "Could not read player rotation" log check
  from the v2.0.0 test: it never appeared in latest.log — the frozen read never threw;
  it just returned a constant.)* Baseline: `currentRotation = Quaternion.identity` was
  passed to `TeleportPlayer`, so every teleport reset where the player faces — despite the
  README promising "preserving player rotation value".
- [x] **Startup race: listener can bind the wrong port** *(done — `Settings.OnLoad()`
  now runs **before** `Task.Run(StartListener)`, inside a try/catch: if settings fail
  to load, the listener still starts on the defaults (8080, teleport off) instead of
  not serving at all; the cancellation token is captured in a local so a settings
  restart can never hand the old task the new token.)* Baseline: `OnInitializeMelon()`
  queued `Task.Run(StartListener)` *before* `Settings.OnLoad()` ran, but `StartListener`
  reads `Settings.portNumber` (static, default 8080) — a mod configured for e.g. 8085
  could bind 8080 anyway.
- [x] **`/getconfig` reports the configured port, not the actual listening port — and
  port changes never rebind** *(done — `/getconfig` now reports `_boundPort`, the port
  the live listener actually serves (falling back to the configured value only if the
  listener isn't up yet), and confirming the settings menu rebinds the listener when
  the port changed: `NotifySettingsChanged` → `HandlePortChange`, which explicitly
  releases the old listener so the port is freed before the new one binds. This also
  gives a re-attempt path after a failed initial bind.)* Baseline: the listener prefix
  was set once at startup; changing the port in the in-game menu updated the static
  that `/getconfig` reports while the server kept serving the old port — and client
  v2.0.4 *follows* `portNumber`, so it would switch to a dead port until a page reload.
- [x] **`enableTeleport` gate blocks read-only endpoints** *(done — the gate moved into
  the `/teleport` branch only; `/scene` and `/getconfig` work while teleport is off, so
  the map client loads and can disable POI clicks from the `enableTeleport` value it
  already fetches. It reads the synced static `Settings.enableTeleport` — the same
  value `/getconfig` reports — so gate and report can never disagree, with no
  null-reference risk before `Settings.OnLoad()` has run. Implemented per the
  recommended policy; trivially reversible.)* Baseline: with teleport disabled, `/scene`
  and `/getconfig` also returned 503, so the map client could not load at all
  ("Cannot connect to game").
- [x] **Requests arriving before `Settings.OnLoad()` completes hang the client**
  *(done — a `SafeProcessRequest` wrapper around every request guarantees the response
  is always answered and closed (escaping exception → 500 → close), and the gate no
  longer touches `Settings.options` at all.)* Baseline: the gate read
  `Settings.options` (null until OnLoad ran); the NRE was thrown inside an unobserved
  `Task.Run`, no response was ever written or closed, and the browser's `fetch` (no
  default timeout) hung. The OnLoad-ordering fix above shrinks that window; the wrapper
  closes it for good.

## Priority 2 — Robustness / API contract

- [ ] **Serialize config values as proper JSON types** (Teleport.cs:427–449): every
  value is `.ToString()`-ed (`"8080"`, `"True"`, `"30"`). The client survives via JS
  coercion, but typed values (numbers, bools) are the correct contract — and a real
  `enableTeleport` boolean is what the client needs to disable POI clicks when teleport
  is off (note: the string `"False"` is *truthy* in JS). Coordinated change with the
  client; old clients keep working via coercion.
- [x] **Single source of truth for settings** — *(resolved by the Priority 1 gate
  change: every consumer — the gate, teleport, `/getconfig` — now reads the synced
  statics, so gate and report can't disagree. `OnChange` stays empty by design: menu
  edits take effect on Confirm, which is when the statics sync and the listener
  rebinds.)* Baseline: the gate read the live instance `Settings.options.enableTeleport`
  while `/getconfig` reported the static copy, synced only on `OnLoad`/`OnConfirm`.
- [ ] **Listener failure is terminal** (Teleport.cs:78–87): a port conflict (two mod
  copies, another app) logs and gives up — the client then sees connection-refused until
  the game restarts. Add a retry with backoff, or at least a re-attempt path.
  *(Partial in v2.0.0: confirming the settings menu re-attempts the bind even when the
  listener is dead — `HandlePortChange` restarts unconditionally on mismatch — but
  there's still no automatic retry/backoff.)*
  **Update (2026-12-29) — this stopped being theoretical:** during the v2.1.0 in-game
  test with v1 installed alongside v2, v1's HttpListener (loads first) owned 8080 and
  v2's bind failed with ErrorCode 183 ("conflicts with an existing registration") —
  invisible at the time because the Release build logs nothing (see the LogMessage item).
  Workaround in use: v2 settings → portNumber 8081 → Confirm (rebinds live; client opens
  `map2.html?port=8081`).
  **RESOLVED (2026-12-29, user decision): option (a)** — "V1 is 8080 and V2 is 8081" is
  the standing arrangement, implemented in v2.1.2: mod default `portNumber` 8080 → 8081
  (instance + static) and the slider range narrowed to 8081–8089 so the UI can no longer
  steer v2 into v1's port. The client's `DEFAULT_SERVER_PORT` and the mock's default port
  moved to 8081 in the same pass (the mock caveat is resolved — it moved too, so
  no-parameter browser testing still works). The user is additionally removing v1 from
  the Mods folder (v2 replaces v1 long-term); the 8081 default stays regardless so
  accidental coexistence remains harmless. Automatic retry/backoff on bind failure stays
  open (low priority now that the defaults cannot collide).
  Related limitation (observed 2026-12-29, low priority): a LIVE port change (settings →
  Confirm → rebind) strands connected clients — the old listener's Stop() kills open SSE
  streams and the client can never learn the new portNumber (its port-following only fires
  when it can still REACH the mod). Manual refresh is the workaround. Acceptable for a
  rare, deliberate action; document rather than engineer around. (Note: with the v2.1.0
  SSE-only client there is no poll channel left to fall back on, and the 15 s watchdog
  re-dials the OLD url — dead after a rebind — so a manual refresh remains the only
  recovery.)
- [ ] **`experienceMode` "Error" fallback** (Teleport.cs:406–410): on exception the mod
  returns the string `"Error"`; the client treats it as a difficulty change and reloads
  once (self-stabilising, but noisy). Consider a distinct retryable signal instead.

## Priority 3 — New feature: player position blip (user-requested)

Arrow (or dot + heading) showing where the player is and which way they face, drawn on
the current scene map.

- [x] **Server: expose player state.** *(done — v2.2.0, went straight to the SSE push:
  the REST phase was skipped because the client is SSE-only since v2.1.0 — a polled
  `/position` would have been dead on arrival. `BuildPositionObject()` reads
  `GameManager.GetVpFPSPlayer()` (**v2.2.1 correction:** v2.2.0 read
  `GetPlayerManagerComponent()` — the wrong object; `PlayerManager.transform` is NOT the
  moving transform, the 2026-12-30 in-game test showed a frozen blip. `vp_FPSPlayer` is
  the rig that walks/turns — it carries the FPSCamera + CharacterController — and is the
  source every working position consumer uses: this mod's own MineTransitionZone
  detection, plus the MotionTracker and Telemetry mods. TeleportPlayer — a PlayerManager
  method — moves that rig internally, so teleport landing was never affected) — on the
  evaluator's ~1 Hz tick: a
  `position` event every tick (`{x,y,z,fx,fy,fz}` — the transform's FORWARD VECTOR, not a
  yaw number: differential mapping needs no Euler-angle convention — or `null` when there
  is no player, which doubles as "hide the blip" and as stream liveness) + `position`
  inside `hello`. Per-tick success writes are NOT logged (1 Hz x clients would drown
  latest.log); failures log and drop the client as usual.)*
- [ ] **Open question — map north alignment:** the arrow's on-map rotation depends on how
  each map image is oriented relative to world axes. Options: derive it from the
  per-region affine transforms (`affine/*_affine.json` in the client repo, cf.
  `test_affine*.html`) if they encode rotation, or use a per-region north-offset
  constant. Decide before rendering.
  **Research findings (2026-12-29):** the affine matrices DO encode orientation — they
  are full 2×2 linear transforms (A, B, C, D), not scale+translate. Survey of all 55
  `affine/*_affine.json` (convention from `test_affine.html`:
  `pxX = A·x + B·z + Tx`, `pxY = C·x + D·z + Ty`): most regions sit at ~0° (world +X →
  screen right, +Z → screen up), but 28 of 55 deviate >5° — a ~±90° family (RuralRegion,
  IceCaveA/B, MountainPassCaveA, LongRailTransitionZone, …), a ~180° family (Dam,
  DamTransitionZone, MountainPassRegion, BlackrockTransitionZone, …), and arbitrary
  angles for caves/zones (HubCave ~38°, MountainCaveB ~−150°, MineTransitionZone_CHtoPV
  ~−124°, …). Many small calibrations (4–10 points) carry real shear/anisotropy
  (orthogonality dot product as low as 0.44 — MountainCaveA — vs 1.0 for a clean
  rotation+scale), so extracting "the" rotation angle would be approximate anyway.
  **Proposed resolution (pending user decision): differential mapping — no angle
  extraction at all.** Map the player position P and P + ε·(facing vector) through the
  same affine; the pixel-space direction between the two mapped points IS the arrow's
  on-screen rotation — automatically correct for rotation, flip, scale and shear, per
  region, with zero manual constants. The mod's position event then only needs to carry
  yaw (or the world forward vector). Caveats: pick the affine file by the SYNTHESIZED
  scene name (MineTransitionZone has 3 variants with wildly different orientations — the
  deferred CHtoPV↔AuroraMine oscillation would visibly flip the arrow); hide the blip
  gracefully when the affine fetch 404s; the data origin follows the client's P4
  hardcoded-URL item (the affine JSONs currently load from the v1 repo's raw URLs).
  **Affine data quality (recorded 2026-12-30 — user knowledge + measured scan):** the
  affine files are NOT uniformly trustworthy for PPB. Provenance (user): empty SVG per
  region → hand-place known-good POI markers → C# program fits the affine → predict the
  remaining POIs → manual visual nudge → (sometimes) re-fit. Gotcha: some source maps are
  not spatially true at all — "a list of POIs positioned to suggest where they might be" —
  and for those the affine suggestions were IGNORED and every POI hand-placed; the affine
  file was still generated but is a vestigial artifact with no predictive power. Measured
  (client repo `affine-quality-scan.md`, re-runnable via `affine-quality-scan.py`):
  residual of affine-predicted vs stored (hand-placed truth) positions splits the 53
  affine files cleanly — 11 UNTRUSTED (mean ≥ 100 px: MountainPassRegion 766, AirfieldRegion
  628, MountainCaveB 536, Dam 517, BlackrockSteamTunnelsASurvival 482, MiningRegion 432,
  MiningRegionMine 383, HubCave 289, MineTransitionZone 270, MineTransitionZone_AuroraMine
  123, BlackrockMineA 106), 3 SUSPECT (50–99 px), 39 OK (< 50 px; open regions cluster
  ~15–36). HubCave's map is a community schematic tunnel diagram whose own legend admits
  "only a simplified outline … distances and directions … rough estimation" — an affine
  over it cannot place a live player. Two structural notes: (1) multi-level caves break the
  (x,z)-only affine even with a good map — HubCave's rope-climb bottom/top share world x,z
  but sit ~1600 px apart on the map (vertical structure the projection cannot express; the
  `layerOffset` fields, non-zero in only MiningRegion + LongTransitionCave, hint the format
  anticipated layers); (2) differential mapping does NOT rescue untrusted regions — both
  probe points map through the same broken affine, so the arrow direction is wrong too.
  **PPB guard options:** (A, recommended for now) runtime self-check — PPB already fetches
  the affine + the region's POI json; compute the same residual stats client-side and gate
  the blip (off, or on-with-warning badge) when mean residual exceeds a threshold (~100 px);
  zero data changes, catches every root cause (bad map, vestigial affine, layer confusion).
  (B, later) a per-region trust flag/manifest in the data repo, set authoritatively when the
  separate spatially-accurate-map effort lands and affines are re-derived from it. Nothing
  to patch in the current affines; the future path is re-derivation from true maps.
  **Validation follow-up (2026-12-30, client repo `affine-refit-validate.py`):** refit a fresh
  LSQ affine from the stored positions and compare — hist==refit in 51/53 regions (the
  authoring pipeline's final re-generation is consistent; the generator code is not the
  culprit). Two stale affine files are fixable by refit (BlackrockSteamTunnelsASurvival
  482→15 px, MiningRegion 432→21 px — maps metric, stored positions affine-consistent).
  AirfieldRegion: map is metric (world-coordinate rulers in the margins) and stored svgY is
  perfect everywhere while stored svgX scatters 100–900 px ⇒ horizontal placements are the
  broken party, ruler-repairable. MountainPassRegion: hand-drawn map (Krueger/Robski v1.33)
  with artistic distortion + four inset-duplicated cave POIs ⇒ genuinely not affine-consistent.
  Full write-up: client repo `affine-quality-scan.md`, validation section.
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
  Update (2026-12-29): resolved by convention for now — **all dev builds use `-c Debug`**
  (user instruction; matches their other mods, which all run as Debug builds). This item
  cost a real debugging round on 2026-12-29: a Release DLL showed zero mod output in
  latest.log during the v2.1.0 in-game test, making a healthy-or-broken listener
  indistinguishable. The gate stays in the code (it's the v1 convention); the build
  configuration is the fix. Still open long-term: a config-driven log level so even
  Release builds can be made observable.
- [ ] **Hardcoded constants:** MineTransitionZone entrance distances (Teleport.cs:502,
  513 — the commented-out distance-based alternatives at :500–529) and the Z>80 section
  hack (:489, known bug noted at :478–487) — candidates for named constants/config once
  the section-detection bug is addressed. *Parity check (2026-12-29): `GetEffectiveSceneName()`
  is a verbatim extraction of v1's block, bug included — the user-observed
  CHtoPV↔AuroraMine oscillation near the trigger point is this known v1 flaw (deferred by
  the user), not a v2 regression; fixing it is a v2-side improvement with nothing to port
  from v1.*
- [ ] **README.md describes v1 behaviour** (fixed port 8080; no `/scene`, `/getconfig`,
  or config docs) — refresh for v2 once the endpoint set stabilises.

## Future / architectural

- [x] **Replace polling with SSE push** — *complete.* Server side shipped in v2.1.0
  (see Changelog); client side in map client v2.0.5; v2.1.1 fixed the frozen-evaluator
  bug (WaitForSeconds = scaled time → OnUpdate-driven). **In-game verification PASSED
  2026-12-29** (hello/scene/config pushes, MineTransitionZone synthesis names, a real
  disconnect→reconnect→resync), and the client's polling fallback was deleted in
  client v2.1.0 — SSE is now the only transport. (The workspace namesake; analysis in
  Decisions.)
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
- ~~Client P4 "data URLs hardcoded to `okclm/TLD-Map-Client/master`"~~ — **DONE in
  client v2.2.3 (2026-12-31):** all runtime data URLs (regions DB, POIs, zoom-trans;
  affine was already v2) now point at `TLD-Map-Client-v2/master` per the user's
  principle "v1 is frozen, v2 is the new world". Region/POI JSON edits land in the v2
  repo from now on; v1 is reference-only. The client's ppb driver P0 enforces it
  (data-origin guard: all four URL constants must contain `TLD-Map-Client-v2/master`).
- **Data pipeline modernization** (vision tracked in the client task list, 2026-12-31):
  the proposed in-game piece is a small capture endpoint on Teleport v2 (e.g.
  POST `/poi/mark` writing a staging file — the proven HTTP pattern, gated like
  /teleport). Recommendation: extend Teleport v2 rather than a new mod (server
  infra exists; a new mod means a new port/lifecycle/risk), and NO in-game UI —
  the browser is the editor/UI (avoids IL2CPP UI risk entirely). Everything else in
  the vision is client-side or tooling.