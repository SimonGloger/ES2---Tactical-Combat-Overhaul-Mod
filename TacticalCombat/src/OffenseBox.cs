using System.Collections.Generic;
using System.Text;
using UnityEngine;

namespace TacticalCombat
{
    /// <summary>
    /// Ship designer: "Offensive Systems" box below Structural Information (left), cloned from that game box like
    /// the Ship Sector Defences box. Lists the design's weapon modules grouped by firing arc (a sub-header per arc),
    /// longest optimal range first within each arc. Each weapon: its module icon, its optimal range band and its
    /// least optimal one, with the band's reach in battle distance (mod range rules included).
    /// </summary>
    internal static class OffenseBox
    {
        private class Entry
        {
            public string GroupKey, GroupLabel;
            public int GroupOrder;
            public Texture2D Icon;
            public string Best, Worst;
            public int State; // 0 plain, 1 active, 2 inactive
            public float SortRange;
        }

        private static AgeTransform box, source;
        private static AgePrimitiveLabel title, textTemplate, headerTemplate;
        private static AgePrimitiveImage iconTemplate;
        private static readonly List<AgePrimitiveLabel> labels = new List<AgePrimitiveLabel>();
        private static readonly List<AgePrimitiveLabel> headers = new List<AgePrimitiveLabel>();
        private static readonly List<AgePrimitiveImage> icons = new List<AgePrimitiveImage>();
        private static readonly List<AgeTransform> separators = new List<AgeTransform>();
        private static readonly Dictionary<string, Texture2D> iconCache = new Dictionary<string, Texture2D>();
        private static float contentTop, lineH;
        private static bool failed, reported;

        /// <summary>A new designer show: try to build again if an earlier attempt failed, and report once why nothing shows.</summary>
        internal static void Retry() { failed = false; reported = false; }

        private static void Report(string why)
        {
            if (reported) return;
            reported = true;
            Plugin.Log.LogInfo("HullRules: offensive systems box not shown: " + why);
        }
        private static string shownSignature;

        internal static AgeTransform StructuralBox;

        // the box's frame and background, as Ship Sector Defences and the Ship Log boxes have (a copy of the Ship
        // Statistics box without its header, drawn just behind this box)
        private static GameBox frame;

        private static void Frame()
        {
            var stats = HullRules.StatsBox;
            if (stats == null || box == null || box.transform.parent == null) return;
            if (frame == null || frame.Box == null)
                frame = GameBox.Clone(stats, box.transform.parent, box.transform.GetSiblingIndex(), "", "TacticalOffenseFrame", false);
            Rect r = ScreenRect();
            if (r.width > 4f && r.height > 4f) frame.Place(r, HullRules.StatsScale);
        }
        private static AgeTransform container;

        internal static void Refresh()
        {
            var designer = HullRules.CurrentDesigner;
            var src = StructuralBox;
            if (designer == null) return;
            if (src == null) { if (designer.Shown) Report("Structural Information box not found"); return; }
            bool shown = designer.Shown && src.gameObject.activeInHierarchy;
            if (box != null && (source != src || container != designer.ShipDesignSlotItemsContainer)) { Object.Destroy(box.gameObject); box = null; }
            if (box == null && frame != null) { frame.Destroy(); frame = null; }
            if (!shown) { if (box != null) box.Visible = false; if (frame != null) frame.Hide(); return; }
            if (box == null && !failed) Build(src, designer.ShipDesignSlotItemsContainer);
            if (box == null) { Report("build failed"); return; }
            var design = designer.GuiShipDesign != null ? designer.GuiShipDesign.ShipDesign : null;
            if (design == null || design.Ship == null) { box.Visible = false; Report("no design loaded yet"); return; }
            box.Visible = true;
            Place(src);
            SizeTitle();
            Frame();
            // rebuild only when the fitted modules change (no allocation to check), or every 2 s for stat changes
            int hash = DesignHash(design.Ship);
            if (shownSignature != null && hash == shownHash && Time.frameCount - shownFrame < 120) return;
            shownHash = hash;
            shownFrame = Time.frameCount;
            var entries = Collect(design.Ship);
            string sig = Signature(entries);
            if (sig == shownSignature) return;
            shownSignature = sig;
            Fill(entries);
        }

        // ------------------------------------------------------------------ data

