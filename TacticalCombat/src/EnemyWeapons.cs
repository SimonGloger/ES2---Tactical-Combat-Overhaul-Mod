using System.Collections.Generic;
using System.Text;
using UnityEngine;

namespace TacticalCombat
{
    /// <summary>
    /// "Offensive Weapons" box for a selected enemy ship (left column, below its stats; in place of the own-ship
    /// weapons box). Read only. Weapons grouped by firing arc (a sub-header per arc, like the designer's Offensive
    /// Systems box), each with its icon, name and type, its ideal range band with distances and damage share, every
    /// band's distances, and the 360° flak bubble of weapons that carry flak. Hangars are listed at the end.
    /// Hover a weapon: the game's module tooltip.
    /// </summary>
    internal static class EnemyWeapons
    {
        internal static Rect PanelRect;
        private static GUIStyle textStyle, headerStyle;
        private static Vector2 scroll;

        private class Row
        {
            public WeaponPlanning.WeaponInfo Info;
            public string GroupKey, GroupLabel;
            public int GroupOrder;
            public string Text;
            public float SortRange;
        }

        private static string Pct(float penalty) { return Mathf.RoundToInt((1f - penalty) * 100f) + "%"; }

        private static string TypeName(WeaponModuleDefinition def)
        {
            switch (def.Type)
            {
                case WeaponType.BoardingPod: return "Boarding pod";
                case WeaponType.KineticRailgun: return "Kinetic (railgun)";
                case WeaponType.AOE: return "Area effect";
                default: return def.Type.ToString();
            }
        }

        private static Row Build(WeaponPlanning.WeaponInfo w)
        {
            var row = new Row { Info = w };
            OffenseBox.Arc(w.Slot, out row.GroupKey, out row.GroupLabel, out row.GroupOrder);
            var def = w.Definition;
            float k = WeaponTargeting.RangeScale * w.RangeFactor;
            string best = null;
            float bestPen = float.MaxValue;
            var bands = new List<string>();
            if (def.AvailableRanges != null)
                foreach (var r in def.AvailableRanges)
                {
                    var rd = r.TargetingRangeDefinition;
                    if (rd == null || rd.Hidden) continue;
                    string band = rd.Name.ToString();
                    float pen = WeaponPlanning.Prop(w.Module, band + "RangePenalty");
                    string span = (rd.MinValue * k).ToString("0") + "–" + (rd.MaxValue * k).ToString("0");
                    bands.Add(band[0] + " " + span + " " + Pct(pen));
                    if (pen < bestPen) { bestPen = pen; best = band + " " + span + "  (" + Pct(pen) + " damage)"; }
                    row.SortRange = Mathf.Max(row.SortRange, rd.MaxValue * k);
                }
            var sb = new StringBuilder();
            sb.Append("<b>").Append(w.Name).Append("</b>  ").Append(TypeName(def)).Append('\n');
            sb.Append("Ideal: ").Append(best ?? "-").Append('\n');
            sb.Append(string.Join(" · ", bands.ToArray()));
            float flak = FlakReach(def);
            if (flak > 0f) sb.Append("\n+ flak 360°, 0–").Append(flak.ToString("0")).Append(" (missiles, pods, squadrons)");
            row.Text = sb.ToString();
            return row;
        }

        /// <summary>Reach of the hidden flak weapon riding on this module (0 if none).</summary>
        private static float FlakReach(WeaponModuleDefinition def)
        {
            if (def.SlaveModuleDefinitions == null) return 0f;
            float reach = 0f;
            foreach (var s in def.SlaveModuleDefinitions)
            {
                var fd = s != null ? s.ModuleDefinition as WeaponModuleDefinition : null;
                if (fd == null || fd.Type != WeaponType.Flack || fd.AvailableRanges == null) continue;
                foreach (var r in fd.AvailableRanges)
                    if (r.TargetingRangeDefinition != null)
                        reach = Mathf.Max(reach, r.TargetingRangeDefinition.MaxValue * WeaponTargeting.RangeScale);
            }
            return reach;
        }

        private static string Hangars(GalaxyEncounterShip ship)
        {
            int fighters = 0, bombers = 0;
            var sections = ship.EncounterShip.Sections;
            if (sections == null) return null;
            foreach (var section in sections)
            {
                if (section == null || section.Modules == null) continue;
                foreach (var m in section.Modules)
                {
                    var def = m != null && m.Module != null ? m.Module.Definition as SquadronModuleDefinition : null;
                    if (def == null || m.Module.IsSlave) continue;
                    if (def.Type == SquadronModuleDefinition.SquadronType.Bomber) bombers++; else fighters++;
                }
            }
            if (fighters + bombers == 0) return null;
            var parts = new List<string>();
            if (fighters > 0) parts.Add(fighters + " fighter hangar" + (fighters > 1 ? "s" : ""));
            if (bombers > 0) parts.Add(bombers + " bomber hangar" + (bombers > 1 ? "s" : ""));
            return string.Join(", ", parts.ToArray());
        }

