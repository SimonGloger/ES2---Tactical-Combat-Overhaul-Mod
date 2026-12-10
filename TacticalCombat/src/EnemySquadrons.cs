using System.Collections.Generic;
using System.Text;
using UnityEngine;

namespace TacticalCombat
{
    /// <summary>
    /// The enemy AI's squadrons (SquadronControl runs them like the player's: in the hangar until ordered out). Every
    /// battle turn, after the enemy ships have their courses, each one gets an order through the same order system:
    ///  - Fighters: with launched player squadrons on the field, the nearest one in reach (bombers first) is attacked
    ///    (the mod's dogfight). Otherwise they escort a launched friendly bomber squadron, or guard a friendly ship
    ///    (their carrier first, else the most valuable ship that still has room for guards).
    ///  - Bombers: attack the nearest visible player ship within two turns of flight, with the next two as priorities.
    ///    A bomber flying home after its attack run is left to dock.
    ///  - Repair bots: repair the most damaged friendly ship within reach (their carrier when none is damaged).
    /// An order that is already the right one is kept, so missions are not restarted every turn.
    /// </summary>
    internal static class EnemySquadrons
    {
        private class Sq
        {
            public GalaxyEncounterModule_Squadron S;
            public GalaxyEncounterShip Carrier;
            public ulong Guid;
            public bool Bomber, Bot, Docked;
            public Vector3 Position;
            public float Range;
        }

        internal static void PlanTurn(StringBuilder log)
        {
            if (!SquadronControl.AiSquadrons || ClientReplay.Active == null) return;
            var mine = new List<Sq>();
            foreach (var kv in SquadronUi.EnemySquadronPairs())
            {
                var s = kv.Value;
                if (s == null || kv.Key == null || !kv.Key.IsValid()) continue;
                if (s.Status != EncounterEntityStatus.Alive && s.Status != EncounterEntityStatus.Inactive) continue; // destroyed
                if (ShipMods.HangarBlocked(s)) continue; // a small hangar with its twin slot taken does not launch
                ulong g = SquadronUi.Guid(s);
                bool docked = SquadronControl.IsDocked(g);
                bool bot = RepairBots.IsBot(s), bomber = !bot && SquadronUi.IsBomber(s);
                float range = bot ? RepairBots.Range : SquadronControl.RangeOf(bomber);
                if (kv.Key.EncounterShip != null) range *= SquadronControl.RangeFactor((ulong)kv.Key.EncounterShip.EncounterEntityGUID, kv.Key.EncounterShip.Ship);
                mine.Add(new Sq { S = s, Carrier = kv.Key, Guid = g, Bomber = bomber, Bot = bot, Docked = docked, Position = docked ? kv.Key.Position : s.Position, Range = range });
            }
            if (mine.Count == 0) return;

            var allies = WeaponPlanning.AllEnemyShips();
            var targets = new List<GalaxyEncounterShip>(Planning.OwnShips());
            targets.RemoveAll(t => t == null || !t.IsValid() || Stealth.IsHidden(t));
            // launched player squadrons (the hangar is out of reach)
            var hostile = new List<GalaxyEncounterModule_Squadron>();
            foreach (var kv in SquadronUi.OwnSquadrons())
                if (SquadronUi.Alive(kv.Value) && !SquadronControl.IsDocked(SquadronUi.Guid(kv.Value))) hostile.Add(kv.Value);

            int orders = 0;
            // bombers first: fighters may then escort the ones that launch this turn
            foreach (var q in mine) if (q.Bomber) orders += Bombers(q, targets, log);
            foreach (var q in mine) if (q.Bot) orders += Bots(q, allies, log);
            foreach (var q in mine) if (!q.Bomber && !q.Bot) orders += Fighters(q, mine, hostile, allies, log);
            log.Append("  enemy squadrons: ").Append(mine.Count).Append(" (").Append(orders).AppendLine(" new order(s))");
        }

        private static int Give(Sq q, SquadronControl.Kind kind, ulong target, StringBuilder log, string why)
        {
            var cur = SquadronControl.OrderOf(q.Guid);
            if (cur != null && cur.Kind == kind && cur.Target == target) return 0;
            SquadronControl.SetOrder(q.Guid, kind, target, Vector3.zero);
            log.Append("  enemy squadron ").Append(q.Guid).Append(q.Bot ? " (repair bots) " : q.Bomber ? " (bombers) " : " (fighters) ")
               .Append(kind).Append(' ').Append(target).Append(": ").AppendLine(why);
            return 1;
        }

        private static ulong ShipGuid(GalaxyEncounterShip s) { return s.EncounterShip.EncounterEntityGUID; }

        // ------------------------------------------------------------------ bombers

        private static int Bombers(Sq q, List<GalaxyEncounterShip> targets, StringBuilder log)
        {
            var cur = SquadronControl.OrderOf(q.Guid);
            if (cur != null && cur.Kind == SquadronControl.Kind.Recall) return 0; // its attack run is over: home to dock first
            if (cur != null && cur.Kind == SquadronControl.Kind.Attack)
            {
                var t = WeaponPlanning.ShipByGuid(cur.Target);
                if (t != null && t.IsValid() && !Stealth.IsHidden(t)) return 0; // stays on its target
            }
            var near = new List<GalaxyEncounterShip>(targets);
            near.RemoveAll(t => Vector3.Distance(t.Position, q.Position) > 2f * q.Range);
            if (near.Count == 0) return 0; // nothing within two turns: stays in (or holds)
            near.Sort((a, b) => (a.Position - q.Position).sqrMagnitude.CompareTo((b.Position - q.Position).sqrMagnitude));
            var pr = SquadronControl.PrioritiesOf(q.Guid);
            for (int i = 0; i < 3; i++) pr[i] = i < near.Count ? ShipGuid(near[i]) : 0;
            return Give(q, SquadronControl.Kind.Attack, pr[0], log, "nearest player ship (" + Vector3.Distance(near[0].Position, q.Position).ToString("0") + ")");
        }

