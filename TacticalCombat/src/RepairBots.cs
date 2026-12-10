using System.Collections.Generic;
using System.Globalization;
using System.Xml;
using Amplitude;
using UnityEngine;

namespace TacticalCombat
{
    /// <summary>
    /// Repair Bots (see _Modding/NewModules.md): a copy of every fighter hangar (same tiers, techs and costs), any
    /// role, one weapon slot like any hangar on medium and larger hulls; small hulls get the "(Small Hull)" copy,
    /// one per ship, taking a weapon slot and its twin (made by ShipModsXml.AddSmallHangars like every hangar). Fighter type and models, half a fighter's
    /// health and damage, the same damage against ships of every size, range 250 per battle turn.
    ///  - Ordered onto a friendly ship (the guard order): they orbit it at 30 and, once per battle turn, repair a
    ///    fighter's damage worth (twice their own damage): hull first (core section first), then the shield, then the
    ///    sector defences (health, then shield). At most 2 bots repair the same ship in a turn. No flak.
    ///  - Ordered onto an enemy ship: they attack it like bombers (the bombers' stance selector, so the game's bomber
    ///    attack runs; like every attack order they first fly into the target's envelope, SquadronControl).
    /// </summary>
    internal static class RepairBots
    {
        internal const string Prefix = "ModuleSquadronRepairBot";
        internal const string ClassName = "ModuleTacticalRepairBot";
        internal const string StatsName = "ModuleTacticalRepairBotStats";
        internal const float Range = 250f, OrbitRadius = 30f;
        internal const int MaxRepairersPerShip = 2;
        private static readonly string[] TierIcons = { "ModuleSupportRepair1", "ModuleSupportRepair1", "ModuleSupportRepair2Strategic1", "ModuleSupportRepair3Strategic5" };

        internal const string MaxTierTechnology = "TechnologyStageMilitary5"; // as the other tier-3 combat modules

        internal static bool IsBotName(string moduleName) { return moduleName != null && moduleName.StartsWith(Prefix); }

        internal static bool IsBot(SquadronModuleDefinition d) { return d != null && IsBotName(d.Name.ToString()); }

        internal static bool IsBot(BattleSimulationModule_Squadron sq) { return sq != null && IsBot(sq.SquadronModuleDefinition); }

        internal static bool IsBot(GalaxyEncounterModule_Squadron s)
        {
            var m = s != null && s.EncounterModule != null ? s.EncounterModule.Module : null;
            return m != null && m.Definition != null && IsBotName(m.Definition.Name.ToString());
        }

        private static string BotName(string fighter) { return fighter.Replace("ModuleSquadronFighter", Prefix); }

        private static int TierOf(string name)
        {
            foreach (char c in name.Replace(Prefix, "")) if (c >= '1' && c <= '3') return c - '0';
            return 1;
        }

        private static string Title(string botName)
        {
            bool small = botName.EndsWith(ShipModsXml.SmallSuffix);
            string core = small ? botName.Substring(0, botName.Length - ShipModsXml.SmallSuffix.Length) : botName;
            // like the game's hangars: Basic / Advanced, or the strategic resource the hangar costs
            int s = core.IndexOf("Strategic");
            string res = s >= 0 ? ShipModsXml.ResourceTitle(core.Substring(s)) : TierOf(core) >= 2 ? "Advanced" : "Basic";
            return res + " Repair Bots" + (core.Contains("Energy") ? " (Energy)" : "") + (small ? " (Small Hull)" : "");
        }

        // ------------------------------------------------------------------ data