        private static List<Entry> Collect(Ship ship)
        {
            var list = new List<Entry>();
            var mods = ShipMods.Find(ship);
            if (ship.Sections == null) return list;
            foreach (var section in ship.Sections)
            {
                if (section == null || section.Modules == null) continue;
                foreach (var m in section.Modules)
                {
                    if (m == null || m.IsSlave || m.Slot == null || m.Slot.Definition == null) continue;
                    var sd = m.Definition as SquadronModuleDefinition;
                    if (sd != null)
                    {
                        bool bomber = sd.Type == SquadronModuleDefinition.SquadronType.Bomber;
                        float units = WeaponPlanning.Prop(m, SimulationProperties.ShipModule_Squadron.BaseUnitsCount.ToString());
                        float speed = WeaponPlanning.Prop(m, SimulationProperties.ShipModule_Squadron.Speed.ToString());
                        float dps = WeaponPlanning.Prop(m, "DamagePerSecond");
                        list.Add(new Entry
                        {
                            GroupKey = "~squadron", GroupLabel = "Squadrons", GroupOrder = 98, Icon = Icon(m),
                            Best = (bomber ? "Bombers: " : "Fighters: ") + units.ToString("0") + (units == 1f ? " unit" : " units") + ", speed " + speed.ToString("0"),
                            Worst = mods.BlockedHangars.Contains(m) ? "INACTIVE: its twin weapon slot must stay empty" : dps.ToString("0") + " DPS",
                            State = mods.BlockedHangars.Contains(m) ? 2 : 0,
                        });
                        continue;
                    }
                    var def = m.Definition as WeaponModuleDefinition;
                    if (def == null) continue;
                    if (def.Type == WeaponType.Flack)
                    {
                        // flak modules: at the very bottom, one group
                        list.Add(new Entry
                        {
                            GroupKey = "~flak", GroupLabel = "Flak  360°", GroupOrder = 99, Icon = Icon(m),
                            Best = "Flak: 0–" + WeaponTargeting.FlakRange.ToString("0") + ", all around",
                            Worst = WeaponPlanning.Prop(m, "DamagePerSecond").ToString("0") + " DPS vs missiles, pods, squadrons",
                        });
                        continue;
                    }
                    int empTier = Emp.TierOf(def.Name.ToString());
                    if (empTier > 0)
                    {
                        string problem = Emp.Problem(ship, m);
                        int turns = Emp.TurnsOf(empTier);
                        list.Add(new Entry
                        {
                            GroupKey = "~emp", GroupLabel = "EMP missiles", GroupOrder = 97, Icon = Icon(m),
                            Best = "Disables the target's weapons and\nengines for " + turns + (turns == 1 ? " turn" : " turns") + " (deals no damage)",
                            Worst = problem ?? "Ready: front slot, twin slot empty",
                            State = problem != null ? 2 : 1,
                        });
                        continue;
                    }
                    var e = new Entry();
                    Arc(m.Slot.Definition, out e.GroupKey, out e.GroupLabel, out e.GroupOrder);
                    e.Icon = Icon(m);
                    float factor = HullRules.RangeFactor(m.SimulationObject) * (1f + mods.RangePct / 100f);
                    string best = null, worst = null;
                    float bestPen = float.MaxValue, worstPen = float.MinValue, bestReach = 0f, worstReach = 0f;
                    if (def.AvailableRanges != null)
                        foreach (var r in def.AvailableRanges)
                        {
                            if (r.TargetingRangeDefinition == null || r.TargetingRangeDefinition.Hidden) continue;
                            string band = r.TargetingRangeDefinition.Name.ToString();
                            float pen = WeaponPlanning.Prop(m, band + "RangePenalty");
                            float reach = r.TargetingRangeDefinition.MaxValue * WeaponTargeting.RangeScale * factor;
                            if (pen < bestPen) { bestPen = pen; best = band; bestReach = reach; }
                            if (pen > worstPen) { worstPen = pen; worst = band; worstReach = reach; }
                        }
                    e.Best = best == null ? "Optimal: -" : "Optimal: " + best + "  (" + bestReach.ToString("0") + ")  " + Pct(bestPen);
                    e.Worst = worst == null ? "Least: -" : "Least: " + worst + "  (" + worstReach.ToString("0") + ")  " + Pct(worstPen);
                    e.SortRange = bestReach;
                    list.Add(e);
                }
            }
            foreach (var cm in mods.Modules)
            {
                ShipModsXml.Kind k; int tier;
                if (!ShipModsXml.Parse(cm.Definition.Name.ToString(), out k, out tier)) continue;
                bool blocked = k.Twin && (k.Key == "Turn" ? mods.TurnBlocked : k.Key == "Broadside" ? mods.BroadsideBlocked : k.Key == "Range" ? mods.RangeBlocked : k.Key == "SquadRelay" ? mods.SquadRelayBlocked : k.Key == "Forward" ? mods.ForwardBlocked : k.Key == "Retro" ? mods.RetroBlocked : k.Key == "Lateral" ? mods.LateralBlocked : k.Key == "Ram" ? mods.RamBlocked || mods.RamNotFront : k.Key == "Superstructure" ? mods.SuperBlocked : k.Key == "Overcharge" && mods.OverchargeBlocked);
                list.Add(new Entry
                {
                    GroupKey = "~~combat", GroupLabel = "Combat modules", GroupOrder = 101, Icon = Icon(cm),
                    Best = k.Key == "Overcharge"
                         ? "Each turn takes 20% of max shield\n(only while shields are above 50%);\n" + k.Values[tier] + "% of that amount is added as\nbonus damage to every laser / beam shot"
                         : k.Describe(tier),
                    Worst = k.Key == "Ram" && mods.RamNotFront ? "INACTIVE: front-facing weapon slots only"
                          : blocked ? "INACTIVE: its twin slot must stay empty"
                          : k.Twin ? "(uses its twin slot too)" : "",
                    State = blocked ? 2 : 1,
                });
            }
            int cloakLvl, antiLvl;
            string cloakProblem;
            Stealth.DesignerInfo(ship, out cloakLvl, out antiLvl, out cloakProblem);
            if ((cloakLvl > 0 || antiLvl > 0) && ship != null && ship.Sections != null)
                foreach (var sec in ship.Sections)
                {
                    if (sec == null || sec.Modules == null) continue;
                    foreach (var m in sec.Modules)
                    {
                        if (m == null || m.Definition == null) continue;
                        string mn = m.Definition.Name.ToString();
                        int c = StealthXml.CloakLevelOf(mn), a = StealthXml.AntiLevelOf(mn);
                        if (c > 0)
                            list.Add(new Entry
                            {
                                GroupKey = "~~stealth", GroupLabel = "Stealth", GroupOrder = 102, Icon = Icon(m),
                                Best = "Stealth Cloak " + c + ": hidden at battle start; revealed within\n" +
                                       Stealth.DetectionRange(c, 0).ToString("0") + " (no Anti-Cloak) to " + Stealth.DetectionRange(c, 3).ToString("0") + " (Anti-Cloak 3), or by firing",
                                Worst = cloakProblem ?? "Ready",
                                State = cloakProblem != null ? 2 : 1,
                            });
                        else if (a > 0)
                            list.Add(new Entry
                            {
                                GroupKey = "~~stealth", GroupLabel = "Stealth", GroupOrder = 102, Icon = Icon(m),
                                Best = "Anti-Cloak " + a + ": reveals cloak 1 / 2 / 3 within\n" + Stealth.DetectionRange(1, a).ToString("0") + " / " +
                                       Stealth.DetectionRange(2, a).ToString("0") + " / " + Stealth.DetectionRange(3, a).ToString("0"),
                                Worst = "",
                                State = 1,
                            });
                    }
                }
            var escort = EscortAuras.Find(ship);
            if (escort != null)
                list.Add(new Entry
                {
                    GroupKey = "~~escort", GroupLabel = escort.Target == EscortXml.PackTarget ? "Pack Lead module" : "Escort module", GroupOrder = 100, Icon = Icon(escort.Module),
                    Best = string.Format(escort.Effect.Text, escort.Percent),
                    Worst = escort.TwinBlocked ? "INACTIVE: its twin slot must stay empty" : EscortXml.TargetText(escort.Target) + " (uses its twin slot too)",
                    State = escort.TwinBlocked ? 2 : 1,
                });
            list.Sort((a, b) =>
            {
                int c = a.GroupOrder.CompareTo(b.GroupOrder);
                if (c == 0) c = string.CompareOrdinal(a.GroupKey, b.GroupKey);
                return c != 0 ? c : b.SortRange.CompareTo(a.SortRange);
            });
            return Merge(list);
        }

