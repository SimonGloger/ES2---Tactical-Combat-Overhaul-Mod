using System.Collections.Generic;
using UnityEngine;

namespace TacticalCombat
{
    /// <summary>
    /// Ship designer: the "Ship Sector Defences" box below Ship Statistics, built by cloning the game's own Ship
    /// Statistics box (same background, title style and fonts), with the 8 sector slot buttons placed inside it as
    /// four labelled pairs (front, rear, port, starboard) and each sector's shield and health below its pair.
    ///  - The clone is put into the slot buttons' parent, just before the slot container, so the game draws it
    ///    under the buttons (AGE draws siblings in order).
    ///  - Layout is in the clone's own (unscaled) units; it is scaled like the Ship Statistics box.
    /// </summary>
    internal static class SectorBox
    {
        private class Entry { public string Name; public ShipDesignBasePanel Panel; }

        /// <summary>Sector slot buttons in the designer, re-placed each frame into the box.</summary>
        private static readonly Dictionary<AgeTransform, Entry> items = new Dictionary<AgeTransform, Entry>();

        private static AgeTransform box, source, container;
        private static AgePrimitiveLabel title;
        private static readonly AgePrimitiveLabel[] names = new AgePrimitiveLabel[6], values = new AgePrimitiveLabel[6];
        private static readonly List<KeyValuePair<AgeTransform, float>> stretch = new List<KeyValuePair<AgeTransform, float>>(); // full-height layers, margin
        private static float contentTop, lineH;
        private static bool failed, reported;

        /// <summary>On-screen size (font size x scales) of the box title and of the sector names; 0 until built.</summary>
        internal static float TitlePx { get { return title != null && title.FontSize > 0 ? title.FontSize * Scale : 0f; } }
        internal static float NamePx { get { return names[0] != null && names[0].FontSize > 0 ? names[0].FontSize * HullRules.BoxTextScale * NameScale * Scale : 0f; } }

        /// <summary>The box as drawn (GUI pixels, y down), when it is shown.</summary>
        internal static bool ScreenRect(out Rect r)
        {
            r = new Rect();
            if (box == null || !box.Visible || !box.gameObject.activeInHierarchy) return false;
            Rect g = box.GetGlobalPosition();
            float k = GameTooltip.AgeUnitsPerPixel(box);
            float s = box.LocalMatrix ? box.UniformScale : 1f;
            r = new Rect((g.xMax - g.width * s) / k, g.y / k, g.width * s / k, g.height * s / k); // top-right pivot
            return true;
        }

        /// <summary>A new designer show: try to build again if an earlier attempt failed, and report once why nothing shows.</summary>
        internal static void Retry() { failed = false; reported = false; }

        private static void Report(string why)
        {
            if (reported) return;
            reported = true;
            Plugin.Log.LogInfo("HullRules: sector defence box not shown: " + why);
        }

        // Grid position of each sector (index as in HullRulesXml.Sectors: N, E, S, W): column, row.
        private static readonly int[] col = { 1, 1, 0, 0, 0, 1 }, row = { 0, 1, 0, 1, 2, 2 };
        private static readonly string[] sectorNames = { "Bow", "Starboard", "Stern", "Port", "Deck", "Keel" };

        internal static bool IsSectorSlot(string name)
        {
            return name.StartsWith(HullRulesXml.SectorSlotPrefix) && name.Length >= HullRulesXml.SectorSlotPrefix.Length + 2;
        }

        /// <summary>Called for every slot button the designer places. Returns true for sector slots (position set).</summary>
        internal static bool Place(ShipDesignBasePanel panel, AgeTransform item, string name, ref Vector2 pos)
        {
            if (!IsSectorSlot(name)) { items.Remove(item); return false; }
            items[item] = new Entry { Name = name, Panel = panel };
            Vector2 p;
            float size;
            if (panel == HullRules.CurrentDesigner && SlotCentre(item, name, out p, out size)) pos = p;
            return true;
        }

        // ------------------------------------------------------------------ per frame

