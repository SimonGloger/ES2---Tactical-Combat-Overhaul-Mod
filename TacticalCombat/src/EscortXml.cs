using System.Collections.Generic;
using System.Globalization;
using System.Xml;

namespace TacticalCombat
{
    /// <summary>
    /// Escort utility modules (data rewrite at load, pure System.Xml). Support modules for small hulls only, at most
    /// one per ship, each taking a support slot and its twin. Tiers 0-3 (5 / 10 / 15 / 20 %, flotilla damage
    /// 2 / 4 / 6 / 8 %); tier 0 costs production only, tiers 1-3 one strategic resource. Unlocked with the hull
    /// improvement technologies that open the hulls' strategic-resource slots. The effects themselves are applied in
    /// battle by EscortAuras; the modules only carry their identity (name) and costs.
    /// </summary>
    internal static class EscortXml
    {
        internal const string Prefix = "ModuleEscort";
        internal const string PackTarget = "Pack"; // Pack Lead modules: every effect but Flotilla, for the whole pack
        internal const string ClassDescriptor = "ModuleEscort";

        internal class Effect
        {
            public string Key, Title, Text;
            public bool GroupA; // Titanium / Adamantian / Orichalcix (else Hyperium / Antimatter / Quadrinix)
            public string[] Targets; // "Ally" (escorted ship), "Self" (the escort), "Flotilla"
            public string[] Icons;   // per tier
            public int MinTier;      // lower tiers do not exist
            public int[] Values;     // per tier percent (null: the shared Percent table)
        }

        private static string[] Repeat(string s) { return new[] { s, s, s, s }; }

        internal static readonly Effect[] Effects =
        {
            new Effect { Key = "ShieldRecharge", Title = "Shield Recharge", Text = "{0}% of maximum shield restored every turn", GroupA = false, Targets = new[] { "Ally" },
                         Icons = Repeat("ModuleSupportSquadronDefenseEnhancer1Strategic3Small") },
            new Effect { Key = "HullRecharge", Title = "Hull Repair", Text = "{0}% of maximum hull restored every turn", GroupA = true, Targets = new[] { "Ally" },
                         Icons = Repeat("ModuleSupportSquadronDefenseEnhancer1Strategic3Small") },
            new Effect { Key = "Kinetic", Title = "Kinetic Damage", Text = "+{0}% kinetic weapon damage", GroupA = true, Targets = new[] { "Ally", "Self" },
                         Icons = new[] { "ModuleSupportProjectileEnhancer1", "ModuleSupportProjectileEnhancer2Strategic1", "ModuleSupportProjectileEnhancer3Strategic3", "ModuleSupportProjectileEnhancer4Strategic5" } },
            new Effect { Key = "Energy", Title = "Energy Damage", Text = "+{0}% energy weapon damage", GroupA = false, Targets = new[] { "Ally", "Self" },
                         Icons = new[] { "ModuleSupportEnergyEnhancer1", "ModuleSupportEnergyEnhancer2Strategic2", "ModuleSupportEnergyEnhancer3Strategic4", "ModuleSupportEnergyEnhancer4Strategic6" } },
            new Effect { Key = "Accuracy", Title = "Weapon Accuracy", Text = "+{0}% weapon accuracy", GroupA = false, Targets = new[] { "Ally", "Self" },
                         Icons = new[] { "ModuleSupportEnergyEnhancer1", "ModuleSupportEnergyEnhancer2Strategic2", "ModuleSupportEnergyEnhancer3Strategic4", "ModuleSupportEnergyEnhancer4Strategic6" } },
            new Effect { Key = "Squadron", Title = "Squadron Damage", Text = "+{0}% squadron damage", GroupA = true, Targets = new[] { "Ally", "Self" },
                         Icons = Repeat("ModuleSupportSquadronOffenseEnhancer1Strategic4Small") },
            new Effect { Key = "TurnAngle", Title = "Turn Angle", Text = "+{0}% turn angle (movement arc and end facing)", GroupA = false, Targets = new[] { "Ally" },
                         Icons = Repeat("ModuleSupportFlakEnhancer1Small") },
            new Effect { Key = "MoveRange", Title = "Combat Movement Range", Text = "+{0}% movement range per turn", GroupA = false, Targets = new[] { "Ally" },
                         Icons = Repeat("ModuleSupportFlakEnhancer1Small") },
            new Effect { Key = "Flotilla", Title = "Flotilla Damage", Text = "+{0}% damage for every ship that started in its flotilla", GroupA = true, Targets = new[] { "Flotilla" },
                         Icons = new[] { "ModuleSupportProjectileEnhancer1", "ModuleSupportProjectileEnhancer2Strategic1", "ModuleSupportProjectileEnhancer3Strategic3", "ModuleSupportProjectileEnhancer4Strategic5" } },
            new Effect { Key = "WeaponRange", Title = "Weapon Range", Text = "+{0}% weapon range", GroupA = false, Targets = new[] { "Ally", "Self" },
                         Icons = new[] { "ModuleSupportProjectileEnhancer1", "ModuleSupportProjectileEnhancer2Strategic1", "ModuleSupportProjectileEnhancer3Strategic3", "ModuleSupportProjectileEnhancer4Strategic5" } },
            // tiers 1-3 only (Hyperium / Antimatter / Quadrinix): squadrons of the escorted ship, the escort or the pack fly farther
            new Effect { Key = "SquadronRange", Title = "Squadron Range", Text = "+{0}% squadron movement range per turn", GroupA = false, Targets = new[] { "Ally", "Self" },
                         MinTier = 1, Values = new[] { 0, 30, 40, 50 }, Icons = Repeat("ModuleSupportSquadronOffenseEnhancer1Strategic4Small") },
        };

