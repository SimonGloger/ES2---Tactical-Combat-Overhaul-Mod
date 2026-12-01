using System.Collections.Generic;
using Amplitude;
using UnityEngine;

namespace TacticalCombat
{
    /// <summary>
    /// Overcharge Capacitors (ShipModsXml kind "Overcharge", tiers 2 and 3). The first time in a battle turn that
    /// one of the ship's energy weapons (laser or beam) fires while its shield is above 50% of its maximum, 20% of
    /// the maximum shield is drained. For the rest of that turn, 1% (tier 2) or 2% (tier 3) of the drained amount
    /// is added to the base damage of every laser and beam shot of that ship.
    /// </summary>
    internal static class Overcharge
    {
        private class State { public int Phase = -1; public float Flat; public bool Tried; }
        private static readonly Dictionary<ulong, State> states = new Dictionary<ulong, State>();
        private static readonly StaticString Shield = "Shield", MaxShield = "MaximumShield";
        private const float Drain = 0.20f, Threshold = 0.5f;

        private static bool IsEnergy(BattleSimulationModule_Weapon w)
        {
            var d = w != null ? w.WeaponModuleDefinition : null;
            return d != null && (d.Type == WeaponType.Laser || d.Type == WeaponType.Beam);
        }

        private static State StateOf(BattleSimulationShip ship, int phase)
        {
            ulong key = ship.EncounterEntityGUID;
            State s;
            if (!states.TryGetValue(key, out s))
            {
                if (states.Count > 4000) states.Clear();
                states[key] = s = new State();
            }
            if (s.Phase != phase) { s.Phase = phase; s.Flat = 0f; s.Tried = false; }
            return s;
        }

        /// <summary>A shot is about to launch: the first energy shot of the turn drains the shield.</summary>
        internal static void OnLaunch(BattleSimulationSalvo salvo, BattleSimulation sim)
        {
            if (!IsEnergy(salvo.Launcher)) return;
            var ship = Deeds.ShipOfModule(salvo.Launcher);
            var game = Deeds.GameShipOf(ship);
            if (ship == null || game == null) return;
            int pct = ShipMods.Of(game).OverchargePct;
            if (pct <= 0) return;
            var st = StateOf(ship, sim.CurrentPhaseIndex);
            if (st.Tried) return;
            st.Tried = true;
            float max = ship.GetPropertyValue(MaxShield), cur = ship.GetPropertyValue(Shield);
            if (max <= 0f || cur <= Threshold * max) return;
            float drained = Mathf.Min(cur, Drain * max);
            ship.SetPropertyBaseValue(Shield, cur - drained, sim);
            st.Flat = drained * pct / 100f;
            Plugin.Log.LogInfo(Phase0Logging.Stamp() + " OVERCHARGE battle ship " + (ulong)ship.EncounterEntityGUID + " drained " + drained.ToString("0") +
                               " shield: +" + st.Flat.ToString("0.#") + " damage per energy shot this turn");
        }

        /// <summary>Flat damage to add to this shot (0 unless it is an energy shot of an overcharged ship this turn).</summary>
        internal static float FlatFor(BattleSimulationSalvo salvo)
        {
            if (!IsEnergy(salvo.Launcher)) return 0f;
            var ship = Deeds.ShipOfModule(salvo.Launcher);
            State s;
            if (ship == null || !states.TryGetValue(ship.EncounterEntityGUID, out s)) return 0f;
            var sim = ship.BattleSimulationEventController as BattleSimulation;
            if (sim != null && s.Phase != sim.CurrentPhaseIndex) return 0f;
            return s.Flat;
        }
    }
}
