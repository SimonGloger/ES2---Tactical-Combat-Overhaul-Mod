using System.Collections.Generic;
using System.Globalization;
using System.Text;
using Amplitude;
using Amplitude.Serialization;
using Amplitude.Unity.Framework;
using Amplitude.Unity.Simulation;
using HarmonyLib;
using UnityEngine;

namespace TacticalCombat
{
    /// <summary>
    /// Module capacity (players only, see _Modding/NewModules.md v0.63.0). A ship may fill only part of its slots:
    ///  - total = every slot of the hull: sector defence slots and slots still locked by research included;
    ///  - capacity = 70 % of the total (80 % from level 5, Elite), rounded up; +2 with a rank-3 honorific; +1 / 2 / 3
    ///    with a Shipwright officer; never more than the total;
    ///  - filled: every fitted module counts 1, a module that needs its twin slot empty counts 2 (while that twin is
    ///    empty); a vanilla multi-slot module counts every slot it takes.
    /// Over capacity, the modules fitted last are inactive (each one that no longer fits is skipped; a later, smaller
    /// one may still fit). An inactive module is still built, costs upkeep and weighs, but does nothing, on the galaxy
    /// map and in battle: its simulation object is taken off its section (galaxy ship, encounter copy and battle copy),
    /// its weapon does not fire, its hangar does not launch, its sector defence adds nothing to the pools, and the mod's
    /// combat / escort modules ignore it.
    /// Exempt: AI and minor empires, motherships, heroes, and hulls with 6 regular slots or fewer (utility hulls).
    /// The order modules were fitted in is recorded in the designer (per design content) and saved with each ship;
    /// designs without a record use: weapons and hangars, then defence, then support, then sector defences.
    /// </summary>
    internal static class Capacity
    {
        private const float BasePct = 0.7f, VeteranPct = 0.8f;
        private const int VeteranLevel = 5, HonorificSlots = 2, UtilityRegularSlots = 6;
        private const string SaveAttribute = "TacticalFitOrder";

        internal class Report
        {
            public bool Exempt;
            public int Total, Regular, Level, Pct, BaseCap, Honorific, Shipwright, Cap, Filled, ActiveFilled;
            public string ShipwrightTitle;
            public readonly HashSet<int> Inactive = new HashSet<int>();      // layout slot indices
            public readonly List<Module> InactiveModules = new List<Module>();
            public readonly Dictionary<int, int> TwinOf = new Dictionary<int, int>(); // twin module slot -> its empty twin slot
            public readonly HashSet<int> TwinBlocked = new HashSet<int>();     // shield recharge modules with a module in their twin slot
            public bool Over { get { return !Exempt && Filled > Cap; } }
        }

        // ------------------------------------------------------------------ rules

        private static bool Countable(ModuleDefinition d)
        {
            if (d == null) return false;
            var c = d.Category;
            return c == ModuleCategory.Weapon || c == ModuleCategory.Defense || c == ModuleCategory.Support || c == ModuleCategory.Squadron;
        }

        internal static bool IsPlayerShip(Ship ship)
        {
            try { return ship != null && ship.Empire is MajorEmpire && !ship.Empire.IsControlledByAI; }
            catch { return false; }
        }

        internal static int LevelOf(Ship ship)
        {
            if (ship == null) return 1;
            try
            {
                string s = ship.GetDescriptorNameFromType("ShipLevel").ToString();
                int n = 0;
                foreach (char c in s ?? "") if (c >= '0' && c <= '9') n = n * 10 + (c - '0');
                return Mathf.Max(1, n);
            }
            catch { return 1; }
        }

        private static string SectionName(Slot s) { return s.SectionDefinition != null ? s.SectionDefinition.Name.ToString() : ""; }
        private static string SlotName(Slot s) { return s.Definition != null ? s.Definition.Name.ToString() : ""; }

        /// <summary>The slot paired with this one (its copy / original in the same or mirrored section), or -1.</summary>
        private static int TwinSlot(ShipDesignLayout layout, Dictionary<string, int> byKey, Slot s)
        {
            string name = SlotName(s), sec = SectionName(s);
            string mirror = HullRulesXml.MirrorSection(sec) ?? sec;
            bool isCopy = name.EndsWith(HullRulesXml.CopySuffix);
            string twin = isCopy ? name.Substring(0, name.Length - HullRulesXml.CopySuffix.Length) : name + HullRulesXml.CopySuffix;
            int i;
            return byKey.TryGetValue(mirror + "/" + twin, out i) ? i : -1;
        }

