using System.Collections.Generic;
using UnityEngine;

namespace TacticalCombat
{
    /// <summary>
    /// Inertia movement, what the player sees while planning: the signed thrust bar in the heading box (Retro, Slow,
    /// Half, Full, zero off the left end) and the drift line to where a moving ship gets without thrust. The drift
    /// ghost is drawn by PlanGhosts and the reach envelope around the drift point by Planning.DrawEnvelope.
    /// </summary>
    internal static class InertiaHud
    {
        private static readonly Color RetroTint = new Color(0.55f, 0.55f, 1f, 0.35f);
        private static readonly Color SlowTint = new Color(0.35f, 0.85f, 0.55f, 0.35f);
        private static readonly Color HalfTint = new Color(0.95f, 0.8f, 0.3f, 0.35f);
        private static readonly Color FullTint = new Color(1f, 0.45f, 0.3f, 0.35f);
        private static readonly string[] BandNames = { "Retro", "Slow", "Half", "Full" };

        /// <summary>The thrust column of the heading box; returns the new thrust (signed, whole units).</summary>
        internal static float ThrustColumn(Rect col, GalaxyEncounterShip ship, float thrust, float lateral, float range, GUIStyle labelStyle, GUIStyle valueStyle)
        {
            float min = -Inertia.RetroShareOf(ship) * range;
            // the shared budget: with lateral thrust, the ends of the bar are out of reach (shaded)
            float ahead, astern;
            Inertia.ThrustLeft(ship, range, lateral, out ahead, out astern);
            astern = -astern;
            Vector3 v0 = Inertia.Velocity(ship);
            Planning.Order o;
            Vector3 v1 = Planning.Orders.TryGetValue(ship, out o) ? o.EndVelocity : v0;
            GUI.Label(new Rect(col.x, col.y, col.width, 16f), "Thrust", labelStyle);
            // the velocity in the header's own large style, right-aligned on the header line
            if (headerRight == null || headerRight.font != labelStyle.font || headerRight.fontSize != labelStyle.fontSize)
                headerRight = new GUIStyle(labelStyle) { alignment = TextAnchor.MiddleRight };
            GUI.Label(new Rect(col.x + 50f, col.y, col.width - 50f, 16f), SpeedText(Mathf.RoundToInt(v0.magnitude), Mathf.RoundToInt(v1.magnitude)), headerRight);
            var sr = new Rect(col.x, col.y + 17f, col.width, 16f);
            if (Event.current.type == EventType.Repaint && range > 0.01f)
            {
                float span = range - min;
                float z = sr.width * (-min / span), w = sr.width * (range / span);
                float a = Planning.SlowShare, b = Planning.FullShare;
                HeadingBox.Tint(new Rect(sr.x, sr.y + 4f, z, sr.height - 8f), RetroTint);
                HeadingBox.Tint(new Rect(sr.x + z, sr.y + 4f, w * a, sr.height - 8f), SlowTint);
                HeadingBox.Tint(new Rect(sr.x + z + w * a, sr.y + 4f, w * (b - a), sr.height - 8f), HalfTint);
                HeadingBox.Tint(new Rect(sr.x + z + w * b, sr.y + 4f, w * (1f - b), sr.height - 8f), FullTint);
                HeadingBox.Tint(new Rect(sr.x + z - 0.5f, sr.y + 2f, 1f, sr.height - 4f), new Color(1f, 1f, 1f, 0.6f)); // zero
                if (Mathf.Abs(lateral) >= 0.5f)
                {
                    float xa = sr.width * ((ahead - min) / span), xb = sr.width * ((astern - min) / span);
                    HeadingBox.Tint(new Rect(sr.x + xa, sr.y + 4f, sr.width - xa, sr.height - 8f), BudgetShade);
                    HeadingBox.Tint(new Rect(sr.x, sr.y + 4f, xb, sr.height - 8f), BudgetShade);
                }
            }
            float t = HeadingBox.Snap(GUI.HorizontalSlider(sr, thrust, min, range), thrust, min, range);
            if (Mathf.Abs(t - thrust) > 0.01f && Mathf.Abs(t) < 0.5f) t = 0f;
            GUI.Label(new Rect(col.x, col.y + 34f, col.width, 16f), ThrustText(Mathf.RoundToInt(thrust), Mathf.RoundToInt(range), Inertia.Band(ship, thrust) + 1), valueStyle);
            return t;
        }

