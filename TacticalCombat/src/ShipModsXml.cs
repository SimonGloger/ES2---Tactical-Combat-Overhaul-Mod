using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Xml;

namespace TacticalCombat
{
    /// <summary>
    /// Combat support modules and small-hull hangars (data rewrite at load, pure System.Xml).
    ///  - Firing Range (+5/10/15/20 %), Combat Movement Range (+5/10/15/20 %), Combat Turn Angle (+5/10/15/20 °):
    ///    support modules for every hull size, one of each type per ship. Tier 0 costs production only and comes
    ///    with Military Stage 2 (Mk2 weapons); tiers 1-3 cost one Hyperium / Antimatter / Quadrinix and come with
    ///    the techs of the weapons using that resource (Mk3 / Mk4 / Mk5). Turn Angle takes a support slot and its
    ///    twin. The effects are applied by ShipMods (planning, movement and weapon ranges).
    ///  - Small hangars: a copy of every vanilla hangar (squadron module) for small hulls only, one per ship, taking
    ///    a weapon slot and its twin. Small hulls' weapon slots accept squadron modules for that.
    /// </summary>
    internal static class ShipModsXml
    {
        internal const string Prefix = "ModuleTactical";
        internal const string SmallSuffix = "Small";
        internal const string SmallHangarClass = "ModuleTacticalSmallHangar";
        internal const string InfoPrefix = "TacticalModInfo";

        internal class Kind
        {
            public string Key, Title, Text;
            public bool Twin;          // takes a support slot and its twin
            public string[] Icons;     // per tier
            public int[] Values;       // per tier (percent or degrees)
            public int MinTier;        // lower tiers do not exist
            public int MaxTier = 3;    // higher tiers do not exist
            public bool WeaponSlot;    // goes into a weapon slot (and its twin) instead of a support slot
            public int CostFactor = 1; // production and strategic cost multiplier
            public bool NotSmall;      // medium and larger hulls only
            public bool DefenseSlot;   // goes into a defence slot (and its twin) instead of a support slot
            public bool FrontOnly;     // front-facing slots only (inactive elsewhere)
            public string Note;        // extra description sentence
            public int[] Values2;      // second value per tier ({1} in Text)
            public float Divisor = 1f; // Values shown divided by this (12.5 % as 125 / 10)
            public string[] Resources; // per tier strategic resource in place of the era's (null: production only)

            /// <summary>The effect text for a tier, with its values.</summary>
            public string Describe(int tier)
            {
                string v = (Values[tier] / Divisor).ToString("0.#", CultureInfo.InvariantCulture);
                string v2 = Values2 != null ? Values2[tier].ToString(CultureInfo.InvariantCulture) : "";
                return string.Format(CultureInfo.InvariantCulture, Text, v, v2);
            }
        }

        // Ram Prow and Strengthened Superstructure: hull metals, Titanium / Adamantian / Orichalcix (same eras as the
        // other modules' Hyperium / Antimatter / Quadrinix tiers: the two resource lines come in at the same depth)
        private static readonly string[] HullResources = { null, "Strategic1", "Strategic3", "Strategic5" };

