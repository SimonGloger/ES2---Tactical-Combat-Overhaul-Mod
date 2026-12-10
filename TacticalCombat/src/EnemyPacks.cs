using System.Collections.Generic;
using UnityEngine;

namespace TacticalCombat
{
    /// <summary>
    /// Enemy small ships form packs around their Pack Lead ships at the first turn of a battle (AiPacks.md, layer 1),
    /// right after the escorts are paired, so escorts are never taken into packs:
    ///  - Leaders: enemy small ships with a working Pack Lead module (twin slot empty), not escorts. No leader, no pack.
    ///  - Members: enemy small ships, not escorts, without a Pack Lead module of their own (those lead their own packs),
    ///    with the same best range band as the leader (as the enemy AI plans courses) and the same cloak state.
    ///  - Own flotilla first (within 500), then within 250; at most 5 ships per pack, nearest first.
    ///  - Battle start only: reinforcements do not join. A pack whose leader dies goes on under a member (Squads.Prune).
    /// The leader plans the pack's course; members follow it like escorts (EnemyAI skips them).
    /// </summary>
    internal static class EnemyPacks
    {
        private static bool formed;
        private static List<Group> planned; // from deployment: the packs placed together there

        internal static void Clear() { formed = false; planned = null; }

        internal class Group
        {
            public GalaxyEncounterShip Leader;
            public readonly List<GalaxyEncounterShip> Members = new List<GalaxyEncounterShip>();
            public int Band;
        }

        private const float SameFlotillaReach = 500f, NearbyReach = 250f;

        private static ulong FlotillaOf(GalaxyEncounterShip s)
        {
            return s != null && s.EncounterShip != null ? (ulong)s.EncounterShip.FlotillaEncounterGUID : 0;
        }

        private static ulong Guid(GalaxyEncounterShip s) { return s.EncounterShip.EncounterEntityGUID; }

        private static float Flat(Vector3 d) { d.y = 0f; return d.magnitude; }

        /// <summary>
        /// Which enemy small ships pack up. 'pos' gives each ship's position (deployment spots or real ones);
        /// nearby: also take ships from other flotillas within 250 (not at deployment, where a pack stays in its zone).
        /// Ships with an escort module are left for the escort pairing.
        /// </summary>
        internal static List<Group> Plan(IEnumerable<GalaxyEncounterShip> enemies, System.Func<GalaxyEncounterShip, Vector3> pos, bool nearby)
        {
            var groups = new List<Group>();
            var free = new List<GalaxyEncounterShip>();
            var leaders = new List<GalaxyEncounterShip>();
            foreach (var e in enemies)
            {
                if (e == null || e.EncounterShip == null || !e.IsValid() || Planning.SizeClass(e) != 0) continue;
                ulong cap;
                if (Squads.IsEscort(e, out cap) || Squads.InPack(e)) continue;
                var info = EscortAuras.Of(e.EncounterShip.Ship);
                if (Squads.HasPackLead(Guid(e))) leaders.Add(e);
                else if (info == null || info.Target == EscortXml.PackTarget) free.Add(e); // escort-module ships: EnemyEscorts
            }
            if (leaders.Count == 0) return groups;
            var band = new Dictionary<GalaxyEncounterShip, int>();
            foreach (var s in leaders) band[s] = EnemyAI.BestBand(s);
            foreach (var s in free) band[s] = EnemyAI.BestBand(s);
            foreach (var lead in leaders)
            {
                var g = new Group { Leader = lead, Band = band[lead] };
                ulong flotilla = FlotillaOf(lead);
                bool cloaked = Stealth.CloakLevel(lead) > 0;
                Vector3 lp = pos(lead);
                for (int pass = 0; pass < (nearby ? 2 : 1) && g.Members.Count < Squads.PackShips - 1; pass++)
                {
                    var near = new List<KeyValuePair<float, GalaxyEncounterShip>>();
                    foreach (var s in free)
                    {
                        if (g.Members.Contains(s) || band[s] != g.Band || (Stealth.CloakLevel(s) > 0) != cloaked) continue;
                        float d = Flat(pos(s) - lp);
                        if (pass == 0 ? (flotilla == 0 || FlotillaOf(s) != flotilla || d > SameFlotillaReach) : d > NearbyReach) continue;
                        near.Add(new KeyValuePair<float, GalaxyEncounterShip>(d, s));
                    }
                    near.Sort((a, b) => a.Key.CompareTo(b.Key));
                    foreach (var kv in near) { if (g.Members.Count >= Squads.PackShips - 1) break; g.Members.Add(kv.Value); }
                }
                foreach (var m in g.Members) free.Remove(m);
                groups.Add(g);
            }
            return groups;
        }

        /// <summary>From Deployment: the packs whose members it placed next to their leader.</summary>
        internal static void Planned(List<Group> groups) { planned = groups; }

        internal static void FormOnce()
        {
            if (formed) return;
            formed = true;
            try { Form(); }
            catch (System.Exception e) { Plugin.Log.LogWarning("EnemyPacks: " + e.Message); }
        }

        private static void Form()
        {
            var enemies = WeaponPlanning.AllEnemyShips();
            int packs = 0;
            // the packs placed together at deployment first, then anything left (other flotillas, close by)
            for (int round = 0; round < 2; round++)
            {
                var groups = round == 0 ? (planned ?? new List<Group>()) : Plan(enemies, s => s.Position, true);
                foreach (var g in groups)
                {
                    var lead = g.Leader;
                    if (lead == null || !lead.IsValid() || Squads.IsEscort(lead, out ulong _)) continue;
                    var info = EscortAuras.Of(lead.EncounterShip.Ship);
                    string effect = info != null && info.Effect != null ? info.Effect.Key : "?";
                    if (g.Members.Count == 0)
                    {
                        if (round == 1 && !Squads.InPack(lead))
                            Plugin.Log.LogInfo(Phase0Logging.Stamp() + " ENEMY PACK leader " + Guid(lead) + " (" + effect + ", band " + g.Band + "): no small ship of its band in its flotilla or within " + NearbyReach + ", fights on its own");
                        continue;
                    }
                    var joined = new List<string>();
                    foreach (var s in g.Members)
                    {
                        if (s == null || !s.IsValid() || Squads.InPack(s)) continue;
                        string result = Squads.TogglePack(lead, s, true);
                        if (Squads.InPack(s)) joined.Add(Guid(s).ToString());
                        else Plugin.Log.LogInfo(Phase0Logging.Stamp() + " ENEMY PACK ship " + Guid(s) + " could not join " + Guid(lead) + ": " + result);
                    }
                    if (joined.Count == 0) continue;
                    packs++;
                    Plugin.Log.LogInfo(Phase0Logging.Stamp() + " ENEMY PACK leader " + Guid(lead) + " (" + effect + ", band " + g.Band + ") leads " + string.Join(", ", joined.ToArray()) + (round == 0 ? " (placed together at deployment)" : ""));
                }
            }
            if (packs > 0) Plugin.Log.LogInfo(Phase0Logging.Stamp() + " ENEMY PACK " + packs + " pack(s) formed");
        }
    }
}
