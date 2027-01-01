using Il2Cpp;
using Il2CppSystem.Security.Cryptography;
using Il2CppTLD.Gameplay.Tunable;
using MelonLoader;
using System;
using System.Collections;
using System.ComponentModel.Design;
using System.IO;
using System.Net;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace TeleportV2
{
    public class TeleportMain : MelonMod
    {
        //public string MOD_VERSION_NUMBER = "Version 1.0 - 03/30/2026";      // The version # of the mod.

#if DEBUG
        public const string MOD_VERSION_NUMBER = "Version 2.2.3 - 01/01/2027 (DEBUG)";      // The version # of the mod.
#else
        public const string MOD_VERSION_NUMBER = "Version 2.2.3 - 01/01/2027";      // The version # of the mod.
#endif

        public static void LogMessage(string message, [CallerLineNumber] int lineNumber = 0, [CallerMemberName] string? caller = null)
        {
            // *** This if DEBUG statement will enable all LogMessage text going to the MelonLoader logger in the Debug configuration.
#if DEBUG
            // Use static MelonLogger so this method can be called from static contexts (Harmony hooks, etc.)
            MelonLogger.Msg("." + caller + "." + lineNumber + ": " + message);
#endif
        }

        private HttpListener _listener;
        private CancellationTokenSource _cts;
        private int _boundPort = 0;               // The port the listener is ACTUALLY serving (0 = not listening).
        private static TeleportMain? _instance;   // Set in OnInitializeMelon so the settings menu can restart the listener.

        // ==================== SSE (Server-Sent Events) ====================
        // v2.1: GET /events streams scene/config changes to connected clients (browser
        // EventSource), removing the "wait for the next poll" latency. v2.2.0 adds the
        // `position` event (player blip feed, ~5 Hz) + position inside `hello`. HTTP threads
        // only REGISTER connections (marking them for a hello); the main-thread evaluator
        // (EvaluateSseState, driven from OnUpdate) is the single writer for all streams. All stream access
        // is serialized by _sseLock; a failed write means the client is gone and gets dropped.

        private sealed class SseClient
        {
            public HttpListenerResponse Response;
            public StreamWriter Writer;
            public bool PendingHello;   // Evaluator sends `hello` (full state) on its next tick.
        }

        private readonly List<SseClient> _sseClients = new List<SseClient>();
        private readonly object _sseLock = new object();

        // v2.1.1: evaluator state - was coroutine locals; OnUpdate re-enters EvaluateSseState,
        // so the tick-to-tick memory lives in fields now.
        private string? _evalLastScene = null;            // null = baseline not established yet
        private string? _evalLastDifficulty = null;
        private string? _evalLastConfigJson = null;
        private DateTime _evalLastKeepalive = DateTime.MinValue;
        private string? _loggedExperienceMode = null;     // v2.2.1: log the experience mode only on change
        private string? _lastSeenRawScene = null;         // v2.2.2: gate the MTZ per-call diagnostics on scene entry
        private string? _lastLoggedMineSection = null;    // v2.2.3: log the MTZ section only when it CHANGES, not per call
        private string? _ssePendingSection = null;        // v2.2.3: MTZ section awaiting stability (stale-position debounce)
        private int _ssePendingSectionTicks = 0;          // v2.2.3: consecutive ticks the pending section has been seen
        private DateTime _lastSseEvalUtc = DateTime.MinValue;   // OnUpdate throttle (wall-clock)

        public override void OnInitializeMelon()
        {
            LogMessage($"Mod {MOD_VERSION_NUMBER} HTTP initialized.");
            //LogMessage("Teleport Mod initialized.");

            _instance = this;

            // v2: load settings BEFORE queueing the listener. StartListener reads Settings.portNumber,
            // and the old order (Task.Run first) meant the listener could bind the default port
            // before the configured port was copied into the statics (startup race).
            try
            {
                Settings.OnLoad();
            }
            catch (Exception ex)
            {
                // Settings failed to load (corrupt JSON, menu registration problem): serve on the
                // defaults (port 8081, teleport disabled) rather than not serving at all.
                LogMessage("Settings.OnLoad() failed; starting listener with default settings: " + ex.Message);
            }

            _cts = new CancellationTokenSource();
            var token = _cts.Token;   // Capture now: the lambda must use THIS cts even if settings trigger another restart.
            Task.Run(() => StartListener(token));

            // v2.1: the SSE state evaluator needs no explicit start - it runs from the first
            // OnUpdate tick (v2.1.1: no longer a coroutine; see OnUpdate / EvaluateSseState).
        }

        // v2.1.1: driver for the SSE state evaluator. MelonLoader calls OnUpdate on the main
        // thread every frame (regardless of Time.timeScale); we throttle using WALL-CLOCK
        // time. The evaluator used to be a coroutine yielding WaitForSeconds, which
        // uses SCALED game time and froze whenever Time.timeScale == 0 (paused menus) - it
        // silently stopped sending hello/events with no error logged (2026-12-29 in-game test).
        // v2.2.2: throttle raised ~1 Hz -> ~5 Hz (0.2 s). The 2026-12-30 in-game PPB test
        // showed the blip visibly lagging/jerking at 1 Hz (one step per second, up to 1 s
        // stale). Every evaluator read is a cheap main-thread property read, the per-tick
        // position write is unlogged, and scene/config events stay change-driven, so the
        // higher rate costs nothing meaningful.
        public override void OnUpdate()
        {
            DateTime now = DateTime.UtcNow;
            if ((now - _lastSseEvalUtc).TotalSeconds < 0.2)
            {
                return;
            }
            _lastSseEvalUtc = now;

            try
            {
                EvaluateSseState();
            }
            catch (Exception ex)
            {
                // Never break the game loop over an evaluator tick; the next one retries anyway.
                LogMessage("SSE evaluator tick failed: " + ex.Message);
            }
        }

        public override void OnApplicationQuit()
        {
            LogMessage("Mod shutting down.");
            _cts?.Cancel();
            _listener?.Stop();
            _listener?.Close();

            // v2.1: close any open SSE streams (clients' EventSource will retry on its own).
            lock (_sseLock)
            {
                foreach (SseClient client in _sseClients)
                {
                    try { client.Response.Close(); } catch { /* client already gone */ }
                }
                _sseClients.Clear();
            }
        }

        // Called by TeleportSettings.OnConfirm after the static settings have been synced.
        public static void NotifySettingsChanged()
        {
            _instance?.HandlePortChange();
        }

        // v2: the listener binds its port once at startup; without this, an in-game port change
        // leaves /getconfig reporting the new port while the server still serves the old one
        // (client v2.0.4 follows the reported port, so it would switch to a dead port).
        private void HandlePortChange()
        {
            if (_listener != null && _listener.IsListening && Settings.portNumber == _boundPort)
            {
                return; // Port unchanged and listener healthy - nothing to do.
            }

            LogMessage($"Port setting is now {Settings.portNumber}; restarting the HTTP listener.");
            _cts?.Cancel();

            // Release the old listener explicitly: GetContextAsync won't return on its own, and the
            // old port must be freed before the new listener can bind it. This also gives a retry
            // path if the initial bind failed (e.g. port conflict): toggling the setting re-tries.
            HttpListener old = _listener;
            _listener = null;
            _boundPort = 0;
            try
            {
                old?.Stop();
                old?.Close();
            }
            catch (Exception ex)
            {
                LogMessage("Error stopping the previous listener: " + ex.Message);
            }

            _cts = new CancellationTokenSource();
            var token = _cts.Token;   // Capture now: the lambda must use THIS cts even if settings trigger another restart.
            Task.Run(() => StartListener(token));
        }

        private async Task StartListener(CancellationToken token)
        {
            LogMessage("Starting HTTP listener...");

            // Use locals for everything this invocation owns: on a settings-driven restart an older
            // invocation may still be shutting down while this one starts, and it must never touch
            // this invocation's listener.
            var listener = new HttpListener();
            int port = Settings.portNumber;
            listener.Prefixes.Add($"http://localhost:{port}/");

            try
            {
                listener.Start();
                _listener = listener;
                _boundPort = port;
                LogMessage($"HTTP listener started on http://localhost:{port}/");
            }
            catch (HttpListenerException hlex)
            {
                LogMessage($"Failed to start listener (port conflict?): {hlex.Message} (ErrorCode: {hlex.ErrorCode})");
                return;
            }
            catch (Exception ex)
            {
                LogMessage($"Failed to start HTTP listener: {ex.Message}");
                return;
            }

            try
            {
                while (!token.IsCancellationRequested)
                {
                    var context = await listener.GetContextAsync().ConfigureAwait(false);
                    _ = Task.Run(() => SafeProcessRequest(context), token);
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                // Normal shutdown
            }
            catch (Exception ex)
            {
                LogMessage($"Listener loop error: {ex.Message}");
            }
            finally
            {
                if (listener.IsListening)
                {
                    listener.Stop();
                    listener.Close();
                }
                if (_boundPort == port)
                {
                    _boundPort = 0;
                }
                if (ReferenceEquals(_listener, listener))
                {
                    _listener = null;
                }
                LogMessage("HTTP listener stopped.");
            }
        }

        // v2: safety wrapper around ProcessRequest. Most responses are handed to main-thread
        // coroutines (which own closing them), so this only guards the synchronous paths: any
        // escaping exception is answered with a 500 instead of leaving the response open forever
        // (the browser's fetch() has no default timeout - a hung response stalls the client).
        private void SafeProcessRequest(HttpListenerContext context)
        {
            try
            {
                ProcessRequest(context);
            }
            catch (Exception ex)
            {
                LogMessage("ProcessRequest failed: " + ex.Message);
                try
                {
                    SendTextResponse(context.Response, "Internal server error.", 500);
                }
                catch
                {
                    // Response already partially sent or client gone - nothing more to do.
                }
                finally
                {
                    try { context.Response.Close(); } catch { /* already closed */ }
                }
            }
        }

        private void ProcessRequest(HttpListenerContext context)
        {
            var request = context.Request;
            var response = context.Response;
            var query = request.QueryString;

            response.Headers.Add("Access-Control-Allow-Origin", "*");

            // v2: the enableTeleport gate moved into the /teleport branch below - the read-only
            // endpoints (/scene, /getconfig) must work while teleport is disabled so the map
            // client can still load.

#if DEBUG
            LogMessage($"request URL: {request.Url}");
#endif
            // Make sure request URL is not null
            if (request.Url == null)
            {
                LogMessage("Bad request: URL is null.");
                SendTextResponse(response, "Bad request: URL is null.", 400);
                return;
            }

            if (request.Url.AbsolutePath.Equals("/teleport", StringComparison.OrdinalIgnoreCase))
            {
                // v2: gate ONLY /teleport - read-only endpoints stay available while teleport is
                // off (the client disables POI clicks using the enableTeleport value from /getconfig).
                // Read the synced static (updated on settings load/confirm): same value /getconfig
                // reports, and no null-reference risk before Settings.OnLoad() has run
                // (Settings.options was null until then, which hung the client).
                if (!Settings.enableTeleport)
                {
                    string errorMsg = "Teleport service is disabled. Enable Teleport in the mod options.";
                    LogMessage(errorMsg);
                    SendTextResponse(response, errorMsg, 503);
                    return;
                }

                // Request to Teleport player
                string requestedScene = query["scene"]; // Get requested scene, x, y, z
                if (string.IsNullOrEmpty(requestedScene) || 
                    !float.TryParse(query["x"], out float x) ||
                    !float.TryParse(query["y"], out float y) ||
                    !float.TryParse(query["z"], out float z))
                {
                    SendTextResponse(response, "Invalid parameters or missing scene, x, y, z.", 400);
                    return;
                }

                // Queue the actual teleport to main thread
                MelonCoroutines.Start(PerformTeleportCoroutine(requestedScene, x, y, z, context.Response));
            } else if (request.Url.AbsolutePath.Equals("/scene", StringComparison.OrdinalIgnoreCase))
            {
                    // Queue the actual current_scene to main thread
                    MelonCoroutines.Start(PerformCurrentSceneCoroutine(context.Response));

            } else if (request.Url.AbsolutePath.Equals("/getconfig", StringComparison.OrdinalIgnoreCase))
            {
                    // Queue the actual getconfig to main thread
                    MelonCoroutines.Start(PerformGetConfigCoroutine(context.Response));
            } else if (request.Url.AbsolutePath.Equals("/events", StringComparison.OrdinalIgnoreCase))
            {
                // v2.1: SSE stream (read-only like /scene and /getconfig - NOT gated by enableTeleport).
                // The response stays OPEN; the evaluator (EvaluateSseState) owns all writes to it. Never close
                // the response on this success path (and SafeProcessRequest only touches it on exceptions).
                try
                {
                    response.StatusCode = 200;
                    response.ContentType = "text/event-stream";
                    response.Headers.Add("Cache-Control", "no-cache");

                    var writer = new StreamWriter(response.OutputStream, new UTF8Encoding(false));
                    var client = new SseClient { Response = response, Writer = writer, PendingHello = true };

                    lock (_sseLock)
                    {
                        _sseClients.Add(client);
                    }
                    LogMessage($"SSE client connected ({_sseClients.Count} total); evaluator will send hello on its next tick.");
                }
                catch (Exception ex)
                {
                    LogMessage("SSE setup failed: " + ex.Message);
                    try { response.Close(); } catch { /* nothing more to do */ }
                }
            } else {
                LogMessage($"Undefined request: {request.Url}");
                SendTextResponse(response, $"Undefined request: {request.Url}", 400);
                return;
            }
        }

        // Runs on MAIN THREAD - safe for all Unity calls
        private IEnumerator PerformTeleportCoroutine(string requestedScene, float x, float y, float z, HttpListenerResponse response)
        {
            try
            {
                string currentScene = UnityEngine.SceneManagement.SceneManager.GetActiveScene().name;

                // The requested scene could be a synthetic name defined by the client that maps to one or more actual game scenes.
                // For example, the client could request "MineTransitionZone_CHtoPV" which would be our synthetic name for the section of the MineTransitionZone scene
                // that is closest to the Cinder Hills entrance and contains the CH->PV transition cave.
                // Or the client could request "MineTransitionZone_AuroraMine" which would be our synthetic name for the section of the MineTransitionZone scene
                // that is closest to the Aurora Mine entrance.
                // In these cases, we want to allow the teleport if the player is in the correct section of the MineTransitionZone scene, even though the
                // actual Unity scene name is just "MineTransitionZone".  So we will check if the requestedScene starts with "MineTransitionZone_" and if so,
                // we will allow it as long as the currentScene is "MineTransitionZone", regardless of which section of the MineTransitionZone we are in.

                if(requestedScene.StartsWith("MineTransitionZone_", StringComparison.OrdinalIgnoreCase))
                {
                    // Change the sythetic requestedScene to just "MineTransitionZone" for the scene name check, since both of our
                    // synthetic MineTransitionZone sections map to the same actual Unity scene name "MineTransitionZone"
                    LogMessage($"Requested scene '{requestedScene}' is a synthetic (MineTransitionZone_)'. Mapping name to 'MineTransitionZone'.");
                    requestedScene = "MineTransitionZone";
                }

                if (!currentScene.Equals(requestedScene, StringComparison.OrdinalIgnoreCase))
                {
                    string errorMsg = $"Wrong region: Current is '{currentScene}', requested '{requestedScene}'. " +
                                      "Teleport ignored. Travel in-game to the correct region first.";
                    //LogMessage(errorMsg);
                    SendTextResponse(response, errorMsg, 409);
                    yield break;
                }

                var playerManager = GameManager.GetPlayerManagerComponent();
                if (playerManager == null)
                {
                    //LogMessage("ERROR: PlayerManager not available.");
                    SendTextResponse(response, "ERROR: PlayerManager not available.", 500);
                    yield break;
                }

                // Ground snapping + raycast (Unity physics - main thread only)
                Vector3 targetPos = new Vector3(x, y + Settings.groundSnappingYoffset, z);
                if (Settings.groundSnappingYoffset != 0 && Physics.Raycast(targetPos, Vector3.down, out RaycastHit hit, 100f))
                {
                    targetPos = hit.point + Vector3.up * 1f;
                }

                // v2: preserve the player's facing (the README promises rotation preservation;
                // v1 passed Quaternion.identity, snapping the player to a fixed heading).
                // v2.2.1: read the facing from the MOVING rig (GetVpFPSPlayer), not from
                // playerManager.transform - the 2026-12-30 PPB in-game test proved
                // PlayerManager.transform is NOT the moving object (the blip froze at a
                // constant position/facing), so this read has been preserving a frozen
                // rotation since v2.0.0. Flatten to yaw (horizontal forward -> LookRotation)
                // so a pitched camera can never tilt the landed player.
                // Read defensively: if anything throws (IL2CPP interop hiccup, destroyed
                // transform), fall back to identity - the old behaviour - rather than failing
                // the whole teleport.
                Quaternion currentRotation = Quaternion.identity;
                try
                {
                    var fpsPlayer = GameManager.GetVpFPSPlayer();
                    if (fpsPlayer != null)
                    {
                        Vector3 fwd = fpsPlayer.transform.forward;
                        fwd.y = 0f;
                        if (fwd.sqrMagnitude > 1e-8f)
                        {
                            currentRotation = Quaternion.LookRotation(fwd);
                        }
                    }
                }
                catch (Exception rotEx)
                {
                    LogMessage("Could not read player rotation; teleporting without preserving facing: " + rotEx.Message);
                }

//#if DEBUG
//                LogMessage($"TeleportPlayer targetPOS={targetPos}, currentRotation={currentRotation}");
//#endif

                playerManager.TeleportPlayer(targetPos, currentRotation);
                string successMsg = $"Teleported in {currentScene} to ({targetPos.x:F2}, {targetPos.y:F2}, {targetPos.z:F2})";

                LogMessage(successMsg);
                SendTextResponse(response, successMsg, 200);
            }
            catch (Exception ex)
            {
                LogMessage("Teleport failed: " + ex.Message);
                SendTextResponse(response, "Internal error during teleport.", 500);
            }
            finally
            {
                response.Close();
            }
        }

        // v2.1: the "effective" scene name - the active Unity scene plus the MineTransitionZone
        // section synthesis (clients target the two cave sections as separate scenes).
        // Shared by the /scene endpoint and the SSE state evaluator so both always agree.
        // Runs on MAIN THREAD - safe for all Unity calls. Returns null if the scene name
        // cannot be determined.
        private string? GetEffectiveSceneName()
        {
            string currentScene = UnityEngine.SceneManagement.SceneManager.GetActiveScene().name;

            if (currentScene == null)
            {
                return null;
            }

            // v2.2.2: the MineTransitionZone diagnostics below log per CALL, and the
            // evaluator now ticks ~5 Hz - log them only when the raw scene changes
            // (entering/leaving), so a stay in the mine doesn't drown latest.log.
            bool logSceneEntry = currentScene != _lastSeenRawScene;
            _lastSeenRawScene = currentScene;

            // v2.2.3: reset the mine-section log gate whenever we are NOT in the mine, so
            // re-entering the mine logs the section again (the gate only suppresses repeats
            // within one stay).
            if (currentScene != "MineTransitionZone")
            {
                _lastLoggedMineSection = null;
            }

            // We have some special handling for the MineTransitionZone scene, which contains two distinct sections that we want
            // to be able to identify separately.
            if (currentScene == "MineTransitionZone")
            {
                // You can add code here to run when the MineTransitionZone scene is active
                if (logSceneEntry) LogMessage("MineTransitionZone (Cinder Hills Mine) scene seen.");

                // Let's see which "entrance" we are using to enter the mine
                // (v2.2.1: local renamed - it was called `playerManager` but GetVpFPSPlayer()
                // has always been the right source: vp_FPSPlayer is the MOVING rig.)
                var fpsPlayer = GameManager.GetVpFPSPlayer();
                if (fpsPlayer != null)
                {
                    Vector3 playerPos = fpsPlayer.gameObject.transform.position;
                    if (logSceneEntry) LogMessage($"Player position in MineTransitionZone: ({playerPos.x:F2}, {playerPos.y:F2}, {playerPos.z:F2})");

                    // ToDo: We have a bug where if we are in the Southern most portion of the Aurora Mine section of the MineTransitionZone, we are closer to the
                    // CH-PV transition cave entrance than the Aurora Mine entrance, so we are incorrectly identifying that we are in the CH-PV transition cave section.
                    // We need to add some additional logic to correctly identify which section we are in when we are in that area.
                    // Let's ignore the CH entrance for now and just use the PV entrance as the reference point for the CH-PV transition cave, since the PV entrance
                    // is deeper in the CH-PV transition cave and should be closer to most of the area of the CH-PV transition cave than the CH entrance is.


                    // Bad hack idea... it appears that if the Y coordinate is greater than 80, you are in the Aurora Mine section,
                    // and if it is less than 80, you are in the CH-PV transition cave section.
                    // This isn't perfect but it might be good enough to fix the bug where the Southern most portion of the Aurora Mine section is incorrectly identified as being in the CH-PV transition cave section.

                    // v2.2.3: log the section only when it CHANGES, not on every call. This method
                    // runs on the evaluator's ~5 Hz tick AND on every /scene poll; logging
                    // unconditionally produced 300+ identical lines per mine visit (field-observed
                    // 2027-01-01: 317 CH->PV + 6 AuroraMine lines in one session).
                    currentScene = playerPos.z > 80 ? "MineTransitionZone_AuroraMine" : "MineTransitionZone_CHtoPV";
                    if (currentScene != _lastLoggedMineSection)
                    {
                        _lastLoggedMineSection = currentScene;
                        LogMessage(currentScene == "MineTransitionZone_AuroraMine"
                            ? "Player is in MineTransitionZone Abandoned Aurora Mine section (identified by Z coordinate)."
                            : "Player is in MineTransitionZone Cinder Hills CH->PV section (identified by Z coordinate).");
                    }

                    // distanceTransitionCHtoPV is the closest distance to either entrance in the CH-PV transition cave
                    //float distanceTransitionCHtoPV = Vector3.Distance(playerPos, new Vector3(42.61f, 0.99f, 73.90f));   // Distance to CH exit in the CH-PV transition cave
                    float distanceTransitionCHtoPV = Vector3.Distance(playerPos, new Vector3(-92.54f, -5.17f, -63.09f));   // Distance to PV exit in the CH-PV transition cave

                    // Is the CH exit closer than the PV exit?  We check both and take the smaller distance to account
                    // for the fact that the player could be in either section of the CH-PV transition cave, which has two entrances/exits.
                    // Let's ignore the CH exit for now.
                    //if (Vector3.Distance(playerPos, new Vector3(42.61f, 0.99f, 73.90f)) < distanceTransitionCHtoPV)   // Distance to CH exit in the CH-PV transition cave
                    //{
                    //    distanceTransitionCHtoPV = Vector3.Distance(playerPos, new Vector3(-92.54f, -5.17f, -63.09f));
                    //}

                    // distanceAuroraMine is the distance to the Aurora Mine entrance
                    float distanceAuroraMine = Vector3.Distance(playerPos, new Vector3(-144.39f, -80.92f, 327.06f));

                    // Whichever distance is smaller indicates which entrance we are closest to and
                    // therefore which section of the MineTransitionZone we are in.

                    if (logSceneEntry) LogMessage($"Distance to CH-PV transition cave: {distanceTransitionCHtoPV:F2}, distance to Aurora Mine entrance: {distanceAuroraMine:F2}");
                    //if (distanceTransitionCHtoPV < distanceAuroraMine)
                    //{
                    //    // We are in the CH-PV transition cave section
                    //    LogMessage("Player is in MineTransitionZone Cinder Hills CH->PV section.");
                    //    currentScene = "MineTransitionZone_CHtoPV";
                    //} 
                    //else
                    //{   // We are in the Aurora Mine entrance section
                    //    LogMessage("Player is in MineTransitionZone Abandoned Aurora Mine section.");
                    //    currentScene = "MineTransitionZone_AuroraMine";
                    //}
                }
                else
                {
                    LogMessage("Unable to determine player position.  GameManager.GetVpFPSPlayer() not available on MineTransitionZone initialization.");
                    currentScene = "MineTransitionZone";
                }
            }   // End of special handling for MineTransitionZone scene

            return currentScene;
        }

        // Runs on MAIN THREAD - safe for all Unity calls
        // the "current_scene" request also returns the difficulty (referred to in the game code as ExperienceMode.m_ModeType).
        private IEnumerator PerformCurrentSceneCoroutine(HttpListenerResponse response)
        {
            try
            {
                string? currentScene = GetEffectiveSceneName();

                if (currentScene==null)
                {
                    string errorMsg = $"Unable to determine current scene name.";
                    LogMessage(errorMsg);
                    SendTextResponse(response, errorMsg, 404);
                    yield break;
                }

                // Return current scene and difficulty as JSON
                var status = new
                {
                    sceneName = currentScene,
                    experienceMode = GetCurrentExperienceMode()
                };
                string json = System.Text.Json.JsonSerializer.Serialize(status);
                LogMessage($"Report current scene and experience mode (JSON): {json}");
                //LogMessage($"Report current scene and experience mode (string): {status.ToString()}");
                SendJson(response, 200, json);
            }
            catch (Exception ex)
            {
                LogMessage("Report current scene failed: " + ex.Message);
                SendTextResponse(response, "Internal error during determine active scene and experience mode.", 500);
            }
            finally
            {
                response.Close();
            }
        }   // PerformCurrentSceneCoroutine

        private string GetCurrentExperienceMode()
        {
            try
            {
                ExperienceModeType? emt = ExperienceModeManager.GetCurrentExperienceModeType();
                //string? emtString = ExperienceModeManager.GetCurrentExperienceModeType().ToString();

                // We deault the experience mode category to "easy"
                string experienceModeCategory = "easy";

                // If the experience mode type is Interloper or Misery, we set the category to "hard"
                // Otherwise, we leave it as "easy"
                experienceModeCategory = emt switch
                {
                    ExperienceModeType.Custom or
                    ExperienceModeType.Pilgrim or
                    ExperienceModeType.Voyageur or
                    ExperienceModeType.Stalker => "easy",

                    ExperienceModeType.Interloper or
                    ExperienceModeType.Misery => "hard",

                    ExperienceModeType.Story or
                    ExperienceModeType.StoryFresh or
                    ExperienceModeType.StoryHardened => "easy",     //"Story Mode (Wintermute)",

                    ExperienceModeType.FourDaysOfNight or
                    ExperienceModeType.EventWintersEmbrace => "easy",     //"Special Event",

                    // This catches all the Challenge types
                    ExperienceModeType.ChallengeRescue or
                    ExperienceModeType.ChallengeHunted or
                    ExperienceModeType.ChallengeWhiteout or
                    ExperienceModeType.ChallengeNomad or
                    ExperienceModeType.ChallengeHuntedPart2 or
                    ExperienceModeType.ChallengeArchivist or
                    ExperienceModeType.ChallengeDeadManWalking or
                    ExperienceModeType.ChallengeNowhereToHide => "easy",     //"Challenge",

                    ExperienceModeType.NUM_MODES => "easy",     //"Invalid/Internal Count",
                    _ => "easy",     //"Unknown Mode"
                };

                // v2.2.1: log only on CHANGE. This method runs on every SSE evaluator tick
                // (~1 Hz while a client is connected) and the unconditional log drowned
                // latest.log in the 2026-12-30 in-game test (303 of 583 lines were this).
                // The mode still rides the hello/scene payloads; a change is worth one line.
                if (experienceModeCategory != _loggedExperienceMode)
                {
                    _loggedExperienceMode = experienceModeCategory;
                    LogMessage($"Experience mode category: {experienceModeCategory}");
                }
                return experienceModeCategory;
            }
            catch (System.Exception ex)
            {
                MelonLogger.Error($"Error getting experience mode: {ex.Message}");
                return "Error";
            }
        }   // GetCurrentExperienceMode

        // Runs on MAIN THREAD - safe for all Unity calls
        // the "getconfig" request returns the current mod configuration values to the client.
        // An example use is to get the POI symbol radius for map rendering.
        private IEnumerator PerformGetConfigCoroutine(HttpListenerResponse response)
        {
            /*
             *          Settings.portNumber = portNumber;
                        Settings.enableTeleport = enableTeleport;
                        Settings.groundSnappingYoffset = groundSnappingYoffset;
                        Settings.poiRadius = poiRadius;
                        Settings.mapRefreshSeconds = mapRefreshSeconds;
             */
            try
            {
                // v2: report the port the listener is ACTUALLY serving, not the configured value -
                // client v2.0.4 follows this number to reach the server. Falls back to the
                // configured port if the listener isn't up (yet).
                int actualPort = _boundPort != 0 ? _boundPort : Settings.portNumber;
                string? str_portNumber = actualPort.ToString();
                string? str_enableTeleport = Settings.enableTeleport.ToString();
                string? str_groundSnappingYoffset = Settings.groundSnappingYoffset.ToString();
                string? str_poiRadius = Settings.poiRadius.ToString();
                string? str_mapRefreshSeconds = Settings.mapRefreshSeconds.ToString();

                if (str_poiRadius == null)
                {
                    string errorMsg = $"Unable to determine current mod configuration.";
                    LogMessage(errorMsg);
                    SendTextResponse(response, errorMsg, 404);
                    yield break;
                }

                // Return current scene and difficulty as JSON
                var status = new
                {
                    portNumber = str_portNumber,
                    enableTeleport = str_enableTeleport,
                    groundSnappingYoffset = str_groundSnappingYoffset,
                    poiRadius = str_poiRadius,
                    mapRefreshSeconds = str_mapRefreshSeconds
                };
                string json = System.Text.Json.JsonSerializer.Serialize(status);
                LogMessage($"Report current mod configuration (JSON): {json}");
                SendJson(response, 200, json);
            }
            catch (Exception ex)
            {
                LogMessage("Report current mod configuration failed: " + ex.Message);
                SendTextResponse(response, "Internal error during determine current mod configuration.", 500);
            }
            finally
            {
                response.Close();
            }
        }   // PerformGetConfigCoroutine

        // ==================== SSE implementation (v2.1) ====================

        // Write one SSE event (`event: name` + `data: json` + blank line). Caller must hold
        // _sseLock. Returns false if the write failed - the client is gone and gets dropped.
        // logSuccess: v2.2.0 - the per-tick `position` event passes false; success logs
        // would drown latest.log (failures always log, and a failure drops the client as usual).
        private bool TryWriteSseEvent(SseClient client, string eventName, string json, bool logSuccess = true)
        {
            try
            {
                client.Writer.Write($"event: {eventName}\n");
                client.Writer.Write($"data: {json}\n\n");
                client.Writer.Flush();
                // v2.1.1: success log. The 2026-12-29 in-game test could not distinguish "never
                // wrote" from "wrote but bytes never reached the browser" - this makes the mod's
                // side of every event visible in latest.log.
                if (logSuccess)
                {
                    LogMessage($"SSE event '{eventName}' written and flushed ({json.Length} chars).");
                }
                return true;
            }
            catch (Exception ex)
            {
                LogMessage($"SSE write failed (event '{eventName}'): {ex.Message}");
                return false;
            }
        }

        // SSE comment line - keeps intermediaries idle and doubles as a cheap liveness probe
        // (a write to a disconnected client fails, which is how dead clients get detected).
        // Caller must hold _sseLock.
        private bool TryWriteSseKeepalive(SseClient client)
        {
            try
            {
                client.Writer.Write(": keepalive\n\n");
                client.Writer.Flush();
                LogMessage("SSE keepalive written and flushed.");
                return true;
            }
            catch (Exception ex)
            {
                LogMessage($"SSE keepalive failed: {ex.Message}");
                return false;
            }
        }

        // v2.1: typed config snapshot for SSE (the legacy /getconfig still returns strings for
        // old clients; the new contract uses proper JSON types). Reports the ACTUAL port.
        private object BuildConfigObject()
        {
            int actualPort = _boundPort != 0 ? _boundPort : Settings.portNumber;
            return new
            {
                portNumber = actualPort,
                enableTeleport = Settings.enableTeleport,
                groundSnappingYoffset = Settings.groundSnappingYoffset,
                poiRadius = Settings.poiRadius,
                mapRefreshSeconds = Settings.mapRefreshSeconds
            };
        }

        private string BuildConfigJson()
        {
            return System.Text.Json.JsonSerializer.Serialize(BuildConfigObject());
        }

        // v2.2.0: live player state for the position blip (PPB). Read on the main thread
        // from the evaluator's ~5 Hz tick, only while a client is connected. Returns null
        // when there is no player (main menu, loading) or the read fails - the `position`
        // event then carries `null` and clients hide their blip.
        //
        // v2.2.1 CRITICAL FIX: the source is GetVpFPSPlayer(), NOT GetPlayerManagerComponent().
        // 2026-12-30 in-game test: the blip drew once and never moved - frozen position AND
        // frozen facing - because PlayerManager.transform is NOT the moving object. The rig
        // that walks/turns is vp_FPSPlayer (it carries the FPSCamera + CharacterController);
        // every other position source agrees: the MineTransitionZone section detection below
        // (GetEffectiveSceneName) and the MotionTracker / Telemetry mods all read
        // GetVpFPSPlayer().transform.position. TeleportPlayer (a PlayerManager method) moves
        // that rig internally - teleport landing was always correct; only this read was wrong.
        // Facing is the transform's forward vector, NOT a yaw number: clients place the blip
        // by differential mapping (they map P and P + eps*facing through the scene's affine
        // and read the rotation off the pixel delta), which needs no Euler-angle convention
        // and is automatically correct for each map's rotation/flip/scale. The horizontal
        // components are what matters for a top-down map; fy rides along for completeness.
        private object? BuildPositionObject()
        {
            try
            {
                var fpsPlayer = GameManager.GetVpFPSPlayer();
                if (fpsPlayer == null)
                {
                    return null;
                }
                Vector3 pos = fpsPlayer.transform.position;
                Vector3 fwd = fpsPlayer.transform.forward;
                return new
                {
                    x = pos.x,
                    y = pos.y,
                    z = pos.z,
                    fx = fwd.x,
                    fy = fwd.y,
                    fz = fwd.z
                };
            }
            catch (Exception ex)
            {
                // DEBUG-gated (LogMessage): a persistent failure is visible in latest.log
                // without spamming release builds. The evaluator keeps ticking either way.
                LogMessage("SSE evaluator: player position read failed: " + ex.Message);
                return null;
            }
        }

        // `hello` carries the FULL current state (scene + difficulty + config + player
        // position) so a (re)connecting client resyncs with one event - no separate
        // /scene + /getconfig round-trips needed. v2.2.0: position is null when there is
        // no player (e.g. main menu), exactly like the `position` event's null payload.
        private string BuildHelloJson(string sceneName, string experienceMode, object? position)
        {
            return System.Text.Json.JsonSerializer.Serialize(new
            {
                sceneName,
                experienceMode,
                config = BuildConfigObject(),
                position
            });
        }

        // Same shape as the /scene endpoint's response, so the client shares one apply-handler.
        private string BuildSceneJson(string sceneName, string experienceMode)
        {
            return System.Text.Json.JsonSerializer.Serialize(new
            {
                sceneName,
                experienceMode
            });
        }

        // v2.1: the SSE evaluator - MAIN THREAD, ticks ~1x/second for the life of the game
        // (driven from OnUpdate; see there). It is the ONLY writer to SSE streams:
        //   - `hello`    (full state) to newly connected clients;
        //   - `scene`    when the effective scene (incl. MineTransitionZone synthesis) or difficulty changes;
        //   - `config`   when any config value changes;
        //   - `position` every tick (v2.2.0) - the player blip feed: {x,y,z,fx,fy,fz} or
        //     null (no player). Continuous state, so it is not change-driven; the null
        //     payload doubles as an explicit "hide the blip" and as stream liveness;
        //   - a keepalive comment every ~15 s (also drops clients whose streams broke).
        // With no clients connected it does no Unity reads at all.
        // v2.1.1: this was a coroutine with `yield return new WaitForSeconds(1.0f)`. WaitForSeconds
        // uses SCALED game time, so the coroutine froze whenever Time.timeScale == 0 (paused menus)
        // and silently stopped sending events - 2026-12-29 in-game test: SSE connected, zero events,
        // zero errors. OnUpdate + wall-clock throttling removes that failure mode (and the
        // coroutine-resumption dependency entirely). Former locals are now fields (see above).
        private void EvaluateSseState()
        {
            lock (_sseLock)
            {
                if (_sseClients.Count == 0)
                {
                    return;    // Nobody listening - skip the Unity reads entirely.
                }

                // Compute the current state (defensively - a failed read must not kill the loop).
                string? sceneName = null;
                try
                {
                    sceneName = GetEffectiveSceneName();
                }
                catch (Exception ex)
                {
                    LogMessage("SSE evaluator: scene read failed: " + ex.Message);
                }

                // v2.2.3: stale-position debounce for MineTransitionZone sections. Right after a
                // cave transition the FPS rig can still report the PRE-transition position for an
                // evaluator tick or two (field-observed 2027-01-01: z=1341 from CoastalRegion read
                // while inside the mine -> misclassified as AuroraMine and broadcast to every
                // client; the correct classification ~200 ms later was dropped by the client's
                // in-flight load guard, pinning the wrong map until the next scene change). Hold
                // any MineTransitionZone_* section change until it has been seen on 3 consecutive
                // ticks (~600 ms at the 5 Hz rate) before treating it as "the" scene; a stale
                // one-tick read never reaches clients. While held, sceneName stays null: no scene
                // event, no baseline update, and PendingHello clients stay pending - exactly the
                // null-scene path below. A legitimate section switch (walking between the mine's
                // two sections) is delayed by ~400 ms, which is imperceptible.
                if (sceneName != null && sceneName.StartsWith("MineTransitionZone_", StringComparison.Ordinal))
                {
                    if (sceneName == _ssePendingSection)
                    {
                        _ssePendingSectionTicks++;
                    }
                    else
                    {
                        _ssePendingSection = sceneName;
                        _ssePendingSectionTicks = 1;
                    }

                    if (_ssePendingSectionTicks < 3)
                    {
                        sceneName = null;   // hold: not yet stable
                    }
                    else
                    {
                        _ssePendingSection = null;
                        _ssePendingSectionTicks = 0;
                    }
                }
                else
                {
                    _ssePendingSection = null;
                    _ssePendingSectionTicks = 0;
                }

                string difficulty = GetCurrentExperienceMode();   // Has its own try/catch ("Error" fallback).
                string configJson = BuildConfigJson();

                // v2.2.0: player state for the blip - read once per tick, shared by hello
                // and the position events below. null = no player (main menu / loading /
                // read failure); BuildPositionObject never throws.
                object? position = BuildPositionObject();
                string positionJson = position == null ? "null" : System.Text.Json.JsonSerializer.Serialize(position);

                bool sceneChanged = sceneName != null && (sceneName != _evalLastScene || difficulty != _evalLastDifficulty);
                bool configChanged = configJson != _evalLastConfigJson;
                bool doKeepalive = (DateTime.UtcNow - _evalLastKeepalive).TotalSeconds >= 15.0;
                string sceneJson = sceneName != null ? BuildSceneJson(sceneName, difficulty) : "";

                List<SseClient>? dead = null;
                foreach (SseClient client in _sseClients)
                {
                    bool alive = true;
                    bool sent = false;

                    if (client.PendingHello)
                    {
                        if (sceneName != null)
                        {
                            alive = TryWriteSseEvent(client, "hello", BuildHelloJson(sceneName, difficulty, position));
                            sent = alive;
                            if (alive) client.PendingHello = false;
                        }
                        // sceneName == null: keep the client pending; retry next tick.
                    }
                    else
                    {
                        if (alive && sceneChanged) { alive = TryWriteSseEvent(client, "scene", sceneJson); sent = alive; }
                        if (alive && configChanged) { alive = TryWriteSseEvent(client, "config", configJson); sent = true; }
                        // v2.2.0: position rides EVERY tick (~5 Hz since v2.2.2). Success is not logged
                        // (5 Hz x clients would drown latest.log); a failed write drops the
                        // client exactly like any other event. With this, the keepalive
                        // below is a pure fallback - it only fires if position was not sent.
                        if (alive) { alive = TryWriteSseEvent(client, "position", positionJson, logSuccess: false); sent = alive; }
                        if (alive && !sent && doKeepalive) { alive = TryWriteSseKeepalive(client); }
                    }

                    if (!alive)
                    {
                        (dead ??= new List<SseClient>()).Add(client);
                    }
                }

                // Baselines = what connected clients now know (hello delivered current state).
                if (sceneName != null)
                {
                    _evalLastScene = sceneName;
                    _evalLastDifficulty = difficulty;
                }
                _evalLastConfigJson = configJson;
                if (doKeepalive)
                {
                    _evalLastKeepalive = DateTime.UtcNow;
                }

                if (dead != null)
                {
                    foreach (SseClient client in dead)
                    {
                        _sseClients.Remove(client);
                        try { client.Response.Close(); } catch { /* already gone */ }
                    }
                    LogMessage($"Dropped {dead.Count} dead SSE client(s); {_sseClients.Count} remain.");
                }
            }
        }   // EvaluateSseState

        private void SendTextResponse(HttpListenerResponse response, string message, int statusCode)
        {
            response.StatusCode = statusCode;
            byte[] buffer = System.Text.Encoding.UTF8.GetBytes(message);
            response.ContentLength64 = buffer.Length;
            response.OutputStream.Write(buffer, 0, buffer.Length);
            response.OutputStream.Close();
        }

        // Helper: Send JSON response
        private void SendJson(HttpListenerResponse response, int statusCode, string json)
        {
            response.StatusCode = statusCode;
            response.ContentType = "application/json";
            byte[] buffer = Encoding.UTF8.GetBytes(json);
            response.ContentLength64 = buffer.Length;
            response.OutputStream.Write(buffer, 0, buffer.Length);
        }
    } // class TeleportMain
} // namespace TeleportV2