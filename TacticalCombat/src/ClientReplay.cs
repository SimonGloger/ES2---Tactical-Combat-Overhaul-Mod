using System.Collections.Generic;
using HarmonyLib;

namespace TacticalCombat
{
    /// <summary>
    /// Phase 1, client side.
    /// Vanilla GalaxyEncounter copies Encounter.PhaseReports into its queue exactly once (when the player
    /// dismisses the loading screen) because the server has always finished by then. With the turn gate,
    /// reports arrive later, so we (1) append late reports to the queue and (2) stop the battle clock at
    /// the end of the last received phase so ships and salvos freeze at the boundary.
    /// </summary>
    internal static class ClientReplay
    {
        internal static GalaxyEncounter Active { get; private set; }
        private static int enqueuedCount;

        private static readonly AccessTools.FieldRef<GalaxyEncounter, Queue<EncounterPhaseReport>> PendingReports =
            AccessTools.FieldRefAccess<GalaxyEncounter, Queue<EncounterPhaseReport>>("pendingEncounterReports");

        /// <summary>Battle time at which the received data runs out, or +inf when everything is in.</summary>
        internal static double TimeLimit
        {
            get
            {
                if (Deployment.Active) return 0.0; // hold before the warp-in while deploying
                if (Active == null || Active.Encounter == null || Active.Encounter.HasReceivedAllPhaseReports)
                    return double.PositiveInfinity;
                double sum = 0.0;
                foreach (var report in Active.Encounter.PhaseReports) sum += report.PhaseDuration;
                return sum;
            }
        }

        internal static bool IsClamped
        {
            get { return Active != null && Active.CurrentTime >= TimeLimit - 1e-3; }
        }

        [HarmonyPatch(typeof(GalaxyEncounter), "RestorePhaseReportsAndDurations")]
        private static class OnRestore
        {
            private static void Postfix(GalaxyEncounter __instance)
            {
                Active = __instance;
                enqueuedCount = __instance.Encounter == null ? 0 : __instance.Encounter.PhaseReports.Count;
                Plugin.Log.LogInfo(Phase0Logging.Stamp() + " CLIENT replay started with " + enqueuedCount + " report(s)");
                if (!BattleReplay.Watching) Deployment.Begin(__instance); // a replay starts with the ships deployed
            }
        }

        [HarmonyPatch(typeof(Encounter), nameof(Encounter.OnPhaseReportReceived))]
        private static class OnLateReport
        {
            private static void Postfix(Encounter __instance, EncounterPhaseReport phaseReport)
            {
                var ge = Active;
                if (ge == null || ge.Encounter != __instance) return;     // replay not started yet: Restore will pick it up
                if (__instance.PhaseReports.Count <= enqueuedCount) return; // already queued
                enqueuedCount = __instance.PhaseReports.Count;

                if (ge.Director != null) ge.Director.ComputePhaseEditing(phaseReport);
                PendingReports(ge).Enqueue(phaseReport);
                Plugin.Log.LogInfo(Phase0Logging.Stamp() + " CLIENT queued late report phase " + phaseReport.PhaseIndex +
                                   " (clock " + ge.CurrentTime.ToString("0.0") + ")");
            }
        }

        [HarmonyPatch(typeof(GalaxyEncounter), nameof(GalaxyEncounter.CurrentTime), MethodType.Setter)]
        private static class ClampClock
        {
            private static void Prefix(GalaxyEncounter __instance, ref double value)
            {
                if (__instance != Active) return;
                double limit = TimeLimit;
                if (value > limit) value = limit;
            }
        }

        [HarmonyPatch(typeof(GalaxyEncounter), "Unload")]
        private static class OnUnload
        {
            private static void Prefix(GalaxyEncounter __instance)
            {
                Deployment.End();
                BattleReplay.Ended();
                if (__instance == Active)
                {
                    Active = null;
                    enqueuedCount = 0;
                }
            }
        }
    }
}
