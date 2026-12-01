using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;

namespace TacticalCombat
{
    /// <summary>
    /// Vanilla GalaxyEncounter.LoadAsync waits for
    ///     (!Encounter.CanBeReplayed || Encounter.State != EncounterState.Report) && Encounter.State != Finished
    /// i.e. the 3D battle only loads after the server has simulated the WHOLE battle. With the turn gate the
    /// server stops after the arrival phase, so the loading screen would never end.
    ///
    /// We rewrite only the Encounter.State reads inside LoadAsync: while the gate holds this encounter and
    /// at least the arrival report is in, LoadAsync sees "Report" and proceeds. Everything else in the game
    /// still sees the real state.
    /// </summary>
    [HarmonyPatch]
    internal static class ClientLoad
    {
        private static MethodBase TargetMethod()
        {
            return AccessTools.EnumeratorMoveNext(AccessTools.Method(typeof(GalaxyEncounter), "LoadAsync"));
        }

        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            MethodInfo getState = AccessTools.PropertyGetter(typeof(Encounter), nameof(Encounter.State));
            MethodInfo replacement = AccessTools.Method(typeof(ClientLoad), nameof(StateForLoading));
            MethodInfo getReplay = AccessTools.PropertyGetter(typeof(Encounter), nameof(Encounter.CanBeReplayed));
            MethodInfo replayReplacement = AccessTools.Method(typeof(ClientLoad), nameof(CanBeReplayedForLoading));
            int replaced = 0, replacedReplay = 0;
            foreach (var ins in instructions)
            {
                if (ins.opcode == OpCodes.Callvirt || ins.opcode == OpCodes.Call)
                {
                    if (Equals(ins.operand, getState))
                    {
                        ins.opcode = OpCodes.Call;
                        ins.operand = replacement;
                        replaced++;
                    }
                    else if (Equals(ins.operand, getReplay))
                    {
                        ins.opcode = OpCodes.Call;
                        ins.operand = replayReplacement;
                        replacedReplay++;
                    }
                }
                yield return ins;
            }
            Plugin.Log.LogInfo("ClientLoad: replaced " + replaced + " Encounter.State and " + replacedReplay +
                               " CanBeReplayed read(s) in LoadAsync");
        }

        private static bool Override(Encounter encounter)
        {
            EncounterState real = encounter.State;
            // The server only ever sends Loading (ServerEncounterState_LoadBattle) before Report; InProgress is
            // accepted too in case another path sets it.
            return (real == EncounterState.Loading || real == EncounterState.InProgress) &&
                   TurnGate.HasHeld(encounter.GUID.ToString()) &&
                   encounter.PhaseReports != null && encounter.PhaseReports.Count >= 1;
        }

        public static EncounterState StateForLoading(Encounter encounter)
        {
            EncounterState real = encounter.State;
            EncounterState result = Override(encounter) ? EncounterState.Report : real;
            LoadDiagnostics.LoopCheck(encounter, real, result);
            return result;
        }

        public static bool CanBeReplayedForLoading(Encounter encounter)
        {
            return encounter.CanBeReplayed || Override(encounter);
        }
    }
}
