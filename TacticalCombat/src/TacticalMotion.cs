using System;
using System.Collections.Generic;
using UnityEngine;

namespace TacticalCombat
{
    /// <summary>
    /// Phase 2b: per-ship movement that replaces the vanilla flotilla paths for ships under tactical control.
    ///
    /// Every controlled ship has a list of segments, one per battle phase. A segment is a cubic Bezier from
    /// the ship's pose at the start of the phase to the ordered destination, with tangents that make the ship
    /// leave along its current facing and arrive along the ordered heading. Ships with no order (or a very
    /// short move) turn in place. Before its first segment a ship follows its vanilla path; after its last
    /// segment it holds the final pose.
    ///
    /// Server (BattleSimulation*) and client (GalaxyEncounter*) run in the same process in single player,
    /// so both read the same plans by encounter-entity GUID and see identical positions.
    /// </summary>
    internal static class TacticalMotion
    {
        internal class Segment
        {
            public double T0, T1;
            // time base for the segment's progress u (0 = T1). A segment cut short by a collision keeps its old end
            // here, so its first part plays exactly as before (Collisions, Inertia only).
            public double TB;
            public Vector3 P0, P1, P2, P3;
            public Quaternion R0, R1;
            public bool InPlace;
            // 3D course (player ships): constant speed along the curve, orientation turning evenly from R0 to R1
            // (pitch included), so a ship keeps whatever tilt it ends with.
            public bool Course;
            // Escort segments: hold a slot (Offset, in the leader's local frame) relative to the leader's pose.
            // Join = drift from P0/R0 into the slot over the segment (newly attached escort).
            public ulong FollowGuid;
            public Vector3 Offset;
            public bool Join;
            // Inertia movement: a parabola (constant acceleration over the phase) from P0 at velocity V0 to P3 at V1
            // (per phase), as the cubic Bezier P1 = P0 + V0/3, P2 = P3 - V1/3 at u = time share; the orientation
            // turns about one body axis (turn, pitch and tilt together).
            public bool Inertia;
            public Vector3 V0, V1, RotAxis;
            public float RotAngle;
            // Inertia: velocity a non-moving segment hands on (a deployed flotilla's starting speed)
            public Vector3 Carry;
            private float[] lut; // cumulative arc length at evenly spaced bezier parameters
            private const int Samples = 32;

            public void Build()
            {
                if (InPlace) return;
                lut = new float[Samples + 1];
                Vector3 prev = P0;
                for (int i = 1; i <= Samples; i++)
                {
                    Vector3 p = Bezier((float)i / Samples);
                    lut[i] = lut[i - 1] + Vector3.Distance(prev, p);
                    prev = p;
                }
            }

            public float Length { get { return InPlace ? 0f : lut[Samples]; } }

            private Vector3 Bezier(float u)
            {
                float v = 1f - u;
                return v * v * v * P0 + 3f * v * v * u * P1 + 3f * v * u * u * P2 + u * u * u * P3;
            }

            private Vector3 Tangent(float u)
            {
                float v = 1f - u;
                return 3f * v * v * (P1 - P0) + 6f * v * u * (P2 - P1) + 3f * u * u * (P3 - P2);
            }

            /// <summary>Bezier parameter at which the arc length reaches the given fraction of the total.</summary>
            private float ParamAtFraction(float f)
            {
                float target = f * lut[Samples];
                for (int i = 1; i <= Samples; i++)
                {
                    if (lut[i] >= target)
                    {
                        float span = lut[i] - lut[i - 1];
                        float local = span > 1e-6f ? (target - lut[i - 1]) / span : 0f;
                        return (i - 1 + local) / Samples;
                    }
                }
                return 1f;
            }

            private float Progress(double t)
            {
                double end = TB > T0 ? TB : T1;
                return end > T0 ? Mathf.Clamp01((float)((t - T0) / (end - T0))) : 1f;
            }

