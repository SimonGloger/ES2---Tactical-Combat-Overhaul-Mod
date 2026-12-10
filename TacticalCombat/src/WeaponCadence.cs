using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Xml;
using HarmonyLib;
using UnityEngine;

namespace TacticalCombat
{
    /// <summary>
    /// Weapons that fire on a battle-turn rhythm instead of their cooldown in seconds:
    ///  - Annihilator Beam (ModuleWeaponBeamDeeds01): one shot, then 3 battle turns without (turns 1, 5, 9 at the
    ///    earliest). Damage unchanged. Data: its +40 s cooldown removed, so it is ready at the start of every turn.
    ///    The ship that fired it can't move in the next battle turn: it holds its position and heading (own ships and
    ///    the enemy AI alike; planning shows it).
    ///  - Boarding torpedoes (every BoardingPod weapon): one volley every other battle turn. Reach at most 450 (between
    ///    the short and medium bands; slot and module range bonuses do not raise it). Data: cooldown 20 -> 5 s,
    ///    crew damage x1.5, torpedo health x1.5, speed 30 -> 45.
    ///  - Blast Effect Battery (AOE): one shot every other battle turn (the rest is in Blast.cs).
    ///  - Annihilator and torpedoes have no fire at will on the player's ships (tactical battles): with no priority target set it does not
    ///    fire, and it never falls back to automatic targeting.
    /// A weapon that could not fire in an allowed turn stays ready; the gap counts from its last shot.
    /// </summary>
    internal static class WeaponCadence
    {
        internal const string Annihilator = "ModuleWeaponBeamDeeds01";
        internal const int AnnihilatorGap = 3, BoardingGap = 1; // battle turns without a shot after one
        internal const float BoardingMaxRange = 450f;
        private const float BoardingCrew = 1.5f, BoardingHealth = 1.5f;
        private const string BoardingCooldown = "5", BoardingSpeed = "45";

        private static readonly Dictionary<ulong, int> lastShot = new Dictionary<ulong, int>(); // weapon module -> battle turn
        private static int lastStarted = -1;

        private static readonly Dictionary<ulong, int> anchored = new Dictionary<ulong, int>(); // ship -> battle turn it can't move

        internal static void Clear() { lastShot.Clear(); anchored.Clear(); lastStarted = -1; }

        /// <summary>Planning: does this ship (encounter GUID) have to hold still in the turn being planned?</summary>
        internal static bool AnchoredForPlanning(ulong ship)
        {
            int t;
            return lastStarted >= 0 && anchored.TryGetValue(ship, out t) && t == lastStarted + 1;
        }

        /// <summary>Is this ship (encounter GUID) anchored in the given battle turn (Inertia: it keeps its motion)?</summary>
        internal static bool AnchoredIn(ulong ship, int phase)
        {
            int t;
            return anchored.TryGetValue(ship, out t) && t == phase;
        }

        /// <summary>After the Annihilator fires: its ship holds still in the next battle turn (the course becomes no motion).</summary>
        [HarmonyPatch(typeof(TacticalMotion), nameof(TacticalMotion.AddCourseSegment))]
        [HarmonyPriority(Priority.Low)] // after the EMP's coasting course: holding still wins
        private static class Anchor
        {
            private static void Prefix(ulong guid, Vector3 start, Quaternion startRot, ref Vector3 end, ref Quaternion endRot)
            {
                try
                {
                    int t;
                    if (Emp.CommitPhase < 0 || !anchored.TryGetValue(guid, out t) || t != Emp.CommitPhase) return;
                    end = start;
                    endRot = startRot;
                    Plugin.Log.LogInfo(Phase0Logging.Stamp() + " CADENCE ship " + guid + " fired the Annihilator Beam: holds still in battle turn " + t);
                }
                catch { }
            }
        }

        internal static int GapOf(WeaponModuleDefinition d)
        {
            if (d == null) return -1;
            if (d.Type == WeaponType.BoardingPod) return BoardingGap;
            if (d.Type == WeaponType.AOE) return Blast.TurnsBetweenShots - 1; // Blast Effect Battery
            return d.Name.ToString() == Annihilator ? AnnihilatorGap : -1;
        }

        internal static bool Governed(WeaponModuleDefinition d) { return GapOf(d) >= 0; }

        /// <summary>Governed weapons without fire at will (the Blast Effect Battery keeps it).</summary>
        internal static bool NeedsPriority(WeaponModuleDefinition d) { return Governed(d) && d.Type != WeaponType.AOE; }

        // ------------------------------------------------------------------ data (SimulationDescriptors[ModuleDLC1].xml)

