using System.Collections.Generic;
using System.Text;
using UnityEngine;

namespace TacticalCombat
{
    /// <summary>
    /// Ship info panel (left column, below the weapons and escorts panels) for the selected ship: the hull image
    /// the game uses for that design, and its current battle stats read through the game's own GuiBattleShip
    /// wrapper (the same values the battle screen shows: health, shields, absorption, firepower per type, crew).
    /// </summary>
    internal static class ShipPanel
    {
        private static readonly Dictionary<ulong, GuiBattleShip> wrappers = new Dictionary<ulong, GuiBattleShip>();
        private static readonly Dictionary<ulong, Texture2D> images = new Dictionary<ulong, Texture2D>();
        private static readonly Dictionary<ulong, float> retryAt = new Dictionary<ulong, float>();
        private static readonly HashSet<ulong> logged = new HashSet<ulong>();
        private static GUIStyle boxStyle, labelStyle, titleStyle;
        internal static Rect PanelRect;

        /// <summary>True while the player is typing a ship name (hotkeys should not react).</summary>
        internal static bool IsRenaming { get { return false; } } // ships are renamed in the Military screen now

        internal static void Clear()
        {
            wrappers.Clear();
            images.Clear();
            retryAt.Clear();
        }

        internal static GuiBattleShip Wrapper(GalaxyEncounterShip ship)
        {
            ulong key = ship.EncounterShip.EncounterEntityGUID;
            GuiBattleShip w;
            if (wrappers.TryGetValue(key, out w)) return w;
            try { w = new GuiBattleShip(ship.EncounterShip, EncounterEntityStatus.Alive); }
            catch (System.Exception e)
            {
                Plugin.Log.LogWarning("ShipPanel: cannot wrap ship " + key + ": " + e.Message);
                w = null;
            }
            wrappers[key] = w;
            return w;
        }

        internal static Texture2D Image(GalaxyEncounterShip ship, GuiBattleShip w)
        {
            ulong key = ship.EncounterShip.EncounterEntityGUID;
            Texture2D tex;
            // Unity's null check also catches textures the game has unloaded since: fetch again then.
            if (images.TryGetValue(key, out tex) && tex != null) return tex;
            float next;
            if (retryAt.TryGetValue(key, out next) && Time.realtimeSinceStartup < next) return null;
            tex = null;
            string source = null;
            var sizes = new[] { Gui.ImageSize.Large, Gui.ImageSize.Medium, Gui.ImageSize.Small };
            if (w != null)
                foreach (var s in sizes)
                {
                    try { tex = w.GetImage(s); } catch { }
                    if (tex != null) { source = "GuiBattleShip " + s; break; }
                }
            if (tex == null)
            {
                string hull = null;
                try { hull = ship.EncounterShip.Ship.ShipDesign.HullGuiElementName; } catch { }
                if (!string.IsNullOrEmpty(hull))
                    foreach (var s in sizes)
                    {
                        try { tex = Gui.GetTexture(hull, s); } catch { }
                        if (tex != null) { source = "hull element " + hull + " " + s; break; }
                    }
            }
            images[key] = tex;
            if (tex == null) retryAt[key] = Time.realtimeSinceStartup + 2f;
            if (logged.Add(key))
                Plugin.Log.LogInfo("ShipPanel: image for ship " + key + ": " + (tex != null ? source + " (" + tex.width + "x" + tex.height + ")" : "none found"));
            return tex;
        }

        private static string Pct(float v) { return (v * 100f).ToString("0") + "%"; }

        private static string titleName, titleHonorific, titleText;

        private static string TitleWithHonorific(string name, string honorific)
        {
            if (name != titleName || honorific != titleHonorific) { titleName = name; titleHonorific = honorific; titleText = name + " “" + honorific + "”"; }
            return titleText;
        }
        private static ulong cachedShip;
        private static int cachedUntil;
        private static string cachedStats, cachedTitle;
        private static float cachedStatsH = -1f, cachedWidth, cachedDetailsH;
        private static string cachedDetails;
        private static string[] cachedLines;
        private static float[] lineH = new float[0];
        private static readonly GUIContent oneLineContent = new GUIContent("Hg");
        private const float LineSpacing = 1.5f; // stats lines: 50 % more space between them (before the tightening below)
        private const float LinePitch = 0.7f;   // then the distance from line to line 30 % shorter