        /// <summary>Slot index -> its main module (slaves are folded into their master's weight).</summary>
        private static Dictionary<int, Module> Fitted(Ship modules, out Dictionary<int, int> weight, out Dictionary<int, int> slaveOf)
        {
            var map = new Dictionary<int, Module>();
            weight = new Dictionary<int, int>();
            slaveOf = new Dictionary<int, int>();
            if (modules == null || modules.Sections == null) return map;
            var slaves = new List<Module>();
            foreach (var section in modules.Sections)
            {
                if (section == null || section.Modules == null) continue;
                foreach (var m in section.Modules)
                {
                    if (m == null || m.Slot == null || !Countable(m.Definition)) continue;
                    if (m.IsSlave) { slaves.Add(m); continue; }
                    map[m.Slot.Index] = m;
                    weight[m.Slot.Index] = 1;
                }
            }
            foreach (var s in slaves)
                if (s.Master != null && s.Master.Slot != null && weight.ContainsKey(s.Master.Slot.Index))
                {
                    weight[s.Master.Slot.Index]++;
                    slaveOf[s.Slot.Index] = s.Master.Slot.Index;
                }
            return map;
        }

        private static int FallbackRank(Module m)
        {
            if (SlotName(m.Slot).StartsWith(HullRulesXml.SectorSlotPrefix)) return 3;
            switch (m.Definition.Category)
            {
                case ModuleCategory.Weapon: case ModuleCategory.Squadron: return 0;
                case ModuleCategory.Defense: return 1;
                default: return 2;
            }
        }

        /// <summary>The order the modules were fitted in: the recorded one, then the rest by the fallback order.</summary>
        private static List<int> FullOrder(Dictionary<int, Module> fitted, List<int> recorded)
        {
            var order = new List<int>();
            var seen = new HashSet<int>();
            if (recorded != null)
                foreach (int i in recorded)
                    if (fitted.ContainsKey(i) && seen.Add(i)) order.Add(i);
            var rest = new List<int>();
            foreach (var kv in fitted) if (!seen.Contains(kv.Key)) rest.Add(kv.Key);
            rest.Sort((a, b) =>
            {
                int c = FallbackRank(fitted[a]).CompareTo(FallbackRank(fitted[b]));
                return c != 0 ? c : a.CompareTo(b);
            });
            order.AddRange(rest);
            return order;
        }

        /// <summary>
        /// The capacity of a design: 'modules' holds the fitted modules (a ship, or the designer's prototype),
        /// 'veteran' the ship whose level, honorific and Shipwright count (null: a new ship, level 1).
        /// </summary>
        internal static Report Compute(ShipDesign design, Ship modules, Ship veteran, List<int> recorded)
        {
            var r = new Report();
            if (design == null || design.Layout == null || design.Layout.Slots == null) { r.Exempt = true; return r; }
            var layout = design.Layout;
            var byKey = new Dictionary<string, int>();
            foreach (var s in layout.Slots)
            {
                if (s == null || s.Definition == null) continue;
                byKey[SectionName(s) + "/" + SlotName(s)] = s.Index;
                r.Total++;
                if (!SlotName(s).StartsWith(HullRulesXml.SectorSlotPrefix)) r.Regular++;
            }
            string hull = design.Hull != null ? design.Hull.Name.ToString() : "";
            r.Exempt = r.Regular <= UtilityRegularSlots || design.IsMothershipDesign || hull.Contains("Hero") || hull.Contains("Mothership");
            r.Level = veteran != null ? LevelOf(veteran) : 1;
            r.Pct = r.Level >= VeteranLevel ? Mathf.RoundToInt(VeteranPct * 100f) : Mathf.RoundToInt(BasePct * 100f);
            r.BaseCap = Mathf.CeilToInt(r.Total * r.Pct / 100f - 1e-4f);
            if (veteran != null)
            {
                var e = ShipLog.Get(veteran, false);
                if (e != null && HonorificEffects.IsTopRank(e.Honorific)) r.Honorific = HonorificSlots;
                var o = Officers.Find(veteran, Officers.Kind.Shipwright);
                if (o != null) { r.Shipwright = Mathf.RoundToInt(Officers.Value(veteran, Officers.Kind.Shipwright)); r.ShipwrightTitle = Officers.Title(o); }
            }
            r.Cap = Mathf.Min(r.Total, r.BaseCap + r.Honorific + r.Shipwright);

            Dictionary<int, int> weight, slaveOf;
            var fitted = Fitted(modules, out weight, out slaveOf);
            foreach (var kv in fitted)
            {
                if (!AiModules.NeedsTwin(kv.Value.Definition.Name.ToString())) continue;
                Slot s = kv.Value.Slot;
                int twin = TwinSlot(layout, byKey, s);
                if (twin >= 0 && !fitted.ContainsKey(twin) && !slaveOf.ContainsKey(twin)) { weight[kv.Key]++; r.TwinOf[kv.Key] = twin; }
            }
            foreach (var w in weight.Values) r.Filled += w;
            // vanilla shield recharge modules: their twin slot must stay empty, or they do nothing (ShieldRecharge)
            foreach (var kv in fitted)
            {
                if (!ShieldRecharge.IsModule(kv.Value.Definition.Name.ToString())) continue;
                int twin = TwinSlot(layout, byKey, kv.Value.Slot);
                if (twin < 0 || (!fitted.ContainsKey(twin) && !slaveOf.ContainsKey(twin))) continue;
                r.Inactive.Add(kv.Key);
                r.InactiveModules.Add(kv.Value);
                r.TwinBlocked.Add(kv.Key);
            }
            if (r.Exempt) { r.ActiveFilled = r.Filled; return r; }
            int used = 0;
            foreach (int i in FullOrder(fitted, recorded))
            {
                if (r.TwinBlocked.Contains(i)) continue;
                int w = weight[i];
                if (used + w <= r.Cap) { used += w; continue; }
                r.Inactive.Add(i);
                r.InactiveModules.Add(fitted[i]);
                foreach (var kv in slaveOf) if (kv.Value == i) r.Inactive.Add(kv.Key);
            }
            r.ActiveFilled = used;
            return r;
        }