        internal static readonly Kind[] Kinds =
        {
            new Kind { Key = "Range", Title = "Firing Range", Text = "+{0}% weapon range", Values = new[] { 5, 10, 15, 20 }, Twin = true, WeaponSlot = true, CostFactor = 2,
                       Icons = new[] { "ModuleSupportEnergyEnhancer1", "ModuleSupportEnergyEnhancer2Strategic2", "ModuleSupportEnergyEnhancer3Strategic4", "ModuleSupportEnergyEnhancer4Strategic6" } },
            new Kind { Key = "Move", Title = "Combat Movement Range", Text = "+{0}% combat movement range per turn", Values = new[] { 5, 10, 15, 20 },
                       Icons = new[] { "ModuleEngine01", "ModuleSupportEngine2Strategic2", "ModuleSupportEngine3Strategic4", "ModuleSupportFleetEngine3Strategic6" } },
            // Support Thrusters replaces Combat Turn Angle (same module ids "Turn", so designs that carry it keep working)
            new Kind { Key = "Turn", Title = "Support Thrusters", Text = "+{0}° turn, pitch and tilt per battle turn", Twin = true, Values = new[] { 2, 4, 6, 8 },
                       Icons = new[] { "ModuleEngine04", "ModuleEngine04", "ModuleEngine04", "ModuleEngine04" } },
            new Kind { Key = "Broadside", Title = "Broadside Stabilizers", Text = "+{0}% range of side-mounted weapons", Twin = true, Values = new[] { 5, 10, 15, 20 },
                       Icons = new[] { "ModuleSupportAnalyzer1", "ModuleSupportAnalyzer1", "ModuleSupportAnalyzer2Strategic2", "ModuleSupportAnalyzer2Strategic2" } },
            new Kind { Key = "Overcharge", Title = "Overcharge Capacitors", Twin = true, Values = new[] { 0, 0, 1, 2 }, MinTier = 2,
                       Text = "Drains 20% of max shield per turn (while above 50%); {0}% of it is added as bonus damage to each laser / beam shot",
                       Icons = new[] { "ModuleSupportShieldReload1Strategic4", "ModuleSupportShieldReload1Strategic4", "ModuleSupportShieldReload1Strategic4", "ModuleSupportShieldReload2Strategic6" } },
            new Kind { Key = "Forward", Title = "Forward Fire Control", Text = "+{0}% damage of weapons in front-facing and core slots", Twin = true, WeaponSlot = true,
                       Values = new[] { 0, 15, 20, 25 }, MinTier = 1,
                       Icons = new[] { "ModuleSupportProjectileEnhancer2Strategic1", "ModuleSupportProjectileEnhancer2Strategic1", "ModuleSupportProjectileEnhancer3Strategic3", "ModuleSupportProjectileEnhancer4Strategic5" } },
            // a new id (not the removed "SquadRange" Squadron Range Boosters, so old saved designs do not bring it back)
            new Kind { Key = "SquadRelay", Title = "Squadron Relay Array", Text = "+{0}% movement range per turn for this ship's squadrons", Twin = true, NotSmall = true,
                       Values = new[] { 0, 20, 30, 40 }, MinTier = 1,
                       Icons = new[] { "ModuleSupportSquadronOffenseEnhancer1Strategic4Small", "ModuleSupportSquadronOffenseEnhancer1Strategic4Small", "ModuleSupportSquadronOffenseEnhancer1Strategic4Small", "ModuleSupportSquadronOffenseEnhancer1Strategic4Small" } },
            // Retrothrusters (Inertia.md): stronger Retro thrust, -0.3 R -> -0.4 / -0.5 R. Only Hyperium and Antimatter.
            new Kind { Key = "Retro", Title = "Retrothrusters", Text = "+{0}% of the move range as Retro thrust (Inertia movement only)", Twin = true,
                       Values = new[] { 0, 10, 20, 0 }, MinTier = 1, MaxTier = 2,
                       Icons = new[] { "ModuleSupportFleetEngine1Strategic2", "ModuleSupportFleetEngine1Strategic2", "ModuleSupportFleetEngine2Strategic4", "ModuleSupportFleetEngine2Strategic4" } },
            // Lateral Thrusters (Inertia.md): stronger port / starboard thrust, 0.1 R -> 0.2 / 0.3 R. Only Hyperium and Antimatter.
            new Kind { Key = "Lateral", Title = "Lateral Thrusters", Text = "+{0}% of the move range as lateral thrust, port or starboard (Inertia movement only)", Twin = true,
                       Values = new[] { 0, 10, 20, 0 }, MinTier = 1, MaxTier = 2,
                       Icons = new[] { "ModuleSupportEngine2Strategic2", "ModuleSupportEngine2Strategic2", "ModuleSupportEngine3Strategic4", "ModuleSupportEngine3Strategic4" } },
            // Collisions (Inertia.md): Ram Prow and Strengthened Superstructure
            new Kind { Key = "Ram", Title = "Ram Prow", Text = "Collisions: front hits taken x0.2, front arc +{0}°, +{1}% collision damage dealt", Twin = true, WeaponSlot = true, FrontOnly = true,
                       Values = new[] { 0, 5, 10, 15 }, Values2 = new[] { 0, 10, 20, 30 }, MinTier = 1, Resources = HullResources,
                       Note = " Front-facing weapon slots only. Inertia movement only (no collisions in Classic); Strengthened Superstructure does not add to its front protection.",
                       Icons = new[] { "ModuleDefenseJuggernautTerrans", "ModuleDefenseJuggernautTerrans", "ModuleDefenseJuggernautTimeLords", "ModuleDefenseJuggernautUnfallen" } },
            new Kind { Key = "Superstructure", Title = "Strengthened Superstructure", Text = "-{0}% collision damage taken", Twin = true, DefenseSlot = true,
                       Values = new[] { 125, 250, 375, 500 }, Divisor = 10f, Resources = HullResources,
                       Note = " Inertia movement only (no collisions in Classic). Not added to a Ram Prow's front protection.",
                       Icons = new[] { "ModuleHullPlating01", "ModuleHullPlating02", "ModuleHullPlating03", "ModuleHullPlating04" } },
        };

