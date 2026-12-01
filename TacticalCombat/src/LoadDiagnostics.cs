using HarmonyLib;

namespace TacticalCombat
{
    /// <summary>
    /// Temporary breadcrumbs through GalaxyEncounter.LoadAsync to find where loading stalls.
    /// </summary>
    internal static class LoadDiagnostics
    {
        private static string lastLoopState;

        internal static void LoopCheck(Encounter encounter, EncounterState real, EncounterState returned)
        {
            string s = "real=" + real + " returned=" + returned + " canBeReplayed=" + encounter.CanBeReplayed +
                       " replayEmpire=" + (encounter.ReplayEmpire == null ? "null" : encounter.ReplayEmpire.Index.ToString()) +
                       " held=" + TurnGate.HasHeld(encounter.GUID.ToString()) +
                       " reports=" + (encounter.PhaseReports == null ? -1 : encounter.PhaseReports.Count) +
                       " key=" + encounter.GUID;
            if (s == lastLoopState) return;
            lastLoopState = s;
            Plugin.Log.LogInfo(Phase0Logging.Stamp() + " LOAD wait-loop check: " + s);
        }

        private static void Crumb(string what)
        {
            Plugin.Log.LogInfo(Phase0Logging.Stamp() + " LOAD " + what);
        }

        [HarmonyPatch(typeof(GalaxyEncounter), "StartLoading")]
        private static class P1 { private static void Postfix() { Crumb("StartLoading done (loading window shown)"); } }

        [HarmonyPatch(typeof(GalaxyEncounter), nameof(GalaxyEncounter.BuildDirector))]
        private static class P2 { private static void Postfix() { Crumb("BuildDirector done (now in wait loop)"); } }

        [HarmonyPatch(typeof(Encounter), nameof(Encounter.RestoreEntitiesSimulation))]
        private static class P3 { private static void Postfix() { Crumb("RestoreEntitiesSimulation (wait loop passed)"); } }

        [HarmonyPatch(typeof(GalaxyEncounter), "PopulateDirectorShots")]
        private static class P4 { private static void Postfix() { Crumb("PopulateDirectorShots done (groups ignited)"); } }

        [HarmonyPatch(typeof(GalaxyEncounter), nameof(GalaxyEncounter.CameraModeCurrent), MethodType.Setter)]
        private static class P5
        {
            private static void Postfix(GalaxyEncounter __instance)
            {
                Crumb("CAMERA mode -> " + __instance.CameraModeCurrent + " t=" + __instance.CurrentTime.ToString("F1") +
                      " clamped=" + ClientReplay.IsClamped);
            }
        }

        [HarmonyPatch(typeof(BattleScreen), nameof(BattleScreen.SwitchBattleDisplayMode))]
        private static class P6
        {
            private static void Postfix(BattleScreen.BattleDisplayMode newMode)
            {
                Crumb("SCREEN display mode -> " + newMode + (ClientReplay.Active != null
                    ? " t=" + ClientReplay.Active.CurrentTime.ToString("F1") : ""));
            }
        }
    }
}
