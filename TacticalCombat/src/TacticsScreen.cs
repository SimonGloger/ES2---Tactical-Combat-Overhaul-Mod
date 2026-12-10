using System;
using System.Collections.Generic;
using System.Text;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace TacticalCombat
{
    /// <summary>
    /// Battle Tactics screen (Military Status, choosing the tactic cards you can play): the available cards become a
    /// vertical list on the left, the chosen set a vertical list on the right, both with the game's own cards scaled
    /// down. In the centre: the selected card's description and deployment numbers, and a 3D-looking map of its
    /// deployment zones. Click a card to select it as yours; with one selected, a second click shows that card as the
    /// enemy's (its zones mirrored on the far side). Clicking a selected card again clears it.
    /// See _Modding/TacticsScreen.md.
    /// </summary>
    [HarmonyPatch]
    internal static class TacticsScreen
    {
        private static ConfigEntry<bool> enabled;
        private static ConfigEntry<float> cardScale;
        private static ConfigEntry<bool> floor3D;

        private static PlayCardDeckModalWindow window;
        private static EncounterPlayDefinition own, enemy;
        private static bool dumped;

        internal static void Init(ConfigFile config)
        {
            enabled = config.Bind("Deployment", "TacticsScreenRedesign", true,
                "Battle Tactics screen (Military Status): vertical card lists, and the selected card's deployment map and numbers in the centre.");
            cardScale = config.Bind("Deployment", "TacticsScreenCardScale", 0.63f,
                "Battle Tactics screen: size of the cards in the two lists (1 = the game's size). Made smaller if the chosen set would not fit.");
            floor3D = config.Bind("Deployment", "TacticsScreen3DFloor", true,
                "Battle Tactics screen: draw the deployment map on the game's own 3D floor, as in the Advanced battle setup. Off: a flat drawn grid.");
        }

        // ------------------------------------------------------------------ window lifetime

        private static readonly AccessTools.FieldRef<PlayCardDeckModalWindow, List<GuiBattlePlaySlot>> availableSlots =
            AccessTools.FieldRefAccess<PlayCardDeckModalWindow, List<GuiBattlePlaySlot>>("availableGuiBattlePlaySlots");
        private static readonly AccessTools.FieldRef<PlayCardDeckModalWindow, List<GuiBattlePlaySlot>> deckSlots =
            AccessTools.FieldRefAccess<PlayCardDeckModalWindow, List<GuiBattlePlaySlot>>("deckGuiBattlePlaySlots");

        [HarmonyPostfix, HarmonyPatch(typeof(PlayCardDeckModalWindow), "OnBeginShow")]
        private static void Shown(PlayCardDeckModalWindow __instance)
        {
            if (!enabled.Value) return;
            window = __instance;
            own = null;
            enemy = null;
            first = 0;
            shownKey = null;
            pressCard = null;
            try
            {
                var slots = deckSlots(__instance);
                if (slots != null)
                    foreach (var s in slots)
                    {
                        var d = PlayOf(s);
                        if (d != null) { own = d; break; }
                    }
            }
            catch (Exception e) { Plugin.Log.LogWarning("Tactics screen: cannot read the tactics set: " + e.Message); }
        }

        [HarmonyPostfix, HarmonyPatch(typeof(PlayCardDeckModalWindow), "OnEndHide")]
        private static void Hidden(PlayCardDeckModalWindow __instance)
        {
            if (window != __instance) return;
            HideAll();
            window = null;
        }

        /// <summary>The two card tables are laid out by the mod while the screen is open: the game's own arrangement is skipped.</summary>
        [HarmonyPrefix, HarmonyPatch(typeof(AgeTransform), nameof(AgeTransform.ArrangeChildren))]
        private static bool Arrange(AgeTransform __instance)
        {
            if (window == null) return true;
            return !ReferenceEquals(__instance, window.AvailablePlayCardsTable) && !ReferenceEquals(__instance, window.MyDeckPlayCardsTable);
        }

        /// <summary>The list's arrow buttons page the vertical list by one row.</summary>
        [HarmonyPrefix, HarmonyPatch(typeof(PlayCardDeckModalWindow), "OnCardListManualScroll")]
        private static bool ArrowScroll(PlayCardDeckModalWindow __instance, int direction)
        {
            if (window == null || window != __instance) return true;
            first += direction * PerRow;
            return false;
        }

        private static void Select(EncounterPlayDefinition d)
        {
            if (own == null) own = d;
            else if (Same(d, own)) { own = enemy; enemy = null; }
            else if (enemy == null) enemy = d;
            else if (Same(d, enemy)) enemy = null;
            // two cards selected: other clicks do nothing until one is cleared
        }

        private static bool Same(EncounterPlayDefinition a, EncounterPlayDefinition b)
        {
            return a != null && b != null && (ReferenceEquals(a, b) || DeploymentLayouts.PlayName(a) == DeploymentLayouts.PlayName(b));
        }

        private static EncounterPlayDefinition PlayOf(GuiBattlePlaySlot s)
        {
            if (s == null || s.Status != EncounterPlayDeckSlot.SlotState.Filled || s.GuiCard == null) return null;
            return s.GuiCard.EncounterPlayDefinition;
        }

        // ------------------------------------------------------------------ every frame while open

        internal static void Update()
        {
            if (window == null || !enabled.Value) return;
            try
            {
                if (window.AgeTransform == null || !window.AgeTransform.Visible) return;
                if (!dumped) { dumped = true; Dump(); }
                Layout();
                Clicks();
                DrawCentre();
                DrawHighlights();
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning("Tactics screen: " + e);
                HideAll();
                window = null;
            }
        }

        // ------------------------------------------------------------------ the two card lists

        private const int PerRow = 2;
        private static float colX0, colX1, colW, top, bottom, step, stepX, scale, gap;
        private static int first;
        private static Rect listRect, deckRect; // root-local
        private static readonly List<KeyValuePair<Rect, BattlePlayCard>> cardRects = new List<KeyValuePair<Rect, BattlePlayCard>>();

        private static bool latePass;

        private static void Layout()
        {
            var root = window.AgeTransform;
            float W = root.Width, H = root.Height;
            var sample = FirstCard(window.AvailablePlayCardsTable) ?? FirstCard(window.MyDeckPlayCardsTable);
            if (sample == null) return;
            float cw = sample.AgeTransform.Width, ch = sample.AgeTransform.Height;
            float margin = 0.02f * W;
            gap = 0.006f * H;
            top = 0.12f * H;
            bottom = 0.84f * H;
            var deckList = deckSlots(window);
            int deckCount = Math.Max(1, deckList != null ? deckList.Count : window.MyDeckPlayCardsTable.Children.Count);
            int deckRows = (deckCount + PerRow - 1) / PerRow;
            scale = Mathf.Clamp(cardScale.Value, 0.2f, 1f);
            scale = Mathf.Min(scale, (bottom - top - gap * (deckRows - 1)) / (deckRows * ch));
            step = ch * scale + gap;
            stepX = cw * scale + gap;
            colW = PerRow * stepX - gap;
            colX0 = margin;
            colX1 = W - margin - colW;
            cardRects.Clear();

            float pad = 0.012f * H, titleH = 0.035f * H;

            // left: available cards, a page at a time, in a frame like the tactics set's
            int rows = Mathf.Max(1, Mathf.FloorToInt((bottom - top + gap) / step));
            int perPage = rows * PerRow;
            var group = window.AvailablePlayCardsScrollView.AgeTransform.transform.parent.GetComponent<AgeTransform>();
            listRect = new Rect(colX0, top, colW, rows * step - gap);
            PlaceLocal(group, new Rect(colX0 - pad, top - titleH - pad, colW + 2f * pad, listRect.height + titleH + 0.12f * H));
            Frame(0, new Rect(colX0 - pad, top - pad, colW + 2f * pad, listRect.height + 2f * pad));
            var sv = window.AvailablePlayCardsScrollView;
            PlaceLocal(sv.AgeTransform, listRect);
            sv.AutoReduceWidth = false;
            sv.AutoReduceHeight = false;
            if (sv.HorizontalScrollBar != null && sv.HorizontalScrollBar.AgeTransform.Visible) sv.HorizontalScrollBar.AgeTransform.Visible = false;
            if (sv.Viewport != null) Set(sv.Viewport, 0f, 0f, colW, listRect.height);
            if (sv.VirtualArea != null) Set(sv.VirtualArea, 0f, 0f, colW, listRect.height);
            var avail = availableSlots(window);
            int n = avail != null ? avail.Count : 0;
            if (!latePass && listRect.Contains(MouseLocal(root)))
            {
                float wheel = UnityEngine.Input.mouseScrollDelta.y;
                if (wheel > 0f) first -= PerRow;
                else if (wheel < 0f) first += PerRow;
            }
            first = Mathf.Clamp(first, 0, Mathf.Max(0, ((n - perPage + PerRow - 1) / PerRow) * PerRow));
            Grid(window.AvailablePlayCardsTable, n, first, perPage, listRect);

            var count = window.AvailablePlayCardsCountLabel;
            if (count != null) PlaceLocal(count.AgeTransform, new Rect(colX0 - pad, top - titleH - pad, colW + 2f * pad, titleH));
            PlaceArrows(H, listRect.yMax + pad);

            // right: the chosen set, with its title and frame
            var deck = window.MyDeckPlayCardsTable;
            float deckH = deckRows * step - gap;
            deckRect = new Rect(colX1, top, colW, deckH);
            PlaceLocal(window.MyDeckGroup, new Rect(colX1 - pad, top - titleH - pad, colW + 2f * pad, deckH + titleH + 2f * pad));
            foreach (var c in window.MyDeckGroup.Children)
            {
                if (c == null || c == deck) continue;
                if (c.name == "PanelTitle") PlaceLocal(c, new Rect(colX1 - pad, top - titleH - pad, colW + 2f * pad, titleH));
                else if (c.name == "Frame") PlaceLocal(c, new Rect(colX1 - pad, top - pad, colW + 2f * pad, deckH + 2f * pad));
            }
            Grid(deck, deckCount, 0, deckCount, deckRect);

            // the vanilla "drop a tactic below" line has no place in this layout
            if (dropHint == null)
            {
                var t = window.AvailablePlayCardsScrollView.AgeTransform.transform.parent.parent.Find("DropCardBelowLabel");
                dropHint = t != null ? t.GetComponent<AgeTransform>() : null;
            }
            if (dropHint != null && dropHint.Visible) dropHint.Visible = false;
            ScrollBar(n, perPage, pad);
        }

        private static AgeTransform dropHint;

        // scroll indicator inside the list frame's right edge, in the frame's colours
        private static readonly Color TrackColor = new Color(0.6f, 0.75f, 0.9f, 0.25f);
        private static readonly Color ThumbColor = new Color(0.7f, 0.85f, 1f, 0.75f);
        private static readonly Vector2[] track = new Vector2[2], thumb = new Vector2[2];
        private static float shownThumb = -1f;
        private static AgePrimitiveCurve trackCurve, thumbCurve;

        private static void ScrollBar(int n, int perPage, float pad)
        {
            if (n <= perPage)
            {
                if (trackCurve != null && trackCurve.AgeTransform.Visible) { trackCurve.AgeTransform.Visible = false; thumbCurve.AgeTransform.Visible = false; }
                shownThumb = -1f;
                return;
            }
            float x = listRect.xMax + pad * 0.5f, y0 = listRect.yMin, h = listRect.height;
            float t0 = y0 + h * first / n, t1 = y0 + h * Mathf.Min(n, first + perPage) / n;
            float sig = x * 7f + t0 * 3f + t1 + h;
            if (trackCurve != null && Mathf.Abs(sig - shownThumb) < 0.01f) return;
            shownThumb = sig;
            track[0] = new Vector2(x, y0); track[1] = new Vector2(x, y0 + h);
            thumb[0] = new Vector2(x, t0); thumb[1] = new Vector2(x, t1);
            trackCurve = Own(trackCurve, "TacticsScreenScrollTrack", track, TrackColor, 0.5f);
            thumbCurve = Own(thumbCurve, "TacticsScreenScrollThumb", thumb, ThumbColor, 1.6f);
        }

        /// <summary>A curve outside the redraw pools (kept between redraws).</summary>
        private static AgePrimitiveCurve Own(AgePrimitiveCurve curve, string name, Vector2[] pts, Color c, float thickness)
        {
            if (curve == null)
            {
                if (curveTemplate == null && !FindCurveTemplate()) return null;
                var go = UnityEngine.Object.Instantiate(curveTemplate);
                go.name = name;
                go.transform.SetParent(RootT.transform, false);
                foreach (Transform t in go.transform) UnityEngine.Object.Destroy(t.gameObject);
                curve = go.GetComponent<AgePrimitiveCurve>();
                curve.AgeTransform.NoOverroll = true;
                Set(curve.AgeTransform, 0f, 0f, RootT.Width, RootT.Height);
            }
            if (!curve.AgeTransform.Visible) curve.AgeTransform.Visible = true;
            curve.ClearPoints();
            foreach (var p in pts) curve.AddPoint(new AgePrimitiveCurve.CurvePoint { Position = p });
            curve.Loop = false;
            curve.Thickness = baseThickness * thickness;
            curve.TintColor = c;
            return curve;
        }

        private static BattlePlayCard FirstCard(AgeTransform table)
        {
            if (table == null) return null;
            foreach (var c in table.Children)
            {
                var b = c != null ? c.GetComponent<BattlePlayCard>() : null;
                if (b != null) return b;
            }
            return null;
        }

        /// <summary>
        /// Cards in rows of two, scaled around their top-left corner: the first 'used' children are the game's cards
        /// (the rest are spares it keeps hidden); only those from 'from' on, 'count' of them, are shown.
        /// </summary>
        private static void Grid(AgeTransform table, int used, int from, int count, Rect area)
        {
            if (table.IsTable) table.IsTable = false;
            PlaceLocal(table, area);
            Rect rootG = RootT.GetGlobalPosition();
            var children = table.Children;
            for (int i = 0; i < children.Count; i++)
            {
                var c = children[i];
                if (c == null) continue;
                bool show = i < used && i >= from && i < from + count;
                if (c.Visible != show) c.Visible = show;
                if (!show) continue;
                int k = i - from;
                if (c.PivotMode != AgePivotMode.TOP_LEFT) c.PivotMode = AgePivotMode.TOP_LEFT;
                if (!c.LocalMatrix) c.LocalMatrix = true;
                if (Mathf.Abs(c.UniformScale - scale) > 0.001f) c.UniformScale = scale;
                float x = (k % PerRow) * stepX, y = (k / PerRow) * step;
                if (Mathf.Abs(c.X - x) > 0.5f) c.X = x;
                if (Mathf.Abs(c.Y - y) > 0.5f) c.Y = y;
                var card = c.GetComponent<BattlePlayCard>();
                if (card != null) cardRects.Add(new KeyValuePair<Rect, BattlePlayCard>(new Rect(area.x + x, area.y + y, c.Width * scale, c.Height * scale), card));
            }
        }

        private static AgeControlButton upArrow, downArrow;

        private static void PlaceArrows(float H, float below)
        {
            if (upArrow == null || downArrow == null)
            {
                foreach (var b in window.GetComponentsInChildren<AgeControlButton>(true))
                {
                    if (b == null) continue;
                    if (b.OnActivateMethod == "OnCardListLeftButtonCb") upArrow = b;
                    else if (b.OnActivateMethod == "OnCardListRightButtonCb") downArrow = b;
                }
            }
            // side by side below the list
            float cy = below + 0.01f * H + (upArrow != null ? upArrow.AgeTransform.Height * 0.5f : 0.035f * H), cx = colX0 + colW * 0.5f, d = 0.04f * H;
            if (upArrow != null) Arrow(upArrow.AgeTransform, cx - d, cy);
            if (downArrow != null) Arrow(downArrow.AgeTransform, cx + d, cy);
        }

        private static void Arrow(AgeTransform a, float cx, float cy)
        {
            // left/right arrows turned a quarter, so they point up/down
            if (a.PivotMode != AgePivotMode.CENTER) a.PivotMode = AgePivotMode.CENTER;
            if (!a.LocalMatrix) a.LocalMatrix = true;
            if (Mathf.Abs(a.TiltAngle - 90f) > 0.01f) a.TiltAngle = 90f;
            PlaceLocal(a, new Rect(cx - a.Width * 0.5f, cy - a.Height * 0.5f, a.Width, a.Height));
        }

        // ------------------------------------------------------------------ click to select (the cards' own click does not fire while they can be dragged)

        private static BattlePlayCard pressCard;
        private static Vector3 pressMouse;

        private static void Clicks()
        {
            if (UnityEngine.Input.GetMouseButtonDown(0))
            {
                pressCard = CardAt(MouseLocal(RootT));
                pressMouse = UnityEngine.Input.mousePosition;
            }
            else if (UnityEngine.Input.GetMouseButtonUp(0) && pressCard != null)
            {
                var card = CardAt(MouseLocal(RootT));
                bool still = (UnityEngine.Input.mousePosition - pressMouse).magnitude < 10f;
                if (still && card == pressCard)
                {
                    var d = PlayOf(card.GuiBattlePlaySlot);
                    if (d != null) Select(d);
                }
                pressCard = null;
            }
        }

        private static BattlePlayCard CardAt(Vector2 p)
        {
            foreach (var kv in cardRects) if (kv.Key.Contains(p)) return kv.Value;
            return null;
        }

        // ------------------------------------------------------------------ placement helpers (root-local coordinates)

        private static AgeTransform RootT { get { return window.AgeTransform; } }

        /// <summary>Put 'at' at a rectangle given in the window's own coordinates, whatever its parent is.</summary>
        private static void PlaceLocal(AgeTransform at, Rect r)
        {
            if (at == null) return;
            var pt = at.transform.parent != null ? at.transform.parent.GetComponent<AgeTransform>() : null;
            Vector2 po = InRoot(pt);
            Set(at, r.x - po.x, r.y - po.y, r.width, r.height);
        }

        /// <summary>
        /// Top-left of 't' in the window, from the X/Y values as set now (the computed global positions lag a frame
        /// behind, so a parent moved this frame would put its children in the wrong place for one frame).
        /// </summary>
        private static Vector2 InRoot(AgeTransform t)
        {
            var root = RootT;
            Vector2 o = Vector2.zero;
            for (int guard = 0; t != null && t != root && guard < 32; guard++)
            {
                o.x += t.X;
                o.y += t.Y;
                var p = t.transform.parent;
                t = p != null ? p.GetComponent<AgeTransform>() : null;
            }
            return o;
        }

        /// <summary>Once more right before the GUI lays itself out and draws: whatever the game moved this frame is put back.</summary>
        [HarmonyPrefix, HarmonyPatch(typeof(AgeManager), "LateUpdate")]
        private static void BeforeGuiLayout()
        {
            if (window == null || !enabled.Value) return;
            try
            {
                if (window.AgeTransform == null || !window.AgeTransform.Visible) return;
                latePass = true;
                Layout();
            }
            catch (Exception e) { Plugin.Log.LogWarning("Tactics screen (late layout): " + e.Message); }
            finally { latePass = false; }
        }

        private static void Set(AgeTransform at, float x, float y, float w, float h)
        {
            if (at == null) return;
            if (at.AttachLeft) at.AttachLeft = false;
            if (at.AttachRight) at.AttachRight = false;
            if (at.AttachTop) at.AttachTop = false;
            if (at.AttachBottom) at.AttachBottom = false;
            if (Mathf.Abs(at.X - x) > 0.5f) at.X = x;
            if (Mathf.Abs(at.Y - y) > 0.5f) at.Y = y;
            if (Mathf.Abs(at.Width - w) > 0.5f) at.Width = w;
            if (Mathf.Abs(at.Height - h) > 0.5f) at.Height = h;
        }

        private static Vector2 MouseLocal(AgeTransform root)
        {
            Vector3 m = UnityEngine.Input.mousePosition;
            float k = GameTooltip.AgeUnitsPerPixel(root);
            Rect rootG = root.GetGlobalPosition();
            return new Vector2(m.x * k - rootG.x, (Screen.height - m.y) * k - rootG.y);
        }

        // ------------------------------------------------------------------ drawing pools (curves and labels in the window)

        private static readonly List<AgePrimitiveCurve> curves = new List<AgePrimitiveCurve>();
        private static readonly List<AgePrimitiveLabel> labels = new List<AgePrimitiveLabel>();
        private static GameObject curveTemplate;
        private static float baseThickness = 2f;
        private static int ci, li;

        private static AgePrimitiveCurve Curve(Vector2[] pts, bool loop, Color c, float thickness)
        {
            int index = ci++;
            while (curves.Count <= index) curves.Add(null);
            var curve = curves[index];
            if (curve == null)
            {
                if (curveTemplate == null && !FindCurveTemplate()) return null;
                var go = UnityEngine.Object.Instantiate(curveTemplate);
                go.name = "TacticsScreenCurve" + index;
                go.transform.SetParent(RootT.transform, false);
                foreach (Transform t in go.transform) UnityEngine.Object.Destroy(t.gameObject);
                curve = go.GetComponent<AgePrimitiveCurve>();
                curves[index] = curve;
                var at = curve.AgeTransform;
                at.NoOverroll = true;
                Set(at, 0f, 0f, RootT.Width, RootT.Height);
            }
            curve.AgeTransform.Visible = true;
            curve.ClearPoints();
            foreach (var p in pts) curve.AddPoint(new AgePrimitiveCurve.CurvePoint { Position = p });
            curve.Loop = loop;
            curve.Thickness = baseThickness * thickness;
            curve.TintColor = c;
            return curve;
        }

        private static bool FindCurveTemplate()
        {
            foreach (var s in Resources.FindObjectsOfTypeAll<EncounterPlayScreen3D>())
                if (s != null && s.Frame != null && s.Frame.GetComponent<AgePrimitiveCurve>() != null)
                {
                    curveTemplate = s.Frame.gameObject;
                    baseThickness = Mathf.Max(1f, s.Frame.GetComponent<AgePrimitiveCurve>().Thickness);
                    return true;
                }
            foreach (var c in Resources.FindObjectsOfTypeAll<AgePrimitiveCurve>())
                if (c != null && !c.name.StartsWith("TacticsScreen"))
                {
                    curveTemplate = c.gameObject;
                    baseThickness = Mathf.Max(1f, c.Thickness);
                    return true;
                }
            Plugin.Log.LogWarning("Tactics screen: no line template found, the map cannot be drawn");
            return false;
        }

        private static int baseFontSize;

        private static AgePrimitiveLabel Text(string text, Rect r, float size, Color c, AgeTextAnchor anchor, bool wrap)
        {
            int index = li++;
            while (labels.Count <= index) labels.Add(null);
            var label = labels[index];
            if (label == null)
            {
                var template = window.AvailablePlayCardsCountLabel;
                if (template == null) return null;
                var go = UnityEngine.Object.Instantiate(template.gameObject);
                go.name = "TacticsScreenLabel" + index;
                go.transform.SetParent(RootT.transform, false);
                foreach (Transform t in go.transform) UnityEngine.Object.Destroy(t.gameObject);
                label = go.GetComponent<AgePrimitiveLabel>();
                var lt = label.AgeTransform;
                lt.AttachTop = lt.AttachBottom = lt.AttachLeft = lt.AttachRight = false;
                lt.NoOverroll = true;
                label.DisableAutoLocalize = true;
                label.AutoTruncate = false;
                label.AdjustWidthToContent = false;
                label.AdjustHeightToContent = false;
                labels[index] = label;
            }
            label.AgeTransform.Visible = true;
            if (label.WordWrap != wrap) label.WordWrap = wrap;
            if (label.Alignement != anchor) label.Alignement = anchor;
            // Real font size, no scale transform: a shrunk large-font label samples its glyph atlas edges (dark boxes).
            var at = label.AgeTransform;
            if (at.LocalMatrix) { at.UniformScale = 1f; at.LocalMatrix = false; }
            if (baseFontSize <= 0) baseFontSize = label.FontSize != 0 ? label.FontSize : (label.Font != null ? label.Font.DefaultFontSize : 24);
            int fs = Mathf.Max(8, Mathf.RoundToInt(baseFontSize * size));
            if (label.FontSize != fs) label.FontSize = fs;
            if (Mathf.Abs(at.X - r.x) > 0.5f) at.X = r.x;
            if (Mathf.Abs(at.Y - r.y) > 0.5f) at.Y = r.y;
            if (Mathf.Abs(at.Width - r.width) > 0.5f) at.Width = r.width;
            if (Mathf.Abs(at.Height - r.height) > 0.5f) at.Height = r.height;
            AgeText.Set(label, text);
            label.TintColor = c;
            return label;
        }

        private static void HideRest()
        {
            for (int i = ci; i < curves.Count; i++) if (curves[i] != null && curves[i].AgeTransform.Visible) curves[i].AgeTransform.Visible = false;
            for (int i = li; i < labels.Count; i++) if (labels[i] != null && labels[i].AgeTransform.Visible) labels[i].AgeTransform.Visible = false;
        }

        private static void HideAll()
        {
            foreach (var f in frames) if (f != null && f.Visible) f.Visible = false;
            if (trackCurve != null) trackCurve.AgeTransform.Visible = false;
            if (thumbCurve != null) thumbCurve.AgeTransform.Visible = false;
            shownThumb = -1f;
            highlightSig = float.NaN;
            shownKey = null;
            ci = li = 0;
            c3 = l3 = 0;
            try { HideRest(); HideRest3(); } catch { }
            if (floorRoot != null) floorRoot.Visible = false;
        }

        // ------------------------------------------------------------------ centre: information and map

        private static readonly Color ZoneLine = new Color(1f, 0.6f, 0.2f, 0.95f);
        private static readonly Color EnemyZone = new Color(1f, 0.35f, 0.3f, 0.9f);
        private static readonly Color EnemyLine = new Color(1f, 0.35f, 0.3f, 0.55f);
        private static readonly Color ReinfLine = new Color(0.55f, 0.8f, 1f, 0.9f);
        private static readonly Color GridLine = new Color(0.55f, 0.75f, 0.95f, 0.14f);
        private static readonly Color FloorLine = new Color(0.6f, 0.8f, 1f, 0.45f);
        private static readonly Color LabelColor = new Color(1f, 0.8f, 0.55f, 1f);
        private static readonly Color EnemyLabel = new Color(1f, 0.55f, 0.5f, 1f);
        private static readonly Color Head = new Color(0.85f, 0.9f, 1f, 1f);
        private static readonly Color Body = new Color(0.75f, 0.8f, 0.88f, 1f);
        private static readonly Color Dim = new Color(0.6f, 0.65f, 0.72f, 1f);
        private static string shownKey;
        private static EncounterPlayDefinition shownOwn, shownEnemy;
        private static DeploymentLayouts.Layout shownLo, shownLe;
        private static float shownW, shownH, highlightSig = float.NaN;

        private static void DrawCentre()
        {
            var root = RootT;
            float W = root.Width, H = root.Height;
            var lo = own != null ? DeploymentLayouts.Shown(DeploymentLayouts.For(DeploymentLayouts.PlayName(own))) : null;
            var le = enemy != null ? DeploymentLayouts.Shown(DeploymentLayouts.For(DeploymentLayouts.PlayName(enemy))) : null;
            bool same = shownKey != null && ReferenceEquals(own, shownOwn) && ReferenceEquals(enemy, shownEnemy) && ReferenceEquals(lo, shownLo) && ReferenceEquals(le, shownLe) &&
                        Mathf.Abs(W - shownW) < 0.5f && Mathf.Abs(H - shownH) < 0.5f;
            if (same) return; // lines stay as drawn
            shownOwn = own; shownEnemy = enemy; shownLo = lo; shownLe = le; shownW = W; shownH = H;
            highlightSig = float.NaN;
            ci = li = 0;
            // the map keeps its place whatever the card size; the info box sits just above the floor
            float floorTop = DrawMap(new Rect(0.2305f * W, 0.40f * H, 0.539f * W, 0.48f * H));
            Bonuses(own);
            float infoW = 0.42f * W, infoH = 0.28f * H * (11f + BonusLine * bonuses.Count) / 11f;
            float infoY = Mathf.Max(top, floorTop - 0.025f * H - infoH);
            var info = new Rect(0.5f * W - infoW * 0.5f, infoY, infoW, infoH);
            Frame(1, info);
            float pad = 0.014f * H;
            DrawInfo(new Rect(info.x + 2f * pad, info.y + pad, info.width - 4f * pad, info.height - 2f * pad));
            reservedCurves = ci;
            reservedLabels = li;
            shownKey = "shown";
            LogSelection();
        }

        private static int reservedCurves, reservedLabels;
        private static readonly AgeTransform[] frames = new AgeTransform[2];

        /// <summary>Copies of the tactics set's own frame: 0 around the available cards, 1 around the info block.</summary>
        private static void Frame(int index, Rect r)
        {
            var f = frames[index];
            if (f == null)
            {
                Transform src = window.MyDeckGroup != null ? window.MyDeckGroup.transform.Find("Frame") : null;
                if (src == null) return;
                var go = UnityEngine.Object.Instantiate(src.gameObject);
                go.name = "TacticsScreenFrame" + index;
                go.transform.SetParent(RootT.transform, false);
                go.transform.SetSiblingIndex(1); // behind everything but the background
                foreach (var mb in go.GetComponentsInChildren<MonoBehaviour>(true))
                    if (!mb.GetType().Name.StartsWith("Age") || mb.GetType().Name.StartsWith("AgeControl")) UnityEngine.Object.Destroy(mb);
                f = go.GetComponent<AgeTransform>();
                f.NoOverroll = true;
                frames[index] = f;
            }
            if (!f.Visible) f.Visible = true;
            Set(f, r.x, r.y, r.width, r.height);
        }

        private static readonly Color Rule = new Color(0.6f, 0.75f, 0.9f, 0.25f);

        private static void DrawInfo(Rect r)
        {
            float line = r.height / (11f + BonusLine * (own != null ? bonuses.Count : 0));
            if (own == null)
            {
                Text("Click a tactic to see its deployment. Click a second one to show it as the enemy's.", new Rect(r.x, r.y + r.height * 0.4f, r.width, line * 2f), 0.8f, Body, AgeTextAnchor.MiddleCenter, true);
                return;
            }
            string name = DeploymentLayouts.PlayName(own);
            float y = r.y;

            // heading: title, and what it is shown against
            Text(DeploymentLayouts.PlayTitle(own).ToUpperInvariant(), new Rect(r.x, y, r.width * 0.6f, line * 1.4f), 1.0f, Head, AgeTextAnchor.MiddleLeft, false);
            string vs = enemy != null ? "vs  " + DeploymentLayouts.PlayTitle(enemy) : "vs  the enemy's standard line";
            Text(vs, new Rect(r.x + r.width * 0.4f, y, r.width * 0.6f, line * 1.4f), 0.62f, enemy != null ? EnemyLabel : Dim, AgeTextAnchor.MiddleRight, false);
            y += line * 1.4f;
            Text(Family(own), new Rect(r.x, y, r.width, line), 0.62f, Dim, AgeTextAnchor.MiddleLeft, false);
            y += line * 1.2f;
            Text(Localized("%" + name + "Description") ?? "", new Rect(r.x, y, r.width, line * 2.2f), 0.68f, Body, AgeTextAnchor.UpperLeft, true);
            y += line * 2.5f;
            // the card's bonuses, as written on the card
            if (bonuses.Count > 0)
            {
                Color bc = BonusColor();
                foreach (var b in bonuses)
                {
                    Text(b, new Rect(r.x, y, r.width, line * BonusLine), 0.62f, bc, AgeTextAnchor.MiddleLeft, false);
                    y += line * BonusLine;
                }
                y += line * 0.3f;
            }
            Curve(new[] { new Vector2(r.x, y), new Vector2(r.xMax, y) }, false, Rule, 0.8f);
            y += line * 0.35f;

            // the zone table: text columns left-aligned, numbers right-aligned
            // distances as the battle uses them (x the arena factor under Inertia)
            var layout = DeploymentLayouts.Shown(DeploymentLayouts.For(name));
            var enemyLayout = enemy != null ? DeploymentLayouts.Shown(DeploymentLayouts.For(DeploymentLayouts.PlayName(enemy))) : null;
            string[] cols = { "", "Position", "Range", "Advance", "Lateral", "Angle", "Gap to enemy" };
            float[] widths = { 0.2f, 0.12f, 0.12f, 0.13f, 0.13f, 0.1f, 0.2f };
            bool[] right = { false, false, false, true, true, true, true };
            Row(r, y, line, cols, widths, right, 0.56f, Dim);
            y += line;
            for (int i = 0; i < 3; i++)
            {
                var z = layout.Zones[2 - i]; // the zone the battle uses for flotilla i (Deployment)
                string[] v =
                {
                    "Zone " + (i + 1), Side(z.Lateral), RangeOf(own, i), Signed(z.Advance), Signed(z.Lateral), z.Angle.ToString("0") + "°", Gap(z, enemyLayout).ToString("0")
                };
                Row(r, y, line, v, widths, right, 0.66f, Body);
                y += line;
            }
            Row(r, y, line, new[] { "Reinforcements", layout.Reinforcements.ToString(), "", "", "", "", "" }, widths, right, 0.66f, Body);
        }

        private const float BonusLine = 0.95f;
        private static readonly List<string> bonuses = new List<string>();
        private static EncounterPlayDefinition bonusesFor;

        /// <summary>The card's effect lines, parsed the way the card itself does (BattlePlayCard).</summary>
        private static void Bonuses(EncounterPlayDefinition d)
        {
            if (ReferenceEquals(d, bonusesFor) && d != null) return;
            bonusesFor = d;
            bonuses.Clear();
            if (d == null) return;
            try
            {
                var list = new List<Amplitude.Unity.Gui.SimulationEffect.EffectDescription>();
                new global::SimulationEffectParser().ParseSimulationDescriptors(d.GetEstimatedModifiersFromEnemyPlay(null), ref list, "ClassEmpire");
                GuiEffectMapper.OptimizeEffects(list);
                foreach (var e in list)
                {
                    string t = e != null ? e.ToString() : null;
                    if (!string.IsNullOrEmpty(t)) bonuses.Add(t);
                }
            }
            catch (Exception e) { Plugin.Log.LogWarning("Tactics screen: cannot read the card's bonuses: " + e.Message); }
        }

        private static Color BonusColor()
        {
            try { return Gui.GetColor(Gui.Colors.LabelVariable); } catch { return new Color(0.95f, 0.85f, 0.6f, 1f); }
        }

        private static void Row(Rect r, float y, float line, string[] v, float[] widths, bool[] right, float size, Color c)
        {
            float x = r.x;
            for (int k = 0; k < v.Length; k++)
            {
                float w = widths[k] * r.width;
                if (!string.IsNullOrEmpty(v[k]))
                    Text(v[k], new Rect(x, y, w - 0.01f * r.width, line), size, c, right[k] ? AgeTextAnchor.MiddleRight : AgeTextAnchor.MiddleLeft, false);
                x += w;
            }
        }

        private static string Signed(float v)
        {
            return v > 0.5f ? "+" + v.ToString("0") : v.ToString("0");
        }

        private static string Family(EncounterPlayDefinition d)
        {
            string f = null;
            try { f = d.FamilyName.ToString(); } catch { }
            if (string.IsNullOrEmpty(f)) return "";
            if (f.StartsWith("Family")) f = f.Substring(6); // e.g. FamilyDefensiveShort
            foreach (var kv in new[] { new[] { "Defensive", "Defensive" }, new[] { "Offensive", "Agressive" }, new[] { "Aggressive", "Agressive" }, new[] { "Agressive", "Agressive" }, new[] { "Post", "Post" } })
                if (f.StartsWith(kv[0]))
                {
                    string head = Localized("%PlayFamily" + kv[1] + "Title") ?? kv[0];
                    string rest = f.Substring(kv[0].Length);
                    return rest.Length > 0 ? head + " – " + rest : head;
                }
            return f;
        }

        private static string RangeOf(EncounterPlayDefinition d, int flotilla)
        {
            try
            {
                if (d.Flotillas != null && flotilla < d.Flotillas.Length) return d.Flotillas[flotilla].OptimalRangeName.ToString();
            }
            catch { }
            return "";
        }

        private static string Localized(string key)
        {
            try
            {
                string t = Gui.Localize(key);
                if (!string.IsNullOrEmpty(t) && !t.StartsWith("%")) return t;
            }
            catch { }
            return null;
        }

        private static string Side(float lateral)
        {
            return lateral < -100f ? "left" : lateral > 100f ? "right" : "centre";
        }

        /// <summary>
        /// Front-edge gap toward the enemy: to their standard line, or to the enemy zone that lies straight ahead
        /// (nearest sideways), counting only distance toward the enemy.
        /// </summary>
        private static float Gap(DeploymentLayouts.Spec z, DeploymentLayouts.Layout enemyLayout)
        {
            float front = DeploymentLayouts.ShownFront;
            if (enemyLayout == null) return 2f * front - z.Advance;
            float best = float.MaxValue, gap = 2f * front - z.Advance;
            foreach (var e in enemyLayout.Zones)
            {
                float side = Mathf.Abs(z.Lateral + e.Lateral); // the enemy's right is our left
                if (side < best) { best = side; gap = 2f * front - z.Advance - e.Advance; }
            }
            return gap;
        }

        // map: battlefield coordinates (f toward the enemy, l to your right) on a tilted floor, your side on the left

        private static Rect map;
        private static float spanF, spanL, unit;
        private const float FarDepth = 0.45f;     // far edge is 1 / (1 + this) as wide as the near edge
        private const float Foreshorten = 0.55f;  // depth drawn at this share of its true length

        private static Vector2 Proj(float f, float l)
        {
            if (on3D) return new Vector2(pcx + f * pUnit, pcy + l * pUnit); // on the 3D floor's plane: your right toward the viewer
            float v = Mathf.Clamp(l / spanL, -1.5f, 1.5f);          // -1 far .. +1 near (your right is toward the viewer)
            float z = 1f + FarDepth * (1f - v) * 0.5f;
            float yn = (1f / z - 1f / (1f + FarDepth)) / (1f - 1f / (1f + FarDepth)); // 0 far .. 1 near
            float hFloor = 2f * spanL * unit * Foreshorten;
            float yTop = map.y + (map.height - hFloor) * 0.5f;
            float x = map.x + map.width * 0.5f + f * unit / z;
            return new Vector2(x, yTop + yn * hFloor);
        }

        private static float DrawMap(Rect r)
        {
            map = r;
            if (own == null)
            {
                spanF = Mathf.Ceil((DeploymentLayouts.ShownFront + DeploymentLayouts.Depth + 150f) / 250f) * 250f;
                spanL = 1000f;
                on3D = FitFloor(r);
                c3 = l3 = 0;
                HideRest3();
                return on3D ? FloorTopRootY() : r.y;
            }
            float front = DeploymentLayouts.ShownFront, depth = DeploymentLayouts.Depth, halfW = DeploymentLayouts.Width * 0.5f;
            var baseLayout = DeploymentLayouts.For(DeploymentLayouts.PlayName(own));
            var layout = DeploymentLayouts.Shown(baseLayout); // x the arena factor under Inertia, as the battle places them
            var enemyLayout = enemy != null ? DeploymentLayouts.Shown(DeploymentLayouts.For(DeploymentLayouts.PlayName(enemy))) : null;
            var reinf = DeploymentLayouts.Shown(DeploymentLayouts.Reinforcement(baseLayout, 0));

            spanF = front + depth + 150f;
            spanL = 800f;
            foreach (var z in Specs(layout, reinf))
            {
                spanF = Mathf.Max(spanF, front - z.Advance + depth + 150f);
                spanL = Mathf.Max(spanL, Mathf.Abs(z.Lateral) + halfW + 100f);
            }
            if (enemyLayout != null)
                foreach (var z in enemyLayout.Zones)
                {
                    spanF = Mathf.Max(spanF, front - z.Advance + depth + 150f);
                    spanL = Mathf.Max(spanL, Mathf.Abs(z.Lateral) + halfW + 100f);
                }
            spanF = Mathf.Ceil(spanF / 250f) * 250f;
            spanL = Mathf.Ceil(spanL / 250f) * 250f;

            // the game's own 3D floor (as in the Advanced battle setup), or a flat drawn one
            on3D = FitFloor(r);
            c3 = l3 = 0;
            float ts = on3D ? Label3Scale : 1f;
            if (!on3D)
            {
                unit = Mathf.Min(r.width / (2f * spanF), r.height / (2f * spanL * Foreshorten));
                for (float f = -spanF + 250f; f < spanF - 1f; f += 250f) Curve(new[] { Proj(f, -spanL), Proj(f, spanL) }, false, GridLine, 0.8f);
                for (float l = -spanL + 250f; l < spanL - 1f; l += 250f) Curve(new[] { Proj(-spanF, l), Proj(spanF, l) }, false, GridLine, 0.8f);
            }
            MapCurve(new[] { Proj(-spanF, -spanL), Proj(spanF, -spanL), Proj(spanF, spanL), Proj(-spanF, spanL) }, true, FloorLine, 1.2f);

            // your zones
            for (int i = 0; i < 3; i++)
            {
                var z = layout.Zones[2 - i];
                MapCurve(Corners(z, false), true, ZoneLine, 1.6f);
                Vector2 at = Proj(-(front - z.Advance) + 40f, z.Lateral);
                MapText("Zone " + (i + 1) + "   gap " + Gap(z, enemyLayout).ToString("0"), new Rect(at.x + 4f, at.y - 14f * ts, 260f * ts, 28f * ts), 0.62f * ts, LabelColor, AgeTextAnchor.MiddleLeft);
            }
            MapCurve(Corners(reinf, false), true, ReinfLine, 1.3f);
            Vector2 ra = Proj(-(front - reinf.Advance) - depth * 0.5f, reinf.Lateral + halfW + 70f);
            MapText("Reinforcements", new Rect(ra.x - 130f * ts, ra.y - 14f * ts, 260f * ts, 28f * ts), 0.6f * ts, ReinfLine, AgeTextAnchor.MiddleCenter);

            // the enemy: their standard line, or the second card's zones mirrored on the far side
            if (enemyLayout == null)
            {
                MapCurve(new[] { Proj(front, -spanL), Proj(front, spanL) }, false, EnemyLine, 1.2f);
            }
            else
            {
                for (int i = 0; i < 3; i++)
                {
                    var z = enemyLayout.Zones[2 - i];
                    MapCurve(Corners(z, true), true, EnemyZone, 1.6f);
                    Vector2 at = Proj(front - z.Advance + depth * 0.5f, -z.Lateral + halfW + 70f);
                    MapText("Enemy zone " + (i + 1), new Rect(at.x - 130f * ts, at.y - 14f * ts, 260f * ts, 28f * ts), 0.62f * ts, EnemyLabel, AgeTextAnchor.MiddleCenter);
                }
            }
            HideRest3();
            return on3D ? FloorTopRootY() : Proj(0f, -spanL).y;
        }

        private static void MapCurve(Vector2[] pts, bool loop, Color c, float thickness)
        {
            if (!on3D) { Curve(pts, loop, c, thickness); return; }
            // a soft reflection under the floor: wide faint copies a little nearer the viewer, widest first
            var shifted = new Vector2[pts.Length];
            for (int i = 0; i < pts.Length; i++) shifted[i] = new Vector2(pts[i].x, pts[i].y + ReflectShift);
            for (int k = 0; k < ReflectWidth.Length; k++)
                Curve3(shifted, loop, new Color(c.r, c.g, c.b, c.a * ReflectAlpha[k]), thickness * ReflectWidth[k]);
            Curve3(pts, loop, c, thickness);
        }

        private const float ReflectShift = 34f; // plane units toward the viewer
        private static readonly float[] ReflectWidth = { 9f, 5f, 2.5f };
        private static readonly float[] ReflectAlpha = { 0.05f, 0.07f, 0.1f };

        private static void MapText(string text, Rect r, float size, Color c, AgeTextAnchor anchor)
        {
            if (on3D) Text3(text, r, size, c, anchor);
            else Text(text, r, size, c, anchor, false);
        }

        // ------------------------------------------------------------------ the 3D floor: a copy of the Advanced screen's 3D container

        private const float Label3Scale = 1.3f;   // labels lie on the tilted floor: a little larger to read the same
        private static bool on3D, floorFailed;
        private static AgeTransform floorRoot, plane, gridT;
        private static AgeScreen floorScreen;
        private static GameObject planeCurveTemplate;
        private static float pUnit, pcx, pcy;
        private static readonly List<AgePrimitiveCurve> curves3 = new List<AgePrimitiveCurve>();
        private static readonly List<AgePrimitiveLabel> labels3 = new List<AgePrimitiveLabel>();
        private static int c3, l3;
        private static Rect lastFit;

        /// <summary>
        /// Clone the 3D container of the Advanced battle setup (3D camera screen with the animated grid floor, blur and
        /// reflection) into this window, without its flotillas and trajectories.
        /// </summary>
        private static bool EnsureFloor()
        {
            if (!floor3D.Value || floorFailed) return false;
            if (floorRoot != null && floorRoot.transform.parent == RootT.transform)
            {
                if (!floorRoot.Visible) floorRoot.Visible = true;
                return true;
            }
            if (floorRoot != null) UnityEngine.Object.Destroy(floorRoot.gameObject);
            floorRoot = null;
            curves3.Clear();
            labels3.Clear();
            AgeTransform src = null;
            string from = null;
            foreach (var w in Resources.FindObjectsOfTypeAll<AdvancedEncounterPlayModalWindow>())
                if (w != null && w.Container3D != null && w.Container3D.GetComponent<AgeScreen>() != null) { src = w.Container3D; from = "Advanced setup"; break; }
            if (src == null)
                foreach (var w in Resources.FindObjectsOfTypeAll<BattleLoadingWindow>())
                    if (w != null && w.Container3D != null && w.Container3D.GetComponent<AgeScreen>() != null) { src = w.Container3D; from = "battle loading"; break; }
            if (src == null || src.GetComponentInChildren<EncounterPlayScreen3D>(true) == null)
            {
                floorFailed = true;
                Plugin.Log.LogWarning("Tactics screen: no 3D battle map to copy, using the drawn floor");
                return false;
            }
            var go = UnityEngine.Object.Instantiate(src.gameObject);
            go.name = "TacticsScreen3D";
            go.transform.SetParent(RootT.transform, false);
            floorScreen = go.GetComponent<AgeScreen>();
            floorRoot = go.GetComponent<AgeTransform>();
            var esp = go.GetComponentInChildren<EncounterPlayScreen3D>(true);
            plane = esp.AgeTransform;
            planeCurveTemplate = esp.Frame != null ? esp.Frame.gameObject : null;
            // the map keeps only its frame (a line template); unbound, it does nothing on its own
            foreach (Transform t in plane.transform)
                if (planeCurveTemplate == null || t.gameObject != planeCurveTemplate) UnityEngine.Object.Destroy(t.gameObject);
            // the blur and the sharp redraw make the reflection in the Advanced screen; drawn above this window the blur
            // would blur the whole menu, so both go and the lines draw their own soft reflection (MapCurve)
            foreach (var n in new[] { "Blur", "Redraw" })
            {
                var t = go.transform.Find(n);
                if (t != null) UnityEngine.Object.Destroy(t.gameObject);
            }
            esp.Frame = null;
            esp.FrameAnchor = null;
            esp.PlayerCitadelFeedback = esp.EnemyCitadelFeedback = null;
            esp.PlayerEncounterPlayContainers = new EncounterPlayContainer[0];
            esp.EnemyEncounterPlayContainers = new EncounterPlayContainer[0];
            if (planeCurveTemplate != null) planeCurveTemplate.GetComponent<AgeTransform>().Visible = false;
            else planeCurveTemplate = curveTemplate;
            var g = go.transform.Find("Grid");
            gridT = g != null ? g.GetComponent<AgeTransform>() : null;
            floorRoot.Visible = true;
            // a closed Advanced window leaves its container faded out (OnBeginHide plays its modifiers backwards), and the
            // copy keeps that state: rewind every modifier in the copy, then play them all in
            floorRoot.ResetAllModifiers(toStart: true, recursive: true, applyValue: true);
            floorRoot.StartAllModifiers(forward: true, recursive: true);
            var overlay = RootT.Screen as AgeScreen;
            Plugin.Log.LogInfo("Tactics screen: 3D floor copied from the " + from + " screen (sorting " + floorScreen.SortingOrder.ToString("0.0") +
                               ", window screen " + (overlay != null ? overlay.name + " " + overlay.SortingOrder.ToString("0.0") : "?") + ", grid " + (gridT != null) + ")");
            return true;
        }

        /// <summary>
        /// Fit the floor into 'r' (window coordinates) as seen through the 3D camera: the plane rectangle whose tilted
        /// image lies inside 'r'. False: no 3D floor, draw the flat one.
        /// </summary>
        private static bool FitFloor(Rect r)
        {
            if (!EnsureFloor()) return false;
            try
            {
                Vector2 tl = ToPlane(r.xMin, r.yMin), tr = ToPlane(r.xMax, r.yMin), bl = ToPlane(r.xMin, r.yMax), br = ToPlane(r.xMax, r.yMax);
                float x0 = Mathf.Max(tl.x, bl.x), x1 = Mathf.Min(tr.x, br.x), y0 = Mathf.Max(tl.y, tr.y), y1 = Mathf.Min(bl.y, br.y);
                if (!(x1 - x0 > 10f) || !(y1 - y0 > 10f))
                {
                    Plugin.Log.LogWarning("Tactics screen: the 3D floor does not fit the map area (" + tl + tr + bl + br + "), using the drawn floor");
                    floorFailed = true;
                    floorRoot.Visible = false;
                    return false;
                }
                pUnit = Mathf.Min((x1 - x0) / (2f * spanF), (y1 - y0) / (2f * spanL));
                float fw = 2f * spanF * pUnit, fh = 2f * spanL * pUnit;
                var fit = new Rect((x0 + x1 - fw) * 0.5f, y1 - fh, fw, fh); // near edge on the map area's bottom
                Set(plane, fit.x, fit.y, fit.width, fit.height);
                if (gridT != null) Set(gridT, fit.x, fit.y, fit.width, fit.height);
                pcx = fw * 0.5f;
                pcy = fh * 0.5f;
                if (fit != lastFit)
                {
                    lastFit = fit;
                    Plugin.Log.LogInfo("Tactics screen: 3D floor " + Fmt(fit) + " on the plane, " + pUnit.ToString("0.000") + " per battle unit, map area " + Fmt(r) +
                                       ", near corners at " + ToWindow(fit.x, fit.yMax) + ToWindow(fit.xMax, fit.yMax) + ", far " + ToWindow(fit.x, fit.y) + ToWindow(fit.xMax, fit.y));
                }
                return true;
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning("Tactics screen: 3D floor failed, using the drawn floor: " + e.Message);
                floorFailed = true;
                if (floorRoot != null) floorRoot.Visible = false;
                return false;
            }
        }

        /// <summary>Window point (units) to the 3D screen's plane coordinates.</summary>
        private static Vector2 ToPlane(float x, float y)
        {
            float k = GameTooltip.AgeUnitsPerPixel(RootT);
            Rect rootG = RootT.GetGlobalPosition();
            return floorScreen.CameraToLocalPoint(new Vector2((x + rootG.x) / k, (y + rootG.y) / k));
        }

        /// <summary>Plane point (the 3D screen's coordinates) to window units.</summary>
        private static Vector2 ToWindow(float x, float y)
        {
            float k = GameTooltip.AgeUnitsPerPixel(RootT);
            Rect rootG = RootT.GetGlobalPosition();
            Vector2 px = floorScreen.LocalToCameraPoint(new Vector2(x, y));
            return new Vector2(px.x * k - rootG.x, px.y * k - rootG.y);
        }

        private static float FloorTopRootY()
        {
            return ToWindow(plane.X + pcx, plane.Y).y;
        }

        private static void Curve3(Vector2[] pts, bool loop, Color c, float thickness)
        {
            int index = c3++;
            while (curves3.Count <= index) curves3.Add(null);
            var curve = curves3[index];
            if (curve == null)
            {
                if (planeCurveTemplate == null && (curveTemplate != null || FindCurveTemplate())) planeCurveTemplate = curveTemplate;
                if (planeCurveTemplate == null) return;
                var go = UnityEngine.Object.Instantiate(planeCurveTemplate);
                go.name = "TacticsScreenFloorCurve" + index;
                go.transform.SetParent(plane.transform, false);
                foreach (Transform t in go.transform) UnityEngine.Object.Destroy(t.gameObject);
                curve = go.GetComponent<AgePrimitiveCurve>();
                curves3[index] = curve;
                curve.AgeTransform.NoOverroll = true;
            }
            Set(curve.AgeTransform, 0f, 0f, plane.Width, plane.Height);
            curve.AgeTransform.Visible = true;
            curve.ClearPoints();
            foreach (var p in pts) curve.AddPoint(new AgePrimitiveCurve.CurvePoint { Position = p });
            curve.Loop = loop;
            curve.Thickness = baseThickness * thickness;
            curve.TintColor = c;
        }

        private static void Text3(string text, Rect r, float size, Color c, AgeTextAnchor anchor)
        {
            int index = l3++;
            while (labels3.Count <= index) labels3.Add(null);
            var label = labels3[index];
            if (label == null)
            {
                var template = window.AvailablePlayCardsCountLabel;
                if (template == null) return;
                var go = UnityEngine.Object.Instantiate(template.gameObject);
                go.name = "TacticsScreenFloorLabel" + index;
                go.transform.SetParent(plane.transform, false);
                foreach (Transform t in go.transform) UnityEngine.Object.Destroy(t.gameObject);
                label = go.GetComponent<AgePrimitiveLabel>();
                var lt = label.AgeTransform;
                lt.AttachTop = lt.AttachBottom = lt.AttachLeft = lt.AttachRight = false;
                lt.NoOverroll = true;
                if (lt.LocalMatrix) { lt.UniformScale = 1f; lt.LocalMatrix = false; }
                label.DisableAutoLocalize = true;
                label.AutoTruncate = false;
                label.AdjustWidthToContent = false;
                label.AdjustHeightToContent = false;
                label.WordWrap = false;
                labels3[index] = label;
            }
            var at = label.AgeTransform;
            at.Visible = true;
            if (label.Alignement != anchor) label.Alignement = anchor;
            if (baseFontSize <= 0) baseFontSize = label.FontSize != 0 ? label.FontSize : (label.Font != null ? label.Font.DefaultFontSize : 24);
            int fs = Mathf.Max(8, Mathf.RoundToInt(baseFontSize * size));
            if (label.FontSize != fs) label.FontSize = fs;
            Set(at, r.x, r.y, r.width, r.height);
            AgeText.Set(label, text);
            label.TintColor = c;
        }

        private static void HideRest3()
        {
            for (int i = c3; i < curves3.Count; i++) if (curves3[i] != null && curves3[i].AgeTransform.Visible) curves3[i].AgeTransform.Visible = false;
            for (int i = l3; i < labels3.Count; i++) if (labels3[i] != null && labels3[i].AgeTransform.Visible) labels3[i].AgeTransform.Visible = false;
        }

        private static IEnumerable<DeploymentLayouts.Spec> Specs(DeploymentLayouts.Layout l, DeploymentLayouts.Spec reinf)
        {
            foreach (var z in l.Zones) yield return z;
            yield return reinf;
        }

        /// <summary>Zone outline; 'mirrored' for the enemy's side (their forward and right are our backward and left).</summary>
        private static Vector2[] Corners(DeploymentLayouts.Spec s, bool mirrored)
        {
            float front = DeploymentLayouts.ShownFront, d = DeploymentLayouts.Depth, hw = DeploymentLayouts.Width * 0.5f;
            float a = s.Angle * Mathf.Deg2Rad;
            Vector2 zf = new Vector2(Mathf.Cos(a), Mathf.Sin(a)), zr = new Vector2(-Mathf.Sin(a), Mathf.Cos(a));
            Vector2 fm = new Vector2(-(front - s.Advance), s.Lateral);
            Vector2[] c = { fm - zr * hw, fm + zr * hw, fm + zr * hw - zf * d, fm - zr * hw - zf * d };
            var p = new Vector2[4];
            for (int i = 0; i < 4; i++) p[i] = mirrored ? Proj(-c[i].x, -c[i].y) : Proj(c[i].x, c[i].y);
            return p;
        }

        // ------------------------------------------------------------------ selection frames on the cards

        private static readonly Color OwnFrame = new Color(1f, 0.6f, 0.2f, 1f);
        private static readonly Color EnemyFrame = new Color(1f, 0.3f, 0.25f, 1f);

        private static readonly Vector2[] box = new Vector2[4];

        /// <summary>Selection frames: drawn again only when the selection or the cards' places change.</summary>
        private static void DrawHighlights()
        {
            float sig = 0f;
            int found = 0;
            if (own != null || enemy != null)
                foreach (var kv in cardRects)
                {
                    var d = PlayOf(kv.Value.GuiBattlePlaySlot);
                    bool isOwn = Same(d, own), isEnemy = Same(d, enemy);
                    if (!isOwn && !isEnemy) continue;
                    found++;
                    sig += (kv.Key.x * 3f + kv.Key.y * 7f + kv.Key.width) * found + (isOwn ? 11f : 13f);
                }
            sig += found * 1000f;
            if (sig == highlightSig) return;
            highlightSig = sig;
            ci = reservedCurves;
            li = reservedLabels;
            if (found > 0)
                foreach (var kv in cardRects)
                {
                    var d = PlayOf(kv.Value.GuiBattlePlaySlot);
                    bool isOwn = Same(d, own), isEnemy = Same(d, enemy);
                    if (!isOwn && !isEnemy) continue;
                    Rect r = kv.Key;
                    const float k = 2f;
                    box[0] = new Vector2(r.xMin - k, r.yMin - k); box[1] = new Vector2(r.xMax + k, r.yMin - k);
                    box[2] = new Vector2(r.xMax + k, r.yMax + k); box[3] = new Vector2(r.xMin - k, r.yMax + k);
                    Curve(box, true, isOwn ? OwnFrame : EnemyFrame, 0.45f);
                }
            HideRest();
        }

        // ------------------------------------------------------------------ log

        private static void LogSelection()
        {
            Plugin.Log.LogInfo("TACTICS screen: own " + (own != null ? DeploymentLayouts.PlayName(own) : "none") +
                               ", enemy " + (enemy != null ? DeploymentLayouts.PlayName(enemy) : "none") + ", card scale " + scale.ToString("0.00"));
        }

        /// <summary>Once per session: the window's layout tree, to place things against the real prefab.</summary>
        private static void Dump()
        {
            var sb = new StringBuilder("TACTICS screen layout:\n");
            Rect rootG = RootT.GetGlobalPosition();
            sb.Append("  root ").Append(RootT.name).Append(' ').Append(Fmt(rootG)).Append(", pixels/unit ").Append((1f / GameTooltip.AgeUnitsPerPixel(RootT)).ToString("0.000")).Append('\n');
            DumpNode(sb, RootT, 1);
            foreach (var s3 in Resources.FindObjectsOfTypeAll<EncounterPlayScreen3D>())
            {
                if (s3 == null) continue;
                sb.Append("  3D map ").Append(s3.name).Append(Components(s3.gameObject)).Append(", PositionInViewport ").Append(s3.PositionInViewport)
                  .Append(", rect ").Append(Fmt(s3.AgeTransform.GetGlobalPosition())).Append('\n');
                Fields(sb, s3, "    ");
                var scr = s3.AgeTransform.Screen as AgeScreen;
                if (scr != null)
                {
                    sb.Append("    screen ").Append(scr.name).Append(" mode ").Append(scr.CurrentGuiMode)
                      .Append(", 3D offset ").Append(scr.GuiTechnique3DCameraSettings.Offset3D).Append(", rotation ").Append(scr.GuiTechnique3DCameraSettings.Rotation3D.eulerAngles)
                      .Append(", pixel ratio ").Append(scr.GuiTechnique3DCameraSettings.PixelRatio).Append('\n');
                    Fields(sb, scr, "      ");
                }
                sb.Append("    parents:");
                for (var t = s3.transform.parent; t != null; t = t.parent) sb.Append(" < ").Append(t.name).Append(Components(t.gameObject));
                sb.Append('\n');
                if (s3.transform.parent != null) { sb.Append("    Container3D tree:\n"); DumpTree(sb, s3.transform.parent, 3); }
                break;
            }
            Plugin.Log.LogInfo(sb.ToString());
        }

        private static void DumpNode(StringBuilder sb, AgeTransform t, int depth)
        {
            if (depth > 6) return;
            foreach (var c in t.Children)
            {
                if (c == null || c.name.StartsWith("TacticsScreen")) continue;
                sb.Append(' ', depth * 2).Append(c.name).Append(c.Visible ? "" : " (hidden)").Append(' ').Append(Fmt(c.GetGlobalPosition()));
                if (c.GetComponent<BattlePlayCard>() != null) { sb.Append(" [card]\n"); continue; }
                var b = c.GetComponent<AgeControlButton>();
                if (b != null && !string.IsNullOrEmpty(b.OnActivateMethod)) sb.Append(" button ").Append(b.OnActivateMethod);
                var l = c.GetComponent<AgePrimitiveLabel>();
                if (l != null && !string.IsNullOrEmpty(l.Text)) sb.Append(" \"").Append(l.Text.Length > 40 ? l.Text.Substring(0, 40) : l.Text).Append('"');
                sb.Append('\n');
                DumpNode(sb, c, depth + 1);
            }
        }

        private static void DumpTree(StringBuilder sb, Transform t, int depth)
        {
            if (depth > 7) return;
            foreach (Transform c in t)
            {
                var at = c.GetComponent<AgeTransform>();
                sb.Append(' ', depth * 2).Append(c.name).Append(at != null && !at.Visible ? " (hidden)" : "");
                if (at != null) sb.Append(' ').Append(at.X.ToString("0")).Append(',').Append(at.Y.ToString("0")).Append(' ').Append(at.Width.ToString("0")).Append('x').Append(at.Height.ToString("0"));
                sb.Append(Components(c.gameObject)).Append('\n');
                if (c.GetComponent<EncounterPlayContainer>() != null) continue;
                DumpTree(sb, c, depth + 1);
            }
        }

        private static void Fields(StringBuilder sb, object o, string indent)
        {
            for (var type = o.GetType(); type != null && type != typeof(MonoBehaviour); type = type.BaseType)
                foreach (var f in type.GetFields(System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.DeclaredOnly))
                {
                    object v;
                    try { v = f.GetValue(o); } catch { continue; }
                    if (v == null || v is System.Collections.ICollection) continue;
                    var uo = v as UnityEngine.Object;
                    string text = uo != null ? uo.name + " (" + uo.GetType().Name + ")" : v.ToString();
                    if (text.Length > 80) text = text.Substring(0, 80);
                    sb.Append(indent).Append(type.Name).Append('.').Append(f.Name).Append(" = ").Append(text).Append('\n');
                }
        }

        private static string Components(GameObject go)
        {
            var sb = new StringBuilder(" [");
            foreach (var mb in go.GetComponents<Component>())
            {
                if (mb == null || mb is Transform || mb is AgeTransform) continue;
                sb.Append(mb.GetType().Name);
                var img = mb as AgePrimitiveImage;
                if (img != null && img.Image != null) sb.Append('=').Append(img.Image.name);
                sb.Append(' ');
            }
            return sb.Append(']').ToString();
        }

        private static string Fmt(Rect r)
        {
            return "(" + r.x.ToString("0") + "," + r.y.ToString("0") + " " + r.width.ToString("0") + "x" + r.height.ToString("0") + ")";
        }
    }
}
