using System.Collections.Generic;
using BepInEx.Configuration;
using UnityEngine;

namespace TacticalCombat
{
    /// <summary>
    /// Minimum distances between ships ("envelopes"), applied to deployment, move orders and the enemy AI's moves.
    /// A pair must stay apart by the envelope of the smaller ship: small 50, medium 70, large 90 (huge 110).
    /// So small-small 50, small-medium 50, small-large 50, medium-medium 70, medium-large 70, large-large 90.
    /// A capital and its escorts (and escorts of the same capital) are exempt from each other.
    /// Only end-of-move positions are checked; paths may cross. Envelopes are spheres (3D distance).
    /// </summary>
    internal static class Spacing
    {
        private static readonly ConfigEntry<float>[] envelope = new ConfigEntry<float>[4];

        internal static void Init(ConfigFile config)
        {
            string[] names = { "Small", "Medium", "Large", "Huge" };
            float[] defaults = { 50f, 70f, 90f, 110f };
            for (int i = 0; i < 4; i++)
                envelope[i] = config.Bind("Spacing", "Envelope" + names[i], defaults[i],
                    "Minimum distance between a " + names[i].ToLower() + " ship and any ship at least as big.");
        }

        /// <summary>Envelope radius of a size class (0 small .. 3 huge).</summary>
        internal static float EnvelopeOf(int sizeClass) { return envelope[Mathf.Clamp(sizeClass, 0, 3)].Value; }

        /// <summary>The ship's own envelope (applies against ships of its size or bigger).</summary>
        internal static float OwnEnvelope(GalaxyEncounterShip s)
        {
            return envelope[Mathf.Clamp(Planning.SizeClass(s), 0, 3)].Value;
        }

        internal static float MinDistance(GalaxyEncounterShip a, GalaxyEncounterShip b)
        {
            int c = Mathf.Min(Planning.SizeClass(a), Planning.SizeClass(b));
            return envelope[Mathf.Clamp(c, 0, 3)].Value;
        }

        internal static bool Exempt(GalaxyEncounterShip a, GalaxyEncounterShip b)
        {
            ulong ca, cb;
            ulong ga = a.EncounterShip.EncounterEntityGUID, gb = b.EncounterShip.EncounterEntityGUID;
            bool ea = Squads.IsEscort(a, out ca), eb = Squads.IsEscort(b, out cb);
            if (ea && ca == gb) return true;
            if (eb && cb == ga) return true;
            if (ea && eb && ca == cb) return true;
            return false;
        }

        internal struct Obstacle
        {
            public GalaxyEncounterShip Ship;
            public Vector3 Position;
        }

        private static float Flat(Vector3 a, Vector3 b) { return Vector3.Distance(a, b); } // spheres: real 3D distance

        /// <summary>True when 'ship' at 'p' keeps every envelope against the obstacles.</summary>
        internal static bool IsClear(GalaxyEncounterShip ship, Vector3 p, List<Obstacle> others, out GalaxyEncounterShip blocker)
        {
            blocker = null;
            foreach (var o in others)
            {
                if (o.Ship == ship || Exempt(ship, o.Ship)) continue;
                if (Flat(p, o.Position) < MinDistance(ship, o.Ship) - 0.01f) { blocker = o.Ship; return false; }
            }
            return true;
        }

        /// <summary>
        /// Push 'p' out of every envelope it violates, then let 'constrain' pull it back into the allowed area
        /// (zone, movement wedge). Repeats a few times; returns false if no clear spot was found.
        /// </summary>
        internal static bool Resolve(GalaxyEncounterShip ship, ref Vector3 p, List<Obstacle> others, System.Func<Vector3, Vector3> constrain)
        {
            for (int iter = 0; iter < 12; iter++)
            {
                bool moved = false;
                foreach (var o in others)
                {
                    if (o.Ship == ship || Exempt(ship, o.Ship)) continue;
                    float min = MinDistance(ship, o.Ship);
                    Vector3 d = p - o.Position;
                    float dist = d.magnitude;
                    if (dist >= min - 0.01f) continue;
                    if (dist < 0.01f) d = Vector3.right; else d /= dist;
                    p = o.Position + d * (min + 0.5f); // out of the sphere along the line between them
                    moved = true;
                }
                if (constrain != null) p = constrain(p);
                GalaxyEncounterShip blocker;
                if (IsClear(ship, p, others, out blocker)) return true;
                if (!moved) break;
            }
            GalaxyEncounterShip b;
            return IsClear(ship, p, others, out b);
        }

        // ---- envelope rings around other ships while a ship is being placed or moved

        private static readonly Color RingColor = new Color(1f, 1f, 1f, 0.12f);
        private static readonly Color RingBlockedColor = new Color(1f, 0.3f, 0.2f, 0.45f);

        internal static void DrawRings(GalaxyEncounterShip ship, Vector3 at, List<Obstacle> others)
        {
            foreach (var o in others)
            {
                if (o.Ship == ship || Exempt(ship, o.Ship)) continue;
                float min = MinDistance(ship, o.Ship);
                bool blocked = Flat(at, o.Position) < min - 0.01f;
                if (Flat(at, o.Position) > min * 3f && !blocked) continue; // only nearby ones
                Color c = blocked ? RingBlockedColor : RingColor;
                // the sphere: its level great circle, two upright ones (faint), and its cross-section at the planned height
                Planning.DrawCircle(o.Position, min, c, 40);
                Color faint = new Color(c.r, c.g, c.b, c.a * 0.5f);
                PlaneCircle(o.Position, Vector3.right, Vector3.up, min, faint);
                PlaneCircle(o.Position, Vector3.forward, Vector3.up, min, faint);
                float dy = at.y - o.Position.y;
                if (Mathf.Abs(dy) > 1f && Mathf.Abs(dy) < min)
                    Planning.DrawCircle(new Vector3(o.Position.x, at.y, o.Position.z), Mathf.Sqrt(min * min - dy * dy), c, 40);
            }
        }

        /// <summary>Circle in the plane spanned by u and v (GL.LINES).</summary>
        internal static void PlaneCircle(Vector3 c, Vector3 u, Vector3 v, float r, Color color)
        {
            const int n = 40;
            Vector3 prev = c + u * r;
            for (int i = 1; i <= n; i++)
            {
                float a = 2f * Mathf.PI * i / n;
                Vector3 q = c + (u * Mathf.Cos(a) + v * Mathf.Sin(a)) * r;
                Planning.DrawLine(prev, q, color);
                prev = q;
            }
        }
    }
}