        internal static string Tooltip(Report r, bool forShip)
        {
            var sb = new StringBuilder();
            sb.Append("Capacity: how many slots may hold working modules.\n");
            if (r.Exempt) { sb.Append("No limit for this hull (utility hull, hero or mothership)."); return sb.ToString(); }
            sb.Append("\n").Append(r.Pct).Append("% of ").Append(r.Total).Append(" slots = ").Append(r.BaseCap)
              .Append("   (sector defences and slots still locked by research included; ").Append(r.Level >= VeteranLevel ? "80% at level 5 Elite or higher)" : "80% from level 5, Elite)");
            if (forShip)
            {
                sb.Append("\nHonorific of the third rank: ").Append(r.Honorific > 0 ? "+" + r.Honorific : "none (+2 with one)");
                sb.Append("\nShipwright officer: ").Append(r.Shipwright > 0 ? r.ShipwrightTitle + " +" + r.Shipwright : "none (+1 per rank)");
            }
            else sb.Append("\nA new ship starts at level 1. Veterans, honorifics and Shipwright officers add capacity (see the Ship Log).");
            sb.Append("\n= ").Append(r.Cap).Append(r.BaseCap + r.Honorific + r.Shipwright > r.Total ? " (all slots)" : "");
            sb.Append("\n\nFilled: ").Append(r.Filled).Append(" (a module that needs its twin slot empty counts 2)");
            if (r.Over) sb.Append("\nOver capacity: the modules fitted last are inactive (marked red). They are still built and cost upkeep, but do nothing.");
            if (r.TwinBlocked.Count > 0) sb.Append("\nShield recharge modules with a module in their twin slot are inactive (marked red): the twin slot must stay empty.");
            return sb.ToString();
        }

        // ------------------------------------------------------------------ fitting order (designer, saved with ships)

        private static readonly Dictionary<string, List<int>> orders = new Dictionary<string, List<int>>();

        private static string Signature(ShipDesign design, Ship modules)
        {
            var parts = new List<KeyValuePair<int, string>>();
            if (modules != null && modules.Sections != null)
                foreach (var section in modules.Sections)
                    if (section != null && section.Modules != null)
                        foreach (var m in section.Modules)
                            if (m != null && m.Slot != null && m.Definition != null && !m.IsSlave)
                                parts.Add(new KeyValuePair<int, string>(m.Slot.Index, m.Definition.Name.ToString()));
            parts.Sort((a, b) => a.Key.CompareTo(b.Key));
            ulong h = 14695981039346656037UL;
            System.Action<string> add = s => { foreach (char c in s) { h ^= c; h *= 1099511628211UL; } h ^= '|'; h *= 1099511628211UL; };
            add(design != null && design.Hull != null ? design.Hull.Name.ToString() : "?");
            foreach (var p in parts) add(p.Key.ToString(CultureInfo.InvariantCulture) + ":" + p.Value);
            return h.ToString("x16");
        }

        private static List<int> Recorded(ShipDesign design, Ship modules)
        {
            List<int> o;
            return orders.TryGetValue(Signature(design, modules), out o) ? o : null;
        }

