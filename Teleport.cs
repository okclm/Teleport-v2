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

namespace Teleport
{
    public class TeleportMain : MelonMod
    {
        //public string MOD_VERSION_NUMBER = "Version 1.0 - 03/30/2026";      // The version # of the mod.

#if DEBUG
        public const string MOD_VERSION_NUMBER = "Version 1.0 - 04/14/2026 (DEBUG)";      // The version # of the mod.
#else
        public const string MOD_VERSION_NUMBER = "Version 1.0 - 04/14/2026";      // The version # of the mod.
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

        public override void OnInitializeMelon()
        {
            LogMessage($"Mod {MOD_VERSION_NUMBER} HTTP initialized.");
            //LogMessage("Teleport Mod initialized.");
            _cts = new CancellationTokenSource();
            Task.Run(() => StartListener(_cts.Token));

            Teleport.Settings.OnLoad();
        }

        public override void OnApplicationQuit()
        {
            LogMessage("Mod shutting down.");
            _cts?.Cancel();
            _listener?.Stop();
            _listener?.Close();
        }

        private async Task StartListener(CancellationToken token)
        {
            if (_listener != null && _listener.IsListening)
            {
                LogMessage("HTTP listener is already running.");
                return;
            }

            LogMessage("Starting HTTP listener...");
            _listener = new HttpListener();
            _listener.Prefixes.Add($"http://localhost:{Settings.portNumber}/");

            try
            {
                _listener.Start();
                LogMessage($"HTTP listener started on http://localhost:{Settings.portNumber}/");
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
                    var context = await _listener.GetContextAsync().ConfigureAwait(false);
                    _ = Task.Run(() => ProcessRequest(context), token);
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
                if (_listener?.IsListening == true)
                {
                    _listener.Stop();
                    _listener.Close();
                }
                LogMessage("HTTP listener stopped.");
            }
        }

        private void ProcessRequest(HttpListenerContext context)
        {
            var request = context.Request;
            var response = context.Response;
            var query = request.QueryString;

            response.Headers.Add("Access-Control-Allow-Origin", "*");

            // Check if teleport service is enabled
            if (!Settings.options.enableTeleport)
            {
                string errorMsg = "Teleport service is disabled. Enable Teleport in the mod options.";
                LogMessage(errorMsg);
                SendTextResponse(response, errorMsg, 503);
                return;
            }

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

                Quaternion currentRotation = Quaternion.identity;

//#if DEBUG
//                LogMessage($"TeleportPlayer targetPOS={targetPos}, currentRotation={currentRotation}");
//#endif

                playerManager.TeleportPlayer(targetPos, currentRotation);

                // Old (crashes in IL2CPP sometimes):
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

        // Runs on MAIN THREAD - safe for all Unity calls
        // the "current_scene" request also returns the difficulty (referred to in the game code as ExperienceMode.m_ModeType).
        private IEnumerator PerformCurrentSceneCoroutine(HttpListenerResponse response)
        {
            try
            {
                string currentScene = UnityEngine.SceneManagement.SceneManager.GetActiveScene().name;

                if (currentScene==null)
                {
                    string errorMsg = $"Unable to determine current scene name.";
                    LogMessage(errorMsg);
                    SendTextResponse(response, errorMsg, 404);
                    yield break;
                }

                // We have some special handling for the MineTransitionZone scene, which contains two distinct sections that we want
                // to be able to identify separately.
                if (currentScene == "MineTransitionZone")
                {
                    // You can add code here to run when the MineTransitionZone scene is active
                    LogMessage("MineTransitionZone (Cinder Hills Mine) scene seen.");

                    // Let's see which "entrance" we are using to enter the mine
                    var playerManager = GameManager.GetVpFPSPlayer();
                    if (playerManager != null)
                    {
                        Vector3 playerPos = playerManager.gameObject.transform.position;
                        LogMessage($"Player position in MineTransitionZone: ({playerPos.x:F2}, {playerPos.y:F2}, {playerPos.z:F2})");

                        // ToDo: We have a bug where if we are in the Southern most portion of the Aurora Mine section of the MineTransitionZone, we are closer to the
                        // CH-PV transition cave entrance than the Aurora Mine entrance, so we are incorrectly identifying that we are in the CH-PV transition cave section.
                        // We need to add some additional logic to correctly identify which section we are in when we are in that area.
                        // Let's ignore the CH entrance for now and just use the PV entrance as the reference point for the CH-PV transition cave, since the PV entrance
                        // is deeper in the CH-PV transition cave and should be closer to most of the area of the CH-PV transition cave than the CH entrance is.


                        // Bad hack idea... it appears that if the Y coordinate is greater than 80, you are in the Aurora Mine section,
                        // and if it is less than 80, you are in the CH-PV transition cave section.
                        // This isn't perfect but it might be good enough to fix the bug where the Southern most portion of the Aurora Mine section is incorrectly identified as being in the CH-PV transition cave section.

                        if (playerPos.z > 80)
                        {
                            LogMessage("Player is in MineTransitionZone Abandoned Aurora Mine section (identified by Z coordinate).");
                            currentScene = "MineTransitionZone_AuroraMine";
                        }
                        else
                        {
                            LogMessage("Player is in MineTransitionZone Cinder Hills CH->PV section (identified by Z coordinate).");
                            currentScene = "MineTransitionZone_CHtoPV";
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

                        LogMessage($"Distance to CH-PV transition cave: {distanceTransitionCHtoPV:F2}, distance to Aurora Mine entrance: {distanceAuroraMine:F2}");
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
                        LogMessage("Unable to determine player position.  GameManager.GetPlayerManagerComponent() not available on MineTransitionZone initialization.");
                        currentScene = "MineTransitionZone";
                    }
                }   // End of special handling for MineTransitionZone scene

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

                LogMessage($"Experience mode category: {experienceModeCategory}");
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
                string? str_portNumber = Settings.portNumber.ToString();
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
} // namespace Teleport