using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;

namespace TacticalCombat
{
    /// <summary>
    /// Diagnostics: the game's own log records exceptions in the battle view's loading coroutines without a stack
    /// trace. This logs the full exception plus the ship, section, slot and module being built, then lets it through
    /// unchanged (no behaviour change).
    /// </summary>
    [HarmonyPatch]
    internal static class BattleViewDiag
    {
        private static IEnumerable<MethodBase> TargetMethods()
        {
            var sig3 = new[] { typeof(EncounterModule), typeof(GalaxyEncounterShipSection), typeof(IGalaxyEncounterEntityRepository) };
            var list = new List<MethodBase>
            {
                AccessTools.Method(typeof(GalaxyEncounterModule_Weapon), "Ignite", sig3),
                AccessTools.Method(typeof(GalaxyEncounterModule), "Ignite", sig3),
                AccessTools.Method(typeof(GalaxyEncounterModule_Squadron), "Ignite", sig3),
                AccessTools.Method(typeof(GalaxyEncounterShipSection), "Ignite"),
                AccessTools.Method(typeof(GalaxyEncounterShip), "Ignite"),
            };
            foreach (var m in list)
            {
                if (m == null) continue;
                var mn = AccessTools.EnumeratorMoveNext(m);
                if (mn != null) yield return mn;
            }
        }

        private static System.Exception Finalizer(System.Exception __exception, object __instance, MethodBase __originalMethod)
        {
            if (__exception == null) return null;
            try
            {
                var t = Traverse.Create(__instance);
                string what = __originalMethod.DeclaringType != null ? __originalMethod.DeclaringType.Name : "?";
                var detail = new System.Text.StringBuilder();
                var em = t.Field("encounterModule").GetValue<EncounterModule>();
                if (em != null)
                {
                    try { detail.Append(" module ").Append(em.ModuleDefinition != null ? em.ModuleDefinition.Name.ToString() : "null"); } catch { }
                    try { detail.Append(" slot ").Append(em.SlotDefinition != null ? em.SlotDefinition.Name.ToString() : "null"); } catch { }
                    try { detail.Append(" slave ").Append(em.IsSlaveModule); } catch { }
                    try { var s = em.Module != null && em.Module.Slot != null ? em.Module.Slot.SectionDefinition : null; detail.Append(" section ").Append(s != null ? s.Name.ToString() : "null"); } catch { }
                }
                var es = t.Field("encounterShip").GetValue<EncounterShip>();
                if (es != null)
                    try { detail.Append(" ship ").Append(es.Ship != null ? es.Ship.GUID.ToString() : "null").Append(" hull ").Append(es.Ship.ShipDesign.Hull.Name); } catch { }
                Plugin.Log.LogError("BATTLE VIEW exception in " + what + detail + ": " + __exception);
            }
            catch { }
            return __exception;
        }
    }
}