        internal static readonly int[] Percent = { 5, 10, 15, 20 };
        internal static readonly int[] FlotillaPercent = { 2, 4, 6, 8 };
        private static readonly int[] Production = { 30, 45, 60, 75 };

        internal static int PercentOf(Effect e, int tier) { return e.Values != null ? e.Values[tier] : e.Key == "Flotilla" ? FlotillaPercent[tier] : Percent[tier]; }

        /// <summary>The targets of an effect: its escort targets, plus the pack version (all but Flotilla).</summary>
        internal static string[] TargetsOf(Effect e)
        {
            if (e.Key == "Flotilla") return e.Targets;
            var t = new string[e.Targets.Length + 1];
            System.Array.Copy(e.Targets, t, e.Targets.Length);
            t[e.Targets.Length] = PackTarget;
            return t;
        }

        /// <summary>boosted: on a Support class ship (+50%, rounded).</summary>
        internal static int PercentOf(Effect e, int tier, bool boosted)
        {
            int p = PercentOf(e, tier);
            return boosted ? (int)System.Math.Round(p * SupportHull.EscortFactor, System.MidpointRounding.AwayFromZero) : p;
        }

        internal static string Name(Effect e, string target, int tier) { return Prefix + e.Key + target + "T" + tier; }

        /// <summary>Parse a module name: effect, target and tier. False if it is not an escort module.</summary>
        internal static bool Parse(string name, out Effect effect, out string target, out int tier)
        {
            effect = null; target = null; tier = -1;
            if (string.IsNullOrEmpty(name) || !name.StartsWith(Prefix)) return false;
            foreach (var e in Effects)
                foreach (var t in TargetsOf(e))
                    for (int i = e.MinTier; i < 4; i++)
                        if (name == Name(e, t, i)) { effect = e; target = t; tier = i; return true; }
            return false;
        }

        internal static string StrategicOf(Effect e, int tier)
        {
            if (tier <= 0) return null;
            int n = e.GroupA ? 2 * tier - 1 : 2 * tier; // 1/3/5 or 2/4/6
            return "Strategic" + n;
        }

        internal static string TechnologyOf(Effect e, int tier)
        {
            // Military quadrant eras 2-5 (the faction hull improvements come in exclusive pairs)
            return "TechnologyStageMilitary" + (2 + System.Math.Max(0, System.Math.Min(3, tier)));
        }

        internal static string TargetText(string target)
        {
            return target == "Self" ? "for the escort itself" : target == "Flotilla" ? "for its whole starting flotilla"
                 : target == PackTarget ? "for every ship of its pack (itself included)" : "for the escorted ship";
        }

