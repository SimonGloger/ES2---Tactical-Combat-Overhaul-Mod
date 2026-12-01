using UnityEngine;

namespace TacticalCombat
{
    /// <summary>Helpers for the mod's labels inside cloned game (AGE) boxes.</summary>
    internal static class AgeText
    {
        /// <summary>
        /// Place a label so it shows in (x, y, w, h) of its parent, its text scaled by 'scale': the label is
        /// made 1/scale as large and scaled down around its centre.
        /// </summary>
        internal static void Put(AgePrimitiveLabel l, float x, float y, float w, float h, float scale)
        {
            if (l == null) return;
            var at = l.GetComponent<AgeTransform>();
            float s = Mathf.Max(0.05f, scale);
            float fw = w / s, fh = h / s;
            float fx = x + 0.5f * w - 0.5f * fw, fy = y + 0.5f * h - 0.5f * fh;
            if (at.PivotMode != AgePivotMode.CENTER) at.PivotMode = AgePivotMode.CENTER;
            if (!at.LocalMatrix) at.LocalMatrix = true;
            if (Mathf.Abs(at.UniformScale - s) > 0.001f) at.UniformScale = s;
            if (Mathf.Abs(at.X - fx) > 0.5f) at.X = fx;
            if (Mathf.Abs(at.Y - fy) > 0.5f) at.Y = fy;
            if (Mathf.Abs(at.Width - fw) > 0.5f) at.Width = fw;
            if (Mathf.Abs(at.Height - fh) > 0.5f) at.Height = fh;
        }

        internal static void Set(AgePrimitiveLabel l, string text)
        {
            if (l != null && l.Text != text) l.Text = text;
        }
    }
}
