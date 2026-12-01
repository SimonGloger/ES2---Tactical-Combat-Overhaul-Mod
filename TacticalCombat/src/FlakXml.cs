using System.Collections.Generic;
using System.IO;
using System.Xml;

namespace TacticalCombat
{
    /// <summary>
    /// Flak as its own module (data rewrite at load, pure System.Xml).
    ///  - Every kinetic weapon module that carries a hidden flak slave (ModuleWeaponFlack*) loses it, and a new,
    ///    visible module "ModuleFlak&lt;suffix&gt;" is added: a copy of that flak weapon (360°, Flak range band, same
    ///    targeting of missiles, boarding pods and squadrons) with the kinetic module's costs, level and
    ///    prerequisites (it unlocks together with that kinetic module). Family "Flak".
    ///  - Support slots accept it (category Weapon restricted to weapon type Flack, i.e. only flak).
    ///  - AI templates: one support copy slot per template may take a flak module (no spam).
    ///  - GUI elements: title "Flak (&lt;kinetic module title&gt;)", the kinetic module's icon.
    ///  - TacticalFlakModule descriptor: flak damage x0.35 (it reaches much farther now; 0.5 until v0.73).
    /// </summary>
    internal static class FlakXml
    {
        internal const string Family = "Flak";
        internal const string Prefix = "ModuleFlak";
        internal const string Descriptor = "TacticalFlakModule";
        internal const string BomberDescriptor = "TacticalBomberSizeBonus";

        internal class Source
        {
            public string Kinetic;   // ModuleWeaponKinetic1
            public string FlakName;  // ModuleFlakKinetic1
            public XmlElement KineticElement;
            public XmlElement FlackElement; // the hidden slave's WeaponModule
        }

        internal static string FlakNameFor(string kinetic)
        {
            return Prefix + (kinetic.StartsWith("ModuleWeapon") ? kinetic.Substring("ModuleWeapon".Length) : kinetic);
        }

        // ------------------------------------------------------------------ index of every module file

        private static Dictionary<string, Source> index;
        private static Dictionary<string, XmlElement> flackDefs;

        /// <summary>Reads every vanilla ModuleDefinitions*.xml in the folder (slaves may live in another file).</summary>
        internal static Dictionary<string, Source> Index(string battlesDir)
        {
            if (index != null) return index;
            index = new Dictionary<string, Source>();
            flackDefs = new Dictionary<string, XmlElement>();
            var kinetics = new List<XmlElement>();
            foreach (var f in Directory.GetFiles(battlesDir, "ModuleDefinitions*.xml"))
            {
                var doc = new XmlDocument();
                doc.Load(f);
                foreach (XmlNode n in doc.DocumentElement.ChildNodes)
                {
                    var e = n as XmlElement;
                    if (e == null || e.Name != "WeaponModule") continue;
                    if (e.GetAttribute("Type") == "Flack") flackDefs[e.GetAttribute("Name")] = e;
                    else if (e.GetAttribute("Type") == "Kinetic") kinetics.Add(e);
                }
            }
            foreach (var k in kinetics)
            {
                foreach (XmlNode n in k.ChildNodes)
                {
                    var s = n as XmlElement;
                    XmlElement flack;
                    if (s == null || s.Name != "SlaveModule" || !flackDefs.TryGetValue(s.GetAttribute("Name"), out flack)) continue;
                    string name = k.GetAttribute("Name");
                    index[name] = new Source { Kinetic = name, FlakName = FlakNameFor(name), KineticElement = k, FlackElement = flack };
                    break;
                }
            }
            return index;
        }

        // ------------------------------------------------------------------ module definitions

