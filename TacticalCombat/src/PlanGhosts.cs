using System.Collections.Generic;
using System.Reflection;
using Amplitude.Unity.Graphics;
using BepInEx.Configuration;
using UnityEngine;

namespace TacticalCombat
{
    /// <summary>
    /// While planning: every own ship whose planned end pose differs from where it is now gets its
    /// tactical-overview (scan view) hull-role icon drawn at that pose, at 0.75x, turned to the planned facing.
    /// The shape is read from the icon the game put on the ship's hull (GalaxyModuleHull.scanViewIcon: one
    /// PolyLineRenderer per stroke, each a list of 2D points) and drawn by the mod as thin quads (the game's own
    /// renderer did not show copies of the icon).
    /// </summary>
    internal static class PlanGhosts
    {
        private static ConfigEntry<float> scale;
        private static readonly FieldInfo IconField = typeof(GalaxyModuleHull).GetField("scanViewIcon", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly FieldInfo DefinedCountField = typeof(GenericPolyLineRenderer<Vector2>).GetField("definedPointCount", BindingFlags.Instance | BindingFlags.NonPublic);

        /// <summary>Icon strokes in the ship's frame (x right, z forward), centred on the icon, already scaled.</summary>
        private class Shape
        {
            public readonly List<Vector3[]> Strokes = new List<Vector3[]>();
            public float Width, Extent;
        }

        private static readonly Dictionary<ulong, Shape> shapes = new Dictionary<ulong, Shape>();
        private static readonly HashSet<ulong> failed = new HashSet<ulong>();
        private static readonly HashSet<ulong> shown = new HashSet<ulong>();

        private struct Pose { public Shape Shape; public Vector3 Pos; public Quaternion Rot; public Color Color; }
        private static readonly List<Pose> poses = new List<Pose>();

        /// <summary>Confirmed headings: a green check at the corner of the ship's end-of-turn icon (centre, icon size, stroke width).</summary>
        private struct Check { public Vector3 Pos; public float Size, Width; }
        private static readonly List<Check> checks = new List<Check>();
        private static readonly Color CheckColor = new Color(0.35f, 1f, 0.45f, 0.95f);

        private static readonly Color GhostColor = new Color(1f, 1f, 1f, 0.85f);
        private static readonly Color DriftGhostColor = new Color(0.75f, 0.85f, 1f, 0.35f); // Inertia: where the ship drifts without thrust
        private static readonly Color NextGhostColor = new Color(0.75f, 0.85f, 1f, 0.22f);  // Inertia: the turn after, drifting on
        private static readonly Color NextGhostSelectedColor = new Color(0.75f, 0.85f, 1f, 0.38f);

        internal static void Init(ConfigFile config)
        {
            scale = config.Bind("Planning", "PlannedIconScale", 1.875f, "Size of the hull-role icon drawn at a ship's planned end pose, relative to its tactical-overview icon.");
            if (IconField == null) Plugin.Log.LogWarning("PlanGhosts: GalaxyModuleHull.scanViewIcon not found; planned poses keep the plain marker");
        }

        /// <summary>Called every frame from Planning.Update: which ships get a ghost, and where.</summary>
        internal static void Update()
        {
            shown.Clear();
            poses.Clear();
            checks.Clear();
            if (!Planning.IsActive || Deployment.Active) return;
            bool nextTurn = Inertia.On && Planning.InScanView(); // Inertia, tactical view: a second ghost one turn further
            foreach (var s in Planning.OwnShips())
            {
                ulong guid = s.EncounterShip.EncounterEntityGUID;
                Vector3 pos, facing;
                Planning.PlannedEndPose(s, out pos, out facing);
                float turn = Vector3.Angle(Planning.Forward(s), facing);
                bool still = (pos - s.Position).sqrMagnitude < 1f && turn < 2f;
                var shape = ShapeOf(s, guid);
                Planning.Order o;
                if (Planning.Orders.TryGetValue(s, out o) && o != null && o.Confirmed)
                {
                    // at the ghost; a ship that stays put has none, so the check sits on its own (smaller) icon
                    float size = shape != null ? shape.Extent : 12f * scale.Value, width = shape != null ? shape.Width : 0.6f;
                    if (still) { size /= Mathf.Max(0.1f, scale.Value); width = Mathf.Max(0.3f, width / Mathf.Max(0.1f, scale.Value)); }
                    checks.Add(new Check { Pos = still ? s.Position : pos, Size = size, Width = width });
                }
                if (shape != null && Inertia.On)
                {
                    Vector3 drift;
                    Quaternion driftRot;
                    if (InertiaHud.DriftGhost(s, pos, out drift, out driftRot))
                        poses.Add(new Pose { Shape = shape, Pos = drift, Rot = driftRot, Color = DriftGhostColor });
                }
                if (shape != null && nextTurn)
                {
                    // the turn after: from the end of this turn's order, drifting on at its end velocity, same heading.
                    // Escorts and pack followers: their leader's ghost stands for the group.
                    Vector3 next;
                    if (InertiaHud.NextTurnPoint(s, o, pos, out next))
                        poses.Add(new Pose { Shape = shape, Pos = next, Rot = Quaternion.LookRotation(facing, Vector3.up),
                                             Color = Planning.IsSelected(s) ? NextGhostSelectedColor : NextGhostColor });
                }
                if (still) continue; // not moving: no ghost
                if (shape == null) continue;
                shown.Add(guid);
                poses.Add(new Pose { Shape = shape, Pos = pos, Rot = Quaternion.LookRotation(facing, Vector3.up), Color = GhostColor });
            }
        }

        /// <summary>True when the ship has a ghost icon this frame (Planning then skips its plain marker and arrow).</summary>
        internal static bool Shows(GalaxyEncounterShip s)
        {
            return s != null && s.EncounterShip != null && shown.Contains(s.EncounterShip.EncounterEntityGUID);
        }

        /// <summary>Draw every ghost (call inside GL.QUADS).</summary>
        internal static void Draw()
        {
            DrawChecks();
            foreach (var p in poses)
            {
                float hw = p.Shape.Width * 0.5f;
                foreach (var stroke in p.Shape.Strokes)
                    for (int i = 0; i + 1 < stroke.Length; i++)
                    {
                        Vector3 a = p.Pos + p.Rot * stroke[i], b = p.Pos + p.Rot * stroke[i + 1];
                        Vector3 d = b - a;
                        d.y = 0f;
                        if (d.sqrMagnitude < 1e-6f) continue;
                        Vector3 n = Vector3.Cross(Vector3.up, d.normalized) * hw;
                        GL.Color(p.Color);
                        GL.Vertex(a - n); GL.Vertex(a + n); GL.Vertex(b + n); GL.Vertex(b - n);
                    }
            }
        }

        /// <summary>
        /// The green checks, at the icon's top-right corner as the camera sees it (the ground plane turned to the
        /// camera: right along the screen, "up" away from the camera).
        /// </summary>
        private static void DrawChecks()
        {
            if (checks.Count == 0) return;
            Camera cam = Camera.current != null ? Camera.current : Planning.ArenaCamera();
            if (cam == null) return;
            Vector3 fwd = cam.transform.forward;
            fwd.y = 0f;
            if (fwd.sqrMagnitude < 1e-4f) fwd = cam.transform.up; // looking straight down
            fwd.y = 0f;
            fwd.Normalize();
            Vector3 right = Vector3.Cross(Vector3.up, fwd);
            foreach (var c in checks)
            {
                float h = c.Size * 0.5f, k = c.Size * 0.32f, hw = c.Width * 0.9f;
                Vector3 corner = c.Pos + right * h + fwd * h;
                Vector3 a = corner + right * (-0.5f * k) + fwd * (0.05f * k);
                Vector3 b = corner + right * (-0.15f * k) + fwd * (-0.35f * k);
                Vector3 d = corner + right * (0.5f * k) + fwd * (0.45f * k);
                Quad(a, b, hw, CheckColor);
                Quad(b, d, hw, CheckColor);
            }
        }

        private static void Quad(Vector3 a, Vector3 b, float hw, Color color)
        {
            Vector3 d = b - a;
            d.y = 0f;
            if (d.sqrMagnitude < 1e-6f) return;
            Vector3 n = Vector3.Cross(Vector3.up, d.normalized) * hw;
            GL.Color(color);
            GL.Vertex(a - n); GL.Vertex(a + n); GL.Vertex(b + n); GL.Vertex(b - n);
        }

        /// <summary>Bounding-box area of a stroke on the ground plane, plus a share of its length (a straight stroke has no area).</summary>
        private static float Area(Vector3[] st)
        {
            float x0 = float.MaxValue, x1 = float.MinValue, z0 = float.MaxValue, z1 = float.MinValue;
            foreach (var v in st) { x0 = Mathf.Min(x0, v.x); x1 = Mathf.Max(x1, v.x); z0 = Mathf.Min(z0, v.z); z1 = Mathf.Max(z1, v.z); }
            float w = x1 - x0, h = z1 - z0;
            return w * h + 0.01f * (w + h);
        }

        /// <summary>True when all strokes together are a line (one side under a fifth of the other).</summary>
        private static bool Flat(List<Vector3[]> strokes)
        {
            float x0 = float.MaxValue, x1 = float.MinValue, z0 = float.MaxValue, z1 = float.MinValue;
            foreach (var st in strokes) foreach (var v in st) { x0 = Mathf.Min(x0, v.x); x1 = Mathf.Max(x1, v.x); z0 = Mathf.Min(z0, v.z); z1 = Mathf.Max(z1, v.z); }
            float w = x1 - x0, h = z1 - z0;
            return Mathf.Min(w, h) < 0.2f * Mathf.Max(w, h);
        }

        private static Shape ShapeOf(GalaxyEncounterShip s, ulong guid)
        {
            Shape shape;
            if (shapes.TryGetValue(guid, out shape)) return shape;
            if (failed.Contains(guid) || IconField == null) return null;
            var log = new System.Text.StringBuilder();
            try
            {
                var hulls = s.AvailableHulls;
                var hull = hulls != null && hulls.Length > 0 ? hulls[0] : null;
                var icon = hull != null ? IconField.GetValue(hull) as GameObject : null;
                if (icon == null) { failed.Add(guid); return null; }
                Transform ht = hull.transform;
                Quaternion inv = Quaternion.Inverse(Quaternion.LookRotation(Planning.Forward(s), Vector3.up));
                var raw = new List<Vector3[]>();
                log.Append(Phase0Logging.Stamp()).Append(" GHOST icon ").Append(icon.name).Append(" for ship ").Append(guid);
                foreach (var r in icon.GetComponentsInChildren<PolyLineRenderer>(true))
                {
                    var pl = r.PolylineRenderer;
                    var pts = pl != null ? pl.Points : null;
                    if (pts == null || pts.Length < 2) continue;
                    int n = pts.Length;
                    if (DefinedCountField != null)
                    {
                        int defined = (int)DefinedCountField.GetValue(pl);
                        if (defined >= 2 && defined <= n) n = defined;
                    }
                    // a flat icon is drawn either in its transform's XY plane or in XZ. Both readings are flattened
                    // onto the ground; the one that keeps the shape (larger area) wins. The orientation test alone
                    // picked the edge-on reading for the carrier icon, which then showed as a thin line.
                    Vector2 sc = pl.DataScale, off = pl.DataOffset;
                    var sxy = new Vector3[n];
                    var sxz = new Vector3[n];
                    for (int i = 0; i < n; i++)
                    {
                        Vector2 q = new Vector2(pts[i].x * sc.x + off.x, pts[i].y * sc.y + off.y);
                        Vector3 a = inv * (r.transform.TransformPoint(new Vector3(q.x, q.y, 0f)) - s.Position);
                        Vector3 b = inv * (r.transform.TransformPoint(new Vector3(q.x, 0f, q.y)) - s.Position);
                        a.y = 0f; b.y = 0f;
                        sxy[i] = a; sxz[i] = b;
                    }
                    bool xy = Area(sxy) > Area(sxz);
                    var stroke = xy ? sxy : sxz;
                    raw.Add(stroke);
                    log.Append("\n  ").Append(r.name).Append(" points ").Append(n).Append('/').Append(pts.Length)
                       .Append(xy ? " XY" : " XZ").Append(" scale ").Append(sc.ToString("F2")).Append(" offset ").Append(off.ToString("F2"))
                       .Append(" thickness ").Append(pl.Thickness.ToString("F2")).Append(" first ").Append(pts[0].ToString("F2"))
                       .Append(" lossy ").Append(r.transform.lossyScale.ToString("F2"));
                }
                if (raw.Count == 0) { failed.Add(guid); Plugin.Log.LogInfo(log.Append(" -> no strokes").ToString()); return null; }
                if (Flat(raw))
                {
                    // both plane readings lie on a line (the carrier icon): use the icon's own 2D points, x right, y forward
                    raw.Clear();
                    foreach (var r in icon.GetComponentsInChildren<PolyLineRenderer>(true))
                    {
                        var pl = r.PolylineRenderer;
                        var pts = pl != null ? pl.Points : null;
                        if (pts == null || pts.Length < 2) continue;
                        int n = pts.Length;
                        if (DefinedCountField != null)
                        {
                            int defined = (int)DefinedCountField.GetValue(pl);
                            if (defined >= 2 && defined <= n) n = defined;
                        }
                        Vector2 sc = pl.DataScale;
                        var stroke = new Vector3[n];
                        for (int i = 0; i < n; i++) stroke[i] = new Vector3(pts[i].x * sc.x, 0f, pts[i].y * sc.y);
                        raw.Add(stroke);
                        log.Append("\n  flat on the ground: raw 2D points");
                        for (int i = 0; i < n; i++) log.Append(' ').Append(pts[i].ToString("F1"));
                        log.Append(" rotation ").Append(r.transform.rotation.eulerAngles.ToString("F0"));
                    }
                    if (raw.Count == 0 || Flat(raw)) { failed.Add(guid); Plugin.Log.LogInfo(log.Append(" -> still a line: plain marker").ToString()); return null; }
                }
                // centre on the icon, scale
                Vector3 min = new Vector3(float.MaxValue, 0f, float.MaxValue), max = new Vector3(float.MinValue, 0f, float.MinValue);
                foreach (var st in raw) foreach (var v in st) { min = Vector3.Min(min, v); max = Vector3.Max(max, v); }
                Vector3 c = (min + max) * 0.5f;
                c.y = 0f;
                float k = scale.Value;
                shape = new Shape();
                foreach (var st in raw)
                {
                    var o = new Vector3[st.Length];
                    for (int i = 0; i < st.Length; i++) o[i] = (st[i] - c) * k;
                    shape.Strokes.Add(o);
                }
                float extent = Mathf.Max(max.x - min.x, max.z - min.z) * k;
                shape.Width = Mathf.Clamp(extent * 0.035f, 0.3f, 3f);
                shape.Extent = extent;
                log.Append("\n  extent ").Append(extent.ToString("F1")).Append(" centre offset ").Append(c.ToString("F1"));
                Plugin.Log.LogInfo(log.ToString());
                shapes[guid] = shape;
                return shape;
            }
            catch (System.Exception e)
            {
                failed.Add(guid);
                Plugin.Log.LogWarning("PlanGhosts: no icon for ship " + guid + ": " + e);
                return null;
            }
        }

        internal static void Clear()
        {
            shapes.Clear();
            failed.Clear();
            shown.Clear();
            poses.Clear();
        }
    }
}