        private static readonly int[] Production = { 30, 45, 60, 75 };
        private static readonly string[] Strategic = { null, "Strategic2", "Strategic4", "Strategic6" };
        // Military quadrant eras 2-5: never exclusive (the Hyperium / Antimatter / Quadrinix weapon techs come in exclusive pairs)
        private static readonly string[] Technology = { "TechnologyStageMilitary2", "TechnologyStageMilitary3", "TechnologyStageMilitary4", "TechnologyStageMilitary5" };

        internal static string Name(Kind k, int tier) { return Prefix + k.Key + "T" + tier; }

        private static readonly string[] StrategicTitles = { "Basic", "Titanium", "Hyperium", "Adamantian", "Antimatter", "Orichalcix", "Quadrinix" };

        /// <summary>
        /// The player-facing word for a module's resource: "Strategic2" -> "Hyperium", none -> "Basic". Module names
        /// show this instead of a tier number (the ids keep their "T1"... for saves).
        /// </summary>
        internal static string ResourceTitle(string strategic)
        {
            int n;
            if (string.IsNullOrEmpty(strategic) || !strategic.StartsWith("Strategic") || !int.TryParse(strategic.Substring(9), out n) || n < 1 || n > 6) return StrategicTitles[0];
            return StrategicTitles[n];
        }

        /// <summary>"Hyperium Firing Range", "Basic Firing Range".</summary>
        internal static string Title(Kind k, int tier) { return ResourceTitle(StrategicOf(k, tier)) + " " + k.Title; }

        /// <summary>The strategic resource a module tier costs (null: production only).</summary>
        internal static string StrategicOf(Kind k, int tier) { return k.Resources != null ? k.Resources[tier] : Strategic[tier]; }

        // ---- tech tree: one "Combat Modules" entry per Military era instead of every single module
        internal const string EraPrefix = "ModuleTacticalEra";
        internal static string EraName(int tier) { return EraPrefix + "T" + tier; }

        /// <summary>True for the single modded modules the tech tree shows through the era entries.</summary>
        internal static bool SummarizedOnTechTree(string name)
        {
            if (string.IsNullOrEmpty(name) || name.StartsWith(EraPrefix)) return false;
            if (name.StartsWith(EscortXml.SummaryPrefix)) return !(name.EndsWith("S1") || name.EndsWith("S3") || name.EndsWith("S5"));
            return name.StartsWith(Prefix) || name.StartsWith("ModuleEscort");
        }

        private static readonly string[] EscortResource = { "", "Hyperium", "Antimatter", "Quadrinix" };

        private static string EraDescription(int tier)
        {
            var sb = new System.Text.StringBuilder();
            // the resources this era's modules cost (most the era's own, Ram Prow and Superstructure a hull metal)
            var res = new List<string>();
            foreach (var k in Kinds)
            {
                if (tier < k.MinTier || tier > k.MaxTier) continue;
                string r = StrategicOf(k, tier);
                if (r != null && !res.Contains(r)) res.Add(r);
            }
            sb.Append("Unlocked with Military era ").Append(tier + 2);
            if (res.Count == 0) sb.Append(" (production only)");
            else
            {
                sb.Append(" (each costs one ");
                for (int i = 0; i < res.Count; i++) sb.Append(i == 0 ? "" : " or ").Append(ResourceTitle(res[i]));
                sb.Append(")");
            }
            sb.Append(":\n");
            foreach (var k in Kinds)
                if (tier >= k.MinTier && tier <= k.MaxTier) sb.Append("- ").Append(Title(k, tier)).Append(": ").Append(k.Describe(tier)).Append('\n');
            if (tier >= 2) sb.Append("- ").Append(ResourceTitle(Strategic[tier])).Append(" EMP Missiles: disables a ship's weapons and engines for ").Append(tier >= 3 ? "2 turns" : "1 turn").Append('\n');
            sb.Append("- ").Append(tier == 0 ? "Basic" : EscortResource[tier]).Append(" escort modules: shield and hull repair, kinetic, energy, accuracy and squadron bonuses for escorted ships");
            return sb.ToString();
        }

