using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;

namespace TacticalCombat
{
    /// <summary>
    /// Every ship tooltip of the game (battle setup, fleets, designs, battle ships: the targets are GuiShip,
    /// GuiShipDesign and GuiBattleShip) gets a "Modules" box attached to its right: every installed module, a module
    /// fitted several times as "name x N". Grouped weapons, squadrons, defence, support.
    /// </summary>
    internal static class ShipTooltipModules
    {
        private static GuiTooltipWindow window;
        private static List<string> lines;
        private static GUIStyle lineStyle, headStyle, catStyle;

        [HarmonyPatch(typeof(GuiTooltipWindow), nameof(GuiTooltipWindow.Bind))]
        private static class Bind
        {
            private static void Postfix(GuiTooltipWindow __instance, AgeTooltip tooltip)
            {
                anyWindow = __instance;
                window = null;
                lines = null;
                try
                {
                    var target = tooltip != null ? tooltip.Target : null;
                    ShipDesign design = null;
                    if (target is GuiShip) design = ((GuiShip)target).ShipDesign;
                    else if (target is GuiShipDesign) design = ((GuiShipDesign)target).ShipDesign;
                    else if (target is GuiBattleShip) design = ((GuiBattleShip)target).ShipDesign;
                    if (design == null) return;
                    lines = Lines(design);
                    Ship ship = target is GuiShip ? ((GuiShip)target).Ship : target is GuiBattleShip && ((GuiBattleShip)target).ShipData != null ? ((GuiBattleShip)target).ShipData.Ship : null;
                    TitleSuffix(__instance, ship);
                    var officers = TacticalCombat.Officers.Of(ship);
                    if (officers != null && officers.Count > 0)
                    {
                        lines = new List<string>(lines);
                        lines.Add(Header + "Officers");
                        foreach (var o in officers) lines.Add(TacticalCombat.Officers.Title(o));
                    }
                    if (lines.Count > 0) window = __instance;
                }
                catch (System.Exception e) { Plugin.Log.LogWarning("ShipTooltipModules: " + e.Message); }
            }
        }

        /// <summary>The ship's honorific and escort note (Ship Log) after its name in the tooltip's title.</summary>
        private static void TitleSuffix(GuiTooltipWindow w, Ship ship)
        {
            RestoreTitle();
            if (ship == null) return;
            string title = GuiShip.GetTitle(ship);
            if (string.IsNullOrEmpty(title)) return;
            string shown = ShipLog.TooltipTitle(ship, string.IsNullOrEmpty(ship.UserName) ? title + RevisionTitles.Suffix(ship.ShipDesign) : title);
            if (shown == title) return;
            string withRevision = title + RevisionTitles.Suffix(ship.ShipDesign); // unnamed ships show their revision
            foreach (var l in w.GetComponentsInChildren<AgePrimitiveLabel>(true))
            {
                if (l.Text != title && l.Text != withRevision) continue;
                l.DisableAutoLocalize = true;
                // one line, never wrapped (a second line grew up into the ship picture); smaller font if it is too long
                titleLabel = l;
                titleSize = l.FontSize;
                titleWrap = l.WordWrap;
                l.WordWrap = false;
                try
                {
                    // the label's size: FontSize 0 means the font's default
                    int baseSize = l.FontSize > 0 ? l.FontSize : (l.Font != null ? l.Font.DefaultFontSize : 0);
                    float avail = l.AgeTransform.Width, was = l.ComputeTextWidth(title), measured = l.ComputeTextWidth(shown);
                    // the measurement stops short on the new text (the quotation marks), so the width is also estimated
                    // from the name's own width per character; the larger of the two counts
                    float estimate = title.Length > 0 ? was / title.Length * shown.Length : measured;
                    float need = Mathf.Max(measured, estimate);
                    if (baseSize > 0 && avail > 1f && need > avail * 0.95f)
                    {
                        l.FontSize = Mathf.Max(Mathf.RoundToInt(baseSize * 0.45f), Mathf.FloorToInt(baseSize * avail * 0.95f / need));
                    }
                    if (!loggedFit) { loggedFit = true; Plugin.Log.LogInfo("ShipTooltipModules: title width " + avail.ToString("0") + ", text measured " + measured.ToString("0") + " / estimated " + estimate.ToString("0") + " (name alone " + was.ToString("0") + "), font " + baseSize + " -> " + l.FontSize); }
                }
                catch { }
                l.Text = shown;
                break;
            }
        }

        private static AgePrimitiveLabel titleLabel;
        private static int titleSize;
        private static bool titleWrap, loggedFit;

        /// <summary>The title label is reused by every tooltip: back to its own font size and wrapping.</summary>
        private static void RestoreTitle()
        {
            if (titleLabel != null) { try { titleLabel.FontSize = titleSize; titleLabel.WordWrap = titleWrap; } catch { } }
            titleLabel = null;
        }