        internal static void OnGUI(GalaxyEncounterShip ship, float x, float y, float width)
        {
            PanelRect = new Rect(0, 0, 0, 0);
            if (ship == null || ship.EncounterShip == null) return;
            if (boxStyle == null)
            {
                boxStyle = new GUIStyle(GUI.skin.box) { alignment = TextAnchor.UpperLeft, fontSize = 14, wordWrap = true };
                labelStyle = new GUIStyle(GUI.skin.label) { fontSize = 15, wordWrap = true, richText = true };
                titleStyle = new GUIStyle(GUI.skin.label) { fontSize = 19, fontStyle = FontStyle.Bold, wordWrap = true };
                if (GameSkin.Active && GameSkin.TitleFont != null) titleStyle.font = GameSkin.TitleFont;
            }
            var w = Wrapper(ship);
            var tex = Image(ship, w);

            ulong key = ship.EncounterShip.EncounterEntityGUID;
            string title = null, stats;
            if (key == cachedShip && Time.frameCount < cachedUntil && cachedStats != null) { stats = cachedStats; title = cachedTitle; }
            else
            {
            var sb = new StringBuilder();
            if (w != null)
            {
                try { title = w.Title; } catch { }
                try
                {
                    sb.Append("<b>Hull</b>  ").Append(w.Health.ToString("0")).Append(" / ").Append(w.MaximumHealth.ToString("0"))
                      .Append("   (").Append(Pct(w.MaximumHealth > 0f ? w.Health / w.MaximumHealth : 0f)).Append(")\n");
                    sb.Append("<b>Shields</b>  ").Append(w.Shield.ToString("0")).Append(" / ").Append(w.MaximumShield.ToString("0")).Append('\n');
                    sb.Append("<b>Absorption:</b> plating ").Append(Pct(w.PlatingAbsorption)).Append(", shields ").Append(Pct(w.ShieldAbsorption)).Append('\n');
                    sb.Append("<b>Firepower:</b> kinetic ").Append(w.KineticPower.ToString("0")).Append(", missile ").Append(w.MissilePower.ToString("0"))
                      .Append(", laser ").Append(w.LaserPower.ToString("0")).Append(", beam ").Append(w.BeamPower.ToString("0")).Append('\n');
                    sb.Append("<b>Military power:</b> attack ").Append(w.ShipStatOffensiveMilitaryPowerProperty)
                      .Append(", defence ").Append(w.ShipStatDefensiveMilitaryPowerProperty).Append('\n');
                    sb.Append("<b>Crew</b> ").Append(w.ShipStatManpowerProperty).Append('\n');
                }
                catch (System.Exception e)
                {
                    sb.Append("(stats unavailable: ").Append(e.Message).Append(")\n");
                }
            }
            string sectors = SectorDefense.Summary(ship);
            if (sectors != null) sb.Append(sectors).Append('\n');
            sb.Append("<b>Move</b> ").Append(Planning.Range(ship).ToString("0")).Append(" per turn, turn ±")
              .Append(Planning.MaxTurn(ship).ToString("0")).Append("°, speed ").Append(Planning.MovementPoints(ship).ToString("0"));
            stats = sb.ToString();
            // block, size, command points; for a small ship written in as an escort (Ship Log): the ship it escorts
            string details = ShipNames.Details(ship, title);
            ShipLog.Entry le = null;
            try { le = ShipLog.Get(ship.EncounterShip.Ship, false); } catch { }
            if (le != null && !string.IsNullOrEmpty(le.EscortNote) && le.EscortNote.Trim().Length > 0) details += ", escort for " + le.EscortNote.Trim();
            if (stats != cachedStats || cachedLines == null) cachedLines = stats.Split('\n');
            cachedDetails = "(" + details + ")";
            cachedShip = key; cachedStats = stats; cachedTitle = title; cachedUntil = Time.frameCount + 10; cachedStatsH = -1f;
            }

            float imgH = tex != null ? Mathf.Min(140f, (width - 16f) * tex.height / Mathf.Max(1f, tex.width)) : 0f;
            float gap = labelStyle.lineHeight * (LineSpacing - 1f);
            float oneLine = labelStyle.CalcHeight(oneLineContent, 1000f);
            gap = (oneLine + gap) * LinePitch - oneLine; // may be negative: lines then sit closer than the label boxes
            if (cachedStatsH < 0f || Mathf.Abs(cachedWidth - width) > 0.5f)
            {
                if (lineH.Length != cachedLines.Length) lineH = new float[cachedLines.Length];
                cachedStatsH = 0f;
                for (int i = 0; i < cachedLines.Length; i++)
                {
                    lineH[i] = labelStyle.CalcHeight(new GUIContent(cachedLines[i]), width - 16f);
                    cachedStatsH += lineH[i] + (i > 0 ? gap : 0f);
                }
                cachedDetailsH = Mathf.Max(24f, labelStyle.CalcHeight(new GUIContent(cachedDetails), width - 16f));
                cachedWidth = width;
            }
            float statsH = cachedStatsH;
            string honorific = ShipNames.Honorific(ship);
            float h = 8f + 28f + cachedDetailsH + 10f + imgH + 6f + statsH + 8f;
            if (y + h > Screen.height - 8f) y = Mathf.Max(8f, Screen.height - 8f - h);
            PanelRect = new Rect(x, y, width, h);
            GameSkin.Box(PanelRect);
            float cy = y + 6f;
            // Bold: the ship's own name (renamed in the Military screen). Below, not bold: block, size, command points.
            // the honorific (Ship Log) behind the name, in the same line and colour: Name “Honorific”
            GUI.Label(new Rect(x + 8, cy, width - 16, 28), honorific != null ? TitleWithHonorific(ShipNames.Name(ship), honorific) : ShipNames.Name(ship), titleStyle);
            cy += 28f;
            GUI.Label(new Rect(x + 8, cy, width - 16, cachedDetailsH), cachedDetails, labelStyle);
            cy += cachedDetailsH;
            GameSkin.Separator(new Rect(x + 6, cy + 1, width - 12, 8));
            cy += 10f;
            if (tex != null)
            {
                GUI.DrawTexture(new Rect(x + 8, cy, width - 16, imgH), tex, ScaleMode.ScaleToFit, true);
                cy += imgH + 6f;
            }
            for (int i = 0; i < cachedLines.Length && i < lineH.Length; i++)
            {
                GUI.Label(new Rect(x + 8, cy, width - 16, lineH[i]), cachedLines[i], labelStyle);
                cy += lineH[i] + gap;
            }
        }
    }
}
