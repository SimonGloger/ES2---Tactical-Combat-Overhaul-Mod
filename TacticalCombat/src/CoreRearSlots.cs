using System.Collections.Generic;
using System.Xml;
using Amplitude.Serialization;
using Amplitude.Unity.Framework;
using HarmonyLib;

namespace TacticalCombat
{
    /// <summary>
    /// Small attacker hulls (ClassHullSmallAttack) have a forward-firing weapon slot in their back section (SectionS).
    /// The slot rewrite gives every back-section slot the stern arc (facing back); for these slots and their twins the
    /// arc is turned forward instead (70 degrees, like the core and prow). The slots stay where they are.
    ///
    /// v0.71 moved these slots into the core section ("CoreSection.Rear..."); that was rolled back. Saves written by
    /// v0.71 carry the slot attribute "TacticalSlots" = "2" and use that layout's indices: those design slots are mapped
    /// back on load, and a built ship's module that sits in the wrong section is moved to its slot's section.
    /// </summary>
    internal static class CoreRearSlots
    {
        private const string Prefix = "Rear", BackSection = "SectionS", CoreSection = "CoreSection";

        /// <summary>Hull name -> names of its forward-firing back weapon slots (read before RewriteHulls).</summary>
        private static readonly Dictionary<string, HashSet<string>> marked = new Dictionary<string, HashSet<string>>();
        /// <summary>Hull name -> back / core slot names in the v0.71 order (for saves written by v0.71).</summary>
        private static readonly Dictionary<string, List<string>> v071Back = new Dictionary<string, List<string>>(), v071Core = new Dictionary<string, List<string>>();

        // ------------------------------------------------------------------ data

        /// <summary>Before HullRulesXml.RewriteHulls: note the forward-firing weapon slots of the back sections.</summary>
        internal static void Mark(XmlDocument doc)
        {
            foreach (XmlElement hull in doc.GetElementsByTagName("HullDefinition"))
            {
                if (!HasDescriptor(hull, "ClassHullSmallAttack")) continue;
                foreach (XmlElement pattern in Patterns(hull))
                {
                    var back = Section(pattern, BackSection);
                    if (back == null) continue;
                    foreach (XmlNode c in back.ChildNodes)
                    {
                        var s = c as XmlElement;
                        if (s == null || !HullRulesXml.IsSlotElement(s.Name) || !IsForwardWeapon(s)) continue;
                        HashSet<string> set;
                        if (!marked.TryGetValue(hull.GetAttribute("Name"), out set)) marked[hull.GetAttribute("Name")] = set = new HashSet<string>();
                        set.Add(s.GetAttribute("Name"));
                    }
                }
            }
        }

        /// <summary>After HullRulesXml.RewriteHulls: the marked slots and their twins fire forward.</summary>
        internal static int Fix(XmlDocument doc)
        {
            int n = 0;
            foreach (XmlElement hull in doc.GetElementsByTagName("HullDefinition"))
            {
                string hn = hull.GetAttribute("Name");
                HashSet<string> names;
                if (!marked.TryGetValue(hn, out names)) continue;
                foreach (XmlElement pattern in Patterns(hull))
                {
                    XmlElement back = Section(pattern, BackSection), core = Section(pattern, CoreSection);
                    if (back == null || core == null) continue;
                    var backOrder = new List<string>();
                    var moved = new List<string>();
                    foreach (XmlNode c in back.ChildNodes)
                    {
                        var s = c as XmlElement;
                        if (s == null || !HullRulesXml.IsSlotElement(s.Name)) continue;
                        string sn = s.GetAttribute("Name");
                        bool copy = sn.EndsWith(HullRulesXml.CopySuffix) && names.Contains(sn.Substring(0, sn.Length - HullRulesXml.CopySuffix.Length));
                        if (!names.Contains(sn) && !copy) { backOrder.Add(sn); continue; }
                        HullRulesXml.RewriteArcs(doc, s, "Prow", copy); // forward, 70 degrees
                        moved.Add(sn);
                        n++;
                    }
                    var coreOrder = new List<string>();
                    foreach (XmlNode c in core.ChildNodes) if (c is XmlElement && HullRulesXml.IsSlotElement(c.Name)) coreOrder.Add(((XmlElement)c).GetAttribute("Name"));
                    foreach (var m in moved) coreOrder.Add(Prefix + m);
                    v071Back[hn] = backOrder;
                    v071Core[hn] = coreOrder;
                }
            }
            if (n > 0) Plugin.Log.LogInfo("CoreRearSlots: " + n + " back weapon slot(s) of small attacker hulls now fire forward");
            return n;
        }

