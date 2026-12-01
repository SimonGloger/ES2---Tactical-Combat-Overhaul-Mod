using System.Collections.Generic;
using HarmonyLib;

namespace TacticalCombat
{
    /// <summary>
    /// Curiosities can reward a battle card (DroppableReferencePlay). When that card cannot be found in the game's
    /// battle card database, "does the empire already have it?" asks about nothing and says no, the card is picked,
    /// and building the reward then throws (CuriosityEffectInfo_Play: NullReferenceException). The exploring fleet's
    /// action never finishes, the exception repeats every frame, and the turn cannot end. Such a card is now never
    /// picked (the curiosity gives another reward from its list, or its fallback); its name is logged once.
    /// </summary>
    internal static class CuriosityPlayGuard
    {
        private static readonly HashSet<string> reported = new HashSet<string>();

        [HarmonyPatch]
        private static class Pick
        {
            // the explicit interface method; patched only if it is found (a missing target must not stop the other patches)
            private static System.Reflection.MethodBase Target()
            {
                foreach (var m in typeof(DroppableReferencePlay).GetMethods(System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic))
                    if (m.Name.EndsWith("CanBePicked")) return m;
                return null;
            }

            private static bool Prepare() { return Target() != null; }

            private static System.Reflection.MethodBase TargetMethod() { return Target(); }

            private static bool Prefix(DroppableReferencePlay __instance, ref bool __result)
            {
                if (__instance.EncounterPlayDefinition != null) return true;
                Report(__instance);
                __result = false;
                return false;
            }
        }

        private static void Report(DroppableReferencePlay play)
        {
            string name = play.Name.ToString();
            if (!reported.Add(name)) return;
            int count = 0;
            try { var db = Amplitude.Unity.Framework.Databases.GetDatabase<EncounterPlayDefinition>(); if (db != null) foreach (var p in db) count++; } catch { }
            Plugin.Log.LogWarning("CuriosityPlayGuard: battle card '" + name + "' from a curiosity reward list is not in the battle card database (" + count +
                                  " cards loaded); skipped so the exploration can finish");
        }
    }
}
