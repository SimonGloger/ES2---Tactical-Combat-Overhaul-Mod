using System;
using System.Collections.Generic;
using System.Globalization;
using System.Xml;

namespace TacticalCombat
{
    /// <summary>
    /// Ship design rules, applied by rewriting the game's XML data as it is loaded (no game files are changed).
    /// Pure System.Xml so it can be tested outside the game.
    ///
    /// Hulls (HullDefinitions*.xml), every slot of every hull:
    ///  - doubled: a copy "&lt;slot&gt;B" is appended to the same section,
    ///  - both copies at half strength (TacticalHalfSlot: module Multiplier x0.5) and half slot unlock cost,
    ///  - firing arcs by slot type:  Core front 70, Prow (N) front 70, Stern (S) back 90,
    ///    Beam (NE/E/SE) side 100 (original = starboard, copy = port; mirrored for SW/W/NW), Heavy (large) front 270,
    ///  - Core, Prow and Heavy get +50% range (TacticalLongRange, handled by the mod's targeting).
    /// AI templates (ShipDesignTemplateDefinitions*.xml): every slot binding is duplicated for the copy slot.
    /// Descriptors (SimulationDescriptors[Module].xml): TacticalHalfSlot and TacticalLongRange are added.
    /// </summary>
    internal static class HullRulesXml
    {
        internal const string HalfSlot = "TacticalHalfSlot";
        internal const string LongRange = "TacticalLongRange";
        internal const string CopySuffix = "B";
        internal const string MountSuffix = "#B";

        internal class Stats
        {
            public int Hulls, Slots, Copies, Arcs, Templates, Bindings, SectorSlots, Mounts, FlakSlots, FlakTemplates, FlakModules, FlakGui, EscortModules, EscortGui, FlakStripped, CombatModules, SmallHangars, SquadronSlots;
            public override string ToString()
            {
                return "hulls " + Hulls + ", slots " + Slots + ", copies " + Copies + ", arcs rewritten " + Arcs +
                       ", templates " + Templates + ", bindings added " + Bindings + ", sector slots " + SectorSlots + ", copied mounts " + Mounts +
                       ", flak support slots " + FlakSlots + ", flak AI templates " + FlakTemplates + ", flak modules " + FlakModules + ", flak GUI elements " + FlakGui + ", escort modules " + EscortModules + ", escort GUI elements " + EscortGui + ", kinetic flak lines removed " + FlakStripped +
                       ", combat modules " + CombatModules + ", small hangars " + SmallHangars + ", small squadron slots " + SquadronSlots;
            }
        }

        private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        // ------------------------------------------------------------------ hulls

        internal static void RewriteHulls(XmlDocument doc, Stats stats)
        {
            foreach (XmlElement hull in doc.GetElementsByTagName("HullDefinition"))
            {
                stats.Hulls++;
                bool small = ShipModsXml.IsSmallHull(hull);
                foreach (XmlNode layoutNode in hull.GetElementsByTagName("ShipDesignLayout"))
                {
                    foreach (XmlNode pattern in layoutNode.ChildNodes)
                    {
                        if (!(pattern is XmlElement) || !pattern.Name.StartsWith("SectionPattern")) continue;
                        // Collect every section's own slots first: side copies are moved into the mirrored section.
                        var work = new List<KeyValuePair<XmlElement, List<XmlElement>>>();
                        foreach (XmlNode sectionNode in pattern.ChildNodes)
                        {
                            var section = sectionNode as XmlElement;
                            if (section == null || (section.Name != "CoreSection" && section.Name != "Section")) continue;
                            var own = new List<XmlElement>();
                            foreach (XmlNode n in section.ChildNodes)
                                if (n is XmlElement && IsSlotElement(n.Name)) own.Add((XmlElement)n);
                            work.Add(new KeyValuePair<XmlElement, List<XmlElement>>(section, own));
                        }
                        foreach (var w in work) RewriteSection(doc, w.Key, w.Value, stats, small);
                        AddSectorSlots(doc, (XmlElement)pattern, stats);
                    }
                }
            }
        }

        /// <summary>Names of heavy slots seen in the hull files (not doubled; templates skip their copies).</summary>
        internal static readonly HashSet<string> HeavySlotNames = new HashSet<string>();

        /// <summary>Slot elements: "Slot", and "WeaponSlot" (large weapon slots).</summary>
        internal static bool IsSlotElement(string name) { return name == "Slot" || name == "WeaponSlot"; }

