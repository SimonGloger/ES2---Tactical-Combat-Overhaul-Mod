using System.Collections.Generic;
using System.Xml;
using Amplitude;
using HarmonyLib;
using UnityEngine;

namespace TacticalCombat
{
    /// <summary>
    /// Vanilla shield recharge ("Shields recharged each Phase", on the ship or on its flotilla):
    ///  - Every battle turn. Vanilla recharges at the end of the battle phases that carry the GroupPhase1..3
    ///    descriptors, which PhaseSetup puts on only 3 of the N battle turns. The recharge is taken out of that
    ///    end-of-phase action (BattleActionDefinitions.xml) and done here at the end of every battle turn instead:
    ///    shield + ShieldReloadPerPhase, at most the maximum (the vanilla formula; the battle plan's +500 counts too).
    ///  - Two slots: the modules below take a slot and its twin. The twin slot must stay empty, or the module is
    ///    inactive (Capacity), and they count 2 towards capacity (AiModules.NeedsTwin; AI designs get the twin emptied).
    /// </summary>
    internal static class ShieldRecharge
    {
        internal static readonly string[] Modules =
        {
            "ModuleSupportShieldReload1Strategic4", "ModuleSupportShieldReload2Strategic6",       // flotilla
            "ModuleDefenseShield4Strategic6", "ModuleDefenseShield5Strategic6", "ModuleDefenseShieldDeeds01", // the ship
        };

        internal static bool IsModule(string name) { return name != null && System.Array.IndexOf(Modules, name) >= 0; }

        private const string VanillaEffect = "Ship_ReloadShieldAfterPhase";
        private static readonly StaticString Shield = "Shield", MaxShield = "MaximumShield", Reload = "ShieldReloadPerPhase", Health = "Health";

        internal const string ShipText = "Shields recharged each battle turn. Takes a slot and its twin (the twin must stay empty)";
        internal const string FlotillaText = "Shields recharged each battle turn on Flotilla. Takes a slot and its twin (the twin must stay empty)";

        /// <summary>Per recharge: x0.3 (10 recharges in a 10-turn battle is about the 3 of vanilla).</summary>
        internal const float Factor = 0.3f;

        internal static bool ScaledFiles(string file)
        {
            return file == "SimulationDescriptors[ModuleDefense].xml" || file == "SimulationDescriptors[ModuleSupport].xml" || file == "SimulationDescriptors[Encounter].xml";
        }

        /// <summary>Every plain recharge value (modules, the battle plan) x Factor; formulas and Force modifiers are left alone.</summary>
        internal static void ScaleData(XmlDocument doc, string file)
        {
            int n = 0;
            foreach (XmlElement m in doc.GetElementsByTagName("Modifier"))
            {
                string p = m.GetAttribute("TargetProperty");
                if ((p == Reload.ToString() || p == "FlotillaShieldReloadPerPhaseVar") && m.GetAttribute("Operation") == "Addition") n += WeaponCadence.Scale(m, Factor);
            }
            Plugin.Log.LogInfo("ShieldRecharge: " + file + ": " + n + " recharge value(s) x" + Factor);
        }

        /// <summary>BattleActionDefinitions.xml: the end-of-phase action no longer recharges shields.</summary>
        internal static int StripVanilla(XmlDocument doc)
        {
            var drop = new List<XmlNode>();
            foreach (XmlElement e in doc.GetElementsByTagName("BattleEffectReference"))
                if (e.GetAttribute("Name") == VanillaEffect) drop.Add(e);
            foreach (var n in drop) n.ParentNode.RemoveChild(n);
            if (drop.Count > 0) Plugin.Log.LogInfo("ShieldRecharge: " + drop.Count + " vanilla end-of-phase shield recharge(s) removed; shields recharge at the end of every battle turn");
            return drop.Count;
        }

        private static int loggedPhase = -1;
        private static int count;
        private static float total;

        [HarmonyPatch(typeof(BattleSimulationShip), nameof(BattleSimulationShip.PhaseEnd))]
        private static class AtPhaseEnd
        {
            private static void Postfix(BattleSimulationShip __instance, BattleSimulation simulation)
            {
                try
                {
                    if (simulation == null || !simulation.IsBattlePhase || __instance == null) return;
                    if (__instance.GetPropertyValue(Health) <= 0f) return;
                    float reload = __instance.GetPropertyValue(Reload);
                    if (reload <= 0f) return;
                    float cur = __instance.GetPropertyValue(Shield), max = __instance.GetPropertyValue(MaxShield);
                    float next = Mathf.Min(cur + reload, max);
                    if (next <= cur) return;
                    __instance.SetPropertyBaseValue(Shield, next, simulation);
                    int phase = simulation.CurrentPhaseIndex;
                    if (phase != loggedPhase) { loggedPhase = phase; count = 0; total = 0f; }
                    count++;
                    total += next - cur;
                    Plugin.Log.LogInfo(Phase0Logging.Stamp() + " SHIELD RECHARGE battle ship " + (ulong)__instance.EncounterEntityGUID + " +" + (next - cur).ToString("0") +
                                       " (" + reload.ToString("0") + " per turn), now " + next.ToString("0") + " / " + max.ToString("0") + "; turn " + phase + ": " + count + " ship(s), " + total.ToString("0") + " in all");
                }
                catch (System.Exception e) { Plugin.Log.LogWarning("ShieldRecharge: " + e.Message); }
            }
        }
    }
}