        private static XmlElement Section(XmlElement pattern, string name)
        {
            foreach (XmlNode n in pattern.ChildNodes)
            {
                var e = n as XmlElement;
                if (e == null) continue;
                if (name == CoreSection ? e.Name == "CoreSection" : (e.Name == "Section" && e.GetAttribute("Name") == name)) return e;
            }
            return null;
        }

        private static bool IsForwardWeapon(XmlElement slot)
        {
            bool weapon = false, forward = false;
            foreach (XmlNode n in slot.ChildNodes)
            {
                if (n.Name == "RestrictedModuleCategory" && n.InnerText.Trim() == "Weapon") weapon = true;
                if (n.Name != "LineOfSight") continue;
                foreach (XmlNode d in n.ChildNodes)
                {
                    var de = d as XmlElement;
                    float z;
                    if (de != null && de.Name == "Direction" && float.TryParse(de.GetAttribute("Z"), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out z) && z > 0f) forward = true;
                }
            }
            return weapon && forward;
        }

        private static IEnumerable<XmlElement> Patterns(XmlElement hull)
        {
            foreach (XmlNode layout in hull.GetElementsByTagName("ShipDesignLayout"))
                foreach (XmlNode p in layout.ChildNodes)
                    if (p is XmlElement && p.Name.StartsWith("SectionPattern")) yield return (XmlElement)p;
        }

        private static bool HasDescriptor(XmlElement hull, string name)
        {
            foreach (XmlNode n in hull.ChildNodes)
                if (n is XmlElement && n.Name == "SimulationDescriptorReference" && ((XmlElement)n).GetAttribute("Name") == name) return true;
            return false;
        }

        // ------------------------------------------------------------------ saves written by v0.71

        private const string Marker = "TacticalSlots";
        private static readonly HashSet<Slot> fromV071 = new HashSet<Slot>();
        private static readonly AccessTools.FieldRef<Slot, int> slotIdx = AccessTools.FieldRefAccess<Slot, int>("serializeSlotDefinitionIndex");
        private static readonly AccessTools.FieldRef<Slot, int> sectionIdx = AccessTools.FieldRefAccess<Slot, int>("serializeSectionDefinitionIndex");

        [HarmonyPatch(typeof(Slot), nameof(Slot.SerializeAttributes))]
        private static class SlotRead
        {
            private static void Postfix(Slot __instance, IAttributesSerializer serializer)
            {
                try
                {
                    if (serializer.Mode == Serializer.SerializationMode.Read && serializer.SerializeAttribute<string>(Marker, null) == "2") fromV071.Add(__instance);
                }
                catch { }
            }
        }

        private static readonly Dictionary<SectionPatternDefinition, string> hullOf = new Dictionary<SectionPatternDefinition, string>();

        private static string HullOf(SectionPatternDefinition pattern)
        {
            string name;
            if (hullOf.TryGetValue(pattern, out name)) return name;
            name = null;
            var db = Databases.GetDatabase<HullDefinition>();
            if (db != null)
                foreach (var h in db)
                {
                    if (h == null || h.ShipDesignLayoutDefinitions == null || !v071Back.ContainsKey(h.Name.ToString())) continue;
                    foreach (var l in h.ShipDesignLayoutDefinitions)
                        if (l != null && l.SectionPattern == pattern) { name = h.Name.ToString(); break; }
                    if (name != null) break;
                }
            hullOf[pattern] = name;
            return name;
        }

