using System.Collections.Generic;
using System.IO;
using System.Xml;

namespace TacticalCombat
{
    /// <summary>
    /// The mod's modules for computer-controlled ships (data rewrite at load, pure System.Xml).
    ///  - Sector defences by role, not on every sector (for the AI templates and the pirate / minor faction designs):
    ///      brawler (short-range attacker): bow, starboard, port: plating and shield; deck: shield
    ///      line ship (medium-range attacker): bow: plating and shield; starboard, port: shield
    ///      stand-off ship (long-range attacker): bow: plating and shield
    ///      back line (carrier, support): bow: shield
    ///      escort variant: bow and the two sides: shield
    ///      no weapons (explorer, colonizer, ...): none
    ///    The stern and the keel stay empty: ships keep those away from the enemy.
    ///  - Escort variants: every small pirate / minor faction design gets one copy per escort effect, its first support
    ///    module swapped for that escort module (aimed at the escorted ship): "...Escort&lt;Effect&gt;".
    ///  - Fleet lists (minor faction fleet compositions, pirate fleet spawns): where a list holds a medium ship and small
    ///    ships of the same faction, up to two of the small ships become escort variants that suit the medium ship
    ///    (energy or kinetic damage by its weapons, squadron damage for a carrier, then shield recharge).
    ///    EnemyEscorts attaches them to that ship when the battle starts.
    /// </summary>
    internal static class AiDesigns
    {
        internal enum Profile { None, Brawler, Line, StandOff, BackLine, Escort }

        private static readonly string[] Sectors = { "N", "E", "S", "W", "T", "B" };

        /// <summary>Which sector slots (sector letter + 1 plating / 2 shield) a profile fills.</summary>
        internal static bool Wants(Profile p, string sector, int kind)
        {
            switch (p)
            {
                case Profile.Brawler: return sector == "N" || sector == "E" || sector == "W" || (sector == "T" && kind == 2);
                case Profile.Line: return sector == "N" || ((sector == "E" || sector == "W") && kind == 2);
                case Profile.StandOff: return sector == "N";
                case Profile.BackLine: return sector == "N" && kind == 2;
                case Profile.Escort: return (sector == "N" || sector == "E" || sector == "W") && kind == 2;
                default: return false;
            }
        }

        internal static string SlotName(string sector, int kind)
        {
            string owner = sector == "T" || sector == "B" ? "CoreSection" : "Section" + sector;
            return owner + "." + HullRulesXml.SectorSlotPrefix + sector + kind;
        }

        /// <summary>Profile from the role and the weapons (counted or weighted by type).</summary>
        internal static Profile ProfileOf(string role, float kinetic, float laser, float longRange, bool squadrons)
        {
            role = role ?? "";
            if (role.Contains("Carrier") || squadrons && kinetic + laser + longRange <= 0f) return Profile.BackLine;
            if (role.Contains("Support")) return kinetic + laser + longRange > 0f ? Profile.BackLine : Profile.None;
            if (kinetic + laser + longRange <= 0f) return Profile.None;
            if (kinetic >= laser && kinetic >= longRange) return Profile.Brawler;
            if (laser >= longRange) return Profile.Line;
            return Profile.StandOff;
        }

        private static void Classify(string name, float w, ref float kinetic, ref float laser, ref float longRange, ref bool squadrons)
        {
            if (string.IsNullOrEmpty(name)) return;
            if (name.Contains("Squadron") || name.Contains("Fighter") || name.Contains("Bomber")) { squadrons = true; return; }
            if (name.Contains("Flak") || name.Contains("Flack")) return;
            if (name.Contains("Kinetic") || name.Contains("Railgun")) kinetic += w;
            else if (name.Contains("Laser")) laser += w;
            else if (name.Contains("Missile") || name.Contains("Beam")) longRange += w;
        }

        // ------------------------------------------------------------------ AI templates (ShipDesignTemplateDefinitions)

