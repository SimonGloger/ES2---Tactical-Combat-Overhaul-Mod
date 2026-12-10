using Amplitude;
using Amplitude.Unity.Framework;
using Amplitude.Unity.Gui;
using UnityEngine;

namespace TacticalCombat
{
    /// <summary>
    /// Shows one of the game's own tooltips (e.g. "ShipEditionModule" from the ship designer, "Ship" from the
    /// battle screen's ship icons) next to the mouse, from our IMGUI overlay. Drives the shared tooltip window the
    /// way GuiTooltipController does: bind it to an AgeTooltip carrying the target, then show it. The window can
    /// be scaled; the scale is reset when hidden so the game's own tooltips keep their size.
    /// </summary>
    internal static class GameTooltip
    {
        internal const string ModuleClass = "ShipEditionModule";

        private static GameObject holder;
        private static AgeTooltip tooltip;
        private static Amplitude.Unity.Gui.GuiWindow window;
        private static object shownFor;
        private static string shownClass;
        private static readonly System.Collections.Generic.HashSet<string> failedClasses = new System.Collections.Generic.HashSet<string>();

        internal static Texture2D Icon(GuiEditionModule gm)
        {
            try { return gm.GetImage(Gui.ImageSize.Small); }
            catch { return null; }
        }

        /// <summary>The module's title, localized (vanilla modules carry a "%...Title" key).</summary>
        internal static string Title(GuiEditionModule gm)
        {
            string t = gm != null ? gm.Title : null;
            if (string.IsNullOrEmpty(t)) return string.Empty;
            if (t.StartsWith("%"))
            {
                try { string l = Gui.Localize(t); if (!string.IsNullOrEmpty(l) && !l.StartsWith("%")) return l; } catch { }
            }
            return t;
        }

        private static readonly System.Collections.Generic.List<AgeTransform> unclipped = new System.Collections.Generic.List<AgeTransform>();

        private static readonly System.Collections.Generic.Dictionary<Module, GuiEditionModule> wrapped = new System.Collections.Generic.Dictionary<Module, GuiEditionModule>();

        /// <summary>The game's GUI wrapper of a module, cached (building one per GUI event allocated heavily).</summary>
        internal static GuiEditionModule Wrap(Module module)
        {
            if (module == null) return null;
            GuiEditionModule gm;
            if (wrapped.TryGetValue(module, out gm)) return gm;
            if (wrapped.Count > 2000) wrapped.Clear();
            gm = WrapNew(module);
            wrapped[module] = gm;
            return gm;
        }

        internal static void ClearCache() { wrapped.Clear(); }

        private static GuiEditionModule WrapNew(Module module)
        {
            try { return new GuiEditionModule(module); }
            catch (System.Exception e)
            {
                Plugin.Log.LogWarning("GameTooltip: cannot wrap module " + module + ": " + e.Message);
                return null;
            }
        }

        /// <summary>Module tooltip from the ship designer.</summary>
        internal static void Show(GuiEditionModule gm, object context, Vector2 guiPos)
        {
            if (gm == null) return;
            Show(ModuleClass, gm, gm.Title, context, guiPos, 0.5f, WeaponPlanning.PanelRect);
        }

        /// <summary>Show (or keep showing) a tooltip of the given class at the given IMGUI position.</summary>
        internal static void Show(string tooltipClass, object target, string content, object context, Vector2 guiPos, float scale)
        {
            Show(tooltipClass, target, content, context, guiPos, scale, new Rect(0, 0, 0, 0));
        }

        /// <summary>Converts screen pixels to AGE GUI units (the AGE screen may use another virtual resolution).</summary>
        internal static float AgeUnitsPerPixel(AgeTransform t)
        {
            AgeTransform root = t;
            for (var p = t.transform.parent; p != null; p = p.parent)
            {
                var at = p.GetComponent<AgeTransform>();
                if (at != null) root = at;
            }
            if (root != t && root.Width > 1f && Screen.width > 0) return root.Width / Screen.width;
            return 1f;
        }