        internal static void OnGUI(GalaxyEncounterShip enemy, float x, float y)
        {
            PanelRect = new Rect(0, 0, 0, 0);
            if (enemy == null || enemy.EncounterShip == null || Deployment.Active) return;
            if (textStyle == null)
            {
                textStyle = new GUIStyle(GUI.skin.label) { fontSize = 15, wordWrap = true, richText = true };
                headerStyle = new GUIStyle(GUI.skin.label) { fontSize = 14, fontStyle = FontStyle.Bold };
                headerStyle.normal.textColor = new Color(1f, 0.85f, 0.6f);
            }
            var rows = new List<Row>();
            foreach (var wp in WeaponPlanning.Weapons(enemy)) if (wp.Slot != null) rows.Add(Build(wp));
            rows.Sort((a, b) =>
            {
                int c = a.GroupOrder.CompareTo(b.GroupOrder);
                if (c == 0) c = string.CompareOrdinal(a.GroupKey, b.GroupKey);
                return c != 0 ? c : b.SortRange.CompareTo(a.SortRange);
            });
            foreach (var fw in WeaponPlanning.FlakWeapons(enemy)) // flak at the very bottom
                rows.Add(new Row
                {
                    Info = fw, GroupKey = "~flak", GroupLabel = "Flak (360°)", GroupOrder = 99,
                    Text = "<b>" + fw.Name + "</b>  Flak\nEnvelope 0–" + WeaponTargeting.FlakRange.ToString("0") + ", all around\n" +
                           WeaponPlanning.Prop(fw.Module, "DamagePerSecond").ToString("0") + " DPS vs missiles, boarding pods, squadrons",
                });
            string hangars = Hangars(enemy);

            const float icon = 52f, textW = 285f, w = icon + textW + 40f, headerH = 22f, gap = 8f;
            float inner = w - 28f;
            // measure
            float contentH = 2f;
            string group = null;
            var heights = new float[rows.Count];
            for (int i = 0; i < rows.Count; i++)
            {
                if (rows[i].GroupKey != group) { group = rows[i].GroupKey; contentH += headerH; }
                heights[i] = Mathf.Max(icon, textStyle.CalcHeight(new GUIContent(rows[i].Text), inner - icon - 8f));
                contentH += heights[i] + gap;
            }
            if (rows.Count == 0) contentH += 24f;
            if (hangars != null) contentH += headerH + 24f;

            float hdr = GameSkin.HeaderHeight(true);
            float h = Mathf.Min(hdr + contentH + 6f, BattleUi.LeftBottom - y);
            PanelRect = new Rect(x, y, w, h);
            GameSkin.Box(PanelRect, "Offensive Weapons", "Enemy ship - read only");

            var view = new Rect(x + 4, y + hdr, w - 8, h - hdr - 4f);
            var content = new Rect(0, 0, inner, contentH);
            scroll = GUI.BeginScrollView(view, scroll, content);
            Vector2 mouse = Event.current.mousePosition;
            WeaponPlanning.WeaponInfo hovered = null;
            float ry = 0f;
            group = null;
            if (rows.Count == 0) { GUI.Label(new Rect(4, ry, inner - 8, 24f), "no weapons", textStyle); ry += 24f; }
            for (int i = 0; i < rows.Count; i++)
            {
                var row = rows[i];
                if (row.GroupKey != group)
                {
                    group = row.GroupKey;
                    GUI.Label(new Rect(4, ry, inner - 8, headerH), row.GroupLabel.ToUpperInvariant(), headerStyle);
                    ry += headerH;
                }
                var wi = row.Info;
                if (wi.Icon == null && wi.Gui != null) wi.Icon = GameTooltip.Icon(wi.Gui);
                var iconRect = new Rect(2, ry, icon, icon);
                if (wi.Icon != null) GUI.DrawTexture(iconRect, wi.Icon, ScaleMode.ScaleToFit, true);
                else GUI.Box(iconRect, wi.Name);
                GUI.Label(new Rect(icon + 8, ry, inner - icon - 8f, heights[i]), row.Text, textStyle);
                if (new Rect(0, ry, inner, heights[i]).Contains(mouse)) hovered = wi;
                ry += heights[i] + gap;
            }
            if (hangars != null)
            {
                GUI.Label(new Rect(4, ry, inner - 8, headerH), "SQUADRONS", headerStyle);
                ry += headerH;
                GUI.Label(new Rect(4, ry, inner - 8, 24f), hangars, textStyle);
            }
            GUI.EndScrollView();

            if (Event.current.type == EventType.Repaint)
            {
                if (hovered != null && hovered.Gui != null)
                {
                    Vector3 m = UnityEngine.Input.mousePosition;
                    GameTooltip.Show(GameTooltip.ModuleClass, hovered.Gui, hovered.Gui.Title, enemy.Empire, new Vector2(m.x, Screen.height - m.y), 0.5f, PanelRect);
                }
                else GameTooltip.HideIf(GameTooltip.ModuleClass);
            }
        }
    }
}