        private static GUIStyle headerRight;
        private static readonly Color BudgetShade = new Color(0f, 0f, 0f, 0.55f);
        private static readonly Color CentreMark = new Color(1f, 1f, 1f, 0.5f);

        /// <summary>
        /// The Lateral Thrust slider of the heading box's bottom row, styled like Pitch, Turn and Tilt: name, a slider
        /// from port (left) to starboard (right) with 0 in the middle, the value under it. Returns the new lateral
        /// thrust (signed, + starboard).
        /// </summary>
        internal static float LateralColumn(Rect col, float lateral, float max, GUIStyle labelStyle, GUIStyle valueStyle)
        {
            GUI.Label(new Rect(col.x, col.y, col.width, 16f), "Lateral Thrust", labelStyle);
            var sr = new Rect(col.x, col.y + 17f, col.width, 16f);
            if (Event.current.type == EventType.Repaint) HeadingBox.Tint(new Rect(sr.center.x - 0.5f, sr.y + 2f, 1f, sr.height - 4f), CentreMark);
            float t = 0f;
            if (max > 0.01f)
            {
                float cur = Mathf.Clamp(lateral, -max, max);
                t = HeadingBox.Snap(GUI.HorizontalSlider(sr, cur, -max, max), cur, -max, max);
                if (Mathf.Abs(t - cur) > 0.01f && Mathf.Abs(t) < 0.5f) t = 0f;
            }
            GUI.Label(new Rect(col.x, col.y + 34f, col.width, 16f), LateralText(Mathf.RoundToInt(lateral), Mathf.RoundToInt(max)), valueStyle);
            return t;
        }

        /// <summary>"0 / ±12", "Port 8 / 12", "Starboard 12 / 12".</summary>
        private static string LateralText(int a, int b)
        {
            long key = (2L << 60) ^ ((long)(a + 100000) << 20) ^ (long)(b + 1000);
            string t;
            if (texts.TryGetValue(key, out t)) return t;
            if (texts.Count > 4000) texts.Clear();
            t = a == 0 ? "0 / ±" + b : (a < 0 ? "Port " : "Starboard ") + System.Math.Abs(a) + " / " + b;
            texts[key] = t;
            return t;
        }

        // texts are cached: OnGUI runs several times a frame
        private static readonly Dictionary<long, string> texts = new Dictionary<long, string>();

        /// <summary>"+68 / 120  Half" or "-20 / 120  Retro".</summary>
        private static string ThrustText(int a, int b, int band)
        {
            long key = ((long)(a + 100000) << 24) ^ ((long)(b + 1000) << 4) ^ (long)band;
            string t;
            if (texts.TryGetValue(key, out t)) return t;
            if (texts.Count > 4000) texts.Clear();
            t = (a > 0 ? "+" : "") + a + " / " + b + "  " + BandNames[Mathf.Clamp(band, 0, 3)];
            texts[key] = t;
            return t;
        }

        /// <summary>"Velocity 40 → 95".</summary>
        private static string SpeedText(int from, int to)
        {
            long key = (1L << 60) ^ ((long)(from + 1000) << 20) ^ (long)(to + 1000);
            string t;
            if (texts.TryGetValue(key, out t)) return t;
            if (texts.Count > 4000) texts.Clear();
            t = from == to ? "Velocity " + from : "Velocity " + from + " → " + to;
            texts[key] = t;
            return t;
        }

        private static readonly Color DriftColor = new Color(0.75f, 0.85f, 1f, 0.45f);
        private static readonly Color DriftFarColor = new Color(0.75f, 0.85f, 1f, 0.2f);

