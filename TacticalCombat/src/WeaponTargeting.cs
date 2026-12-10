using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Reflection;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace TacticalCombat
{
    /// <summary>
    /// Server side weapon targeting for tactical battles.
    ///
    /// Vanilla "discrete" targeting (every weapon except flak) only shoots at the flotilla's scripted opponent
    /// (and its neighbours) and takes the range band from the battle-plan table; real distance is not checked.
    /// In tactical battles every weapon uses the game's other mode instead, which scans all targets and checks
    /// real distance (range band + accuracy penalty), firing arc and obstacles.
    ///
    /// On top of that, a weapon can have a designated target ship. It shoots at it whenever it can; if the
    /// target is out of range, out of arc or dead, the weapon falls back to automatic targeting (configurable).
    /// </summary>
    internal static class WeaponTargeting
    {
        /// <summary>weapon module encounter GUID -> designated target ship encounter GUID.</summary>
        internal static readonly Dictionary<ulong, ulong> Designations = new Dictionary<ulong, ulong>();

        private static ConfigEntry<bool> fallbackToAuto;
        private static ConfigEntry<float> rangeMultiplier;

        /// <summary>World units per range-definition unit: BattleScale x the configured weapon range multiplier.</summary>
        // range bands in battle units (x RangeScale = 300 / 600 / 900 at the default scale); also written into
        // EncounterTargetingRangeDefinitions.xml at load (RewriteBands), which the game's own band checks use
        internal const float ShortMax = 20f, MediumMax = 40f, LongMax = 60f;

        internal static void RewriteBands(System.Xml.XmlDocument doc)
        {
            foreach (System.Xml.XmlElement e in doc.GetElementsByTagName("EncounterTargetingRangeDefinition"))
            {
                string n = e.GetAttribute("Name");
                if (n == "Short") { e.SetAttribute("MinValue", "0"); e.SetAttribute("MaxValue", "20"); }
                else if (n == "Medium") { e.SetAttribute("MinValue", "20"); e.SetAttribute("MaxValue", "40"); }
                else if (n == "Long") { e.SetAttribute("MinValue", "40"); e.SetAttribute("MaxValue", "60"); }
            }
        }

        internal static float RangeScale { get { return Encounter.BattleScale * Mathf.Max(0.01f, rangeMultiplier.Value) * Inertia.Arena; } }

        // Every weapon range check goes through EncounterTargetingRangeDefinition.IsInRange(distance, BattleScale).
        [HarmonyPatch(typeof(EncounterTargetingRangeDefinition), nameof(EncounterTargetingRangeDefinition.IsInRange))]
        private static class ScaleRanges
        {
            private static void Prefix(EncounterTargetingRangeDefinition __instance, ref float battleScale)
            {
                if (__instance.Name == FlakBand && __instance.MaxValue > 0f) { battleScale = FlakRange / __instance.MaxValue; return; }
                battleScale *= Mathf.Max(0.01f, rangeMultiplier.Value) * Inertia.Arena;
            }
        }

        private static ConfigEntry<float> flakRange;
        internal static readonly Amplitude.StaticString FlakBand = "Flak";

        /// <summary>Outer edge of every flak weapon's envelope, in battle distance.</summary>
        internal static float FlakRange { get { return Mathf.Max(1f, flakRange.Value) * Inertia.Arena; } }

        internal static void Init(ConfigFile config)
        {
            flakRange = config.Bind("Flak", "Range", 100f, "Flak envelope radius (0 to this distance, all around the ship).");
            rangeMultiplier = config.Bind("Weapons", "RangeMultiplier", 0.75f,
                "Multiplies every weapon range band (vanilla: short 0-200, medium 200-400, long 400-1200 units).");
            fallbackToAuto = config.Bind("Weapons", "FallbackToAutoTargeting", true,
                "When a weapon's designated target cannot be shot (out of range or arc, blocked, destroyed), shoot at the " +
                "best other target instead of holding fire.");
        }

        private static readonly AccessTools.FieldRef<BattleSimulationModule_Weapon, bool> discreteRef =
            AccessTools.FieldRefAccess<BattleSimulationModule_Weapon, bool>("discreteTargetingBehaviour");

        internal static bool IsTacticalBattle(BattleSimulation simulation) { return IsTactical(simulation); }

        private static bool IsTactical(BattleSimulation simulation)
        {
            return TurnGate.Enabled && simulation != null && simulation.ServerEncounter != null &&
                   TurnGate.HasHeld(Phase0Logging.Key(simulation.ServerEncounter));
        }

        [HarmonyPatch(typeof(BattleSimulationModule_Weapon), nameof(BattleSimulationModule_Weapon.PhaseStart))]
        private static class UseRealDistanceStart
        {
            private static void Prefix(BattleSimulationModule_Weapon __instance, BattleSimulation simulation)
            {
                if (IsTactical(simulation)) discreteRef(__instance) = false;
            }
        }

        [HarmonyPatch(typeof(BattleSimulationModule_Weapon), nameof(BattleSimulationModule_Weapon.PhaseUpdate))]
        private static class UseRealDistanceUpdate
        {
            private static void Prefix(BattleSimulationModule_Weapon __instance, BattleSimulation simulation)
            {
                if (IsTactical(simulation)) discreteRef(__instance) = false;
            }
        }

        // ---- designated targets: narrow the candidate list of the real-distance target search

        private static MethodBase scanMethod;
        private static bool reentry;

        [HarmonyPatch]
        private static class DesignatedTarget
        {
            private static MethodBase TargetMethod()
            {
                foreach (var m in typeof(BattleSimulationModule_Weapon).GetMethods(BindingFlags.Instance | BindingFlags.NonPublic))
                {
                    if (m.Name != "GetBestTarget") continue;
                    var ps = m.GetParameters();
                    if (ps.Length > 0 && ps[0].ParameterType == typeof(ReadOnlyCollection<IBattleSimulationTarget>))
                    {
                        scanMethod = m;
                        return m;
                    }
                }
                Plugin.Log.LogError("WeaponTargeting: GetBestTarget(ReadOnlyCollection, ...) not found");
                return null;
            }

            /// <summary>
            /// Try the weapon's priority targets in order (1, 2, 3), each through the game's own search restricted to
            /// that one ship (same range, arc and line-of-sight rules). First one that can be shot wins. If none can,
            /// run the normal search over every target (automatic), unless fallback is off (hold fire).
            /// </summary>
            private static bool Prefix(BattleSimulationModule_Weapon __instance, ReadOnlyCollection<IBattleSimulationTarget> targets,
                                       double shootingStartTime, List<EncounterObstacleDefinition> obstacles,
                                       ref EncounterTargetingRangeDefinition targetingRange, ref double hitEstimatedTime,
                                       ref Vector3 targetPredictedPosition, ref int lineOfSightIndex, ref IBattleSimulationTarget __result)
            {
                if (reentry || targets == null || scanMethod == null) return true;
                if (HoldFire.Contains(__instance.EncounterEntityGUID)) { __result = null; return false; } // told to hold fire this phase
                var priorities = Priorities(__instance.EncounterEntityGUID);
                bool noAuto = WeaponCadence.NoFireAtWill(__instance, __instance.BattleSimulationEventController as BattleSimulation);
                if (priorities.Count == 0 && noAuto) { __result = null; return false; } // no fire at will: needs a target
                if (priorities.Count == 0) return true; // automatic
                foreach (ulong wanted in priorities)
                {
                    IBattleSimulationTarget match = null;
                    for (int i = 0; i < targets.Count && match == null; i++)
                    {
                        var entity = targets[i] as BattleSimulationEntity;
                        if (entity != null && (ulong)entity.EncounterEntityGUID == wanted) match = targets[i];
                    }
                    if (match == null) continue; // destroyed or gone
                    var args = new object[] { new ReadOnlyCollection<IBattleSimulationTarget>(new[] { match }), shootingStartTime, obstacles, null, 0.0, Vector3.zero, -1 };
                    IBattleSimulationTarget result;
                    reentry = true;
                    try { result = (IBattleSimulationTarget)scanMethod.Invoke(__instance, args); }
                    finally { reentry = false; }
                    if (result == null) continue; // out of range / arc / blocked: next priority
                    __result = result;
                    targetingRange = (EncounterTargetingRangeDefinition)args[3];
                    hitEstimatedTime = (double)args[4];
                    targetPredictedPosition = (Vector3)args[5];
                    lineOfSightIndex = (int)args[6];
                    return false;
                }
                if (fallbackToAuto.Value && !noAuto) return true; // no priority target can be shot: automatic over every target
                __result = null;
                return false;
            }

            /// <summary>Boarding torpedoes: a target beyond their reach is refused (every search, priority ones too).</summary>
            private static void Postfix(BattleSimulationModule_Weapon __instance, double shootingStartTime, ref Vector3 targetPredictedPosition, ref IBattleSimulationTarget __result)
            {
                try { if (__result != null && WeaponCadence.TooFar(__instance, __result, shootingStartTime, targetPredictedPosition)) __result = null; }
                catch { }
            }
        }

        // ---- priorities 2 and 3 (priority 1 is Designations)

        internal static readonly Dictionary<ulong, ulong> Priority2 = new Dictionary<ulong, ulong>();
        internal static readonly Dictionary<ulong, ulong> Priority3 = new Dictionary<ulong, ulong>();

        internal static Dictionary<ulong, ulong> Slot(int priority)
        {
            return priority == 2 ? Priority2 : priority == 3 ? Priority3 : Designations;
        }

        /// <summary>Target ship GUIDs of a weapon in priority order (only the slots that are set).</summary>
        internal static List<ulong> Priorities(ulong weapon)
        {
            var list = new List<ulong>(3);
            ulong t;
            for (int p = 1; p <= 3; p++)
                if (Slot(p).TryGetValue(weapon, out t) && t != 0) list.Add(t);
            return list;
        }

        internal static void ClearWeapon(ulong weapon)
        {
            Designations.Remove(weapon);
            Priority2.Remove(weapon);
            Priority3.Remove(weapon);
        }

        /// <summary>Weapons told not to fire during the coming phase (cleared at every new planning phase).</summary>
        internal static readonly HashSet<ulong> HoldFire = new HashSet<ulong>();

        internal static void ClearAll()
        {
            HoldFire.Clear();
            Designations.Clear();
            Priority2.Clear();
            Priority3.Clear();
        }
    }
}
