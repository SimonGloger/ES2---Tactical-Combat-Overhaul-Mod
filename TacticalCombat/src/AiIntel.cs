using System;
using System.Collections.Generic;
using System.Text;
using HarmonyLib;

namespace TacticalCombat
{
    /// <summary>
    /// What each AI empire knows about its enemies, for the variant draw (AiFleets.md, part B: "Picked by the enemy,
    /// with variance"). Read from the battles themselves (every battle the server simulates, AI against AI included),
    /// never from the enemy's design list:
    ///  - Seen: the enemy ships fielded in battles against this empire (hull sizes, shields against armour, engines,
    ///    missiles, flak, squadrons, how many ships per battle). Older battles count less (each new battle against that
    ///    enemy weighs the old picture by 0.85).
    ///  - Record: how this empire's own variant designs fared against that enemy (fielded, lost).
    /// Folded at the next turn start. Kept for the session only: after loading a save the AI starts from even weights
    /// and learns again from its next battles.
    /// </summary>
    internal static class AiIntel
    {
        internal class Seen
        {
            public float Ships, Shield, Armour, Engines, Weapons, Missiles, Flak, Squadrons, Small, Large, Battles;
            public void Scale(float f) { Ships *= f; Shield *= f; Armour *= f; Engines *= f; Weapons *= f; Missiles *= f; Flak *= f; Squadrons *= f; Small *= f; Large *= f; Battles *= f; }
            public void Add(Seen o) { Ships += o.Ships; Shield += o.Shield; Armour += o.Armour; Engines += o.Engines; Weapons += o.Weapons; Missiles += o.Missiles; Flak += o.Flak; Squadrons += o.Squadrons; Small += o.Small; Large += o.Large; Battles += o.Battles; }
        }

        private class Rec { public float Fielded, Lost; }
        private class Entry { public int Empire; public bool Ai; public ShipDesign Design; }
        private class Battle { public readonly Dictionary<ulong, Entry> Ships = new Dictionary<ulong, Entry>(); public readonly HashSet<ulong> Lost = new HashSet<ulong>(); }

        private static readonly object gate = new object();
        private static readonly Dictionary<long, Seen> seen = new Dictionary<long, Seen>();
        private static readonly Dictionary<string, Rec> record = new Dictionary<string, Rec>();
        private static readonly Dictionary<ulong, Battle> battles = new Dictionary<ulong, Battle>();
        private static readonly Dictionary<ulong, ulong> battleOfShip = new Dictionary<ulong, ulong>();
        private static readonly HashSet<ulong> folded = new HashSet<ulong>();
        private static readonly Dictionary<ShipDesign, Seen> traits = new Dictionary<ShipDesign, Seen>();

        private static long Key(int observer, int enemy) { return observer * 4096L + enemy; }

        // ------------------------------------------------------------------ battles (server simulation)

        [HarmonyPatch(typeof(BattleSimulationShip), nameof(BattleSimulationShip.Ignite))]
        private static class Join
        {
            private static void Postfix(BattleSimulation simulation, EncounterShip referenceShip)
            {
                if (!AiVariants.On) return;
                try
                {
                    if (simulation == null || simulation.ServerEncounter == null || referenceShip == null || referenceShip.Ship == null) return;
                    var enc = simulation.ServerEncounter.GetEncounter();
                    if (enc == null) return;
                    ulong id = (ulong)enc.GUID;
                    var ship = referenceShip.Ship;
                    var empire = ship.Empire as Empire;
                    if (empire == null || ship.ShipDesign == null) return;
                    lock (gate)
                    {
                        if (folded.Contains(id)) return;
                        Battle b;
                        if (!battles.TryGetValue(id, out b)) { if (battles.Count > 200) battles.Clear(); battles[id] = b = new Battle(); }
                        ulong sid = (ulong)ship.GUID;
                        b.Ships[sid] = new Entry { Empire = empire.Index, Ai = empire is MajorEmpire && empire.IsControlledByAI, Design = ship.ShipDesign };
                        if (battleOfShip.Count > 8000) battleOfShip.Clear();
                        battleOfShip[sid] = id;
                    }
                }
                catch { }
            }
        }

        [HarmonyPatch(typeof(BattleSimulation), nameof(BattleSimulation.RaiseBattleSimulationEvent))]
        private static class Losses
        {
            private static void Prefix(EncounterEventType eventType, IBattleSimulationEntity initiator)
            {
                if (eventType != EncounterEventType.Destruction || !AiVariants.On) return;
                try
                {
                    var ship = Deeds.GameShipOf(initiator as BattleSimulationShip);
                    if (ship == null) return;
                    ulong sid = (ulong)ship.GUID, id;
                    lock (gate)
                    {
                        Battle b;
                        if (battleOfShip.TryGetValue(sid, out id) && battles.TryGetValue(id, out b)) b.Lost.Add(sid);
                    }
                }
                catch { }
            }
        }

