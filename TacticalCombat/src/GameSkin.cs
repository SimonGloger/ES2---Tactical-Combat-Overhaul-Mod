using BepInEx.Configuration;
using UnityEngine;

namespace TacticalCombat
{
    /// <summary>
    /// The game's own look for the mod's battle panels (which are IMGUI, drawn over the game's GUI):
    ///  - frame and title separator textures, and the title and text fonts, taken from the ship designer's
    ///    Ship Statistics box (the same box the designer's Ship Sector Defences box is cloned from);
    ///  - a GUISkin built from them (fonts, buttons, sliders), applied to all the mod's GUI;
    ///  - Box(): dark fill, the game's frame, an upper-case title and the game's separator under it.
    /// Sizes stay as they were: only the drawing changes. Config [UI] GameStyle=false goes back to Unity's default look.
    /// </summary>
    internal static class GameSkin
    {
        private static ConfigEntry<bool> enabled;
        private static bool captured, logged;
        private static float nextTry;

        internal static Font TitleFont, BodyFont;
        private static Color titleColor = new Color(0.86f, 0.89f, 0.91f), bodyColor = new Color(0.82f, 0.85f, 0.87f);
        private static Texture2D frame, separator;
        private static RectOffset frameBorder = new RectOffset(), sepBorder = new RectOffset();
        private static Color frameTint = Color.white, sepTint = Color.white;
        private static float sepH = 10f;

        private static GUISkin skin;
        private static GUIStyle frameStyle, sepStyle, titleStyle, subtitleStyle, fallbackBox;
        private static Texture2D fill, highlight;

        internal static readonly Color Accent = new Color(0.25f, 0.85f, 0.95f, 1f);

        internal static void Init(ConfigFile config)
        {
            enabled = config.Bind("UI", "GameStyle", true, "Draw the mod's battle panels with the game's own frame, separator and fonts.");
        }

        internal static bool Active { get { return enabled.Value && captured && skin != null; } }

        // ------------------------------------------------------------------ capture (from Update)

        internal static void Poll()
        {
            if (captured || !enabled.Value || Time.realtimeSinceStartup < nextTry) return;
            nextTry = Time.realtimeSinceStartup + 5f;
            try { Capture(); }
            catch (System.Exception e)
            {
                if (!logged) Plugin.Log.LogWarning("GameSkin: capture failed: " + e.Message);
                logged = true;
            }
        }

        private static void Capture()
        {
            ShipDesignEditionPanel best = null;
            AgeTransform box = null;
            AgePrimitiveLabel title = null;
            // prefer a live panel; the loaded prefab holds the same textures and fonts
            foreach (var p in Resources.FindObjectsOfTypeAll<ShipDesignEditionPanel>())
            {
                AgeTransform b;
                AgePrimitiveLabel t;
                if (!HullRules.FindBox(p, "%ShipDesignShipStatsTitle", "Ship Statistics", out b, out t)) continue;
                bool live = p.gameObject.scene.IsValid();
                if (best == null || live) { best = p; box = b; title = t; }
                if (live) break;
            }
            if (box == null) return;

            var img = box.GetComponent<AgePrimitiveImage>();
            if (img != null && img.Image != null)
            {
                frame = img.Image;
                frameBorder = img.Border ?? new RectOffset();
                frameTint = img.TintColor;
            }
            if (title != null && title.Font != null && title.Font.Font != null)
            {
                TitleFont = title.Font.Font;
                titleColor = Opaque(title.TintColor, titleColor);
            }
            foreach (var l in box.GetComponentsInChildren<AgePrimitiveLabel>(true))
            {
                if (l == title || l.Font == null || l.Font.Font == null) continue;
                BodyFont = l.Font.Font;
                bodyColor = Opaque(l.TintColor, bodyColor);
                break;
            }
            if (BodyFont == null) BodyFont = TitleFont;

            // the title separator: a wide, low image near the top of the box
            float bw = Mathf.Max(1f, box.Width), bh = Mathf.Max(1f, box.Height);
            foreach (var im in box.GetComponentsInChildren<AgePrimitiveImage>(true))
            {
                if (im == img || im.Image == null) continue;
                var at = im.GetComponent<AgeTransform>();
                if (at == null || at.Width < 0.6f * bw || at.Height > 0.12f * bh || at.Height < 1f) continue;
                float top = 0f;
                for (var t = at; t != null && t != box; t = t.transform.parent != null ? t.transform.parent.GetComponent<AgeTransform>() : null) top += t.Y;
                if (top > 0.3f * bh) continue;
                separator = im.Image;
                sepBorder = im.Border ?? new RectOffset();
                sepTint = im.TintColor;
                sepH = Mathf.Clamp(at.Height * Screen.height / 1440f, 6f, 16f);
                break;
            }
            captured = frame != null || TitleFont != null;
            Plugin.Log.LogInfo("GameSkin: from " + (best.gameObject.scene.IsValid() ? "live" : "prefab") + " designer: frame " +
                               (frame != null ? frame.name + " border " + frameBorder : "none") + ", separator " +
                               (separator != null ? separator.name : "none") + ", title font " + Describe(TitleFont) + ", text font " + Describe(BodyFont));
        }