        [HarmonyPatch(typeof(Ship), nameof(Ship.SerializeAttributes))]
        private static class Save
        {
            private static void Postfix(Ship __instance, IAttributesSerializer serializer)
            {
                try
                {
                    if (serializer.Mode == Serializer.SerializationMode.Write)
                    {
                        if (__instance.ShipDesign == null || !IsPlayerShip(__instance)) return;
                        string sig = Signature(__instance.ShipDesign, __instance);
                        List<int> o;
                        if (!orders.TryGetValue(sig, out o) || o == null || o.Count == 0) return;
                        var sb = new StringBuilder(sig).Append(';');
                        for (int i = 0; i < o.Count; i++) { if (i > 0) sb.Append(','); sb.Append(o[i].ToString(CultureInfo.InvariantCulture)); }
                        serializer.SerializeAttribute(SaveAttribute, sb.ToString());
                    }
                    else if (serializer.Mode == Serializer.SerializationMode.Read)
                    {
                        string s = serializer.SerializeAttribute<string>(SaveAttribute, null);
                        if (string.IsNullOrEmpty(s)) return;
                        int semi = s.IndexOf(';');
                        if (semi <= 0) return;
                        var list = new List<int>();
                        foreach (var p in s.Substring(semi + 1).Split(','))
                        {
                            int v;
                            if (int.TryParse(p, NumberStyles.Integer, CultureInfo.InvariantCulture, out v)) list.Add(v);
                        }
                        string sig = s.Substring(0, semi);
                        if (!orders.ContainsKey(sig)) orders[sig] = list;
                    }
                }
                catch (System.Exception e) { Plugin.Log.LogWarning("Capacity: save data: " + e.Message); }
            }
        }

        // ------------------------------------------------------------------ galaxy: the player's ships

        private static readonly HashSet<Module> inactive = new HashSet<Module>();
        private static readonly Dictionary<Module, ShipSection> detached = new Dictionary<Module, ShipSection>();
        private static readonly Dictionary<Ship, Report> reports = new Dictionary<Ship, Report>();
        private static int nextSync;
        private static bool syncError;

        internal static bool IsInactive(Module m) { return m != null && inactive.Count > 0 && inactive.Contains(m); }

        internal static void SyncSoon() { nextSync = 0; }

        /// <summary>A ship's capacity now (computed, not cached).</summary>
        internal static Report ForShip(Ship ship)
        {
            if (ship == null || ship.ShipDesign == null) return null;
            return Compute(ship.ShipDesign, ship, ship, Recorded(ship.ShipDesign, ship));
        }

        /// <summary>Survived a battle with every slot of its capacity filled (the Shipwright roll).</summary>
        internal static bool Full(Ship ship)
        {
            if (!IsPlayerShip(ship)) return false;
            var r = ForShip(ship);
            return r != null && !r.Exempt && r.Cap > 0 && r.ActiveFilled >= r.Cap;
        }

        /// <summary>From Plugin.Update: every two seconds, and right after a change.</summary>
        internal static void Update()
        {
            if (!HullRules.Enabled || Time.frameCount < nextSync) return;
            nextSync = Time.frameCount + 120;
            try { Sync(); }
            catch (System.Exception e) { if (!syncError) Plugin.Log.LogWarning("Capacity: " + e); syncError = true; }
        }

        private static readonly StaticString Health = "Health", MaxHealth = "MaximumHealth";

        private static void Sync()
        {
            var empire = Gui.PlayerEmpire;
            if (empire == null) return;
            var dod = empire.GetAgency<DepartmentOfDefense>();
            if (dod == null || dod.Fleets == null) return;
            var want = new HashSet<Module>();
            var owner = new Dictionary<Module, Ship>();
            reports.Clear();
            foreach (var fleet in dod.Fleets)
            {
                if (fleet == null || fleet.Ships == null) continue;
                foreach (var ship in fleet.Ships)
                {
                    if (ship == null || ship.Disposed || ship.ShipDesign == null || !IsPlayerShip(ship)) continue;
                    var r = ForShip(ship);
                    if (r == null) continue;
                    reports[ship] = r;
                    foreach (var m in r.InactiveModules) { want.Add(m); owner[m] = ship; }
                }
            }
            var touched = new HashSet<Ship>();
            // modules active again: back onto their section
            var back = new List<Module>();
            foreach (var kv in detached) if (!want.Contains(kv.Key)) back.Add(kv.Key);
            foreach (var m in back)
            {
                var section = detached[m];
                detached.Remove(m);
                if (m.Disposed || section == null || section.SimulationObject == null || m.SimulationObject == null) continue;
                if (m.SimulationObject.Parent == null) section.SimulationObject.AddChild(m.SimulationObject);
                section.Refresh();
            }
            int newly = 0;
            foreach (var m in want)
            {
                if (detached.ContainsKey(m) || m.SimulationObject == null) continue;
                Ship ship = owner[m];
                ShipSection section = null;
                foreach (var s in ship.Sections) if (s != null && s.Modules != null && s.Modules.Contains(m)) { section = s; break; }
                if (section == null || section.SimulationObject == null) continue;
                if (m.SimulationObject.Parent == section.SimulationObject) section.SimulationObject.RemoveChild(m.SimulationObject);
                detached[m] = section;
                section.Refresh();
                touched.Add(ship);
                newly++;
            }
            foreach (var ship in touched)
            {
                ship.Refresh();
                foreach (var s in ship.Sections)
                {
                    if (s == null) continue;
                    float max = s.GetPropertyValue(MaxHealth), cur = s.GetPropertyValue(Health);
                    if (max > 0f && cur > max + 0.5f) { s.SetPropertyBaseValue(Health, max); s.Refresh(); }
                }
            }
            inactive.Clear();
            foreach (var m in want) inactive.Add(m);
            if (newly > 0 || back.Count > 0)
                Plugin.Log.LogInfo("Capacity: " + newly + " module(s) inactive now, " + back.Count + " active again (" + inactive.Count + " inactive on " + CountShips(owner) + " ship(s))");
        }