        /// <summary>Share of the damage dealt in that band (the game: damage x (1 - range penalty)).</summary>
        private static string Pct(float penalty) { return Mathf.RoundToInt((1f - penalty) * 100f) + "%"; }

        internal static void Arc(SlotDefinition slot, out string key, out string label, out int order)
        {
            if (slot.LinesOfSight == null || slot.LinesOfSight.Count == 0) { key = "none"; label = "No firing arc"; order = 9; return; }
            var los = slot.LinesOfSight[0];
            Vector3 d = los.Direction;
            string side;
            if (d.z > 0.7f) { side = "Front"; order = 0; }
            else if (d.z < -0.7f) { side = "Rear"; order = 3; }
            else { side = "Side"; order = 1; } // port and starboard together
            int angle = Mathf.RoundToInt(los.Angle);
            key = side + angle.ToString("000");
            if (order == 0) key = side + (999 - angle).ToString("000"); // wide front arcs first
            label = side + " arc  " + angle + "°";
        }

        private static Texture2D Icon(Module m)
        {
            string key = m.Definition.Name.ToString();
            Texture2D t;
            if (iconCache.TryGetValue(key, out t) && t != null) return t;
            var gm = GameTooltip.Wrap(m);
            t = gm != null ? GameTooltip.Icon(gm) : null;
            iconCache[key] = t;
            return t;
        }