        private static Color Opaque(Color c, Color fallback)
        {
            return c.a < 0.2f ? fallback : new Color(c.r, c.g, c.b, 1f);
        }

        private static string Describe(Font f)
        {
            return f == null ? "none" : f.name + (f.dynamic ? " (dynamic)" : " (fixed " + f.fontSize + ")");
        }

        // ------------------------------------------------------------------ skin (from OnGUI)

        /// <summary>Call first in OnGUI: every style the mod builds from GUI.skin then has the game's look.</summary>
        internal static void Apply()
        {
            if (!enabled.Value || !captured) return;
            if (skin == null) Build();
            if (skin != null) GUI.skin = skin;
        }

        private static void Build()
        {
            skin = Object.Instantiate(GUI.skin);
            skin.name = "TacticalCombatGameSkin";
            if (BodyFont != null) skin.font = BodyFont;
            fill = Solid(new Color(0.02f, 0.05f, 0.07f, 0.78f));
            highlight = Solid(new Color(Accent.r, Accent.g, Accent.b, 0.18f));

            foreach (var s in new[] { skin.label, skin.box, skin.button, skin.toggle, skin.textField })
            {
                s.normal.textColor = bodyColor;
                s.hover.textColor = Color.white;
                s.active.textColor = Color.white;
                s.onNormal.textColor = Color.white;
            }
            var boxTex = Framed(new Color(0.02f, 0.05f, 0.07f, 0.78f), new Color(0.55f, 0.62f, 0.66f, 0.55f));
            Set(skin.box, boxTex, boxTex, boxTex);
            Set(skin.button,
                Framed(new Color(0.05f, 0.11f, 0.14f, 0.88f), new Color(0.5f, 0.58f, 0.62f, 0.6f)),
                Framed(new Color(0.08f, 0.19f, 0.23f, 0.92f), new Color(Accent.r, Accent.g, Accent.b, 0.9f)),
                Framed(new Color(0.1f, 0.33f, 0.38f, 0.95f), Accent));
            skin.horizontalSlider.normal.background = Framed(new Color(0.4f, 0.47f, 0.5f, 0.6f), new Color(0.4f, 0.47f, 0.5f, 0.6f));
            skin.horizontalSlider.border = new RectOffset(1, 1, 1, 1);
            skin.horizontalSlider.fixedHeight = 4f;
            skin.horizontalSlider.margin = new RectOffset(0, 0, 6, 6);
            var thumb = Framed(new Color(Accent.r, Accent.g, Accent.b, 0.85f), Accent);
            skin.horizontalSliderThumb.normal.background = thumb;
            skin.horizontalSliderThumb.hover.background = thumb;
            skin.horizontalSliderThumb.active.background = thumb;
            skin.horizontalSliderThumb.border = new RectOffset(2, 2, 2, 2);
            skin.horizontalSliderThumb.fixedWidth = 10f;
            skin.horizontalSliderThumb.fixedHeight = 14f;

            frameStyle = new GUIStyle { border = frameBorder };
            frameStyle.normal.background = frame;
            sepStyle = new GUIStyle { border = sepBorder };
            sepStyle.normal.background = separator;
            titleStyle = new GUIStyle(skin.label) { fontSize = 14, alignment = TextAnchor.MiddleLeft, wordWrap = false, clipping = TextClipping.Clip };
            if (TitleFont != null) titleStyle.font = TitleFont;
            titleStyle.normal.textColor = titleColor;
            subtitleStyle = new GUIStyle(skin.label) { fontSize = 11, alignment = TextAnchor.MiddleLeft, wordWrap = false, clipping = TextClipping.Clip };
        }

