using System.Collections.Generic;
using System.Text;
using HarmonyLib;
using UnityEngine;

namespace TacticalCombat
{
    /// <summary>
    /// Adjustments to the game's own battle UI for tactical battles:
    ///  - the battle dial and the two ship panels next to it at half size,
    ///  - the quit-battle button moved from the bottom right to the bottom left,
    ///  - an end-turn style button at the bottom right ("Planning phase N of M", executes like F9), drawn with the
    ///    textures of the galaxy map's end-turn button,
    ///  - the vanilla flotilla lanes of the scan view removed (ships no longer follow them),
    ///  - in scan view, the game's ship tooltip (as on the side panels' ship icons) at half size on hover.
    /// </summary>
    internal static class BattleUi
    {
        private static Texture2D boxTexture;

        /// <summary>
        /// Drag-selection rectangle between two mouse positions (screen pixels, origin bottom left): a light tint,
        /// a dark outer and a bright 2 px inner frame, so it reads on bright nebulae as on dark space. IMGUI repaint only.
        /// </summary>
        internal static void DrawSelectionRect(Vector3 a, Vector3 b)
        {
            if (Event.current == null || Event.current.type != EventType.Repaint) return;
            if (boxTexture == null)
            {
                boxTexture = new Texture2D(1, 1, TextureFormat.ARGB32, false);
                boxTexture.SetPixel(0, 0, Color.white);
                boxTexture.Apply();
                boxTexture.hideFlags = HideFlags.HideAndDontSave;
            }
            float x0 = Mathf.Min(a.x, b.x), x1 = Mathf.Max(a.x, b.x);
            float y0 = Screen.height - Mathf.Max(a.y, b.y), y1 = Screen.height - Mathf.Min(a.y, b.y);
            var r = Rect.MinMaxRect(x0, y0, x1, y1);
            var old = GUI.color;
            GUI.color = new Color(0.45f, 0.85f, 1f, 0.18f);
            GUI.DrawTexture(r, boxTexture);
            Frame(new Rect(r.x - 1f, r.y - 1f, r.width + 2f, r.height + 2f), 1f, new Color(0f, 0f, 0f, 0.75f));
            Frame(r, 2f, new Color(0.55f, 0.92f, 1f, 1f));
            GUI.color = old;
        }

        private static void Frame(Rect r, float t, Color c)
        {
            GUI.color = c;
            GUI.DrawTexture(new Rect(r.x, r.y, r.width, t), boxTexture);
            GUI.DrawTexture(new Rect(r.x, r.yMax - t, r.width, t), boxTexture);
            GUI.DrawTexture(new Rect(r.x, r.y + t, t, r.height - 2f * t), boxTexture);
            GUI.DrawTexture(new Rect(r.xMax - t, r.y + t, t, r.height - 2f * t), boxTexture);
        }

        private static bool layoutDone;
        private static int layoutAttempts;

        internal static void Clear()
        {
            layoutDone = false;
            scaledCards.Clear();
            layoutAttempts = 0;
        }

        // ------------------------------------------------------------------ one-off layout changes

        internal static void Update()
        {
            if (layoutDone || ClientReplay.Active == null) return;
            if (ClientReplay.Active.State != GalaxyEncounter.GalaxyEncounterState.Running) return;
            if (Time.frameCount % 15 != 0) return;
            layoutAttempts++;
            BattleScreen screen = null;
            try { screen = Gui.GuiService.GetWindow<BattleScreen>(); } catch { }
            if (screen == null) { if (layoutAttempts > 40) layoutDone = true; return; }
            layoutDone = true;
            try { ScaleDial(screen); } catch (System.Exception e) { Plugin.Log.LogWarning("BattleUi: dial scale failed: " + e); }
            try { MoveQuitButton(screen); } catch (System.Exception e) { Plugin.Log.LogWarning("BattleUi: quit button move failed: " + e); }
        }

        private static AgeTransform ParentOf(AgeTransform t)
        {
            if (t == null || t.transform.parent == null) return null;
            return t.transform.parent.GetComponent<AgeTransform>();
        }

