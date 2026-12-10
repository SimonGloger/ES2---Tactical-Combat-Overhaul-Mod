using System.Collections.Generic;
using Amplitude.Unity.Framework;
using Amplitude.Unity.Simulation;
using HarmonyLib;
using UnityEngine;

namespace TacticalCombat
{
    /// <summary>
    /// Escort modules in battle (see EscortXml for the modules themselves).
    ///  - A small ship's escort module works while that ship escorts a capital (mod squads, Shift+click).
    ///  - It must sit in a support slot whose twin is empty, otherwise it does nothing.
    ///  - A ship benefits from each aura type (effect and who it targets) once: of a capital's escorts with the
    ///    same type, the first (attach order) with a working module counts; different types all work.
    ///  - Effects: weapon / squadron damage, accuracy and flotilla damage as descriptors on the battle ship
    ///    (EscortXml auras, refreshed every battle phase); shield and hull recharge at every phase start after the
    ///    first; turn angle, movement range and weapon range through the mod's own rules.
    /// </summary>
    internal static class EscortAuras
    {
        internal class Info
        {
            public EscortXml.Effect Effect;
            public string Target;
            public int Tier;
            public bool TwinBlocked;
            public Module Module;
            public bool Boosted; // carried by a Support class ship: +50%
            public int Percent { get { return EscortXml.PercentOf(Effect, Tier, Boosted); } }
        }

        internal enum State { None, Active, NotEscorting, OtherEscortActive, TwinBlocked }

        private static readonly Dictionary<Ship, Info> cache = new Dictionary<Ship, Info>();
        private static readonly HashSet<Ship> none = new HashSet<Ship>();

        internal static void Clear()
        {
            cache.Clear();
            none.Clear();
            applied.Clear();
            recharged.Clear();
        }

        /// <summary>The ship design's escort module (null if it has none).</summary>
        internal static Info Of(Ship ship)
        {
            if (ship == null || ship.Sections == null) return null;
            Info info;
            if (cache.TryGetValue(ship, out info)) return info;
            if (none.Contains(ship)) return null;
            info = Find(ship);
            if (info != null) cache[ship] = info; else none.Add(ship);
            return info;
        }

        /// <summary>Uncached (ship designer: the design changes while it is edited).</summary>
        internal static Info Find(Ship ship)
        {
            if (ship == null || ship.Sections == null) return null;
            foreach (var section in ship.Sections)
            {
                if (section == null || section.Modules == null) continue;
                foreach (var m in section.Modules)
                {
                    if (m == null || m.Definition == null || m.IsSlave || Capacity.IsInactive(m)) continue;
                    EscortXml.Effect e; string t; int tier;
                    if (!EscortXml.Parse(m.Definition.Name.ToString(), out e, out t, out tier)) continue;
                    return new Info { Effect = e, Target = t, Tier = tier, Module = m, TwinBlocked = TwinOccupied(ship, section, m), Boosted = SupportHull.IsSupport(ship) };
                }
            }
            return null;
        }

        /// <summary>Is the module's twin slot (the other half of its pair) holding a module?</summary>
        internal static bool TwinOccupied(Ship ship, ShipSection section, Module m)
        {
            if (m.Slot == null || m.Slot.Definition == null || section.Definition == null) return false;
            string slot = m.Slot.Definition.Name.ToString();
            string sec = section.Definition.Name.ToString();
            string mirror = HullRulesXml.MirrorSection(sec) ?? sec;
            bool isCopy = slot.EndsWith(HullRulesXml.CopySuffix);
            string twinSlot = isCopy ? slot.Substring(0, slot.Length - HullRulesXml.CopySuffix.Length) : slot + HullRulesXml.CopySuffix;
            foreach (var s in ship.Sections)
            {
                if (s == null || s.Definition == null || s.Definition.Name.ToString() != mirror || s.Modules == null) continue;
                foreach (var o in s.Modules)
                    if (o != null && o != m && o.Definition != null && o.Slot != null && o.Slot.Definition != null &&
                        o.Slot.Definition.Name.ToString() == twinSlot)
                        return true;
            }
            return false;
        }

        private static Ship ShipOf(ulong guid)
        {
            var s = WeaponPlanning.ShipByGuid(guid);
            return s != null && s.EncounterShip != null ? s.EncounterShip.Ship : null;
        }

        /// <summary>Whether this escort's module works now, and for which capital.</summary>
        internal static State StateOf(ulong escort, out ulong capital, out Info info)
        {
            capital = 0;
            info = Of(ShipOf(escort));
            if (info == null) return State.None;
            if (info.TwinBlocked) return State.TwinBlocked;
            if (info.Target == EscortXml.PackTarget) return State.None; // Pack Lead modules: see Squads.PackStateText
            if (!Squads.CapitalOf(escort, out capital) || Squads.IsPackSquad(capital)) return State.NotEscorting;
            var cap = WeaponPlanning.ShipByGuid(capital);
            if (cap == null || !cap.IsValid()) return State.NotEscorting;
            foreach (var e in Squads.EscortsOf(capital))
            {
                if (e == escort) return State.Active;
                var es = WeaponPlanning.ShipByGuid(e);
                if (es == null || !es.IsValid()) continue;
                var other = Of(ShipOf(e));
                // only an earlier working module of the same type (effect and target) blocks this one
                if (other != null && !other.TwinBlocked && other.Effect.Key == info.Effect.Key && other.Target == info.Target)
                    return State.OtherEscortActive;
            }
            return State.NotEscorting;
        }