        /// <summary>
        /// Thin line from a moving ship to its drift point (where it gets without thrust), with a small ring (GL.LINES).
        /// For the selected ship ('selected') it goes on one more phase, lighter: where the ship is two phases out with
        /// no new thrust. With a planned course it also shows where that course carries it on the phase after.
        /// </summary>
        internal static void DriftLine(GalaxyEncounterShip s, Planning.Order o, bool selected)
        {
            Vector3 start = o != null ? o.Start : s.Position;
            Vector3 v0 = o != null ? o.StartVelocity : Inertia.Velocity(s);
            bool moving = v0.magnitude > Inertia.StillSpeed;
            if (moving)
            {
                Dashed(start, v0, DriftColor);
                Planning.DrawCircle(start + v0, 2.5f, DriftColor, 12);
            }
            if (!selected) return;
            if (moving)
            {
                Dashed(start + v0, v0, DriftFarColor); // no thrust this phase nor the next
                Planning.DrawCircle(start + 2f * v0, 2f, DriftFarColor, 12);
            }
            // the planned course's end, drifting on one more phase at its end velocity
            if (o != null && o.EndVelocity.magnitude > Inertia.StillSpeed && (o.Destination - (start + v0)).sqrMagnitude > 4f)
            {
                Dashed(o.Destination, o.EndVelocity, DriftFarColor);
                Planning.DrawCircle(o.Destination + o.EndVelocity, 2f, DriftFarColor, 12);
            }
        }

        /// <summary>
        /// Where a self-steering own ship ends the turn after this one, drifting on from its planned end at its end
        /// velocity (no order: its drift twice). False for escorts and pack followers and for ships that won't move.
        /// </summary>
        internal static bool NextTurnPoint(GalaxyEncounterShip s, Planning.Order o, Vector3 plannedEnd, out Vector3 next)
        {
            next = plannedEnd;
            ulong cap;
            if (!Inertia.On || Squads.IsEscort(s, out cap)) return false;
            Vector3 v = o != null ? o.EndVelocity : Inertia.Velocity(s);
            if (v.magnitude <= Inertia.StillSpeed) return false;
            next = plannedEnd + v;
            return true;
        }

        /// <summary>
        /// Tactical view: the faint line from a ship's planned end to where it drifts the turn after (every own ship
        /// but the selected one, which DriftLine draws). Inside GL.LINES.
        /// </summary>
        internal static void NextTurnLine(GalaxyEncounterShip s, Planning.Order o)
        {
            Vector3 end, facing, next;
            Planning.PlannedEndPose(s, out end, out facing);
            if (!NextTurnPoint(s, o, end, out next)) return;
            Dashed(end, next - end, DriftFarColor);
        }

        /// <summary>Dashed line from 'a' along 'd' (every other tenth).</summary>
        private static void Dashed(Vector3 a, Vector3 d, Color c)
        {
            for (int i = 0; i < 10; i += 2)
                Planning.DrawLine(a + d * (i / 10f), a + d * ((i + 1) / 10f), c);
        }

        /// <summary>Where a moving, self-steering own ship drifts to this phase, when its plan ends elsewhere (for the drift ghost).</summary>
        internal static bool DriftGhost(GalaxyEncounterShip s, Vector3 plannedEnd, out Vector3 drift, out Quaternion rot)
        {
            drift = Vector3.zero;
            rot = Quaternion.identity;
            ulong cap;
            if (!Inertia.On || Squads.IsEscort(s, out cap)) return false;
            Planning.Order o;
            bool has = Planning.Orders.TryGetValue(s, out o);
            Vector3 start = has ? o.Start : s.Position;
            Vector3 v0 = has ? o.StartVelocity : Inertia.Velocity(s);
            if (v0.magnitude <= Inertia.StillSpeed) return false;
            drift = start + v0;
            if ((drift - plannedEnd).sqrMagnitude < 4f) return false; // the plan is the drift: the normal ghost shows it
            rot = Quaternion.LookRotation(Planning.Forward(s), Vector3.up);
            return true;
        }
    }
}