        // ------------------------------------------------------------------ repair bots

        private static float HealthShare(GalaxyEncounterShip s)
        {
            try
            {
                var w = ShipPanel.Wrapper(s);
                return w != null && w.MaximumHealth > 0f ? Mathf.Clamp01(w.Health / w.MaximumHealth) : 1f;
            }
            catch { return 1f; }
        }

        private static int Bots(Sq q, List<GalaxyEncounterShip> allies, StringBuilder log)
        {
            GalaxyEncounterShip best = null;
            float bestShare = 0.95f; // only ships that lost at least 5%
            foreach (var a in allies)
            {
                if (a == null || !a.IsValid() || Vector3.Distance(a.Position, q.Position) > q.Range) continue;
                ulong g = ShipGuid(a);
                var cur = SquadronControl.OrderOf(q.Guid);
                bool already = cur != null && cur.Kind == SquadronControl.Kind.Guard && cur.Target == g;
                if (!already && SquadronControl.GuardsOf(g, q.Guid) >= SquadronControl.MaxGuardsFor(a)) continue;
                float share = HealthShare(a);
                if (share < bestShare) { bestShare = share; best = a; }
            }
            if (best == null)
            {
                // nobody hurt: stay in the hangar (or come home)
                var cur = SquadronControl.OrderOf(q.Guid);
                if (q.Docked || cur == null || cur.Kind == SquadronControl.Kind.Recall) return 0;
                return Give(q, SquadronControl.Kind.Recall, 0, log, "no damaged ship in reach");
            }
            return Give(q, SquadronControl.Kind.Guard, ShipGuid(best), log, "most damaged ship in reach (" + (bestShare * 100f).ToString("0") + "%)");
        }

        // ------------------------------------------------------------------ fighters

        private static int Fighters(Sq q, List<Sq> mine, List<GalaxyEncounterModule_Squadron> hostile, List<GalaxyEncounterShip> allies, StringBuilder log)
        {
            // 1. enemy (player) squadrons on the field: hunt the nearest in reach, bombers first
            GalaxyEncounterModule_Squadron prey = null;
            float preyScore = float.MaxValue;
            foreach (var h in hostile)
            {
                float d = Vector3.Distance(h.Position, q.Position);
                if (d > 2f * q.Range) continue;
                float score = d * (SquadronUi.IsBomber(h) ? 0.6f : 1f);
                if (score < preyScore) { preyScore = score; prey = h; }
            }
            if (prey != null)
                return Give(q, SquadronControl.Kind.Attack, SquadronUi.Guid(prey), log, "player " + (SquadronUi.IsBomber(prey) ? "bombers" : RepairBots.IsBot(prey) ? "repair bots" : "fighters") + " on the field");

            // 2. a friendly bomber squadron that is out (or ordered out this turn) without an escort yet
            foreach (var b in mine)
            {
                if (!b.Bomber) continue;
                var bo = SquadronControl.OrderOf(b.Guid);
                if (bo == null || bo.Kind != SquadronControl.Kind.Attack) continue;
                if (Vector3.Distance(b.Position, q.Position) > q.Range) continue;
                if (EscortsOf(b.Guid, q.Guid) > 0) continue;
                return Give(q, SquadronControl.Kind.Escort, b.Guid, log, "escorts bombers on an attack");
            }

            // 3. guard a ship: its carrier, else the most valuable one in reach with room for guards
            var curO = SquadronControl.OrderOf(q.Guid);
            if (curO != null && curO.Kind == SquadronControl.Kind.Guard)
            {
                var g = WeaponPlanning.ShipByGuid(curO.Target);
                if (g != null && g.IsValid()) return 0; // keeps its post
            }
            GalaxyEncounterShip best = null;
            if (q.Carrier != null && q.Carrier.IsValid() && SquadronControl.GuardsOf(ShipGuid(q.Carrier), q.Guid) < SquadronControl.MaxGuardsFor(q.Carrier)) best = q.Carrier;
            if (best == null)
            {
                int bestSize = -1;
                float bestD = float.MaxValue;
                foreach (var a in allies)
                {
                    if (a == null || !a.IsValid()) continue;
                    float d = Vector3.Distance(a.Position, q.Position);
                    if (d > q.Range || SquadronControl.GuardsOf(ShipGuid(a), q.Guid) >= SquadronControl.MaxGuardsFor(a)) continue;
                    int size = Planning.SizeClass(a);
                    if (size > bestSize || (size == bestSize && d < bestD)) { bestSize = size; bestD = d; best = a; }
                }
            }
            if (best == null) return 0;
            return Give(q, SquadronControl.Kind.Guard, ShipGuid(best), log, best == q.Carrier ? "guards its carrier" : "guards the largest ship in reach");
        }

        private static int EscortsOf(ulong bomber, ulong except)
        {
            int n = 0;
            foreach (var kv in SquadronControl.Orders)
                if (kv.Key != except && kv.Value.Kind == SquadronControl.Kind.Escort && kv.Value.Target == bomber && !SquadronControl.lostSquadrons.Contains(kv.Key)) n++;
            return n;
        }
    }
}
