using System.Collections.Generic;
using System.Reflection;
using System.Xml;
using Amplitude;
using HarmonyLib;
using UnityEngine;

namespace TacticalCombat
{
    /// <summary>
    /// Blast Effect Battery (vanilla ModuleWeaponAOENuke1, Vaulters) reworked for 3D battles:
    ///  - It is fired at a ship (its priorities work as for any weapon; flak can shoot it down), not at a flotilla.
    ///  - On impact it deals its damage (vanilla 300, times the module's size modifiers) to the core of EVERY ship
    ///    within BlastRadius of the struck ship, own ships included. Defences are ignored, as in vanilla.
    ///  - In tactical battles it fires at most every other battle turn (5 shots in a 10-turn battle).
    /// Data: the module's target type Flotilla becomes Ship (ModuleDefinitions[DLC1].xml); the vanilla hit action
    /// only acts on flotilla targets, so it no longer deals damage and this class applies it instead.
    /// </summary>
    internal static class Blast
    {
        internal const float BlastRadius = 100f;
        internal const int TurnsBetweenShots = 2;
        internal const string ModuleName = "ModuleWeaponAOENuke1";

        private static readonly StaticString Health = "Health", EffectiveDamage = "EffectiveDamage";
        private static readonly StaticString[] SizeModifier =
            { "DamageAgainstSmallShipsModifier", "DamageAgainstMediumShipsModifier", "DamageAgainstLargeShipsModifier" };

        private static readonly Dictionary<ulong, int> lastShotPhase = new Dictionary<ulong, int>(); // weapon module -> phase index

        internal static void Clear() { lastShotPhase.Clear(); }

        internal static bool IsBlast(BattleSimulationModule_Weapon w)
        {
            var d = w != null ? w.WeaponModuleDefinition : null;
            return d != null && d.Type == WeaponType.AOE;
        }

        // ------------------------------------------------------------------ data

        /// <summary>ModuleDefinitions[DLC1].xml: the battery targets ships instead of flotillas.</summary>
        internal static int RewriteModule(XmlDocument doc)
        {
            int n = 0;
            foreach (XmlElement m in doc.GetElementsByTagName("WeaponModule"))
            {
                if (m.GetAttribute("Name") != ModuleName) continue;
                foreach (XmlNode c in m.ChildNodes)
                {
                    var e = c as XmlElement;
                    if (e == null || e.Name != "TargetSortingCriterion" || e.GetAttribute("Name") != "Type") continue;
                    foreach (XmlNode s in e.ChildNodes)
                    {
                        var sm = s as XmlElement;
                        if (sm != null && sm.GetAttribute("Name") == "Flotilla") { sm.SetAttribute("Name", "Ship"); n++; }
                    }
                }
            }
            if (n > 0) Plugin.Log.LogInfo("Blast: Blast Effect Battery now targets ships (blast radius " + BlastRadius + ", every " + TurnsBetweenShots + " battle turns)");
            return n;
        }

        internal const string TagText = "Blast: hits every ship within 100 of the struck ship, own ships included. Fires every other battle turn";

        // ------------------------------------------------------------------ fire rate (tactical battles)

        [HarmonyPatch(typeof(BattleSimulationModule_Weapon), nameof(BattleSimulationModule_Weapon.PhaseUpdate))]
        private static class Cooldown
        {
            private static bool Prefix(BattleSimulationModule_Weapon __instance, BattleSimulation simulation)
            {
                try
                {
                    if (!IsBlast(__instance) || !SquadronControl.IsTactical(simulation)) return true;
                    int last;
                    return !lastShotPhase.TryGetValue((ulong)__instance.EncounterEntityGUID, out last) ||
                           simulation.CurrentPhaseIndex - last >= TurnsBetweenShots;
                }
                catch { return true; }
            }
        }

        [HarmonyPatch(typeof(BattleSimulationModule_Weapon), "StartShootingPreparation")]
        private static class Fired
        {
            private static void Postfix(BattleSimulationModule_Weapon __instance, BattleSimulation simulation)
            {
                try
                {
                    if (!IsBlast(__instance) || simulation == null) return;
                    lastShotPhase[(ulong)__instance.EncounterEntityGUID] = simulation.CurrentPhaseIndex;
                    Plugin.Log.LogInfo(Phase0Logging.Stamp() + " BLAST ship " + Guid(Deeds.ShipOfModule(__instance)) + " fires its Blast Effect Battery (phase " +
                                       simulation.CurrentPhaseIndex + ")");
                }
                catch { }
            }
        }