        /// <summary>Sector defence bindings for one template, by its role and weapon families.</summary>
        internal static int AddTemplateSectors(XmlDocument doc, XmlElement template, List<XmlElement> bindings)
        {
            float kinetic = 0f, laser = 0f, longRange = 0f;
            bool squadrons = false;
            foreach (var b in bindings)
                foreach (XmlNode n in b.ChildNodes)
                {
                    var m = n as XmlElement;
                    if (m == null || m.Name != "TemplateModule") continue;
                    float w;
                    if (!float.TryParse(m.GetAttribute("Weight"), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out w)) w = 1f;
                    Classify(m.GetAttribute("Family"), w, ref kinetic, ref laser, ref longRange, ref squadrons);
                }
            var p = ProfileOf(template.GetAttribute("ShipRole"), kinetic, laser, longRange, squadrons);
            int added = 0;
            foreach (var sector in Sectors)
                for (int k = 1; k <= 2; k++)
                {
                    if (!Wants(p, sector, k)) continue;
                    string slot = SlotName(sector, k);
                    bool exists = false;
                    foreach (var b in bindings) if (b.GetAttribute("SlotName") == slot) exists = true;
                    if (exists) continue;
                    var binding = doc.CreateElement("TemplateSlotBinding");
                    binding.SetAttribute("SlotName", slot);
                    var module = doc.CreateElement("TemplateModule");
                    module.SetAttribute("Family", k == 1 ? "HullPlatingBase" : "ShieldBase");
                    binding.AppendChild(module);
                    template.AppendChild(binding);
                    added++;
                }
            return added;
        }

        // ------------------------------------------------------------------ pirate and minor faction designs

        private static int StrengthOf(string design)
        {
            if (design.Contains("Weak")) return 1;
            if (design.Contains("Strong") || design.Contains("Metaplot")) return 3;
            return 2;
        }

        private static string EscortTierFor(string design)
        {
            // pirates spawn for free: the tier follows their strength; minor factions buy ships: no strategic cost
            if (!design.StartsWith("MFPirates")) return "0";
            int s = StrengthOf(design);
            return s >= 3 ? "2" : s == 2 ? "1" : "0";
        }

        private static readonly string[] VariantEffects = { "Energy", "Kinetic", "Accuracy", "Squadron", "ShieldRecharge", "HullRecharge" };
        internal const string VariantInfix = "Escort";

        internal static string VariantName(string design, string effect) { return design + VariantInfix + effect; }

        private static readonly string[] VariantLabels = { "Energy", "Kinetic", "Accuracy", "Squadron", "Shield Recharge", "Hull Recharge" };

        /// <summary>
        /// GuiElements[ShipDesigns].xml: names for the designs the mod adds (pirate / minor faction role designs and the
        /// escort variants), copied from the design they are made from: "Primitive Attacker Brute",
        /// "Primitive Attacker (Shield Recharge escort)". Without them the game shows the raw design name.
        /// </summary>
        internal static int AddDesignGui(XmlDocument doc, string battlesDir, System.Func<string, string> localize)
        {
            var root = doc.DocumentElement;
            var byName = new Dictionary<string, XmlElement>();
            foreach (XmlNode n in root.ChildNodes)
            {
                var e = n as XmlElement;
                if (e != null && e.HasAttribute("Name")) byName[e.GetAttribute("Name")] = e;
            }
            int added = 0;
            // the role designs
            var designs = new List<string>();
            try
            {
                foreach (var d in PirateFleets.Plan(battlesDir).Values)
                {
                    designs.Add(d.Name);
                    XmlElement src;
                    if (byName.ContainsKey(d.Name) || !byName.TryGetValue("MF" + d.Family + d.Size + "Attack" + d.Strength, out src)) continue;
                    byName[d.Name] = Copy(src, d.Name, Title(src, localize) + " " + d.Role);
                    added++;
                }
            }
            catch (System.Exception e) { Plugin.Log.LogWarning("AiDesigns: role design names not added: " + e.Message); }
            // the escort variants, of every small design in the minor faction file
            try
            {
                var dd = new XmlDocument();
                dd.Load(Path.Combine(battlesDir, "ShipDesignDefinitions[MinorFactions].xml"));
                foreach (XmlElement d in dd.GetElementsByTagName("ShipDesignDefinition")) designs.Add(d.GetAttribute("Name"));
            }
            catch (System.Exception e) { Plugin.Log.LogWarning("AiDesigns: escort variant names not added: " + e.Message); }
            foreach (var name in designs)
            {
                XmlElement src;
                if (!name.Contains("Small") || name.Contains(VariantInfix) || name.Contains(PackInfix) || !byName.TryGetValue(name, out src)) continue;
                string title = Title(src, localize);
                for (int i = 0; i < VariantEffects.Length; i++)
                {
                    string v = VariantName(name, VariantEffects[i]);
                    if (byName.ContainsKey(v)) continue;
                    byName[v] = Copy(src, v, title + " (" + VariantLabels[i] + " escort)");
                    added++;
                }
                if (!IsPirate(name)) continue;
                for (int i = 0; i < PackEffects.Length; i++)
                {
                    string v = PackVariantName(name, PackEffects[i]);
                    if (byName.ContainsKey(v)) continue;
                    byName[v] = Copy(src, v, title + " (" + PackLabels[i] + " Pack Lead)");
                    added++;
                }
            }
            return added;
        }

