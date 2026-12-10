using System.Collections.Generic;
using BepInEx.Configuration;
using UnityEngine;

namespace TacticalCombat
{
    /// <summary>
    /// Inertia (build step 4): every flotilla starts the battle already moving, at a speed and course set per tactic
    /// card and zone (draft values from _Modding/StartingSpeeds.md, first version 2026-12-06).
    ///  - Speed: a share of the flotilla's slowest ship's R, times [Movement] InertiaStartSpeedScale (gentle by default).
    ///  - Course: degrees off the zone's facing, + right, as seen facing the enemy.
    ///  - A zone line in TacticalCombat.DeploymentZones.txt may carry its own two numbers after the angle
    ///    (Advance Lateral Angle Speed Course); otherwise the built-in table below is used.
    ///  - Reinforcements: the card's F2 speed; course 0 from the back, +30 from the left, -30 from the right.
    /// </summary>
    internal static class StartingSpeeds
    {
        private static ConfigEntry<float> scale;

        internal static void Init(ConfigFile config)
        {
            scale = config.Bind("Movement", "InertiaStartSpeedScale", 0.6f,
                "Inertia only. Multiplies every starting speed of the tactic-card table (StartingSpeeds.md shares of R). 0: everyone starts at rest.");
        }

        internal static float Scale { get { return Mathf.Max(0f, scale.Value); } }

