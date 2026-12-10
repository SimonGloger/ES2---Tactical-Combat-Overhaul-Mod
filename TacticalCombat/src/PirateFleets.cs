using System.Collections.Generic;
using System.IO;
using System.Xml;

namespace TacticalCombat
{
    /// <summary>
    /// Pirate fleet variety (data rewrite at load, pure System.Xml apart from the log).
    /// Vanilla: per power level the four fleet templates hold the same line-up (only the hull families differ),
    /// every ship an attacker. Here:
    ///  - Ship roles: for every pirate hull family (Pirates, Advanced, Insectoid, Primitive) and every vanilla
    ///    attacker design (small Weak / Avg / Strong, medium Avg / Strong) role designs "MF&lt;Family&gt;&lt;Size&gt;&lt;Role&gt;&lt;Strength&gt;"
    ///    with as many filled slots as that attacker:
    ///      Raider (small): short-range guns, engines.     Brute: plating first, short-range guns.
    ///      Sniper: long-range weapons (missiles / beams).  Picket (small): flak in the support slots, a gun.
    ///      Carrier (medium): fighters and bombers in the hangar-capable weapon slots, a gun.
    ///  - Fleet types: per power level, besides the (doubled) vanilla templates, single-family templates
    ///    Raider pack, Sniper nest, Battle line, Convoy, Carrier group (the last three only where mediums fit),
    ///    and mixed-family Salvage bands. Each is filled to the same strength points and command points as the
    ///    level's vanilla fleet (small Weak 1 / Avg 2 / Strong 3, medium Avg 4 / Strong 6; small 1 CP, medium 2 CP),
    ///    using the strengths the level already uses (and one step below for smalls). Reinforcements are copied
    ///    from a vanilla template of the level. Weight 1 each: the game's random pick now chooses a tactic.
    /// Both data passes (designs, fleets) derive everything from the vanilla hull and design files, so they agree
    /// whatever order the game loads them in.
    /// </summary>
    internal static class PirateFleets
    {
        internal static readonly string[] Families = { "Pirates", "Advanced", "Insectoid", "Primitive" };
        private static readonly string[] Strengths = { "Weak", "Avg", "Strong" };

        private enum SlotKind { Large, WeaponSquadron, Weapon, DefenseSupport, Support, Defense }

        private class HullSlot { public string Binding; public SlotKind Kind; }

        internal class Design
        {
            public string Name, Family, Size, Role, Strength, Hull, ShipRole, Main;
            public List<KeyValuePair<string, string>> Bindings = new List<KeyValuePair<string, string>>();
            public bool HasSupport;
        }

        private static Dictionary<string, Design> plan;          // role designs by name
        private static HashSet<string> all;                       // role designs and the vanilla attackers

        // ------------------------------------------------------------------ plan (shared by both passes)

        private static string Locate(string dir, string file)
        {
            if (!string.IsNullOrEmpty(dir) && File.Exists(Path.Combine(dir, file))) return Path.Combine(dir, file);
            return Path.Combine(GameBattles(), file);
        }

        // separate method: the Unity call is only bound when needed (the rewrite also runs in offline tests)
        private static string GameBattles()
        {
            return Path.Combine(Path.Combine(Path.Combine(Path.GetDirectoryName(UnityEngine.Application.dataPath), "Public"), "Simulation"), "Battles");
        }