        internal static string ClassOf(Kind k) { return Prefix + k.Key; }
        internal static string InfoName(Kind k, int tier) { return InfoPrefix + k.Key + "T" + tier; }

        internal static bool Parse(string name, out Kind kind, out int tier)
        {
            kind = null; tier = -1;
            if (string.IsNullOrEmpty(name) || !name.StartsWith(Prefix)) return false;
            foreach (var k in Kinds)
                for (int i = k.MinTier; i <= k.MaxTier; i++)
                    if (name == Name(k, i)) { kind = k; tier = i; return true; }
            return false;
        }

        internal static bool IsSmallHangar(string moduleName) { return moduleName != null && moduleName.StartsWith("ModuleSquadron") && moduleName.EndsWith(SmallSuffix); }

        /// <summary>Tooltip lines shared by modules: descriptor name, text.</summary>
        internal static readonly string[][] SharedInfo =
        {
            new[] { InfoPrefix + "Twin", "Takes a support slot and its twin; the twin slot must stay empty" },
            new[] { InfoPrefix + "OnePerType", "One module of this type per ship" },
            new[] { InfoPrefix + "SmallHangar", "Small hulls only, one per ship. Takes a weapon slot and its twin; the twin slot must stay empty" },
            new[] { InfoPrefix + "WeaponTwin", "Takes a weapon slot and its twin; the twin slot must stay empty" },
            new[] { InfoPrefix + "DefenseTwin", "Takes a defence slot and its twin; the twin slot must stay empty" },
        };

        private static List<string> CombatInfoNames()
        {
            var list = new List<string>();
            foreach (var k in Kinds) for (int t = k.MinTier; t <= k.MaxTier; t++) list.Add(InfoName(k, t));
            list.Add(SharedInfo[0][0]);
            list.Add(SharedInfo[1][0]);
            list.Add(SharedInfo[3][0]);
            list.Add(SharedInfo[4][0]);
            return list;
        }

        private static XmlElement Child(XmlDocument doc, XmlElement parent, string name, string text, string attr, string value)
        {
            var c = doc.CreateElement(name);
            if (attr != null) c.SetAttribute(attr, value);
            if (text != null) c.InnerText = text;
            parent.AppendChild(c);
            return c;
        }

        // ------------------------------------------------------------------ hulls: squadron modules in small weapon slots

        /// <summary>
        /// A small hull's weapon slot also takes squadron modules (the small hangars). Call before copying slots.
        /// A "WeaponSlot" element only ever takes weapons, so it is replaced by an equivalent "Slot" (categories Weapon
        /// and Squadron, the same weapon types); the replacement is returned through 'slot'.
        /// </summary>
        internal static bool AllowSquadron(XmlDocument doc, ref XmlElement slot)
        {
            if (slot.Name == "WeaponSlot")
            {
                var s = doc.CreateElement("Slot");
                foreach (XmlAttribute a in slot.Attributes)
                    if (a.Name != "RestrictedWeaponType" && a.Name != "RestrictedModuleCategory") s.SetAttribute(a.Name, a.Value);
                foreach (var category in new[] { "Weapon", "Squadron" })
                {
                    var c = doc.CreateElement("RestrictedModuleCategory");
                    c.InnerText = category;
                    s.AppendChild(c);
                }
                string attrType = slot.GetAttribute("RestrictedWeaponType");
                if (!string.IsNullOrEmpty(attrType) && attrType != "Undefined")
                {
                    var t = doc.CreateElement("RestrictedWeaponType");
                    t.InnerText = attrType;
                    s.AppendChild(t);
                }
                foreach (XmlNode n in new List<XmlNode>(EnumerateChildren(slot)))
                    if (n.Name != "RestrictedModuleCategory") s.AppendChild(n); // moves the node
                slot.ParentNode.ReplaceChild(s, slot);
                slot = s;
                return true;
            }
            if (slot.Name != "Slot") return false;
            bool weapon = false, squadron = false, support = false;
            XmlNode last = null;
            foreach (XmlNode n in slot.ChildNodes)
            {
                if (n.Name != "RestrictedModuleCategory") continue;
                string v = n.InnerText.Trim();
                if (v == "Weapon") weapon = true;
                if (v == "Squadron") squadron = true;
                if (v == "Support") support = true; // support slots (flak adds "Weapon" to them): no hangars there
                last = n;
            }
            if (!weapon || squadron || support) return false;
            var cat = doc.CreateElement("RestrictedModuleCategory");
            cat.InnerText = "Squadron";
            slot.InsertAfter(cat, last);
            return true;
        }