            public void Pose(double t, out Vector3 position, out Quaternion rotation)
            {
                float u = Progress(Math.Min(t, T1));
                if (FollowGuid != 0)
                {
                    Vector3 lp;
                    Quaternion lr;
                    if (!TryPose(FollowGuid, Math.Min(t, T1), out lp, out lr))
                    {
                        position = P0;
                        rotation = R0;
                        return;
                    }
                    Vector3 slot = lp + lr * Offset;
                    if (Join)
                    {
                        position = Vector3.Lerp(P0, slot, u);
                        rotation = Quaternion.Slerp(R0, lr, u);
                    }
                    else
                    {
                        position = slot;
                        rotation = lr;
                    }
                    return;
                }
                if (Inertia)
                {
                    position = Bezier(u);
                    rotation = R0 * Quaternion.AngleAxis(RotAngle * u, RotAxis);
                    return;
                }
                if (Course)
                {
                    position = InPlace ? P0 : Bezier(ParamAtFraction(u));
                    rotation = Quaternion.Slerp(R0, R1, u);
                    return;
                }
                if (DriftMotion)
                {
                    // Drift: straight line at constant speed, prow turning linearly from start to end heading,
                    // independent of the direction of travel.
                    position = Vector3.Lerp(P0, P3, u);
                    rotation = Quaternion.Slerp(R0, R1, u);
                    return;
                }
                float s = u * u * (3f - 2f * u); // accelerate, cruise, decelerate
                if (InPlace)
                {
                    position = Vector3.Lerp(P0, P3, s);
                    rotation = Quaternion.Slerp(R0, R1, s);
                    return;
                }
                float b = ParamAtFraction(s);
                position = Bezier(b);
                Vector3 tan = Tangent(b);
                tan.y = 0f;
                rotation = tan.sqrMagnitude > 1e-6f ? Quaternion.LookRotation(tan.normalized, Vector3.up) : (s < 0.5f ? R0 : R1);
            }

            /// <summary>Velocity per phase at time t inside this segment (Inertia; escorts take over their leader's, other segments 0).</summary>
            public Vector3 Velocity(double t)
            {
                if (FollowGuid != 0) return VelocityAt(FollowGuid, Math.Min(t, T1));
                if (!Inertia) return Carry;
                return Vector3.Lerp(V0, V1, Progress(Math.Min(t, T1)));
            }
        }

        internal class ShipPlan
        {
            public readonly List<Segment> Segments = new List<Segment>();

            public bool Pose(double t, out Vector3 position, out Quaternion rotation)
            {
                position = Vector3.zero;
                rotation = Quaternion.identity;
                if (Segments.Count == 0 || t < Segments[0].T0) return false;
                for (int i = 0; i < Segments.Count; i++)
                {
                    if (t <= Segments[i].T1 || i == Segments.Count - 1)
                    {
                        Segments[i].Pose(t, out position, out rotation);
                        return true;
                    }
                }
                return false;
            }
        }

        /// <summary>True: straight-line drift with a linear turn. False: curved path with ease-in/out (v0.3 style).</summary>
        internal static bool DriftMotion = true;

        /// <summary>Below this distance a move is treated as a turn on the spot.</summary>
        internal const float InPlaceDistance = 3f;

        private static readonly Dictionary<ulong, ShipPlan> plans = new Dictionary<ulong, ShipPlan>();

        internal static bool HasPlan(ulong guid) { return plans.ContainsKey(guid); }

        internal static bool TryPose(ulong guid, double t, out Vector3 position, out Quaternion rotation)
        {
            ShipPlan plan;
            if (plans.TryGetValue(guid, out plan)) return plan.Pose(t, out position, out rotation);
            position = Vector3.zero;
            rotation = Quaternion.identity;
            return false;
        }

        internal static void Clear() { plans.Clear(); }

        /// <summary>Adds the segment for one phase. destination == start means hold (turn in place to facing).</summary>
        internal static Segment AddSegment(ulong guid, double t0, double t1, Vector3 start, Quaternion startRot,
                                           Vector3 destination, Vector3 facing)
        {
            ShipPlan plan;
            if (!plans.TryGetValue(guid, out plan)) { plan = new ShipPlan(); plans[guid] = plan; }
            // Drop anything at or after this phase (re-planning a phase replaces it).
            plan.Segments.RemoveAll(s => s.T0 >= t0 - 1e-6);

            facing.y = 0f;
            if (facing.sqrMagnitude < 1e-6f) facing = startRot * Vector3.forward;
            facing.y = 0f;
            Quaternion endRot = Quaternion.LookRotation(facing.normalized, Vector3.up);

            Vector3 flatMove = destination - start;
            flatMove.y = 0f;
            float dist = flatMove.magnitude;
            var seg = new Segment { T0 = t0, T1 = t1, P0 = start, P3 = destination, R0 = startRot, R1 = endRot };
            if (dist < InPlaceDistance)
            {
                seg.InPlace = true;
            }
            else
            {
                Vector3 f0 = startRot * Vector3.forward;
                f0.y = 0f;
                f0 = f0.sqrMagnitude > 1e-6f ? f0.normalized : flatMove / dist;
                Vector3 f1 = facing.normalized;
                float handle = dist / 3f;
                seg.P1 = start + f0 * handle;
                seg.P2 = destination - f1 * handle;
            }
            seg.Build();
            plan.Segments.Add(seg);
            return seg;
        }

