using System.Collections.Generic;
using HarmonyLib;

namespace TacticalCombat
{
    /// <summary>
    /// Effects of the combat support modules (ShipModsXml) and the twin-slot rule of the small hangars.
    ///  - Firing Range / Combat Movement Range: +% on the ship's weapon ranges / movement range per turn.
    ///  - Support Thrusters (module ids "Turn"): +degrees on the turn, pitch and tilt limit; does nothing if its twin
    ///    support slot holds a module.
    ///  - Broadside Stabilizers: +% range for weapons in side-facing slots; also needs its twin slot empty.
    ///  - Forward Fire Control (weapon slot and its twin, tiers 1-3): +15/20/25 % damage of weapons in front-facing
    ///    slots and in the core section (applied to each hit, HonorificEffects.AddDamage); needs its twin empty.
    ///  - Squadron Relay Array (medium and large hulls, tiers 1-3): +20/30/40 % movement range per turn for the
    ///    ship's own squadrons; needs its twin support slot empty.
    ///  - Small hangar: its squadrons cannot be launched if the twin weapon slot holds a module.
    /// Bonuses from these modules add to escort-module bonuses.
    /// </summary>
    internal static class ShipMods
    {
        internal class Info
        {
            public int RangePct, MovePct, TurnDeg, BroadsidePct, OverchargePct, SquadRangePct, ForwardPct;
            public bool TurnBlocked, BroadsideBlocked, OverchargeBlocked, RangeBlocked, SquadRelayBlocked, ForwardBlocked;
            public readonly List<Module> Modules = new List<Module>();          // combat modules fitted
            public readonly HashSet<Module> BlockedHangars = new HashSet<Module>(); // small hangars with an occupied twin
            public readonly List<Module> SmallHangars = new List<Module>();
        }

        private static readonly Dictionary<Ship, Info> cache = new Dictionary<Ship, Info>();
        private static readonly Info empty = new Info();

        internal static void Clear() { cache.Clear(); }

        /// <summary>Cached per ship (battle: designs do not change).</summary>
        internal static Info Of(Ship ship)
        {
            if (ship == null) return empty;
            Info i;
            if (cache.TryGetValue(ship, out i)) return i;
            i = Find(ship);
            cache[ship] = i;
            return i;
        }

        /// <summary>Uncached (ship designer).</summary>
        internal static Info Find(Ship ship)
        {
            var info = new Info();
            if (ship == null || ship.Sections == null) return info;
            foreach (var section in ship.Sections)
            {
                if (section == null || section.Modules == null) continue;
                foreach (var m in section.Modules)
                {
                    if (m == null || m.Definition == null || m.IsSlave || Capacity.IsInactive(m)) continue;
                    string name = m.Definition.Name.ToString();
                    ShipModsXml.Kind k; int tier;
                    if (ShipModsXml.Parse(name, out k, out tier))
                    {
                        info.Modules.Add(m);
                        int v = k.Values[tier];
                        switch (k.Key)
                        {
                            case "Range":
                                if (EscortAuras.TwinOccupied(ship, section, m)) info.RangeBlocked = true;
                                else info.RangePct = System.Math.Max(info.RangePct, v);
                                break;
                            case "Move": info.MovePct = System.Math.Max(info.MovePct, v); break;
                            case "SquadRange": info.SquadRangePct = System.Math.Max(info.SquadRangePct, v); break;
                            case "Forward":
                                if (EscortAuras.TwinOccupied(ship, section, m)) info.ForwardBlocked = true;
                                else info.ForwardPct = System.Math.Max(info.ForwardPct, v);
                                break;
                            case "SquadRelay":
                                if (EscortAuras.TwinOccupied(ship, section, m)) info.SquadRelayBlocked = true;
                                else info.SquadRangePct = System.Math.Max(info.SquadRangePct, v);
                                break;
                            case "Turn":
                                if (EscortAuras.TwinOccupied(ship, section, m)) info.TurnBlocked = true;
                                else info.TurnDeg = System.Math.Max(info.TurnDeg, v);
                                break;
                            case "Overcharge":
                                if (EscortAuras.TwinOccupied(ship, section, m)) info.OverchargeBlocked = true;
                                else info.OverchargePct = System.Math.Max(info.OverchargePct, v);
                                break;
                            case "Broadside":
                                if (EscortAuras.TwinOccupied(ship, section, m)) info.BroadsideBlocked = true;
                                else info.BroadsidePct = System.Math.Max(info.BroadsidePct, v);
                                break;
                        }
                    }
                    else if (ShipModsXml.IsSmallHangar(name)) // small hangars (repair bot copies included): twin slot
                    {
                        info.SmallHangars.Add(m);
                        if (EscortAuras.TwinOccupied(ship, section, m)) info.BlockedHangars.Add(m);
                    }
                }
            }
            return info;
        }

        private static Ship ShipOf(GalaxyEncounterShip s) { return s != null && s.EncounterShip != null ? s.EncounterShip.Ship : null; }

        /// <summary>Weapon range share (0.1 = +10%).</summary>
        internal static float RangeBonus(GalaxyEncounterShip s) { return Of(ShipOf(s)).RangePct / 100f; }

        internal static float RangeBonus(ulong shipGuid) { return RangeBonus(WeaponPlanning.ShipByGuid(shipGuid)); }

        /// <summary>Broadside Stabilizers: extra range share for a weapon in a side-facing slot (0 for other slots).</summary>
        internal static float BroadsideBonus(Ship ship, SlotDefinition slot) { return ship != null && IsSide(slot) ? Of(ship).BroadsidePct / 100f : 0f; }