        private static string Describe(AgeTransform t)
        {
            if (t == null) return "null";
            return t.name + " [" + t.X.ToString("0") + "," + t.Y.ToString("0") + " " + t.Width.ToString("0") + "x" + t.Height.ToString("0") +
                   " L" + t.AttachLeft + " R" + t.AttachRight + " T" + t.AttachTop + " B" + t.AttachBottom + " pivot " + t.PivotMode + "]";
        }

        private static void Scale(AgeTransform t, float s)
        {
            t.LocalMatrix = true;
            t.UniformScale = s;
        }

        private static void ScaleDial(BattleScreen screen)
        {
            var disk = screen.BattleDiskPanel != null ? screen.BattleDiskPanel.AgeTransform : null;
            var left = screen.BattleStateGroupPanelLeft != null ? screen.BattleStateGroupPanelLeft.AgeTransform : null;
            var right = screen.BattleStateGroupPanelRight != null ? screen.BattleStateGroupPanelRight.AgeTransform : null;
            var parent = ParentOf(disk);
            Plugin.Log.LogInfo("BattleUi: disk " + Describe(disk) + " parent " + Describe(parent) +
                               " left " + Describe(left) + " parent " + Describe(ParentOf(left)) +
                               " right " + Describe(right) + " parent " + Describe(ParentOf(right)));
            if (parent != null && ParentOf(left) == parent && ParentOf(right) == parent && parent != screen.AgeTransform)
            {
                Scale(parent, 0.5f);
                Plugin.Log.LogInfo("BattleUi: scaled shared parent " + parent.name + " to 0.5");
            }
            else
            {
                foreach (var t in new[] { disk, left, right }) if (t != null) Scale(t, 0.5f);
                Plugin.Log.LogInfo("BattleUi: scaled dial and side panels individually to 0.5");
            }
        }

        private static void MoveQuitButton(BattleScreen screen)
        {
            AgeControlButton quit = null;
            foreach (var b in screen.GetComponentsInChildren<AgeControlButton>(true))
                if (b.OnActivateMethod == "OnCloseCb") { quit = b; break; }
            if (quit == null) { Plugin.Log.LogWarning("BattleUi: quit button (OnCloseCb) not found"); return; }
            var t = quit.GetComponent<AgeTransform>();
            Plugin.Log.LogInfo("BattleUi: quit button " + Describe(t) + " parent " + Describe(ParentOf(t)));
            // The button sits right-anchored inside a full-width bottom bar: re-anchor the button itself.
            var target = t;
            if (target.AttachRight)
            {
                float margin = target.PixelMarginRight;
                target.AttachRight = false;
                target.AttachLeft = true;
                target.PixelMarginLeft = margin;
                Plugin.Log.LogInfo("BattleUi: moved " + target.name + " to the left (margin " + margin + ")");
            }
            else
            {
                target.X = 16f;
                Plugin.Log.LogInfo("BattleUi: set X of " + target.name + " to 16");
            }
        }

        /// <summary>
        /// The game's Skip phase button sat under the moved Quit Battle button (bottom left): always hidden.
        /// The battle's phases are ended with the mod's end-turn button.
        /// </summary>
        [HarmonyPatch(typeof(BattleScreen), "RefreshSkipButton")]
        private static class HideSkip
        {
            private static void Postfix(BattleScreen __instance)
            {
                try
                {
                    if (__instance.SkipButton != null) __instance.SkipButton.AgeTransform.Visible = false;
                    if (__instance.SkipIconButton != null) __instance.SkipIconButton.Visible = false;
                    if (__instance.WaitSkipIconButton != null) __instance.WaitSkipIconButton.Visible = false;
                }
                catch { }
            }
        }

        // ------------------------------------------------------------------ ship card ground circle x2

        private static readonly HashSet<int> scaledCards = new HashSet<int>();
        private static bool cardHierarchyLogged;
        private static readonly string[] ringWords = { "circle", "ring", "ground", "shadow", "ellipse", "base", "socle", "foot" };