        internal static string Title(Effect e, string target, int tier)
        {
            string res = ShipModsXml.ResourceTitle(StrategicOf(e, tier));
            if (target == PackTarget) return res + " Pack Lead: " + e.Title;
            string who = target == "Self" ? " (Escort)" : target == "Ally" && e.Targets.Length > 1 ? " (Escorted)" : "";
            return res + " Escort: " + e.Title + who;
        }

        internal static string Description(Effect e, string target, int tier)
        {
            if (target == PackTarget)
                return string.Format(CultureInfo.InvariantCulture, e.Text, PercentOf(e, tier)) + " " + TargetText(target) +
                       ", while this small ship leads a pack (in battle: Shift + click small ships together, up to " + Squads.PackShips + " ships). " +
                       "A ship with this module leads its pack (a random one if several have one); only one Pack Lead module works per pack. " +
                       "Takes a support slot and its twin (the twin must stay empty). One per ship.";
            return string.Format(CultureInfo.InvariantCulture, e.Text, PercentOf(e, tier)) + " " + TargetText(target) +
                   ", while this small ship escorts another ship. Takes a support slot and its twin (the twin must stay empty). " +
                   "One per ship; the same effect type does not stack on a ship, different types do.";
        }

        // ------------------------------------------------------------------ tooltip: ESCORT section

        internal const string InfoPrefix = "TacticalEscortInfo";

        internal static string InfoName(Effect e, string target, int tier) { return InfoPrefix + e.Key + target + "T" + tier; }

        /// <summary>Lines every escort module shows under its effect: descriptor name, text.</summary>
        internal static readonly string[][] SharedInfo =
        {
            new[] { InfoPrefix + "When", "Works while this ship escorts a medium or large ship (in battle: Shift + click)" },
            new[] { InfoPrefix + "Small", "Small hulls only" },
            new[] { InfoPrefix + "Twin", "Takes a support slot and its twin; the twin slot must stay empty" },
            new[] { InfoPrefix + "OneAura", "Escort effects of the same type do not stack on a ship; different types do" },
        };

        /// <summary>Lines a Pack Lead module shows instead of the escort ones (the small-hull and twin lines are shared).</summary>
        internal static readonly string[][] PackInfo =
        {
            new[] { InfoPrefix + "PackWhen", "Works while this ship leads a pack of small ships (in battle: Shift + click small ships together, up to 5)" },
            new[] { InfoPrefix + "PackOne", "The ship with this module leads its pack; only one Pack Lead module works per pack" },
        };

        internal static List<string> AllInfoNames()
        {
            var list = new List<string>();
            foreach (var e in Effects)
                foreach (var t in TargetsOf(e))
                    for (int tier = e.MinTier; tier < 4; tier++) list.Add(InfoName(e, t, tier));
            foreach (var info in SharedInfo) list.Add(info[0]);
            foreach (var info in PackInfo) list.Add(info[0]);
            return list;
        }

        /// <summary>
        /// PanelFeatureModuleEffectsDefinition.xml (the layout of module tooltips): an "Escort" section in the
        /// Support layout, before SPECIAL, listing the info descriptors (each module shows only the ones it has).
        /// </summary>
        internal static bool RewriteEffectsLayout(XmlDocument doc)
        {
            foreach (XmlNode n in doc.DocumentElement.ChildNodes)
            {
                var def = n as XmlElement;
                if (def == null || def.GetAttribute("Name") != "Support") continue;
                XmlElement special = null;
                foreach (XmlNode c in def.ChildNodes)
                {
                    var ce = c as XmlElement;
                    if (ce == null || ce.Name != "Category") continue;
                    if (ce.GetAttribute("Name") == "EscortGroup") return false;
                    if (ce.GetAttribute("Name") == "SpecialGroup") special = ce;
                }
                var cat = doc.CreateElement("Category");
                cat.SetAttribute("Name", "EscortGroup");
                cat.SetAttribute("Title", "Escort / Pack");
                foreach (var name in AllInfoNames())
                {
                    var sp = doc.CreateElement("Special");
                    sp.InnerText = name;
                    cat.AppendChild(sp);
                }
                if (special != null) def.InsertBefore(cat, special);
                else def.AppendChild(cat);
                return true;
            }
            return false;
        }

        // ------------------------------------------------------------------ module definitions (ModuleDefinitions[Support].xml)

