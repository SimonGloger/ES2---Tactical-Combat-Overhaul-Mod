using System.Collections.Generic;
using UnityEngine;

namespace TacticalCombat
{
    /// <summary>
    /// An empty box in the game's own look: a copy of the designer's Ship Statistics box with only its frame,
    /// background, header art and title kept (as the Ship Sector Defences box). Placed by screen rectangle; what goes
    /// inside is drawn by the caller.
    /// </summary>
    internal class GameBox
    {
        internal AgeTransform Box;
        private AgePrimitiveLabel title;
        private readonly List<KeyValuePair<AgeTransform, float>> stretch = new List<KeyValuePair<AgeTransform, float>>();
        private float headerUnits; // unscaled height of the header (title and header art)

        internal static GameBox Clone(AgeTransform stats, Transform parent, int siblingIndex, string titleText, string name)
        {
            return Clone(stats, parent, siblingIndex, titleText, name, true);
        }

        /// <summary>header false: only the frame and background (for a box that draws its own title).</summary>
        internal static GameBox Clone(AgeTransform stats, Transform parent, int siblingIndex, string titleText, string name, bool header)
        {
            var b = new GameBox();
            Rect r = stats.GetGlobalPosition();
            var go = Object.Instantiate(stats.gameObject);
            go.name = name;
            go.transform.SetParent(parent, false);
            if (siblingIndex >= 0) go.transform.SetSiblingIndex(siblingIndex);
            foreach (var mb in go.GetComponentsInChildren<MonoBehaviour>(true))
                if (!mb.GetType().Name.StartsWith("Age") || mb.GetType().Name.StartsWith("AgeControl")) Object.Destroy(mb);
            b.Box = go.GetComponent<AgeTransform>();
            b.Box.AttachTop = b.Box.AttachBottom = b.Box.AttachLeft = b.Box.AttachRight = false;
            foreach (var t in go.GetComponentsInChildren<AgeTransform>(true))
            {
                t.IsTable = false;
                t.AutoResizeWidth = false;
                t.AutoResizeHeight = false;
            }
            var keep = new HashSet<Transform>();
            foreach (var l in go.GetComponentsInChildren<AgePrimitiveLabel>(true))
                if (l.Text == "%ShipDesignShipStatsTitle" || string.Equals(l.Text, "Ship Statistics", System.StringComparison.OrdinalIgnoreCase)) { b.title = l; break; }
            float boxTop = r.y, boxH = r.height;
            if (b.title != null && header)
            {
                Keep(keep, b.title.transform, go.transform);
                var orig = stats.transform.Find(Path(b.title.transform, go.transform));
                var oat = orig != null ? orig.GetComponent<AgeTransform>() : null;
                if (oat != null) b.headerUnits = Mathf.Max(b.headerUnits, oat.GetGlobalPosition().yMax - boxTop);
            }
            foreach (var img in go.GetComponentsInChildren<AgePrimitiveImage>(true))
            {
                var at = img.GetComponent<AgeTransform>();
                if (at == null || img.Image == null) continue;
                var orig = stats.transform.Find(Path(at.transform, go.transform));
                var oat = orig != null ? orig.GetComponent<AgeTransform>() : null;
                Rect ir = oat != null ? oat.GetGlobalPosition() : new Rect(0, 0, 0, 0);
                if (ir.width < 0.85f * r.width) continue;
                if (ir.height >= 0.6f * boxH)
                {
                    Keep(keep, at.transform, go.transform);
                    b.stretch.Add(new KeyValuePair<AgeTransform, float>(at, boxH - ir.height));
                }
                else if (header && ir.y - boxTop < 0.25f * boxH)
                {
                    Keep(keep, at.transform, go.transform);
                    b.headerUnits = Mathf.Max(b.headerUnits, ir.yMax - boxTop);
                }
            }
            b.headerUnits = Mathf.Clamp(b.headerUnits, 20f, 0.4f * boxH) * 0.78f;
            foreach (var at in go.GetComponentsInChildren<AgeTransform>(true))
                if (at.transform != go.transform && !keep.Contains(at.transform)) at.Visible = false;
            if (b.title != null && header) { b.title.DisableAutoLocalize = true; b.title.Text = titleText; }
            return b;
        }

        /// <summary>Put the box on screen at r (GUI pixels, y down), drawn at the given scale.</summary>
        internal void Place(Rect r, float scale)
        {
            if (Box == null) return;
            float k = GameTooltip.AgeUnitsPerPixel(Box);
            float w = r.width * k / scale, h = r.height * k / scale;
            if (Box.PivotMode != AgePivotMode.TOP_LEFT) Box.PivotMode = AgePivotMode.TOP_LEFT;
            if (!Box.LocalMatrix) Box.LocalMatrix = true;
            if (Mathf.Abs(Box.UniformScale - scale) > 0.001f) Box.UniformScale = scale;
            if (Mathf.Abs(Box.Width - w) > 0.5f) Box.Width = w;
            if (Mathf.Abs(Box.Height - h) > 0.5f)
            {
                Box.Height = h;
                foreach (var kv in stretch) if (kv.Key != null) kv.Key.Height = Mathf.Max(1f, h - kv.Value);
            }
            foreach (var kv in stretch) if (kv.Key != null && Mathf.Abs(kv.Key.Width - w) > 0.5f) kv.Key.Width = w;
            Rect parent = Box.transform.parent.GetComponent<AgeTransform>().GetGlobalPosition();
            float x = r.x * k - parent.x, y = r.y * k - parent.y;
            if (Mathf.Abs(Box.X - x) > 0.5f) Box.X = x;
            if (Mathf.Abs(Box.Y - y) > 0.5f) Box.Y = y;
            if (!Box.Visible) Box.Visible = true;
        }

        /// <summary>Height of the header on screen (GUI pixels) at the given scale.</summary>
        internal float HeaderPixels(float scale)
        {
            if (Box == null) return 30f;
            return headerUnits * scale / GameTooltip.AgeUnitsPerPixel(Box);
        }

        internal void Hide() { if (Box != null && Box.Visible) Box.Visible = false; }

        internal void Destroy()
        {
            if (Box != null) Object.Destroy(Box.gameObject);
            Box = null;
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
    }
}