        private static int shownHash, shownFrame;

        /// <summary>Identical systems (same group, icon and lines) shown once as "N x ...".</summary>
        private static List<Entry> Merge(List<Entry> list)
        {
            var result = new List<Entry>();
            var counts = new List<int>();
            foreach (var e in list)
            {
                int found = -1;
                for (int i = 0; i < result.Count; i++)
                {
                    var r = result[i];
                    if (r.GroupKey == e.GroupKey && r.Icon == e.Icon && r.Best == e.Best && r.Worst == e.Worst && r.State == e.State) { found = i; break; }
                }
                if (found >= 0) counts[found]++;
                else { result.Add(e); counts.Add(1); }
            }
            for (int i = 0; i < result.Count; i++)
                if (counts[i] > 1) result[i].Best = counts[i] + "x  " + result[i].Best;
            return result;
        }

        internal static int DesignHash(Ship ship)
        {
            if (ship == null || ship.Sections == null) return 0;
            int h = 17;
            foreach (var section in ship.Sections)
            {
                if (section == null || section.Modules == null) continue;
                foreach (var m in section.Modules)
                    h = h * 31 + (m != null && m.Definition != null ? m.Definition.GetHashCode() : 1) + (m != null && m.Slot != null ? m.Slot.GetHashCode() * 7 : 0);
            }
            return h;
        }

        private static string Signature(List<Entry> list)
        {
            var sb = new StringBuilder();
            foreach (var e in list)
                sb.Append(e.GroupKey).Append('|').Append(e.Best).Append('|').Append(e.Worst).Append('|').Append(e.State).Append('|')
                  .Append(e.Icon != null ? e.Icon.GetInstanceID() : 0).Append(';');
            return sb.ToString();
        }

        // ------------------------------------------------------------------ layout

        private static float boxW;
        private static float pad;
        private static float Pad { get { return pad; } }
        private const float ContentScale = 1.2f;

        private static List<Entry> lastEntries;
        private static float scroll, contentH, viewH, barInset;
        private static bool scrollable;
        private const float BarPixels = 12f;

        /// <summary>Lowest screen y (IMGUI) the box may reach: the game's Quit button sits in the bottom-left corner.</summary>
        private static float ScreenLimit { get { return Screen.height - 150f * Mathf.Max(0.5f, Screen.height / 1080f); } }

        /// <summary>Box on screen (IMGUI pixels); the box pivots at its top-left corner.</summary>
        private static Rect ScreenRect()
        {
            Rect g = box.GetGlobalPosition();
            float k = GameTooltip.AgeUnitsPerPixel(box);
            float s = box.LocalMatrix ? box.UniformScale : 1f;
            return new Rect(g.x / k, g.y / k, g.width * s / k, g.height * s / k);
        }

        // the text lines of an entry: Best and Worst, split at line breaks, long lines wrapped at word boundaries
        private const int WrapChars = 40;
        private static readonly Dictionary<Entry, List<string>> lineCache = new Dictionary<Entry, List<string>>();

        private static List<string> Lines(Entry e)
        {
            List<string> lines;
            if (lineCache.TryGetValue(e, out lines)) return lines;
            lines = new List<string>();
            foreach (var part in ((e.Best ?? "") + "\n" + (e.Worst ?? "")).Split('\n'))
            {
                string rest = part.TrimEnd();
                while (rest.Length > WrapChars)
                {
                    int cut = rest.LastIndexOf(' ', WrapChars);
                    if (cut <= 0) cut = WrapChars;
                    lines.Add(rest.Substring(0, cut).TrimEnd());
                    rest = "   " + rest.Substring(cut).TrimStart();
                }
                if (rest.Trim().Length > 0) lines.Add(rest);
            }
            if (lineCache.Count > 200) lineCache.Clear();
            lineCache[e] = lines;
            return lines;
        }

