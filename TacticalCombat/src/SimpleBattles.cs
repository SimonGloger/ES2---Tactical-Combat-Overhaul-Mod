using System.Collections.Generic;
using System.Linq;
using Amplitude;
using HarmonyLib;
using UnityEngine;

namespace TacticalCombat
{
    /// <summary>
    /// Auto-resolved battles (ServerEncounterState_RunSimpleBattle): the game works out each ship's damage with a
    /// formula and never runs the battle simulation, so the battle hooks of Deeds and Officers do not fire. Here the
    /// outcome is read from the damage it hands to OrderApplySimplifiedEncounter:
    ///  - a ship is destroyed when its damage reaches its health; the winner is the side with ships left while the
    ///    other has none, else the side that lost the smaller share of its health (equal: a draw);
    ///  - every destroyed ship is a kill for a random surviving enemy ship, counted for that ship's most common weapon
    ///    type and the range band its weapons work best at (the formula has no shots to look at);
    ///  - survivors below 20% hull count as "survived"; then promotions, new officers and Supply salvage as after a
    ///    fought battle.
    /// </summary>
    internal static class SimpleBattles
    {
        private static Encounter current;
        private static readonly StaticString Health = "Health", MaxHealth = "MaximumHealth", IndustryCost = "IndustryCost";

        [HarmonyPatch(typeof(ServerEncounterState_RunSimpleBattle), nameof(ServerEncounterState_RunSimpleBattle.RunSimplifiedEncounter))]
        private static class Run
        {
            private static void Prefix(Encounter encounter) { current = encounter; }
            private static void Postfix() { current = null; }
        }

        [HarmonyPatch(typeof(OrderApplySimplifiedEncounter), MethodType.Constructor,
            new[] { typeof(GameEntityGUID), typeof(Dictionary<GameEntityGUID, float>), typeof(Dictionary<GameEntityGUID, float>), typeof(Dictionary<GameEntityGUID, float>),
                    typeof(Dictionary<GameEntityGUID, float>), typeof(GameEntityGUID), typeof(GameEntityGUID) })]
        private static class Outcome
        {
            private static void Postfix(Dictionary<GameEntityGUID, float> attackerDamagePerShip, Dictionary<GameEntityGUID, float> defenderDamagePerShip)
            {
                if (current == null) return;
                try
                {
                    var a = current.GetGroupsByRole(EncounterGroupRole.Attacker).First().GetInitialSetupShips();
                    var d = current.GetGroupsByRole(EncounterGroupRole.Defender).First().GetInitialSetupShips();
                    Officers.CurrentEncounter = (ulong)current.GUID;
                    Resolve(a, attackerDamagePerShip, d, defenderDamagePerShip);
                }
                catch (System.Exception e) { Plugin.Log.LogWarning("SimpleBattles: " + e); }
            }
        }

        private class Side
        {
            public readonly List<Ship> Alive = new List<Ship>(), Dead = new List<Ship>();
            public float HealthBefore, Lost, ValueLost;
            public readonly Dictionary<Ship, float> HullAfter = new Dictionary<Ship, float>();
        }

        private static Side Read(List<Ship> ships, Dictionary<GameEntityGUID, float> damage)
        {
            var s = new Side();
            foreach (var ship in ships)
            {
                if (ship == null) continue;
                float hp = ship.GetPropertyValue(Health), max = ship.GetPropertyValue(MaxHealth), dmg;
                if (damage == null || !damage.TryGetValue(ship.GUID, out dmg)) dmg = 0f;
                s.HealthBefore += hp;
                s.Lost += Mathf.Min(hp, dmg);
                if (dmg >= hp - 0.5f) { s.Dead.Add(ship); s.ValueLost += ship.GetPropertyValue(IndustryCost); }
                else { s.Alive.Add(ship); s.HullAfter[ship] = max > 0f ? (hp - dmg) / max : 1f; }
            }
            return s;
        }