        [HarmonyPatch(typeof(GuiTooltipWindow), nameof(GuiTooltipWindow.Unbind))]
        private static class Unbind
        {
            private static void Postfix() { window = null; lines = null; anyWindow = null; RestoreTitle(); }
        }

        // ------------------------------------------------------------------ tooltips above the mod's battle controls

        private static GuiTooltipWindow anyWindow;
        private static Rect boxRect;
        private static Rect cover;
        private static int coverFrame = -1;

        /// <summary>
        /// The game's tooltip (any) and the modules box beside it, in IMGUI pixels; zero when none shows. The game's
        /// tooltips are drawn under every IMGUI control, so the mod's battle controls that overlap one step aside
        /// (are not drawn) while it shows.
        /// </summary>
        internal static Rect Cover
        {
            get
            {
                if (coverFrame == Time.frameCount) return cover;
                coverFrame = Time.frameCount;
                cover = new Rect(0, 0, 0, 0);
                try
                {
                    var t = anyWindow != null ? anyWindow.AgeTransform : null;
                    if (t == null || !t.Visible || !anyWindow.gameObject.activeInHierarchy) return cover;
                    cover = TooltipScreenRect(t);
                    if (window == anyWindow && boxRect.width > 0f)
                    {
                        float x0 = Mathf.Min(cover.x, boxRect.x), y0 = Mathf.Min(cover.y, boxRect.y);
                        cover = Rect.MinMaxRect(x0, y0, Mathf.Max(cover.xMax, boxRect.xMax), Mathf.Max(cover.yMax, boxRect.yMax));
                    }
                }
                catch { cover = new Rect(0, 0, 0, 0); }
                return cover;
            }
        }

        /// <summary>True when a game tooltip shows over this screen rectangle.</summary>
        internal static bool Covered(Rect r)
        {
            var c = Cover;
            return c.width > 0f && c.Overlaps(r);
        }

        private static readonly Dictionary<ShipDesign, List<string>> cache = new Dictionary<ShipDesign, List<string>>();

        private static List<string> Lines(ShipDesign design)
        {
            List<string> result;
            if (cache.TryGetValue(design, out result)) return result;
            var counts = new Dictionary<string, int>();
            var order = new List<KeyValuePair<int, string>>();
            if (design.Layout != null && design.Layout.Slots != null)
                foreach (var slot in design.Layout.Slots)
                {
                    var md = slot != null ? slot.ModuleDefinition : null;
                    if (md == null) continue;
                    string name = WeaponPlanning.LocalizedName(md.Name.ToString());
                    if (name.StartsWith("Escort: ")) name = name.Substring(8); // under its own ESCORT header
                    if (name.StartsWith("Pack Lead: ")) name = name.Substring(11); // under PACK LEAD
                    int n;
                    if (counts.TryGetValue(name, out n)) { counts[name] = n + 1; continue; }
                    counts[name] = 1;
                    order.Add(new KeyValuePair<int, string>(Rank(md), name));
                }
            order.Sort((a, b) => a.Key != b.Key ? a.Key.CompareTo(b.Key) : string.CompareOrdinal(a.Value, b.Value));
            // a category header ("\u0001" prefix) before each group
            result = new List<string>();
            int last = -1;
            foreach (var kv in order)
            {
                if (kv.Key != last) { result.Add(Header + Categories[kv.Key]); last = kv.Key; }
                result.Add(kv.Value + (counts[kv.Value] > 1 ? "  x " + counts[kv.Value] : ""));
            }
            if (cache.Count > 200) cache.Clear();
            cache[design] = result;
            return result;
        }

        private const string Header = "\u0001";
        private static readonly string[] Categories = { "Weapons", "Flak", "Squadrons", "Defence", "Support", "Escort", "Other", "Pack Lead" };

        private static int Rank(ModuleDefinition md)
        {
            if (md is WeaponModuleDefinition) return ((WeaponModuleDefinition)md).Type == WeaponType.Flack ? 1 : 0;
            if (md is SquadronModuleDefinition) return 2;
            if (md.Name.ToString().StartsWith("ModuleEscort")) return md.Name.ToString().Contains(EscortXml.PackTarget + "T") ? 7 : 5;
            string c = md.Category.ToString();
            return c == "Defense" ? 3 : c == "Support" ? 4 : 6;
        }