        private static void RewriteSection(XmlDocument doc, XmlElement section, List<XmlElement> originals, Stats stats, bool small)
        {
            string sectionName = section.GetAttribute("Name");
            foreach (var original in originals)
            {
                var slot = original;
                stats.Slots++;
                // before copying: the copy gets these too
                if (small && ShipModsXml.AllowSquadron(doc, ref slot)) stats.SquadronSlots++; // small hangars (may replace the element)
                if (FlakXml.AllowFlak(doc, slot)) stats.FlakSlots++;
                string kind = Kind(sectionName, slot);
                if (kind == "Heavy")
                {
                    // Heavy (large) slots are not doubled: one slot at full strength and cost, front arc 270, long range.
                    HeavySlotNames.Add(slot.GetAttribute("Name"));
                    if (HasLineOfSight(slot))
                    {
                        RewriteArcs(doc, slot, kind, false);
                        stats.Arcs++;
                        AddModifier(doc, slot, LongRange);
                    }
                    continue;
                }
                var copy = (XmlElement)slot.CloneNode(true);
                copy.SetAttribute("Name", slot.GetAttribute("Name") + CopySuffix);
                if (HasLineOfSight(slot))
                {
                    RewriteArcs(doc, slot, kind, false);
                    RewriteArcs(doc, copy, kind, true);
                    stats.Arcs += 2;
                    // A copy that would use the same gun mount as its original gets its own mount name ("#B");
                    // the mod clones that mount on the ship model and places both guns side by side at half size.
                    var originalMounts = new HashSet<string>();
                    foreach (XmlElement v in slot.GetElementsByTagName("VisualSlot")) originalMounts.Add(v.GetAttribute("Name"));
                    foreach (XmlElement v in copy.GetElementsByTagName("VisualSlot"))
                    {
                        string m = v.GetAttribute("Name");
                        if (originalMounts.Contains(m)) { v.SetAttribute("Name", m + MountSuffix); stats.Mounts++; }
                    }
                }
                foreach (var s in new[] { slot, copy })
                {
                    AddModifier(doc, s, HalfSlot);
                    if (HasLineOfSight(slot) && (kind == "Core" || kind == "Prow" || kind == "Heavy")) AddModifier(doc, s, LongRange);
                    HalveCosts(s);
                    HalveEffectMultiplier(s);
                }
                // Copies of side slots go to the mirrored section (E -> W, NE -> NW, SE -> SW and back): one gun per side.
                // Appended after all original slots there: existing slot indices stay valid.
                var target = MirrorSectionElement(section) ?? section;
                target.AppendChild(copy);
                stats.Copies++;
            }
        }

        // ------------------------------------------------------------------ ship sector defences

        internal const string SectorDefense = "TacticalSectorDefense";
        internal const string SectorSlotPrefix = "SectorDefense";
        internal static readonly string[] Sectors = { "N", "E", "S", "W", "T", "B" };

        /// <summary>
        /// Every hull: 2 defence slots in each of SectionN, SectionE, SectionS, SectionW ("SectorDefenseN1"...), and
        /// 2 each for the top and bottom ("SectorDefenseT1", "SectorDefenseB1"...) in the CoreSection (no top or bottom
        /// section exists; hits there go to the core after the pool).
        /// Half strength, with the hull's usual slot multiplier (e.g. MultiplierX2 on medium hulls). Their modules
        /// do not add to the ship's health, shields or absorption (TacticalSectorDefense subtracts it again);
        /// the mod puts their health and shield into that sector's own pool instead.
        /// </summary>
        private static void AddSectorSlots(XmlDocument doc, XmlElement pattern, Stats stats)
        {
            string hullMultiplier = null, coreUi = null;
            foreach (XmlNode s in pattern.GetElementsByTagName("Slot"))
            {
                var slot = (XmlElement)s;
                if (coreUi == null && slot.ParentNode is XmlElement && ((XmlElement)slot.ParentNode).Name == "CoreSection")
                {
                    var ui = FirstChild(slot, "UISlotName");
                    if (ui != null) coreUi = ui.InnerText.Trim();
                }
                if (hullMultiplier != null) continue;
                foreach (XmlNode n in slot.ChildNodes)
                {
                    if (n.Name != "ModuleModifier") continue;
                    foreach (XmlNode d in n.ChildNodes)
                    {
                        var name = d is XmlElement ? ((XmlElement)d).GetAttribute("Name") : null;
                        if (name != null && name.StartsWith("MultiplierX")) { hullMultiplier = name; break; }
                    }
                }
            }
            foreach (XmlNode n in pattern.ChildNodes)
            {
                var section = n as XmlElement;
                if (section == null) continue;
                if (section.Name == "CoreSection")
                {
                    foreach (var tb in new[] { "T", "B" }) AddSectorPair(doc, section, tb, hullMultiplier, coreUi, stats);
                    continue;
                }
                if (section.Name != "Section") continue;
                string sector = section.GetAttribute("Name").Replace("Section", "");
                if (Array.IndexOf(Sectors, sector) < 0 || sector == "T" || sector == "B") continue;
                AddSectorPair(doc, section, sector, hullMultiplier, coreUi, stats);
            }
        }