        private static void Fill(List<Entry> entries)
        {
            lastEntries = entries;
            float w = boxW;
            float step = lineH * 1.5f;             // line spacing
            float icon = step * 2f;
            float gap = pad * 0.5f * 2.5f;       // between weapon systems
            // total height first (header lines and rows), to know whether a scroll bar is needed
            float total = contentTop;
            if (entries.Count == 0) total += lineH;
            string g0 = null;
            foreach (var e in entries)
            {
                if (e.GroupKey != g0) { g0 = e.GroupKey; total += GroupStep(step) + pad * 0.3f; }
                total += Mathf.Max(icon, Lines(e).Count * step) + gap;
            }
            total += pad;
            contentH = total;
            float maxH = total;
            try
            {
                float k = GameTooltip.AgeUnitsPerPixel(box);
                float s = box.LocalMatrix ? box.UniformScale : 1f;
                float topPx = box.GetGlobalPosition().y / k;
                maxH = Mathf.Max(contentTop + icon * 2f, (ScreenLimit - topPx) * k / Mathf.Max(0.01f, s));
            }
            catch { }
            scrollable = total > maxH + 0.5f;
            viewH = scrollable ? maxH : total;
            scroll = scrollable ? Mathf.Clamp(scroll, 0f, total - maxH) : 0f;
            barInset = scrollable ? BarPixels * 1.6f * GameTooltip.AgeUnitsPerPixel(box) / Mathf.Max(0.01f, box.LocalMatrix ? box.UniformScale : 1f) : 0f;
            float left = pad + barInset; // the scroll bar sits on the left
            float colW = w - pad - left;
            float bottom = viewH - pad;
            float y = contentTop - scroll;
            int li = 0, hi = 0, ii = 0;
            string group = null;
            if (entries.Count == 0)
            {
                var l = Need(labels, li++, textTemplate, AgeTextAnchor.MiddleLeft);
                AgeText.Put(l, left, y, colW, lineH, ContentScale);
                AgeText.Set(l, "No weapon modules");
                y += lineH;
            }
            foreach (var e in entries)
            {
                if (e.GroupKey != group)
                {
                    group = e.GroupKey;
                    float hy = y + pad * 0.3f;
                    if (hy >= contentTop - 0.5f && hy + lineH <= bottom)
                    {
                        var h = Need(headers, hi++, headerTemplate ?? textTemplate, AgeTextAnchor.MiddleLeft);
                        AgeText.Put(h, left, hy, colW, HeaderLine, HeaderScale(h));
                        AgeText.Set(h, e.GroupLabel.ToUpperInvariant());
                    }
                    y += GroupStep(step) + pad * 0.3f;
                }
                var lines = Lines(e);
                float rowH = Mathf.Max(icon, lines.Count * step);
                bool visible = y >= contentTop - 0.5f && y + rowH <= bottom + 0.5f;
                if (visible)
                {
                    float x = left;
                    var img = NeedImage(ii++);
                    if (img != null)
                    {
                        var at = img.GetComponent<AgeTransform>();
                        at.X = x;
                        at.Y = y;
                        at.Width = icon;
                        at.Height = icon;
                        if (img.Image != e.Icon) img.Image = e.Icon;
                        at.Visible = e.Icon != null;
                    }
                    float tx = x + icon + pad * 0.5f, tw = colW - icon - pad * 0.5f;
                    for (int n = 0; n < lines.Count; n++)
                    {
                        var l = Need(labels, li++, textTemplate, AgeTextAnchor.MiddleLeft);
                        AgeText.Put(l, tx, y + n * step + (step - lineH) * 0.5f, tw, lineH, 0.85f * ContentScale);
                        AgeText.Set(l, lines[n]);
                        Tint(l, e.State);
                    }
                }
                y += rowH + gap;
            }
            Hide(labels, li);
            Hide(headers, hi);
            for (int i = ii; i < icons.Count; i++) if (icons[i] != null) icons[i].GetComponent<AgeTransform>().Visible = false;
            box.Height = viewH;
        }