        // ------------------------------------------------------------------ impact

        [HarmonyPatch]
        private static class Impact
        {
            private static MethodBase TargetMethod() { return AccessTools.Method(typeof(BattleSimulation), nameof(BattleSimulation.RaiseBattleSimulationEvent)); }

            private static void Postfix(BattleSimulation __instance, EncounterEventType eventType, IBattleSimulationEntity initiator, IBattleSimulationEntity target)
            {
                if (eventType != EncounterEventType.Attack_HitTarget) return;
                var salvo = initiator as BattleSimulationSalvo;
                if (salvo == null || !IsBlast(salvo.Launcher)) return;
                try { Explode(__instance, salvo, Deeds.ShipOfEntity(target ?? salvo.SubTarget)); }
                catch (System.Exception e) { Plugin.Log.LogWarning("Blast: " + e.Message); }
            }
        }

        private static void Explode(BattleSimulation sim, BattleSimulationSalvo salvo, BattleSimulationShip struck)
        {
            if (struck == null || sim.Groups == null) return;
            var launcher = salvo.Launcher;
            var attacker = Deeds.ShipOfModule(launcher);
            float dmg = salvo.GetPropertyValue(EffectiveDamage);
            if (dmg <= 0f) dmg = launcher.GetPropertyValue("Damage");
            Vector3 centre = struck.GetPositionAtTime(sim.CurrentTime); // the mod's pose at the hit (not the Position field)
            int hit = 0;
            var sb = new System.Text.StringBuilder();
            foreach (var g in sim.Groups)
            {
                if (g == null || g.Flotillas == null) continue;
                foreach (var f in g.Flotillas)
                {
                    if (f == null || f.Ships == null) continue;
                    foreach (var s in f.Ships)
                    {
                        if (s == null || s.Status != EncounterEntityStatus.Alive) continue;
                        float d = Vector3.Distance(s.GetPositionAtTime(sim.CurrentTime), centre);
                        if (s != struck && d > BlastRadius) continue;
                        int size = Mathf.Min(SquadronControl.SizeClass(s), 2);
                        float mod = launcher.GetPropertyValue(SizeModifier[size]);
                        if (mod <= 0f) mod = 1f;
                        float applied = Damage(s, dmg * mod, sim);
                        if (applied <= 0f) continue;
                        Deeds.CreditHit(s, attacker, WeaponType.AOE);
                        hit++;
                        sb.Append(" ship ").Append(Guid(s)).Append(s.GroupEncounterGUID == salvo.GroupEncounterGUID ? " (own)" : "")
                          .Append(" at ").Append(d.ToString("0")).Append(": ").Append(applied.ToString("0")).Append(';');
                    }
                }
            }
            Plugin.Log.LogInfo(Phase0Logging.Stamp() + " BLAST from ship " + Guid(attacker) + " struck ship " + Guid(struck) + ", " + hit + " ship(s) hit:" + sb);
        }

        /// <summary>Core section health, as vanilla's AOE did (defences ignored). Returns the damage dealt.</summary>
        private static float Damage(BattleSimulationShip ship, float amount, BattleSimulation sim)
        {
            if (ship.Sections == null || amount <= 0f) return 0f;
            foreach (var sec in ship.Sections)
            {
                if (sec == null || sec.Status != EncounterEntityStatus.Alive || sec.SimulationObject == null) continue;
                if (!sec.SimulationObject.Tags.Contains("ClassSectionCore")) continue;
                float cur = sec.GetPropertyValue(Health);
                float to = Mathf.Max(0f, cur - amount);
                sec.SetPropertyBaseValue(Health, to, sim);
                return cur - to;
            }
            return 0f;
        }

        private static string Guid(BattleSimulationShip s) { return s != null ? ((ulong)s.EncounterEntityGUID).ToString() : "?"; }
    }
}
