using System.Collections.Generic;
using System.Globalization;
using System.Xml;

namespace TacticalCombat
{
    /// <summary>
    /// The SPECIAL text of squadron module tooltips: how squadrons work in tactical battles. The game shows one shared
    /// line (ClassModuleSquadronExplication) on every hangar; each hangar gets the line for its own type instead:
    /// fighters, bombers or repair bots (descriptor + GuiElement TacticalSquadronInfo&lt;type&gt;).
    /// </summary>
    internal static class SquadronText
    {
        private const string Vanilla = "ClassModuleSquadronExplication";
        internal const string Fighter = "TacticalSquadronInfoFighter", Bomber = "TacticalSquadronInfoBomber", Bot = "TacticalSquadronInfoRepairBot";

        private static string R(float v) { return v.ToString("0", CultureInfo.InvariantCulture); }

        private static string TextOf(string info)
        {
            const string docked = "Docked until ordered out in a planning phase. ";
            const string more = " per battle turn (more with a Squadron Relay Array).";
            if (info == Bomber)
                return docked + "Orders: Move, Attack an enemy ship, Recall.\nRange " + R(SquadronControl.BomberRange) + more +
                       "\nHeavy bombers: durable under fire. Light bombers: high damage but fragile.";
            if (info == Bot)
                return docked + "Onto a friendly ship: repair it every battle turn (hull, then shields, then sector defences; at most 2 bots per ship). " +
                       "Onto an enemy ship: attack it like bombers. Move, Recall.\nRange " + R(RepairBots.Range) + more;
            return docked + "Orders: Move, Guard a friendly ship (intercepts enemy squadrons near it), Escort a bomber squadron (takes its hits first), Recall.\nRange " +
                   R(SquadronControl.FighterRange) + more +
                   "\nEnemy flak targets fighters before bombers. Interceptors: strong against squadrons. Strike fighters: tanky, great against small ships.";
        }

        /// <summary>SimulationDescriptors[Module].xml: the three descriptors (tooltip lines only).</summary>
        internal static void AddDescriptors(XmlDocument doc)
        {
            foreach (XmlElement x in doc.GetElementsByTagName("SimulationDescriptor"))
                if (x.GetAttribute("Name") == Fighter) return;
            foreach (var n in new[] { Fighter, Bomber, Bot })
            {
                var d = doc.CreateElement("SimulationDescriptor");
                d.SetAttribute("Name", n);
                d.SetAttribute("Type", n);
                doc.DocumentElement.AppendChild(d);
            }
        }

        /// <summary>ModuleDefinitions files (after repair bots and small hangars exist): the shared line -> the type's line.</summary>
        internal static int RewriteModules(XmlDocument doc)
        {
            int n = 0;
            foreach (XmlElement m in doc.GetElementsByTagName("SquadronModule"))
            {
                string name = m.GetAttribute("Name");
                string info = RepairBots.IsBotName(name) ? Bot : m.GetAttribute("Type") == "Bomber" ? Bomber : Fighter;
                var drop = new List<XmlElement>();
                bool has = false;
                foreach (XmlNode c in m.ChildNodes)
                {
                    var e = c as XmlElement;
                    if (e == null || e.Name != "SimulationDescriptorReference") continue;
                    string r = e.GetAttribute("Name");
                    if (r == Vanilla || r == Fighter || r == Bomber || r == Bot) { if (r == info) has = true; else drop.Add(e); }
                }
                foreach (var e in drop) m.RemoveChild(e);
                if (!has)
                {
                    var e = doc.CreateElement("SimulationDescriptorReference");
                    e.SetAttribute("Name", info);
                    XmlNode last = null;
                    foreach (XmlNode c in m.ChildNodes) if (c.Name == "SimulationDescriptorReference") last = c;
                    if (last != null) m.InsertAfter(e, last); else m.AppendChild(e);
                }
                n++;
            }
            return n;
        }

        /// <summary>PanelFeatureModuleEffectsDefinition.xml: the Squadron layout's SPECIAL lists the three lines.</summary>
        internal static bool RewriteLayout(XmlDocument doc)
        {
            bool changed = false;
            foreach (XmlNode n in doc.DocumentElement.ChildNodes)
            {
                var def = n as XmlElement;
                if (def == null || def.GetAttribute("Name") != "Squadron") continue;
                foreach (XmlNode c in def.ChildNodes)
                {
                    var cat = c as XmlElement;
                    if (cat == null || cat.Name != "Category" || cat.GetAttribute("Name") != "SpecialGroup") continue;
                    XmlElement vanilla = null;
                    bool has = false;
                    foreach (XmlNode s in cat.ChildNodes)
                    {
                        if (s.InnerText == Vanilla) vanilla = (XmlElement)s;
                        if (s.InnerText == Fighter) has = true;
                    }
                    if (has) continue;
                    XmlNode at = vanilla;
                    foreach (var name in new[] { Fighter, Bomber, Bot })
                    {
                        var s = doc.CreateElement("Special");
                        s.InnerText = name;
                        if (at != null) cat.InsertAfter(s, at); else cat.PrependChild(s);
                        at = s;
                    }
                    if (vanilla != null) cat.RemoveChild(vanilla);
                    changed = true;
                }
            }
            return changed;
        }

        /// <summary>GuiElements[Modules].xml: the three lines.</summary>
        internal static void AddGuiElements(XmlDocument doc)
        {
            var root = doc.DocumentElement;
            foreach (XmlNode n in root.ChildNodes)
                if (n is XmlElement && ((XmlElement)n).GetAttribute("Name") == Fighter) return;
            foreach (var name in new[] { Fighter, Bomber, Bot })
            {
                var g = doc.CreateElement("GuiElement");
                g.SetAttribute("Name", name);
                var t = doc.CreateElement("Title");
                t.InnerText = TextOf(name);
                g.AppendChild(t);
                root.AppendChild(g);
            }
        }
    }
}