        /// <summary>
        /// 3D course for one phase: from the start pose to 'end' arriving with 'endRot' (pitch kept). The curve
        /// leaves along the start facing and arrives along the end facing; a zero-length course turns in place.
        /// </summary>
        internal static Segment AddCourseSegment(ulong guid, double t0, double t1, Vector3 start, Quaternion startRot,
                                                 Vector3 end, Quaternion endRot)
        {
            ShipPlan plan;
            if (!plans.TryGetValue(guid, out plan)) { plan = new ShipPlan(); plans[guid] = plan; }
            plan.Segments.RemoveAll(s => s.T0 >= t0 - 1e-6);
            var seg = new Segment { T0 = t0, T1 = t1, P0 = start, P3 = end, R0 = startRot, R1 = endRot, Course = true };
            float dist = Vector3.Distance(start, end);
            if (dist < InPlaceDistance)
            {
                seg.InPlace = true;
                seg.P3 = start;
            }
            else
            {
                float handle = dist / 3f;
                seg.P1 = start + (startRot * Vector3.forward) * handle;
                seg.P2 = end - (endRot * Vector3.forward) * handle;
            }
            seg.Build();
            plan.Segments.Add(seg);
            return seg;
        }

        /// <summary>
        /// Escort segment for one phase: keep the slot at 'offset' (leader's local frame) around the leader.
        /// The leader's segment for this phase must be added first. If the escort is not in its slot at the start,
        /// it drifts into it over the phase.
        /// </summary>
        internal static Segment AddFollowSegment(ulong guid, double t0, double t1, Vector3 start, Quaternion startRot,
                                                 ulong leaderGuid, Vector3 offset)
        {
            ShipPlan plan;
            if (!plans.TryGetValue(guid, out plan)) { plan = new ShipPlan(); plans[guid] = plan; }
            plan.Segments.RemoveAll(s => s.T0 >= t0 - 1e-6);

            var seg = new Segment { T0 = t0, T1 = t1, P0 = start, R0 = startRot, FollowGuid = leaderGuid, Offset = offset, InPlace = true };
            Vector3 lp, lp1;
            Quaternion lr, lr1;
            if (TryPose(leaderGuid, t0, out lp, out lr))
            {
                Vector3 slot = lp + lr * offset;
                seg.Join = Vector3.Distance(new Vector3(slot.x, 0f, slot.z), new Vector3(start.x, 0f, start.z)) > 1f ||
                           Quaternion.Angle(startRot, lr) > 2f;
            }
            if (TryPose(leaderGuid, t1, out lp1, out lr1))
            {
                seg.P3 = lp1 + lr1 * offset;
                seg.R1 = lr1;
            }
            else
            {
                seg.P3 = start;
                seg.R1 = startRot;
            }
            plan.Segments.Add(seg);
            return seg;
        }

        // ------------------------------------------------------------------ Inertia movement

        /// <summary>
        /// Collisions (Inertia only): from time t the ship continues from 'position' with velocity 'velocity' (per
        /// phase of length 'phaseLen'). The segment that runs at t is cut there (its first part unchanged); the rest
        /// of it becomes an Inertia segment that keeps the original acceleration (thrust) and the rest of the
        /// rotation, so heading is unchanged by the hit. A follower (escort) knocked out of its slot drifts on at its
        /// new velocity, holding its heading, until its next phase. Returns false if the ship has no segment at t.
        /// </summary>
        internal static bool SplitAt(ulong guid, double t, double phaseLen, Vector3 position, Vector3 velocity, float cap)
        {
            ShipPlan plan;
            if (!plans.TryGetValue(guid, out plan) || phaseLen <= 0) return false;
            int i = -1;
            for (int k = 0; k < plan.Segments.Count; k++)
                if (plan.Segments[k].T0 <= t + 1e-6 && t < plan.Segments[k].T1 - 1e-6) { i = k; break; }
            if (i < 0) return false;
            var s = plan.Segments[i];
            Vector3 p;
            Quaternion r;
            s.Pose(t, out p, out r);
            double end = s.T1;
            float gTail = (float)((end - t) / phaseLen);
            Vector3 accel = Vector3.zero, axis = Vector3.up;
            float rest = 0f;
            if (s.Inertia && s.FollowGuid == 0)
            {
                double baseEnd = s.TB > s.T0 ? s.TB : s.T1;
                float g = (float)((baseEnd - s.T0) / phaseLen);
                if (g > 1e-4f) accel = (s.V1 - s.V0) / g;
                float uc = (float)((t - s.T0) / (baseEnd - s.T0));
                axis = s.RotAxis;
                rest = s.RotAngle * (1f - uc);
                // the rotation still to come is about the same body axis: from the pose at t on
            }
            // the first part: the same segment, ending at t
            if (s.TB <= s.T0) s.TB = s.T1;
            s.T1 = t;
            // the rest
            Vector3 v0 = Clamp(velocity, cap), v1 = Clamp(v0 + accel * gTail, cap);
            var tail = new Segment { T0 = t, T1 = end, P0 = position, R0 = r, Inertia = true, V0 = v0, V1 = v1, RotAxis = axis, RotAngle = rest };
            tail.P3 = position + (v0 + v1) * 0.5f * gTail;
            tail.P1 = position + v0 * gTail / 3f;
            tail.P2 = tail.P3 - v1 * gTail / 3f;
            tail.R1 = r * Quaternion.AngleAxis(rest, axis);
            tail.Build();
            plan.Segments.Insert(i + 1, tail);
            return true;
        }

