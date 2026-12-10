using System.Collections.Generic;
using UnityEngine;

namespace TacticalCombat
{
    /// <summary>
    /// Enemy ships with an escort module join the capital they help most, at the first turn of a battle:
    ///  energy damage -> the ship with the most laser and beam weapons, kinetic -> the most kinetic weapons,
    ///  squadron damage -> the ship with the most hangars, accuracy -> the most weapons, shield / hull recharge -> the
    ///  ship with the most hull. Only medium or larger ships with free escort places; the escort then flies in that
    ///  ship's formation (Squads) and gives its bonus (EscortAuras), as the player's escorts do.
    /// </summary>
    internal static class EnemyEscorts
    {
        private static bool paired;

        internal static void Clear() { paired = false; }

        internal static void PairOnce()
        {
            if (paired) return;
            paired = true;
            try { Pair(); }
            catch (System.Exception e) { Plugin.Log.LogWarning("EnemyEscorts: " + e.Message); }
        }

        private class Weapons { public int Energy, Kinetic, Squadrons, All; public float Hull; }

        private static Weapons Count(Ship ship)
        {
            var w = new Weapons();
            if (ship == null || ship.Sections == null) return w;
            w.Hull = ship.GetPropertyValue("MaximumHealth");
            foreach (var sec in ship.Sections)
            {
                if (sec == null || sec.Modules == null) continue;
                foreach (var m in sec.Modules)
                {
                    if (m == null || m.Definition == null) continue;
                    if (m.Definition is SquadronModuleDefinition) { w.Squadrons++; continue; }
                    var d = m.Definition as WeaponModuleDefinition;
                    if (d == null || d.Type == WeaponType.Flack) continue;
                    w.All++;
                    if (d.Type == WeaponType.Laser || d.Type == WeaponType.Beam) w.Energy++;
                    else if (d.Type == WeaponType.Kinetic || d.Type == WeaponType.KineticRailgun) w.Kinetic++;
                }
            }
            return w;
        }

        private static float Score(string effect, Weapons w)
        {
            switch (effect)
            {
                case "Energy": return w.Energy;
                case "Kinetic": return w.Kinetic;
                case "Squadron": return w.Squadrons;
                case "Accuracy": return w.All;
                default: return w.Hull / 1000f; // shield and hull recharge: the toughest ship
            }
        }

        private const float SameFlotillaReach = 500f, NearbyReach = 250f;

        private static ulong FlotillaOf(GalaxyEncounterShip s)
        {
            return s != null && s.EncounterShip != null ? (ulong)s.EncounterShip.FlotillaEncounterGUID : 0;
        }

        private static float Flat(Vector3 d) { d.y = 0f; return d.magnitude; }

        private static void Pair()
        {
            var enemies = new List<GalaxyEncounterShip>(WeaponPlanning.AllEnemyShips());
            var capitals = new List<GalaxyEncounterShip>();
            foreach (var s in enemies) if (Squads.Capacity(s) > 0) capitals.Add(s);
            if (capitals.Count == 0) return;
            var counts = new Dictionary<GalaxyEncounterShip, Weapons>();
            foreach (var c in capitals) counts[c] = Count(c.EncounterShip != null ? c.EncounterShip.Ship : null);
            int n = 0;
            foreach (var e in enemies)
            {
                if (Planning.SizeClass(e) != 0) continue;
                ulong cap;
                if (Squads.IsEscort(e, out cap)) continue;
                var info = EscortAuras.Find(e.EncounterShip != null ? e.EncounterShip.Ship : null);
                if (info == null || info.Effect == null || info.TwinBlocked) continue;
                if (info.Target == EscortXml.PackTarget) continue; // a Pack Lead ship leads a pack (EnemyPacks), it escorts nobody
                // the best capital with room (same side: the enemy's own ships) of the escort's own flotilla; failing
                // that one close by. Never one across the field: the escort would fly through the other deployment
                // zones in the first turn.
                GalaxyEncounterShip best = null;
                float bestScore = float.MinValue;
                ulong flotilla = FlotillaOf(e);
                for (int pass = 0; pass < 2 && best == null; pass++)
                    foreach (var c in capitals)
                    {
                        var sq = Squads.SquadOf(c);
                        if (sq != null && sq.Escorts.Count >= Squads.Capacity(c)) continue;
                        if ((Stealth.CloakLevel(c) > 0) != (Stealth.CloakLevel(e) > 0)) continue; // a visible partner would reveal a cloaked one
                        float dist = Flat(c.Position - e.Position);
                        if (pass == 0 ? (flotilla == 0 || FlotillaOf(c) != flotilla || dist > SameFlotillaReach) : dist > NearbyReach) continue;
                        float score = Score(info.Effect.Key, counts[c]) - 0.001f * dist;
                        if (score > bestScore) { bestScore = score; best = c; }
                    }
                if (best == null)
                {
                    Plugin.Log.LogInfo(Phase0Logging.Stamp() + " ENEMY ESCORT ship " + e.EncounterShip.ShipGUID + " (" + info.Effect.Key + "): no capital with room in its flotilla or within " + NearbyReach + ", fights on its own");
                    continue;
                }
                string result = Squads.ToggleEscort(best, e, true);
                n++;
                Plugin.Log.LogInfo(Phase0Logging.Stamp() + " ENEMY ESCORT ship " + e.EncounterShip.ShipGUID + " (" + info.Effect.Key + ") -> capital " + best.EncounterShip.ShipGUID + ": " + result);
            }
            if (n > 0) Plugin.Log.LogInfo(Phase0Logging.Stamp() + " ENEMY ESCORT " + n + " escort(s) paired");
        }
    }
}