        /// <summary>ModuleDefinitions files: a repair-bot copy of every fighter hangar. Call before AddSmallHangars.</summary>
        internal static int AddModules(XmlDocument doc)
        {
            var root = doc.DocumentElement;
            var existing = new HashSet<string>();
            var fighters = new List<XmlElement>();
            foreach (XmlNode n in root.ChildNodes)
            {
                var e = n as XmlElement;
                if (e == null) continue;
                string name = e.GetAttribute("Name");
                existing.Add(name);
                if (e.Name == "SquadronModule" && e.GetAttribute("Type") == "Fighter" && name.StartsWith("ModuleSquadronFighter") && !name.EndsWith(ShipModsXml.SmallSuffix))
                    fighters.Add(e);
            }
            int added = 0;
            foreach (var f in fighters)
            {
                string name = BotName(f.GetAttribute("Name"));
                if (existing.Contains(name)) continue;
                var c = (XmlElement)f.CloneNode(true);
                c.SetAttribute("Name", name);
                c.SetAttribute("Family", "RepairBot" + f.GetAttribute("Family"));
                var drop = new List<XmlNode>();
                XmlNode firstRef = null, lastPrereq = null;
                foreach (XmlNode n in c.ChildNodes)
                {
                    var e = n as XmlElement;
                    if (e == null) continue;
                    if (e.Name == "StanceSelectorReference") e.SetAttribute("Name", "BomberStanceSelector"); // attack runs on ships like bombers
                    if (e.Name == "InterpreterPrerequisite") drop.Add(e); // any role
                    else if (e.Name == "PathPrerequisite" && e.InnerText.Contains("ClassQuests")) drop.Add(e); // tier 3: a quest reward for fighters; bots get a tech below
                    else if (e.Name == "SimulationDescriptorReference" && e.GetAttribute("Name") == "ClassModuleMediumSupportAndCarrierShipOnly") drop.Add(e);
                    else if (e.Name == "SimulationDescriptorReference" && firstRef == null) firstRef = e;
                    else if (e.Name.EndsWith("Prerequisite")) lastPrereq = e;
                }
                foreach (var n in drop) c.RemoveChild(n);
                // no technology (the tier-3 fighters come from quests): the bots unlock with the last Military era
                bool hasTech = false;
                foreach (XmlNode n in c.ChildNodes) if (n.Name == "TechnologyPrerequisite") hasTech = true;
                if (!hasTech)
                {
                    var t = doc.CreateElement("TechnologyPrerequisite");
                    t.SetAttribute("Flags", "Edition");
                    t.InnerText = MaxTierTechnology;
                    XmlNode after = null;
                    foreach (XmlNode n in c.ChildNodes) if (n.Name == "Cost" || n.Name == "DownloadableContentPrerequisite") after = n;
                    if (after != null) c.InsertAfter(t, after); else c.PrependChild(t);
                }
                foreach (var refName in new[] { ClassName, StatsName })
                {
                    var r = doc.CreateElement("SimulationDescriptorReference");
                    r.SetAttribute("Name", refName);
                    if (firstRef != null) c.InsertBefore(r, firstRef); else c.AppendChild(r);
                }
                f.ParentNode.InsertAfter(c, f);
                added++;
            }
            return added;
        }

        /// <summary>After AddSmallHangars: the normal repair bots are not for small hulls (those get the "(Small Hull)" copy).</summary>
        internal static void NotOnSmallHulls(XmlDocument doc)
        {
            foreach (XmlNode n in doc.DocumentElement.ChildNodes)
            {
                var e = n as XmlElement;
                if (e == null || e.Name != "SquadronModule") continue;
                string name = e.GetAttribute("Name");
                if (!IsBotName(name) || name.EndsWith(ShipModsXml.SmallSuffix)) continue;
                bool has = false;
                foreach (XmlNode c in e.ChildNodes) if (c.Name == "PathPrerequisite" && c.InnerText == "ClassShip,ShipSizeSmall") has = true;
                if (has) continue;
                var p = doc.CreateElement("PathPrerequisite");
                p.SetAttribute("Flags", "Edition");
                p.SetAttribute("Inverted", "true");
                p.InnerText = "ClassShip,ShipSizeSmall";
                e.PrependChild(p);
            }
        }