        /// <summary>Strips the flak slaves from this file's kinetic modules and adds the flak modules after them.</summary>
        internal static int RewriteModules(XmlDocument doc, string battlesDir)
        {
            var sources = Index(battlesDir);
            int added = 0;
            var root = doc.DocumentElement;
            var kinetics = new List<XmlElement>();
            foreach (XmlNode n in root.ChildNodes)
            {
                var e = n as XmlElement;
                if (e != null && e.Name == "WeaponModule" && sources.ContainsKey(e.GetAttribute("Name"))) kinetics.Add(e);
            }
            // bombers: extra damage against bigger ships (TacticalBomberSizeBonus)
            foreach (XmlNode n in root.ChildNodes)
            {
                var e = n as XmlElement;
                if (e == null || e.Name != "SquadronModule" || e.GetAttribute("Type") != "Bomber") continue;
                bool has = false;
                foreach (XmlNode c in e.ChildNodes) if (c.Name == "SimulationDescriptorReference" && ((XmlElement)c).GetAttribute("Name") == BomberDescriptor) has = true;
                if (has) continue;
                var r = doc.CreateElement("SimulationDescriptorReference");
                r.SetAttribute("Name", BomberDescriptor);
                XmlNode anchor = null;
                foreach (XmlNode c in e.ChildNodes) if (c.Name == "SimulationDescriptorReference") anchor = c;
                if (anchor != null) e.InsertAfter(r, anchor); else e.AppendChild(r);
            }
            foreach (var k in kinetics)
            {
                var src = sources[k.GetAttribute("Name")];
                // the kinetic weapon keeps its gun, loses the flak
                var remove = new List<XmlNode>();
                foreach (XmlNode n in k.ChildNodes)
                {
                    var c = n as XmlElement;
                    if (c == null) continue;
                    if (c.Name == "SlaveModule") remove.Add(c);
                    else if (c.Name == "SimulationDescriptorReference" && c.GetAttribute("Name") == "ClassModuleFlakExplication") remove.Add(c);
                }
                foreach (var r in remove) k.RemoveChild(r);
                root.InsertAfter(BuildFlak(doc, src), k);
                added++;
            }
            return added;
        }

        private static XmlElement BuildFlak(XmlDocument doc, Source src)
        {
            var flak = (XmlElement)doc.ImportNode(src.FlackElement, true);
            flak.SetAttribute("Name", src.FlakName);
            flak.RemoveAttribute("IsHidden");
            flak.SetAttribute("Family", Family);
            string level = src.KineticElement.GetAttribute("Level");
            if (!string.IsNullOrEmpty(level)) flak.SetAttribute("Level", level);
            XmlNode first = flak.FirstChild;
            // costs, AI hints and unlock conditions of the kinetic module, in front
            foreach (XmlNode n in src.KineticElement.ChildNodes)
            {
                var c = n as XmlElement;
                if (c == null) continue;
                if (c.Name == "Cost" || c.Name == "TechnologyPrerequisite" || c.Name == "DownloadableContentPrerequisite" ||
                    c.Name == "PathPrerequisite" || c.Name == "FactionPrerequisite" || c.Name == "AffinityPrerequisite")
                    flak.InsertBefore(doc.ImportNode(c, true), first);
            }
            foreach (var situation in new[] { "Missile", "Bomber", "Fighter", "Boarding" }) // the game's AI situation names
            {
                var ai = doc.CreateElement("AIBattleSituations");
                ai.SetAttribute("Situation", situation);
                ai.SetAttribute("Mode", "Against");
                ai.SetAttribute("Value", "1");
                flak.InsertBefore(ai, first);
            }
            foreach (var d in new[] { "ClassModuleFlakExplication", Descriptor })
            {
                var r = doc.CreateElement("SimulationDescriptorReference");
                r.SetAttribute("Name", d);
                // after the existing descriptor references (before the battle actions)
                XmlNode anchor = null;
                foreach (XmlNode n in flak.ChildNodes) if (n.Name == "SimulationDescriptorReference") anchor = n;
                if (anchor != null) flak.InsertAfter(r, anchor); else flak.AppendChild(r);
            }
            return flak;
        }

        // ------------------------------------------------------------------ slots

        /// <summary>A support slot (Slot with RestrictedModuleCategory Support): also takes flak weapons, nothing else.</summary>
        internal static bool AllowFlak(XmlDocument doc, XmlElement slot)
        {
            if (slot.Name != "Slot") return false;
            bool support = false, weapon = false;
            foreach (XmlNode n in slot.ChildNodes)
            {
                if (n.Name != "RestrictedModuleCategory") continue;
                string v = n.InnerText.Trim();
                if (v == "Support") support = true;
                if (v == "Weapon") weapon = true;
            }
            if (!support || weapon) return false;
            var cat = doc.CreateElement("RestrictedModuleCategory");
            cat.InnerText = "Weapon";
            var type = doc.CreateElement("RestrictedWeaponType");
            type.InnerText = "Flack";
            XmlNode after = null;
            foreach (XmlNode n in slot.ChildNodes) if (n.Name == "RestrictedModuleCategory") after = n;
            slot.InsertAfter(cat, after);
            slot.InsertAfter(type, cat);
            return true;
        }