        internal static void Refresh()
        {
            var designer = HullRules.CurrentDesigner;
            var stats = HullRules.StatsBox;
            if (designer == null) return;
            if (stats == null) { if (designer.Shown) Report("Ship Statistics box not found"); return; }
            bool shown = designer.Shown && stats.gameObject.activeInHierarchy;
            if (box != null && (source != stats || container != designer.ShipDesignSlotItemsContainer)) { Object.Destroy(box.gameObject); box = null; }
            if (!shown) { if (box != null) box.Visible = false; return; }
            if (box == null && !failed) Build(stats, designer.ShipDesignSlotItemsContainer);
            if (box == null) { Report("build failed"); return; }

            var design = designer.GuiShipDesign != null ? designer.GuiShipDesign.ShipDesign : null;
            if (design == null || design.Ship == null) { box.Visible = false; Report("no design loaded yet"); return; }
            box.Visible = true;
            Layout(stats);
            // totals change only when modules change: rebuild a few times a second, not every frame
            // totals are recomputed only when the fitted modules change (a hash, no allocation), or every 2 s for stat changes
            if (Time.frameCount % 15 == 0 || design.Ship != textsFor)
            {
                int hash = OffenseBox.DesignHash(design.Ship);
                if (design.Ship != textsFor || hash != textsHash || Time.frameCount - textsFrame >= 120)
                {
                    textsFor = design.Ship; textsHash = hash; textsFrame = Time.frameCount;
                    Texts(SectorDefense.Build(design.Ship));
                }
            }

            dead.Clear();
            foreach (var kv in items)
            {
                var item = kv.Key;
                if (item == null) { dead.Add(item); continue; }
                if (kv.Value.Panel != designer || !item.gameObject.activeInHierarchy) continue;
                Vector2 c;
                float size;
                if (!SlotCentre(item, kv.Value.Name, out c, out size)) continue;
                float s = size / Mathf.Max(1f, item.Width);
                if (Mathf.Abs(item.UniformScale - s) > 0.001f) { item.LocalMatrix = true; item.UniformScale = s; }
                float x = c.x - 0.5f * item.Width, y = c.y - 0.5f * item.Height;
                if (Mathf.Abs(item.X - x) > 0.5f) item.X = x;
                if (Mathf.Abs(item.Y - y) > 0.5f) item.Y = y;
            }
            foreach (var d in dead) items.Remove(d);
        }

        // ------------------------------------------------------------------ geometry

        private static float Scale { get { return HullRules.StatsScale; } }
        private static float Pad { get { return source.Width * 0.04f; } }
        private static float Button { get { return source.Width * 0.13f; } }
        private static float CellW { get { return (source.Width - 3f * Pad) * 0.5f; } }
        private const float NameScale = 2f; // sector titles twice the size of the value lines
        private static float NameH { get { return lineH * NameScale; } }
        private static float CellH { get { return NameH + Button * 1.25f + lineH; } }
        private static float BoxH { get { return contentTop + 3f * CellH + 2f * Pad; } }

        private static Rect Cell(int i)
        {
            return new Rect(Pad + col[i] * (CellW + Pad), contentTop + row[i] * (CellH + 0.5f * Pad), CellW, CellH);
        }

        /// <summary>Top-right corner of the box on screen (AGE global units): right below Ship Statistics.</summary>
        private static Vector2 TopRight(AgeTransform stats)
        {
            Rect r = stats.GetGlobalPosition();
            return new Vector2(r.xMax, r.y + r.height * Scale + 8f);
        }

        /// <summary>Box-local point -> AGE global units.</summary>
        private static Vector2 ToGlobal(Vector2 local)
        {
            Vector2 tr = TopRight(source);
            return new Vector2(tr.x - (source.Width - local.x) * Scale, tr.y + local.y * Scale);
        }

        private static int SectorIndex(char c)
        {
            for (int i = 0; i < HullRulesXml.Sectors.Length; i++)
                if (HullRulesXml.Sectors[i].Length == 1 && HullRulesXml.Sectors[i][0] == c) return i;
            return -1;
        }

        private static bool SlotCentre(AgeTransform item, string name, out Vector2 centre, out float size)
        {
            centre = Vector2.zero;
            size = 0f;
            if (box == null || source == null || container == null) return false;
            int i = SectorIndex(name[HullRulesXml.SectorSlotPrefix.Length]);
            if (i < 0) return false;
            bool second = name[name.Length - 1] != '1';
            Rect c = Cell(i);
            Vector2 local = new Vector2(c.center.x + (second ? 0.6f : -0.6f) * Button, c.y + NameH + Button * 0.625f);
            Vector2 g = ToGlobal(local);
            Rect parent = container.GetGlobalPosition();
            centre = g - new Vector2(parent.x, parent.y);
            size = Button * Scale;
            return true;
        }