        private static string Title(XmlElement gui, System.Func<string, string> localize)
        {
            foreach (XmlNode n in gui.ChildNodes)
                if (n is XmlElement && n.Name == "Title")
                {
                    string t = n.InnerText.Trim();
                    if (t.StartsWith("%")) { string l = localize(t) ?? localize(t.Substring(1)); if (!string.IsNullOrEmpty(l)) return l; }
                    return t;
                }
            return gui.GetAttribute("Name");
        }

        private static XmlElement Copy(XmlElement src, string name, string title)
        {
            var c = (XmlElement)src.CloneNode(true);
            c.SetAttribute("Name", name);
            foreach (XmlNode n in c.ChildNodes)
                if (n is XmlElement && n.Name == "Title") n.InnerText = title;
            src.ParentNode.AppendChild(c);
            return c;
        }

        /// <summary>ShipDesignDefinitions[MinorFactions].xml: sector defences by role, and the escort variants.</summary>
        internal static void RewriteDesigns(XmlDocument doc, out int designs, out int variants)
        {
            designs = variants = 0;
            var root = doc.DocumentElement;
            var list = new List<XmlElement>();
            foreach (XmlNode n in root.ChildNodes)
                if (n is XmlElement && n.Name == "ShipDesignDefinition") list.Add((XmlElement)n);
            var existing = new HashSet<string>();
            foreach (var d in list) existing.Add(d.GetAttribute("Name"));
            foreach (var d in list)
            {
                string name = d.GetAttribute("Name");
                Sectorize(doc, d, null);
                designs++;
                if (!name.Contains("Small")) continue;
                // escort variants: the first support module becomes the escort module
                foreach (var effect in VariantEffects)
                {
                    string vName = VariantName(name, effect);
                    if (existing.Contains(vName)) continue;
                    var v = (XmlElement)d.CloneNode(true);
                    v.SetAttribute("Name", vName);
                    bool placed = false;
                    foreach (XmlNode n in v.ChildNodes)
                    {
                        var b = n as XmlElement;
                        if (b == null || b.Name != "SlotBinding") continue;
                        foreach (XmlNode m in b.ChildNodes)
                        {
                            var mr = m as XmlElement;
                            if (mr == null || mr.Name != "ModuleReference" || !mr.GetAttribute("Name").StartsWith("ModuleSupport")) continue;
                            mr.SetAttribute("Name", EscortXml.Prefix + effect + "AllyT" + EscortTierFor(name));
                            placed = true;
                            break;
                        }
                        if (placed) break;
                    }
                    if (!placed) continue;
                    Sectorize(doc, v, Profile.Escort);
                    d.ParentNode.InsertAfter(v, d);
                    existing.Add(vName);
                    variants++;
                }
                // Pack Lead variants (pirates only): the first support module becomes the Pack Lead module
                if (!IsPirate(name)) continue;
                foreach (var effect in PackEffects)
                {
                    string vName = PackVariantName(name, effect);
                    if (existing.Contains(vName)) continue;
                    var v = (XmlElement)d.CloneNode(true);
                    v.SetAttribute("Name", vName);
                    if (!SwapFirstSupport(v, EscortXml.Prefix + effect + EscortXml.PackTarget + "T" + EscortTierFor(name))) continue;
                    d.ParentNode.InsertAfter(v, d);
                    existing.Add(vName);
                    variants++;
                }
            }
        }