        /// <summary>The scroll bar (left edge) and the mouse wheel over the box; every GUI event while the designer shows.</summary>
        internal static void ScrollGUI()
        {
            if (box == null || !box.Visible || !scrollable || lastEntries == null || Event.current == null) return;
            var designer = HullRules.CurrentDesigner;
            if (designer == null || !designer.Shown) return;
            Rect r = ScreenRect();
            float k = GameTooltip.AgeUnitsPerPixel(box);
            float s = box.LocalMatrix ? box.UniformScale : 1f;
            float top = r.y + contentTop * s / k;
            var bar = new Rect(r.x + 4f, top, BarPixels, Mathf.Max(20f, r.yMax - top - 6f));
            float before = scroll;
            var ev = Event.current;
            if (ev.type == EventType.ScrollWheel && r.Contains(ev.mousePosition))
            {
                scroll += ev.delta.y * lineH * 1.5f;
                ev.Use();
            }
            float viewContent = viewH - contentTop, all = contentH - contentTop;
            scroll = GUI.VerticalScrollbar(bar, scroll, viewContent, 0f, all);
            scroll = Mathf.Clamp(scroll, 0f, Mathf.Max(0f, contentH - viewH));
            if (Mathf.Abs(scroll - before) > 0.01f) Fill(lastEntries);
        }

        private static void Place(AgeTransform src)
        {
            float s = HullRules.StructuralScale;
            if (box.PivotMode != AgePivotMode.TOP_LEFT) box.PivotMode = AgePivotMode.TOP_LEFT;
            if (!box.LocalMatrix) box.LocalMatrix = true;
            if (Mathf.Abs(box.UniformScale - s) > 0.001f) box.UniformScale = s;
            if (Mathf.Abs(box.Width - boxW) > 0.5f) box.Width = boxW;
            // the title separator: as wide as the narrower box (same margin both sides)
            foreach (var sep in separators)
            {
                if (sep == null) continue;
                float sw = Mathf.Max(10f, boxW - 2f * Mathf.Max(0f, sep.X));
                if (sep.AttachRight) sep.AttachRight = false;
                if (Mathf.Abs(sep.Width - sw) > 0.5f) sep.Width = sw;
            }
            Rect r = src.GetGlobalPosition();
            Rect parent = box.transform.parent.GetComponent<AgeTransform>().GetGlobalPosition();
            float h = Mathf.Max(r.height, Capacity.RowBottom() + 10f - r.y); // the Capacity line, should the box not grow
            float x = r.x - parent.x, y = r.y + h * s + 8f - parent.y;
            if (Mathf.Abs(box.X - x) > 0.5f) box.X = x;
            if (Mathf.Abs(box.Y - y) > 0.5f) box.Y = y;
        }

        // soft colours for modules that work (green) or do not (red)
        private static readonly Color ActiveTint = new Color(0.72f, 0.95f, 0.72f, 1f), InactiveTint = new Color(1f, 0.66f, 0.62f, 1f);

        private static void Tint(AgePrimitiveLabel l, int state)
        {
            if (l == null) return;
            Color c = state == 1 ? ActiveTint : state == 2 ? InactiveTint : Color.white;
            if (l.TintColor != c) l.TintColor = c;
        }

        /// <summary>Group headers ("SIDE ARC", "FLAK") as large on screen as the sector names of Ship Sector Defences.</summary>
        private static float HeaderScale(AgePrimitiveLabel h)
        {
            float want = SectorBox.NamePx;
            if (want <= 0f || h == null || h.FontSize <= 0) return ContentScale;
            return want / (h.FontSize * HullRules.StructuralScale);
        }

        private static float HeaderLine { get { return headerTemplate != null ? lineH * HeaderScale(headerTemplate) / ContentScale : lineH; } }

        private static float GroupStep(float step) { return Mathf.Max(step, HeaderLine * 1.25f); }

        /// <summary>The box title as large on screen as the Ship Sector Defences title.</summary>
        private static void SizeTitle()
        {
            if (title == null || title.FontSize <= 0) return;
            float want = SectorBox.TitlePx;
            if (want <= 0f) return;
            float s = want / (title.FontSize * HullRules.StructuralScale);
            var at = title.AgeTransform;
            if (at == null) return;
            if (at.PivotMode != AgePivotMode.LEFT_CENTER) at.PivotMode = AgePivotMode.LEFT_CENTER;
            if (!at.LocalMatrix) at.LocalMatrix = true;
            if (Mathf.Abs(at.UniformScale - s) > 0.005f) at.UniformScale = s;
        }

        private static AgePrimitiveLabel Need(List<AgePrimitiveLabel> pool, int i, AgePrimitiveLabel template, AgeTextAnchor align)
        {
            while (pool.Count <= i) pool.Add(NewLabel(template, align));
            var l = pool[i];
            if (l != null) l.GetComponent<AgeTransform>().Visible = true;
            return l;
        }

        private static void Hide(List<AgePrimitiveLabel> pool, int from)
        {
            for (int i = from; i < pool.Count; i++) if (pool[i] != null) pool[i].GetComponent<AgeTransform>().Visible = false;
        }