        private static IEnumerable<XmlNode> EnumerateChildren(XmlElement e)
        {
            foreach (XmlNode n in e.ChildNodes) yield return n;
        }

        internal static bool IsSmallHull(XmlElement hull)
        {
            foreach (XmlElement r in hull.GetElementsByTagName("SimulationDescriptorReference"))
                if (r.GetAttribute("Name") == "ShipSizeSmall") return true;
            return false;
        }

        // ------------------------------------------------------------------ modules

        /// <summary>ModuleDefinitions[Support].xml: the 12 combat support modules.</summary>
        internal static int AddSupportModules(XmlDocument doc)
        {
            var root = doc.DocumentElement;
            foreach (XmlNode n in root.ChildNodes)
                if (n is XmlElement && ((XmlElement)n).GetAttribute("Name").StartsWith(Prefix)) return 0;
            int added = 0;
            foreach (var k in Kinds)
                for (int tier = k.MinTier; tier <= k.MaxTier; tier++)
                {
                    var m = doc.CreateElement("SupportModule");
                    m.SetAttribute("Name", Name(k, tier));
                    m.SetAttribute("Family", ClassOf(k));
                    m.SetAttribute("Level", (tier + 1).ToString(CultureInfo.InvariantCulture));
                    string res = StrategicOf(k, tier);
                    if (res != null) m.SetAttribute("GuiCategory", "Category" + res); // strategic tint
                    Child(doc, m, "Cost", (Production[tier] * k.CostFactor).ToString(CultureInfo.InvariantCulture), "ResourceName", "SystemProduction");
                    if (res != null) Child(doc, m, "Cost", k.CostFactor.ToString(CultureInfo.InvariantCulture), "ResourceName", res).SetAttribute("Instant", "true");
                    Child(doc, m, "TechnologyPrerequisite", Technology[tier], "Flags", "Edition");
                    if (k.NotSmall) Child(doc, m, "PathPrerequisite", "ClassShip,ShipSizeSmall", "Flags", "Edition").SetAttribute("Inverted", "true");
                    var one = Child(doc, m, "PathPrerequisite", "ClassShip/ClassSection/ClassModule," + ClassOf(k), "Flags", "NoMoreThanOneModuleOfThisType,Edition,Disable");
                    one.SetAttribute("Inverted", "true");
                    Child(doc, m, "SimulationDescriptorReference", null, "Name", "ClassModuleSupport");
                    if (res != null) Child(doc, m, "SimulationDescriptorReference", null, "Name", "ModuleTypeStrategic");
                    Child(doc, m, "SimulationDescriptorReference", null, "Name", ClassOf(k));
                    Child(doc, m, "SimulationDescriptorReference", null, "Name", InfoName(k, tier));
                    Child(doc, m, "SimulationDescriptorReference", null, "Name", SharedInfo[1][0]);
                    if (k.Twin) Child(doc, m, "SimulationDescriptorReference", null, "Name", k.WeaponSlot ? SharedInfo[3][0] : k.DefenseSlot ? SharedInfo[4][0] : SharedInfo[0][0]);
                    root.AppendChild(m);
                    added++;
                }
            for (int tier = 0; tier < 4; tier++)
            {
                var m = doc.CreateElement("SupportModule");
                m.SetAttribute("Name", EraName(tier));
                m.SetAttribute("Family", EraPrefix);
                m.SetAttribute("Level", "1");
                if (Strategic[tier] != null) m.SetAttribute("GuiCategory", "Category" + Strategic[tier]);
                Child(doc, m, "TechnologyPrerequisite", Technology[tier], "Flags", "Edition");
                Child(doc, m, "PathPrerequisite", "ClassShip,TacticalNeverEquip", "Flags", "Edition"); // no ship has this tag
                Child(doc, m, "SimulationDescriptorReference", null, "Name", "ClassModuleSupport");
                root.AppendChild(m);
            }
            return added;
        }

