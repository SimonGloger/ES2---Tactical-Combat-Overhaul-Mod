using System.Collections.Generic;
using System.Reflection;
using System.Text.RegularExpressions;
using Amplitude;
using Amplitude.Unity.Framework;
using HarmonyLib;

namespace TacticalCombat
{
    /// <summary>
    /// The pirate empire can only use designs it has unlocked (vanilla: the 20 attackers, by its faction trait at game
    /// creation). The mod's pirate fleets (PirateFleets) use role designs and escort variants, so:
    ///  - Unlock (server, every turn start, before the game posts its phantom garrison order): every design named by any
    ///    pirate fleet spawn or reinforcement that the pirate empire lacks is unlocked by order (as the game does for
    ///    minor factions). Orders are processed in sequence, so the garrison update that follows finds them. Also
    ///    covers saves made before the change.
    ///  - Safety net (client, phantom garrison update): a design still missing is replaced, for that update, by the
    ///    closest one the pirates have (the variant's base design, then the family's attacker of that size and
    ///    strength). Vanilla would bind a null design here and stop the game loading.
    /// </summary>
    internal static class PirateUnlocks
    {
        /// <summary>PiratesManager's explicit interface implementation (metadata name "IPiratesManagementService.X").</summary>
        private static MethodInfo Find(string name)
        {
            foreach (var m in typeof(PiratesManager).GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic))
                if (m.Name == name || m.Name.EndsWith("." + name)) return m;
            return null;
        }

        private static IEnumerable<string> SpawnDesigns()
        {
            var db = Databases.GetDatabase<PiratePowerLevelDefinition>();
            if (db == null) yield break;
            var seen = new HashSet<string>();
            foreach (var level in db)
            {
                if (level == null || level.FleetSpawns == null) continue;
                foreach (var spawn in level.FleetSpawns)
                {
                    if (spawn == null) continue;
                    if (spawn.ShipDesignReferences != null)
                        foreach (var r in spawn.ShipDesignReferences)
                            if (r != null && seen.Add(r.Name.ToString())) yield return r.Name.ToString();
                    if (spawn.Reinforcements != null)
                        foreach (var re in spawn.Reinforcements)
                            if (re != null && re.ShipDesignReferences != null)
                                foreach (var r in re.ShipDesignReferences)
                                    if (r != null && seen.Add(r.Name.ToString())) yield return r.Name.ToString();
                }
            }
        }

        [HarmonyPatch]
        private static class BeginTurn
        {
            private static bool Prepare() { bool ok = Find("ServerBeginTurn") != null; if (!ok) Plugin.Log.LogWarning("PirateUnlocks: ServerBeginTurn not found"); return ok; }
            private static MethodBase TargetMethod() { return Find("ServerBeginTurn"); }

            private static void Prefix(PiratesManager __instance, PlayerController serverPlayerController)
            {
                if (!HullRules.Enabled || serverPlayerController == null) return;
                try
                {
                    var empire = __instance.PirateEmpire;
                    if (empire == null) return;
                    var dod = empire.GetAgency<DepartmentOfDefense>();
                    var defs = Databases.GetDatabase<ShipDesignDefinition>();
                    if (dod == null || defs == null) return;
                    int n = 0;
                    foreach (var name in SpawnDesigns())
                    {
                        if (DepartmentOfDefense.GetShipDesignByDefinitionName(dod.AvailableShipDesigns, name) != null) continue;
                        ShipDesignDefinition def;
                        if (!defs.TryGetValue(name, out def)) continue;
                        serverPlayerController.PostOrder(new OrderUnlockShipDesign(empire.Index, name));
                        n++;
                    }
                    if (n > 0) Plugin.Log.LogInfo("PirateUnlocks: " + n + " pirate fleet design(s) unlocked for the pirate empire");
                }
                catch (System.Exception e) { Plugin.Log.LogWarning("PirateUnlocks: unlock: " + e); }
            }
        }

        private static readonly Regex Parts = new Regex("^MF(Pirates|Advanced|Insectoid|Primitive)(Small|Medium)[A-Za-z]*?(Weak|Avg|Strong)");

        [HarmonyPatch]
        private static class Garrison
        {
            private static bool Prepare() { bool ok = Find("ClientUpdatePiratePhantomGarrison") != null; if (!ok) Plugin.Log.LogWarning("PirateUnlocks: ClientUpdatePiratePhantomGarrison not found"); return ok; }
            private static MethodBase TargetMethod() { return Find("ClientUpdatePiratePhantomGarrison"); }

            private static void Prefix(PiratesManager __instance, ref Dictionary<StaticString, int> shipAmountsByName)
            {
                if (shipAmountsByName == null) return;
                try
                {
                    var empire = __instance.PirateEmpire;
                    var dod = empire != null ? empire.GetAgency<DepartmentOfDefense>() : null;
                    if (dod == null) return;
                    System.Func<string, bool> has = s => DepartmentOfDefense.GetShipDesignByDefinitionName(dod.AvailableShipDesigns, s) != null;
                    Dictionary<StaticString, int> fixedUp = null;
                    foreach (var kv in shipAmountsByName)
                    {
                        string name = kv.Key.ToString(), use = name;
                        if (!has(name))
                        {
                            use = null;
                            int v = name.IndexOf(AiDesigns.VariantInfix);
                            if (v <= 0) v = name.IndexOf(AiDesigns.PackInfix); // Pack Lead variants likewise
                            if (v > 0 && has(name.Substring(0, v))) use = name.Substring(0, v);
                            if (use == null)
                            {
                                var m = Parts.Match(name);
                                string attack = m.Success ? "MF" + m.Groups[1].Value + m.Groups[2].Value + "Attack" + m.Groups[3].Value : null;
                                if (attack != null && has(attack)) use = attack;
                            }
                            if (use == null) foreach (var d in dod.AvailableShipDesigns) { if (d != null && d.DefaultName != null) { use = d.DefaultName.ToString(); break; } }
                            if (use == null) continue;
                            Plugin.Log.LogWarning("PirateUnlocks: pirate design " + name + " not unlocked yet, " + use + " used for the phantom garrison");
                        }
                        if (fixedUp == null) fixedUp = new Dictionary<StaticString, int>();
                        StaticString key = use;
                        int c;
                        fixedUp.TryGetValue(key, out c);
                        fixedUp[key] = c + kv.Value;
                    }
                    if (fixedUp != null) shipAmountsByName = fixedUp;
                }
                catch (System.Exception e) { Plugin.Log.LogWarning("PirateUnlocks: garrison: " + e); }
            }
        }
    }
}