        private static bool SwapFirstSupport(XmlElement design, string module)
        {
            foreach (XmlNode n in design.ChildNodes)
            {
                var b = n as XmlElement;
                if (b == null || b.Name != "SlotBinding") continue;
                foreach (XmlNode m in b.ChildNodes)
                {
                    var mr = m as XmlElement;
                    if (mr == null || mr.Name != "ModuleReference" || !mr.GetAttribute("Name").StartsWith("ModuleSupport")) continue;
                    mr.SetAttribute("Name", module);
                    return true;
                }
            }
            return false;
        }

        // ---- pirate Pack Lead variants

        /// <summary>Pack Lead effects by the pack's main weapon line (as MainWeapons names it).</summary>
        private static readonly string[] PackEffects = { "Kinetic", "Energy", "Accuracy" };
        private static readonly string[] PackLabels = { "Kinetic", "Energy", "Accuracy" };
        internal const string PackInfix = "PackLead";

        internal static string PackVariantName(string design, string effect) { return design + PackInfix + effect; }

        internal static bool IsPirate(string design)
        {
            foreach (var f in PirateFleets.Families) if (design.StartsWith("MF" + f)) return true;
            return false;
        }

        /// <summary>Sector defence bindings for a fixed design (plating / shield level by its Weak / Avg / Strong strength).</summary>
        private static void Sectorize(XmlDocument doc, XmlElement design, Profile? forced)
        {
            float kinetic = 0f, laser = 0f, longRange = 0f;
            bool squadrons = false;
            string role = "";
            var bound = new HashSet<string>();
            foreach (XmlNode n in design.ChildNodes)
            {
                var e = n as XmlElement;
                if (e == null) continue;
                if (e.Name == "ShipRoleReference") role = e.GetAttribute("Name");
                if (e.Name != "SlotBinding") continue;
                string slot = e.GetAttribute("SlotName");
                if (slot.Contains(HullRulesXml.SectorSlotPrefix)) { bound.Add(slot); continue; } // a variant's copy already has them
                foreach (XmlNode m in e.ChildNodes)
                    if (m is XmlElement && m.Name == "ModuleReference") Classify(((XmlElement)m).GetAttribute("Name"), 1f, ref kinetic, ref laser, ref longRange, ref squadrons);
            }
            var p = forced ?? ProfileOf(role, kinetic, laser, longRange, squadrons);
            // a variant is cloned from a design that already has its own profile: start from scratch
            if (forced.HasValue)
            {
                var drop = new List<XmlNode>();
                foreach (XmlNode n in design.ChildNodes)
                    if (n is XmlElement && n.Name == "SlotBinding" && ((XmlElement)n).GetAttribute("SlotName").Contains(HullRulesXml.SectorSlotPrefix)) drop.Add(n);
                foreach (var n in drop) design.RemoveChild(n);
                bound.Clear();
            }
            int level = StrengthOf(design.GetAttribute("Name"));
            foreach (var sector in Sectors)
                for (int k = 1; k <= 2; k++)
                {
                    string slot = SlotName(sector, k);
                    if (!Wants(p, sector, k) || bound.Contains(slot)) continue;
                    var b = doc.CreateElement("SlotBinding");
                    b.SetAttribute("SlotName", slot);
                    var m = doc.CreateElement("ModuleReference");
                    m.SetAttribute("Name", (k == 1 ? "ModuleDefenseHullPlating" : "ModuleDefenseShield") + level);
                    b.AppendChild(m);
                    design.AppendChild(b);
                }
        }

        // ------------------------------------------------------------------ fleet lists

