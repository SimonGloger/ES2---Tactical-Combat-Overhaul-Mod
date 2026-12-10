using BepInEx.Configuration;
using UnityEngine;

namespace TacticalCombat
{
    /// <summary>
    /// The game's bottom bar in battle: the clock (BattleScreen.BattleDiskPanel) and the two sides' ship counts
    /// (BattleStateGroupPanelLeft/Right). The ship counts are moved in next to the clock, twice the screen-border
    /// margin away from it; the clock's screen rect is used to place the heading box above it.
    /// </summary>
    internal static class BattleBar
    {
        private const float BorderMargin = 16f;
        private static BattleScreen screen;
        private static int nextSearch;

        private static BattleScreen Screen_()
        {
            if (screen != null) return screen;
            if (Time.frameCount < nextSearch) return null;
            nextSearch = Time.frameCount + 60;
            screen = Object.FindObjectOfType<BattleScreen>();
            return screen;
        }

        /// <summary>The clock on screen (IMGUI pixels), or an empty rect.</summary>
        internal static Rect ClockRect()
        {
            var s = Screen_();
            if (s == null || s.BattleDiskPanel == null) return new Rect(0, 0, 0, 0);
            var at = s.BattleDiskPanel.AgeTransform;
            if (at == null || !at.IsVisibleInHierarchy()) return new Rect(0, 0, 0, 0);
            Rect g = at.GetGlobalPosition();
            float k = GameTooltip.AgeUnitsPerPixel(at);
            return new Rect(g.x / k, g.y / k, g.width / k, g.height / k);
        }

        /// <summary>Gap in pixels between the heading box and the top of the clock's visible elements.</summary>
        internal const float HeadingGap = 4f;
        private static ConfigEntry<float> headingDrop;

        internal static void Init(ConfigFile config)
        {
            headingDrop = config.Bind("UI", "HeadingBoxDrop", 56f,
                "How far (pixels at 1440 screen height, scaled) the heading box sits below the top of the battle clock's panel, which " +
                "reaches higher than the clock's drawn face. It never goes below the top of the ship-count panels beside the clock. 0 = the panel top (the old place).");
        }

        /// <summary>
        /// Where the heading box's bottom edge goes: the clock panel's top, lowered by HeadingBoxDrop (the panel's rect
        /// starts well above its drawn face), but never into the ship-count panels beside the clock.
        /// </summary>
        internal static float HeadingBottom(Rect clock, float top)
        {
            float drop = headingDrop != null ? Mathf.Max(0f, headingDrop.Value) * Screen.height / 1440f : 0f;
            float bottom = Mathf.Max(top, clock.y + drop);
            float side = SideTop();
            if (side < bottom) bottom = Mathf.Max(top, side);
            return bottom - HeadingGap;
        }

        private static float sideTop = float.MaxValue;
        private static int sideTopFrame = -1000;

        /// <summary>Top of the visible elements of the two ship-count panels beside the clock (re-measured once a second).</summary>
        private static float SideTop()
        {
            if (Time.frameCount - sideTopFrame <= 60) return sideTop;
            sideTopFrame = Time.frameCount;
            sideTop = float.MaxValue;
            try
            {
                var s = Screen_();
                if (s == null) return sideTop;
                foreach (var p in new GuiPanel[] { s.BattleStateGroupPanelLeft, s.BattleStateGroupPanelRight })
                {
                    if (p == null || p.AgeTransform == null || !p.AgeTransform.IsVisibleInHierarchy()) continue;
                    float k = GameTooltip.AgeUnitsPerPixel(p.AgeTransform);
                    float keep = visibleTop;
                    visibleTop = float.MaxValue;
                    LeafTop(p.AgeTransform, k, 0);
                    sideTop = Mathf.Min(sideTop, visibleTop);
                    visibleTop = keep;
                }
                if (!loggedSide) { loggedSide = true; Plugin.Log.LogInfo("Battle bar: ship-count panels' visible top " + (sideTop < float.MaxValue ? sideTop.ToString("0") : "none")); }
            }
            catch (System.Exception e) { Plugin.Log.LogWarning("Battle bar: side top: " + e.Message); sideTop = float.MaxValue; }
            return sideTop;
        }