        private static bool LooksLikeRing(AgeTransform t, AgePrimitiveImage img)
        {
            string n = t.name.ToLowerInvariant();
            string tex = null;
            try { tex = img != null && img.Image != null ? img.Image.name.ToLowerInvariant() : null; } catch { }
            foreach (var w in ringWords)
                if (n.Contains(w) || (tex != null && tex.Contains(w))) return true;
            return false;
        }

        // Cards are caught when the game binds them (no scene-wide search, which stalled the game every second).
        private static readonly List<BattleShipCardController> pendingCards = new List<BattleShipCardController>();

        [HarmonyPatch(typeof(BattleShipCardController), nameof(BattleShipCardController.Bind))]
        private static class CardBound
        {
            private static void Postfix(BattleShipCardController __instance) { if (__instance != null) pendingCards.Add(__instance); }
        }

        /// <summary>Doubles the white circle under every ship (part of the floating battle card).</summary>
        internal static void UpdateCardRings()
        {
            if (ClientReplay.Active == null || pendingCards.Count == 0) return;
            var cards = pendingCards.ToArray();
            pendingCards.Clear();
            foreach (var card in cards)
            {
                if (card == null || !scaledCards.Add(card.GetInstanceID())) continue;
                var sb = cardHierarchyLogged ? null : new StringBuilder("BattleUi: ship card hierarchy:");
                int scaled = 0;
                foreach (var t in card.GetComponentsInChildren<AgeTransform>(true))
                {
                    var img = t.GetComponent<AgePrimitiveImage>();
                    if (sb != null)
                    {
                        string tex = null;
                        try { tex = img != null && img.Image != null ? img.Image.name : null; } catch { }
                        sb.Append("\n  ").Append(t.name).Append(' ').Append(t.Width.ToString("0")).Append('x').Append(t.Height.ToString("0"))
                          .Append(tex != null ? " tex=" + tex : "");
                    }
                    if (LooksLikeRing(t, img))
                    {
                        t.Width *= 2f;
                        t.Height *= 2f;
                        scaled++;
                    }
                }
                if (sb != null)
                {
                    sb.Append("\n  -> scaled ").Append(scaled).Append(" element(s)");
                    Plugin.Log.LogInfo(sb.ToString());
                    cardHierarchyLogged = true;
                }
            }
        }

        // ------------------------------------------------------------------ vanilla lanes off

        [HarmonyPatch(typeof(ScanViewBattleRenderer), "BuildTrajectories")]
        private static class NoLanes
        {
            private static bool Prefix()
            {
                if (!TurnGate.Enabled) return true;
                Plugin.Log.LogInfo("BattleUi: vanilla flotilla lanes not built (tactical battle)");
                return false;
            }
        }

        // ------------------------------------------------------------------ end-turn button

        private class Layer
        {
            public Texture2D Texture;
            public Vector2 Size;
            public Color Tint;
        }

        private static readonly List<Layer> buttonLayers = new List<Layer>();
        private static float buttonRefWidth;
        private static bool buttonLoaded;
        private static GUIStyle titleStyle, phaseStyle;

        private static void LoadButtonTextures()
        {
            buttonLoaded = true;
            try
            {
                var w = Gui.GuiService.GetWindow<EndTurnWindow>();
                if (w == null || w.EndTurnButton == null) { Plugin.Log.LogWarning("BattleUi: EndTurnWindow not available"); return; }
                var root = w.EndTurnButton.GetComponent<AgeTransform>();
                buttonRefWidth = root != null && root.Width > 1f ? root.Width : 128f;
                var sb = new StringBuilder("BattleUi: end-turn button layers:");
                var seen = new HashSet<Texture2D>();
                var images = new List<AgePrimitiveImage>();
                if (w.BackgroundCircle != null) images.AddRange(w.BackgroundCircle.GetComponentsInChildren<AgePrimitiveImage>(true));
                images.AddRange(w.EndTurnButton.GetComponentsInChildren<AgePrimitiveImage>(true));
                foreach (var img in images)
                {
                    Texture2D tex = null;
                    try { tex = img.Image; } catch { }
                    if (tex == null || !seen.Add(tex)) continue;
                    if (tex.name.Contains("Dot")) continue; // leader/timer dots belong to the galaxy turn display
                    var at = img.GetComponent<AgeTransform>();
                    var size = at != null ? new Vector2(at.Width, at.Height) : new Vector2(tex.width, tex.height);
                    Color tint = Color.white;
                    try { tint = img.TintColor; } catch { }
                    if (at != null) tint.a *= at.Alpha;
                    buttonLayers.Add(new Layer { Texture = tex, Size = size, Tint = tint });
                    sb.Append(' ').Append(tex.name).Append('(').Append(size.x.ToString("0")).Append('x').Append(size.y.ToString("0"))
                      .Append(" tint ").Append(tint).Append(')');
                }
                Plugin.Log.LogInfo(sb.ToString());
            }
            catch (System.Exception e)
            {
                Plugin.Log.LogWarning("BattleUi: cannot read end-turn button textures: " + e.Message);
            }
        }