        internal static Dictionary<string, Design> Plan(string battlesDir)
        {
            if (PirateFleets.plan != null) return PirateFleets.plan;
            // built whole or not at all: both passes must see the same designs
            var plan = new Dictionary<string, Design>();
            var all = new HashSet<string>();
            var hulls = new Dictionary<string, List<HullSlot>>();
            var hullDoc = new XmlDocument();
            hullDoc.Load(Locate(battlesDir, "HullDefinitions[MinorFactions].xml"));
            foreach (XmlElement h in hullDoc.GetElementsByTagName("HullDefinition"))
            {
                var slots = new List<HullSlot>();
                foreach (XmlElement section in h.GetElementsByTagName("*"))
                {
                    if (section.Name != "CoreSection" && section.Name != "Section") continue;
                    foreach (XmlNode n in section.ChildNodes)
                    {
                        var s = n as XmlElement;
                        if (s == null || s.Name != "Slot") continue;
                        bool wea = false, squ = false, sup = false, def = false;
                        foreach (XmlNode c in s.ChildNodes)
                        {
                            if (c.Name != "RestrictedModuleCategory") continue;
                            string v = c.InnerText.Trim();
                            if (v == "Weapon") wea = true; else if (v == "Squadron") squ = true; else if (v == "Support") sup = true; else if (v == "Defense") def = true;
                        }
                        SlotKind k;
                        if (wea && s.GetAttribute("IsLargeSlot") == "true") k = SlotKind.Large;
                        else if (wea && squ) k = SlotKind.WeaponSquadron;
                        else if (wea) k = SlotKind.Weapon;
                        else if (sup && def) k = SlotKind.DefenseSupport;
                        else if (sup) k = SlotKind.Support;
                        else if (def) k = SlotKind.Defense;
                        else continue;
                        slots.Add(new HullSlot { Binding = section.GetAttribute("Name") + "." + s.GetAttribute("Name"), Kind = k });
                    }
                }
                hulls[h.GetAttribute("Name")] = slots;
            }
            var designDoc = new XmlDocument();
            designDoc.Load(Locate(battlesDir, "ShipDesignDefinitions[MinorFactions].xml"));
            foreach (XmlElement d in designDoc.GetElementsByTagName("ShipDesignDefinition"))
            {
                string name = d.GetAttribute("Name");
                foreach (var fam in Families)
                    foreach (var size in new[] { "Small", "Medium" })
                        foreach (var str in Strengths)
                        {
                            if (name != "MF" + fam + size + "Attack" + str) continue;
                            all.Add(name);
                            string hull = null, role = null;
                            int fill = 0, guns = 0;
                            foreach (XmlNode n in d.ChildNodes)
                            {
                                var e = n as XmlElement;
                                if (e == null) continue;
                                if (e.Name == "HullReference") hull = e.GetAttribute("Name");
                                else if (e.Name == "ShipRoleReference") role = e.GetAttribute("Name");
                                else if (e.Name == "SlotBinding")
                                {
                                    fill++;
                                    foreach (XmlElement m in e.GetElementsByTagName("ModuleReference"))
                                        if (m.GetAttribute("Name").StartsWith("ModuleWeapon") || m.GetAttribute("Name").StartsWith("ModuleSquadron")) guns++;
                                }
                            }
                            List<HullSlot> slots;
                            if (hull == null || !hulls.TryGetValue(hull, out slots)) continue;
                            var roles = size == "Small" ? new[] { "Raider", "Brute", "Sniper", "Picket" } : new[] { "Brute", "Sniper", "Carrier" };
                            foreach (var r in roles)
                            {
                                var des = Build(fam, size, r, str, hull, role, slots, fill, guns);
                                if (des == null) continue;
                                plan[des.Name] = des;
                                all.Add(des.Name);
                            }
                        }
            }
            PirateFleets.all = all;
            PirateFleets.plan = plan;
            return plan;
        }

        private static string Short(string fam) { return fam == "Pirates" || fam == "Primitive" ? "Kinetic" : "Laser"; }
        private static string Mid(string fam) { return fam == "Primitive" ? "Kinetic" : "Laser"; }
        private static string Long(string fam, int i) { return fam == "Advanced" || (fam == "Insectoid" && i % 2 == 1) ? "Beam" : "Missile"; }

        private class Choice { public int Priority, Order; public string Slot, Module; }