        // card -> F1 speed, F1 course, F2 speed, F2 course, F3 speed, F3 course (F1 = the table's first zone, usually right)
        private static readonly Dictionary<string, float[]> table = new Dictionary<string, float[]>
        {
            { "PlayDefensiveBalancedLostShipRepair", new[] { 0.2f, 0.0f, 0.5f, 0.0f, 0.2f, 0.0f } }, // Grim Recycling
            { "PlayDefensiveBalancedShieldReload", new[] { 0.3f, 0.0f, 0.0f, 0.0f, 0.3f, 0.0f } }, // Emergency Battery
            { "PlayDefensiveBalancedShortRangeDefense", new[] { 0.3f, 0.0f, 0.3f, 0.0f, 0.3f, 0.0f } }, // Shield Wall
            { "PlayDefensiveLongCriticReduction", new[] { 0.3f, 0.0f, 0.0f, 0.0f, 0.0f, 0.0f } }, // Unlucky Arms
            { "PlayDefensiveLongDamageReduction", new[] { 0.0f, 0.0f, 0.0f, 0.0f, 0.0f, 0.0f } }, // Prudent Positions
            { "PlayDefensiveLongDefenseBoost", new[] { 0.2f, 20.0f, 0.0f, 0.0f, 0.2f, -20.0f } }, // Endure
            { "PlayDefensiveLongProjectileManpowerAbsorptionIncrease", new[] { 0.3f, 0.0f, 0.2f, 0.0f, 0.0f, 0.0f } }, // Anti-Shrapnel Hull
            { "PlayDefensiveLongShieldIncrease", new[] { 0.3f, 0.0f, 0.3f, 0.0f, 0.3f, 0.0f } }, // Power to Shields
            { "PlayDefensiveLongUnarmedDefenseIncrease", new[] { 0.2f, 0.0f, 0.2f, 0.0f, 0.0f, 0.0f } }, // Diplomatic Immunity
            { "PlayDefensiveMediumLongRangeDefense", new[] { 0.2f, 0.0f, 0.2f, 0.0f, 0.2f, 0.0f } }, // Hard Target
            { "PlayDefensiveMediumMoralePenalty", new[] { 0.4f, 0.0f, 0.4f, 0.0f, 0.4f, 0.0f } }, // Hopeless
            { "PlayDefensiveMediumSquadronDefenseBoost", new[] { 0.0f, 0.0f, 0.3f, 0.0f, 0.3f, 0.0f } }, // Closed Airspace
            { "PlayDefensiveShortAccuracyReduction", new[] { 1.0f, 0.0f, 1.0f, 0.0f, 1.0f, 0.0f } }, // Evasive Maneuvers
            { "PlayDefensiveShortEnergyManpowerAbsorptionIncrease", new[] { 0.4f, -15.0f, 0.2f, 0.0f, 0.4f, 15.0f } }, // Radiation Shield
            { "PlayDefensiveShortHullPlatingIncrease", new[] { 0.3f, 0.0f, 0.3f, 0.0f, 0.3f, 0.0f } }, // Turtle
            { "PlayOffensiveBalancedDamageIncrease", new[] { 0.7f, 0.0f, 0.7f, 0.0f, 0.7f, 0.0f } }, // Bigger is Better
            { "PlayOffensiveBalancedInfluenceAgainstDamage", new[] { 0.6f, 0.0f, 0.5f, 0.0f, 1.0f, 20.0f } }, // By Any Means
            { "PlayOffensiveBalancedShieldPenetrationIncrease", new[] { 0.8f, 0.0f, 0.6f, 0.0f, 0.4f, 0.0f } }, // Plasma Distortion
            { "PlayOffensiveBalancedShieldPenetrationIncrease2", new[] { 0.4f, 0.0f, 0.6f, 0.0f, 0.8f, 0.0f } }, // Plasma Distortion++
            { "PlayOffensiveBalancedSquadronOffenseBoost", new[] { 0.9f, 0.0f, 0.5f, 0.0f, 0.6f, 0.0f } }, // Strafing Run
            { "PlayDefensiveLongCooldownIncrease", new[] { 0.4f, 0.0f, 0.4f, 0.0f, 0.5f, 10.0f } }, // Temporal Drag
            { "PlayOffensiveLongDamageIncreasePerShip", new[] { 0.3f, 0.0f, 0.3f, 0.0f, 0.3f, 0.0f } }, // Barrage Fire
            { "PlayOffensiveLongSplashDamage", new[] { 0.4f, 0.0f, 0.5f, 0.0f, 0.4f, 0.0f } }, // Collateral Damage
            { "PlayOffensiveMediumCriticIncrease", new[] { 0.6f, 0.0f, 0.8f, 0.0f, 0.6f, 0.0f } }, // Get Lucky
            { "PlayOffensiveMediumDefenseReductionPerCP", new[] { 0.7f, 0.0f, 0.7f, 0.0f, 0.7f, 0.0f } }, // Easy Targets
            { "PlayOffensiveMediumEnergyManpowerKillIncrease", new[] { 0.7f, -10.0f, 0.4f, 0.0f, 0.7f, 10.0f } }, // Irradiation
            { "PlayOffensiveMediumLostShipDamageIncrease", new[] { 1.0f, -15.0f, 0.3f, 0.0f, 1.0f, 15.0f } }, // The Fewer the Proud
            { "PlayOffensiveMediumProjectileHullPlatingPenetrationIncrease", new[] { 0.4f, 0.0f, 1.0f, 0.0f, 0.4f, 0.0f } }, // Sheredyn Slugs
            { "PlayOffensiveMediumProjectilePenertrationIncrease", new[] { 0.4f, 0.0f, 0.6f, 0.0f, 0.8f, 0.0f } }, // Gravity Distortion
            { "PlayOffensiveMediumProjectilePenertrationIncrease2", new[] { 0.8f, 0.0f, 0.6f, 0.0f, 0.4f, 0.0f } }, // Gravity Distortion++
            { "PlayOffensiveMediumSquadronDamageIncreasePerSquadron", new[] { 0.7f, 0.0f, 0.2f, 0.0f, 0.7f, 0.0f } }, // Wing Coordination
            { "PlayOffensiveShortAccuracyReductionPerSquadron", new[] { 1.0f, -10.0f, 1.0f, 10.0f, 0.3f, 0.0f } }, // Scramble Targeting Systems
            { "PlayOffensiveShortDamageBoost", new[] { 1.0f, 0.0f, 1.0f, 0.0f, 1.0f, 0.0f } }, // Berserker
            { "PlayOffensiveShortManpowerAgainstDamage", new[] { 0.5f, 0.0f, 0.4f, 0.0f, 0.5f, 0.0f } }, // Needs of the Many
            { "PlayOffensiveShortMoraleBonusIncrease", new[] { 0.8f, 0.0f, 0.8f, 0.0f, 0.8f, 0.0f } }, // Team Spirit
            { "PlayOffensiveShortProjectileManpowerKillIncrease", new[] { 0.9f, -10.0f, 0.9f, 10.0f, 0.5f, 0.0f } }, // Shrapnel Munitions
            { "PlayOffensiveShortWeakestTargeting", new[] { 1.0f, 15.0f, 0.6f, 0.0f, 1.0f, -15.0f } }, // Soft Targets
            { "PlayPostBalancedActionGain", new[] { 0.3f, 0.0f, 0.4f, 0.0f, 0.5f, 0.0f } }, // Full Reserves
            { "PlayPostBalancedOpponentRecycling", new[] { 0.6f, -10.0f, 0.4f, 0.0f, 0.6f, 10.0f } }, // Take Trophies
            { "PlayPostBalancedRecycling", new[] { 0.2f, 0.0f, 0.0f, 0.0f, 0.2f, 0.0f } }, // Revive and Rebuild
            { "PlayPostBalancedXPIncrease", new[] { 0.5f, 0.0f, 0.5f, 0.0f, 0.5f, 0.0f } }, // Post-Op Analysis
            { "PlayPostLongEmpireManpowerSaving", new[] { 0.3f, 0.0f, 0.1f, 0.0f, 0.1f, 0.0f } }, // Lifepods Away!
            { "PlayPostLongLostShipXPIncrease", new[] { 0.2f, 0.0f, 0.5f, 0.0f, 0.5f, 0.0f } }, // Smart Survivors
            { "PlayPostLongShipRepairWithSquadron", new[] { 0.1f, 0.0f, 0.1f, 0.0f, 0.3f, 0.0f } }, // Repair Protocol
            { "PlayPostMediumRepair", new[] { 0.4f, 0.0f, 0.4f, 0.0f, 0.2f, 0.0f } }, // Repair and Recover
            { "PlayPostShortInfluenceGain", new[] { 0.7f, -10.0f, 0.5f, 0.0f, 0.7f, 10.0f } }, // Influential
            { "PlayPostShortMovementGain", new[] { 0.8f, 0.0f, 0.8f, 0.0f, 0.8f, 0.0f } }, // En Passant
            { "PlayPostShortScienceGain", new[] { 0.3f, 0.0f, 0.7f, 0.0f, 0.7f, 0.0f } }, // Science from Scrap
        };