        // ------------------------------------------------------------------ build the clone

        private static void Build(AgeTransform stats, AgeTransform slots)
        {
            try
            {
                if (slots == null || slots.transform.parent == null) { failed = true; return; }
                Rect r = stats.GetGlobalPosition();
                var go = Object.Instantiate(stats.gameObject);
                go.name = "TacticalSectorDefenceBox";
                go.transform.SetParent(slots.transform.parent, false);
                go.transform.SetSiblingIndex(slots.transform.GetSiblingIndex()); // drawn just before the slot buttons
                // Only AGE display parts stay: the game's panel scripts on the copy must not run.
                foreach (var mb in go.GetComponentsInChildren<MonoBehaviour>(true))
                    if (!mb.GetType().Name.StartsWith("Age") || mb.GetType().Name.StartsWith("AgeControl")) Object.Destroy(mb); // display only: no scripts, no input fields or buttons

                box = go.GetComponent<AgeTransform>();
                source = stats;
                container = slots;
                box.AttachTop = false;
                box.AttachBottom = false;
                box.AttachLeft = false;
                box.AttachRight = false;
                // The Ship Statistics box is a self-arranging table: it would stack the new labels and resize the box.
                // Positions stay as the game laid them out; the mod places everything new itself.
                foreach (var t in go.GetComponentsInChildren<AgeTransform>(true))
                {
                    t.IsTable = false;
                    t.AutoResizeWidth = false;
                    t.AutoResizeHeight = false;
                }

                // Keep: the title label, the full-width background and header images. Hide everything else.
                var keep = new HashSet<Transform>();
                AgePrimitiveLabel titleLabel = null, template = null;
                foreach (var l in go.GetComponentsInChildren<AgePrimitiveLabel>(true))
                {
                    if (titleLabel == null && (l.Text == "%ShipDesignShipStatsTitle" || string.Equals(l.Text, "Ship Statistics", System.StringComparison.OrdinalIgnoreCase))) titleLabel = l;
                    else if (template == null && l.Font != null && !string.IsNullOrEmpty(l.Text)) template = l;
                }
                float boxTop = r.y, boxH = r.height;
                contentTop = 0f;
                stretch.Clear();
                if (titleLabel != null)
                {
                    Keep(keep, titleLabel.transform, go.transform);
                    var orig = stats.transform.Find(Path(titleLabel.transform, go.transform));
                    var oat = orig != null ? orig.GetComponent<AgeTransform>() : null;
                    if (oat != null) contentTop = Mathf.Max(contentTop, oat.GetGlobalPosition().yMax - boxTop);
                }
                foreach (var img in go.GetComponentsInChildren<AgePrimitiveImage>(true))
                {
                    var at = img.GetComponent<AgeTransform>();
                    if (at == null || img.Image == null) continue;
                    // the clone has not been laid out yet: measure the matching original by path
                    var orig = stats.transform.Find(Path(at.transform, go.transform));
                    var oat = orig != null ? orig.GetComponent<AgeTransform>() : null;
                    Rect ir = oat != null ? oat.GetGlobalPosition() : new Rect(0, 0, 0, 0);
                    if (ir.width < 0.85f * r.width) continue;
                    if (ir.height >= 0.6f * boxH)
                    {
                        Keep(keep, at.transform, go.transform);
                        stretch.Add(new KeyValuePair<AgeTransform, float>(at, boxH - ir.height));
                    }
                    else if (ir.y - boxTop < 0.25f * boxH)
                    {
                        Keep(keep, at.transform, go.transform);
                        contentTop = Mathf.Max(contentTop, ir.yMax - boxTop);
                    }
                }
                // The header art reaches well below the title line: start the slots higher, halving the empty space under it.
                contentTop = Mathf.Clamp(contentTop, 20f, 0.4f * boxH) * 0.78f + Pad * 0.5f;
                foreach (var at in go.GetComponentsInChildren<AgeTransform>(true))
                    if (at.transform != go.transform && !keep.Contains(at.transform)) at.Visible = false;

                title = titleLabel;
                if (title != null) { title.DisableAutoLocalize = true; title.Text = "SHIP SECTOR DEFENCES"; }
                lineH = Mathf.Clamp(template != null ? template.FontSize * 1.6f : 24f, 18f, 40f) * HullRules.BoxTextScale;
                for (int i = 0; i < names.Length; i++)
                {
                    names[i] = Label(template, go, AgeTextAnchor.MiddleCenter);
                    values[i] = Label(template, go, AgeTextAnchor.MiddleCenter);
                }
                Plugin.Log.LogInfo("HullRules: sector defence box built from '" + stats.name + "' under '" + slots.transform.parent.name +
                                   "' (title " + (title != null) + ", text template " + (template != null ? template.name : "none") +
                                   ", backgrounds " + stretch.Count + ", content top " + contentTop.ToString("0") + ", line " + lineH.ToString("0") + ", box " + r.width.ToString("0") + "x" + r.height.ToString("0") + ")");
            }
            catch (System.Exception e)
            {
                failed = true;
                if (box != null) Object.Destroy(box.gameObject);
                box = null;
                Plugin.Log.LogWarning("HullRules: sector defence box could not be built: " + e);
            }
        }