        private static int CountShips(Dictionary<Module, Ship> owner)
        {
            var s = new HashSet<Ship>();
            foreach (var kv in owner) s.Add(kv.Value);
            return s.Count;
        }

        // ------------------------------------------------------------------ battle: the encounter and battle copies

        [HarmonyPatch(typeof(EncounterShipSection), nameof(EncounterShipSection.BuildEncounterModules))]
        private static class EncounterCopy
        {
            private static void Postfix(EncounterShipSection __instance)
            {
                if (inactive.Count == 0 || __instance.Modules == null || __instance.SimulationObject == null) return;
                try
                {
                    bool changed = false;
                    foreach (var em in __instance.Modules)
                        if (em != null && IsInactive(em.Module) && em.SimulationObject != null && em.SimulationObject.Parent == __instance.SimulationObject)
                        {
                            __instance.SimulationObject.RemoveChild(em.SimulationObject);
                            changed = true;
                        }
                    if (changed) __instance.Refresh();
                }
                catch (System.Exception e) { Plugin.Log.LogWarning("Capacity: encounter: " + e.Message); }
            }
        }

        [HarmonyPatch(typeof(BattleSimulationEntity), "PostInitialize")]
        private static class BattleCopy
        {
            private static void Postfix(BattleSimulationEntity __instance)
            {
                var section = __instance as BattleSimulationShipSection;
                if (section == null || inactive.Count == 0 || section.Modules == null || section.SimulationObject == null) return;
                try
                {
                    int n = 0;
                    foreach (var bm in section.Modules)
                        if (bm != null && IsInactive(bm.Module) && bm.SimulationObject != null && bm.SimulationObject.Parent == section.SimulationObject)
                        {
                            section.SimulationObject.RemoveChild(bm.SimulationObject);
                            n++;
                        }
                    if (n > 0)
                    {
                        section.Refresh();
                        Plugin.Log.LogInfo(Phase0Logging.Stamp() + " CAPACITY battle section " + section.EncounterEntityGUID + ": " + n + " inactive module(s)");
                    }
                }
                catch (System.Exception e) { Plugin.Log.LogWarning("Capacity: battle: " + e.Message); }
            }
        }

        [HarmonyPatch(typeof(BattleSimulationModule_Weapon), nameof(BattleSimulationModule_Weapon.PhaseUpdate))]
        [HarmonyPriority(Priority.First)]
        private static class NoFire
        {
            private static bool Prefix(BattleSimulationModule_Weapon __instance)
            {
                if (inactive.Count == 0) return true;
                try { return !IsInactive(__instance.Module); } catch { return true; }
            }
        }

        // ------------------------------------------------------------------ designer: order, Capacity line, red glow, twin ghost

        private static readonly AccessTools.FieldRef<ShipDesignEditionPanel, List<ShipDesignEditionSlotItem>> slotItemsRef =
            AccessTools.FieldRefAccess<ShipDesignEditionPanel, List<ShipDesignEditionSlotItem>>("slotItems");

        private static GuiShipDesign trackDesign;
        private static Dictionary<int, string> trackMap;
        private static List<int> trackOrder;
        private static int nextTrack;
        private static Report shown;
        private static bool designerError;