        private static ulong StartFlotilla(ulong ship)
        {
            ulong f;
            if (startFlotilla.TryGetValue(ship, out f)) return f;
            var s = WeaponPlanning.ShipByGuid(ship);
            f = s != null && s.EncounterShip != null ? (ulong)s.EncounterShip.FlotillaEncounterGUID : 0;
            startFlotilla[ship] = f;
            return f;
        }

        private static readonly Dictionary<ulong, ulong> startFlotilla = new Dictionary<ulong, ulong>();

        /// <summary>Percent bonuses (effect key -> percent) this ship gets from escort modules right now.</summary>
        private static readonly Dictionary<ulong, Dictionary<string, int>> bonusCache = new Dictionary<ulong, Dictionary<string, int>>();
        private static int bonusFrame = -1;

        /// <summary>Cached for the current frame (planning asks many times per frame; the result changes rarely).</summary>
        internal static Dictionary<string, int> BonusesFor(ulong ship)
        {
            int frame = Time.frameCount;
            if (frame != bonusFrame) { bonusCache.Clear(); bonusFrame = frame; }
            Dictionary<string, int> cached;
            if (bonusCache.TryGetValue(ship, out cached)) return cached;
            cached = ComputeBonuses(ship);
            bonusCache[ship] = cached;
            return cached;
        }

        private static Dictionary<string, int> ComputeBonuses(ulong ship)
        {
            var result = new Dictionary<string, int>();
            // in a pack: the leader's Pack Lead module, for every ship of the pack (the leader included)
            ulong lead;
            if (Squads.PackLeaderOf(ship, out lead) && Squads.HasPackLead(lead))
            {
                var leadShip = ShipOf(lead);
                var li = Of(leadShip);
                if (li != null) Put(result, li.Effect.Key, li.Percent + Mathf.RoundToInt(100f * HonorificEffects.Of(leadShip, HonorificEffects.Fx.PackLead))); // absolute points
            }
            // as the escort itself
            ulong cap; Info info;
            if (StateOf(ship, out cap, out info) == State.Active && info.Target == "Self") Put(result, info.Effect.Key, info.Percent);
            // as a capital: every working escort module (one per type, see StateOf)
            foreach (var e in Squads.EscortsOf(ship))
            {
                ulong c; Info ei;
                if (StateOf(e, out c, out ei) != State.Active) continue;
                if (ei.Target == "Ally") Put(result, ei.Effect.Key, ei.Percent);
            }
            // flotilla auras of every working escort module (any squad) of the same starting flotilla
            ulong myFlotilla = StartFlotilla(ship);
            if (myFlotilla != 0)
                foreach (var kv in Squads.AllEscorts())
                {
                    ulong c; Info ei;
                    if (StateOf(kv, out c, out ei) != State.Active || ei.Target != "Flotilla") continue;
                    if (StartFlotilla(kv) == myFlotilla) Put(result, ei.Effect.Key, ei.Percent);
                }
            return result;
        }

        private static void Put(Dictionary<string, int> d, string key, int pct)
        {
            int cur;
            if (!d.TryGetValue(key, out cur) || pct > cur) d[key] = pct;
        }

        /// <summary>Bonus share (0.1 = +10%) of one effect for this ship.</summary>
        internal static float Bonus(ulong ship, string key)
        {
            int p;
            return BonusesFor(ship).TryGetValue(key, out p) ? p / 100f : 0f;
        }

        internal static float Bonus(GalaxyEncounterShip ship, string key)
        {
            return ship != null && ship.EncounterShip != null ? Bonus((ulong)ship.EncounterShip.EncounterEntityGUID, key) : 0f;
        }

        // ------------------------------------------------------------------ battle: descriptors and recharge every phase

        private static readonly Dictionary<ulong, HashSet<string>> applied = new Dictionary<ulong, HashSet<string>>();
        private static readonly Dictionary<ulong, int> recharged = new Dictionary<ulong, int>();
        private static readonly Amplitude.StaticString ShieldProp = "Shield", MaxShieldProp = "MaximumShield", HealthProp = "Health", MaxHealthProp = "MaximumHealth";

        [HarmonyPatch(typeof(BattleSimulationShip), nameof(BattleSimulationShip.PhaseStart))]
        private static class PhaseStart
        {
            private static void Postfix(BattleSimulationShip __instance, BattleSimulation simulation)
            {
                if (!SquadronControl.IsTactical(simulation) || !simulation.IsBattlePhase || __instance.Status != EncounterEntityStatus.Alive) return;
                try { Refresh(__instance, simulation); }
                catch (System.Exception e) { Plugin.Log.LogWarning("EscortAuras: " + e.Message); }
            }
        }