        // small designs that get escort variants (they have a support module to swap)
        private static readonly HashSet<string> withVariants = new HashSet<string>();

        /// <summary>Main weapon line of every design in the minor faction design file (energy / kinetic / long / carrier).</summary>
        private static Dictionary<string, string> MainWeapons(string battlesDir)
        {
            var result = new Dictionary<string, string>();
            try
            {
                var doc = new XmlDocument();
                doc.Load(Path.Combine(battlesDir, "ShipDesignDefinitions[MinorFactions].xml"));
                foreach (XmlElement d in doc.GetElementsByTagName("ShipDesignDefinition"))
                {
                    float kinetic = 0f, laser = 0f, longRange = 0f;
                    bool squadrons = false;
                    foreach (XmlElement m in d.GetElementsByTagName("ModuleReference"))
                        Classify(m.GetAttribute("Name"), 1f, ref kinetic, ref laser, ref longRange, ref squadrons);
                    string main = squadrons && kinetic + laser + longRange <= 0f ? "Squadron"
                                : kinetic >= laser && kinetic >= longRange ? "Kinetic"
                                : "Energy"; // lasers and beams (missiles count as long range; energy amplification suits beams)
                    if (longRange > laser && longRange > kinetic && !HasBeam(d)) main = "Accuracy"; // missile boats: accuracy
                    result[d.GetAttribute("Name")] = main;
                    foreach (XmlElement m in d.GetElementsByTagName("ModuleReference"))
                        if (m.GetAttribute("Name").StartsWith("ModuleSupport")) { withVariants.Add(d.GetAttribute("Name")); break; }
                }
            }
            catch (System.Exception e) { Plugin.Log.LogWarning("AiDesigns: designs not read: " + e.Message); }
            return result;
        }

        private static bool HasBeam(XmlElement d)
        {
            foreach (XmlElement m in d.GetElementsByTagName("ModuleReference")) if (m.GetAttribute("Name").Contains("Beam")) return true;
            return false;
        }

        private static string Family(string design)
        {
            int i = design.IndexOf("Small");
            if (i < 0) i = design.IndexOf("Medium");
            return i > 0 ? design.Substring(0, i) : design;
        }

        /// <summary>One fleet list (the ShipDesign / ShipDesignReference elements under 'list'): small ships of a medium ship's faction become its escorts.</summary>
        private static int Pair(XmlElement list, string elementName, Dictionary<string, string> main, bool sameFamily = true)
        {
            var ships = new List<XmlElement>();
            foreach (XmlNode n in list.ChildNodes) if (n is XmlElement && n.Name == elementName) ships.Add((XmlElement)n);
            var used = new HashSet<XmlElement>();
            int changed = 0;
            foreach (var capital in ships)
            {
                string cName = capital.GetAttribute("Name");
                if (!cName.Contains("Medium")) continue;
                string fam = Family(cName);
                string first;
                if (!main.TryGetValue(cName, out first)) first = "Energy";
                string[] wanted = { first, "ShieldRecharge" };
                int w = 0;
                // its own family first; pirate fleets (mixed families) then any small ship
                for (int pass = 0; pass < (sameFamily ? 1 : 2); pass++)
                    foreach (var small in ships)
                    {
                        if (w >= wanted.Length) break;
                        string sName = small.GetAttribute("Name");
                        if (used.Contains(small) || !sName.Contains("Small") || sName.Contains(VariantInfix) || (pass == 0 && Family(sName) != fam) || !withVariants.Contains(sName)) continue;
                        small.SetAttribute("Name", VariantName(sName, wanted[w]));
                        used.Add(small);
                        w++;
                        changed++;
                    }
            }
            return changed;
        }