        private static void AddSectorPair(XmlDocument doc, XmlElement section, string sector, string hullMultiplier, string coreUi, Stats stats)
        {
            {
                float dx = sector == "E" ? 1 : sector == "W" ? -1 : 0, dz = sector == "S" ? -1 : 1; // top/bottom: direction unused (defence)
                for (int i = 1; i <= 2; i++)
                {
                    string name = SectorSlotPrefix + sector + i;
                    bool exists = false;
                    foreach (XmlNode c in section.ChildNodes)
                        if (c is XmlElement && c.Name == "Slot" && ((XmlElement)c).GetAttribute("Name") == name) exists = true;
                    if (exists) continue;
                    var slot = doc.CreateElement("Slot");
                    slot.SetAttribute("Name", name);
                    slot.SetAttribute("EffectMultiplier", "0.5");
                    var cat = doc.CreateElement("RestrictedModuleCategory");
                    cat.InnerText = "Defense";
                    slot.AppendChild(cat);
                    var dir = doc.CreateElement("Direction");
                    dir.SetAttribute("X", dx.ToString("0", Inv));
                    dir.SetAttribute("Z", dz.ToString("0", Inv));
                    slot.AppendChild(dir);
                    var mm = doc.CreateElement("ModuleModifier");
                    foreach (var d in new[] { HalfSlot, SectorDefense, hullMultiplier })
                    {
                        if (d == null) continue;
                        var r = doc.CreateElement("SimulationDescriptorReference");
                        r.SetAttribute("Name", d);
                        mm.AppendChild(r);
                    }
                    slot.AppendChild(mm);
                    if (coreUi != null)
                    {
                        var ui = doc.CreateElement("UISlotName");
                        ui.InnerText = coreUi; // positioned around the ship by the designer patch
                        slot.AppendChild(ui);
                    }
                    section.AppendChild(slot);
                    stats.SectorSlots++;
                }
            }
        }

        /// <summary>The mirrored side section's name (SectionE -> SectionW ...), or null for core, N and S.</summary>
        internal static string MirrorSection(string sectionName)
        {
            switch (sectionName)
            {
                case "SectionE": return "SectionW";
                case "SectionNE": return "SectionNW";
                case "SectionSE": return "SectionSW";
                case "SectionW": return "SectionE";
                case "SectionNW": return "SectionNE";
                case "SectionSW": return "SectionSE";
                default: return null;
            }
        }

        private static XmlElement MirrorSectionElement(XmlElement section)
        {
            string mirror = MirrorSection(section.GetAttribute("Name"));
            if (mirror == null || section.ParentNode == null) return null;
            foreach (XmlNode n in section.ParentNode.ChildNodes)
                if (n is XmlElement && n.Name == "Section" && ((XmlElement)n).GetAttribute("Name") == mirror) return (XmlElement)n;
            return null;
        }

        internal static string Kind(string sectionName, XmlElement slot)
        {
            if (slot.GetAttribute("IsLargeSlot") == "true" || HasModifier(slot, "LargeWeapon")) return "Heavy";
            switch (sectionName)
            {
                case "CoreSection": return "Core";
                case "SectionN": return "Prow";
                case "SectionS": return "Stern";
                case "SectionSW":
                case "SectionW":
                case "SectionNW": return "BeamLeft";
                default: return "Beam"; // NE, E, SE
            }
        }

        private static bool HasLineOfSight(XmlElement slot)
        {
            foreach (XmlNode n in slot.ChildNodes) if (n.Name == "LineOfSight") return true;
            return false;
        }