        /// <summary>
        /// An auto-resolved battle (SimpleBattles): it never runs the simulation, so its ships and losses come from
        /// the outcome. Most battles between AI empires are these.
        /// </summary>
        internal static void AddResolved(ulong id, IEnumerable<Ship> ships, ICollection<Ship> lost)
        {
            if (!AiVariants.On || ships == null) return;
            try
            {
                lock (gate)
                {
                    if (folded.Contains(id)) return;
                    Battle b;
                    if (!battles.TryGetValue(id, out b)) { if (battles.Count > 200) battles.Clear(); battles[id] = b = new Battle(); }
                    foreach (var ship in ships)
                    {
                        var empire = ship != null ? ship.Empire as Empire : null;
                        if (empire == null || ship.ShipDesign == null) continue;
                        ulong sid = (ulong)ship.GUID;
                        b.Ships[sid] = new Entry { Empire = empire.Index, Ai = empire is MajorEmpire && empire.IsControlledByAI, Design = ship.ShipDesign };
                        if (lost != null && lost.Contains(ship)) b.Lost.Add(sid);
                    }
                }
            }
            catch { }
        }

        /// <summary>At turn start (server): the battles fought since are added to what each side knows.</summary>
        internal static void Fold()
        {
            List<string> lines = null;
            lock (gate)
            {
                if (battles.Count == 0) return;
                foreach (var kv in battles)
                {
                    folded.Add(kv.Key);
                    var b = kv.Value;
                    var sides = new Dictionary<int, List<KeyValuePair<ulong, Entry>>>();
                    foreach (var s in b.Ships)
                    {
                        List<KeyValuePair<ulong, Entry>> l;
                        if (!sides.TryGetValue(s.Value.Empire, out l)) sides[s.Value.Empire] = l = new List<KeyValuePair<ulong, Entry>>();
                        l.Add(s);
                    }
                    if (sides.Count < 2) continue;
                    foreach (var obs in sides)
                    {
                        bool ai = obs.Value.Count > 0 && obs.Value[0].Value.Ai;
                        if (!ai) continue; // only AI empires draw variants
                        foreach (var en in sides)
                        {
                            if (en.Key == obs.Key) continue;
                            Seen st;
                            long k = Key(obs.Key, en.Key);
                            if (!seen.TryGetValue(k, out st)) seen[k] = st = new Seen();
                            st.Scale(0.85f);
                            st.Battles += 1f;
                            foreach (var s in en.Value) st.Add(TraitsOf(s.Value.Design));
                            // own variants: fielded and lost against this enemy
                            foreach (var s in obs.Value)
                            {
                                var v = AiVariants.Find(s.Value.Design.DefaultName);
                                if (v == null) continue;
                                string rk = obs.Key + "|" + en.Key + "|" + v.Prefix;
                                Rec r;
                                if (!record.TryGetValue(rk, out r)) record[rk] = r = new Rec();
                                r.Fielded = r.Fielded * 0.9f + 1f;
                                r.Lost = r.Lost * 0.9f + (b.Lost.Contains(s.Key) ? 1f : 0f);
                            }
                            if (lines == null) lines = new List<string>();
                            lines.Add("AiIntel: empire " + obs.Key + " met empire " + en.Key + " (" + en.Value.Count + " ships): " + Describe(st));
                        }
                    }
                }
                battles.Clear();
                battleOfShip.Clear();
                if (folded.Count > 2000) folded.Clear();
            }
            if (lines != null) foreach (var l in lines) Plugin.Log.LogInfo(l);
        }

        private static Seen TraitsOf(ShipDesign d)
        {
            Seen t;
            if (traits.TryGetValue(d, out t)) return t;
            t = new Seen { Ships = 1f };
            try
            {
                string size = d.Hull != null ? d.Hull.Size.ToString() : "";
                if (size.Contains("Small")) t.Small = 1f;
                else if (!size.Contains("Medium")) t.Large = 1f;
                foreach (var m in d.BuildModuleList())
                {
                    if (m == null) continue;
                    string f = m.Family.ToString() ?? "";
                    string type = m.GetType().Name;
                    if (type.Contains("Squadron")) { t.Squadrons += 1f; continue; }
                    if (type.Contains("Weapon"))
                    {
                        t.Weapons += 1f;
                        if (f.StartsWith("Missile")) t.Missiles += 1f;
                        else if (f.StartsWith("Flak") || f.StartsWith("Flack")) t.Flak += 1f;
                        continue;
                    }
                    if (f.StartsWith("Shield")) t.Shield += 1f;
                    else if (f.StartsWith("HullPlating")) t.Armour += 1f;
                    else if (f.StartsWith("Engine") || f.StartsWith("FleetEngine")) t.Engines += 1f;
                }
            }
            catch { }
            if (traits.Count > 3000) traits.Clear();
            traits[d] = t;
            return t;
        }

