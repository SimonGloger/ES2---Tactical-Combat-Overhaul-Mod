using System.Collections.Generic;
using UnityEngine;

namespace TacticalCombat
{
    /// <summary>
    /// Heading box above the battle clock while a ship is selected during planning. One row of sliders side by side:
    /// Pitch, Turn and Tilt (degrees, minus to plus the ship's current limit, 0 in the middle) and Speed Ahead (0 to
    /// the full move range, with the Slow / Half / Full Ahead bands). Confirm Heading makes the course the ship's
    /// order; the tick box fills the movement envelope at 15 %. With several ships selected every one gets the same
    /// turn, pitch, tilt and share of its range.
    /// Inertia: top row Confirm Heading, Fill arcs and the (wider) Thrust bar; bottom row four equal sliders Pitch,
    /// Turn, Tilt and Lateral Thrust (port to starboard, 0 in the middle).
    /// </summary>
    internal static class HeadingBox
    {
        internal static Rect PanelRect;

        private static Rect ShownRect;
        private static int shownFrame = -10;

        /// <summary>The box's rect while it shows (drawn this or the last frame), else zero: game tooltips keep off it.</summary>
        internal static Rect Avoid { get { return Time.frameCount - shownFrame <= 1 ? ShownRect : new Rect(0, 0, 0, 0); } }
        internal static bool FillMovement;

        internal const float Width = (52f + 285f + 40f) * 1.5f;
        // Inertia: two 50 px rows (Confirm, Fill arcs and Thrust on top; four sliders below)
        private const float ClassicHeight = 98f, InertiaHeight = 8f + 50f + 6f + 50f + 8f, Pad = 8f, Gap = 6f, ConfirmWidth = 190f;
        private static float Height { get { return Inertia.On ? InertiaHeight : ClassicHeight; } }
        private static GUIStyle labelStyle, valueStyle;
        private static readonly Color SlowTint = new Color(0.35f, 0.85f, 0.55f, 0.35f);
        private static readonly Color HalfTint = new Color(0.95f, 0.8f, 0.3f, 0.35f);
        private static readonly Color FullTint = new Color(1f, 0.45f, 0.3f, 0.35f);
        private static readonly string[] BandNames = { "Slow", "Half", "Full" };

        private static void Styles()
        {
            if (labelStyle != null) return;
            labelStyle = new GUIStyle(GUI.skin.label) { fontSize = 13, alignment = TextAnchor.MiddleLeft, wordWrap = false, clipping = TextClipping.Clip };
            valueStyle = new GUIStyle(labelStyle) { fontSize = 11, alignment = TextAnchor.MiddleCenter };
            if (GameSkin.BodyFont != null) labelStyle.font = valueStyle.font = GameSkin.BodyFont;
        }

        /// <summary>Where the movement box sits (or would sit) this frame: above the clock.</summary>
        internal static Rect SlotRect()
        {
            float top;
            Rect clock = BattleBar.ClockRect(out top);
            if (clock.width <= 0f) { clock = new Rect(Screen.width * 0.5f - 60f, Screen.height - 110f, 120f, 100f); top = clock.y; }
            return new Rect(Mathf.Round(clock.center.x - Width * 0.5f), Mathf.Round(BattleBar.HeadingBottom(clock, top) - Height), Width, Height);
        }