        private static void Keep(HashSet<Transform> keep, Transform t, Transform root)
        {
            for (; t != null && t != root; t = t.parent) keep.Add(t);
        }

        private static string Path(Transform t, Transform root)
        {
            string p = t.name;
            for (t = t.parent; t != null && t != root; t = t.parent) p = t.name + "/" + p;
            return p;
        }

        private static AgePrimitiveLabel Label(AgePrimitiveLabel template, GameObject parent, AgeTextAnchor align)
        {
            if (template == null) return null;
            var go = Object.Instantiate(template.gameObject);
            go.name = "TacticalSectorLabel";
            go.transform.SetParent(parent.transform, false);
            foreach (Transform child in go.transform) Object.Destroy(child.gameObject);
            var at = go.GetComponent<AgeTransform>();
            at.Visible = true;
            at.AttachTop = at.AttachBottom = at.AttachLeft = at.AttachRight = false;
            var l = go.GetComponent<AgePrimitiveLabel>();
            l.DisableAutoLocalize = true;
            l.WordWrap = false;
            l.AutoTruncate = false;
            l.AdjustWidthToContent = false;
            l.AdjustHeightToContent = false;
            l.Alignement = align;
            l.Text = string.Empty;
            return l;
        }

        // ------------------------------------------------------------------ layout and text

        private static void Layout(AgeTransform stats)
        {
            if (box.PivotMode != AgePivotMode.TOP_RIGHT) box.PivotMode = AgePivotMode.TOP_RIGHT;
            if (!box.LocalMatrix) box.LocalMatrix = true;
            if (Mathf.Abs(box.UniformScale - Scale) > 0.001f) box.UniformScale = Scale;
            if (Mathf.Abs(box.Width - stats.Width) > 0.5f) box.Width = stats.Width;
            if (Mathf.Abs(box.Height - BoxH) > 0.5f)
            {
                box.Height = BoxH;
                foreach (var kv in stretch) if (kv.Key != null) kv.Key.Height = Mathf.Max(1f, BoxH - kv.Value);
            }
            // position in the parent's space: the box's top-right corner right under Ship Statistics
            Vector2 tr = TopRight(stats);
            Rect parent = box.transform.parent.GetComponent<AgeTransform>().GetGlobalPosition();
            float x = tr.x - parent.x - box.Width, y = tr.y - parent.y;
            if (Mathf.Abs(box.X - x) > 0.5f) box.X = x;
            if (Mathf.Abs(box.Y - y) > 0.5f) box.Y = y;

            for (int i = 0; i < names.Length; i++)
            {
                Rect c = Cell(i);
                AgeText.Put(names[i], c.x, c.y, c.width, NameH, HullRules.BoxTextScale * NameScale);
                Put(values[i], c.x, c.y + NameH + Button * 1.25f, c.width);
            }
        }

        private static void Put(AgePrimitiveLabel l, float x, float y, float w)
        {
            AgeText.Put(l, x, y, w, lineH, HullRules.BoxTextScale);
        }

        private static Ship textsFor;
        private static int textsHash, textsFrame = -1000;
        private static readonly List<AgeTransform> dead = new List<AgeTransform>();

        private static void Texts(SectorDefense.Pools p)
        {
            for (int i = 0; i < names.Length; i++)
            {
                Set(names[i], sectorNames[i]);
                Set(values[i], "Shield " + p.ShieldMax[i].ToString("0") + "   Health " + p.HealthMax[i].ToString("0"));
            }
        }

        private static void Set(AgePrimitiveLabel l, string text)
        {
            if (l != null && l.Text != text) l.Text = text;
        }
    }
}
