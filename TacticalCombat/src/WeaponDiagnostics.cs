using System.Collections.Generic;
using System.Reflection;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace TacticalCombat
{
    /// <summary>
    /// Debug: once per weapon and battle phase (2 s into the phase) logs what the server simulation sees for that
    /// weapon - its status, CanAttack, and for every enemy ship the distance, firing-arc index and range band.
    /// Plus once per phase the battle state (interrupted flag, group statuses). Config [Debug] WeaponDiagnostics.
    /// </summary>
    internal static class WeaponDiagnostics
    {
        private static ConfigEntry<bool> enabled;
        private static readonly HashSet<string> logged = new HashSet<string>();
        private static readonly AccessTools.FieldRef<BattleSimulationModule, BattleSimulationShipSection> sectionRef =
            AccessTools.FieldRefAccess<BattleSimulationModule, BattleSimulationShipSection>("section");
        private static readonly AccessTools.FieldRef<BattleSimulationModule, bool> ignitedRef =
            AccessTools.FieldRefAccess<BattleSimulationModule, bool>("ignited");
        private static readonly MethodInfo isTargetValid = AccessTools.Method(typeof(BattleSimulationModule_Weapon), "IsTargetValid");
        private static readonly MethodInfo bestRange = AccessTools.Method(typeof(BattleSimulationModule_Weapon), "GetBestRangeFromTargetDistance");

        internal static void Init(ConfigFile config)
        {
            enabled = config.Bind("Debug", "WeaponDiagnosticsLog", false,
                "Log, once per weapon and battle phase, why it can or cannot shoot (status, arcs, range bands).");
        }

        [HarmonyPatch(typeof(BattleSimulationModule_Weapon), nameof(BattleSimulationModule_Weapon.PhaseUpdate))]
        private static class Probe
        {
            private static void Postfix(BattleSimulationModule_Weapon __instance, BattleSimulation simulation)
            {
                if (enabled == null || !enabled.Value || simulation == null || !TurnGate.Enabled) return;
                try { Run(__instance, simulation); }
                catch (System.Exception e)
                {
                    if (logged.Add("error")) Plugin.Log.LogWarning("WeaponDiagnostics: " + e);
                }
            }
        }

        private static void Run(BattleSimulationModule_Weapon w, BattleSimulation sim)
        {
            if (sim.ServerEncounter == null || sim.CurrentPhaseDefinition == null || !sim.IsBattlePhase) return;
            if (sim.CurrentTime < sim.CurrentPhaseStartTime + 2.0) return;
            string enc = Phase0Logging.Key(sim.ServerEncounter);
            int phase = sim.CurrentPhaseIndex;
            if (logged.Add(enc + "/" + phase))
            {
                var sb = new System.Text.StringBuilder();
                sb.Append("WDIAG phase ").Append(phase).Append(" t=").Append(sim.CurrentTime.ToString("0.0"))
                  .Append(" interrupted=").Append(sim.BattleHasToBeInterrupted).Append(" groups:");
                if (sim.Groups != null)
                    foreach (var g in sim.Groups) if (g != null) sb.Append(' ').Append(g.Role).Append('=').Append(g.Status);
                Plugin.Log.LogInfo(sb.ToString());
            }
            ulong guid = w.EncounterEntityGUID;
            if (!logged.Add(enc + "/" + phase + "/" + guid)) return;

            var section = sectionRef(w);
            var ship = section != null ? section.Ship : null;
            Vector3 pos = w.Position;
            Quaternion rot = w.Rotation;
            var line = new System.Text.StringBuilder();
            line.Append("  weapon ").Append(guid).Append(' ')
                .Append(w.WeaponModuleDefinition != null ? w.WeaponModuleDefinition.Name.ToString() : "?")
                .Append(" ship ").Append(ship != null ? ((ulong)ship.EncounterEntityGUID).ToString() + "/" + ship.Status : "?")
                .Append(" ignited=").Append(ignitedRef(w))
                .Append(" status=").Append(w.CurrentStatus)
                .Append(w.CurrentStatus != BattleSimulationModule_Weapon.WeaponStatus.Ready ? " until " + w.CurrentStatusEndTime.ToString("0.0") : "")
                .Append(" canAttack=").Append(w.GetPropertyValue(SimulationProperties.EncounterModule_Weapon.CanAttack))
                .Append(" pos=(").Append(pos.x.ToString("0")).Append(',').Append(pos.z.ToString("0")).Append(") yaw=")
                .Append(rot.eulerAngles.y.ToString("0"));
            if (ship != null)
                line.Append(" shipPos=(").Append(ship.Position.x.ToString("0")).Append(',').Append(ship.Position.z.ToString("0")).Append(')');
            var pri = WeaponTargeting.Priorities(guid);
            if (pri.Count > 0) line.Append(" priorities=").Append(string.Join(",", pri.ConvertAll(x => x.ToString()).ToArray()));

            if (sim.Targets != null)
            {
                foreach (var t in sim.Targets)
                {
                    var e = t as BattleSimulationShip;
                    if (e == null || t.GroupEncounterGUID == w.GroupEncounterGUID) continue;
                    Vector3 v = t.Position - pos;
                    v.y = 0f;
                    int los = w.SlotDefinition != null ? w.SlotDefinition.GetAppropriateLineOfSightIndex(rot, v) : -2;
                    object[] args = { v.magnitude, 0f };
                    var range = bestRange != null ? bestRange.Invoke(w, args) as EncounterTargetingRangeDefinition : null;
                    bool valid = isTargetValid != null && (bool)isTargetValid.Invoke(w, new object[] { t });
                    line.Append("\n    -> ship ").Append((ulong)e.EncounterEntityGUID).Append(" status=").Append(t.Status)
                        .Append(" valid=").Append(valid)
                        .Append(" d=").Append(v.magnitude.ToString("0"))
                        .Append(" bearing=").Append(Bearing(rot, v).ToString("0"))
                        .Append(" arc=").Append(los)
                        .Append(" band=").Append(range != null ? range.Name.ToString() : "none");
                }
            }
            Plugin.Log.LogInfo(line.ToString());
        }

        private static float Bearing(Quaternion rot, Vector3 v)
        {
            Vector3 f = rot * Vector3.forward;
            float a = Mathf.Atan2(v.x, v.z) - Mathf.Atan2(f.x, f.z);
            return Mathf.DeltaAngle(0f, a * Mathf.Rad2Deg);
        }

        internal static void Clear() { logged.Clear(); }
    }
}
