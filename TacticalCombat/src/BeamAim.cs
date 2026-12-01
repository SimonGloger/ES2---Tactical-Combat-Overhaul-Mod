using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;

namespace TacticalCombat
{
    /// <summary>
    /// Battle visuals: beams are drawn toward their target. The game draws a beam straight out of the gun barrel (only
    /// its length reaches the target), so when the turret model can't turn far enough (targets above or below in the
    /// 3D battlespace, the mod's wider firing arcs, half-size guns on cloned mounts) the beam passes beside the ship it
    /// hits. In GalaxyModuleTurretThreeAxis.CreateParticle the "beam or missile: barrel direction" test is made false
    /// for beams, so they take the projectiles' branch: from the muzzle to the shot's impact point. Missiles and the
    /// beam's length and duration are unchanged.
    /// </summary>
    [HarmonyPatch(typeof(GalaxyModuleTurretThreeAxis), "CreateParticle")]
    internal static class BeamAim
    {
        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            MethodInfo getType = AccessTools.PropertyGetter(typeof(GalaxyWeaponDefinition), nameof(GalaxyWeaponDefinition.WeaponType));
            var list = new List<CodeInstruction>(instructions);
            bool done = false;
            for (int i = 0; i + 1 < list.Count && !done; i++)
            {
                if (!list[i].Calls(getType)) continue;
                var next = list[i + 1];
                if (next.opcode == OpCodes.Ldc_I4_2 || (next.opcode == OpCodes.Ldc_I4_S && System.Convert.ToInt32(next.operand) == 2) ||
                    (next.opcode == OpCodes.Ldc_I4 && System.Convert.ToInt32(next.operand) == 2))
                {
                    // the first comparison with Beam (2) is the barrel-direction test: compare with a type that doesn't exist
                    list[i + 1] = new CodeInstruction(OpCodes.Ldc_I4, 99) { labels = next.labels, blocks = next.blocks };
                    done = true;
                }
            }
            Plugin.Log.LogInfo(done ? "BeamAim: beams are drawn toward their target" : "BeamAim: beam direction test not found, beams keep the barrel direction");
            return list;
        }
    }
}
