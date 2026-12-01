using System.Collections.Generic;
using System.Xml;
using HarmonyLib;

namespace TacticalCombat
{
    /// <summary>
    /// The citadel's battery (CitadelWeaponAOENuke1: hits every ship of the struck flotilla in the core, like the Blast
    /// Effect Battery in vanilla). Vanilla: 2000 damage every 45.5 s (40 s cooldown), once per vanilla 40 s phase.
    /// With the mod's battle turns it would fire every third turn or so; now it fires once in every battle turn, at
    /// 0.3x damage (600; 10 shots in a 10-turn battle is about the vanilla 3 shots' total).
    /// Data (SimulationDescriptors[BasicModuleWeapon_DLC2].xml): damage x0.3, cooldown 5 s so it is ready at the start
    /// of every turn; this class lets it start at most one shot per battle turn.
    /// </summary>
    internal static class CitadelBattery
    {
        internal const string File = "SimulationDescriptors[BasicModuleWeapon_DLC2].xml";
        internal const float DamageFactor = 0.3f;
        private const string WeaponDescriptor = "CitadelWeaponAOENuke1", ClassDescriptor = "ClassCitadelWeaponAOE";
        private const string Cooldown = "5";

        private static readonly Dictionary<BattleSimulationCitadelModule_Weapon, int> lastShotPhase = new Dictionary<BattleSimulationCitadelModule_Weapon, int>();

        internal static void Rewrite(XmlDocument doc)
        {
            int n = 0;
            foreach (XmlElement d in doc.GetElementsByTagName("SimulationDescriptor"))
            {
                string name = d.GetAttribute("Name");
                foreach (XmlNode c in d.ChildNodes)
                {
                    var m = c as XmlElement;
                    if (m == null || m.Name != "Modifier") continue;
                    string p = m.GetAttribute("TargetProperty");
                    float v;
                    if (name == WeaponDescriptor && p == "Damage" && float.TryParse(m.GetAttribute("Value"), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out v))
                    { m.SetAttribute("Value", (v * DamageFactor).ToString("0.##", System.Globalization.CultureInfo.InvariantCulture)); n++; }
                    else if (name == ClassDescriptor && p == "Cooldown") { m.SetAttribute("Value", Cooldown); n++; }
                }
            }
            Plugin.Log.LogInfo("CitadelBattery: " + n + " value(s) rewritten (damage x" + DamageFactor + ", cooldown " + Cooldown + " s, one shot per battle turn)");
        }

        internal static void Clear() { lastShotPhase.Clear(); }

        [HarmonyPatch(typeof(BattleSimulationCitadelModule_Weapon), "CanAttack")]
        private static class OncePerTurn
        {
            private static void Postfix(BattleSimulationCitadelModule_Weapon __instance, ref bool __result)
            {
                try
                {
                    if (!__result) return;
                    var sim = __instance.BattleSimulationEventController as BattleSimulation;
                    int last;
                    if (sim != null && lastShotPhase.TryGetValue(__instance, out last) && last == sim.CurrentPhaseIndex) __result = false;
                }
                catch { }
            }
        }

        [HarmonyPatch(typeof(BattleSimulationCitadelModule_Weapon), "StartShootingPreparation")]
        private static class Shot
        {
            private static void Postfix(BattleSimulationCitadelModule_Weapon __instance, BattleSimulation simulation)
            {
                try
                {
                    if (simulation == null) return;
                    if (lastShotPhase.Count > 200) lastShotPhase.Clear();
                    lastShotPhase[__instance] = simulation.CurrentPhaseIndex;
                    Plugin.Log.LogInfo(Phase0Logging.Stamp() + " CITADEL battery fires in battle turn " + simulation.CurrentPhaseIndex);
                }
                catch { }
            }
        }
    }
}
