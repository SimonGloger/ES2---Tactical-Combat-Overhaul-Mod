using System.Collections.Generic;
using System.Xml;

namespace TacticalCombat
{
    /// <summary>
    /// The Support ship class for the major factions: a copy of each faction's colony ship hull (same model) with the
    /// role "Support" and its bonus "Escort" (+50% effectiveness of escort modules). Only this class can carry the
    /// modules that raise the Invasion Manpower Limit (the crew modules; AI empires are exempt). It has the small protector's stats (core
    /// section and manpower) and is built like a warship. Data side only (rewritten at load); the escort bonus is
    /// applied in EscortAuras.
    /// </summary>
    internal static class SupportHull
    {
        internal const string HullSuffix = "TacticalSupport";
        internal const string RoleName = "ShipRoleTacticalSupport";
        internal const string TagName = "TacticalHullSupport";
        internal const string BonusName = "ShipStatBonus1TacticalEscort";
        internal const float EscortFactor = 1.5f;
        private const string BaseRole = "ShipRoleSmallSupport";

        internal static bool IsSupport(Ship ship)
        {
            return ship != null && ship.ShipDesign != null && ship.ShipDesign.Hull != null && ship.ShipDesign.Hull.Name.ToString().EndsWith(HullSuffix);
        }

        // ---- HullDefinitions[<faction>].xml: a Support copy of the faction's colony ship hull

        internal static int AddHulls(XmlDocument doc, string file)
        {
            if (file.Contains("Balancing") || file.Contains("Academy") || file.Contains("MinorFactions") || file.Contains("QuestRewards")) return 0;
            var root = doc.DocumentElement;
            var have = new HashSet<string>();
            var colonizers = new List<XmlElement>();
            foreach (XmlNode n in root.ChildNodes)
            {
                var e = n as XmlElement;
                if (e == null || e.Name != "HullDefinition") continue;
                string name = e.GetAttribute("Name");
                have.Add(name);
                if (name.StartsWith("HullSmall03") && !name.EndsWith(HullSuffix) && IsColonizer(e)) colonizers.Add(e);
            }
            int added = 0;
            foreach (var src in colonizers)
            {
                string name = src.GetAttribute("Name");
                if (have.Contains(name + HullSuffix)) continue;
                var h = (XmlElement)src.CloneNode(true);
                h.SetAttribute("Name", name + HullSuffix);
                h.SetAttribute("ScoreProvider", "WarShipConstructed");
                if (!h.HasAttribute("RepresentativeMappingOverride")) h.SetAttribute("RepresentativeMappingOverride", name); // the colony ship's model
                var drop = new List<XmlNode>();
                bool layoutKept = false;
                foreach (XmlNode c in h.ChildNodes)
                {
                    var ce = c as XmlElement;
                    if (ce == null) continue;
                    if (ce.Name == "CostReductionReference") drop.Add(c);
                    else if (ce.Name == "PathPrerequisite" && ce.GetAttribute("Inverted") == "true"
                             && (ce.InnerText.Contains("AffinityGameplay") || ce.InnerText.Contains("FactionTraitManualHomeSystem"))) drop.Add(c); // every major faction gets one
                    else if (ce.Name == "ShipDesignLayout")
                    {
                        if (layoutKept || !IsColonizer(ce)) { drop.Add(c); continue; }
                        layoutKept = true;
                        foreach (XmlElement r in ce.GetElementsByTagName("ShipRoleReference")) r.SetAttribute("Name", RoleName);
                        foreach (XmlElement p in ce.GetElementsByTagName("TechnologyPrerequisite")) drop.Add(p);
                    }
                }
                foreach (var d in drop) if (d.ParentNode != null) d.ParentNode.RemoveChild(d);
                foreach (XmlElement r in h.GetElementsByTagName("SimulationDescriptorReference"))
                {
                    string rn = r.GetAttribute("Name");
                    if (rn == "ClassHullSmallCivilian") r.SetAttribute("Name", "ClassHullSmallSupport");
                    else if (rn == "ClassSectionCoreSmallCivilian") r.SetAttribute("Name", "ClassSectionCoreSmallSupport");
                }
                var tag = doc.CreateElement("SimulationDescriptorReference");
                tag.SetAttribute("Name", TagName);
                XmlNode firstRef = null;
                foreach (XmlNode c in h.ChildNodes) if (c.Name == "SimulationDescriptorReference") { firstRef = c; break; }
                if (firstRef != null) h.InsertBefore(tag, firstRef); else h.AppendChild(tag);
                root.InsertAfter(h, src);
                added++;
            }
            return added;
        }