        private static Dictionary<int, string> MapOf(Ship modules)
        {
            var map = new Dictionary<int, string>();
            if (modules == null || modules.Sections == null) return map;
            foreach (var section in modules.Sections)
                if (section != null && section.Modules != null)
                    foreach (var m in section.Modules)
                        if (m != null && m.Slot != null && m.Definition != null && !m.IsSlave && Countable(m.Definition))
                            map[m.Slot.Index] = m.Definition.Name.ToString();
            return map;
        }

        /// <summary>The report shown in the designer now (null when the designer is closed or not the player's).</summary>
        internal static Report Shown { get { return shown; } }

        /// <summary>From HullRules.DesignerOverlay (repaint), designer shown.</summary>
        internal static void Designer(ShipDesignEditionPanel p)
        {
            if (!HullRules.Enabled || p == null || !p.Shown) { shown = null; return; }
            if (Time.frameCount < nextTrack) return;
            nextTrack = Time.frameCount + 10;
            try
            {
                var g = p.GuiShipDesign;
                var design = g != null ? g.ShipDesign : null;
                if (design == null || design.Ship == null || !design.IsValid || (p.InspectedEmpire != null && p.InspectedEmpire.IsControlledByAI)) { shown = null; Visuals(p, null); Row(p, null); return; }
                var map = MapOf(design.Ship);
                if (g != trackDesign || trackOrder == null)
                {
                    trackDesign = g;
                    trackMap = map;
                    Dictionary<int, int> w, sl;
                    trackOrder = FullOrder(Fitted(design.Ship, out w, out sl), Recorded(design, design.Ship));
                }
                else
                {
                    bool changed = false;
                    foreach (var kv in trackMap)
                    {
                        string now;
                        if (!map.TryGetValue(kv.Key, out now) || now != kv.Value) { trackOrder.Remove(kv.Key); changed = true; }
                    }
                    foreach (var kv in map)
                    {
                        string before;
                        if (!trackMap.TryGetValue(kv.Key, out before) || before != kv.Value) { trackOrder.Remove(kv.Key); trackOrder.Add(kv.Key); changed = true; }
                    }
                    trackMap = map;
                    if (changed) orders[Signature(design, design.Ship)] = new List<int>(trackOrder);
                }
                var veteran = ShipLog.Current != null && p.GuiShip != null && p.GuiShip.Ship == ShipLog.Current ? ShipLog.Current : null;
                shown = Compute(design, design.Ship, veteran, trackOrder);
                Visuals(p, shown);
                Row(p, shown, veteran != null);
            }
            catch (System.Exception e) { if (!designerError) Plugin.Log.LogWarning("Capacity: designer: " + e); designerError = true; }
        }

        // ---- the Capacity line at the bottom of Structural Information (a copy of the Role line)

        private static ShipDesignEditionPanel rowPanel;
        private static GameObject row;
        private static AgePrimitiveLabel rowValue;
        private static AgeTooltip rowTooltip;
        private static readonly Color InactiveTint = new Color(1f, 0.66f, 0.62f, 1f);

        private static void Row(ShipDesignEditionPanel p, Report r, bool forShip = false)
        {
            if (r == null) { if (row != null) row.SetActive(false); return; }
            if (row == null || rowPanel != p || rowValue == null) BuildRow(p);
            if (row == null) return;
            if (!row.activeSelf) { row.SetActive(true); Arrange(p); }
            string text = r.Exempt ? "No limit" : r.Filled + " / " + r.Cap;
            if (rowValue.Text != text) rowValue.Text = text;
            Color c = r.Over ? InactiveTint : Color.white;
            if (rowValue.TintColor != c) rowValue.TintColor = c;
            if (rowTooltip != null) rowTooltip.Content = Tooltip(r, forShip);
            FitBox(OffenseBox.StructuralBox);
        }

        private static bool fitLogged;

        /// <summary>Structural Information grows to hold the Capacity line (its frame and what lies below follow).</summary>
        private static void FitBox(AgeTransform box)
        {
            var at = row != null && row.activeInHierarchy ? row.GetComponent<AgeTransform>() : null;
            if (at == null || box == null) return;
            Rect b = box.GetGlobalPosition(), rr = at.GetGlobalPosition();
            float need = rr.yMax + 10f - b.y;
            if (need <= b.height + 0.5f) return;
            if (box.AttachBottom) box.PixelOffsetBottom += need - b.height;
            else box.Height = need;
            if (!fitLogged) { fitLogged = true; Plugin.Log.LogInfo("Capacity: Structural Information height " + b.height.ToString("0") + " -> " + need.ToString("0") + (box.AttachBottom ? " (bottom offset)" : "")); }
        }