        // ------------------------------------------------------------------ AI templates

        /// <summary>One support copy slot per template may take flak (weight = the strongest other choice).</summary>
        internal static bool AddToTemplate(XmlDocument doc, XmlElement template)
        {
            foreach (XmlNode n in template.ChildNodes)
            {
                var b = n as XmlElement;
                if (b == null || b.Name != "TemplateSlotBinding") continue;
                string slot = b.GetAttribute("SlotName");
                if (!slot.Contains(".Support") || !slot.EndsWith(HullRulesXml.CopySuffix)) continue;
                float weight = 1f;
                foreach (XmlNode m in b.ChildNodes)
                {
                    var me = m as XmlElement;
                    if (me == null || me.Name != "TemplateModule") continue;
                    if (me.GetAttribute("Family") == Family) return false;
                    float w;
                    if (float.TryParse(me.GetAttribute("Weight"), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out w))
                        weight = System.Math.Max(weight, w);
                }
                var flak = doc.CreateElement("TemplateModule");
                flak.SetAttribute("Family", Family);
                flak.SetAttribute("Weight", weight.ToString(System.Globalization.CultureInfo.InvariantCulture));
                b.AppendChild(flak);
                return true;
            }
            return false;
        }

        // ------------------------------------------------------------------ GUI elements

        /// <summary>A GUI element per flak module: the kinetic module's icon, title "Flak (kinetic title)".</summary>
        internal static int RewriteGuiElements(XmlDocument doc, string battlesDir, System.Func<string, string> localize)
        {
            var sources = Index(battlesDir);
            var byName = new Dictionary<string, XmlElement>();
            foreach (XmlNode n in doc.DocumentElement.ChildNodes)
            {
                var e = n as XmlElement;
                if (e != null && e.HasAttribute("Name")) byName[e.GetAttribute("Name")] = e;
            }
            int added = 0;
            foreach (var src in sources.Values)
            {
                XmlElement kinetic;
                if (byName.ContainsKey(src.FlakName) || !byName.TryGetValue(src.Kinetic, out kinetic)) continue;
                var e = (XmlElement)kinetic.CloneNode(true);
                e.SetAttribute("Name", src.FlakName);
                string kTitle = null;
                foreach (XmlNode n in e.ChildNodes)
                {
                    if (n.Name == "Title")
                    {
                        kTitle = localize != null ? localize(n.InnerText.Trim()) : null;
                        if (string.IsNullOrEmpty(kTitle) || kTitle.StartsWith("%")) kTitle = src.Kinetic.Replace("ModuleWeapon", "");
                        n.InnerText = "Flak (" + kTitle + ")";
                    }
                    else if (n.Name == "Description")
                        n.InnerText = "Point defence split off the " + kTitle + " kinetic weapon: shoots down missiles and boarding pods " +
                                      "and fires at fighter and bomber squadrons within its 360° envelope. Fits support slots.";
                    else if (n.Name == "Sounds") { }
                }
                kinetic.ParentNode.InsertAfter(e, kinetic);
                added++;
            }
            return added;
        }

        // ------------------------------------------------------------------ kinetic tooltips: no flak any more

        /// <summary>
        /// SimulationDescriptors[ModuleWeapon].xml / [ModuleDLC1].xml: the kinetic modules' descriptors carry the
        /// flak numbers their tooltips show (FlakDamage, FlakDPSMissile, FlakDPSSquadron, the flak part of their
        /// defensive power) and ClassModuleWeaponKinetic adds a flak fire rate. All removed from the kinetics.
        /// </summary>
        internal static int StripKineticFlak(XmlDocument doc, string battlesDir)
        {
            var sources = Index(battlesDir);
            int removed = 0;
            foreach (XmlElement d in doc.GetElementsByTagName("SimulationDescriptor"))
            {
                string name = d.GetAttribute("Name");
                if (!sources.ContainsKey(name) && name != "ClassModuleWeaponKinetic") continue;
                var drop = new List<XmlNode>();
                foreach (XmlNode n in d.ChildNodes)
                {
                    var c = n as XmlElement;
                    if (c == null) continue;
                    string target = c.GetAttribute("TargetProperty");
                    bool flak = target.StartsWith("Flak") || target == "EfficiencyAgainstSquadron" ||
                                (target == "DefensiveMilitaryPower" && c.GetAttribute("Left").Contains("Flak"));
                    if (flak && (c.Name == "Modifier" || c.Name == "BinaryModifier")) drop.Add(c);
                }
                foreach (var n in drop) { d.RemoveChild(n); removed++; }
            }
            return removed;
        }