        /// <summary>Draw the box next to the game's tooltip window while it shows a ship (from Plugin.OnGUI).</summary>
        internal static void OnGUI()
        {
            if (window == null || lines == null || Event.current.type != EventType.Repaint) return;
            AgeTransform t;
            try
            {
                t = window.AgeTransform;
                if (t == null || !t.Visible || !window.gameObject.activeInHierarchy) return;
            }
            catch { return; }
            if (lineStyle == null)
            {
                lineStyle = new GUIStyle(GUI.skin.label) { fontSize = 17, wordWrap = false, clipping = TextClipping.Clip, alignment = TextAnchor.MiddleLeft, padding = new RectOffset(0, 0, 0, 0) };
                headStyle = new GUIStyle(GUI.skin.label) { fontSize = 18, fontStyle = FontStyle.Bold, alignment = TextAnchor.MiddleLeft, padding = new RectOffset(0, 0, 0, 0) };
                catStyle = new GUIStyle(headStyle) { fontSize = 15 };
                catStyle.normal.textColor = new Color(0.75f, 0.85f, 1f);
            }
            Rect r = TooltipScreenRect(t);
            if (r.width < 10f) return;
            const float w = 340f, lineH = 25f, catH = 28f, pad = 12f;
            float h = pad + 30f;
            foreach (var l in lines) h += l.StartsWith(Header) ? catH : lineH;
            h += pad;
            float x = r.xMax + 4f;
            if (x + w > Screen.width) x = r.x - 4f - w;
            float y = Mathf.Clamp(r.y, 0f, Mathf.Max(0f, Screen.height - h));
            var hb = HeadingBox.Avoid;
            if (hb.width > 0f && new Rect(x, y, w, h).Overlaps(hb) && hb.y - 6f - h >= 0f) y = Mathf.Min(y, hb.y - 6f - h);
            var box = new Rect(x, y, w, Mathf.Min(h, Screen.height - y));
            boxRect = box;
            GameSkin.Box(box);
            GUI.Label(new Rect(x + pad, y + pad, w - 2f * pad, 28f), "MODULES", headStyle);
            float ly = y + pad + 30f;
            foreach (var l in lines)
            {
                bool cat = l.StartsWith(Header);
                float lh = cat ? catH : lineH;
                if (ly + lh > box.yMax) break;
                if (cat) GUI.Label(new Rect(x + pad, ly + 4f, w - 2f * pad, lh - 4f), l.Substring(Header.Length).ToUpperInvariant(), catStyle);
                else GUI.Label(new Rect(x + pad + 10f, ly, w - 2f * pad - 10f, lh), l, lineStyle);
                ly += lh;
            }
        }

        /// <summary>The tooltip window's visible rectangle in screen pixels (IMGUI, top-left origin).</summary>
        // ------------------------------------------------------------------ tooltips off the heading box

        [HarmonyPatch(typeof(Amplitude.Unity.Gui.GuiTooltipController), "UpdateTooltipPosition")]
        private static class AfterPlace
        {
            private static void Postfix(Amplitude.Unity.Gui.GuiTooltipController __instance)
            {
                try
                {
                    var w = __instance.CurrentTooltipWindow;
                    if (w != null) KeepOff(w.AgeTransform, HeadingBox.Avoid);
                }
                catch { }
            }
        }

        /// <summary>
        /// Moves a game tooltip off one of the mod's IMGUI panels (which would draw over it): above the panel if it
        /// fits there, else beside it (right, or left).
        /// </summary>
        internal static void KeepOff(AgeTransform t, Rect avoid)
        {
            if (t == null || avoid.width <= 0f) return;
            Rect r = TooltipScreenRect(t);
            if (r.width <= 0f || !r.Overlaps(avoid)) return;
            const float gap = 6f;
            float dx = 0f, dy = 0f;
            if (avoid.y - gap - r.height >= 0f) dy = avoid.y - gap - r.yMax;
            else if (avoid.xMax + gap + r.width <= Screen.width) dx = avoid.xMax + gap - r.x;
            else dx = avoid.x - gap - r.xMax;
            float k = GameTooltip.AgeUnitsPerPixel(t);
            t.X += dx * k;
            t.Y += dy * k;
            if (!loggedKeepOff) { loggedKeepOff = true; Plugin.Log.LogInfo("ShipTooltipModules: a game tooltip moved off the heading box by " + dx.ToString("0") + ", " + dy.ToString("0") + " px"); }
        }

        private static bool loggedKeepOff;

        private static Rect TooltipScreenRect(AgeTransform t)
        {
            Rect g = t.GetGlobalPosition();
            float k = GameTooltip.AgeUnitsPerPixel(t);
            float s = t.LocalMatrix ? t.UniformScale : 1f;
            float w = g.width * s, h = g.height * s;
            float x = g.x, y = g.y;
            if (Mathf.Abs(s - 1f) > 0.001f)
            {
                if (t.PivotMode == AgePivotMode.BOTTOM_LEFT) y = g.y + g.height * (1f - s);
                else { x = g.x + g.width * (1f - s) * 0.5f; y = g.y + g.height * (1f - s) * 0.5f; }
            }
            return new Rect(x / k, y / k, w / k, h / k);
        }

        internal static void Clear() { cache.Clear(); }
    }
}