        internal static void Rewrite(XmlDocument doc)
        {
            int n = 0;
            foreach (XmlElement d in doc.GetElementsByTagName("SimulationDescriptor"))
            {
                string name = d.GetAttribute("Name");
                bool pod = name.StartsWith("ModuleWeaponBoardingPod");
                foreach (XmlNode c in d.ChildNodes)
                {
                    var m = c as XmlElement;
                    if (m == null || m.Name != "Modifier" || m.GetAttribute("Operation") != "Addition") continue;
                    string p = m.GetAttribute("TargetProperty");
                    if (name == Annihilator && p == "Cooldown") { m.SetAttribute("Value", "0"); n++; }
                    else if (name == "ClassModuleWeaponAOE" && p == "Cooldown") { m.SetAttribute("Value", "0"); n++; } // Blast: the turn rhythm only (vanilla 40 s)
                    else if (name == "ClassModuleWeaponBoardingPod" && p == "Cooldown") { m.SetAttribute("Value", BoardingCooldown); n++; }
                    else if (name == "ClassModuleWeaponBoardingPod" && p == "ProjectileSpeed") { m.SetAttribute("Value", BoardingSpeed); n++; }
                    else if (pod && (p == "ManpowerDamageOverTime" || p == "BoardingPodHealth")) n += Scale(m, p == "BoardingPodHealth" ? BoardingHealth : BoardingCrew);
                }
            }
            Plugin.Log.LogInfo("WeaponCadence: " + n + " value(s) rewritten (Annihilator Beam: one shot every " + (AnnihilatorGap + 1) +
                               " battle turns; boarding torpedoes: every " + (BoardingGap + 1) + " turns, reach " + BoardingMaxRange + ", crew damage x" + BoardingCrew +
                               ", health x" + BoardingHealth + ", speed " + BoardingSpeed + ")");
        }

        internal static int Scale(XmlElement m, float factor)
        {
            float v;
            if (!float.TryParse(m.GetAttribute("Value"), NumberStyles.Float, CultureInfo.InvariantCulture, out v)) return 0;
            m.SetAttribute("Value", (v * factor).ToString("0.##", CultureInfo.InvariantCulture));
            return 1;
        }

        // ------------------------------------------------------------------ the rhythm (every battle)

        /// <summary>Battle turns until this weapon may fire again, counted from 'turn' (0: it may fire in that turn).</summary>
        internal static int TurnsLeft(ulong weapon, int gap, int turn)
        {
            int last;
            if (gap < 0 || !lastShot.TryGetValue(weapon, out last)) return 0;
            return Mathf.Max(0, last + gap + 1 - turn);
        }

        /// <summary>For planning: turns until it may fire, counted from the turn being planned.</summary>
        internal static int TurnsLeftForPlanning(ulong weapon, WeaponModuleDefinition d)
        {
            return lastStarted < 0 ? 0 : TurnsLeft(weapon, GapOf(d), lastStarted + 1);
        }

        [HarmonyPatch(typeof(BattleSimulationShip), nameof(BattleSimulationShip.PhaseStart))]
        private static class TrackPhase
        {
            private static void Postfix(BattleSimulation simulation) { if (simulation != null) lastStarted = simulation.CurrentPhaseIndex; }
        }

        [HarmonyPatch(typeof(BattleSimulationModule_Weapon), "CanAttack")]
        private static class Gate
        {
            private static void Postfix(BattleSimulationModule_Weapon __instance, ref bool __result)
            {
                try
                {
                    if (!__result) return;
                    int gap = GapOf(__instance.WeaponModuleDefinition);
                    if (gap < 0) return;
                    var sim = __instance.BattleSimulationEventController as BattleSimulation;
                    if (sim != null && TurnsLeft((ulong)__instance.EncounterEntityGUID, gap, sim.CurrentPhaseIndex) > 0) __result = false;
                }
                catch { }
            }
        }

        [HarmonyPatch(typeof(BattleSimulationModule_Weapon), "StartShootingPreparation")]
        private static class Shot
        {
            private static void Postfix(BattleSimulationModule_Weapon __instance, BattleSimulation simulation)
            {
                try
                {
                    int gap = GapOf(__instance.WeaponModuleDefinition);
                    if (gap < 0 || simulation == null) return;
                    if (lastShot.Count > 4000) lastShot.Clear();
                    lastShot[(ulong)__instance.EncounterEntityGUID] = simulation.CurrentPhaseIndex;
                    if (__instance.WeaponModuleDefinition.Name.ToString() == Annihilator)
                    {
                        var ship = Deeds.ShipOfModule(__instance);
                        if (ship != null) anchored[(ulong)ship.EncounterEntityGUID] = simulation.CurrentPhaseIndex + 1;
                    }
                    Plugin.Log.LogInfo(Phase0Logging.Stamp() + " CADENCE " + __instance.WeaponModuleDefinition.Name + " " + (ulong)__instance.EncounterEntityGUID +
                                       " fires in battle turn " + simulation.CurrentPhaseIndex + ", next in turn " + (simulation.CurrentPhaseIndex + gap + 1));
                }
                catch { }
            }
        }

        // ------------------------------------------------------------------ target search: reach cap, no fire at will

        /// <summary>The player's own ship in a tactical battle: these weapons fire only at priority targets.</summary>
        internal static bool NoFireAtWill(BattleSimulationModule_Weapon w, BattleSimulation sim)
        {
            if (!NeedsPriority(w.WeaponModuleDefinition) || !WeaponTargeting.IsTacticalBattle(sim)) return false;
            return Capacity.IsPlayerShip(Deeds.GameShipOf(Deeds.ShipOfModule(w)));
        }

        /// <summary>After the game's target search: a boarding torpedo target beyond its reach is refused.</summary>
        internal static bool TooFar(BattleSimulationModule_Weapon w, IBattleSimulationTarget target, double time, Vector3 targetPos)
        {
            if (target == null || w.WeaponModuleDefinition == null || w.WeaponModuleDefinition.Type != WeaponType.BoardingPod) return false;
            var ship = Deeds.ShipOfModule(w);
            if (ship == null) return false;
            Vector3 pos; Quaternion rot;
            ship.GetPositionAndRotationAtTime(time, out pos, out rot);
            return Vector3.Distance(pos, targetPos) > BoardingMaxRange;
        }
    }
}
