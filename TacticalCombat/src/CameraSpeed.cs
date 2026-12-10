using System.Collections.Generic;
using BepInEx.Configuration;
using HarmonyLib;

namespace TacticalCombat
{
    /// <summary>
    /// Battle free camera: keyboard (WASD / elevation) movement speed x [Camera] FreeCameraSpeed, and the box the
    /// camera may move in (vanilla about +/-1000 across, -100..300 high; ships can fly past it) x [Camera] ArenaBoundsScale.
    /// </summary>
    internal static class CameraSpeed
    {
        private static ConfigEntry<float> factor, boundsScale;
        private static readonly AccessTools.FieldRef<EncounterCameraFPSController_FreeCamera, UnityEngine.Vector3> boundsMin =
            AccessTools.FieldRefAccess<EncounterCameraFPSController_FreeCamera, UnityEngine.Vector3>("arenaBoundsMin");
        private static readonly AccessTools.FieldRef<EncounterCameraFPSController_FreeCamera, UnityEngine.Vector3> boundsMax =
            AccessTools.FieldRefAccess<EncounterCameraFPSController_FreeCamera, UnityEngine.Vector3>("arenaBoundsMax");
        private static readonly HashSet<int> boosted = new HashSet<int>();
        private static readonly AccessTools.FieldRef<EncounterCameraFPSController, float> horizontal =
            AccessTools.FieldRefAccess<EncounterCameraFPSController, float>("horizontalSpeed");
        private static readonly AccessTools.FieldRef<EncounterCameraFPSController, float> vertical =
            AccessTools.FieldRefAccess<EncounterCameraFPSController, float>("verticalSpeed");
        private static readonly AccessTools.FieldRef<EncounterCameraFPSController, float> elevation =
            AccessTools.FieldRefAccess<EncounterCameraFPSController, float>("elevationSpeed");

        /// <summary>The game's own free camera box (before ArenaBoundsScale): the retreat line.</summary>
        internal static UnityEngine.Vector3 VanillaMin = new UnityEngine.Vector3(-1000f, -100f, -1000f), VanillaMax = new UnityEngine.Vector3(1000f, 300f, 1000f);

        internal static void Init(ConfigFile config)
        {
            factor = config.Bind("Camera", "FreeCameraSpeed", 3f, "Battle free camera keyboard movement speed, times the game's own.");
            boundsScale = config.Bind("Camera", "ArenaBoundsScale", 2.5f,
                "Battle free camera: the box the camera may move in, times the game's own (about +/-1000 across, -100 to 300 high). " +
                "Ships can fly past the game's box; this lets the camera follow them.");
        }

        [HarmonyPatch(typeof(EncounterCameraFPSController_FreeCamera), "Update")]
        private static class Boost
        {
            private static void Prefix(EncounterCameraFPSController_FreeCamera __instance)
            {
                if (factor == null || !boosted.Add(__instance.GetInstanceID())) return;
                float k = UnityEngine.Mathf.Clamp(factor.Value, 0.1f, 20f);
                horizontal(__instance) *= k;
                vertical(__instance) *= k;
                elevation(__instance) *= k;
                Plugin.Log.LogInfo("CameraSpeed: free camera speeds x" + k + " -> horizontal " + horizontal(__instance) +
                                   ", forward " + vertical(__instance) + ", elevation " + elevation(__instance));
                float b = UnityEngine.Mathf.Clamp(boundsScale.Value, 1f, 10f);
                UnityEngine.Vector3 lo = boundsMin(__instance), hi = boundsMax(__instance);
                VanillaMin = lo; VanillaMax = hi; // the retreat line (Retreat.cs)
                boundsMin(__instance) = lo * b;
                boundsMax(__instance) = hi * b;
                Plugin.Log.LogInfo("CameraSpeed: free camera box " + lo + ".." + hi + " x" + b + " -> " + boundsMin(__instance) + ".." + boundsMax(__instance));
            }
        }
    }
}