        /// <summary>As above; the tooltip is kept to the right of 'avoid' (screen rect of one of our panels).</summary>
        internal static void Show(string tooltipClass, object target, string content, object context, Vector2 guiPos, float scale, Rect avoid)
        {
            if (target == null || failedClasses.Contains(tooltipClass)) return;
            try
            {
                if (shownFor != target || shownClass != tooltipClass)
                {
                    Hide();
                    IDatabase<GuiTooltipDescription> db = Databases.GetDatabase<GuiTooltipDescription>();
                    GuiTooltipDescription desc = db == null ? null : db.GetValue(tooltipClass);
                    if (desc == null) { Fail(tooltipClass, "no tooltip description"); return; }
                    window = Gui.GuiService.GetWindow(desc.TooltipWindow);
                    if (window == null) { Fail(tooltipClass, "no tooltip window '" + desc.TooltipWindow + "'"); return; }
                    if (holder == null)
                    {
                        holder = new GameObject("TacticalCombatTooltipHolder");
                        Object.DontDestroyOnLoad(holder);
                        tooltip = holder.AddComponent<AgeTooltip>();
                    }
                    tooltip.Class = tooltipClass;
                    tooltip.Content = content ?? string.Empty;
                    tooltip.AnchorMode = AgeTooltipAnchorMode.FREE;
                    tooltip.Target = target;
                    tooltip.Context = context;
                    ((IGuiTooltipWindow)window).Bind(tooltip, desc, holder);
                    Gui.GuiService.ShowWindow(window);
                    shownFor = target;
                    shownClass = tooltipClass;
                }
                var t = window.AgeTransform;
                if (Mathf.Abs(scale - 1f) > 0.001f)
                {
                    t.LocalMatrix = true;
                    t.UniformScale = scale;
                    // The game clips the tooltip's header (title, image) to its unscaled rectangle: scaled, the drawn
                    // content moves out of it and disappears. No clipping while we show it scaled.
                    // every frame: the game re-enables clipping as it refreshes the content, which made the header flash
                    foreach (var c in t.GetComponentsInChildren<AgeTransform>(true))
                            if (c.ClipContent) { c.ClipContent = false; unclipped.Add(c); }
                }
                // Work in screen pixels (IMGUI, top-left origin), then convert to the AGE GUI's coordinates, which
                // may use a different virtual resolution.
                float k = AgeUnitsPerPixel(t);
                float w = t.Width * scale / k, h = t.Height * scale / k;
                const float cursor = 32f; // one cursor width down-right of the pointer
                float x = guiPos.x + cursor, y = guiPos.y + cursor;
                if (avoid.width > 0f && x < avoid.xMax + 8f) x = avoid.xMax + 8f; // our IMGUI panels draw over AGE windows
                if (x + w > Screen.width) x = guiPos.x - cursor - w;
                if (y + h > Screen.height) y = Mathf.Max(0f, Screen.height - h);
                // The window scales around its centre: shift so its visible top-left lands on (x, y).
                float offX = t.Width * (1f - scale) * 0.5f, offY = t.Height * (1f - scale) * 0.5f;
                t.X = x * k - offX;
                t.Y = y * k - offY;
                ShipTooltipModules.KeepOff(t, HeadingBox.Avoid);
            }
            catch (System.Exception e)
            {
                Fail(tooltipClass, e.ToString());
            }
        }

        internal static void HideIf(string tooltipClass)
        {
            if (shownClass == tooltipClass) Hide();
        }

        internal static void Hide()
        {
            if (window == null || shownFor == null) return;
            try
            {
                Gui.GuiService.HideWindow(window);
                ((IGuiTooltipWindow)window).Unbind();
                window.AgeTransform.UniformScale = 1f;
                foreach (var c in unclipped) if (c != null) c.ClipContent = true;
                unclipped.Clear();
            }
            catch { }
            shownFor = null;
            shownClass = null;
        }

        private static void Fail(string tooltipClass, string why)
        {
            failedClasses.Add(tooltipClass);
            Plugin.Log.LogWarning("GameTooltip '" + tooltipClass + "' disabled: " + why);
            Hide();
        }
    }
}
