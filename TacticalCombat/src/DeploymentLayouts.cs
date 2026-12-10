using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using BepInEx;
using BepInEx.Configuration;
using UnityEngine;

namespace TacticalCombat
{
    /// <summary>
    /// Deployment layouts per tactic card: three flotilla zones (F1 right, F2 centre, F3 left, as seen facing the
    /// enemy) and the edge reinforcements arrive on. Each card only sets its own side's zones.
    /// The table lives in BepInEx/config/TacticalCombat.DeploymentZones.txt (written with the defaults if missing,
    /// re-read whenever the file changes), so it can be tuned by hand without a rebuild.
    /// </summary>
    internal static class DeploymentLayouts
    {
        internal enum Edge { Back, Left, Right, Flanks }

        internal struct Spec
        {
            public float Advance;  // front edge toward the enemy (+) or back (-) from the standard line
            public float Lateral;  // zone centre sideways: + right, - left (facing the enemy)
            public float Angle;    // + turns the zone's front toward the right
            // Inertia only, optional (Advance Lateral Angle Speed Course): starting speed (share of R) and course (degrees, + right)
            public float Speed, Course;
            public bool HasStart;
            public Spec(float a, float l, float g) { Advance = a; Lateral = l; Angle = g; Speed = 0f; Course = 0f; HasStart = false; }
        }

        internal class Layout
        {
            public string Name;
            public readonly Spec[] Zones = new Spec[3]; // index = flotilla index: 0 F1 (right), 1 F2 (centre), 2 F3 (left)
            public Edge Reinforcements = Edge.Back;
        }

        /// <summary>A zone in the world: a rectangle with its front edge toward the enemy.</summary>
        internal struct Area
        {
            public Vector3 Center, Forward, Right;
            public float HalfWidth, HalfDepth;

            public Vector3 Clamp(Vector3 p)
            {
                Vector3 d = p - Center;
                float f = Mathf.Clamp(Vector3.Dot(d, Forward), -HalfDepth, HalfDepth);
                float r = Mathf.Clamp(Vector3.Dot(d, Right), -HalfWidth, HalfWidth);
                Vector3 q = Center + Forward * f + Right * r;
                q.y = p.y;
                return q;
            }

            public Vector3 Corner(float sf, float sr) { return Center + Forward * (HalfDepth * sf) + Right * (HalfWidth * sr); }
        }

        private static ConfigEntry<float> front, width, depth, reinforcementGap;
        private static readonly Dictionary<string, Layout> layouts = new Dictionary<string, Layout>();
        private static DateTime loadedStamp = DateTime.MinValue;
        private static float nextCheck;
        internal static readonly Layout Standard = MakeStandard();

        internal static float Front { get { return front.Value; } }
        internal static float Width { get { return width.Value; } }
        internal static float Depth { get { return depth.Value; } }

        // ---- what the tactics screens show: distances as the battle uses them (Place), x the arena factor under
        // Inertia; zone width and depth stay (as in Place). The standard front and every Advance / Lateral are scaled.

        /// <summary>The standard front distance as the battle uses it (x InertiaArenaScale under Inertia).</summary>
        internal static float ShownFront { get { return Front * Inertia.Arena; } }

        /// <summary>A zone with its Advance and Lateral as the battle uses them.</summary>
        internal static Spec Shown(Spec s)
        {
            float k = Inertia.Arena;
            s.Advance *= k;
            s.Lateral *= k;
            return s;
        }

        private static readonly Dictionary<Layout, Layout> shown = new Dictionary<Layout, Layout>();
        private static float shownK = 1f;

        /// <summary>
        /// A layout with its zones as the battle uses them. The same layout in gives the same copy out (the screens
        /// redraw when the reference changes); it is the layout itself in Classic. Reinforcement zones: take them from
        /// the original layout and pass them through Shown(Spec).
        /// </summary>
        internal static Layout Shown(Layout l)
        {
            float k = Inertia.Arena;
            if (l == null || Mathf.Approximately(k, 1f)) return l;
            if (!Mathf.Approximately(k, shownK)) { shown.Clear(); shownK = k; }
            Layout c;
            if (shown.TryGetValue(l, out c)) return c;
            c = new Layout { Name = l.Name, Reinforcements = l.Reinforcements };
            for (int i = 0; i < l.Zones.Length; i++) c.Zones[i] = Shown(l.Zones[i]);
            shown[l] = c;
            return c;
        }