        /// <summary>The bottom of the Capacity line in global (unscaled) units, or 0 when it is not shown.</summary>
        internal static float RowBottom()
        {
            var at = row != null && row.activeInHierarchy ? row.GetComponent<AgeTransform>() : null;
            return at != null ? at.GetGlobalPosition().yMax : 0f;
        }

        private static void BuildRow(ShipDesignEditionPanel p)
        {
            if (row != null) Object.Destroy(row);
            row = null; rowValue = null; rowTooltip = null; rowPanel = p;
            if (p.RoleLabel == null || p.CharacteristicsTable == null || p.TopLeftTableMainContent == null) return;
            Transform t = p.RoleLabel.transform;
            var path = new List<int>();
            while (t != null && t.parent != p.CharacteristicsTable.transform) { path.Insert(0, t.GetSiblingIndex()); t = t.parent; }
            if (t == null) { Plugin.Log.LogInfo("Capacity: Role line not found in Structural Information"); return; }
            row = Object.Instantiate(t.gameObject);
            row.name = "TacticalCapacityRow";
            row.transform.SetParent(p.TopLeftTableMainContent.transform, false);
            row.transform.SetAsLastSibling();
            Transform v = row.transform;
            foreach (int i in path) { if (i >= v.childCount) { v = null; break; } v = v.GetChild(i); }
            rowValue = v != null ? v.GetComponent<AgePrimitiveLabel>() : null;
            foreach (var l in row.GetComponentsInChildren<AgePrimitiveLabel>(true))
            {
                l.DisableAutoLocalize = true;
                if (l != rowValue) l.Text = "Capacity";
            }
            if (rowValue == null) { Plugin.Log.LogInfo("Capacity: no value label in the copied Role line"); Object.Destroy(row); row = null; return; }
            rowTooltip = rowValue.GetComponent<AgeTooltip>();
            if (rowTooltip == null && rowValue.AgeTransform != null) rowTooltip = rowValue.AgeTransform.AgeTooltip;
            foreach (var tip in row.GetComponentsInChildren<AgeTooltip>(true)) { tip.Class = ""; tip.Target = null; tip.Content = ""; }
            if (rowTooltip == null) rowTooltip = row.GetComponentInChildren<AgeTooltip>(true);
            Arrange(p);
            Plugin.Log.LogInfo("Capacity: line added to Structural Information");
        }

        private static void Arrange(ShipDesignEditionPanel p)
        {
            try { p.TopLeftTableMainContent.ArrangeChildren(); p.TopLeftTable.ArrangeChildren(); } catch { }
        }

        // ---- slot buttons: a soft red glow around inactive modules, a faint copy of a twin module in its twin slot

        private class Marks { public AgePrimitiveImage Glow, Ghost; }
        private static readonly Dictionary<ShipDesignEditionSlotItem, Marks> marks = new Dictionary<ShipDesignEditionSlotItem, Marks>();
        private static Texture2D glowTexture;
        // the halo reaches 0.14 of the button's size beyond it (was 0.7: 20 %)
        private const float GlowSize = 1.14f;
        private static readonly Color GlowTint = new Color(1f, 0.32f, 0.26f, 0.9f), GhostTint = new Color(1f, 1f, 1f, 0.8f), GhostInactiveTint = new Color(1f, 0.62f, 0.58f, 0.8f);

        private static Texture2D GlowTexture()
        {
            if (glowTexture != null) return glowTexture;
            const int n = 64;
            var tex = new Texture2D(n, n, TextureFormat.ARGB32, false);
            tex.wrapMode = TextureWrapMode.Clamp;
            var px = new Color[n * n];
            for (int y = 0; y < n; y++)
                for (int x = 0; x < n; x++)
                {
                    float dx = (x + 0.5f) / n * 2f - 1f, dy = (y + 0.5f) / n * 2f - 1f;
                    float d = Mathf.Sqrt(dx * dx + dy * dy);
                    // a thin soft ring just outside the slot button: rises from 0.80, peaks at 0.88, gone by 1.0
                    float a = d < 0.88f ? Mathf.SmoothStep(0f, 1f, (d - 0.80f) / 0.08f) : Mathf.SmoothStep(1f, 0f, (d - 0.88f) / 0.12f);
                    px[y * n + x] = new Color(1f, 1f, 1f, Mathf.Clamp01(a));
                }
            tex.SetPixels(px);
            tex.Apply();
            glowTexture = tex;
            return tex;
        }