        private static Design Build(string fam, string size, string role, string str, string hull, string shipRole, List<HullSlot> slots, int fill, int guns)
        {
            // as many filled slots as the attacker it is based on, and no more guns (brutes and pickets one fewer)
            int maxGuns = role == "Brute" || role == "Picket" ? System.Math.Max(1, guns - 1)
                        : role == "Carrier" ? System.Math.Min(3, System.Math.Max(2, guns))
                        : System.Math.Max(1, guns);
            int t = str == "Strong" || (size == "Medium" && str == "Avg") ? 2 : 1;
            string engine = "ModuleSupportEngine" + t, shield = "ModuleDefenseShield" + t, plating = "ModuleDefenseHullPlating" + t, flak = "ModuleFlakKinetic" + t;
            var choices = new List<Choice>();
            int longCount = 0, squadrons = 0, flaks = 0, order = 0;
            foreach (var s in slots)
            {
                int p = -1;
                string m = null;
                bool weaponSlot = s.Kind == SlotKind.Large || s.Kind == SlotKind.Weapon || s.Kind == SlotKind.WeaponSquadron;
                switch (role)
                {
                    case "Raider":
                        if (weaponSlot) { p = 0; m = "ModuleWeapon" + Short(fam) + t; }
                        else if (s.Kind == SlotKind.Support || s.Kind == SlotKind.DefenseSupport) { p = 1; m = engine; }
                        else { p = 2; m = shield; }
                        break;
                    case "Brute":
                        if (s.Kind == SlotKind.Defense || s.Kind == SlotKind.DefenseSupport) { p = 0; m = plating; }
                        else if (weaponSlot) { p = 1; m = "ModuleWeapon" + Short(fam) + t; }
                        else { p = 2; m = engine; }
                        break;
                    case "Sniper":
                        if (weaponSlot) { p = 0; m = "ModuleWeapon" + Long(fam, longCount++) + t; }
                        else if (s.Kind == SlotKind.Defense || s.Kind == SlotKind.DefenseSupport) { p = 1; m = shield; }
                        else { p = 2; m = engine; }
                        break;
                    case "Picket":
                        if ((s.Kind == SlotKind.Support || s.Kind == SlotKind.DefenseSupport) && flaks < 2) { p = 0; m = flak; flaks++; }
                        else if (weaponSlot) { p = 1; m = "ModuleWeapon" + Mid(fam) + t; }
                        else if (s.Kind == SlotKind.Defense || s.Kind == SlotKind.DefenseSupport) { p = 2; m = shield; }
                        else { p = 3; m = engine; }
                        break;
                    case "Carrier":
                        if (s.Kind == SlotKind.WeaponSquadron && squadrons < 3) { p = 0; m = (squadrons++ % 2 == 0 ? "ModuleSquadronFighter" : "ModuleSquadronBomber") + t; }
                        else if (s.Kind == SlotKind.Large) { p = 1; m = "ModuleWeapon" + Mid(fam) + t; }
                        else if (weaponSlot) { p = 3; m = "ModuleWeapon" + Mid(fam) + t; }
                        else if (s.Kind == SlotKind.Defense || s.Kind == SlotKind.DefenseSupport) { p = 2; m = shield; }
                        else { p = 3; m = engine; }
                        break;
                }
                if (m != null) choices.Add(new Choice { Priority = p, Order = order++, Slot = s.Binding, Module = m });
            }
            if (role == "Carrier" && squadrons == 0) return null; // no hangar-capable slot on this hull
            if (role == "Picket" && flaks == 0) return null;
            choices.Sort((a, b) => a.Priority != b.Priority ? a.Priority.CompareTo(b.Priority) : a.Order.CompareTo(b.Order));
            System.Predicate<Choice> armed = c => c.Module.StartsWith("ModuleWeapon") || c.Module.StartsWith("ModuleSquadron");
            var picked = new List<Choice>();
            int armedCount = 0;
            foreach (var c in choices)
            {
                if (picked.Count >= System.Math.Max(fill, 1)) break;
                if (armed(c)) { if (armedCount >= maxGuns) continue; armedCount++; }
                picked.Add(c);
            }
            // every role carries at least one gun or hangar
            if (!picked.Exists(armed))
            {
                var gun = choices.Find(armed);
                if (gun == null) return null;
                picked[picked.Count - 1] = gun;
            }
            var d = new Design { Name = "MF" + fam + size + role + str, Family = fam, Size = size, Role = role, Strength = str, Hull = hull, ShipRole = shipRole };
            foreach (var c in picked)
            {
                d.Bindings.Add(new KeyValuePair<string, string>(c.Slot, c.Module));
                if (c.Module.StartsWith("ModuleSupport")) d.HasSupport = true;
            }
            d.Main = role == "Carrier" ? "Squadron"
                   : role == "Sniper" ? (fam == "Advanced" ? "Energy" : "Accuracy")
                   : (role == "Picket" ? Mid(fam) : Short(fam)) == "Kinetic" ? "Kinetic" : "Energy";
            return d;
        }