        internal static int AddModules(XmlDocument doc)
        {
            var root = doc.DocumentElement;
            foreach (XmlNode n in root.ChildNodes)
                if (n is XmlElement && ((XmlElement)n).GetAttribute("Name").StartsWith(Prefix)) return 0; // already there
            int added = 0;
            foreach (var e in Effects)
                foreach (var t in TargetsOf(e))
                    for (int tier = e.MinTier; tier < 4; tier++)
                    {
                        var m = doc.CreateElement("SupportModule");
                        m.SetAttribute("Name", Name(e, t, tier));
                        m.SetAttribute("Family", Prefix + e.Key + t);
                        m.SetAttribute("Level", (tier + 1).ToString(CultureInfo.InvariantCulture));
                        if (StrategicOf(e, tier) != null) m.SetAttribute("GuiCategory", "Category" + StrategicOf(e, tier)); // strategic tint
                        Child(doc, m, "Cost", Production[tier].ToString(CultureInfo.InvariantCulture), "ResourceName", "SystemProduction");
                        string strategic = StrategicOf(e, tier);
                        if (strategic != null)
                        {
                            var c = Child(doc, m, "Cost", "1", "ResourceName", strategic);
                            c.SetAttribute("Instant", "true");
                        }
                        Child(doc, m, "TechnologyPrerequisite", TechnologyOf(e, tier), "Flags", "Edition");
                        Child(doc, m, "PathPrerequisite", "ClassShip,ShipSizeSmall", "Flags", "Edition");
                        var one = Child(doc, m, "PathPrerequisite", "ClassShip/ClassSection/ClassModule," + ClassDescriptor, "Flags", "NoMoreThanOneModuleOfThisType,Edition,Disable"); // vanilla failure text
                        one.SetAttribute("Inverted", "true");
                        Child(doc, m, "SimulationDescriptorReference", null, "Name", "ClassModuleSupport");
                        Child(doc, m, "SimulationDescriptorReference", null, "Name", "ClassModuleOnlyOnePerShip");
                        if (strategic != null) Child(doc, m, "SimulationDescriptorReference", null, "Name", "ModuleTypeStrategic");
                        Child(doc, m, "SimulationDescriptorReference", null, "Name", ClassDescriptor);
                        // tooltip lines (ESCORT section, see RewriteEffectsLayout)
                        Child(doc, m, "SimulationDescriptorReference", null, "Name", InfoName(e, t, tier));
                        if (t == PackTarget)
                        {
                            foreach (var info in PackInfo) Child(doc, m, "SimulationDescriptorReference", null, "Name", info[0]);
                            Child(doc, m, "SimulationDescriptorReference", null, "Name", SharedInfo[1][0]);
                            Child(doc, m, "SimulationDescriptorReference", null, "Name", SharedInfo[2][0]);
                        }
                        else foreach (var info in SharedInfo) Child(doc, m, "SimulationDescriptorReference", null, "Name", info[0]);
                        root.AppendChild(m);
                        added++;
                    }
            // tech tree: one "Escort Modules" entry per unlocking technology and strategic resource (never equippable)
            foreach (var s in Summaries())
            {
                var m = doc.CreateElement("SupportModule");
                m.SetAttribute("Name", s.Name);
                m.SetAttribute("Family", SummaryPrefix);
                m.SetAttribute("Level", "1");
                m.SetAttribute("GuiCategory", "CategoryStrategic" + s.Strategic);
                Child(doc, m, "TechnologyPrerequisite", s.Technology, "Flags", "Edition");
                Child(doc, m, "PathPrerequisite", "ClassShip,TacticalNeverEquip", "Flags", "Edition"); // no ship has this tag
                Child(doc, m, "SimulationDescriptorReference", null, "Name", "ClassModuleSupport");
                root.AppendChild(m);
            }
            return added;
        }

        // ------------------------------------------------------------------ tech-tree summaries

        internal const string SummaryPrefix = "ModuleEscortSummary";

        internal class Summary
        {
            public string Name, Technology;
            public int Strategic; // 1..6
        }

