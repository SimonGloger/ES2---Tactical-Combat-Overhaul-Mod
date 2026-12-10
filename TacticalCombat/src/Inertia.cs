using System.Text;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace TacticalCombat
{
    /// <summary>
    /// Inertia (Newtonian) movement, the second movement model ([Movement] MovementModel = Inertia; plan in
    /// _Modding/Inertia.md). Every ship keeps a velocity between phases (stored on its TacticalMotion segments, per
    /// phase). Per phase: v_new = clamp(v_old + thrust * prow, cap), p_new = p_old + (v_old + v_new) / 2, so a ship
    /// without thrust drifts on. Thrust acts along the prow, averaged over the phase's rotation (or the start prow);
    /// the ship ends the phase in exactly the ordered orientation (turn, then pitch, then tilt, as in Classic) and
    /// rotates there evenly about one body axis over the phase (turn, pitch and tilt together).
    /// Thrust is signed: Retro (down to -RetroShare x R, more with Retrothrusters) brakes or reverses.
    /// Lateral thrust (signed, + starboard, up to LateralShare x R, more with Lateral Thrusters) pushes along the
    /// ship's side axis, which turns with the ship like the prow. Lateral and ahead thrust share one budget: each point
    /// of lateral thrust takes LateralCost points off R ahead. Retro has its own engines and is not reduced.
    /// Classic is untouched: every caller checks Inertia.On first.
    /// </summary>
    internal static class Inertia
    {
        internal enum Model { Classic, Inertia }
        internal enum ThrustMode { Average, Start }

        private static ConfigEntry<Model> model;
        private static ConfigEntry<ThrustMode> thrustDirection;
        private static ConfigEntry<float> speedCap, retroShare, lateralShare, lateralCost, retroTurnBonus, arenaScale, squadronSpeedScale;
        private static ConfigEntry<int> battlePhases;

        internal static void Init(ConfigFile config)
        {
            model = config.Bind("Movement", "MovementModel", Model.Inertia,
                "Inertia (default since 1.5.0): ships keep their velocity between battle turns and drift without thrust; the thrust bar sets thrust along the prow. " +
                "Classic: ships have no momentum; each turn's course starts from rest (the 1.0 movement).");
            thrustDirection = config.Bind("Movement", "ThrustDirection", ThrustMode.Average,
                "Inertia only. Average: thrust follows the prow as it turns through the phase (turning under thrust flies a curve). Start: thrust along the prow at the start of the phase.");
            speedCap = config.Bind("Movement", "InertiaSpeedCap", 2f,
                "Inertia only. Highest speed (3D) per phase, as a multiple of the ship's move range R (R is the thrust per phase).");
            retroShare = config.Bind("Movement", "RetroShare", 0.3f,
                "Inertia only. Strongest Retro thrust, as a share of R (main engines sit at the back).");
            lateralShare = config.Bind("Movement", "LateralShare", 0.1f,
                "Inertia only. Strongest lateral (port / starboard) thrust, as a share of R. Shares the budget with thrust ahead (see LateralCost).");
            lateralCost = config.Bind("Movement", "LateralCost", 2f,
                "Inertia only. Thrust ahead each point of lateral thrust uses up: R ahead shrinks by LateralCost x |lateral|. " +
                "Retro is not reduced.");
            retroTurnBonus = config.Bind("Movement", "RetroTurnBonus", 10f,
                "Inertia only. Extra turn limit (degrees) at Retro on top of the Slow Ahead bonus, only while the ship is moving.");
            arenaScale = config.Bind("Movement", "InertiaArenaScale", 1.5f,
                "Inertia only. Scales everything that reaches or travels across the arena: weapon range bands, flak radius, missile speed, " +
                "squadron range per phase, deployment distances (front distance, zone Advance / Lateral, reinforcement gap). Not ship-size things " +
                "(escort and pack spacing, envelopes). Weapon ranges and deployment apply at once; missile speed needs a game restart.");
            squadronSpeedScale = config.Bind("Movement", "InertiaSquadronSpeedScale", 1.5f,
                "Inertia only. Squadron flight speed multiplier (kept apart from the arena scale for tuning). Needs a game restart.");
            battlePhases = config.Bind("Movement", "InertiaBattlePhases", 16,
                "Inertia only. Number of battle phases (turns), used in place of [Phases] BattlePhases. Needs a game restart.");
            StartingSpeeds.Init(config);
        }

        /// <summary>True when the Inertia movement model is on.</summary>
        internal static bool On { get { return model != null && model.Value == Model.Inertia; } }

        internal static float RetroShare { get { return Mathf.Clamp01(retroShare.Value); } }

        /// <summary>A ship's strongest Retro thrust as a share of R: RetroShare plus its Retrothrusters.</summary>
        internal static float RetroShareOf(GalaxyEncounterShip ship) { return Mathf.Clamp01(RetroShare + ShipMods.RetroBonus(ship)); }

        internal static float LateralShare { get { return Mathf.Clamp01(lateralShare.Value); } }

        /// <summary>A ship's strongest lateral thrust as a share of R: LateralShare plus its Lateral Thrusters.</summary>
        internal static float LateralShareOf(GalaxyEncounterShip ship) { return Mathf.Clamp01(LateralShare + ShipMods.LateralBonus(ship)); }

        /// <summary>Prow thrust points one point of lateral thrust uses up.</summary>
        internal static float LateralCost { get { return Mathf.Max(0f, lateralCost.Value); } }

        /// <summary>
        /// The prow thrust left beside lateral thrust 'lateral': R ahead less LateralCost x |lateral| (never below 0),
        /// and the full Retro limit astern (lateral thrust does not reduce it). 'astern' is returned as a positive amount.
        /// </summary>
        internal static void ThrustLeft(GalaxyEncounterShip ship, float range, float lateral, out float ahead, out float astern)
        {
            float used = LateralCost * Mathf.Abs(lateral);
            ahead = Mathf.Max(0f, range - used);
            astern = RetroShareOf(ship) * range;
        }

        /// <summary>
        /// The shared thrust budget: lateral within +/- its own limit, then the prow thrust within what is left
        /// (see ThrustLeft).
        /// </summary>
        internal static void ClampThrust(GalaxyEncounterShip ship, ref float thrust, ref float lateral)
        {
            float r = Planning.Range(ship);
            float lmax = LateralShareOf(ship) * r;
            lateral = Mathf.Clamp(lateral, -lmax, lmax);
            float ahead, astern;
            ThrustLeft(ship, r, lateral, out ahead, out astern);
            thrust = Mathf.Clamp(thrust, -astern, ahead);
        }

        /// <summary>Arena factor: 1 in Classic, InertiaArenaScale under Inertia.</summary>
        internal static float Arena { get { return On ? Mathf.Max(0.1f, arenaScale.Value) : 1f; } }

        /// <summary>Squadron speed factor: 1 in Classic.</summary>
        internal static float SquadronSpeedScale { get { return On ? Mathf.Max(0.1f, squadronSpeedScale.Value) : 1f; } }

        internal static int BattlePhases { get { return battlePhases.Value; } }

        /// <summary>Missile flight speed x the arena factor (SimulationDescriptors[ModuleWeapon].xml, at load, Inertia only).</summary>
        internal static void RewriteMissileSpeed(System.Xml.XmlDocument doc)
        {
            if (!On) return;
            int n = 0;
            foreach (System.Xml.XmlElement d in doc.GetElementsByTagName("SimulationDescriptor"))
            {
                if (d.GetAttribute("Name") != "ClassModuleWeaponMissile") continue;
                foreach (System.Xml.XmlNode c in d.ChildNodes)
                {
                    var m = c as System.Xml.XmlElement;
                    if (m == null || m.Name != "Modifier" || m.GetAttribute("TargetProperty") != "ProjectileSpeed" || m.GetAttribute("Operation") != "Addition") continue;
                    n += WeaponCadence.Scale(m, Arena);
                }
            }
            Plugin.Log.LogInfo("Inertia: missile speed x" + Arena.ToString("0.##") + " (" + n + " value(s))");
        }

        /// <summary>Speed cap of a ship (distance per phase).</summary>
        internal static float Cap(GalaxyEncounterShip ship) { return Mathf.Max(0f, speedCap.Value) * Planning.Range(ship); }

        /// <summary>Below this speed (per phase) a ship counts as standing still (no Retro turn bonus).</summary>
        internal const float StillSpeed = 1f;

        internal static Vector3 Velocity(GalaxyEncounterShip ship)
        {
            return ship != null && ship.EncounterShip != null ? TacticalMotion.LastVelocity(ship.EncounterShip.EncounterEntityGUID) : Vector3.zero;
        }

        /// <summary>
        /// Where a ship starts the phase being planned: the end of its last motion segment. The ship's own
        /// Position/Rotation would do too, but its Rotation can carry a visual roll (see NoSlideRoll); a turn about
        /// that rolled up axis would mix in pitch and send the thrust off the planned heading.
        /// </summary>
        internal static void StartPose(GalaxyEncounterShip ship, out Vector3 position, out Quaternion rotation)
        {
            if (ship != null && ship.EncounterShip != null && TacticalMotion.LastPose(ship.EncounterShip.EncounterEntityGUID, out position, out rotation)) return;
            position = ship != null ? ship.Position : Vector3.zero;
            rotation = ship != null ? ship.Rotation : Quaternion.identity;
        }

        /// <summary>
        /// The game banks a ship's model by how far it slides sideways (Alteration_RollUpdate, up to 900 degrees x
        /// the slide). Under Inertia ships slide all the time, so the model rolled and the planning read a rolled
        /// orientation. Ships flown by the mod's motion keep their true orientation.
        /// </summary>
        [HarmonyPatch(typeof(Alteration_RollUpdate), nameof(Alteration_RollUpdate.Update))]
        private static class NoSlideRoll
        {
            private static bool Prefix(Alteration_RollUpdate __instance)
            {
                try
                {
                    if (!On) return true;
                    var ship = __instance.Entity as GalaxyEncounterShip;
                    return ship == null || ship.EncounterShip == null || !TacticalMotion.HasPlan(ship.EncounterShip.EncounterEntityGUID);
                }
                catch { return true; }
            }
        }

        internal static bool Moving(GalaxyEncounterShip ship) { return Velocity(ship).magnitude > StillSpeed; }

        /// <summary>Thrust band: -1 Retro, 0 Slow, 1 Half, 2 Full.</summary>
        internal static int Band(GalaxyEncounterShip ship, float thrust)
        {
            return thrust < -1e-3f ? -1 : Planning.SpeedBand(ship, thrust);
        }

        /// <summary>Turn, pitch and tilt limit at the given thrust (the "Speed bar" table of Inertia.md).</summary>
        internal static float CourseLimit(GalaxyEncounterShip ship, float thrust, bool moving)
        {
            int band = Band(ship, thrust);
            float bonus = band < 0 ? Planning.SlowBonus + (moving ? retroTurnBonus.Value : 0f)
                        : band == 0 ? Planning.SlowBonus : band == 1 ? Planning.HalfBonus : 0f;
            return Mathf.Clamp(Planning.MaxTurn(ship) + bonus, 0f, 180f);
        }

        // ------------------------------------------------------------------ physics

        /// <summary>
        /// The phase's rotation as one body-frame axis and angle. The end orientation is exactly the ordered one, the
        /// same as Planning.CourseEnd (turn about up, + right; then pitch about the new right, + nose up; then tilt
        /// about the new prow, + right wing down); the ship turns there evenly about a single axis (decided 2026-12-06:
        /// the ordered orientation is where the ship ends, so tilt no longer adds to turning).
        /// </summary>
        internal static void Rotation(float turn, float pitch, float roll, out Vector3 axis, out float angle)
        {
            Quaternion d = Quaternion.AngleAxis(turn, Vector3.up) * Quaternion.AngleAxis(-pitch, Vector3.right) * Quaternion.AngleAxis(-roll, Vector3.forward);
            d.ToAngleAxis(out angle, out axis);
            if (angle > 180f) { angle = 360f - angle; axis = -axis; } // the short way round
            if (angle < 1e-3f || float.IsNaN(axis.x) || float.IsInfinity(axis.x)) { angle = 0f; axis = Vector3.up; }
        }

        /// <summary>
        /// Thrust-based course end. From 'start' with orientation 'rot' and velocity 'v0' (per phase), turning
        /// 'turn'/'pitch'/'roll' degrees together and thrusting 'thrust' (signed, distance per phase) along the prow.
        /// </summary>
        internal static void CourseEnd(Vector3 start, Quaternion rot, Vector3 v0, float turn, float pitch, float roll, float thrust, float cap,
                                       out Vector3 end, out Quaternion endRot, out Vector3 v1)
        {
            CourseEnd(start, rot, v0, turn, pitch, roll, thrust, 0f, cap, out end, out endRot, out v1);
        }

        /// <summary>As above, with lateral thrust 'lateral' (signed, + starboard) along the side axis, averaged the same way.</summary>
        internal static void CourseEnd(Vector3 start, Quaternion rot, Vector3 v0, float turn, float pitch, float roll, float thrust, float lateral, float cap,
                                       out Vector3 end, out Quaternion endRot, out Vector3 v1)
        {
            Vector3 axis;
            float angle;
            Rotation(turn, pitch, roll, out axis, out angle);
            endRot = rot * Quaternion.AngleAxis(angle, axis);
            Vector3 dir, side;
            if (thrustDirection.Value == ThrustMode.Start || angle < 0.01f) { dir = rot * Vector3.forward; side = rot * Vector3.right; }
            else
            {
                // mean prow over the phase (not normalised: a prow sweeping a wide arc pushes a little less overall),
                // in closed form: the average of Rodrigues' rotation of the prow f about 'axis' over 0..angle
                //   f sin(a)/a + (axis x f)(1 - cos(a))/a + axis (axis . f)(1 - sin(a)/a)
                // (exact; the earlier 16-sample average differed by under 0.1 % of the thrust)
                float th = angle * Mathf.Deg2Rad, s = Mathf.Sin(th) / th, c = (1f - Mathf.Cos(th)) / th;
                Vector3 f = Vector3.forward;
                dir = rot * (f * s + Vector3.Cross(axis, f) * c + axis * (Vector3.Dot(axis, f) * (1f - s)));
                Vector3 g = Vector3.right; // the side axis, the same way
                side = rot * (g * s + Vector3.Cross(axis, g) * c + axis * (Vector3.Dot(axis, g) * (1f - s)));
            }
            v1 = v0 + dir * thrust + side * lateral;
            float m = v1.magnitude;
            if (m > cap) v1 = cap > 0f ? v1 * (cap / m) : Vector3.zero;
            end = start + (v0 + v1) * 0.5f;
        }

        // ------------------------------------------------------------------ commit

        /// <summary>
        /// The phase's motion segment for one ship (player orders and enemy AI). An EMP-disabled ship and a ship that
        /// fired the Annihilator keep their current motion: no thrust, no turn, they drift.
        /// </summary>
        internal static TacticalMotion.Segment Commit(GalaxyEncounterShip ship, double t0, double t1, Vector3 start, Quaternion startRot,
                                                      float turn, float pitch, float roll, float thrust, float lateral, StringBuilder log)
        {
            ulong guid = ship.EncounterShip.EncounterEntityGUID;
            string why = null;
            if (Emp.CommitPhase >= 0)
            {
                if (Emp.IsDisabled(guid, Emp.CommitPhase)) why = "EMP disabled";
                else if (WeaponCadence.AnchoredIn(guid, Emp.CommitPhase)) why = "fired the Annihilator Beam";
            }
            if (why != null) turn = pitch = roll = thrust = lateral = 0f;
            var seg = TacticalMotion.AddInertiaSegment(guid, t0, t1, start, startRot, turn, pitch, roll, thrust, lateral, Cap(ship));
            if (log != null)
            {
                log.Append("    inertia v ").Append(seg.V0.magnitude.ToString("0")).Append(" -> ").Append(seg.V1.magnitude.ToString("0"))
                   .Append(" thrust ").Append(thrust.ToString("0"));
                if (Mathf.Abs(lateral) >= 0.5f) log.Append(" lateral ").Append(lateral > 0f ? "starboard " : "port ").Append(Mathf.Abs(lateral).ToString("0"));
                log.Append(" turn ").Append(turn.ToString("0"))
                   .Append(" pitch ").Append(pitch.ToString("0")).Append(" tilt ").Append(roll.ToString("0"))
                   .Append(" to ").Append(seg.P3.ToString("F1"));
                if (why != null) log.Append(" (").Append(why).Append(": keeps its motion)");
                log.AppendLine();
            }
            return seg;
        }
    }
}