        [HarmonyPatch(typeof(Slot), nameof(Slot.Load))]
        private static class SlotLoad
        {
            private static void Prefix(Slot __instance, SectionPatternDefinition sectionPattern)
            {
                if (!fromV071.Remove(__instance) || __instance.SectionDefinition != null || sectionPattern == null) return;
                try
                {
                    int si = sectionIdx(__instance), ki = slotIdx(__instance);
                    if (si < 0 || ki < 0) return;
                    var section = sectionPattern.GetSectionByIndex(si);
                    string hull = section != null ? HullOf(sectionPattern) : null;
                    if (hull == null) return;
                    string sec = section.Name.ToString();
                    List<string> order;
                    if (sec == BackSection) order = v071Back[hull];
                    else if (sec == CoreSection) order = v071Core[hull];
                    else return;
                    if (ki >= order.Count) return;
                    string name = order[ki];
                    SectionDefinition target = section;
                    if (sec == CoreSection && name.StartsWith(CoreRearSlots.Prefix) && !Has(section, name)) { target = Find(sectionPattern, BackSection); name = name.Substring(CoreRearSlots.Prefix.Length); }
                    if (target == null || target.Slots == null) return;
                    for (int i = 0; i < target.Slots.Length; i++)
                        if (target.Slots[i].Name.ToString() == name) { sectionIdx(__instance) = target.Index; slotIdx(__instance) = i; return; }
                }
                catch (System.Exception e) { Plugin.Log.LogWarning("CoreRearSlots: " + e.Message); }
            }
        }

        private static bool IsRearSlot(string hull, string slot)
        {
            HashSet<string> names;
            if (slot == null || !marked.TryGetValue(hull, out names)) return false;
            return names.Contains(slot) || (slot.EndsWith(HullRulesXml.CopySuffix) && names.Contains(slot.Substring(0, slot.Length - HullRulesXml.CopySuffix.Length)));
        }

        private static bool Has(SectionDefinition s, string slot)
        {
            if (s.Slots != null) foreach (var d in s.Slots) if (d.Name.ToString() == slot) return true;
            return false;
        }

        private static SectionDefinition Find(SectionPatternDefinition p, string name)
        {
            foreach (var s in p.GetSections()) if (s != null && s.Name.ToString() == name) return s;
            return null;
        }

        // ------------------------------------------------------------------ built ships saved by v0.71: modules back to their slot's section

        [HarmonyPatch(typeof(Ship), nameof(Ship.Load))]
        private static class ShipLoad
        {
            private static void Postfix(Ship __instance)
            {
                try
                {
                    var sections = __instance.Sections;
                    if (sections == null || __instance.ShipDesign == null || __instance.ShipDesign.Hull == null ||
                        !v071Back.ContainsKey(__instance.ShipDesign.Hull.Name.ToString())) return;
                    int n = 0;
                    foreach (var from in sections)
                    {
                        if (from == null || from.Modules == null) continue;
                        for (int i = 0; i < from.Modules.Count; i++)
                        {
                            var m = from.Modules[i];
                            if (m == null || m.Slot == null || m.Slot.SectionDefinition == null || m.Slot.SectionDefinition == from.Definition) continue;
                            // only v0.71's rear weapon slots (and twins), sitting in the core section: nothing else is touched
                            if (from.Definition == null || from.Definition.Name.ToString() != CoreSection || m.Slot.SectionDefinition.Name.ToString() != BackSection) continue;
                            if (!IsRearSlot(__instance.ShipDesign.Hull.Name.ToString(), m.Slot.Definition != null ? m.Slot.Definition.Name.ToString() : null)) continue;
                            ShipSection to = null;
                            foreach (var s in sections) if (s != null && s.Definition == m.Slot.SectionDefinition) to = s;
                            if (to == null) continue;
                            from.Modules.RemoveAt(i--);
                            from.RemoveChild(m);
                            to.Modules.Add(m);
                            to.AddChild(m);
                            n++;
                        }
                    }
                    if (n > 0) { __instance.Refresh(); Plugin.Log.LogInfo("CoreRearSlots: ship " + __instance.GUID + ": " + n + " module(s) moved back to their slot's section"); }
                }
                catch (System.Exception e) { Plugin.Log.LogWarning("CoreRearSlots: ship: " + e.Message); }
            }
        }
    }
}
