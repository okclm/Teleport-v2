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

/*
curl -d "scene=MiningRegionMine&x=10.14&y=1.31&z=241.86" http://localhost:8080/teleport
http://localhost:8080/teleport?scene=MiningRegionMine&x=10.14&y=1.31&z=241.86

SVG OnClick code:

 var desc = this.getElementsByTagName('desc')[0].textContent.trim();
 var parts = desc.split(' ');
 var scene = parts[0].split('=')[1];
 var x = parts[1].split('=')[1];
 var y = parts[2].split('=')[1];
 var z = parts[3].split('=')[1];

 alert('desc=' + desc);
 alert('parts=' + parts);
 alert('parts[0]=' + parts[0]);
 alert(`Teleporting to scene=${scene}, x=${x}, y=${y}, z=${z}`);

 fetch(`http://localhost:8080/teleport?scene=${scene}&x=${x}&y=${y}&z=${z}`)
     .then(response => {
         if (!response.ok)
         {
             return response.text().then(text => { throw new Error(text); });
         }
         return response.text();
     })
     .then(text => alert('Success: ' + text))
     .catch(err => alert('Teleport failed: ' + err.message));

*/

//namespace TldSvgTeleportMod
namespace Teleport
{
    //public class SvgTeleportMod : MelonMod
    public class TeleportMain : MelonMod
    {
        public const string MOD_VERSION_NUMBER = "Version 1.0 - 12/28/2025";      // The version # of the mod.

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
            LogMessage("SVG Teleport Mod initialized.");
            _cts = new CancellationTokenSource();
            Task.Run(() => StartListener(_cts.Token));

            Teleport.Settings.OnLoad();
        }

        public override void OnApplicationQuit()
        {
            LogMessage("SVG Teleport Mod shutting down.");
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

            LogMessage("Starting SVG Teleport HTTP listener...");
            _listener = new HttpListener();
            _listener.Prefixes.Add($"http://localhost:{Settings.portNumber}/");

            try
            {
                _listener.Start();
                LogMessage($"SVG Teleport HTTP listener started on http://localhost:{Settings.portNumber}/");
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
                LogMessage("SVG Teleport HTTP listener stopped.");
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

                //LogMessage(successMsg);
                SendTextResponse(response, successMsg, 200);
            }
            catch (Exception ex)
            {
                //LogMessage("Teleport failed: " + ex.Message);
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

                // Return current scene and difficulty as JSON
                var status = new
                {
                    sceneName = currentScene,
                    experienceMode = GetCurrentDifficulty()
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
        }

        private string GetCurrentDifficulty()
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
                MelonLogger.Error($"Error getting difficulty: {ex.Message}");
                return "Error";
            }
        }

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
    }
}