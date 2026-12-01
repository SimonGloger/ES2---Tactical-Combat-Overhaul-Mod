using Amplitude;
using HarmonyLib;

namespace TacticalCombat
{
    /// <summary>
    /// Battle experience: the group's earned experience (kill rewards) is multiplied once the battle's end status is
    /// known, before the game splits it among the ships (BattleFinalization). A win (only one side left) gives
    /// WinMultiplier; a draw (both sides still alive) gives half of that. A destroyed side has no ships to level.
    /// Applies to every battle, manual or auto-resolved.
    /// </summary>
    [HarmonyPatch(typeof(BattleSimulation), "ComputeEndBattleStatus")]
    internal static class BattleXp
    {
        internal const float WinMultiplier = 3f;
        internal const float DrawFactor = 0.5f; // of a win

        private static readonly StaticString Earned = "EarnedExperience";

        private static void Postfix(BattleSimulation __instance)
        {
            try
            {
                var groups = __instance.Groups;
                if (groups == null) return;
                int alive = 0;
                foreach (var g in groups)
                    if (g != null && (g.Role == EncounterGroupRole.Attacker || g.Role == EncounterGroupRole.Defender) && g.Status == EncounterEntityStatus.Alive) alive++;
                bool draw = alive >= 2;
                float factor = draw ? WinMultiplier * DrawFactor : WinMultiplier;
                foreach (var g in groups)
                {
                    if (g == null || (g.Role != EncounterGroupRole.Attacker && g.Role != EncounterGroupRole.Defender)) continue;
                    float xp = g.GetPropertyValue(Earned);
                    g.SetPropertyBaseValue(Earned, xp * factor, __instance);
                    Plugin.Log.LogInfo("XP group " + g.Role + (g.Status == EncounterEntityStatus.Alive ? " (alive)" : " (destroyed)") + ": " +
                                       xp.ToString("0") + " -> " + (xp * factor).ToString("0") + (draw ? " (draw x" : " (x") + factor.ToString("0.0") + ")");
                }
            }
            catch (System.Exception e) { Plugin.Log.LogWarning("BattleXp: " + e.Message); }
        }
    }
}