        internal static Rect EndTurnRect;

        /// <summary>Lowest y the left-column boxes may reach: the game's Skip / Quit Battle buttons sit below it.</summary>
        internal static float LeftBottom { get { return Screen.height - 150f * Mathf.Max(0.5f, Screen.height / 1080f); } }

        /// <summary>Bottom-right "end turn" button; returns true when clicked.</summary>
        internal static bool EndTurnButton(string title, string phaseText)
        {
            if (!buttonLoaded) LoadButtonTextures();
            if (titleStyle == null)
            {
                titleStyle = new GUIStyle(GUI.skin.label) { alignment = TextAnchor.MiddleCenter, fontSize = 13, fontStyle = FontStyle.Bold, wordWrap = true };
                titleStyle.normal.textColor = new Color(0.95f, 0.9f, 0.8f);
                phaseStyle = new GUIStyle(GUI.skin.label) { alignment = TextAnchor.MiddleCenter, fontSize = 20, fontStyle = FontStyle.Bold };
                phaseStyle.normal.textColor = Color.white;
            }
            const float size = 128f, margin = 24f;
            var r = new Rect(Screen.width - size - margin, Screen.height - size - margin, size, size);
            EndTurnRect = r;
            bool hover = r.Contains(Event.current.mousePosition);
            if (buttonLayers.Count > 0)
            {
                float k = size / Mathf.Max(1f, buttonRefWidth);
                var old = GUI.color;
                foreach (var layer in buttonLayers)
                {
                    if (layer.Texture == null) continue;
                    float w = layer.Size.x * k, h = layer.Size.y * k;
                    Color c = layer.Tint;
                    if (!hover) c = new Color(c.r * 0.85f, c.g * 0.85f, c.b * 0.85f, c.a);
                    GUI.color = c;
                    GUI.DrawTexture(new Rect(r.center.x - w / 2f, r.center.y - h / 2f, w, h), layer.Texture, ScaleMode.ScaleToFit, true);
                }
                GUI.color = old;
            }
            else
            {
                GUI.Box(r, GUIContent.none);
            }
            GUI.Label(new Rect(r.x + 10, r.y + 24, r.width - 20, 36), title, titleStyle);
            GUI.Label(new Rect(r.x + 4, r.y + 56, r.width - 8, 40), phaseText, phaseStyle);
            return GUI.Button(r, GUIContent.none, GUIStyle.none);
        }

        // ------------------------------------------------------------------ scan view ship tooltip

        internal static void ScanTooltip()
        {
            var h = Planning.Hovered;
            if (h == null || !h.IsValid() || !Planning.InScanView() || WeaponPlanning.MouseOverPanel())
            {
                GameTooltip.HideIf("Ship");
                return;
            }
            var w = ShipPanel.Wrapper(h);
            if (w == null) return;
            Vector3 m = UnityEngine.Input.mousePosition;
            string content = null;
            try { content = w.Name; } catch { }
            GameTooltip.Show("Ship", w, content, null, new Vector2(m.x, Screen.height - m.y), 0.5f);
        }
    }
}