        // ------------------------------------------------------------------ pass 1: ShipDesignDefinitions[MinorFactions].xml

        /// <summary>Appends the role designs (before AiDesigns gives them sector defences and escort variants).</summary>
        internal static int AddDesigns(XmlDocument doc, string battlesDir)
        {
            var p = Plan(battlesDir);
            var root = doc.DocumentElement;
            var existing = new HashSet<string>();
            foreach (XmlNode n in root.ChildNodes) if (n is XmlElement) existing.Add(((XmlElement)n).GetAttribute("Name"));
            int added = 0;
            foreach (var d in p.Values)
            {
                if (existing.Contains(d.Name)) continue;
                var e = doc.CreateElement("ShipDesignDefinition");
                e.SetAttribute("Name", d.Name);
                e.SetAttribute("Editable", "false");
                var h = doc.CreateElement("HullReference"); h.SetAttribute("Name", d.Hull); e.AppendChild(h);
                if (!string.IsNullOrEmpty(d.ShipRole)) { var r = doc.CreateElement("ShipRoleReference"); r.SetAttribute("Name", d.ShipRole); e.AppendChild(r); }
                foreach (var b in d.Bindings)
                {
                    var sb = doc.CreateElement("SlotBinding");
                    sb.SetAttribute("SlotName", b.Key);
                    var m = doc.CreateElement("ModuleReference");
                    m.SetAttribute("Name", b.Value);
                    sb.AppendChild(m);
                    e.AppendChild(sb);
                }
                root.AppendChild(e);
                added++;
            }
            Plugin.Log.LogInfo("PirateFleets: " + added + " pirate role designs added");
            return added;
        }

        /// <summary>For the fleet pass: role designs' main weapon line (escort choice) and which have escort variants.</summary>
        internal static void Register(string battlesDir, Dictionary<string, string> main, HashSet<string> withVariants)
        {
            foreach (var d in Plan(battlesDir).Values)
            {
                main[d.Name] = d.Main;
                if (d.Size == "Small" && d.HasSupport) withVariants.Add(d.Name);
            }
        }

        // ------------------------------------------------------------------ pass 2: PiratePowerLevelDefinitions.xml

        private static int Points(string design)
        {
            bool medium = design.Contains("Medium");
            int s = design.Contains("Weak") ? 1 : design.Contains("Strong") ? 3 : 2;
            return medium ? (s == 3 ? 6 : 4) : s;
        }

        private static int Cp(string design) { return design.Contains("Medium") ? 2 : 1; }

        private static string StrengthOf(string design)
        {
            foreach (var s in Strengths) if (design.EndsWith(s)) return s;
            return null;
        }

        private class Pick { public string Size, Role, Family; }

        private class Level
        {
            public int Budget, CpCap;
            public List<string> SmallStr = new List<string>(), MediumStr = new List<string>(); // strongest first
        }

        private const int MaxShips = 16;
        private const int CpVariance = 3; // each template: the level's command points +-3 (strength points scaled along)

        private static string Choose(Pick p, Level lv, int rem, int cp)
        {
            if (p.Size == "Medium" && lv.MediumStr.Count > 0)
                foreach (var s in lv.MediumStr)
                {
                    string n = "MF" + p.Family + "Medium" + p.Role + s;
                    if (all.Contains(n) && Points(n) <= rem && Cp(n) <= cp) return n;
                }
            string role = p.Size == "Medium" ? (p.Role == "Carrier" ? "Brute" : p.Role) : p.Role;
            foreach (var s in lv.SmallStr)
            {
                string n = "MF" + p.Family + "Small" + role + s;
                if (all.Contains(n) && Points(n) <= rem && Cp(n) <= cp) return n;
            }
            return null;
        }

