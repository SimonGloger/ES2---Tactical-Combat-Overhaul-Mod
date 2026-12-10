using System.Collections.Generic;
using System.Text;
using Amplitude.Unity.Simulation;
using HarmonyLib;

namespace TacticalCombat
{
    /// <summary>
    /// A battle action that throws while it reacts to a battle event (seen once: an effect could not find
    /// the flotilla above an enemy ship) escapes into the server's phase coroutine. The game's coroutine
    /// treats any exception as "suspend forever": the phase never finishes, the report never reaches the
    /// client and the battle hangs on "waiting". Contain it per entity: that one entity's reaction to that
    /// one event is lost, the rest of the phase runs. Logged with the objects' parent chains so the
    /// underlying cause can be found.
    /// </summary>
    internal static class BattleEventGuard
    {
        private static readonly HashSet<string> reported = new HashSet<string>();
        private static int contained;

        internal static void Clear()
        {
            reported.Clear();
            contained = 0;
        }

        [HarmonyPatch(typeof(BattleSimulationEntity), nameof(BattleSimulationEntity.OnBattleSimulationEventRaised))]
        private static class Guard
        {
            private static System.Exception Finalizer(System.Exception __exception, BattleSimulationEntity __instance, BattleSimulation battleSimulation, BattleSimulationEvent battleSimulationEvent)
            {
                if (__exception == null) return null;
                contained++;
                try
                {
                    string ev = battleSimulationEvent != null ? battleSimulationEvent.Type.ToString() : "?";
                    string key = (ulong)__instance.EncounterEntityGUID + ":" + ev + ":" + __exception.Message;
                    if (reported.Add(key) && reported.Count <= 20)
                    {
                        var sb = new StringBuilder();
                        sb.Append(Phase0Logging.Stamp()).Append(" BATTLE EVENT GUARD: ").Append(__instance.GetType().Name)
                          .Append(' ').Append((ulong)__instance.EncounterEntityGUID).Append(" (").Append(__instance.Status).Append(')')
                          .Append(" threw on ").Append(ev);
                        if (battleSimulation != null) sb.Append(" at t=").Append(battleSimulation.CurrentTime.ToString("0.00"));
                        sb.Append(", contained (phase keeps running): ").Append(__exception.GetType().Name).Append(": ").Append(__exception.Message);
                        sb.Append("\n  owner chain: ").Append(Chain(__instance.SimulationObject));
                        if (battleSimulationEvent != null)
                        {
                            if (battleSimulationEvent.Initiator != null)
                                sb.Append("\n  initiator ").Append(battleSimulationEvent.Initiator.GetType().Name).Append(": ").Append(Chain(battleSimulationEvent.Initiator.SimulationObject));
                            if (battleSimulationEvent.Target != null)
                                sb.Append("\n  target ").Append(battleSimulationEvent.Target.GetType().Name).Append(": ").Append(Chain(battleSimulationEvent.Target.SimulationObject));
                        }
                        sb.Append("\n  ").Append(__exception.StackTrace);
                        Plugin.Log.LogWarning(sb.ToString());
                    }
                }
                catch (System.Exception logEx)
                {
                    Plugin.Log.LogWarning("BATTLE EVENT GUARD: contained an exception (" + __exception.Message + "); logging it failed: " + logEx.Message);
                }
                return null;
            }
        }

        private static string Chain(SimulationObject o)
        {
            if (o == null) return "(no simulation object)";
            var sb = new StringBuilder();
            int depth = 0;
            for (var p = o; p != null && depth < 8; p = p.Parent, depth++)
            {
                if (depth > 0) sb.Append(" <- ");
                sb.Append(p.Name);
            }
            return sb.ToString();
        }
    }
}