        /// <summary>Any ModuleDefinitions file: a small-hull copy of every hangar (SquadronModule) in it.</summary>
        internal static int AddSmallHangars(XmlDocument doc)
        {
            var root = doc.DocumentElement;
            var existing = new HashSet<string>();
            var hangars = new List<XmlElement>();
            foreach (XmlNode n in root.ChildNodes)
            {
                var e = n as XmlElement;
                if (e == null) continue;
                existing.Add(e.GetAttribute("Name"));
                if (e.Name == "SquadronModule" && !e.GetAttribute("Name").EndsWith(SmallSuffix)) hangars.Add(e);
            }
            int added = 0;
            foreach (var h in hangars)
            {
                string name = h.GetAttribute("Name") + SmallSuffix;
                if (existing.Contains(name)) continue;
                var c = (XmlElement)h.CloneNode(true);
                c.SetAttribute("Name", name);
                c.SetAttribute("Family", h.GetAttribute("Family") + SmallSuffix);
                if (!c.HasAttribute("GuiCategory"))
                {
                    string hn = h.GetAttribute("Name");
                    int si = hn.IndexOf("Strategic");
                    if (si >= 0) c.SetAttribute("GuiCategory", "Category" + hn.Substring(si));
                }
                var drop = new List<XmlNode>();
                XmlNode lastPrereq = null;
                foreach (XmlNode n in c.ChildNodes)
                {
                    var e = n as XmlElement;
                    if (e == null) continue;
                    if (e.Name == "InterpreterPrerequisite") drop.Add(e); // the carrier / support / battleship roles
                    else if (e.Name == "SimulationDescriptorReference" && e.GetAttribute("Name") == "ClassModuleMediumSupportAndCarrierShipOnly") drop.Add(e);
                    else if (e.Name.EndsWith("Prerequisite")) lastPrereq = e;
                }
                foreach (var n in drop) c.RemoveChild(n);
                var small = doc.CreateElement("PathPrerequisite");
                small.SetAttribute("Flags", "Edition");
                small.InnerText = "ClassShip,ShipSizeSmall";
                var one = doc.CreateElement("PathPrerequisite");
                one.SetAttribute("Flags", "NoMoreThanOneModuleOfThisType,Edition,Disable");
                one.SetAttribute("Inverted", "true");
                one.InnerText = "ClassShip/ClassSection/ClassModule," + SmallHangarClass;
                if (lastPrereq != null) { c.InsertAfter(one, lastPrereq); c.InsertAfter(small, lastPrereq); }
                else { c.PrependChild(one); c.PrependChild(small); }
                XmlNode firstRef = null;
                foreach (XmlNode n in c.ChildNodes) if (n.Name == "SimulationDescriptorReference") { firstRef = n; break; }
                foreach (var refName in new[] { SmallHangarClass, SharedInfo[2][0] })
                {
                    var r = doc.CreateElement("SimulationDescriptorReference");
                    r.SetAttribute("Name", refName);
                    if (firstRef != null) c.InsertBefore(r, firstRef); else c.AppendChild(r);
                }
                h.ParentNode.InsertAfter(c, h);
                added++;
            }
            return added;
        }

        // ------------------------------------------------------------------ descriptors (SimulationDescriptors[Module].xml)

