using System.Collections.Generic;
using System.Globalization;
using System.Xml;

namespace TacticalCombat
{
    /// <summary>
    /// Data for battle stealth (Stealth.cs, spec _Modding/CloakingRework.md):
    ///  - six support modules: Stealth Cloak 1-3 (Hyperium, Antimatter, Quadrinix) and Anti-Cloak 1-3 (Titanium,
    ///    Adamantian, Orichalcix), each on the tech that unlocks that strategic's defence module (Play Deck 1-6);
    ///  - the ambush strike descriptor (100 % critical hits for the ship's weapons);
    ///  - the vanilla Penumbra cloak / detection modules keep their galaxy-map effects but lose every battle action.
    /// </summary>
    internal static class StealthXml
    {
        internal const string CloakPrefix = "ModuleTacticalCloak", AntiPrefix = "ModuleTacticalAntiCloak";
        private const string CloakClass = "ClassModuleTacticalCloak", AntiClass = "ClassModuleTacticalAntiCloak";
        private static readonly string[] CloakStrategic = { "Strategic2", "Strategic4", "Strategic6" };
        private static readonly string[] AntiStrategic = { "Strategic1", "Strategic3", "Strategic5" };
        private static readonly string[] CloakTech = { "TechnologyPlayDeck2", "TechnologyPlayDeck4", "TechnologyPlayDeck6" };
        private static readonly string[] AntiTech = { "TechnologyPlayDeck1", "TechnologyPlayDeck3", "TechnologyPlayDeck5" };
        private static readonly int[] Production = { 90, 135, 180 };
        private static readonly int[] StrategicCost = { 10, 15, 20 };
        private static readonly string[] CloakIcons = { "ModuleSupportInvisibilityLevel2", "ModuleSupportInvisibilityAmbush", "ModuleSupportInvisibilityFullCombat" };
        private static readonly string[] AntiIcons = { "ModuleSupportInvisibilityDetection1", "ModuleSupportInvisibilityDetection2", "ModuleSupportInvisibilityDetection3" };

        /// <summary>Support slots a Stealth Cloak needs, by hull size (small, medium, large).</summary>
        internal static int SlotsFor(int sizeClass) { return sizeClass <= 0 ? 4 : sizeClass == 1 ? 6 : 8; }

        internal static int CloakLevelOf(string module) { return LevelOf(module, CloakPrefix); }
        internal static int AntiLevelOf(string module) { return LevelOf(module, AntiPrefix); }

        private static int LevelOf(string module, string prefix)
        {
            if (module == null || !module.StartsWith(prefix) || module.Length != prefix.Length + 1) return 0;
            int l = module[prefix.Length] - '0';
            return l >= 1 && l <= 3 ? l : 0;
        }

        // ------------------------------------------------------------------ ModuleDefinitions[Support].xml

        internal static int AddModules(XmlDocument doc)
        {
            var root = doc.DocumentElement;
            foreach (XmlNode n in root.ChildNodes)
                if (n is XmlElement && ((XmlElement)n).GetAttribute("Name") == CloakPrefix + "1") return 0;
            int added = 0;
            for (int i = 0; i < 3; i++)
            {
                root.AppendChild(Module(doc, CloakPrefix + (i + 1), "TacticalCloak", i, CloakStrategic[i], CloakTech[i], CloakClass, true));
                root.AppendChild(Module(doc, AntiPrefix + (i + 1), "TacticalAntiCloak", i, AntiStrategic[i], AntiTech[i], AntiClass, false));
                added += 2;
            }
            return added;
        }

        private static XmlElement Module(XmlDocument doc, string name, string family, int i, string strategic, string tech, string cls, bool cloak)
        {
            var m = doc.CreateElement("SupportModule");
            m.SetAttribute("Name", name);
            m.SetAttribute("Family", family);
            m.SetAttribute("Level", (i + 1).ToString(CultureInfo.InvariantCulture));
            m.SetAttribute("GuiCategory", "Category" + strategic);
            Child(doc, m, "Cost", Production[i].ToString(CultureInfo.InvariantCulture), "ResourceName", "SystemProduction");
            Child(doc, m, "Cost", StrategicCost[i].ToString(CultureInfo.InvariantCulture), "ResourceName", strategic).SetAttribute("Instant", "true");
            Child(doc, m, "TechnologyPrerequisite", tech, "Flags", "Edition");
            var one = Child(doc, m, "PathPrerequisite", "ClassShip/ClassSection/ClassModule," + cls, "Flags", "NoMoreThanOneModuleOfThisType,Edition,Disable");
            one.SetAttribute("Inverted", "true");
            if (cloak)
            {
                foreach (var size in new[] { "ShipSizeHuge", "ShipSizeJuggernaut" })
                    Child(doc, m, "PathPrerequisite", "ClassShip," + size, "Flags", "Edition").SetAttribute("Inverted", "true");
            }
            Child(doc, m, "SimulationDescriptorReference", null, "Name", "ClassModuleSupport");
            Child(doc, m, "SimulationDescriptorReference", null, "Name", "ModuleTypeStrategic");
            Child(doc, m, "SimulationDescriptorReference", null, "Name", cls);
            return m;
        }

        // ------------------------------------------------------------------ ModuleDefinitions[DLC3].xml: vanilla cloaks off in battle