        private static void Set(GUIStyle s, Texture2D normal, Texture2D hover, Texture2D active)
        {
            s.normal.background = normal;
            s.hover.background = hover;
            s.active.background = active;
            s.focused.background = normal;
            s.onNormal.background = active;
            s.onHover.background = active;
            s.onActive.background = active;
            s.border = new RectOffset(2, 2, 2, 2);
        }

        private static Texture2D Solid(Color c)
        {
            var t = new Texture2D(1, 1, TextureFormat.ARGB32, false) { hideFlags = HideFlags.HideAndDontSave };
            t.SetPixel(0, 0, c);
            t.Apply();
            return t;
        }

        /// <summary>8x8 texture: fill with a 1 px border (used 9-sliced, border 2).</summary>
        private static Texture2D Framed(Color fillColor, Color border)
        {
            var t = new Texture2D(8, 8, TextureFormat.ARGB32, false) { hideFlags = HideFlags.HideAndDontSave, filterMode = FilterMode.Point };
            for (int x = 0; x < 8; x++)
                for (int y = 0; y < 8; y++)
                    t.SetPixel(x, y, x == 0 || y == 0 || x == 7 || y == 7 ? border : fillColor);
            t.Apply();
            return t;
        }

        // ------------------------------------------------------------------ drawing

        /// <summary>Height of a box header (title, optional subtitle line, separator).</summary>
        internal static float HeaderHeight(bool subtitle)
        {
            return 8f + 20f + (subtitle ? 16f : 0f) + sepH + 4f;
        }

        /// <summary>
        /// A panel in the game's style. Returns the y where its content starts (below the header, if any).
        /// </summary>
        internal static float Box(Rect r, string title = null, string subtitle = null)
        {
            if (!Active)
            {
                if (fallbackBox == null) fallbackBox = new GUIStyle(GUI.skin.box) { alignment = TextAnchor.UpperLeft, fontSize = 13, wordWrap = true };
                string text = title == null ? null : subtitle == null ? title : title + ": " + subtitle;
                GUI.Box(r, text == null ? GUIContent.none : new GUIContent(text), fallbackBox);
                return title == null ? r.y + 6f : r.y + HeaderHeight(subtitle != null);
            }
            if (Event.current.type == EventType.Repaint)
            {
                GUI.DrawTexture(r, fill);
                Frame(r, frameTint);
            }
            if (title == null) return r.y + 6f;
            float y = r.y + 8f;
            GUI.Label(new Rect(r.x + 12f, y, r.width - 24f, 20f), title.ToUpperInvariant(), titleStyle);
            y += 20f;
            if (subtitle != null)
            {
                GUI.Label(new Rect(r.x + 12f, y, r.width - 24f, 16f), subtitle, subtitleStyle);
                y += 16f;
            }
            Separator(new Rect(r.x + 10f, y + 1f, r.width - 20f, sepH));
            return y + sepH + 4f;
        }

        /// <summary>The game's frame alone (e.g. a stronger outline for a selected card).</summary>
        internal static void Frame(Rect r, Color tint)
        {
            if (Event.current.type != EventType.Repaint) return;
            if (frame == null || !Active) { GUI.Box(r, GUIContent.none); return; }
            var old = GUI.color;
            GUI.color = new Color(tint.r, tint.g, tint.b, tint.a * old.a); // fades with what it frames
            frameStyle.Draw(r, false, false, false, false);
            GUI.color = old;
        }

        /// <summary>Selection highlight: accent wash and an accent-tinted frame.</summary>
        internal static void Highlight(Rect r)
        {
            if (Event.current.type != EventType.Repaint) return;
            if (!Active) { GUI.Box(r, GUIContent.none); return; }
            GUI.DrawTexture(r, highlight);
            Frame(r, Accent);
        }

        /// <summary>The game's title separator (a plain line if none was found).</summary>
        internal static void Separator(Rect r)
        {
            if (Event.current.type != EventType.Repaint || !Active) return;
            var old = GUI.color;
            if (separator != null)
            {
                GUI.color = sepTint;
                sepStyle.Draw(r, false, false, false, false);
            }
            else
            {
                GUI.color = new Color(0.6f, 0.66f, 0.7f, 0.6f);
                GUI.DrawTexture(new Rect(r.x, r.y + r.height * 0.5f, r.width, 1f), Texture2D.whiteTexture);
            }
            GUI.color = old;
        }
    }
}