        private static readonly float[] Standard = { 0.5f, 0f, 0.5f, 0f, 0.5f, 0f }; // no card: as Post-Op Analysis

        /// <summary>Share of R and course of a layout zone (0 F1, 1 F2, 2 F3), from the zones file or the table.</summary>
        internal static void Zone(DeploymentLayouts.Layout l, int zone, out float share, out float course)
        {
            zone = Mathf.Clamp(zone, 0, 2);
            if (l != null && l.Zones[zone].HasStart) { share = l.Zones[zone].Speed; course = l.Zones[zone].Course; return; }
            float[] v;
            if (l == null || !table.TryGetValue(l.Name, out v)) v = Standard;
            share = v[zone * 2];
            course = v[zone * 2 + 1];
        }

        /// <summary>A reinforcement flotilla: the card's F2 speed, course by its entry edge (inward from the sides).</summary>
        internal static void Reinforcement(DeploymentLayouts.Layout l, int n, out float share, out float course)
        {
            float c;
            Zone(l, 1, out share, out c);
            var e = l != null ? l.Reinforcements : DeploymentLayouts.Edge.Back;
            if (e == DeploymentLayouts.Edge.Flanks) e = n % 2 == 0 ? DeploymentLayouts.Edge.Left : DeploymentLayouts.Edge.Right;
            course = e == DeploymentLayouts.Edge.Left ? 30f : e == DeploymentLayouts.Edge.Right ? -30f : 0f;
        }
    }
}