        private static bool IsColonizer(XmlElement e)
        {
            foreach (XmlElement r in e.GetElementsByTagName("ShipRoleReference"))
                if (r.GetAttribute("Name") == "ShipRoleColonizer") return true;
            return false;
        }

        // ---- ShipRoleDefinitions*.xml: the Support role (a copy of the small protector's without its two bonuses)

        internal static void AddRole(XmlDocument doc)
        {
            var root = doc.DocumentElement;
            XmlElement baseRole = null;
            bool have = false;
            foreach (XmlNode n in root.ChildNodes)
            {
                var e = n as XmlElement;
                if (e == null || e.Name != "ShipRoleDefinition") continue;
                if (e.GetAttribute("Name") == BaseRole) baseRole = e;
                if (e.GetAttribute("Name") == RoleName) have = true;
            }
            // targeting: other ships rate it like the small protector
            foreach (XmlElement crit in doc.GetElementsByTagName("TargetSortingCriterionMultiplier"))
            {
                XmlElement like = null; bool already = false;
                foreach (XmlNode c in crit.ChildNodes)
                {
                    var ce = c as XmlElement;
                    if (ce == null || ce.Name != "ScoreModifier") continue;
                    if (ce.GetAttribute("Name") == BaseRole) like = ce;
                    if (ce.GetAttribute("Name") == RoleName) already = true;
                }
                if (like == null || already) continue;
                var copy = (XmlElement)like.CloneNode(true);
                copy.SetAttribute("Name", RoleName);
                crit.InsertAfter(copy, like);
            }
            if (baseRole == null || have) return;
            var role = (XmlElement)baseRole.CloneNode(true);
            role.SetAttribute("Name", RoleName);
            var drop = new List<XmlNode>();
            XmlNode lastRef = null;
            foreach (XmlNode c in role.ChildNodes)
            {
                var ce = c as XmlElement;
                if (ce == null || ce.Name != "SimulationDescriptorReference") continue;
                if (ce.GetAttribute("Name").StartsWith("ShipStatBonus")) drop.Add(c); else lastRef = c;
            }
            foreach (var d in drop) role.RemoveChild(d);
            var bonus = doc.CreateElement("SimulationDescriptorReference");
            bonus.SetAttribute("Name", BonusName);
            if (lastRef != null) role.InsertAfter(bonus, lastRef); else role.PrependChild(bonus);
            root.InsertAfter(role, baseRole);
        }

        // ---- SimulationDescriptors[Module].xml: the hull tag and the (display only) role bonus

        internal static void AddDescriptors(XmlDocument doc)
        {
            var root = doc.DocumentElement;
            var have = new HashSet<string>();
            foreach (XmlElement x in doc.GetElementsByTagName("SimulationDescriptor")) have.Add(x.GetAttribute("Name"));
            if (!have.Contains(TagName))
            {
                var d = doc.CreateElement("SimulationDescriptor");
                d.SetAttribute("Name", TagName);
                d.SetAttribute("Type", TagName);
                root.AppendChild(d);
            }
            if (!have.Contains(BonusName))
            {
                var d = doc.CreateElement("SimulationDescriptor");
                d.SetAttribute("Name", BonusName);
                d.SetAttribute("Type", "ShipStatBonus1");
                root.AppendChild(d);
            }
        }

        // ---- ModuleDefinitions: crew modules (Invasion Manpower Limit) only on the Support class

        private static readonly string[] AiLevels = { "Newbie", "Easy", "Normal", "Hard", "Serious", "Impossible", "Endless" };