        /// <summary>
        /// Pirate fleet lists: where 3 or more small ships (not escorts) share a main weapon line, now and then (half the
        /// time) one of them becomes a Pack Lead variant of that line; one more for every further 5 such ships.
        /// Pirate fleets stay loose: a pack only where the weapons happen to line up.
        /// </summary>
        private static int PackUp(XmlElement list, string elementName, Dictionary<string, string> main, System.Random rng)
        {
            var byLine = new Dictionary<string, List<XmlElement>>();
            foreach (XmlNode n in list.ChildNodes)
            {
                var e = n as XmlElement;
                if (e == null || e.Name != elementName) continue;
                string name = e.GetAttribute("Name"), line;
                if (!name.Contains("Small") || name.Contains(VariantInfix) || name.Contains(PackInfix) || !IsPirate(name) || !withVariants.Contains(name)) continue;
                if (!main.TryGetValue(name, out line) || System.Array.IndexOf(PackEffects, line) < 0) continue;
                List<XmlElement> l;
                if (!byLine.TryGetValue(line, out l)) byLine[line] = l = new List<XmlElement>();
                l.Add(e);
            }
            int made = 0;
            foreach (var kv in byLine)
            {
                if (kv.Value.Count < 3) continue;
                int leads = 1 + (kv.Value.Count - 3) / 5;
                for (int i = 0; i < leads; i++)
                {
                    if (rng.Next(2) != 0) continue;
                    var e = kv.Value[rng.Next(kv.Value.Count)];
                    if (e.GetAttribute("Name").Contains(PackInfix)) continue;
                    e.SetAttribute("Name", PackVariantName(e.GetAttribute("Name"), kv.Key));
                    made++;
                }
            }
            return made;
        }

        /// <summary>MinorStateDefinitions.xml (FleetComposition / NeededShips / ShipDesign) and PiratePowerLevelDefinitions.xml (FleetSpawn / ShipDesignReference).</summary>
        /// <summary>Every ship listed directly in the fleet (not reinforcement bonus ships) once more, right after it.</summary>
        private static int DoubleShips(XmlElement fleet, string tag)
        {
            var ships = new List<XmlElement>();
            foreach (XmlNode n in fleet.ChildNodes)
                if (n is XmlElement && n.Name == tag) ships.Add((XmlElement)n);
            foreach (var e in ships) fleet.InsertAfter(e.CloneNode(true), e);
            return ships.Count;
        }

        internal static int RewriteFleets(XmlDocument doc, string file, string path)
        {
            string dir = Path.GetDirectoryName(Path.GetFullPath(path));
            string battles = file == "MinorStateDefinitions.xml"
                ? Path.GetFullPath(Path.Combine(dir, Path.Combine("..", Path.Combine("Simulation", "Battles"))))
                : Path.Combine(dir, "Battles");
            var main = MainWeapons(battles);
            // command points are doubled for the empires: pirate and minor faction fleets get twice their ships too
            int doubled = 0;
            if (file == "MinorStateDefinitions.xml")
                foreach (XmlElement needed in doc.GetElementsByTagName("NeededShips")) doubled += DoubleShips(needed, "ShipDesign");
            else
            {
                foreach (XmlElement spawn in doc.GetElementsByTagName("FleetSpawn")) doubled += DoubleShips(spawn, "ShipDesignReference");
                // pirate fleet types (already at the doubled strength): after the doubling, before the escort pairing
                try
                {
                    PirateFleets.Register(battles, main, withVariants);
                    PirateFleets.AddSpawns(doc, battles);
                }
                catch (System.Exception e) { Plugin.Log.LogWarning("PirateFleets: fleet types not added: " + e); }
            }
            Plugin.Log.LogInfo("AiDesigns: " + file + ": " + doubled + " ship(s) added (fleets doubled with the command points)");
            int changed = 0;
            if (file == "MinorStateDefinitions.xml")
                foreach (XmlElement needed in doc.GetElementsByTagName("NeededShips")) changed += Pair(needed, "ShipDesign", main);
            else
            {
                int index = 0, packs = 0;
                foreach (XmlElement spawn in doc.GetElementsByTagName("FleetSpawn"))
                {
                    changed += Pair(spawn, "ShipDesignReference", main, false);
                    packs += PackUp(spawn, "ShipDesignReference", main, new System.Random(index++ * 7919 + 17));
                }
                Plugin.Log.LogInfo("AiDesigns: " + file + ": " + packs + " pirate Pack Lead ship(s) placed in fleet lists");
            }
            return changed;
        }
    }
}