        // ------------------------------------------------------------------ GUI: flak subcategory, flak text

        /// <summary>GuiElements[SubCategories].xml: the weapon subcategory of the flak modules (tooltip line, tech-tree icon).</summary>
        internal static bool AddSubCategory(XmlDocument doc)
        {
            const string name = "SubCategoryModuleWeaponFlack";
            foreach (XmlNode n in doc.DocumentElement.ChildNodes)
                if (n is XmlElement && ((XmlElement)n).GetAttribute("Name") == name) return false;
            var e = doc.CreateElement("ExtendedGuiElement");
            e.SetAttribute("Name", name);
            var t = doc.CreateElement("Title");
            t.InnerText = "Flak";
            e.AppendChild(t);
            var icons = doc.CreateElement("Icons");
            var icon = doc.CreateElement("Icon");
            icon.SetAttribute("Size", "Small");
            icon.SetAttribute("Path", "WeaponTypeKinetic");
            icons.AppendChild(icon);
            e.AppendChild(icons);
            var c = doc.CreateElement("Color");
            c.SetAttribute("Red", "255"); c.SetAttribute("Green", "255"); c.SetAttribute("Blue", "255"); c.SetAttribute("Alpha", "255");
            e.AppendChild(c);
            doc.DocumentElement.AppendChild(e);
            return true;
        }

        /// <summary>The flak explanation in tooltips: a module of its own now, not part of a kinetic weapon.</summary>
        internal static void RewriteFlakText(XmlDocument doc, float range)
        {
            foreach (XmlNode n in doc.DocumentElement.ChildNodes)
            {
                var e = n as XmlElement;
                if (e == null || e.GetAttribute("Name") != "ClassModuleFlakExplication") continue;
                foreach (XmlNode c in e.ChildNodes)
                    if (c.Name == "Title")
                        c.InnerText = "Point-defence module (support slot): targets incoming missiles, BEBs, boarding pods and squadrons all around the ship, out to " +
                                      range.ToString("0", System.Globalization.CultureInfo.InvariantCulture) + ".";
            }
        }

        // ------------------------------------------------------------------ descriptors

        internal static void AddDescriptor(XmlDocument doc)
        {
            foreach (XmlElement e in doc.GetElementsByTagName("SimulationDescriptor"))
                if (e.GetAttribute("Name") == Descriptor) return;
            var d = doc.CreateElement("SimulationDescriptor");
            d.SetAttribute("Name", Descriptor);
            d.SetAttribute("Type", Descriptor);
            var m = doc.CreateElement("Modifier");
            m.SetAttribute("TargetProperty", "Damage");
            m.SetAttribute("Operation", "Multiplication");
            m.SetAttribute("Value", "0.35");
            m.SetAttribute("Priority", "3"); // after the flak weapon's own damage
            m.SetAttribute("TooltipHidden", "true");
            d.AppendChild(m);
            doc.DocumentElement.AppendChild(d);
            // bombers: +15% against medium, +30% against large ships (large also covers motherships and juggernauts)
            var b = doc.CreateElement("SimulationDescriptor");
            b.SetAttribute("Name", BomberDescriptor);
            b.SetAttribute("Type", BomberDescriptor);
            foreach (var kv in new[] { new[] { "DamageAgainstMediumShipsModifier", "1.15" }, new[] { "DamageAgainstLargeShipsModifier", "1.3" } })
            {
                var bm = doc.CreateElement("Modifier");
                bm.SetAttribute("TargetProperty", kv[0]);
                bm.SetAttribute("Operation", "Multiplication");
                bm.SetAttribute("Value", kv[1]);
                bm.SetAttribute("TooltipHidden", "true");
                b.AppendChild(bm);
            }
            doc.DocumentElement.AppendChild(b);
        }
    }
}