        internal static void OnGUI(GalaxyEncounterShip ship)
        {
            PanelRect = new Rect(0, 0, 0, 0);
            if (ship == null || !ship.IsValid() || !Planning.IsActive || SquadronUi.Selected != null) return;
            Styles();
            float top;
            Rect clock = BattleBar.ClockRect(out top);
            if (clock.width <= 0f) { clock = new Rect(Screen.width * 0.5f - 60f, Screen.height - 110f, 120f, 100f); top = clock.y; }
            var r = new Rect(Mathf.Round(clock.center.x - Width * 0.5f), Mathf.Round(BattleBar.HeadingBottom(clock, top) - Height), Width, Height);
            // a game tooltip over this spot is moved aside (ShipTooltipModules.KeepOff), the box stays
            PanelRect = r;
            ShownRect = r;
            shownFrame = Time.frameCount;
            GameSkin.Box(r);
            float x = r.x + Pad, w = r.width - 2f * Pad, y = r.y + Pad;

            ulong cap;
            if (Squads.IsEscort(ship, out cap))
            {
                GUI.Label(new Rect(x, y, w, r.height - 2f * Pad), "Escorts move with their capital ship.\nDetach it to give it its own course.", labelStyle);
                return;
            }

            int emp = Emp.TurnsLeftForPlanning(ship.EncounterShip.EncounterEntityGUID);
            if (emp > 0)
            {
                GUI.Label(new Rect(x, y, w, r.height - 2f * Pad), "EMP: weapons and engines disabled for " + emp + (emp == 1 ? " more turn" : " more turns") +
                          (Inertia.On ? ".\nThe ship keeps its heading and drifts on its current velocity." : ".\nThe ship holds its heading and coasts at half its last speed."), labelStyle);
                return;
            }

            if (WeaponCadence.AnchoredForPlanning(ship.EncounterShip.EncounterEntityGUID))
            {
                GUI.Label(new Rect(x, y, w, r.height - 2f * Pad), Inertia.On ? "Annihilator Beam fired: no thrust or turn this turn." + "\n" + "It keeps its heading and drifts on its current velocity."
                                                                             : "Annihilator Beam fired: the ship can't move this turn." + "\n" + "It holds its position and heading.", labelStyle);
                return;
            }

            Planning.Order o;
            bool has = Planning.Orders.TryGetValue(ship, out o);
            float range = Planning.Range(ship);
            float speed = has ? o.Speed : 0f, turn = has ? o.Turn : 0f, pitch = has ? o.Pitch : 0f, roll = has ? o.Roll : 0f;
            float lim = Planning.CourseLimit(ship, speed);
            bool confirmed = has && o.Confirmed;

            bool inertia = Inertia.On;
            float newPitch, newTurn, newRoll, newSpeed;
            float lateral = has ? o.Lateral : 0f, newLateral = lateral, latMax = 0f;
            if (inertia)
            {
                // top row: Confirm Heading | Fill arcs | Thrust (wide, for its five bands)
                float cy = y + (50f - 26f) * 0.5f;
                var cr = new Rect(x, cy, ConfirmWidth, 26f);
                ConfirmButton(cr, confirmed);
                FillMovement = GUI.Toggle(new Rect(cr.xMax + 8f, cy + 3f, 84f, 22f), FillMovement, " Fill arcs");
                float tx = cr.xMax + 8f + 84f + Gap;
                newSpeed = InertiaHud.ThrustColumn(new Rect(tx, y, x + w - tx, 50f), ship, speed, lateral, range, labelStyle, valueStyle);
                y += 50f + Gap;

                // bottom row: Pitch | Turn | Tilt | Lateral Thrust, four equal sliders
                float u4 = (w - 3f * Gap) / 4f, bx = x;
                newPitch = AngleSlider(new Rect(bx, y, u4, 50f), "Pitch", pitch, lim); bx += u4 + Gap;
                newTurn = AngleSlider(new Rect(bx, y, u4, 50f), "Turn", turn, lim); bx += u4 + Gap;
                newRoll = AngleSlider(new Rect(bx, y, u4, 50f), "Tilt", roll, lim); bx += u4 + Gap;
                latMax = Inertia.LateralShareOf(ship) * range;
                newLateral = InertiaHud.LateralColumn(new Rect(bx, y, x + w - bx, 50f), lateral, latMax, labelStyle, valueStyle);
            }
            else
            {
            // row 1: Confirm Heading and the movement-fill tick box
            var confirmRect = new Rect(x, y, w - 92f, 26f);
            ConfirmButton(confirmRect, confirmed);
            FillMovement = GUI.Toggle(new Rect(confirmRect.xMax + 8f, y + 3f, 84f, 22f), FillMovement, " Fill arcs");
            y += 32f;

            // row 2: Pitch | Turn | Tilt | Speed Ahead side by side (Speed a little wider for its bands)
            float unit = (w - 3f * Gap) / 4.6f;
            float cx = x;
            newPitch = AngleSlider(new Rect(cx, y, unit, 50f), "Pitch", pitch, lim); cx += unit + Gap;
            newTurn = AngleSlider(new Rect(cx, y, unit, 50f), "Turn", turn, lim); cx += unit + Gap;
            newRoll = AngleSlider(new Rect(cx, y, unit, 50f), "Tilt", roll, lim); cx += unit + Gap;
            var col = new Rect(cx, y, x + w - cx, 50f);

            int band = Planning.SpeedBand(ship, speed);
            GUI.Label(new Rect(col.x, col.y, col.width, 16f), "Speed Ahead", labelStyle);
            var sr = new Rect(col.x, col.y + 17f, col.width, 16f);
            if (Event.current.type == EventType.Repaint)
            {
                float a = Planning.SlowShare, b = Planning.FullShare;
                Tint(new Rect(sr.x, sr.y + 4f, sr.width * a, sr.height - 8f), SlowTint);
                Tint(new Rect(sr.x + sr.width * a, sr.y + 4f, sr.width * (b - a), sr.height - 8f), HalfTint);
                Tint(new Rect(sr.x + sr.width * b, sr.y + 4f, sr.width * (1f - b), sr.height - 8f), FullTint);
            }
            newSpeed = Snap(GUI.HorizontalSlider(sr, speed, 0f, range), speed, 0f, range);
            GUI.Label(new Rect(col.x, col.y + 34f, col.width, 16f), Text(Mathf.RoundToInt(speed), Mathf.RoundToInt(range), band), valueStyle);
            }

            if (Mathf.Abs(newPitch - pitch) > 0.01f || Mathf.Abs(newTurn - turn) > 0.01f || Mathf.Abs(newRoll - roll) > 0.01f || Mathf.Abs(newSpeed - speed) > 0.01f
                || Mathf.Abs(newLateral - lateral) > 0.01f)
            {
                float share = range > 0.01f ? newSpeed / range : 0f;
                float latShare = latMax > 0.01f ? newLateral / latMax : 0f; // of each ship's own lateral limit
                foreach (var s in Movers())
                {
                    float sp = s == ship ? newSpeed : share * Planning.Range(s);
                    if (inertia) Planning.SetCourse(s, newTurn, newPitch, newRoll, sp, s == ship ? newLateral : latShare * Inertia.LateralShareOf(s) * Planning.Range(s));
                    else Planning.SetCourse(s, newTurn, newPitch, newRoll, sp);
                }
            }
        }