        private static bool HasModifier(XmlElement slot, string descriptor)
        {
            foreach (XmlNode n in slot.ChildNodes)
            {
                if (n.Name != "ModuleModifier") continue;
                foreach (XmlNode d in n.ChildNodes)
                    if (d is XmlElement && ((XmlElement)d).GetAttribute("Name") == descriptor) return true;
            }
            return false;
        }

        internal static void AddModifier(XmlDocument doc, XmlElement slot, string descriptor)
        {
            if (HasModifier(slot, descriptor)) return;
            XmlElement mm = null;
            foreach (XmlNode n in slot.ChildNodes) if (n.Name == "ModuleModifier") { mm = (XmlElement)n; break; }
            if (mm == null)
            {
                mm = doc.CreateElement("ModuleModifier");
                // keep element order: ModuleModifier before UISlotName if present
                XmlNode ui = null;
                foreach (XmlNode n in slot.ChildNodes) if (n.Name == "UISlotName") { ui = n; break; }
                if (ui != null) slot.InsertBefore(mm, ui); else slot.AppendChild(mm);
            }
            var r = doc.CreateElement("SimulationDescriptorReference");
            r.SetAttribute("Name", descriptor);
            mm.AppendChild(r);
        }

        private static void HalveCosts(XmlElement slot)
        {
            foreach (XmlNode n in slot.ChildNodes)
            {
                if (n.Name != "Cost") continue;
                float v;
                if (float.TryParse(n.InnerText.Trim(), NumberStyles.Float, Inv, out v)) n.InnerText = (v * 0.5f).ToString("0.###", Inv);
            }
        }

        private static void HalveEffectMultiplier(XmlElement slot)
        {
            float v = 1f;
            string a = slot.GetAttribute("EffectMultiplier");
            if (!string.IsNullOrEmpty(a)) float.TryParse(a, NumberStyles.Float, Inv, out v);
            slot.SetAttribute("EffectMultiplier", (v * 0.5f).ToString("0.###", Inv));
        }

        /// <summary>Keep one line of sight with the slot type's direction and width.</summary>
        internal static void RewriteArcs(XmlDocument doc, XmlElement slot, string kind, bool isCopy)
        {
            var los = new List<XmlElement>();
            foreach (XmlNode n in slot.ChildNodes) if (n.Name == "LineOfSight") los.Add((XmlElement)n);
            if (los.Count == 0) return;

            float x, z, angle;
            switch (kind)
            {
                case "Heavy": x = 0; z = 1; angle = 270; break;
                case "Core":
                case "Prow": x = 0; z = 1; angle = 70; break;
                case "Stern": x = 0; z = -1; angle = 90; break;
                case "BeamLeft": x = isCopy ? 1 : -1; z = 0; angle = 100; break;
                default: x = isCopy ? -1 : 1; z = 0; angle = 100; break; // Beam: original starboard, copy port
            }
            // Prefer the existing line of sight that already points that way (it carries the matching visual mount).
            XmlElement keep = los[0];
            foreach (var l in los)
            {
                float lx, lz;
                ReadDirection(l, out lx, out lz);
                if (Math.Sign(lx) == Math.Sign(x) && Math.Sign(lz) == Math.Sign(z)) { keep = l; break; }
            }
            foreach (var l in los) if (l != keep) slot.RemoveChild(l);
            SetDirection(doc, keep, x, z);
            XmlElement angleEl = null;
            foreach (XmlNode n in keep.ChildNodes) if (n.Name == "Angle") { angleEl = (XmlElement)n; break; }
            if (angleEl == null)
            {
                angleEl = doc.CreateElement("Angle");
                keep.InsertAfter(angleEl, FirstChild(keep, "Direction"));
            }
            angleEl.InnerText = angle.ToString("0", Inv);
        }

        private static XmlNode FirstChild(XmlElement e, string name)
        {
            foreach (XmlNode n in e.ChildNodes) if (n.Name == name) return n;
            return null;
        }

        private static void ReadDirection(XmlElement los, out float x, out float z)
        {
            x = 0; z = 1;
            var d = FirstChild(los, "Direction") as XmlElement;
            if (d == null) return;
            float.TryParse(d.GetAttribute("X"), NumberStyles.Float, Inv, out x);
            float.TryParse(d.GetAttribute("Z"), NumberStyles.Float, Inv, out z);
        }