        /// <summary>Hull1 (T0 + Titanium T1), Hull2 (Hyperium), Hull3 (Adamantian), Hull4 (Antimatter), Hull5 (Orichalcix, Quadrinix).</summary>
        internal static List<Summary> Summaries()
        {
            var list = new List<Summary>();
            for (int s = 1; s <= 6; s++)
            {
                string tech = "TechnologyStageMilitary" + (2 + (s + 1) / 2); // same era as the tier of that resource
                list.Add(new Summary { Name = SummaryPrefix + "S" + s, Technology = tech, Strategic = s });
            }
            return list;
        }

        private static readonly string[] StrategicNames = { "", "Titanium", "Hyperium", "Adamantian", "Antimatter", "Orichalcix", "Quadrinix" };

        private static string SummaryDescription(Summary s)
        {
            int tier = (s.Strategic + 1) / 2;
            bool groupA = s.Strategic % 2 == 1;
            var sb = new System.Text.StringBuilder();
            if (s.Strategic == 1)
                sb.Append("Basic escort modules (no strategic resource, 5%, flotilla damage 2%): every type.\n");
            sb.Append(StrategicNames[s.Strategic]).Append(" escort modules:");
            foreach (var e in Effects)
                if (e.GroupA == groupA && tier >= e.MinTier)
                    sb.Append("\n - ").Append(e.Title).Append(" ").Append(PercentOf(e, tier)).Append('%')
                      .Append(e.Targets.Length > 1 ? " (escort or escorted ship)" : e.Targets[0] == "Flotilla" ? " (whole flotilla)" : "");
            sb.Append("\nEach also as a Pack Lead module (whole pack; not Flotilla Damage).");
            sb.Append("\nSmall hulls only, one per ship; each takes a support slot and its twin.");
            return sb.ToString();
        }

        private static XmlElement Child(XmlDocument doc, XmlElement parent, string name, string text, string attr, string value)
        {
            var c = doc.CreateElement(name);
            if (attr != null) c.SetAttribute(attr, value);
            if (text != null) c.InnerText = text;
            parent.AppendChild(c);
            return c;
        }

        // ------------------------------------------------------------------ descriptors (SimulationDescriptors[Module].xml)

        /// <summary>The module class tag, and the battle auras EscortAuras puts on ships (one per effect and percentage).</summary>
        internal static void AddDescriptors(XmlDocument doc)
        {
            var root = doc.DocumentElement;
            foreach (XmlElement e in doc.GetElementsByTagName("SimulationDescriptor"))
                if (e.GetAttribute("Name") == ClassDescriptor) return;
            var cls = doc.CreateElement("SimulationDescriptor");
            cls.SetAttribute("Name", ClassDescriptor);
            cls.SetAttribute("Type", ClassDescriptor);
            root.AppendChild(cls);
            // bare descriptors whose GUI titles are the module tooltip's ESCORT lines
            foreach (var name in AllInfoNames())
            {
                var info = doc.CreateElement("SimulationDescriptor");
                info.SetAttribute("Name", name);
                info.SetAttribute("Type", name);
                root.AppendChild(info);
            }
            var seen = new HashSet<string>();
            foreach (var e in Effects)
                for (int step = 0; step < 8; step++)
                {
                    int tier = step % 4;
                    if (tier < e.MinTier) continue;
                    int pct = PercentOf(e, tier, step >= 4);
                    string aura = AuraName(e.Key, pct);
                    if (aura == null || !seen.Add(aura)) continue;
                    float v = pct / 100f;
                    var d = doc.CreateElement("SimulationDescriptor");
                    d.SetAttribute("Name", aura);
                    d.SetAttribute("Type", aura);
                    switch (e.Key)
                    {
                        case "Kinetic": Mod(doc, d, "DamageKinetic", "Addition", v, "ClassShip"); break;
                        case "Energy": Mod(doc, d, "DamageEnergy", "Addition", v, "ClassShip"); break;
                        case "Flotilla": Mod(doc, d, "Damage", "Addition", v, "ClassShip"); break;
                        case "Accuracy": Mod(doc, d, "Accuracy", "Percent", v, "ClassShip/ClassSection/ClassModuleWeapon"); break;
                        case "Squadron": Mod(doc, d, "Damage", "Percent", v, "ClassShip/ClassSection/ClassModuleSquadron"); break;
                    }
                    root.AppendChild(d);
                }
        }