        /// <summary>Confirm Heading for every selected ship that steers itself.</summary>
        private static void ConfirmButton(Rect r, bool confirmed)
        {
            if (!GUI.Button(r, confirmed ? "Heading confirmed  ✓" : "Confirm Heading")) return;
            int ok = 0;
            string fail = null;
            foreach (var s in Movers())
            {
                string why = Planning.ConfirmCourse(s);
                if (why == null) ok++; else fail = why;
            }
            if (fail != null) WeaponPlanning.Feedback(fail);
            Plugin.Log.LogInfo(Phase0Logging.Stamp() + " PLAN heading confirmed for " + ok + " ship(s)" + (fail != null ? "; " + fail : ""));
        }

        /// <summary>Name, a centred slider from -limit to +limit and the value under it; returns the new value (whole degrees).</summary>
        private static float AngleSlider(Rect r, string name, float value, float limit)
        {
            GUI.Label(new Rect(r.x, r.y, r.width, 16f), name, labelStyle);
            var sr = new Rect(r.x, r.y + 17f, r.width, 16f);
            if (Event.current.type == EventType.Repaint) Tint(new Rect(sr.center.x - 0.5f, sr.y + 2f, 1f, sr.height - 4f), new Color(1f, 1f, 1f, 0.5f));
            float cur = Mathf.Clamp(value, -limit, limit);
            float v = limit > 0.01f ? Snap(GUI.HorizontalSlider(sr, cur, -limit, limit), cur, -limit, limit) : 0f;
            GUI.Label(new Rect(r.x, r.y + 34f, r.width, 16f), Text(Mathf.RoundToInt(value), Mathf.RoundToInt(limit), -1), valueStyle);
            return v;
        }

        /// <summary>
        /// Slider result in whole units, but an untouched slider keeps its exact value and the ends stay exact: a
        /// fractional maximum (range 152.4, turn 37.5) rounded every frame read as a change and undid Confirm Heading.
        /// </summary>
        internal static float Snap(float raw, float current, float min, float max)
        {
            if (Mathf.Abs(raw - current) < 0.01f) return current;
            if (raw >= max - 0.5f) return max;
            if (raw <= min + 0.5f) return min;
            return Mathf.Clamp(Mathf.Round(raw), min, max);
        }

        // value texts are cached: OnGUI runs several times a frame and new strings every time would feed the garbage collector
        private static readonly Dictionary<long, string> texts = new Dictionary<long, string>();

        /// <summary>"+12° / ±45" (band &lt; 0) or "68 / 120  Half".</summary>
        private static string Text(int a, int b, int band)
        {
            long key = ((long)(a + 100000) << 24) ^ ((long)(b + 1000) << 4) ^ (long)(band + 2);
            string t;
            if (texts.TryGetValue(key, out t)) return t;
            if (texts.Count > 4000) texts.Clear();
            t = band < 0 ? (a > 0 ? "+" : "") + a + "° / ±" + b : a + " / " + b + "  " + BandNames[band];
            texts[key] = t;
            return t;
        }

        internal static void Tint(Rect r, Color c)
        {
            var old = GUI.color;
            GUI.color = c;
            GUI.DrawTexture(r, Texture2D.whiteTexture);
            GUI.color = old;
        }

        /// <summary>The selected ships that steer themselves (escorts follow their capital).</summary>
        private static List<GalaxyEncounterShip> Movers()
        {
            var list = new List<GalaxyEncounterShip>();
            foreach (var s in Planning.SelectionAll())
            {
                ulong cap;
                if (s != null && s.IsValid() && !Squads.IsEscort(s, out cap)) list.Add(s);
            }
            return list;
        }
    }
}