        private static AgePrimitiveImage NeedImage(int i)
        {
            if (iconTemplate == null) return null;
            while (icons.Count <= i)
            {
                var go = Object.Instantiate(iconTemplate.gameObject);
                go.name = "TacticalWeaponIcon";
                go.transform.SetParent(box.transform, false);
                foreach (Transform c in go.transform) Object.Destroy(c.gameObject);
                var at = go.GetComponent<AgeTransform>();
                at.AttachTop = at.AttachBottom = at.AttachLeft = at.AttachRight = false;
                at.LocalMatrix = false;
                var img = go.GetComponent<AgePrimitiveImage>();
                img.TintColor = Color.white;
                icons.Add(img);
            }
            return icons[i];
        }

        private static AgePrimitiveLabel NewLabel(AgePrimitiveLabel template, AgeTextAnchor align)
        {
            if (template == null) return null;
            var go = Object.Instantiate(template.gameObject);
            go.name = "TacticalOffenseLabel";
            go.transform.SetParent(box.transform, false);
            foreach (Transform c in go.transform) Object.Destroy(c.gameObject);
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

        // ------------------------------------------------------------------ build the clone

        private const string TitleKey = "%ShipDesignStructuralInformationTitle";

        private static void Build(AgeTransform src, AgeTransform slots)
        {
            try
            {
                Rect r = src.GetGlobalPosition();
                var go = Object.Instantiate(src.gameObject);
                go.name = "TacticalOffensiveSystemsBox";
                // Not next to Structural Information: that parent arranges and stretches its children. Like the sector
                // box, it goes into the slot buttons' parent, drawn before the buttons.
                if (slots == null || slots.transform.parent == null) { failed = true; Object.Destroy(go); return; }
                go.transform.SetParent(slots.transform.parent, false);
                go.transform.SetSiblingIndex(slots.transform.GetSiblingIndex());
                container = slots;
                foreach (var mb in go.GetComponentsInChildren<MonoBehaviour>(true))
                    if (!mb.GetType().Name.StartsWith("Age") || mb.GetType().Name.StartsWith("AgeControl")) Object.Destroy(mb); // display only: no scripts, no input fields or buttons
                box = go.GetComponent<AgeTransform>();
                source = src;
                boxW = VisibleWidth(src);
                pad = boxW * 0.04f;
                // as wide as Structural Information (same frame width)
                box.AttachTop = box.AttachBottom = box.AttachLeft = box.AttachRight = false;
                foreach (var t in go.GetComponentsInChildren<AgeTransform>(true))
                {
                    t.IsTable = false;
                    t.AutoResizeWidth = false;
                    t.AutoResizeHeight = false;
                }

                var keep = new HashSet<Transform>();
                separators.Clear();
                AgePrimitiveLabel titleLabel = null;
                textTemplate = headerTemplate = null;
                foreach (var l in go.GetComponentsInChildren<AgePrimitiveLabel>(true))
                {
                    string t = l.Text ?? string.Empty;
                    if (titleLabel == null && (t == TitleKey || t.Equals("Structural Information", System.StringComparison.OrdinalIgnoreCase))) { titleLabel = l; continue; }
                    if (l.Font == null || t.Length == 0) continue;
                    if (t.StartsWith("%")) { if (headerTemplate == null) headerTemplate = l; }
                    else if (textTemplate == null) textTemplate = l;
                }
                if (textTemplate == null) textTemplate = headerTemplate;
                float boxH = Mathf.Max(1f, r.height);
                contentTop = 0f;
                // Header like Structural Information's own: the title, its separator and the first row are put
                // straight into the box at the same offsets they have in the original (measured on the original).
                AgeTransform firstRow = headerTemplate != null ? Original(src, headerTemplate.transform, go.transform) : null;
                if (titleLabel != null)
                {
                    var o = Original(src, titleLabel.transform, go.transform);
                    if (o != null) { Rect tr = o.GetGlobalPosition(); Adopt(titleLabel.GetComponent<AgeTransform>(), go.transform, tr.x - r.x, tr.y - r.y, tr.width, tr.height); contentTop = tr.yMax - r.y; }
                    Keep(keep, titleLabel.transform, go.transform);
                }
                iconTemplate = null;
                foreach (var img in go.GetComponentsInChildren<AgePrimitiveImage>(true))
                {
                    if (img.Image == null || img.transform == go.transform) continue;
                    var o = Original(src, img.transform, go.transform);
                    if (o == null) continue;
                    Rect ir = o.GetGlobalPosition();
                    if (ir.width >= 0.85f * r.width && ir.height < 0.2f * boxH && ir.y - r.y < 0.2f * boxH)
                    {
                        if (separators.Count > 0) continue; // the first one, under the title
                        Adopt(img.GetComponent<AgeTransform>(), go.transform, ir.x - r.x, ir.y - r.y, ir.width, ir.height);
                        Keep(keep, img.transform, go.transform); // the title separator
                        separators.Add(img.GetComponent<AgeTransform>());
                        contentTop = Mathf.Max(contentTop, ir.yMax - r.y);
                    }
                    else if (iconTemplate == null && ir.width < 0.15f * r.width && img.GetComponentsInChildren<AgePrimitiveLabel>(true).Length == 0)
                        iconTemplate = img;
                }
                foreach (var at in go.GetComponentsInChildren<AgeTransform>(true))
                    if (at.transform != go.transform && !keep.Contains(at.transform)) at.Visible = false;
                // the icon template stays hidden; clones of it are shown
                if (firstRow != null && firstRow.GetGlobalPosition().y - r.y > contentTop) contentTop = firstRow.GetGlobalPosition().y - r.y;
                else contentTop += Pad * 0.5f;
                contentTop = Mathf.Clamp(contentTop, 20f, 0.5f * boxH);
                lineH = Mathf.Clamp(textTemplate != null ? textTemplate.FontSize * 1.5f : 24f, 18f, 40f) * ContentScale;
                title = titleLabel;
                if (title != null) { title.DisableAutoLocalize = true; title.Text = "OFFENSIVE SYSTEMS"; }
                labels.Clear();
                headers.Clear();
                icons.Clear();
                shownSignature = null;
                Plugin.Log.LogInfo("HullRules: offensive systems box built from '" + src.name + "' (title " + (title != null) +
                                   ", text " + (textTemplate != null ? textTemplate.name : "none") + ", header " +
                                   (headerTemplate != null ? headerTemplate.name : "none") + ", icon " + (iconTemplate != null ? iconTemplate.name : "none") +
                                   ", content top " + contentTop.ToString("0") + ", line " + lineH.ToString("0") + ")");
            }
            catch (System.Exception e)
            {
                failed = true;
                if (box != null) Object.Destroy(box.gameObject);
                box = null;
                Plugin.Log.LogWarning("HullRules: offensive systems box could not be built: " + e);
            }
        }

        /// <summary>
        /// The Structural Information box is wider than its visible frame: measure the frame from its separator lines
        /// (rightmost image edge, plus the same margin as on the left).
        /// </summary>
        private static float VisibleWidth(AgeTransform src)
        {
            Rect r = src.GetGlobalPosition();
            float minX = float.MaxValue, maxX = float.MinValue;
            foreach (var img in src.GetComponentsInChildren<AgePrimitiveImage>(false))
            {
                if (img.transform == src.transform || img.Image == null) continue;
                var at = img.GetComponent<AgeTransform>();
                if (at == null || !at.Visible) continue;
                Rect g = at.GetGlobalPosition();
                if (g.width < 1f) continue;
                minX = Mathf.Min(minX, g.x);
                maxX = Mathf.Max(maxX, g.xMax);
            }
            float w = maxX > minX ? (maxX - r.x) + Mathf.Max(0f, minX - r.x) : src.Width;
            w = Mathf.Clamp(w, 0.3f * src.Width, src.Width);
            Plugin.Log.LogInfo("HullRules: structural box width " + src.Width.ToString("0") + ", visible frame " + w.ToString("0"));
            return w;
        }

        private static AgeTransform Original(AgeTransform src, Transform cloneChild, Transform cloneRoot)
        {
            string p = cloneChild.name;
            for (var t = cloneChild.parent; t != null && t != cloneRoot; t = t.parent) p = t.name + "/" + p;
            var o = src.transform.Find(p);
            return o != null ? o.GetComponent<AgeTransform>() : null;
        }

        /// <summary>Move a cloned part straight under the box at a fixed spot (no anchoring, no scaling).</summary>
        private static void Adopt(AgeTransform at, Transform root, float x, float y, float w, float h)
        {
            if (at == null) return;
            at.transform.SetParent(root, false);
            at.AttachTop = at.AttachBottom = at.AttachLeft = at.AttachRight = false;
            at.LocalMatrix = false;
            at.X = x;
            at.Y = y;
            at.Width = w;
            at.Height = h;
            at.Visible = true;
        }

        private static void Keep(HashSet<Transform> keep, Transform t, Transform root)
        {
            for (; t != null && t != root; t = t.parent) keep.Add(t);
        }
    }
}
