using UnityEngine;
using ModSettings;
using MelonLoader;
using System.Diagnostics.Contracts;
using System.Reflection;
using Il2Cpp;
//using TldSvgTeleportMod;
using System.Runtime.CompilerServices;
using System.Data.SqlTypes;
using Il2CppTLD.Logging;


//namespace TldSvgTeleportMod
namespace TeleportV2
{
    internal class TeleportSettings : JsonModSettings
    {     
		// [Section("General (Version x.x - mm/dd/yyyy")]
		//[Section("General (" + SvgTeleportMod.MOD_VERSION_NUMBER + ")")]
		[Section("General (" + TeleportMain.MOD_VERSION_NUMBER + ")")]

        [Name("Enable teleport service")]
        [Description("Enable/Disable teleport service")]
        public bool enableTeleport = false;

        [Name("Ground snapping Y offset")]
        [Description("Y coordinate offset before attempting to raycast down to the ground.  Set to zero for no ground snapping.")]
        [Slider(-10, 10)]
        public int groundSnappingYoffset = 0;

        [Name("Port number")]
        [Description("The port number used for the http://localhost:xxxx interface. v2 convention: 8081 (v1 keeps 8080); the slider range enforces the split.")]
        [Slider(8081, 8089)]
        public int portNumber = 8081;

        [Name("Point-Of-Interest Map Symbol Radius")]
        [Description("The circle radius in pixels of the POI symbol shown on the current scene map.")]
        [Slider(10, 100)]
        public int poiRadius = 25;

        [Name("Map Refresh Time")]
        [Description("The number of seconds between map refreshes.")]
        [Slider(10, 300)]
        public int mapRefreshSeconds = 30;

        protected override void OnChange(FieldInfo field, object oldValue, object newValue)
        {
        }

        protected override void OnConfirm()
        {
            TeleportMain.LogMessage("TeleportSettings OnConfirm called.");
            base.OnConfirm();

            Settings.portNumber = portNumber;
            Settings.enableTeleport = enableTeleport;
            Settings.groundSnappingYoffset = groundSnappingYoffset;
            Settings.poiRadius = poiRadius;
            Settings.mapRefreshSeconds = mapRefreshSeconds;

            // v2: let the mod rebind the listener if the port changed (no-op otherwise).
            TeleportMain.NotifySettingsChanged();
        }
    }

     internal static class Settings
    {
        public static TeleportSettings options;

        public static int portNumber = 8081;              // Web service port for the teleport service (v2 default 8081; 8080 belongs to v1).
        public static bool enableTeleport = false;
        public static int groundSnappingYoffset = 0;
        public static int poiRadius = 25;
        public static int mapRefreshSeconds = 30;

        public static void OnLoad()
        {
            TeleportMain.LogMessage("Settings OnLoad called.");
            options = new TeleportSettings();
            // v2: distinct label so v1 and v2 menus (and settings files) don't collide in-game.
            options.AddToModSettings("Teleport v2");

            // Initialize option variables
            portNumber = options.portNumber;
            enableTeleport = options.enableTeleport;
            groundSnappingYoffset = options.groundSnappingYoffset;
            poiRadius = options.poiRadius;
            mapRefreshSeconds = options.mapRefreshSeconds;
    }
}
}