        internal static int RestrictCrew(XmlDocument doc)
        {
            int n = 0;
            foreach (XmlNode node in doc.DocumentElement.ChildNodes)
            {
                var e = node as XmlElement;
                if (e == null || !e.Name.EndsWith("Module")) continue;
                bool crew = false, done = false;
                foreach (XmlElement r in e.GetElementsByTagName("SimulationDescriptorReference"))
                    if (r.GetAttribute("Name") == "ModuleSupportCrew") crew = true;
                foreach (XmlNode c in e.ChildNodes) if (c.Name == "InterpreterPrerequisite" && c.InnerText.Contains(TagName)) done = true;
                if (!crew || done) continue;
                // the Support class, or any ship of an AI empire (the AI builds its invaders on its usual hulls);
                // AI empires carry a GameDifficultyAI<level> descriptor
                var expr = new System.Text.StringBuilder("Path(Context, @'ClassShip," + TagName + "')");
                foreach (var level in AiLevels) expr.Append(" or Path(Context, @'../ClassEmpire,GameDifficultyAI").Append(level).Append("')");
                var p = doc.CreateElement("InterpreterPrerequisite");
                p.SetAttribute("Flags", "Edition");
                p.InnerText = expr.ToString();
                e.PrependChild(p);
                n++;
            }
            return n;
        }

        // ---- GUI: the role, its bonus and the hulls

        internal static void AddRoleGui(XmlDocument doc)
        {
            var root = doc.DocumentElement;
            XmlElement baseEl = null;
            foreach (XmlNode n in root.ChildNodes)
            {
                var e = n as XmlElement;
                if (e == null) continue;
                if (e.GetAttribute("Name") == RoleName) return;
                if (e.GetAttribute("Name") == BaseRole) baseEl = e;
            }
            if (baseEl == null) return;
            var g = (XmlElement)baseEl.CloneNode(true);
            g.SetAttribute("Name", RoleName);
            SetText(g, "Title", "Support");
            SetText(g, "Description", "Escort ship built on the colony ship frame. Its escort modules are 50% more effective, and it is the only class that can carry crew modules (Invasion Manpower Limit).");
            root.InsertAfter(g, baseEl);
        }

        internal static void AddBonusGui(XmlDocument doc)
        {
            var root = doc.DocumentElement;
            foreach (XmlNode n in root.ChildNodes)
                if (n is XmlElement && ((XmlElement)n).GetAttribute("Name") == BonusName) return;
            var g = doc.CreateElement("GuiElement");
            g.SetAttribute("Name", BonusName);
            SetText(g, "Title", "Escort");
            SetText(g, "Description", "+50% effectiveness of Escort Modules");
            root.AppendChild(g);
        }

        internal static int AddHullGui(XmlDocument doc)
        {
            var root = doc.DocumentElement;
            var have = new HashSet<string>();
            var sources = new List<XmlElement>();
            foreach (XmlNode n in root.ChildNodes)
            {
                var e = n as XmlElement;
                if (e == null) continue;
                string name = e.GetAttribute("Name");
                have.Add(name);
                if (name.StartsWith("HullSmall03") && !name.EndsWith(HullSuffix) && name != "HullSmall03Balancing" && name != "HullSmall03Academy") sources.Add(e);
            }
            int added = 0;
            foreach (var src in sources)
            {
                string name = src.GetAttribute("Name") + HullSuffix;
                if (have.Contains(name)) continue;
                var g = (XmlElement)src.CloneNode(true);
                g.SetAttribute("Name", name);
                SetText(g, "Title", "Escort-class");
                SetText(g, "Description", "The colony ship frame refitted for battle. Role Support; bonus Escort: +50% effectiveness of Escort Modules. The only hull that can carry crew modules (Invasion Manpower Limit).");
                root.InsertAfter(g, src);
                added++;
            }
            return added;
        }

        private static void SetText(XmlElement parent, string child, string text)
        {
            XmlElement c = null;
            foreach (XmlNode n in parent.ChildNodes) if (n.Name == child) { c = (XmlElement)n; break; }
            if (c == null) { c = parent.OwnerDocument.CreateElement(child); parent.AppendChild(c); }
            c.InnerText = text;
        }
    }
}