        /// <summary>Descriptor name of a property aura (null for effects handled in code: recharge, movement, range).</summary>
        internal static string AuraName(string effectKey, int percent)
        {
            switch (effectKey)
            {
                case "Kinetic": case "Energy": case "Flotilla": case "Accuracy": case "Squadron":
                    return "TacticalEscortAura" + effectKey + percent;
                default: return null;
            }
        }

        private static void Mod(XmlDocument doc, XmlElement d, string prop, string op, float value, string path)
        {
            var m = doc.CreateElement("Modifier");
            m.SetAttribute("TargetProperty", prop);
            m.SetAttribute("Operation", op);
            m.SetAttribute("Value", value.ToString(CultureInfo.InvariantCulture));
            m.SetAttribute("Path", path);
            d.AppendChild(m);
        }

        // ------------------------------------------------------------------ GUI elements (GuiElements[Modules].xml)

        internal static int AddGuiElements(XmlDocument doc)
        {
            var root = doc.DocumentElement;
            var existing = new HashSet<string>();
            foreach (XmlNode n in root.ChildNodes)
                if (n is XmlElement) existing.Add(((XmlElement)n).GetAttribute("Name"));
            int added = 0;
            foreach (var e in Effects)
                foreach (var t in TargetsOf(e))
                    for (int tier = e.MinTier; tier < 4; tier++)
                    {
                        string name = Name(e, t, tier);
                        if (existing.Contains(name)) continue;
                        var g = doc.CreateElement("ExtendedGuiElement");
                        g.SetAttribute("Name", name);
                        Child(doc, g, "Title", Title(e, t, tier), null, null);
                        Child(doc, g, "Description", Description(e, t, tier), null, null);
                        var icons = Child(doc, g, "Icons", null, null, null);
                        var icon = Child(doc, icons, "Icon", null, "Size", "Small");
                        icon.SetAttribute("Path", "Bitmaps/Dynamic/Modules/" + e.Icons[tier]);
                        var sounds = Child(doc, g, "Sounds", null, null, null);
                        var s1 = Child(doc, sounds, "Sound", null, "EventName", "Play_ES2_GUI_ShipDesignScreen_AddSupportModule");
                        s1.SetAttribute("Type", "OnEquipModule");
                        var s2 = Child(doc, sounds, "Sound", null, "EventName", "Play_ES2_GUI_ShipDesignScreen_RemoveModule");
                        s2.SetAttribute("Type", "OnUnequipModule");
                        root.AppendChild(g);
                        added++;
                    }
            foreach (var e in Effects)
                foreach (var t in TargetsOf(e))
                    for (int tier = e.MinTier; tier < 4; tier++)
                    {
                        string name = InfoName(e, t, tier);
                        if (existing.Contains(name)) continue;
                        var g = doc.CreateElement("GuiElement");
                        g.SetAttribute("Name", name);
                        Child(doc, g, "Title", string.Format(CultureInfo.InvariantCulture, e.Text, PercentOf(e, tier)) + " " + TargetText(t), null, null);
                        root.AppendChild(g);
                        added++;
                    }
            var allShared = new List<string[]>(SharedInfo);
            allShared.AddRange(PackInfo);
            foreach (var info in allShared)
            {
                if (existing.Contains(info[0])) continue;
                var g = doc.CreateElement("GuiElement");
                g.SetAttribute("Name", info[0]);
                Child(doc, g, "Title", info[1], null, null);
                root.AppendChild(g);
                added++;
            }
            foreach (var s in Summaries())
            {
                if (existing.Contains(s.Name)) continue;
                int tier = (s.Strategic + 1) / 2;
                var g = doc.CreateElement("ExtendedGuiElement");
                g.SetAttribute("Name", s.Name);
                Child(doc, g, "Title", "Escort Modules (" + (s.Strategic == 1 ? "Basic and " : "") + StrategicNames[s.Strategic] + ")", null, null);
                Child(doc, g, "Description", SummaryDescription(s), null, null);
                var icons = Child(doc, g, "Icons", null, null, null);
                var icon = Child(doc, icons, "Icon", null, "Size", "Small");
                icon.SetAttribute("Path", "Bitmaps/Dynamic/Modules/" + (s.Strategic % 2 == 1 ? "ModuleSupportProjectileEnhancer1" : "ModuleSupportEnergyEnhancer1"));
                root.AppendChild(g);
                added++;
            }
            return added;
        }
    }
}