        private static void Refresh(BattleSimulationShip ship, BattleSimulation sim)
        {
            ulong guid = ship.EncounterEntityGUID;
            var bonuses = BonusesFor(guid);
            // property auras
            var want = new HashSet<string>();
            foreach (var kv in bonuses)
            {
                string aura = EscortXml.AuraName(kv.Key, kv.Value);
                if (aura != null) want.Add(aura);
            }
            HashSet<string> have;
            if (!applied.TryGetValue(guid, out have)) applied[guid] = have = new HashSet<string>();
            var db = Databases.GetDatabase<SimulationDescriptor>();
            foreach (var name in new List<string>(have))
            {
                if (want.Contains(name)) continue;
                SimulationDescriptor d;
                if (db != null && db.TryGetValue(name, out d)) ship.RemoveDescriptor(d, sim);
                have.Remove(name);
                Plugin.Log.LogInfo(Phase0Logging.Stamp() + " ESCORT ship " + guid + " loses " + name);
            }
            foreach (var name in want)
            {
                if (have.Contains(name)) continue;
                SimulationDescriptor d;
                if (db == null || !db.TryGetValue(name, out d)) { Plugin.Log.LogWarning("EscortAuras: descriptor " + name + " not found"); continue; }
                ship.AddDescriptor(d, sim);
                have.Add(name);
                Plugin.Log.LogInfo(Phase0Logging.Stamp() + " ESCORT ship " + guid + " gains " + name);
            }
            // recharge: once per phase, from the second battle phase on
            int phase = sim.CurrentPhaseIndex, last;
            bool first = !recharged.TryGetValue(guid, out last);
            recharged[guid] = phase;
            if (first || last == phase) return;
            // the ship's own shield / core hull first; what is left over refills its damaged sector defences equally
            int pct;
            if (bonuses.TryGetValue("ShieldRecharge", out pct))
            {
                float max = ship.GetPropertyValue(MaxShieldProp), cur = ship.GetPropertyValue(ShieldProp);
                float amount = max * pct / 100f;
                float to = Mathf.Min(max, cur + amount);
                if (to > cur) ship.SetPropertyBaseValue(ShieldProp, to, sim);
                float toSectors = SectorDefense.Refill(guid, true, amount - (to - cur));
                if (to > cur || toSectors > 0f)
                    Plugin.Log.LogInfo(Phase0Logging.Stamp() + " ESCORT ship " + guid + " shield " + cur.ToString("0") + " -> " + to.ToString("0") +
                                       (toSectors > 0f ? ", sector shields +" + toSectors.ToString("0") : ""));
            }
            if (bonuses.TryGetValue("HullRecharge", out pct) && ship.Sections != null)
                foreach (var s in ship.Sections)
                {
                    if (s == null || s.SimulationObject == null || !s.SimulationObject.Tags.Contains(TagNames.ClassSectionCore)) continue;
                    float max = s.GetPropertyValue(MaxHealthProp), cur = s.GetPropertyValue(HealthProp);
                    float amount = max * pct / 100f;
                    float to = Mathf.Min(max, cur + amount);
                    if (to > cur) s.SetPropertyBaseValue(HealthProp, to, sim);
                    float toSectors = SectorDefense.Refill(guid, false, amount - (to - cur));
                    if (to > cur || toSectors > 0f)
                        Plugin.Log.LogInfo(Phase0Logging.Stamp() + " ESCORT ship " + guid + " hull " + cur.ToString("0") + " -> " + to.ToString("0") +
                                           (toSectors > 0f ? ", sector health +" + toSectors.ToString("0") : ""));
                    break;
                }
        }

        /// <summary>Tech tree: the individual escort modules are shown through one summary entry per tech and resource.</summary>
        [HarmonyPatch(typeof(GuiTechnology2), "BuildListOfUnlockedGuiUnlocks")]
        private static class TechTree
        {
            private static void Postfix(GuiTechnology2 __instance)
            {
                if (__instance.TechnologyUnlocks == null) return;
                __instance.TechnologyUnlocks.RemoveAll(u =>
                {
                    string n = u != null ? u.Name : null;
                    return n != null && n.StartsWith(EscortXml.Prefix) && !n.StartsWith(EscortXml.SummaryPrefix);
                });
            }
        }

        internal static void ClearBattle() { applied.Clear(); recharged.Clear(); startFlotilla.Clear(); cache.Clear(); none.Clear(); }

        internal static string StateText(State st, ulong capital)
        {
            switch (st)
            {
                case State.Active:
                    var c = WeaponPlanning.ShipByGuid(capital);
                    return "ACTIVE: escorting " + (c != null ? ShipNames.Name(c) : "a ship");
                case State.NotEscorting: return "Inactive: not escorting (Shift+click a capital, then this ship)";
                case State.OtherEscortActive: return "Inactive: another escort already gives this ship the same effect";
                case State.TwinBlocked: return "Inactive: its twin slot must stay empty";
                default: return "";
            }
        }
    }
}