        /// <summary>SimulationDescriptors[Module].xml: the class and the stats (half health and damage, equal against every ship size).</summary>
        internal static void AddDescriptors(XmlDocument doc)
        {
            var root = doc.DocumentElement;
            foreach (XmlElement x in doc.GetElementsByTagName("SimulationDescriptor"))
                if (x.GetAttribute("Name") == ClassName) return;
            var cls = doc.CreateElement("SimulationDescriptor");
            cls.SetAttribute("Name", ClassName);
            cls.SetAttribute("Type", ClassName);
            root.AppendChild(cls);
            var d = doc.CreateElement("SimulationDescriptor");
            d.SetAttribute("Name", StatsName);
            d.SetAttribute("Type", StatsName);
            Mod(doc, d, "MaximumHealth", "Percent", -0.5f);
            Mod(doc, d, "Damage", "Percent", -0.5f);
            Mod(doc, d, "DamageAgainstSmallShipsModifier", "Force", 1f);
            Mod(doc, d, "DamageAgainstMediumShipsModifier", "Force", 1f);
            Mod(doc, d, "DamageAgainstLargeShipsModifier", "Force", 1f);
            root.AppendChild(d);
        }

        private static void Mod(XmlDocument doc, XmlElement d, string prop, string op, float value)
        {
            var m = doc.CreateElement("Modifier");
            m.SetAttribute("TargetProperty", prop);
            m.SetAttribute("Operation", op);
            m.SetAttribute("Value", value.ToString(CultureInfo.InvariantCulture));
            d.AppendChild(m);
        }

        /// <summary>GuiElements[Modules].xml: a copy of each fighter hangar's element (and its small-hull copy) as Repair Bots.</summary>
        internal static void AddGuiElements(XmlDocument doc, string battlesDir)
        {
            var root = doc.DocumentElement;
            var byName = new Dictionary<string, XmlElement>();
            foreach (XmlNode n in root.ChildNodes)
            {
                var e = n as XmlElement;
                if (e != null && e.HasAttribute("Name")) byName[e.GetAttribute("Name")] = e;
            }
            foreach (var hangar in ShipModsXml.HangarNames(battlesDir))
            {
                if (!hangar.StartsWith("ModuleSquadronFighter")) continue;
                XmlElement src;
                if (!byName.TryGetValue(hangar, out src)) continue;
                foreach (var name in new[] { BotName(hangar), BotName(hangar) + ShipModsXml.SmallSuffix })
                {
                    if (byName.ContainsKey(name)) continue;
                    var e = (XmlElement)src.CloneNode(true);
                    e.SetAttribute("Name", name);
                    int tier = TierOf(BotName(hangar));
                    foreach (XmlNode n in e.ChildNodes)
                    {
                        if (n.Name == "Title") n.InnerText = Title(name);
                        else if (n.Name == "Description")
                            n.InnerText = "Repair bots: half a fighter's health and damage. Ordered onto a friendly ship they orbit it and repair a fighter's damage worth every battle turn " +
                                          "(hull, core first, then shields, then sector defences; at most 2 per ship). Ordered onto an enemy ship they attack it like bombers. " +
                                          (name.EndsWith(ShipModsXml.SmallSuffix) ? "Takes a weapon slot and its twin (the twin must stay empty); small hulls only, one per ship." : "Takes one weapon slot, like any hangar.");
                        else if (n.Name == "Icons")
                            foreach (XmlNode icon in n.ChildNodes)
                                if (icon is XmlElement) ((XmlElement)icon).SetAttribute("Path", "Bitmaps/Dynamic/Modules/" + TierIcons[Mathf.Clamp(tier, 0, 3)]);
                    }
                    src.ParentNode.InsertAfter(e, src);
                    byName[name] = e;
                }
            }
        }

        // ------------------------------------------------------------------ tech tree: no duplicate icons

        /// <summary>The "(Small Hull)" copies of hangars and repair bots unlock with their originals: not shown again on the tech.</summary>
        [HarmonyLib.HarmonyPatch(typeof(GuiTechnology2), "BuildListOfUnlockedGuiUnlocks")]
        private static class TechTree
        {
            private static void Postfix(GuiTechnology2 __instance)
            {
                if (__instance.TechnologyUnlocks == null) return;
                __instance.TechnologyUnlocks.RemoveAll(u =>
                {
                    string n = u != null ? u.Name : null;
                    return n != null && n.StartsWith("ModuleSquadron") && n.EndsWith(ShipModsXml.SmallSuffix);
                });
            }
        }