        private static Vector3 Clamp(Vector3 v, float cap)
        {
            float m = v.magnitude;
            return m > cap ? (cap > 0f ? v * (cap / m) : Vector3.zero) : v;
        }

        /// <summary>A ship's velocity per phase at time t (zero before its first segment or without a plan).</summary>
        internal static Vector3 VelocityAt(ulong guid, double t)
        {
            ShipPlan plan;
            if (!plans.TryGetValue(guid, out plan) || plan.Segments.Count == 0 || t < plan.Segments[0].T0) return Vector3.zero;
            for (int i = 0; i < plan.Segments.Count; i++)
                if (t <= plan.Segments[i].T1 + 1e-6 || i == plan.Segments.Count - 1) return plan.Segments[i].Velocity(t);
            return Vector3.zero;
        }

        /// <summary>A ship's pose at the end of its last segment (its true pose while planning, without the game's visual roll).</summary>
        internal static bool LastPose(ulong guid, out Vector3 position, out Quaternion rotation)
        {
            ShipPlan plan;
            position = Vector3.zero;
            rotation = Quaternion.identity;
            if (!plans.TryGetValue(guid, out plan) || plan.Segments.Count == 0) return false;
            var last = plan.Segments[plan.Segments.Count - 1];
            last.Pose(last.T1, out position, out rotation);
            return true;
        }

        /// <summary>Inertia: the velocity a ship has at the end of its last (deployment) segment: its starting speed.</summary>
        internal static void SetCarry(ulong guid, Vector3 velocity)
        {
            ShipPlan plan;
            if (plans.TryGetValue(guid, out plan) && plan.Segments.Count > 0) plan.Segments[plan.Segments.Count - 1].Carry = velocity;
        }

        /// <summary>A ship's velocity at the end of its last segment: its current velocity while planning.</summary>
        internal static Vector3 LastVelocity(ulong guid)
        {
            ShipPlan plan;
            if (!plans.TryGetValue(guid, out plan) || plan.Segments.Count == 0) return Vector3.zero;
            var last = plan.Segments[plan.Segments.Count - 1];
            return last.Velocity(last.T1);
        }

        /// <summary>
        /// Inertia course for one phase: the ship keeps the velocity it has at t0, turns/pitches/tilts together and
        /// thrusts along its prow and side (Inertia.CourseEnd).
        /// </summary>
        internal static Segment AddInertiaSegment(ulong guid, double t0, double t1, Vector3 start, Quaternion startRot,
                                                  float turn, float pitch, float roll, float thrust, float lateral, float cap)
        {
            Vector3 v0 = VelocityAt(guid, t0);
            ShipPlan plan;
            if (!plans.TryGetValue(guid, out plan)) { plan = new ShipPlan(); plans[guid] = plan; }
            plan.Segments.RemoveAll(s => s.T0 >= t0 - 1e-6);
            Vector3 end, v1;
            Quaternion endRot;
            TacticalCombat.Inertia.CourseEnd(start, startRot, v0, turn, pitch, roll, thrust, lateral, cap, out end, out endRot, out v1);
            var seg = new Segment { T0 = t0, T1 = t1, P0 = start, P3 = end, R0 = startRot, R1 = endRot, Inertia = true, V0 = v0, V1 = v1 };
            TacticalCombat.Inertia.Rotation(turn, pitch, roll, out seg.RotAxis, out seg.RotAngle);
            seg.P1 = start + v0 / 3f;
            seg.P2 = end - v1 / 3f;
            seg.Build();
            plan.Segments.Add(seg);
            return seg;
        }
    }
}