        private static string FilePath { get { return Path.Combine(Paths.ConfigPath, "TacticalCombat.DeploymentZones.txt"); } }

        internal static void Init(ConfigFile config)
        {
            front = config.Bind("Deployment", "StandardFrontDistance", 500f, "Distance from the battlefield centre to a zone's front edge at Advance 0 (front edges 1000 apart).");
            width = config.Bind("Deployment", "ZoneWidth", 375f, "Width of every flotilla deployment zone (was 250; widened for fleets of up to ~70 command points).");
            depth = config.Bind("Deployment", "ZoneDepth", 325f, "Depth of every flotilla deployment zone, from its front edge back, away from the centre line (was 200).");
            reinforcementGap = config.Bind("Deployment", "ReinforcementGap", 300f, "Gap between the outermost flotilla zone and a reinforcement zone.");
        }

        private static Layout MakeStandard()
        {
            var l = new Layout { Name = "Standard" };
            l.Zones[0] = new Spec(0f, 625f, 0f);
            l.Zones[1] = new Spec(0f, 0f, 0f);
            l.Zones[2] = new Spec(0f, -625f, 0f);
            return l;
        }

        /// <summary>The layout of a card (by its internal name), or the standard one.</summary>
        internal static Layout For(string playName)
        {
            Refresh();
            Layout l;
            if (!string.IsNullOrEmpty(playName) && layouts.TryGetValue(playName, out l)) return l;
            return Standard;
        }

        internal static string PlayName(EncounterPlayDefinition play)
        {
            try { return play != null ? play.Name.ToString() : null; } catch { return null; }
        }

        /// <summary>Card title as shown in the game (localized), or the internal name.</summary>
        internal static string PlayTitle(EncounterPlayDefinition play)
        {
            string n = PlayName(play);
            if (n == null) return "No card";
            try
            {
                string t = Gui.Localize("%" + n + "Title");
                if (!string.IsNullOrEmpty(t) && !t.StartsWith("%")) return t;
            }
            catch { }
            return n;
        }

        /// <summary>World area of a zone; 'centre' is the battlefield centre, 'forward' the side's direction toward the enemy.</summary>
        internal static Area Place(Vector3 centre, Vector3 forward, Spec s)
        {
            forward.y = 0f;
            forward = forward.sqrMagnitude > 1e-6f ? forward.normalized : Vector3.forward;
            Vector3 right = Vector3.Cross(Vector3.up, forward);
            float k = Inertia.Arena; // Inertia: distances x the arena factor (zone size stays)
            Vector3 frontMid = centre - forward * ((Front - s.Advance) * k) + right * (s.Lateral * k);
            Vector3 zf = Quaternion.AngleAxis(s.Angle, Vector3.up) * forward;
            Vector3 zr = Vector3.Cross(Vector3.up, zf);
            return new Area { Center = frontMid - zf * (Depth * 0.5f), Forward = zf, Right = zr, HalfWidth = Width * 0.5f, HalfDepth = Depth * 0.5f };
        }

        /// <summary>
        /// Zone for the n-th reinforcement flotilla: on the card's entry edge, outside the three flotilla zones
        /// (never on the enemy's side).
        /// </summary>
        internal static Spec Reinforcement(Layout l, int n)
        {
            float minAdv = float.MaxValue, minLat = float.MaxValue, maxLat = float.MinValue, advLeft = 0f, advRight = 0f;
            foreach (var z in l.Zones)
            {
                minAdv = Mathf.Min(minAdv, z.Advance);
                if (z.Lateral < minLat) { minLat = z.Lateral; advLeft = z.Advance; }
                if (z.Lateral > maxLat) { maxLat = z.Lateral; advRight = z.Advance; }
            }
            float step = Width + reinforcementGap.Value;
            Edge e = l.Reinforcements;
            if (e == Edge.Flanks) e = n % 2 == 0 ? Edge.Left : Edge.Right;
            int k = e == Edge.Flanks || l.Reinforcements == Edge.Flanks ? n / 2 : n; // how many already on this edge
            switch (e)
            {
                case Edge.Left: return new Spec(advLeft, minLat - step * (k + 1), 0f);
                case Edge.Right: return new Spec(advRight, maxLat + step * (k + 1), 0f);
                default:
                    // behind the rearmost zone, further ones side by side
                    float lat = k == 0 ? 0f : (k % 2 == 1 ? 1f : -1f) * step * ((k + 1) / 2);
                    return new Spec(minAdv - Depth - reinforcementGap.Value, lat, 0f);
            }
        }