        // ------------------------------------------------------------------ battle: repairs

        private class Turn { public int Phase = -1; public int Count; }
        private static readonly Dictionary<ulong, int> healedPhase = new Dictionary<ulong, int>();   // bot -> phase it repaired in
        private static readonly Dictionary<ulong, Turn> repairers = new Dictionary<ulong, Turn>();     // ship -> bots repairing this turn
        private static readonly StaticString Health = "Health", MaxHealth = "MaximumHealth", Shield = "Shield", MaxShield = "MaximumShield", Damage = "Damage";

        internal static void ClearBattle() { healedPhase.Clear(); repairers.Clear(); }

        /// <summary>A bot guarding 'ship': once per battle turn, close to it, repair (at most 2 bots per ship and turn).</summary>
        internal static void Repair(BattleSimulationModule_Squadron bot, BattleSimulationEntity target, BattleSimulation sim)
        {
            var ship = target as BattleSimulationShip;
            if (bot == null || ship == null || ship.Status != EncounterEntityStatus.Alive) return;
            int phase = sim.CurrentPhaseIndex;
            ulong botGuid = bot.EncounterEntityGUID;
            int done;
            if (healedPhase.TryGetValue(botGuid, out done) && done == phase) return;
            if (Vector3.Distance(bot.Position, ship.Position) > OrbitRadius * 3f) return; // still on the way
            ulong shipGuid = ship.EncounterEntityGUID;
            Turn t;
            if (!repairers.TryGetValue(shipGuid, out t)) repairers[shipGuid] = t = new Turn();
            if (t.Phase != phase) { t.Phase = phase; t.Count = 0; }
            healedPhase[botGuid] = phase;
            if (t.Count >= MaxRepairersPerShip) return;
            t.Count++;

            float baseUnits = bot.GetPropertyValue(SimulationProperties.ShipModule_Squadron.BaseUnitsCount);
            float units = bot.GetPropertyValue(SimulationProperties.EncounterModule_Squadron.RemainingUnitsCount);
            float share = baseUnits > 0f && units > 0f ? Mathf.Clamp01(units / baseUnits) : 1f;
            float amount = 2f * bot.GetPropertyValue(Damage) * share; // a fighter's damage (bots have half)
            if (amount <= 0f) return;
            float left = amount;
            // hull: core section first, then the others
            if (ship.Sections != null)
            {
                foreach (var core in new[] { true, false })
                    foreach (var sec in ship.Sections)
                    {
                        if (left <= 0.5f) break;
                        if (sec == null || sec.Status != EncounterEntityStatus.Alive || sec.SimulationObject == null) continue;
                        if (sec.SimulationObject.Tags.Contains(TagNames.ClassSectionCore) != core) continue;
                        float max = sec.GetPropertyValue(MaxHealth), cur = sec.GetPropertyValue(Health);
                        float add = Mathf.Min(left, max - cur);
                        if (add > 0f) { sec.SetPropertyBaseValue(Health, cur + add, sim); left -= add; }
                    }
            }
            // shield
            if (left > 0.5f)
            {
                float max = ship.GetPropertyValue(MaxShield), cur = ship.GetPropertyValue(Shield);
                float add = Mathf.Min(left, max - cur);
                if (add > 0f) { ship.SetPropertyBaseValue(Shield, cur + add, sim); left -= add; }
            }
            // sector defences: health, then shield
            if (left > 0.5f) left -= SectorDefense.Refill(shipGuid, false, left);
            if (left > 0.5f) left -= SectorDefense.Refill(shipGuid, true, left);
            Plugin.Log.LogInfo(Phase0Logging.Stamp() + " REPAIRBOT " + botGuid + " repaired ship " + shipGuid + " for " + (amount - left).ToString("0") + " (of " + amount.ToString("0") + ")");
        }
    }
}
