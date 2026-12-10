using System.Collections.Generic;
using HarmonyLib;

namespace TacticalCombat
{
    /// <summary>
    /// Phase 1, server side: hold the encounter state machine before every battle phase
    /// until the player releases it. The vanilla server computes the whole battle in ~2 s;
    /// with the gate it computes one phase per release.
    /// </summary>
    internal static class TurnGate
    {
        private static readonly Dictionary<string, int> releasedUpTo = new Dictionary<string, int>();
        private static readonly HashSet<string> loggedHold = new HashSet<string>();

        /// <summary>Encounter currently waiting on the player (null if none).</summary>
        internal static ServerEncounter Held { get; private set; }
        internal static int HeldPhase { get; private set; } = -1;
        internal static int PhaseCount { get; private set; }

        internal static bool Enabled = true;

        /// <summary>The simulation of the encounter last released: the battle the player is fighting.</summary>
        internal static object LastSimulation { get; private set; }

        private static readonly HashSet<string> everHeld = new HashSet<string>();

        /// <summary>True once the gate has held this encounter at least once (key = encounter GUID).</summary>
        internal static bool HasHeld(string encounterKey)
        {
            return everHeld.Contains(encounterKey);
        }

        internal static void Release()
        {
            if (Held == null) return;
            string key = Phase0Logging.Key(Held);
            Planning.OnRelease(Held, HeldPhase);
            Retreat.Commit(HeldPhase);
            LastSimulation = Held.EncounterController != null ? Held.EncounterController.Simulation : null;
            releasedUpTo[key] = HeldPhase;
            Plugin.Log.LogInfo(Phase0Logging.Stamp() + " GATE released phase " + HeldPhase + " of " + key);
            Plugin.Dump(key, Phase0Logging.Stamp() + " GATE released phase " + HeldPhase);
            Held = null;
            HeldPhase = -1;
            GcPause.OnTurnConfirmed(); // the game waits for the server now anyway
        }

        private static bool ShouldHold(ServerEncounter se)
        {
            if (!Enabled || se == null || se.EncounterController == null) return false;
            var controller = se.EncounterController;
            int phase = controller.CurrentPhaseIndex;
            var phases = controller.EncounterSequenceDefinition.Phases;
            if (phase < 0 || phase >= phases.Length || !phases[phase].IsBattlePhase) return false;
            if (controller.Simulation != null && controller.Simulation.BattleHasToBeInterrupted) return false;
            if (!HasManualHuman(se.GetEncounter())) return false;
            // A ship killed late in a turn is only "fully destroyed" (which ends the battle) once its death plays out,
            // a second or two into the next turn: no planning turn for that when only one side still has ships.
            // (from the second battle turn on: before the first, the ships are not marked alive yet)
            if (phase > 1 && controller.Simulation != null && SidesWithLivingShips(controller.Simulation) < 2)
            {
                if (loggedHold.Add(Phase0Logging.Key(se) + "#over"))
                    Plugin.Log.LogInfo(Phase0Logging.Stamp() + " GATE no hold before phase " + phase + ": one side has no living ships left, the battle ends");
                return false;
            }

            int released;
            if (releasedUpTo.TryGetValue(Phase0Logging.Key(se), out released) && released >= phase) return false;

            Held = se;
            HeldPhase = phase;
            everHeld.Add(Phase0Logging.Key(se));
            PhaseCount = phases.Length;
            return true;
        }

        private static int SidesWithLivingShips(BattleSimulation simulation)
        {
            var groups = simulation.Groups;
            if (groups == null) return 2; // not set up yet: leave the decision to the game
            int sides = 0;
            foreach (var g in groups)
            {
                if (g == null || g.Flotillas == null) continue;
                bool living = false;
                foreach (var f in g.Flotillas)
                {
                    if (f == null || f.Ships == null) continue;
                    foreach (var s in f.Ships)
                        if (s != null && s.Status != EncounterEntityStatus.Destroyed && s.Status != EncounterEntityStatus.Eliminated) { living = true; break; }
                    if (living) break;
                }
                if (living) sides++;
            }
            return sides;
        }

        internal static bool HasManualHuman(Encounter encounter)
        {
            if (encounter == null || encounter.Groups == null) return false;
            foreach (var group in encounter.Groups)
            {
                if (group == null || group.Contenders == null) continue;
                foreach (var contender in group.Contenders)
                {
                    if (contender != null && contender.Empire != null && !contender.Empire.IsControlledByAI &&
                        contender.EncounterMode == EncounterMode.Manual)
                        return true;
                }
            }
            return false;
        }

        // The phase coroutine is created in Begin() but only advanced by Run(); skipping Run() freezes it
        // before RunEncounterCurrentPhase has done anything.
        [HarmonyPatch(typeof(ServerEncounterState_RunBattlePhase), nameof(ServerEncounterState_RunBattlePhase.Run))]
        private static class HoldRunBattlePhase
        {
            private static bool Prefix(ServerEncounterState_RunBattlePhase __instance)
            {
                var se = __instance.ServerEncounter;
                if (!ShouldHold(se)) return true;

                string key = Phase0Logging.Key(se) + "#" + HeldPhase;
                if (loggedHold.Add(key))
                {
                    FlakCover.LogTurn(HeldPhase - 1);
                    // stealth: this turn's detection now, so the planning phase already shows who was found
                    if (HeldPhase > 1 && se.EncounterController != null) Stealth.Detect(se.EncounterController.Simulation, HeldPhase);
                    Plugin.Log.LogInfo(Phase0Logging.Stamp() + " GATE holding before phase " + HeldPhase);
                    Plugin.Dump(Phase0Logging.Key(se), Phase0Logging.Stamp() + " GATE holding before phase " + HeldPhase);
                }
                return false;
            }
        }
    }
}