        internal static void AddDescriptors(XmlDocument doc)
        {
            var root = doc.DocumentElement;
            foreach (XmlElement e in doc.GetElementsByTagName("SimulationDescriptor"))
                if (e.GetAttribute("Name") == SmallHangarClass) return;
            var names = new List<string> { SmallHangarClass };
            foreach (var k in Kinds) names.Add(ClassOf(k));
            names.AddRange(CombatInfoNames());
            names.Add(SharedInfo[2][0]);
            foreach (var n in names)
            {
                var d = doc.CreateElement("SimulationDescriptor");
                d.SetAttribute("Name", n);
                d.SetAttribute("Type", n);
                root.AppendChild(d);
            }
        }

        // ------------------------------------------------------------------ GUI (GuiElements[Modules].xml)

        internal static int AddGuiElements(XmlDocument doc, string battlesDir, System.Func<string, string> localize)
        {
            var root = doc.DocumentElement;
            var byName = new Dictionary<string, XmlElement>();
            foreach (XmlNode n in root.ChildNodes)
            {
                var e = n as XmlElement;
                if (e != null && e.HasAttribute("Name")) byName[e.GetAttribute("Name")] = e;
            }
            int added = 0;
            foreach (var k in Kinds)
                for (int tier = k.MinTier; tier <= k.MaxTier; tier++)
                {
                    string name = Name(k, tier);
                    if (byName.ContainsKey(name)) continue;
                    var g = doc.CreateElement("ExtendedGuiElement");
                    g.SetAttribute("Name", name);
                    Child(doc, g, "Title", Title(k, tier), null, null);
                    Child(doc, g, "Description", k.Describe(tier) + "." +
                          (k.Twin ? (k.WeaponSlot ? " Takes a weapon slot and its twin (the twin must stay empty)." : k.DefenseSlot ? " Takes a defence slot and its twin (the twin must stay empty)." : " Takes a support slot and its twin (the twin must stay empty).") : "") +
                          (k.NotSmall ? " Medium and large hulls only." : "") + (k.Note ?? "") +
                          (k.Key == "Retro" || k.Key == "Lateral" ? " No effect with the Classic movement model." : "") + " One of this type per ship.", null, null);
                    var icons = Child(doc, g, "Icons", null, null, null);
                    Child(doc, icons, "Icon", null, "Size", "Small").SetAttribute("Path", "Bitmaps/Dynamic/Modules/" + k.Icons[tier]);
                    var sounds = Child(doc, g, "Sounds", null, null, null);
                    var s1 = Child(doc, sounds, "Sound", null, "EventName", "Play_ES2_GUI_ShipDesignScreen_AddSupportModule");
                    s1.SetAttribute("Type", "OnEquipModule");
                    var s2 = Child(doc, sounds, "Sound", null, "EventName", "Play_ES2_GUI_ShipDesignScreen_RemoveModule");
                    s2.SetAttribute("Type", "OnUnequipModule");
                    root.AppendChild(g);
                    added++;
                    // its tooltip line
                    var info = doc.CreateElement("GuiElement");
                    info.SetAttribute("Name", InfoName(k, tier));
                    Child(doc, info, "Title", k.Describe(tier), null, null);
                    root.AppendChild(info);
                }
            for (int tier = 0; tier < 4; tier++)
            {
                if (byName.ContainsKey(EraName(tier))) continue;
                var g = doc.CreateElement("ExtendedGuiElement");
                g.SetAttribute("Name", EraName(tier));
                Child(doc, g, "Title", "Combat Modules (" + ResourceTitle(Strategic[tier]) + ")", null, null);
                Child(doc, g, "Description", EraDescription(tier), null, null);
                var icons = Child(doc, g, "Icons", null, null, null);
                Child(doc, icons, "Icon", null, "Size", "Small").SetAttribute("Path", "Bitmaps/Dynamic/Modules/" + Kinds[0].Icons[tier]);
                root.AppendChild(g);
            }
            foreach (var s in SharedInfo)
            {
                if (byName.ContainsKey(s[0])) continue;
                var g = doc.CreateElement("GuiElement");
                g.SetAttribute("Name", s[0]);
                Child(doc, g, "Title", s[1], null, null);
                root.AppendChild(g);
            }
            return added + AddSmallHangarGui(doc, battlesDir, localize);
        }