        private static void Resolve(List<Ship> attackers, Dictionary<GameEntityGUID, float> aDmg, List<Ship> defenders, Dictionary<GameEntityGUID, float> dDmg)
        {
            var A = Read(attackers, aDmg);
            var D = Read(defenders, dDmg);
            int winner = 0; // 1 attackers, 2 defenders
            if (A.Alive.Count > 0 && D.Alive.Count == 0) winner = 1;
            else if (D.Alive.Count > 0 && A.Alive.Count == 0) winner = 2;
            else if (A.Alive.Count > 0 && D.Alive.Count > 0)
            {
                float la = A.HealthBefore > 0f ? A.Lost / A.HealthBefore : 0f, ld = D.HealthBefore > 0f ? D.Lost / D.HealthBefore : 0f;
                if (Mathf.Abs(la - ld) > 1e-3f) winner = la < ld ? 1 : 2;
            }
            Plugin.Log.LogInfo(Phase0Logging.Stamp() + " AUTO-RESOLVE attackers " + A.Alive.Count + " left / " + A.Dead.Count + " lost, defenders " +
                               D.Alive.Count + " left / " + D.Dead.Count + " lost: " + (winner == 1 ? "attackers win" : winner == 2 ? "defenders win" : "draw"));
            if (current != null)
            {
                var lost = new HashSet<Ship>(A.Dead);
                lost.UnionWith(D.Dead);
                AiIntel.AddResolved((ulong)current.GUID, attackers.Concat(defenders), lost);
            }
            Kills(D.Dead, A.Alive);
            Kills(A.Dead, D.Alive);
            Survivors(A, winner == 1, D.ValueLost);
            Survivors(D, winner == 2, A.ValueLost);
        }

        private static void Kills(List<Ship> dead, List<Ship> killers)
        {
            if (killers.Count == 0) return;
            var count = new Dictionary<Ship, int>();
            foreach (var victim in dead)
            {
                var killer = killers[Random.Range(0, killers.Count)];
                WeaponType type;
                int band;
                Profile(killer, out type, out band);
                Deeds.CreditKill(killer, type, band);
                Deeds.CreditVictim(killer, victim, 0, false);
                int n;
                count.TryGetValue(killer, out n);
                count[killer] = n + 1;
                Officers.OnKill(killer);
                Plugin.Log.LogInfo(Phase0Logging.Stamp() + " DEED auto-resolve kill: ship " + killer.GUID + " gets ship " + victim.GUID + " (" + type + ", band " + band + ")");
            }
            foreach (var kv in count) Deeds.BattleKills(kv.Key, kv.Value);
        }

        private static void Survivors(Side s, bool won, float enemyValueLost)
        {
            foreach (var ship in s.Alive)
            {
                float hull;
                if (s.HullAfter.TryGetValue(ship, out hull) && hull < 0.2f) Deeds.Add(ship, Deeds.Key.Survived, 1f);
                Officers.AfterBattleShip(ship, won, enemyValueLost);
            }
        }

        /// <summary>The ship's most common weapon type and the range band (0-2) its weapons are best at.</summary>
        private static void Profile(Ship ship, out WeaponType type, out int band)
        {
            type = WeaponType.Undefined;
            band = -1;
            var types = new Dictionary<WeaponType, int>();
            var bands = new int[3];
            if (ship.Sections == null) return;
            foreach (var sec in ship.Sections)
            {
                if (sec == null || sec.Modules == null) continue;
                foreach (var m in sec.Modules)
                {
                    var w = m != null ? m.Definition as WeaponModuleDefinition : null;
                    if (w == null || w.Type == WeaponType.Flack) continue;
                    int n;
                    types.TryGetValue(w.Type, out n);
                    types[w.Type] = n + 1;
                    float best = float.MaxValue;
                    int bi = -1;
                    string[] names = { "Short", "Medium", "Long" };
                    for (int i = 0; i < 3; i++)
                    {
                        float pen;
                        try { pen = m.GetPropertyValue(names[i] + "RangePenalty"); } catch { continue; }
                        if (pen < best) { best = pen; bi = i; }
                    }
                    if (bi >= 0) bands[bi]++;
                }
            }
            int most = 0;
            foreach (var kv in types) if (kv.Value > most) { most = kv.Value; type = kv.Key; }
            int top = 0;
            for (int i = 0; i < 3; i++) if (bands[i] > top) { top = bands[i]; band = i; }
        }
    }
}