        private static string Describe(Seen s)
        {
            float ships = Math.Max(1f, s.Ships);
            var sb = new StringBuilder();
            sb.Append("shield ").Append(Pct(Ratio(s.Shield, s.Shield + s.Armour)))
              .Append(", fast ").Append(Pct(Fast(s)))
              .Append(", missiles ").Append(Pct(Ratio(s.Missiles, s.Weapons)))
              .Append(", squadrons ").Append(Pct(Ratio(s.Squadrons, s.Weapons + s.Squadrons)))
              .Append(", flak ").Append(Pct(Ratio(s.Flak, s.Weapons)))
              .Append(", ").Append((s.Ships / Math.Max(0.01f, s.Battles)).ToString("0.#")).Append(" ships per battle");
            return sb.ToString();
        }

        private static string Pct(float f) { return Math.Round(f * 100f) + "%"; }
        private static float Ratio(float a, float total) { return total <= 0.01f ? 0.5f : a / total; }
        private static float Fast(Seen s)
        {
            float ships = Math.Max(0.01f, s.Ships);
            return Clamp(0.7f * s.Small / ships + 0.3f * Math.Min(1f, s.Engines / ships), 0f, 1f);
        }
        private static float Clamp(float v, float lo, float hi) { return v < lo ? lo : v > hi ? hi : v; }

        // ------------------------------------------------------------------ weights (read on AI threads)

        /// <summary>
        /// How much the enemy's fielded ships favour this variant ("Favoured against" in AiFleets.md), times how the
        /// variant fared against that enemy (0.6 to 1.4). 1 without knowledge. The draw adds the floor share.
        /// </summary>
        internal static float Score(int observer, int enemy, AiVariants.Variant v)
        {
            lock (gate)
            {
                Seen s = null;
                if (enemy >= 0) seen.TryGetValue(Key(observer, enemy), out s);
                if (s == null || s.Ships < 3f)
                {
                    // no picture of the main enemy yet: everyone this empire has fought
                    var all = new Seen();
                    foreach (var kv in seen) if (kv.Key / 4096L == observer) all.Add(kv.Value);
                    s = all.Ships >= 3f ? all : null;
                }
                float score = s == null ? 1f : Favour(s, v.Profile);
                Rec r;
                if (enemy >= 0 && record.TryGetValue(observer + "|" + enemy + "|" + v.Prefix, out r))
                {
                    float lossRate = (r.Lost + 1f) / (r.Fielded + 2f);
                    score *= Clamp(1.5f - lossRate, 0.6f, 1.4f);
                }
                return Math.Max(0.01f, score);
            }
        }

        private static float Favour(Seen s, AiVariants.Profile p)
        {
            float shield = Ratio(s.Shield + 0.5f, s.Shield + s.Armour + 1f), armour = 1f - shield;
            float fast = Fast(s), slow = 1f - fast;
            float medium = 1f - Math.Abs(fast - 0.5f);          // 0.5 .. 1
            float missiles = Ratio(s.Missiles, s.Weapons);
            float squadrons = s.Weapons + s.Squadrons <= 0.01f ? 0f : s.Squadrons / (s.Weapons + s.Squadrons);
            float antiMissile = s.Weapons + s.Squadrons <= 0.01f ? 0f : (s.Flak + s.Squadrons) / (s.Weapons + s.Squadrons);
            float perBattle = s.Ships / Math.Max(0.01f, s.Battles);
            switch (p)
            {
                case AiVariants.Profile.Brawler: return shield * medium;
                case AiVariants.Profile.Laser: return armour * medium;
                case AiVariants.Profile.Beam: return armour * (0.5f + fast);
                case AiVariants.Profile.Missile: return shield * (0.5f + slow) * (1.2f - antiMissile);
                case AiVariants.Profile.Carrier: return 0.3f + 0.4f * fast + missiles + squadrons;
                case AiVariants.Profile.FleetSupport: return 0.3f + Clamp(perBattle / 12f, 0f, 1f) + 0.5f * squadrons;
            }
            return 1f;
        }

        internal static void ClearSession()
        {
            lock (gate) { seen.Clear(); record.Clear(); battles.Clear(); battleOfShip.Clear(); folded.Clear(); traits.Clear(); }
        }
    }
}
