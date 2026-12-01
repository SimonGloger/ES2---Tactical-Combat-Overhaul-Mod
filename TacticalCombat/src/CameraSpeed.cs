using System.Collections.Generic;
using BepInEx.Configuration;
using HarmonyLib;

namespace TacticalCombat
{
    /// <summary>Battle free camera: keyboard (WASD / elevation) movement speed x [Camera] FreeCameraSpeed.</summary>
    internal static class CameraSpeed
    {
        private static ConfigEntry<float> factor;
        private static readonly HashSet<int> boosted = new HashSet<int>();
        private static readonly AccessTools.FieldRef<EncounterCameraFPSController, float> horizontal =
            AccessTools.FieldRefAccess<EncounterCameraFPSController, float>("horizontalSpeed");
        private static readonly AccessTools.FieldRef<EncounterCameraFPSController, float> vertical =
            AccessTools.FieldRefAccess<EncounterCameraFPSController, float>("verticalSpeed");
        private static readonly AccessTools.FieldRef<EncounterCameraFPSController, float> elevation =
            AccessTools.FieldRefAccess<EncounterCameraFPSController, float>("elevationSpeed");

        internal static void Init(ConfigFile config)
        {
            factor = config.Bind("Camera", "FreeCameraSpeed", 3f, "Battle free camera keyboard movement speed, times the game's own.");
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
            }
        }
    }
}