        private static List<string> Fill(Level lv, System.Random rng, System.Func<int, Pick> next, out int delta)
        {
            var ships = new List<string>();
            delta = rng.Next(-CpVariance, CpVariance + 1);
            int cp = System.Math.Max(1, lv.CpCap + delta);
            delta = cp - lv.CpCap;
            int rem = System.Math.Max(1, (int)System.Math.Round(lv.Budget * (double)cp / lv.CpCap));
            int mediums = 0, smalls = 0;
            for (int i = 0; i < 40 && ships.Count < MaxShips && rem > 0 && cp > 0; i++)
            {
                var p = next(i);
                // medium ships are rare among pirates: one, and one more for every 6 small ships
                if (p.Size == "Medium" && mediums >= 1 + smalls / 6) p = P("Small", p.Role == "Carrier" ? "Brute" : p.Role, p.Family);
                string n = Choose(p, lv, rem, cp);
                if (n == null) break;
                if (n.Contains("Medium")) mediums++; else smalls++;
                ships.Add(n);
                rem -= Points(n);
                cp -= Cp(n);
            }
            return ships;
        }

        private static Pick P(string size, string role, string fam) { return new Pick { Size = size, Role = role, Family = fam }; }

        /// <summary>
        /// A fixed opening, then the last entry repeated. Hull families mix: each ship is of the lead family
        /// three times in five, else of any other.
        /// </summary>
        private static System.Func<int, Pick> Pattern(string lead, System.Random rng, params string[] entries)
        {
            return i =>
            {
                string e = entries[System.Math.Min(i, entries.Length - 1)];
                string fam = rng.Next(5) < 3 ? lead : Families[rng.Next(Families.Length)];
                return P(e[0] == 'M' ? "Medium" : "Small", e.Substring(2), fam);
            };
        }

        private static int Hash(string s)
        {
            unchecked
            {
                int h = 17;
                foreach (char c in s) h = h * 31 + c;
                return h & 0x7fffffff;
            }
        }

