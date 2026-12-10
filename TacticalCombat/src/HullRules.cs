using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Xml;
using Amplitude;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace TacticalCombat
{
    /// <summary>
    /// Applies HullRulesXml to the game data as it loads, and the rules that need code:
    ///  - half module production cost per slot (ShipDesign.Costs),
    ///  - +50% range for weapons in Core / Prow / Heavy slots (TacticalLongRange),
    ///  - ship designer: slot buttons at 0.6x, each copy placed next to its original.
    /// </summary>
    internal static class HullRules
    {
        private static ConfigEntry<bool> enabled;
        private static ConfigEntry<float> longRangeFactor, slotButtonScale, moduleCostFactor, structuralScale, statsScale, boxTextScale, tooltipScale,
            rangeBasic, rangeStrategic12, rangeStrategic34, rangeStrategic56;
        private static readonly HullRulesXml.Stats stats = new HullRulesXml.Stats();

        internal static bool Enabled { get { return enabled != null && enabled.Value; } }
        internal static float LongRangeFactor { get { return Mathf.Max(0.1f, longRangeFactor.Value); } }

        internal static void Init(ConfigFile config)
        {
            enabled = config.Bind("ShipDesign", "Enabled", true,
                "Ship design rules: every slot doubled at half strength and half cost, new firing arcs, longer range for top weapons and prow. Needs a game restart.");
            longRangeFactor = config.Bind("ShipDesign", "TopWeaponRangeFactor", 1.5f, "Range multiplier for weapons in Core, Prow and Heavy slots.");
            moduleCostFactor = config.Bind("ShipDesign", "ModuleCostFactor", 0.5f, "Production cost of a module, per slot, as a share of vanilla.");
            slotButtonScale = config.Bind("ShipDesign", "DesignerSlotScale", 0.6f, "Size of the slot buttons in the ship designer.");
            structuralScale = config.Bind("ShipDesign", "DesignerInfoPanelScale", 0.6f, "Size of the designer's Structural Information panel (top left).");
            statsScale = config.Bind("ShipDesign", "DesignerStatsPanelScale", 0.75f, "Size of the designer's Ship Statistics panel (top right).");
            boxTextScale = config.Bind("ShipDesign", "DesignerBoxTextScale", 0.6f, "Size of the text in the mod's designer boxes (Ship Sector Defences), relative to the game's.");
            tooltipScale = config.Bind("ShipDesign", "DesignerTooltipScale", 0.75f, "Size of the game's tooltips while the ship designer is open.");
            rangeBasic = config.Bind("Weapons", "RangeFactorBasic", 0.8f, "Range multiplier of basic weapon modules (no strategic resource).");
            rangeStrategic12 = config.Bind("Weapons", "RangeFactorStrategic12", 1f, "Range multiplier of weapon modules made with strategic resource tier 1 or 2 (titanium, hyperium).");
            rangeStrategic34 = config.Bind("Weapons", "RangeFactorStrategic34", 1.2f, "Range multiplier of weapon modules made with strategic resource tier 3 or 4.");
            rangeStrategic56 = config.Bind("Weapons", "RangeFactorStrategic56", 1.4f, "Range multiplier of weapon modules made with strategic resource tier 5 or 6.");
        }

        // ------------------------------------------------------------------ data rewrite at load

        private static string DataDir
        {
            get
            {
                string d = Path.Combine(Plugin.DumpDir, "data");
                Directory.CreateDirectory(d);
                return d;
            }
        }

        // The game's DatabasePlugin loads every data file through the non-generic Databases.LoadDatabase(Type, path, ...).
        // (Patching the generic Datatable<T>.LoadFromFile instead broke every other datatable: Mono shares that code
        // between reference types, so the patched copy ran all of them with the hull type's generic context.)
        [HarmonyPatch]
        private static class RewriteOnLoad
        {
            private static MethodBase TargetMethod()
            {
                foreach (var m in typeof(Amplitude.Unity.Framework.Databases).GetMethods(BindingFlags.Static | BindingFlags.Public))
                {
                    if (m.Name != "LoadDatabase" || m.IsGenericMethodDefinition) continue;
                    var ps = m.GetParameters();
                    if (ps.Length >= 2 && ps[0].ParameterType == typeof(System.Type) && ps[1].ParameterType == typeof(string)) return m;
                }
                Plugin.Log.LogError("HullRules: Databases.LoadDatabase(Type, string, ...) not found");
                return null;
            }

            private static void Prefix(ref string path)
            {
                if (!Enabled || string.IsNullOrEmpty(path)) return;
                if (Path.GetFullPath(path).StartsWith(Path.GetFullPath(DataDir))) return; // already rewritten
                string file = Path.GetFileName(path);
                int kind = file == "BattleActionDefinitions.xml" ? 21
                         : file == CitadelBattery.File ? 22
                         : ShieldRecharge.ScaledFiles(file) ? 23
                         : file.StartsWith("HullDefinitions") ? 1
                         : file.StartsWith("ShipDesignTemplateDefinitions") ? 2
                         : file == "SimulationDescriptors[Module].xml" ? 3
                         : file.StartsWith("ModuleDefinitions") ? 4
                         : file == "GuiElements[Modules].xml" ? 5
                         : file.StartsWith("GuiElements[Modules") ? 18
                         : file == "GuiElements[SubCategories].xml" ? 6
                         : file == "SimulationDescriptors[ModuleWeapon].xml" || file == "SimulationDescriptors[ModuleDLC1].xml" ? 7
                         : file == "PanelFeatureModuleEffectsDefinition.xml" ? 8
                         : file == "ShipDesignDefinitions[MinorFactions].xml" ? 9
                         : file == "MinorStateDefinitions.xml" || file == "PiratePowerLevelDefinitions.xml" ? 10
                         : file.StartsWith("ShipRoleDefinitions") ? 11
                         : file == "GuiElements[ShipRoles].xml" ? 12
                         : file == "GuiElements[ShipStatBonus].xml" ? 13
                         : file.StartsWith("GuiElements[Hulls") ? 14
                         : file == "EncounterTargetingRangeDefinitions.xml" ? 15
                         : CommandPoints.Handles(file) ? 16
                         : file == "SimulationDescriptors[ModuleSquadron].xml" || file == "SimulationDescriptors[ModuleWeapon_Update5].xml" ? 17
                         : file == SquadronFormations.File ? 19
                         : file == Blast.EffectsFile ? 24
                         : file == "GuiElements[ShipDesigns].xml" ? 20 : 0;
                if (kind == 0) return;
                try
                {
                    var doc = new XmlDocument();
                    doc.Load(path);
                    if (kind == 1)
                    {
                        CoreRearSlots.Mark(doc);
                        HullRulesXml.RewriteHulls(doc, stats);
                        CoreRearSlots.Fix(doc);
                        int support = SupportHull.AddHulls(doc, file);
                        if (support > 0) Plugin.Log.LogInfo("SupportHull: " + file + ": " + support + " Support hull(s) added");
                    }
                    else if (kind == 21) { ShieldRecharge.StripVanilla(doc); SquadronShieldBypass.Edit(doc); }
                    else if (kind == 22) CitadelBattery.Rewrite(doc);
                    else if (kind == 11) SupportHull.AddRole(doc);
                    else if (kind == 12) SupportHull.AddRoleGui(doc);
                    else if (kind == 13) SupportHull.AddBonusGui(doc);
                    else if (kind == 15) WeaponTargeting.RewriteBands(doc);
                    else if (kind == 18)
                    {
                        // DLC / update module elements: their repair bots and small hangars, and the squadron explanation
                        string battles = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(Path.GetFullPath(path)), Path.Combine("..", Path.Combine("Simulation", "Battles"))));
                        RepairBots.AddGuiElements(doc, battles);
                        int small = ShipModsXml.AddSmallHangarGui(doc, battles, LocalizeAtLoad);
                        Plugin.Log.LogInfo("HullRules: " + file + ": " + small + " small hangar element(s)");
                    }
                    else if (kind == 20)
                    {
                        string battles = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(Path.GetFullPath(path)), Path.Combine("..", Path.Combine("Simulation", "Battles"))));
                        Plugin.Log.LogInfo("AiDesigns: " + AiDesigns.AddDesignGui(doc, battles, LocalizeAtLoad) + " design name(s) added");
                        Plugin.Log.LogInfo("AiPackLead: " + AiPackLead.AddDesignGui(doc) + " Escort / Pack Leader design name(s) added");
                        Plugin.Log.LogInfo("AiVariants: " + AiVariants.AddDesignGui(doc) + " variant design name(s) added");
                    }
                    else if (kind == 19) Plugin.Log.LogInfo("SquadronFormations: " + SquadronFormations.Rewrite(doc) + " formation(s) given overflow places");
                    else if (kind == 17)
                    {
                        Plugin.Log.LogInfo("SquadronSpeed: " + file + ": " + SquadronSpeed(doc) + " squadron type(s) made faster");
                        if (SquadronFlakEvasion(doc)) Plugin.Log.LogInfo("SquadronFlakEvasion: " + file + ": squadrons take " + (1f - SquadronFlakEvasionBase) * 100f + "% damage from flak");
                    }
                    else if (kind == 16) Plugin.Log.LogInfo("CommandPoints: " + file + ": " + CommandPoints.Rewrite(doc) + " command point value(s) doubled");
                    else if (kind == 14) Plugin.Log.LogInfo("SupportHull: " + SupportHull.AddHullGui(doc) + " hull GUI entries added");
                    else if (kind == 2) HullRulesXml.RewriteTemplates(doc, stats);
                    else if (kind == 3) { HullRulesXml.AddDescriptors(doc); FlakXml.AddDescriptor(doc); EscortXml.AddDescriptors(doc); ShipModsXml.AddDescriptors(doc); HonorificEffects.AddDescriptors(doc); Officers.AddDescriptors(doc); Emp.AddDescriptors(doc); RepairBots.AddDescriptors(doc); SupportHull.AddDescriptors(doc); SquadronText.AddDescriptors(doc); StealthXml.AddDescriptors(doc); }
                    else if (kind == 4)
                    {
                        stats.FlakModules += FlakXml.RewriteModules(doc, Path.GetDirectoryName(Path.GetFullPath(path)));
                        if (file == "ModuleDefinitions[Support].xml")
                        {
                            stats.EscortModules += EscortXml.AddModules(doc); stats.CombatModules += ShipModsXml.AddSupportModules(doc);
                            Plugin.Log.LogInfo("Stealth: " + StealthXml.AddModules(doc) + " stealth modules added");
                        }
                        if (file == "ModuleDefinitions[DLC3].xml") Plugin.Log.LogInfo("Stealth: " + StealthXml.StripVanillaBattleEffects(doc) + " vanilla cloak / detection battle action(s) removed");
                        RepairBots.AddModules(doc); // before the small-hull copies, so the bots get theirs
                        stats.SmallHangars += ShipModsXml.AddSmallHangars(doc);
                        RepairBots.NotOnSmallHulls(doc);
                        SquadronText.RewriteModules(doc); // each hangar: the SPECIAL line of its type
                        if (file == "ModuleDefinitions[Weapon].xml") Emp.AddModules(doc);
                        if (file == "ModuleDefinitions[DLC1].xml") Blast.RewriteModule(doc);
                        int crew = SupportHull.RestrictCrew(doc);
                        if (crew > 0) Plugin.Log.LogInfo("SupportHull: " + file + ": " + crew + " crew module(s) limited to the Support class");
                    }
                    else if (kind == 6) FlakXml.AddSubCategory(doc);
                    else if (kind == 8) { EscortXml.RewriteEffectsLayout(doc); ShipModsXml.RewriteEffectsLayout(doc); SquadronText.RewriteLayout(doc); }
                    else if (kind == 9)
                    {
                        int designs, variants;
                        try { PirateFleets.AddDesigns(doc, Path.GetDirectoryName(Path.GetFullPath(path))); } // pirate roles: before sector defences / escort variants
                        catch (System.Exception e) { Plugin.Log.LogWarning("PirateFleets: role designs not added: " + e); }
                        AiDesigns.RewriteDesigns(doc, out designs, out variants);
                        Plugin.Log.LogInfo("AiDesigns: " + designs + " pirate / minor faction designs given sector defences, " + variants + " escort variants added");
                        Plugin.Log.LogInfo("AiEscortClass: " + AiEscortClass.AddDesigns(doc) + " Escort-class starting designs added");
                        Plugin.Log.LogInfo("AiPackLead: " + AiPackLead.AddDesigns(doc) + " Pack Lead starting designs added");
                        Plugin.Log.LogInfo("AiVariants: " + AiVariants.AddDesigns(doc) + " variant starting designs added");
                    }
                    else if (kind == 10) Plugin.Log.LogInfo("AiDesigns: " + file + ": " + AiDesigns.RewriteFleets(doc, file, path) + " small ships in fleet lists made escort variants");
                    else if (kind == 7)
                    {
                        stats.FlakStripped += FlakXml.StripKineticFlak(doc, Path.GetDirectoryName(Path.GetFullPath(path)));
                        if (file == "SimulationDescriptors[ModuleWeapon].xml") Inertia.RewriteMissileSpeed(doc);
                        if (file == "SimulationDescriptors[ModuleDLC1].xml") { WeaponCadence.Rewrite(doc); ShieldRecharge.ScaleData(doc, file); }
                    }
                    else if (kind == 23) ShieldRecharge.ScaleData(doc, file);
                    else if (kind == 24) Blast.RewriteEffects(doc);
                    else
                    {
                        FlakXml.RewriteFlakText(doc, WeaponTargeting.FlakRange);
                        SquadronText.AddGuiElements(doc);
                        stats.EscortGui += EscortXml.AddGuiElements(doc);
                        Emp.AddGuiElements(doc);
                        StealthXml.AddGuiElements(doc);
                        RepairBots.AddGuiElements(doc, Path.GetFullPath(Path.Combine(Path.GetDirectoryName(Path.GetFullPath(path)), Path.Combine("..", Path.Combine("Simulation", "Battles")))));
                        ShipModsXml.AddGuiElements(doc,
                            Path.GetFullPath(Path.Combine(Path.GetDirectoryName(Path.GetFullPath(path)), Path.Combine("..", Path.Combine("Simulation", "Battles")))),
                            LocalizeAtLoad);
                        stats.FlakGui += FlakXml.RewriteGuiElements(doc,
                        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(Path.GetFullPath(path)), Path.Combine("..", Path.Combine("Simulation", "Battles")))),
                        LocalizeAtLoad);
                    }
                    string outPath = Path.Combine(DataDir, file);
                    doc.Save(outPath);
                    path = outPath;
                    Plugin.Log.LogInfo("HullRules: rewrote " + file + " (" + stats + ")");
                }
                catch (System.Exception e)
                {
                    Plugin.Log.LogError("HullRules: rewriting " + file + " failed, vanilla data used: " + e);
                }
            }
        }

        /// <summary>Base share of flak damage squadrons evade (the game's own FlakEvasionSquadron, 0 in vanilla, capped at 0.95).</summary>
        internal const float SquadronFlakEvasionBase = 0.5f;

        /// <summary>Squadrons last twice as long against flak: FlakEvasionSquadron base 0 -> 0.5.</summary>
        private static bool SquadronFlakEvasion(XmlDocument doc)
        {
            foreach (XmlElement p in doc.GetElementsByTagName("Property"))
            {
                if (p.GetAttribute("Name") != "FlakEvasionSquadron") continue;
                p.SetAttribute("BaseValue", SquadronFlakEvasionBase.ToString(System.Globalization.CultureInfo.InvariantCulture));
                return true;
            }
            return false;
        }

        internal const float BomberSpeedBonus = 150f, FighterSpeedBonus = 200f;

        /// <summary>Squadron types (SquadronType* descriptors): base speed +150, fighters +200.</summary>
        private static int SquadronSpeed(XmlDocument doc)
        {
            int n = 0;
            foreach (XmlElement d in doc.GetElementsByTagName("SimulationDescriptor"))
            {
                if (d.GetAttribute("Type") != "SquadronType") continue;
                bool fighter = d.GetAttribute("Name").Contains("Fighter");
                foreach (XmlElement m in d.GetElementsByTagName("Modifier"))
                {
                    float v;
                    if (m.GetAttribute("TargetProperty") != "Speed" || m.GetAttribute("Operation") != "Addition" ||
                        !float.TryParse(m.GetAttribute("Value"), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out v)) continue;
                    m.SetAttribute("Value", ((v + (fighter ? FighterSpeedBonus : BomberSpeedBonus)) * Inertia.SquadronSpeedScale).ToString(System.Globalization.CultureInfo.InvariantCulture));
                    n++;
                }
            }
            return n;
        }

        private static Dictionary<string, string> englishPairs;

        /// <summary>Localized text while the game data loads: the game's localizer if ready, else the English file.</summary>
        private static string LocalizeAtLoad(string key)
        {
            try
            {
                string s = Gui.Localize(key);
                if (!string.IsNullOrEmpty(s) && s != key && !s.StartsWith("%")) return s;
            }
            catch { }
            try
            {
                if (englishPairs == null)
                {
                    englishPairs = new Dictionary<string, string>();
                    string f = Path.Combine(Path.Combine(Path.Combine(Path.Combine(Application.dataPath, ".."), "Public"), Path.Combine("Localization", "english")), "ES2_Localization_Assets_Locales.xml");
                    var doc = new XmlDocument();
                    doc.Load(f);
                    foreach (XmlElement e in doc.GetElementsByTagName("LocalizationPair")) englishPairs[e.GetAttribute("Name")] = e.InnerText;
                }
                string v;
                if (englishPairs.TryGetValue(key, out v)) return v;
            }
            catch { }
            return null;
        }

        // ------------------------------------------------------------------ module cost per slot

        private static readonly AccessTools.FieldRef<ShipDesign, ICost[]> cachedCostsRef = AccessTools.FieldRefAccess<ShipDesign, ICost[]>("cachedCosts");
        private static readonly AccessTools.FieldRef<ShipDesign, List<ICost>> costsCacheListRef = AccessTools.FieldRefAccess<ShipDesign, List<ICost>>("costsCacheList");
        private static readonly AccessTools.FieldRef<ShipDesign, float> moduleCostMultiplierCacheRef = AccessTools.FieldRefAccess<ShipDesign, float>("moduleCostMultiplierCache");

        /// <summary>Same as vanilla ShipDesign.Costs, but each slot's module cost counts at ModuleCostFactor.</summary>
        [HarmonyPatch(typeof(ShipDesign), nameof(ShipDesign.Costs), MethodType.Getter)]
        private static class HalfModuleCosts
        {
            private static bool Prefix(ShipDesign __instance, ref ICost[] __result)
            {
                if (!Enabled) return true;
                try
                {
                    var d = __instance;
                    if (d.Empire != null && !StaticString.IsNullOrEmpty(d.Hull.ModuleCostMultiplierProperty))
                    {
                        float pv = d.Empire.GetPropertyValue(d.Hull.ModuleCostMultiplierProperty);
                        if (moduleCostMultiplierCacheRef(d) != pv)
                        {
                            cachedCostsRef(d) = null;
                            moduleCostMultiplierCacheRef(d) = pv;
                        }
                    }
                    if (cachedCostsRef(d) == null)
                    {
                        var list = costsCacheListRef(d);
                        list.Clear();
                        if (d.Hull.Costs != null) CostHelper.AddCosts(d.Hull.Costs, ref list);
                        if (d.Role != null && d.Role.Costs != null) CostHelper.AddCosts(d.Role.Costs, ref list);
                        if (d.Layout != null)
                        {
                            float num = d.Hull.ModuleCostMultiplier;
                            float cache = moduleCostMultiplierCacheRef(d);
                            if (cache > 0f) num *= cache;
                            foreach (var slot in d.Layout.Slots)
                            {
                                if (slot.Definition != null && slot.ModuleDefinition != null && slot.Definition.Costs != null)
                                    CostHelper.AddCosts(slot.Definition.Costs, ref list);
                                float count = num * (slot.Definition != null ? slot.Definition.ModuleCostMultiplier : 1);
                                var md = slot.ModuleDefinition;
                                if (md == null || md.Costs == null) continue;
                                // vanilla adds the module cost ceil(count) times; here count * factor, fractional
                                float scale = Mathf.Ceil(count) * Mathf.Clamp(moduleCostFactor.Value, 0f, 10f);
                                foreach (var c in md.Costs) CostHelper.AddCost(Scaled(c, scale), ref list);
                            }
                        }
                        costsCacheListRef(d) = list;
                        cachedCostsRef(d) = list.ToArray();
                    }
                    __result = cachedCostsRef(d);
                    return false;
                }
                catch (System.Exception e)
                {
                    Plugin.Log.LogWarning("HullRules: cost calculation fell back to vanilla: " + e.Message);
                    return true;
                }
            }
        }

        private static ICost Scaled(ICost c, float scale)
        {
            var cc = c as ConstructionCost;
            if (cc == null || Mathf.Abs(scale - 1f) < 1e-4f) return c;
            var copy = (ConstructionCost)cc.Clone();
            copy.Value = cc.Value * scale;
            return copy;
        }

        // ------------------------------------------------------------------ +50% range for top weapons and prow

        private static readonly StaticString LongRangeTag = HullRulesXml.LongRange;

        private static readonly StaticString[] strategicTags =
        {
            "ModuleWeaponStrategic1", "ModuleWeaponStrategic2", "ModuleWeaponStrategic3",
            "ModuleWeaponStrategic4", "ModuleWeaponStrategic5", "ModuleWeaponStrategic6"
        };

        /// <summary>
        /// A weapon module's range multiplier: its tier (basic, or the strategic resource it is made with:
        /// 1-2 titanium / hyperium, 3-4, 5-6) times the Core / Prow / Heavy long-range bonus of its slot.
        /// </summary>
        internal static float RangeFactor(Amplitude.Unity.Simulation.SimulationObject so)
        {
            if (so == null) return 1f;
            try
            {
                float f = so.Tags.Contains(LongRangeTag) ? LongRangeFactor : 1f;
                return f * TierFactor(so);
            }
            catch { return 1f; }
        }

        internal static float TierFactor(Amplitude.Unity.Simulation.SimulationObject so)
        {
            for (int i = strategicTags.Length - 1; i >= 0; i--)
                if (so.Tags.Contains(strategicTags[i]))
                    return i >= 4 ? rangeStrategic56.Value : i >= 2 ? rangeStrategic34.Value : rangeStrategic12.Value;
            return rangeBasic.Value;
        }

        private static readonly HashSet<string> loggedRange = new HashSet<string>();
        private static readonly AccessTools.FieldRef<BattleSimulationModule, BattleSimulationShipSection> moduleSectionRef =
            AccessTools.FieldRefAccess<BattleSimulationModule, BattleSimulationShipSection>("section");

        private static ulong ShipGuidOf(BattleSimulationModule m)
        {
            var s = moduleSectionRef(m);
            return s != null && s.Ship != null ? (ulong)s.Ship.EncounterEntityGUID : 0;
        }

        [HarmonyPatch(typeof(BattleSimulationModule_Weapon), "GetBestRangeFromTargetDistance")]
        private static class LongerRange
        {
            private static void Prefix(BattleSimulationModule_Weapon __instance, ref float distance)
            {
                if (__instance.WeaponModuleDefinition != null && __instance.WeaponModuleDefinition.Type == WeaponType.Flack) return; // fixed flak envelope
                ulong shipGuid = ShipGuidOf(__instance);
                float f = RangeFactor(__instance.SimulationObject) * (1f + EscortAuras.Bonus(shipGuid, "WeaponRange") + ShipMods.RangeBonus(shipGuid) +
                          ShipMods.BroadsideBonus(WeaponPlanning.ShipByGuid(shipGuid), __instance.SlotDefinition));
                try
                {
                    string def = __instance.WeaponModuleDefinition != null ? __instance.WeaponModuleDefinition.Name.ToString() : "?";
                    if (loggedRange.Add(def + f)) Plugin.Log.LogInfo("HullRules: weapon " + def + " range factor " + f.ToString("0.##"));
                }
                catch { }
                if (f != 1f) distance /= f; // a target at 1.5x the band's distance counts as inside it
            }
        }

        // ------------------------------------------------------------------ designer: smaller buttons, copies side by side

        [HarmonyPatch(typeof(ShipDesignBasePanel), "ComputeModuleSlotPosition2D")]
        private static class DesignerSlots
        {
            private static void Postfix(ShipDesignBasePanel __instance, AgeTransform item, Slot shipSlot, ref Vector2 __result)
            {
                if (!Enabled || item == null || shipSlot == null || shipSlot.Definition == null) return;
                float s = Mathf.Clamp(slotButtonScale.Value, 0.2f, 1f);
                item.LocalMatrix = true;
                item.UniformScale = s;
                string name = shipSlot.Definition.Name.ToString();
                // Ship Sector Defences go into their own box below Ship Statistics (see SectorBox)
                if (SectorBox.Place(__instance, item, name, ref __result)) return;
                float unit = item.Width * s;
                bool copy = name.EndsWith(HullRulesXml.CopySuffix);
                __result.x += copy ? unit * 0.55f : -unit * 0.55f;
            }
        }

        // ---- sector slot tooltip: the game shows the slot's Title and Description (empty slot: "Empty ship slot")

        private static string SectorOf(GuiSlot slot)
        {
            if (!Enabled || slot == null || slot.Slot == null || slot.Slot.Definition == null) return null;
            string name = slot.Slot.Definition.Name.ToString();
            return SectorBox.IsSectorSlot(name) ? name.Substring(HullRulesXml.SectorSlotPrefix.Length, 1) : null;
        }

        /// <summary>"Port" / "Starboard" for slots in the side sections, else null.</summary>
        private static string SideOf(GuiSlot slot)
        {
            if (!Enabled || slot == null || slot.Slot == null || slot.Slot.SectionDefinition == null || slot.Slot.Definition == null) return null;
            // weapon slots only (they have a firing arc); support and defence slots need no side
            if (slot.Slot.Definition.LinesOfSight == null || slot.Slot.Definition.LinesOfSight.Count == 0) return null;
            string sec = slot.Slot.SectionDefinition.Name.ToString();
            if (sec == "SectionE" || sec == "SectionNE" || sec == "SectionSE") return "Starboard";
            if (sec == "SectionW" || sec == "SectionNW" || sec == "SectionSW") return "Port";
            return null;
        }

        [HarmonyPatch(typeof(GuiSlot), "Title", MethodType.Getter)]
        private static class SectorSlotTitle
        {
            private static void Postfix(GuiSlot __instance, ref string __result)
            {
                string s = SectorOf(__instance);
                if (s == null)
                {
                    // side slots (and side copies): say which side they are on
                    string side = SideOf(__instance);
                    if (side != null)
                    {
                        // the title is a localisation key: translate it first, then add the side
                        string text = __result;
                        try { if (!string.IsNullOrEmpty(text) && text.StartsWith("%")) text = AgeLocalizer.Instance.LocalizeString(text); } catch { }
                        __result = text + " (" + side + ")";
                    }
                    return;
                }
                if (__instance.Slot.ModuleDefinition != null) return;
                string where = s == "N" ? "Bow" : s == "S" ? "Stern" : s == "E" ? "Starboard" : s == "T" ? "Deck" : s == "B" ? "Keel" : "Port";
                __result = "Ship Sector Defence: " + where;
            }
        }

        [HarmonyPatch(typeof(GuiSlot), "Description", MethodType.Getter)]
        private static class SectorSlotDescription
        {
            private static void Postfix(GuiSlot __instance, ref string __result)
            {
                string s = SectorOf(__instance);
                if (s == null) return;
                string text = "Defence modules in this slot protect only this sector of the ship. Their shield and health form a " +
                              "separate pool that absorbs hits from this side before the ship's own shields. Half strength, half cost.";
                __result = __instance.Slot.ModuleDefinition == null ? text : __result + "\n\n" + text;
            }
        }

        // ---- sector defence box below the designer's Ship Statistics box

        internal static ShipDesignEditionPanel CurrentDesigner;
        internal static float StatsScale { get { return Mathf.Clamp(statsScale.Value, 0.2f, 1f); } }
        internal static float StructuralScale { get { return Mathf.Clamp(structuralScale.Value, 0.2f, 1f); } }
        internal static float BoxTextScale { get { return Mathf.Clamp(boxTextScale.Value, 0.2f, 1.5f); } }
        internal static float TooltipScale { get { return Mathf.Clamp(tooltipScale.Value, 0.2f, 1.5f); } }

        internal static void DesignerOverlay()
        {
            if (!Enabled || Event.current == null || Event.current.type != EventType.Repaint) return;
            try
            {
                long mem = HitchMonitor.Mem();
                SectorBox.Refresh();
                HitchMonitor.Add("Designer sector box", ref mem);
                OffenseBox.Refresh();
                HitchMonitor.Add("Designer offense box", ref mem);
                if (CurrentDesigner != null && CurrentDesigner.Shown) { DesignerGuns.Update(CurrentDesigner); DesignerTabs.Update(CurrentDesigner); }
                Capacity.Designer(CurrentDesigner); // Capacity line, inactive glow, twin ghosts
                HitchMonitor.Add("Designer guns", ref mem);
                DesignerTooltip(CurrentDesigner != null && CurrentDesigner.Shown);
                HitchMonitor.Add("Designer tooltip", ref mem);
            }
            catch (System.Exception e)
            {
                if (!overlayError) Plugin.Log.LogWarning("HullRules: sector defence box: " + e);
                overlayError = true;
            }
        }

        private static bool overlayError;

        // ---- the game's tooltips at 0.75 while the designer is open (kept in their bottom-left corner)

        private static Amplitude.Unity.Gui.GuiWindow tipWindow;
        private static bool tipScaled;
        private static AgePivotMode tipPivot;
        private static readonly HashSet<AgeTransform> unclipped = new HashSet<AgeTransform>();
        private static readonly List<AgeTransform> tipChildren = new List<AgeTransform>();

        private static void DesignerTooltip(bool designerShown)
        {
            if (tipWindow == null)
            {
                if (!designerShown) return;
                try { tipWindow = Gui.GuiService.GetWindow("TooltipWindow"); } catch { }
                if (tipWindow == null) return;
            }
            var t = tipWindow.AgeTransform;
            if (t == null) return;
            if (designerShown)
            {
                if (!tipScaled) { tipPivot = t.PivotMode; tipScaled = true; }
                if (t.PivotMode != AgePivotMode.BOTTOM_LEFT) t.PivotMode = AgePivotMode.BOTTOM_LEFT;
                if (!t.LocalMatrix) t.LocalMatrix = true;
                if (Mathf.Abs(t.UniformScale - TooltipScale) > 0.001f) t.UniformScale = TooltipScale;
                // The game clips tooltip parts (header title and image) to their unscaled rectangles; in a scaled window
                // the drawn content moves out of them and disappears. No clipping while scaled.
                if (Time.frameCount % 5 == 0 && t.Visible && tipWindow.gameObject.activeInHierarchy)
                {
                    t.GetComponentsInChildren<AgeTransform>(true, tipChildren); // reused list: no new array every time
                    foreach (var c in tipChildren)
                        if (c.ClipContent) { c.ClipContent = false; unclipped.Add(c); }
                    tipChildren.Clear();
                    if (unclipped.Count > 500) unclipped.RemoveWhere(c => c == null); // parts of closed tooltips
                }
            }
            else if (tipScaled)
            {
                t.PivotMode = tipPivot;
                t.UniformScale = 1f;
                foreach (var c in unclipped) if (c != null) c.ClipContent = true;
                unclipped.Clear();
                tipScaled = false;
            }
        }

        // ------------------------------------------------------------------ designer: smaller info panels

        private static readonly HashSet<int> scaledPanels = new HashSet<int>();
        /// <summary>The designer's Ship Statistics box (for the sector totals drawn next to it).</summary>
        internal static AgeTransform StatsBox;

        [HarmonyPatch(typeof(ShipDesignEditionPanel), "OnBeginShow")]
        private static class DesignerPanels
        {
            private static void Postfix(ShipDesignEditionPanel __instance)
            {
                if (__instance != null) CurrentDesigner = __instance;
                if (!Enabled || __instance == null) return;
                try
                {
                    // Looked up on every show, not only the first time a panel is seen: after a new game or a load the
                    // game can rebuild the panel's boxes, and boxes kept from before are then gone (no sector or
                    // offensive systems box at all).
                    bool first = scaledPanels.Add(__instance.GetInstanceID());
                    if (first || !Alive(StatsBox, __instance) || !Alive(OffenseBox.StructuralBox, __instance))
                    {
                        ScaleBox(__instance, "%ShipDesignStructuralInformationTitle", "Structural Information", structuralScale.Value, AgePivotMode.TOP_LEFT);
                        ScaleBox(__instance, "%ShipDesignShipStatsTitle", "Ship Statistics", statsScale.Value, AgePivotMode.TOP_RIGHT);
                    }
                    SectorBox.Retry();
                    OffenseBox.Retry();
                    Plugin.Log.LogInfo("HullRules: designer shown (panel " + __instance.GetInstanceID() + (first ? ", new" : "") + "): statistics box " +
                                       (Alive(StatsBox, __instance) ? "ok" : "MISSING") + ", structural box " + (Alive(OffenseBox.StructuralBox, __instance) ? "ok" : "MISSING"));
                }
                catch (System.Exception e) { Plugin.Log.LogWarning("HullRules: designer panel scaling failed: " + e.Message); }
            }

            private static bool Alive(AgeTransform box, ShipDesignEditionPanel panel)
            {
                return box != null && box.transform.IsChildOf(panel.transform);
            }
        }

        /// <summary>The box (outermost ancestor holding only this title) whose title label shows the given text.</summary>
        internal static bool FindBox(Component root, string key, string english, out AgeTransform box, out AgePrimitiveLabel title)
        {
            box = null;
            title = null;
            foreach (var label in root.GetComponentsInChildren<AgePrimitiveLabel>(true))
            {
                string t = label.Text ?? string.Empty;
                if (t != key && !t.Equals(english, System.StringComparison.OrdinalIgnoreCase)) continue;
                AgeTransform found = null;
                for (var p = label.transform.parent; p != null && p != root.transform; p = p.parent)
                {
                    var at = p.GetComponent<AgeTransform>();
                    if (at == null) continue;
                    bool holdsOther = false;
                    foreach (var other in p.GetComponentsInChildren<AgePrimitiveLabel>(true))
                    {
                        string o = other.Text ?? string.Empty;
                        if (other != label && (o == "%ShipDesignStructuralInformationTitle" || o == "%ShipDesignShipStatsTitle")) { holdsOther = true; break; }
                    }
                    if (holdsOther) break;
                    found = at;
                }
                if (found == null) continue;
                box = found;
                title = label;
                return true;
            }
            return false;
        }

        /// <summary>Scale the box whose title label shows the given text, keeping its outer top corner in place.</summary>
        private static void ScaleBox(Component root, string key, string english, float scale, AgePivotMode pivot)
        {
            AgeTransform box;
            AgePrimitiveLabel title;
            if (!FindBox(root, key, english, out box, out title))
            {
                Plugin.Log.LogWarning("HullRules: designer box with title " + key + " not found");
                return;
            }
            if (key == "%ShipDesignShipStatsTitle") StatsBox = box;
            if (key == "%ShipDesignStructuralInformationTitle") OffenseBox.StructuralBox = box;
            box.PivotMode = pivot;
            box.LocalMatrix = true;
            box.UniformScale = Mathf.Clamp(scale, 0.2f, 1f); // absolute, so a second lookup does not shrink it again
            // The game clips (and hit-tests) parts like the design name field to their unscaled rectangles; in a scaled
            // box the drawn field lies outside them: invisible and not clickable. No clipping inside scaled boxes.
            int unclippedParts = 0;
            foreach (var c in box.GetComponentsInChildren<AgeTransform>(true))
                if (c.ClipContent) { c.ClipContent = false; unclippedParts++; }
            Plugin.Log.LogInfo("HullRules: scaled designer box '" + box.name + "' (title " + key + ") to " + scale +
                               " [" + box.Width.ToString("0") + "x" + box.Height.ToString("0") + "]" + ", " + unclippedParts + " part(s) unclipped");
        }

        internal static void Report()
        {
            Plugin.Log.LogInfo("HullRules: totals " + stats);
        }
    }
}