        private static readonly string[] VanillaBattleActions =
        {
            "SupportModule_BattleStart_GiveVisionStrengthToGroup",
            "SupportModule_BattleStart_GroupInteraction_InformOpponentOfVisionStrength",
            "SupportModule_FirstPhaseStart_AddEvasionIfNotDetected",
            "SupportModule_FirstPhaseStart_AddEvasionIfNotDetectedUmbralChoir",
            "SupportModule_FirstPhaseStart_HideFlotilla",
            "SupportModule_FirstPhaseStart_HideFlotillaUmbralChoir",
            "SupportModule_PostPhaseStart_RevealFlotilla",
        };

        internal static int StripVanillaBattleEffects(XmlDocument doc)
        {
            var drop = new List<XmlElement>();
            foreach (XmlElement e in doc.GetElementsByTagName("BattleActionReference"))
                if (System.Array.IndexOf(VanillaBattleActions, e.GetAttribute("Name")) >= 0) drop.Add(e);
            foreach (var e in drop) e.ParentNode.RemoveChild(e);
            return drop.Count;
        }

        // ------------------------------------------------------------------ SimulationDescriptors[Module].xml

        internal static void AddDescriptors(XmlDocument doc)
        {
            var root = doc.DocumentElement;
            foreach (XmlElement e in doc.GetElementsByTagName("SimulationDescriptor"))
                if (e.GetAttribute("Name") == CloakClass) return;
            foreach (var n in new[] { CloakClass, AntiClass })
            {
                var d = doc.CreateElement("SimulationDescriptor");
                d.SetAttribute("Name", n);
                d.SetAttribute("Type", n);
                root.AppendChild(d);
            }
            var s = doc.CreateElement("SimulationDescriptor");
            s.SetAttribute("Name", Stealth.StrikeDescriptor);
            s.SetAttribute("Type", Stealth.StrikeDescriptor);
            var mod = doc.CreateElement("Modifier");
            mod.SetAttribute("TargetProperty", "CriticalHitChance");
            mod.SetAttribute("Operation", "Addition");
            mod.SetAttribute("Value", "1");
            mod.SetAttribute("Path", "ClassShip/ClassSection/ClassModuleWeapon");
            s.AppendChild(mod);
            root.AppendChild(s);
        }

        // ------------------------------------------------------------------ GuiElements[Modules].xml

        internal static void AddGuiElements(XmlDocument doc)
        {
            var root = doc.DocumentElement;
            foreach (XmlNode n in root.ChildNodes)
                if (n is XmlElement && ((XmlElement)n).GetAttribute("Name") == CloakPrefix + "1") return;
            for (int i = 0; i < 3; i++)
            {
                int lvl = i + 1;
                Gui(doc, root, CloakPrefix + lvl, ShipModsXml.ResourceTitle(CloakStrategic[i]) + " Stealth Cloak " + lvl, CloakIcons[i],
                    "Battle only. The ship starts every battle cloaked: it can't be targeted or seen, its flak holds fire and its weapons " +
                    "hold fire until ordered to open fire. Revealed at the start of a battle turn by any enemy ship within " +
                    DetectionText(lvl) + "; by firing (that turn every weapon scores critical hits); or when its escort group has a " +
                    "visible ship. Revealed ships stay revealed. Launching squadrons doesn't reveal it. Needs 4 support slots on a small " +
                    "hull, 6 on a medium, 8 on a large (the cloak's own and the rest empty); huge hulls can't be cloaked.");
                Gui(doc, root, AntiPrefix + lvl, ShipModsXml.ResourceTitle(AntiStrategic[i]) + " Anti-Cloak " + lvl, AntiIcons[i],
                    "Battle only. At the start of every battle turn reveals cloaked enemy ships within " +
                    Stealth.DetectionRange(1, lvl).ToString("0") + " (cloak 1), " + Stealth.DetectionRange(2, lvl).ToString("0") + " (cloak 2), " +
                    Stealth.DetectionRange(3, lvl).ToString("0") + " (cloak 3). Without one a ship detects at " +
                    Stealth.DetectionRange(1, 0).ToString("0") + " / " + Stealth.DetectionRange(2, 0).ToString("0") + " / " + Stealth.DetectionRange(3, 0).ToString("0") +
                    ". Shown as faint green rings in the tactical view while the ship is selected.");
            }
        }

        private static string DetectionText(int cloak)
        {
            return Stealth.DetectionRange(cloak, 0).ToString("0") + " (no Anti-Cloak), " + Stealth.DetectionRange(cloak, 1).ToString("0") + " / " +
                   Stealth.DetectionRange(cloak, 2).ToString("0") + " / " + Stealth.DetectionRange(cloak, 3).ToString("0") + " (Anti-Cloak 1 / 2 / 3)";
        }

        private static void Gui(XmlDocument doc, XmlElement root, string name, string title, string icon, string description)
        {
            var g = doc.CreateElement("ExtendedGuiElement");
            g.SetAttribute("Name", name);
            Child(doc, g, "Title", title, null, null);
            Child(doc, g, "Description", description, null, null);
            var icons = doc.CreateElement("Icons");
            var ic = doc.CreateElement("Icon");
            ic.SetAttribute("Size", "Small");
            ic.SetAttribute("Path", "Bitmaps/Dynamic/Modules/" + icon);
            icons.AppendChild(ic);
            g.AppendChild(icons);
            root.AppendChild(g);
        }

        private static XmlElement Child(XmlDocument doc, XmlElement parent, string name, string text, string attr, string value)
        {
            var c = doc.CreateElement(name);
            if (text != null) c.InnerText = text;
            if (attr != null) c.SetAttribute(attr, value);
            parent.AppendChild(c);
            return c;
        }
    }
}