        /// <summary>After the fleets are doubled, before escorts are paired: the new templates per level.</summary>
        internal static int AddSpawns(XmlDocument doc, string battlesDir)
        {
            Plan(battlesDir);
            int added = 0, levels = 0;
            string sample = null;
            foreach (XmlElement level in doc.GetElementsByTagName("PiratePowerLevelDefinition"))
            {
                var vanilla = new List<XmlElement>();
                foreach (XmlNode n in level.ChildNodes) if (n is XmlElement && n.Name == "FleetSpawn") vanilla.Add((XmlElement)n);
                if (vanilla.Count == 0) continue;
                var lv = new Level();
                foreach (XmlNode n in vanilla[0].ChildNodes)
                {
                    var e = n as XmlElement;
                    if (e == null || e.Name != "ShipDesignReference") continue;
                    string name = e.GetAttribute("Name"), str = StrengthOf(name);
                    lv.Budget += Points(name);
                    lv.CpCap += Cp(name);
                    if (str == null) continue;
                    var list = name.Contains("Medium") ? lv.MediumStr : lv.SmallStr;
                    if (!list.Contains(str)) list.Add(str);
                }
                if (lv.Budget <= 0) continue;
                // smalls: the level's strengths and one step below; mediums: the level's, or Avg once the budget allows it
                int top = -1;
                foreach (var s in lv.SmallStr) top = System.Math.Max(top, System.Array.IndexOf(Strengths, s));
                if (top < 0) top = 2;
                lv.SmallStr.Clear();
                for (int k = top; k >= System.Math.Max(0, top - 1); k--) lv.SmallStr.Add(Strengths[k]);
                if (lv.MediumStr.Count == 0 && lv.Budget >= 16 && top >= 1) lv.MediumStr.Add("Avg");
                lv.MediumStr.Sort((a, b) => System.Array.IndexOf(Strengths, b).CompareTo(System.Array.IndexOf(Strengths, a)));
                bool mediums = lv.MediumStr.Count > 0;

                var fleets = new List<KeyValuePair<string, List<string>>>();
                string levelName = level.GetAttribute("Name");
                System.Action<string, string, string[]> add = (title, lead, entries) =>
                {
                    var rng = new System.Random(Hash(levelName + "/" + title));
                    int delta;
                    var ships = Fill(lv, rng, Pattern(lead, rng, entries), out delta);
                    fleets.Add(new KeyValuePair<string, List<string>>(title + ", " + (delta >= 0 ? "+" : "") + delta + " CP", ships));
                };
                foreach (var fam in Families)
                {
                    add("Raider pack led by " + fam, fam, new[] { "S Raider", "S Raider", "S Picket", "S Raider" });
                    add("Sniper nest led by " + fam, fam, new[] { "S Brute", "S Sniper", "M Sniper", "S Sniper", "S Brute", "S Sniper" });
                    if (!mediums) continue;
                    add("Battle line led by " + fam, fam, new[] { "M Attack", "S Sniper", "S Sniper", "M Attack", "S Picket", "S Sniper" });
                    add("Convoy led by " + fam, fam, new[] { "M Brute", "S Attack", "S Attack", "S Picket", "S Brute" });
                    if (all.Contains("MF" + fam + "MediumCarrier" + lv.MediumStr[lv.MediumStr.Count - 1]))
                        add("Carrier group led by " + fam, fam, new[] { "M Carrier", "S Picket", "S Brute", "S Raider", "S Raider" });
                }
                for (int b = 0; b < 4; b++)
                {
                    var rng = new System.Random(Hash(levelName + "/salvage/" + b));
                    var smallRoles = new[] { "Attack", "Raider", "Brute", "Sniper", "Picket" };
                    var mediumRoles = new[] { "Attack", "Brute", "Sniper", "Carrier" };
                    int delta;
                    var ships = Fill(lv, rng, i =>
                    {
                        string fam = Families[rng.Next(Families.Length)];
                        bool med = mediums && rng.Next(10) < 3;
                        return med ? P("Medium", mediumRoles[rng.Next(mediumRoles.Length)], fam) : P("Small", smallRoles[rng.Next(smallRoles.Length)], fam);
                    }, out delta);
                    fleets.Add(new KeyValuePair<string, List<string>>("Salvage band " + (b + 1) + ", " + (delta >= 0 ? "+" : "") + delta + " CP", ships));
                }

                XmlNode after = vanilla[vanilla.Count - 1];
                int index = 0;
                foreach (var f in fleets)
                {
                    if (f.Value.Count == 0) continue;
                    var spawn = doc.CreateElement("FleetSpawn");
                    spawn.SetAttribute("Weight", "1");
                    foreach (var ship in f.Value)
                    {
                        var r = doc.CreateElement("ShipDesignReference");
                        r.SetAttribute("Name", ship);
                        spawn.AppendChild(r);
                    }
                    foreach (XmlNode n in vanilla[index % vanilla.Count].ChildNodes)
                        if (n is XmlElement && n.Name == "Reinforcement") spawn.AppendChild(n.CloneNode(true));
                    var comment = doc.CreateComment(" TacticalCombat: " + f.Key + " ");
                    level.InsertAfter(comment, after);
                    level.InsertAfter(spawn, comment);
                    after = spawn;
                    index++;
                    added++;
                    if (sample == null && f.Value.Count >= 4) sample = level.GetAttribute("Name") + " " + f.Key + ": " + string.Join(", ", f.Value.ToArray());
                }
                levels++;
                Plugin.Log.LogInfo("PirateFleets: " + level.GetAttribute("Name") + ": budget " + lv.Budget + " pts / " + lv.CpCap + " CP, " + index + " new templates (+" + vanilla.Count + " vanilla)");
            }
            Plugin.Log.LogInfo("PirateFleets: " + added + " fleet templates added over " + levels + " power levels" + (sample != null ? "; e.g. " + sample : ""));
            return added;
        }
    }
}