        private static bool loggedSide;
        private static float visibleTop;
        private static int visibleTopFrame = -1000;
        private static bool loggedTop;

        /// <summary>
        /// The clock rect and, in 'top', where its visible elements start (the panel's own rect reaches higher than
        /// its buttons): the highest visible leaf element inside the clock panel, re-measured once a second.
        /// </summary>
        internal static Rect ClockRect(out float top)
        {
            Rect r = ClockRect();
            top = r.y;
            if (r.width <= 0f) return r;
            if (Time.frameCount - visibleTopFrame > 60)
            {
                visibleTopFrame = Time.frameCount;
                visibleTop = float.MaxValue;
                try
                {
                    var at = Screen_().BattleDiskPanel.AgeTransform;
                    float k = GameTooltip.AgeUnitsPerPixel(at);
                    LeafTop(at, k, 0);
                    if (!loggedTop)
                    {
                        loggedTop = true;
                        Plugin.Log.LogInfo("Battle bar: clock rect " + r + ", visible top " + visibleTop.ToString("0") + ", screen " + Screen.width + "x" + Screen.height);
                    }
                }
                catch (System.Exception e) { Plugin.Log.LogWarning("Battle bar: clock top: " + e.Message); visibleTop = float.MaxValue; }
            }
            if (visibleTop < float.MaxValue && visibleTop > r.y && visibleTop < r.yMax) top = visibleTop;
            return r;
        }

        private static void LeafTop(AgeTransform at, float k, int depth)
        {
            if (at == null || depth > 12 || !at.Visible) return;
            var kids = at.Children;
            bool leaf = true;
            if (kids != null)
                foreach (var c in kids)
                    if (c != null && c.Visible) { leaf = false; LeafTop(c, k, depth + 1); }
            if (!leaf) return;
            Rect g = at.GetGlobalPosition();
            if (g.width < 2f || g.height < 2f) return;
            visibleTop = Mathf.Min(visibleTop, g.y / k);
        }

        /// <summary>Every frame during a battle: keep the ship counts next to the clock.</summary>
        internal static void Update()
        {
            if (ClientReplay.Active == null) { screen = null; return; }
            var s = Screen_();
            if (s == null || s.BattleDiskPanel == null) return;
            try
            {
                var disk = s.BattleDiskPanel.AgeTransform;
                if (disk == null || !disk.IsVisibleInHierarchy()) return;
                Rect d = disk.GetGlobalPosition();
                float gap = 2f * BorderMargin * GameTooltip.AgeUnitsPerPixel(disk);
                Place(s.BattleStateGroupPanelLeft, d.x - gap, true);
                Place(s.BattleStateGroupPanelRight, d.xMax + gap, false);
            }
            catch (System.Exception e)
            {
                Plugin.Log.LogWarning("Battle bar: " + e.Message);
                screen = null;
                nextSearch = Time.frameCount + 600;
            }
        }

        /// <summary>Moves a panel so its right edge (left side) or left edge (right side) sits at 'edge' (global Age units).</summary>
        private static void Place(GuiPanel panel, float edge, bool leftSide)
        {
            if (panel == null) return;
            var at = panel.AgeTransform;
            if (at == null) return;
            Rect g = at.GetGlobalPosition();
            float wantGlobal = leftSide ? edge - g.width : edge;
            float delta = wantGlobal - g.x;
            if (Mathf.Abs(delta) < 0.5f) return;
            if (at.AttachLeft) at.AttachLeft = false;
            if (at.AttachRight) at.AttachRight = false;
            at.X = at.X + delta;
        }
    }
}