        /// <summary>
        /// Small hangars: the vanilla hangar's element, "(Small Hull)". For every GuiElements[Modules...] file: a hangar
        /// whose element lives in a DLC / update file gets its copy there.
        /// </summary>
        internal static int AddSmallHangarGui(XmlDocument doc, string battlesDir, System.Func<string, string> localize)
        {
            var root = doc.DocumentElement;
            var byName = new Dictionary<string, XmlElement>();
            foreach (XmlNode n in root.ChildNodes)
            {
                var e = n as XmlElement;
                if (e != null && e.HasAttribute("Name")) byName[e.GetAttribute("Name")] = e;
            }
            int added = 0;
            foreach (var hangar in HangarNames(battlesDir))
            {
                XmlElement src;
                string name = hangar + SmallSuffix;
                if (byName.ContainsKey(name) || !byName.TryGetValue(hangar, out src)) continue;
                var e = (XmlElement)src.CloneNode(true);
                e.SetAttribute("Name", name);
                foreach (XmlNode n in e.ChildNodes)
                    if (n.Name == "Title")
                    {
                        string t = localize != null ? localize(n.InnerText.Trim()) : null;
                        if (string.IsNullOrEmpty(t) || t.StartsWith("%")) t = hangar.Replace("ModuleSquadron", "");
                        n.InnerText = t + " (Small Hull)";
                    }
                    else if (n.Name == "Description")
                    {
                        string t = localize != null ? localize(n.InnerText.Trim()) : null;
                        if (!string.IsNullOrEmpty(t) && !t.StartsWith("%")) n.InnerText = t;
                    }
                src.ParentNode.InsertAfter(e, src);
                added++;
            }
            return added;
        }

        /// <summary>Names of every vanilla hangar (SquadronModule) in the module files.</summary>
        internal static List<string> HangarNames(string battlesDir)
        {
            var list = new List<string>();
            try
            {
                foreach (var f in Directory.GetFiles(battlesDir, "ModuleDefinitions*.xml"))
                {
                    var doc = new XmlDocument();
                    doc.Load(f);
                    foreach (XmlElement e in doc.GetElementsByTagName("SquadronModule"))
                    {
                        string n = e.GetAttribute("Name");
                        if (!string.IsNullOrEmpty(n) && !n.EndsWith(SmallSuffix) && !list.Contains(n)) list.Add(n);
                    }
                }
            }
            catch { }
            return list;
        }

        // ------------------------------------------------------------------ tooltip layout (PanelFeatureModuleEffectsDefinition.xml)

        /// <summary>A "Combat" section in the Support layout; the small-hangar line in the Squadron layout's SPECIAL.</summary>
        internal static bool RewriteEffectsLayout(XmlDocument doc)
        {
            bool changed = false;
            foreach (XmlNode n in doc.DocumentElement.ChildNodes)
            {
                var def = n as XmlElement;
                if (def == null) continue;
                string defName = def.GetAttribute("Name");
                if (defName == "Support")
                {
                    XmlElement special = null;
                    bool has = false;
                    foreach (XmlNode c in def.ChildNodes)
                    {
                        var ce = c as XmlElement;
                        if (ce == null || ce.Name != "Category") continue;
                        if (ce.GetAttribute("Name") == "CombatGroup") has = true;
                        if (ce.GetAttribute("Name") == "SpecialGroup") special = ce;
                    }
                    if (has) continue;
                    var cat = doc.CreateElement("Category");
                    cat.SetAttribute("Name", "CombatGroup");
                    cat.SetAttribute("Title", "Combat");
                    foreach (var name in CombatInfoNames()) Child(doc, cat, "Special", name, null, null);
                    if (special != null) def.InsertBefore(cat, special); else def.AppendChild(cat);
                    changed = true;
                }
                else if (defName == "Squadron")
                {
                    foreach (XmlNode c in def.ChildNodes)
                    {
                        var ce = c as XmlElement;
                        if (ce == null || ce.Name != "Category" || ce.GetAttribute("Name") != "SpecialGroup") continue;
                        bool has = false;
                        foreach (XmlNode s in ce.ChildNodes) if (s.InnerText == SharedInfo[2][0]) has = true;
                        if (!has) { Child(doc, ce, "Special", SharedInfo[2][0], null, null); changed = true; }
                    }
                }
            }
            return changed;
        }
    }
}