        // ------------------------------------------------------------------ table file

        private static void Refresh()
        {
            if (Time.realtimeSinceStartup < nextCheck && layouts.Count > 0) return;
            nextCheck = Time.realtimeSinceStartup + 2f;
            try
            {
                string path = FilePath;
                if (!File.Exists(path)) WriteDefaults(path);
                DateTime stamp = File.GetLastWriteTime(path);
                if (stamp == loadedStamp && layouts.Count > 0) return;
                loadedStamp = stamp;
                Load(File.ReadAllLines(path));
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning("Deployment zones file: " + e.Message + "; using the built-in table");
                if (layouts.Count == 0) Load(DeploymentLayoutDefaults.Lines);
            }
        }

        private static void WriteDefaults(string path)
        {
            var sb = new StringBuilder();
            sb.AppendLine("# Deployment zones per tactic card (Tactical Combat mod).");
            sb.AppendLine("# One line per card:  CardName | F1 | F2 | F3 | Reinforcements");
            sb.AppendLine("#   each zone = Advance Lateral Angle");
            sb.AppendLine("#   Advance: front edge toward the enemy (+) or back (-) from the standard line (front edges 1000 apart)");
            sb.AppendLine("#   Lateral: zone centre sideways, + right, - left, as seen facing the enemy. Zone 1 is used by flotilla 3, zone 3 by flotilla 1 (flotilla 1 deploys left, flotilla 3 right).");
            sb.AppendLine("#   Angle:   degrees, + turns the zone's front toward your right");
            sb.AppendLine("#   optional, Inertia movement only: Speed (share of R, 0..1) and Course (degrees off the zone's facing, + right) after the angle;");
            sb.AppendLine("#   without them the built-in starting-speed table is used (StartingSpeeds.md)");
            sb.AppendLine("#   Reinforcements: Back, Left, Right or Flanks");
            sb.AppendLine("# Zone size and the standard distance are in TacticalCombat config, [Deployment].");
            sb.AppendLine("# Cards not listed use the standard layout:  0 550 0 | 0 0 0 | 0 -550 0 | Back");
            sb.AppendLine("# Edits are picked up within a few seconds, also while the game runs.");
            foreach (var l in DeploymentLayoutDefaults.Lines) sb.AppendLine(l);
            File.WriteAllText(path, sb.ToString());
            Plugin.Log.LogInfo("Deployment zones: wrote the default table to " + path);
        }

        private static void Load(IEnumerable<string> lines)
        {
            layouts.Clear();
            int n = 0, bad = 0;
            foreach (var raw in lines)
            {
                string line = raw;
                int hash = line.IndexOf('#');
                if (hash >= 0) line = line.Substring(0, hash);
                line = line.Trim();
                if (line.Length == 0) continue;
                var parts = line.Split('|');
                Layout l;
                if (parts.Length < 4 || !TryParse(parts, out l)) { bad++; Plugin.Log.LogWarning("Deployment zones: cannot read line: " + raw); continue; }
                layouts[l.Name] = l;
                n++;
            }
            Plugin.Log.LogInfo("Deployment zones: " + n + " card layouts loaded" + (bad > 0 ? ", " + bad + " line(s) skipped" : ""));
        }

        private static bool TryParse(string[] parts, out Layout l)
        {
            l = new Layout { Name = parts[0].Trim() };
            if (l.Name.Length == 0) return false;
            for (int i = 0; i < 3; i++)
            {
                var v = parts[i + 1].Trim().Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
                if (v.Length < 2) return false;
                float a, lat, g = 0f;
                if (!float.TryParse(v[0], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out a)) return false;
                if (!float.TryParse(v[1], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out lat)) return false;
                if (v.Length > 2) float.TryParse(v[2], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out g);
                l.Zones[i] = new Spec(a, lat, g);
                float sp, co = 0f;
                if (v.Length > 3 && float.TryParse(v[3], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out sp))
                {
                    if (v.Length > 4) float.TryParse(v[4], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out co);
                    l.Zones[i].Speed = sp;
                    l.Zones[i].Course = co;
                    l.Zones[i].HasStart = true;
                }
            }
            if (parts.Length > 4)
            {
                string e = parts[4].Trim();
                try { l.Reinforcements = (Edge)Enum.Parse(typeof(Edge), e, true); }
                catch { Plugin.Log.LogWarning("Deployment zones: unknown reinforcement edge '" + e + "' for " + l.Name + " (Back used)"); }
            }
            return true;
        }
    }
}
