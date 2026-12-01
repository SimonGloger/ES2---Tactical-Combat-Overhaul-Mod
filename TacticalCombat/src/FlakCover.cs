using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace TacticalCombat
{
    /// <summary>
    /// Flak as a defensive sphere around its ship (radius WeaponTargeting.FlakRange, all directions). Target order:
    ///  1. enemy missiles and boarding pods aimed at the flak's own ship,
    ///  2. otherwise the game's own choice over everything in the sphere: missiles and pods aimed at any other ship
    ///     flying through it, and squadrons, except squadrons in an attack run on this very ship (AttackRuns: they are
    ///     under its guns; other ships' flak still hits them).
    /// The rate stays the game's: one shot about every 0.43 s (0.33 s cooldown, 0.05 s preparation, 0.05 s shooting),
    /// each shot taking its damage off the salvo's health, so a flak module downs one salvo every one or two seconds.
    /// Each battle turn the log counts flak shots by kind of target.
    /// </summary>
    internal static class FlakCover
    {
        private static MethodBase scanMethod;
        private static bool reentry;
        private static int own, others, squadrons; // shots this battle turn

        internal static bool IsFlak(BattleSimulationModule_Weapon w)
        {
            return w != null && w.WeaponModuleDefinition != null && w.WeaponModuleDefinition.Type == WeaponType.Flack;
        }

        /// <summary>True if this salvo (missile, pod) is aimed at that ship.</summary>
        private static bool AimedAt(BattleSimulationSalvo_Target salvo, BattleSimulationShip ship)
        {
            if (salvo == null || ship == null) return false;
            var t = salvo.Target as IBattleSimulationEntity;
            var hit = Deeds.ShipOfEntity(t) ?? Deeds.ShipOfEntity(salvo.SubTarget);
            return hit != null && hit.EncounterEntityGUID == ship.EncounterEntityGUID;
        }

        [HarmonyPatch]
        private static class SelfFirst
        {
            private static MethodBase TargetMethod()
            {
                foreach (var m in typeof(BattleSimulationModule_Weapon).GetMethods(BindingFlags.Instance | BindingFlags.NonPublic))
                {
                    if (m.Name != "GetBestTarget") continue;
                    var ps = m.GetParameters();
                    if (ps.Length > 0 && ps[0].ParameterType == typeof(ReadOnlyCollection<IBattleSimulationTarget>)) { scanMethod = m; return m; }
                }
                Plugin.Log.LogError("FlakCover: GetBestTarget(ReadOnlyCollection, ...) not found");
                return null;
            }

            private static bool Prefix(BattleSimulationModule_Weapon __instance, ReadOnlyCollection<IBattleSimulationTarget> targets,
                                       double shootingStartTime, List<EncounterObstacleDefinition> obstacles,
                                       ref EncounterTargetingRangeDefinition targetingRange, ref double hitEstimatedTime,
                                       ref Vector3 targetPredictedPosition, ref int lineOfSightIndex, ref IBattleSimulationTarget __result)
            {
                if (reentry || targets == null || scanMethod == null || !TurnGate.Enabled || !IsFlak(__instance)) return true;
                try
                {
                    var me = Deeds.ShipOfModule(__instance);
                    if (me == null) return true;
                    ulong meGuid = me.EncounterEntityGUID;
                    List<IBattleSimulationTarget> threats = null;
                    bool underGuns = false; // squadrons in an attack run on this ship: its own flak holds fire on them
                    for (int i = 0; i < targets.Count; i++)
                    {
                        var sq = targets[i] as BattleSimulationModule_Squadron;
                        if (sq != null) { if (AttackRuns.Immune(sq.EncounterEntityGUID, meGuid)) underGuns = true; continue; }
                        var s = targets[i] as BattleSimulationSalvo_Target;
                        if (s == null || s.Status != EncounterEntityStatus.Alive || s.GroupEncounterGUID == __instance.GroupEncounterGUID || !AimedAt(s, me)) continue;
                        if (threats == null) threats = new List<IBattleSimulationTarget>();
                        threats.Add(s);
                    }
                    if (threats != null && Scan(__instance, threats, shootingStartTime, obstacles, ref targetingRange, ref hitEstimatedTime, ref targetPredictedPosition, ref lineOfSightIndex, ref __result))
                        return false;
                    if (!underGuns) return true; // the game's own choice over the whole sphere
                    var rest = new List<IBattleSimulationTarget>(targets.Count);
                    for (int i = 0; i < targets.Count; i++)
                    {
                        var sq = targets[i] as BattleSimulationModule_Squadron;
                        if (sq == null || !AttackRuns.Immune(sq.EncounterEntityGUID, meGuid)) rest.Add(targets[i]);
                    }
                    if (!Scan(__instance, rest, shootingStartTime, obstacles, ref targetingRange, ref hitEstimatedTime, ref targetPredictedPosition, ref lineOfSightIndex, ref __result))
                        __result = null; // nothing else in reach: no shot
                    return false;
                }
                catch (System.Exception e)
                {
                    Plugin.Log.LogWarning("FlakCover: " + e.Message);
                    return true;
                }
            }
        }

        /// <summary>The game's own target scan over this list; true (and the outputs set) if it found one.</summary>
        private static bool Scan(BattleSimulationModule_Weapon w, List<IBattleSimulationTarget> list, double shootingStartTime, List<EncounterObstacleDefinition> obstacles,
                                 ref EncounterTargetingRangeDefinition targetingRange, ref double hitEstimatedTime, ref Vector3 targetPredictedPosition,
                                 ref int lineOfSightIndex, ref IBattleSimulationTarget result)
        {
            if (list.Count == 0) return false;
            var args = new object[] { new ReadOnlyCollection<IBattleSimulationTarget>(list), shootingStartTime, obstacles, null, 0.0, Vector3.zero, -1 };
            IBattleSimulationTarget found;
            reentry = true;
            try { found = (IBattleSimulationTarget)scanMethod.Invoke(w, args); }
            finally { reentry = false; }
            if (found == null) return false;
            result = found;
            targetingRange = (EncounterTargetingRangeDefinition)args[3];
            hitEstimatedTime = (double)args[4];
            targetPredictedPosition = (Vector3)args[5];
            lineOfSightIndex = (int)args[6];
            return true;
        }

        [HarmonyPatch(typeof(BattleSimulationModule_Weapon), "StartShootingPreparation")]
        private static class CountShots
        {
            private static void Postfix(BattleSimulationModule_Weapon __instance, IBattleSimulationTarget target)
            {
                if (!TurnGate.Enabled || !IsFlak(__instance) || target == null) return;
                var s = target as BattleSimulationSalvo_Target;
                if (s == null) squadrons++;
                else if (AimedAt(s, Deeds.ShipOfModule(__instance))) own++;
                else others++;
            }
        }

        [HarmonyPatch(typeof(BattleSimulation), nameof(BattleSimulation.LastPhaseStart))]
        private static class BattleEnd
        {
            private static void Prefix(BattleSimulation __instance) { LogTurn(__instance.CurrentPhaseIndex - 1); }
        }

        /// <summary>Logged when a battle turn has been computed (and at the battle's end).</summary>
        internal static void LogTurn(int phase)
        {
            if (own + others + squadrons == 0) return;
            Plugin.Log.LogInfo(Phase0Logging.Stamp() + " FLAK battle turn " + phase + ": " + (own + others + squadrons) + " shot(s): " + own +
                               " at missiles/pods aimed at the flak ship, " + others + " at ones aimed at other ships, " + squadrons + " at squadrons");
            own = others = squadrons = 0;
        }
    }
}