        private static void SetDirection(XmlDocument doc, XmlElement los, float x, float z)
        {
            var d = FirstChild(los, "Direction") as XmlElement;
            if (d == null)
            {
                d = doc.CreateElement("Direction");
                los.PrependChild(d);
            }
            d.SetAttribute("X", x.ToString("0", Inv));
            d.SetAttribute("Z", z.ToString("0", Inv));
        }

        // ------------------------------------------------------------------ AI templates

        internal static void RewriteTemplates(XmlDocument doc, Stats stats)
        {
            foreach (XmlElement template in doc.GetElementsByTagName("ShipDesignTemplateDefinition"))
            {
                stats.Templates++;
                var bindings = new List<XmlElement>();
                foreach (XmlNode n in template.ChildNodes)
                    if (n is XmlElement && n.Name == "TemplateSlotBinding") bindings.Add((XmlElement)n);
                foreach (var b in bindings)
                {
                    string slotName = b.GetAttribute("SlotName");
                    if (string.IsNullOrEmpty(slotName) || slotName.EndsWith(CopySuffix)) continue;
                    string bare = slotName.Substring(slotName.IndexOf('.') + 1);
                    if (HeavySlotNames.Contains(bare) || bare.StartsWith("LargeWeapon")) continue; // heavy slots are not doubled
                    var copy = (XmlElement)b.CloneNode(true);
                    int dot = slotName.IndexOf('.');
                    string mirror = dot > 0 ? MirrorSection(slotName.Substring(0, dot)) : null;
                    copy.SetAttribute("SlotName", (mirror != null ? mirror + slotName.Substring(dot) : slotName) + CopySuffix);
                    template.AppendChild(copy);
                    stats.Bindings++;
                }
                if (FlakXml.AddToTemplate(doc, template)) stats.FlakTemplates++;
                // sector defences by the template's role and weapons (not every sector: see AiDesigns)
                stats.Bindings += AiDesigns.AddTemplateSectors(doc, template, bindings);
            }
        }

        // ------------------------------------------------------------------ descriptors

        internal static void AddDescriptors(XmlDocument doc)
        {
            var root = doc.DocumentElement;
            if (root == null) return;
            foreach (XmlElement e in doc.GetElementsByTagName("SimulationDescriptor"))
                if (e.GetAttribute("Name") == HalfSlot) return; // already there
            var half = doc.CreateElement("SimulationDescriptor");
            half.SetAttribute("Name", HalfSlot);
            half.SetAttribute("Type", HalfSlot);
            var m = doc.CreateElement("Modifier");
            m.SetAttribute("TargetProperty", "Multiplier");
            m.SetAttribute("Operation", "Multiplication");
            m.SetAttribute("Value", "0.5");
            m.SetAttribute("Path", "ClassModule");
            half.AppendChild(m);
            root.AppendChild(half);
            // Sector defence modules: take back everything a defence module adds to the ship (ClassModuleDefense adds
            // ShipHealthBonus to ShipHealth, ShieldBonus to MaximumShield, SectionHealthBonus to the section, and the
            // absorptions); the module keeps its own values, which the mod reads for the sector pool.
            var sector = doc.CreateElement("SimulationDescriptor");
            sector.SetAttribute("Name", SectorDefense);
            sector.SetAttribute("Type", SectorDefense);
            string[][] undo =
            {
                new[] { "ShipHealth", "$(ShipHealthBonus)", "../ClassShip" },
                new[] { "MaximumShield", "$(ShieldBonus)", "../ClassShip" },
                new[] { "MaximumHealth", "$(SectionHealthBonus)", "./ClassSection" },
                new[] { "HullPlatingAbsorption", "$(HullPlatingAbsorption)", "../ClassShip" },
                new[] { "ShieldAbsorption", "$(ShieldAbsorption)", "../ClassShip" },
                new[] { "ShieldReloadPerPhase", "$(ShieldReloadPerPhase)", "../ClassShip" },
            };
            foreach (var u in undo)
            {
                var um = doc.CreateElement("Modifier");
                um.SetAttribute("TargetProperty", u[0]);
                um.SetAttribute("Operation", "Subtraction");
                um.SetAttribute("Value", u[1]);
                um.SetAttribute("Path", u[2]);
                sector.AppendChild(um);
            }
            root.AppendChild(sector);
            var range = doc.CreateElement("SimulationDescriptor");
            range.SetAttribute("Name", LongRange);
            range.SetAttribute("Type", LongRange);
            root.AppendChild(range);
        }
    }
}