        private static AgePrimitiveImage MakeImage(ShipDesignEditionSlotItem item, string name, bool behind)
        {
            if (item.ModuleImage == null) return null;
            var go = Object.Instantiate(item.ModuleImage.gameObject);
            go.name = name;
            go.transform.SetParent(item.transform, false);
            if (behind) go.transform.SetAsFirstSibling(); else go.transform.SetAsLastSibling();
            var img = go.GetComponent<AgePrimitiveImage>();
            var at = go.GetComponent<AgeTransform>();
            if (at != null)
            {
                at.AttachLeft = at.AttachRight = at.AttachTop = at.AttachBottom = false;
                at.LocalMatrix = false; // the item's own scale applies, not the module icon's
                at.NoOverroll = true;   // never takes the mouse or a tooltip from the slot button
            }
            return img;
        }

        private static void Place(AgePrimitiveImage img, ShipDesignEditionSlotItem item, float size)
        {
            var at = img.AgeTransform;
            var it = item.AgeTransform;
            if (at == null || it == null) return;
            float w = it.Width * size, h = it.Height * size;
            at.X = (it.Width - w) * 0.5f;
            at.Y = (it.Height - h) * 0.5f;
            at.Width = w;
            at.Height = h;
        }

        private static void Show(AgePrimitiveImage img, bool on)
        {
            if (img == null || img.AgeTransform == null) return;
            if (img.AgeTransform.Visible != on) img.AgeTransform.Visible = on;
        }

        private static void Visuals(ShipDesignEditionPanel p, Report r)
        {
            var items = slotItemsRef(p);
            var dead = new List<ShipDesignEditionSlotItem>();
            foreach (var kv in marks) if (kv.Key == null) dead.Add(kv.Key);
            foreach (var d in dead) marks.Remove(d);
            if (items == null) return;
            var byIndex = new Dictionary<int, ShipDesignEditionSlotItem>();
            foreach (var item in items)
                if (item != null && item.GuiSlot != null && item.GuiSlot.Slot != null) byIndex[item.GuiSlot.Slot.Index] = item;
            // twin slot -> the twin module's item
            var ghostOf = new Dictionary<int, int>();
            if (r != null) foreach (var kv in r.TwinOf) ghostOf[kv.Value] = kv.Key;
            foreach (var kv in byIndex)
            {
                var item = kv.Value;
                Marks mk;
                bool red = r != null && r.Inactive.Contains(kv.Key);
                int master;
                bool ghost = r != null && ghostOf.TryGetValue(kv.Key, out master) && byIndex.ContainsKey(master) && item.GuiSlot.GuiModule == null;
                bool ghostRed = ghost && r.Inactive.Contains(ghostOf[kv.Key]);
                if (!marks.TryGetValue(item, out mk))
                {
                    if (!red && !ghost) continue;
                    marks[item] = mk = new Marks();
                }
                if (red || ghostRed)
                {
                    if (mk.Glow == null)
                    {
                        mk.Glow = MakeImage(item, "TacticalInactiveGlow", true);
                        if (mk.Glow != null) { mk.Glow.Image = GlowTexture(); mk.Glow.TintColor = GlowTint; }
                    }
                    if (mk.Glow != null) Place(mk.Glow, item, GlowSize);
                }
                Show(mk.Glow, red || ghostRed);
                if (ghost)
                {
                    var src = byIndex[ghostOf[kv.Key]].ModuleImage;
                    if (mk.Ghost == null) mk.Ghost = MakeImage(item, "TacticalTwinGhost", false);
                    if (mk.Ghost != null && src != null)
                    {
                        if (mk.Ghost.Image != src.Image) mk.Ghost.Image = src.Image;
                        Color c = ghostRed ? GhostInactiveTint : GhostTint;
                        if (mk.Ghost.TintColor != c) mk.Ghost.TintColor = c;
                        Place(mk.Ghost, item, 0.75f); // about as large as a fitted module's icon
                    }
                }
                Show(mk.Ghost, ghost);
            }
        }

        /// <summary>Apply / Upgrade: the button's tooltip says how many modules would be inactive.</summary>
        [HarmonyPatch(typeof(ShipDesignEditionPanel), "RefreshApplyButtonAndExplain")]
        private static class ApplyWarning
        {
            private static void Postfix(ShipDesignEditionPanel __instance, AgeControlButton button)
            {
                try
                {
                    nextTrack = 0;
                    Designer(__instance); // the module just fitted or removed counts, not the last periodic count
                    var r = shown;
                    if (r == null || !r.Over || button == null || button.AgeTransform == null || button.AgeTransform.AgeTooltip == null) return;
                    int n = r.InactiveModules.Count;
                    button.AgeTransform.AgeTooltip.Content += "\n\n[Capacity " + r.Filled + " / " + r.Cap + "] " + n + (n == 1 ? " module" : " modules") +
                                                             " will be inactive: still built and paid for, but doing nothing.";
                }
                catch { }
            }
        }
    }
}
