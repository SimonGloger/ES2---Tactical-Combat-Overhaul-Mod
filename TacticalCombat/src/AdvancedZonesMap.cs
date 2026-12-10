using System;
using System.Collections.Generic;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace TacticalCombat
{
    /// <summary>
    /// Advanced battle screen (before a battle): the centre map no longer shows the vanilla cinematic flight paths
    /// but the deployment zones of the selected tactic card. The zones are drawn with the game's own GUI curves,
    /// as siblings of the map's floor frame, so they lie on the same tilted 3D floor: the occupied flotilla zones
    /// light up, empty ones are faint, plus the reinforcement zone and the enemy's standard line. Each zone's label
    /// gives its front-edge gap to that line. The enemy's card and zones stay unknown.
    /// </summary>
    [HarmonyPatch]
    internal static class AdvancedZonesMap
    {
        private static ConfigEntry<bool> enabled, playerOnLeft;
        private static AdvancedEncounterPlayModalWindow window;

        internal static void Init(ConfigFile config)
        {
            enabled = config.Bind("Deployment", "AdvancedScreenZones", true, "Advanced battle screen: show the selected card's deployment zones instead of the vanilla flight paths.");
            playerOnLeft = config.Bind("Deployment", "AdvancedScreenPlayerOnLeft", true, "Advanced battle screen: your side is drawn on the left of the map, facing right (false: on the right).");
        }

        [HarmonyPostfix, HarmonyPatch(typeof(AdvancedEncounterPlayModalWindow), "OnBeginShow")]
        private static void Shown(AdvancedEncounterPlayModalWindow __instance)
        {
            window = __instance;
            shownKey = int.MinValue;
            HideCurves();
        }

        [HarmonyPostfix, HarmonyPatch(typeof(AdvancedEncounterPlayModalWindow), "OnBeginHide")]
        private static void Hidden(AdvancedEncounterPlayModalWindow __instance)
        {
            if (window == __instance) window = null;
        }

        /// <summary>The vanilla flight paths are rebuilt whenever a card is picked: hide them again.</summary>
        [HarmonyPostfix, HarmonyPatch(typeof(EncounterPlayTrajectoryContainer), "Bind")]
        private static void Bound(EncounterPlayTrajectoryContainer __instance)
        {
            try
            {
                if (enabled.Value && window != null && window.EncounterPlayScreen3D != null && __instance.EncounterPlayScreen3D == window.EncounterPlayScreen3D)
                    __instance.HideAllCurves();
            }
            catch { }
        }

        private static void HideCurves()
        {
            if (!enabled.Value || window == null || window.EncounterPlayScreen3D == null) return;
            try
            {
                var s = window.EncounterPlayScreen3D;
                foreach (var arr in new[] { s.PlayerEncounterPlayContainers, s.EnemyEncounterPlayContainers })
                    if (arr != null)
                        foreach (var c in arr)
                        {
                            var t = c as EncounterPlayTrajectoryContainer;
                            if (t != null) t.HideAllCurves();
                        }
            }
            catch (Exception e) { Plugin.Log.LogWarning("Advanced screen: cannot hide the flight paths: " + e.Message); }
        }

        // ------------------------------------------------------------------ zones on the map's floor (Age GUI)

        private static readonly Color ZoneLine = new Color(1f, 0.6f, 0.2f, 0.95f);
        private static readonly Color EmptyLine = new Color(1f, 0.6f, 0.2f, 0.25f);
        private static readonly Color ReinfLine = new Color(0.55f, 0.8f, 1f, 0.9f);
        private static readonly Color EnemyLine = new Color(1f, 0.35f, 0.3f, 0.55f);
        private static readonly Color LabelColor = new Color(1f, 0.8f, 0.55f, 1f), EmptyLabel = new Color(1f, 0.8f, 0.55f, 0.4f);
        private static readonly System.Text.StringBuilder zonesLog = new System.Text.StringBuilder();
        private static string lastZonesLog;

        private static EncounterPlayScreen3D builtFor;
        private static readonly List<AgePrimitiveCurve> curves = new List<AgePrimitiveCurve>();
        private static readonly List<AgePrimitiveLabel> labels = new List<AgePrimitiveLabel>();
        private static AgePrimitiveLabel labelTemplate;
        private static int shownKey = int.MinValue, shownFrame;
        private static float baseThickness = 2f;

        // floor mapping (local coordinates of the map frame): battlefield 'f' toward the enemy, 'l' to your right
        private static float cx, cy, scale;
        private static bool left;

        private static Vector2 P(float f, float l)
        {
            // facing right on the map, your right is toward the viewer (down); mirrored when your side is on the right
            return left ? new Vector2(cx + f * scale, cy + l * scale) : new Vector2(cx - f * scale, cy - l * scale);
        }

        /// <summary>Every frame (Update) while the Advanced screen is open: rebuild the zones when the card or flotillas change.</summary>
        internal static void Update()
        {
            if (window == null || !enabled.Value) return;
            try { Refresh(); }
            catch (Exception e)
            {
                Plugin.Log.LogWarning("Advanced screen zones: " + e);
                window = null;
            }
        }

        private static void Refresh()
        {
            var screen = window.EncounterPlayScreen3D;
            if (screen == null || screen.Frame == null || screen.AgeTransform == null) return;
            if (builtFor != screen)
            {
                curves.Clear();
                labels.Clear();
                labelTemplate = null;
                builtFor = screen;
                shownKey = int.MinValue;
            }
            var group = window.PlayerEncounterGroup;
            if (group == null || group.Setup == null) return;
            EncounterPlayDefinition play = null;
            try { play = window.SelectedPlayerPlayDefinition; } catch { }
            var baseLayout = DeploymentLayouts.For(DeploymentLayouts.PlayName(play));
            var layout = DeploymentLayouts.Shown(baseLayout); // x the arena factor under Inertia, as the battle places them

            // what is shown: card layout, occupied flotillas, reinforcements, map size
            var setups = group.Setup.FlotillaSetups;
            var reinfSetups = group.Setup.ReinforcementFlotillaSetups;
            int occupied = 0, reinf = 0;
            if (setups != null)
                foreach (var fs in setups)
                    if (fs != null && fs.FlotillaIndex >= 0 && fs.FlotillaIndex < 3 && fs.ShipSetups != null && fs.ShipSetups.Count > 0) occupied |= 1 << fs.FlotillaIndex;
            if (reinfSetups != null)
                foreach (var r in reinfSetups) if (r != null && r.ShipSetups != null && r.ShipSetups.Count > 0) reinf++;
            float W = screen.AgeTransform.Width, H = screen.AgeTransform.Height;
            int key = layout.GetHashCode() * 31 + occupied * 7 + reinf * 131 + Mathf.RoundToInt(W) * 17 + Mathf.RoundToInt(H) * 3 + (playerOnLeft.Value ? 1 : 0);
            if (key == shownKey && Time.frameCount - shownFrame < 60) return;
            shownKey = key;
            shownFrame = Time.frameCount;

            var frameCurve = screen.Frame.GetComponent<AgePrimitiveCurve>();
            if (frameCurve == null) return;
            baseThickness = Mathf.Max(1f, frameCurve.Thickness);
            float xl = screen.FrameAnchor != null ? screen.FrameAnchor.PercentLeft * W * 0.01f : 0f;
            float xr = screen.FrameAnchor != null ? screen.FrameAnchor.PercentRight * W * 0.01f : W;
            if (xr - xl < 10f) { xl = 0f; xr = W; }

            float front = DeploymentLayouts.ShownFront, depth = DeploymentLayouts.Depth, halfW = DeploymentLayouts.Width * 0.5f;
            float spanF = front + 700f + depth, spanL = 800f;
            foreach (var z in layout.Zones)
            {
                spanF = Mathf.Max(spanF, front - z.Advance + depth + 150f);
                spanL = Mathf.Max(spanL, Mathf.Abs(z.Lateral) + halfW + 100f);
            }
            scale = Mathf.Min((xr - xl) / (2f * spanF), H / (2f * spanL));
            cx = (xl + xr) * 0.5f;
            cy = H * 0.5f;
            left = playerOnLeft.Value;

            int ci = 0, li = 0;
            // the enemy's standard line (their real zones are unknown)
            Polyline(screen, ci++, new[] { P(front, -700f), P(front, 700f) }, false, EnemyLine, 1f);
            for (int i = 0; i < 3; i++)
            {
                bool occ = (occupied & (1 << i)) != 0;
                var spec = layout.Zones[2 - i]; // same zone the battle uses for flotilla i (Deployment)
                Polyline(screen, ci++, Corners(spec), true, occ ? ZoneLine : EmptyLine, occ ? 1.6f : 1f);
                float gap = 2f * front - spec.Advance;
                float zoneFront = -(front - spec.Advance);
                Label(screen, li++, P((zoneFront + front) * 0.5f, spec.Lateral), "Zone " + (i + 1) + (occ ? "   gap " + gap.ToString("0") : "  (empty)"), occ ? LabelColor : EmptyLabel);
                if (occ)
                {
                    float share, course;
                    StartingSpeeds.Zone(baseLayout, 2 - i, out share, out course); // as Deployment, flotilla i
                    StartArrow(screen, ref ci, ref li, spec, share, course);
                }
                zonesLog.Append("  zone ").Append(i + 1).Append(occ ? "" : " (empty)").Append(": advance ").Append(spec.Advance.ToString("0")).Append(", lateral ").Append(spec.Lateral.ToString("0"));
            }
            string zl = layout.Name + ":" + zonesLog;
            if (zl != lastZonesLog) { lastZonesLog = zl; Plugin.Log.LogInfo("ADVANCED zones, layout " + zl); }
            zonesLog.Length = 0;
            for (int j = 0; j < reinf; j++)
            {
                var spec = DeploymentLayouts.Shown(DeploymentLayouts.Reinforcement(baseLayout, j));
                Polyline(screen, ci++, Corners(spec), true, ReinfLine, 1.3f);
                float share, course;
                StartingSpeeds.Reinforcement(baseLayout, j, out share, out course);
                StartArrow(screen, ref ci, ref li, spec, share, course);
            }
            for (int i = ci; i < curves.Count; i++) if (curves[i] != null) curves[i].AgeTransform.Visible = false;
            for (int i = li; i < labels.Count; i++) if (labels[i] != null) labels[i].AgeTransform.Visible = false;
        }

        private static Vector2[] Corners(DeploymentLayouts.Spec s)
        {
            float front = DeploymentLayouts.ShownFront, d = DeploymentLayouts.Depth, hw = DeploymentLayouts.Width * 0.5f;
            float a = s.Angle * Mathf.Deg2Rad;
            // zone axes in (forward, right) battlefield coordinates; + angle turns the front toward the right
            Vector2 zf = new Vector2(Mathf.Cos(a), Mathf.Sin(a)), zr = new Vector2(-Mathf.Sin(a), Mathf.Cos(a));
            Vector2 fm = new Vector2(-(front - s.Advance), s.Lateral);
            Vector2[] c = { fm - zr * hw, fm + zr * hw, fm + zr * hw - zf * d, fm - zr * hw - zf * d };
            for (int i = 0; i < 4; i++) c[i] = P(c[i].x, c[i].y);
            return c;
        }

        private static readonly Color StartArrowColor = new Color(1f, 0.85f, 0.4f, 0.9f);

        /// <summary>
        /// Inertia: beside the zone (middle of its right edge, as in deployment) an arrow of fixed length along the
        /// flotilla's starting course, or a dot when it starts still, with the starting speed in R next to it.
        /// </summary>
        private static void StartArrow(EncounterPlayScreen3D screen, ref int ci, ref int li, DeploymentLayouts.Spec s, float share, float course)
        {
            if (!Inertia.On) return;
            share = Mathf.Max(0f, share * StartingSpeeds.Scale);
            float d = DeploymentLayouts.Depth, hw = DeploymentLayouts.Width * 0.5f;
            float a = s.Angle * Mathf.Deg2Rad, c = (s.Angle + course) * Mathf.Deg2Rad;
            Vector2 zf = new Vector2(Mathf.Cos(a), Mathf.Sin(a)), zr = new Vector2(-Mathf.Sin(a), Mathf.Cos(a));
            Vector2 fm = new Vector2(-(DeploymentLayouts.ShownFront - s.Advance), s.Lateral);
            Vector2 b = fm - zf * (d * 0.5f) + zr * (hw + 40f);
            string text = share.ToString("0.0#") + " R";
            if (share <= 0f)
            {
                var dot = new Vector2[8];
                for (int k = 0; k < 8; k++) { float t = k * Mathf.PI / 4f; Vector2 q = b + new Vector2(Mathf.Cos(t), Mathf.Sin(t)) * 10f; dot[k] = P(q.x, q.y); }
                Polyline(screen, ci++, dot, true, StartArrowColor, 2f);
                Label(screen, li++, P(b.x, b.y) + new Vector2(0f, 22f), text, StartArrowColor);
                return;
            }
            Vector2 dir = new Vector2(Mathf.Cos(c), Mathf.Sin(c)), side = new Vector2(-dir.y, dir.x);
            const float len = 120f, head = 30f;
            Vector2 tail = b - dir * (len * 0.5f), tip = b + dir * (len * 0.5f);
            Vector2 h1 = tip - dir * head + side * head * 0.6f, h2 = tip - dir * head - side * head * 0.6f;
            Polyline(screen, ci++, new[] { P(tail.x, tail.y), P(tip.x, tip.y) }, false, StartArrowColor, 1.4f);
            Polyline(screen, ci++, new[] { P(h1.x, h1.y), P(tip.x, tip.y), P(h2.x, h2.y) }, false, StartArrowColor, 1.4f);
            Label(screen, li++, P(b.x, b.y) + new Vector2(0f, 22f), text, StartArrowColor);
        }

        private static Vector2 Centre(DeploymentLayouts.Spec s)
        {
            float a = s.Angle * Mathf.Deg2Rad;
            Vector2 zf = new Vector2(Mathf.Cos(a), Mathf.Sin(a));
            Vector2 c = new Vector2(-(DeploymentLayouts.ShownFront - s.Advance), s.Lateral) - zf * (DeploymentLayouts.Depth * 0.5f);
            return P(c.x, c.y);
        }

        private static void Polyline(EncounterPlayScreen3D screen, int index, Vector2[] pts, bool loop, Color c, float thickness)
        {
            while (curves.Count <= index) curves.Add(null);
            var curve = curves[index];
            if (curve == null)
            {
                var go = UnityEngine.Object.Instantiate(screen.Frame.gameObject);
                go.name = "TacticalZoneCurve" + index;
                go.transform.SetParent(screen.Frame.transform.parent, false);
                foreach (Transform t in go.transform) UnityEngine.Object.Destroy(t.gameObject);
                curve = go.GetComponent<AgePrimitiveCurve>();
                curves[index] = curve;
            }
            curve.AgeTransform.Visible = true;
            curve.ClearPoints();
            foreach (var p in pts) curve.AddPoint(new AgePrimitiveCurve.CurvePoint { Position = p });
            curve.Loop = loop;
            curve.Thickness = baseThickness * thickness;
            curve.TintColor = c;
        }

        private static void Label(EncounterPlayScreen3D screen, int index, Vector2 at, string text, Color c)
        {
            if (labelTemplate == null)
            {
                foreach (var l in screen.GetComponentsInChildren<AgePrimitiveLabel>(true))
                    if (l != null && !l.name.StartsWith("TacticalZone")) { labelTemplate = l; break; }
                if (labelTemplate == null) return;
            }
            while (labels.Count <= index) labels.Add(null);
            var label = labels[index];
            if (label == null)
            {
                var go = UnityEngine.Object.Instantiate(labelTemplate.gameObject);
                go.name = "TacticalZoneLabel" + index;
                go.transform.SetParent(screen.Frame.transform.parent, false);
                foreach (Transform t in go.transform) UnityEngine.Object.Destroy(t.gameObject);
                label = go.GetComponent<AgePrimitiveLabel>();
                var lt = label.AgeTransform;
                lt.AttachTop = lt.AttachBottom = lt.AttachLeft = lt.AttachRight = false;
                label.DisableAutoLocalize = true;
                label.WordWrap = false;
                label.AutoTruncate = false;
                label.AdjustWidthToContent = false;
                label.AdjustHeightToContent = false;
                label.Alignement = AgeTextAnchor.MiddleCenter;
                labels[index] = label;
            }
            var t2 = label.AgeTransform;
            t2.Visible = true;
            t2.Width = 220f;
            t2.Height = 30f;
            t2.X = at.x - 110f;
            t2.Y = at.y - 15f;
            if (t2.PivotMode != AgePivotMode.CENTER) t2.PivotMode = AgePivotMode.CENTER;
            if (!t2.LocalMatrix) t2.LocalMatrix = true;
            if (Mathf.Abs(t2.UniformScale - 0.75f) > 0.001f) t2.UniformScale = 0.75f;
            label.Text = text;
            label.TintColor = c;
        }

    }
}