        internal static float BroadsideBonus(GalaxyEncounterShip s, SlotDefinition slot) { return BroadsideBonus(ShipOf(s), slot); }

        /// <summary>A slot whose (first) firing arc points to port or starboard, as the designer's "Side arc".</summary>
        internal static bool IsSide(SlotDefinition slot)
        {
            if (slot == null || slot.LinesOfSight == null || slot.LinesOfSight.Count == 0) return false;
            float z = slot.LinesOfSight[0].Direction.z;
            return z <= 0.7f && z >= -0.7f;
        }

        /// <summary>Movement range share (0.1 = +10%).</summary>
        internal static float MoveBonus(GalaxyEncounterShip s) { return Of(ShipOf(s)).MovePct / 100f; }

        /// <summary>Squadron Relay Array: extra movement range share for the ship's squadrons (0.3 = +30%).</summary>
        internal static float SquadronRangeBonus(Ship ship) { return Of(ship).SquadRangePct / 100f; }

        /// <summary>
        /// Forward Fire Control: extra damage share for a weapon in a front-facing slot or in the core section
        /// (0.2 = +20%), 0 for other weapons.
        /// </summary>
        internal static float ForwardBonus(Ship ship, BattleSimulationModule_Weapon w)
        {
            var info = Of(ship);
            if (info.ForwardPct <= 0 || w == null) return 0f;
            bool core = false;
            try
            {
                var m = w.Module;
                core = m != null && m.Slot != null && m.Slot.SectionDefinition != null && m.Slot.SectionDefinition.Name.ToString() == "CoreSection";
            }
            catch { }
            return core || Emp.IsFront(w.SlotDefinition) ? info.ForwardPct / 100f : 0f;
        }

        /// <summary>Extra turn angle in degrees.</summary>
        internal static float TurnDegrees(GalaxyEncounterShip s) { return Of(ShipOf(s)).TurnDeg; }

        // ---- Firing Range goes into weapon slots (a support module: the game would only let it into support slots)

        private static bool IsWeaponSlot(SlotDefinition slot)
        {
            if (slot is WeaponSlotDefinition) return true;
            var cats = slot.RestrictedModuleCategories;
            if (cats == null) return false;
            foreach (var c in cats) if (c == ModuleCategory.Weapon) return true;
            return false;
        }

        private static bool IsWeaponSlotModule(ModuleDefinition m)
        {
            ShipModsXml.Kind k; int tier;
            return m != null && ShipModsXml.Parse(m.Name.ToString(), out k, out tier) && k.WeaponSlot;
        }

        private static void Rebind(SlotDefinition slot, ModuleDefinition module, Amplitude.Unity.Framework.PrerequisiteContext context, ref bool result)
        {
            if (!IsWeaponSlotModule(module)) return;
            result = IsWeaponSlot(slot) && Amplitude.Unity.Framework.PrerequisiteHelper.CheckPrerequisites(context, slot);
        }

        [HarmonyPatch(typeof(SlotDefinition), nameof(SlotDefinition.CanModuleBeBound))]
        private static class AnySlot
        {
            private static void Postfix(SlotDefinition __instance, ModuleDefinition moduleDefinition, Amplitude.Unity.Framework.PrerequisiteContext context, ref bool __result)
            {
                Rebind(__instance, moduleDefinition, context, ref __result);
            }
        }

        [HarmonyPatch(typeof(WeaponSlotDefinition), nameof(WeaponSlotDefinition.CanModuleBeBound))]
        private static class WeaponSlotOnly
        {
            private static void Postfix(SlotDefinition __instance, ModuleDefinition moduleDefinition, Amplitude.Unity.Framework.PrerequisiteContext context, ref bool __result)
            {
                Rebind(__instance, moduleDefinition, context, ref __result);
            }
        }

        // ---- tech tree: the single modded modules are shown through one "Combat Modules" entry per era

        [HarmonyPatch(typeof(GuiTechnologyStage), "BuildListOfUnlockedGuiUnlocks")]
        private static class EraRing
        {
            private static void Postfix(GuiTechnologyStage __instance)
            {
                if (__instance.TechnologyUnlocks != null)
                    __instance.TechnologyUnlocks.RemoveAll(u => u != null && ShipModsXml.SummarizedOnTechTree(u.Name));
            }
        }

        [HarmonyPatch(typeof(GuiTechnology2), "BuildListOfUnlockedGuiUnlocks")]
        private static class TechNode
        {
            private static void Postfix(GuiTechnology2 __instance)
            {
                if (__instance.TechnologyUnlocks != null)
                    __instance.TechnologyUnlocks.RemoveAll(u => u != null && ShipModsXml.SummarizedOnTechTree(u.Name));
            }
        }

        /// <summary>True when this squadron comes from a small hangar whose twin weapon slot is taken.</summary>
        internal static bool HangarBlocked(GalaxyEncounterModule_Squadron sq)
        {
            try
            {
                var m = sq != null && sq.EncounterModule != null ? sq.EncounterModule.Module : null;
                if (m == null || m.Definition == null) return false;
                if (Capacity.IsInactive(m)) return true; // over the ship's module capacity
                string n = m.Definition.Name.ToString();
                if (!ShipModsXml.IsSmallHangar(n)) return false;
                var carrier = SquadronUi.CarrierOf(sq);
                return Of(ShipOf(carrier)).BlockedHangars.Contains(m);
            }
            catch { return false; }
        }
    }
}
