using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;

namespace TacticalCombat
{
    /// <summary>
    /// A column of unit cards on the right edge of the screen, one per own ship: ship name on top, hull image,
    /// hull and shield bars over the image. Shown for the whole battle.
    ///  - Sorted by flotilla, then by size (largest first); each flotilla starts a new row, a third of a card apart.
    ///  - Medium and larger ships get a full-width card per row; small ships get half-width cards, two per row.
    ///  - Escorts sit to the left of the card of the ship they escort (outside the column).
    ///  - Click: select that ship (planner selection and the detailed panel on the left).
    ///  - Double click: also glide the free camera (FocusDuration) to FocusDistance from the ship, on the side it
    ///    came from, turning it to look straight at the ship (centred).
    /// </summary>
    internal static class UnitCards
    {
        private static readonly AccessTools.FieldRef<GalaxyEncounter, List<GalaxyEncounterShip>> shipsRef =
            AccessTools.FieldRefAccess<GalaxyEncounter, List<GalaxyEncounterShip>>("ships");
        private static readonly AccessTools.FieldRef<GalaxyEncounterShip, bool> isPlayerRef =
            AccessTools.FieldRefAccess<GalaxyEncounterShip, bool>("isPlayerEmpire");

        private const float FocusDistance = 150f, FocusDuration = 1.5f;

        private static readonly List<Rect> cardRects = new List<Rect>();
        private static readonly Dictionary<GalaxyEncounterShip, Rect> ownAt = new Dictionary<GalaxyEncounterShip, Rect>(), enemyAt = new Dictionary<GalaxyEncounterShip, Rect>();

        private static readonly Color PackBorder = new Color(0.45f, 0.95f, 1f, 0.35f), PackBorderSoft = new Color(0.45f, 0.95f, 1f, 0.12f);

        /// <summary>
        /// A faint cyan border around the cards of every pack: one box per run of adjacent rows (a pack split over
        /// flotillas gets one box per flotilla), with a wider, fainter second line for a soft edge.
        /// </summary>
        private static void PackBorders(Dictionary<GalaxyEncounterShip, Rect> at)
        {
            if (Event.current.type != EventType.Repaint || at.Count == 0) return;
            var packs = new Dictionary<ulong, List<Rect>>();
            foreach (var kv in at)
            {
                ulong lead;
                if (kv.Key == null || kv.Key.EncounterShip == null || !kv.Key.IsValid() ||
                    !Squads.PackLeaderOf(kv.Key.EncounterShip.EncounterEntityGUID, out lead)) continue;
                List<Rect> list;
                if (!packs.TryGetValue(lead, out list)) packs[lead] = list = new List<Rect>();
                list.Add(kv.Value);
            }
            var old = GUI.color;
            foreach (var list in packs.Values)
            {
                if (list.Count < 2) continue;
                list.Sort((a, b) => a.y.CompareTo(b.y));
                Rect box = list[0];
                for (int i = 1; i <= list.Count; i++)
                {
                    if (i < list.Count && list[i].y <= box.yMax + Gap + 1f)
                    {
                        box = Rect.MinMaxRect(Mathf.Min(box.xMin, list[i].xMin), Mathf.Min(box.yMin, list[i].yMin), Mathf.Max(box.xMax, list[i].xMax), Mathf.Max(box.yMax, list[i].yMax));
                        continue;
                    }
                    Outline(box, 3f, PackBorder);
                    Outline(box, 5f, PackBorderSoft);
                    if (i < list.Count) box = list[i];
                }
            }
            GUI.color = old;
        }

        private static void Outline(Rect r, float pad, Color c)
        {
            r = new Rect(r.x - pad, r.y - pad, r.width + 2f * pad, r.height + 2f * pad);
            GUI.color = c;
            GUI.DrawTexture(new Rect(r.x, r.y, r.width, 1f), white);
            GUI.DrawTexture(new Rect(r.x, r.yMax - 1f, r.width, 1f), white);
            GUI.DrawTexture(new Rect(r.x, r.y + 1f, 1f, r.height - 2f), white);
            GUI.DrawTexture(new Rect(r.xMax - 1f, r.y + 1f, 1f, r.height - 2f), white);
        }
        private static GUIStyle nameStyle, numberStyle;
        private static Texture2D white;

        private class Row
        {
            public GalaxyEncounterShip Big, SmallA, SmallB;
            public bool NewFlotilla;
        }

        /// <summary>True when the screen point (GUI coordinates) is over a unit card.</summary>
        internal static bool Overlaps(Rect r)
        {
            for (int i = 0; i < cardRects.Count; i++) if (cardRects[i].Overlaps(r)) return true;
            for (int i = 0; i < enemyRects.Count; i++) if (enemyRects[i].Overlaps(r)) return true;
            return (toggleRect.width > 0f && toggleRect.Overlaps(r)) || (enemyToggleRect.width > 0f && enemyToggleRect.Overlaps(r));
        }

        internal static bool Contains(Vector2 p)
        {
            for (int i = 0; i < cardRects.Count; i++) if (cardRects[i].Contains(p)) return true;
            for (int i = 0; i < enemyRects.Count; i++) if (enemyRects[i].Contains(p)) return true;
            return toggleRect.Contains(p) || enemyToggleRect.Contains(p);
        }

        private static void Bar(Rect r, float fraction, Color fill)
        {
            var old = GUI.color;
            GUI.color = new Color(0f, 0f, 0f, 0.6f);
            GUI.DrawTexture(r, white);
            GUI.color = fill;
            GUI.DrawTexture(new Rect(r.x, r.y, r.width * Mathf.Clamp01(fraction), r.height), white);
            GUI.color = old;
        }

        /// <summary>Ships of one side seen in this battle, in first-seen order (destroyed ships stay, greyed out).</summary>
        private static readonly List<GalaxyEncounterShip> knownOwn = new List<GalaxyEncounterShip>(), knownEnemy = new List<GalaxyEncounterShip>();
        private static readonly List<Rect> enemyRects = new List<Rect>();

        private static List<GalaxyEncounterShip> Known(bool player)
        {
            var known = player ? knownOwn : knownEnemy;
            var ge = ClientReplay.Active;
            var all = ge != null ? shipsRef(ge) : null;
            if (all != null)
                foreach (var s in all)
                    if (s != null && s.EncounterShip != null && isPlayerRef(s) == player && !known.Contains(s) && (player || !Stealth.IsHidden(s))) known.Add(s);
            for (int i = known.Count - 1; i >= 0; i--) if (known[i] == null || known[i].EncounterShip == null) known.RemoveAt(i);
            return known;
        }

        private static List<Row> BuildRows(List<GalaxyEncounterShip> ships, Dictionary<ulong, List<GalaxyEncounterShip>> escorts)
        {
            // Rows, flotilla by flotilla (in the order the flotillas first appear), biggest ships first inside a
            // flotilla: one row per medium+ ship, small ships paired. Every flotilla starts a new row. Escorts are
            // grouped under their capital (whatever flotilla they come from).
            var byGuid = new Dictionary<ulong, GalaxyEncounterShip>();
            foreach (var s in ships) byGuid[s.EncounterShip.EncounterEntityGUID] = s;
            var flotillaOrder = new List<ulong>();
            var flotillas = new Dictionary<ulong, List<GalaxyEncounterShip>>();
            foreach (var s in ships)
            {
                ulong capital;
                if (escorts != null && s.IsValid() && Squads.IsEscort(s, out capital) && !Squads.IsPackSquad(capital) && byGuid.ContainsKey(capital))
                {
                    List<GalaxyEncounterShip> list;
                    if (!escorts.TryGetValue(capital, out list)) escorts[capital] = list = new List<GalaxyEncounterShip>();
                    list.Add(s);
                    continue;
                }
                ulong f = s.EncounterShip.FlotillaEncounterGUID;
                List<GalaxyEncounterShip> members;
                if (!flotillas.TryGetValue(f, out members)) { flotillas[f] = members = new List<GalaxyEncounterShip>(); flotillaOrder.Add(f); }
                members.Add(s);
            }
            var rows = new List<Row>();
            foreach (var f in flotillaOrder)
            {
                var members = flotillas[f];
                // stable sort by size, largest first
                // pack members share a group key (the index of the pack's first ship here), so they sort together
                var group = new int[members.Count];
                var packFirst = new Dictionary<ulong, int>();
                for (int i = 0; i < members.Count; i++)
                {
                    ulong lead;
                    group[i] = i;
                    if (!members[i].IsValid() || !Squads.PackLeaderOf(members[i].EncounterShip.EncounterEntityGUID, out lead)) continue;
                    int f0;
                    if (packFirst.TryGetValue(lead, out f0)) group[i] = f0; else packFirst[lead] = i;
                }
                var sorted = new List<KeyValuePair<int, GalaxyEncounterShip>>();
                for (int i = 0; i < members.Count; i++) sorted.Add(new KeyValuePair<int, GalaxyEncounterShip>(i, members[i]));
                sorted.Sort((a, b) =>
                {
                    int c = Planning.SizeClass(b.Value).CompareTo(Planning.SizeClass(a.Value));
                    if (c != 0) return c;
                    c = group[a.Key].CompareTo(group[b.Key]);
                    return c != 0 ? c : a.Key.CompareTo(b.Key);
                });
                Row open = null;
                bool first = true;
                int prevGroup = -1;
                bool prevPack = false;
                foreach (var kv in sorted)
                {
                    var s = kv.Value;
                    Row row = null;
                    bool pack = group[kv.Key] != kv.Key || packFirst.ContainsValue(kv.Key);
                    if (group[kv.Key] != prevGroup && (pack || prevPack)) open = null; // a pack starts and ends its own rows
                    prevGroup = group[kv.Key];
                    prevPack = pack;
                    if (Planning.SizeClass(s) == 0)
                    {
                        if (open != null) { open.SmallB = s; open = null; }
                        else { row = open = new Row { SmallA = s }; }
                    }
                    else row = new Row { Big = s };
                    if (row == null) continue;
                    row.NewFlotilla = first && rows.Count > 0;
                    first = false;
                    rows.Add(row);
                }
            }
            return rows;
        }

        private const float CardW = 170f, Gap = 6f, Top = 100f, Margin = 16f; // Margin: as the left column's boxes
        private const float HalfW = (CardW - Gap) / 2f;

        private static float CardHeight(List<Row> rows)
        {
            float bottom = Screen.height - 128f - 24f - 16f; // keep clear of the end-turn button
            int breaks = 0;
            foreach (var row in rows) if (row.NewFlotilla) breaks++;
            // rows x (card + gap) plus a third of a card between flotillas
            return Mathf.Clamp((bottom - Top - rows.Count * Gap) / (rows.Count + breaks / 3f), 64f, 118f);
        }

        private static void EnsureStyles()
        {
            if (nameStyle != null) return;
            nameStyle = new GUIStyle(GUI.skin.label) { fontSize = 12, fontStyle = FontStyle.Bold, alignment = TextAnchor.MiddleCenter, clipping = TextClipping.Clip, wordWrap = false, padding = new RectOffset(0, 0, 0, 0) };
            nameStyle.normal.textColor = Color.white;
            numberStyle = new GUIStyle(GUI.skin.label) { fontSize = 12, fontStyle = FontStyle.Bold, alignment = TextAnchor.MiddleCenter, clipping = TextClipping.Clip, wordWrap = false, padding = new RectOffset(0, 0, 0, 0) };
            numberStyle.normal.textColor = Color.white;
            white = Texture2D.whiteTexture;
        }

        /// <summary>
        /// Replay, and planning in the tactical (scan) view: the enemy's unit cards on the left edge, mirrored (flotilla
        /// rows and small pairs as on the right), with their own show / hide button above (top left). Returns the x where
        /// the column ends (0 when nothing is drawn), so the left panels can move aside.
        /// </summary>
        internal static float OnGUIEnemies()
        {
            enemyRects.Clear();
            enemyAt.Clear();
            enemyToggleRect = new Rect(0, 0, 0, 0);
            if (ClientReplay.Active == null || Deployment.Active) return 0f;
            if (Planning.IsActive && !Planning.InScanView()) return 0f;
            enemyToggleRect = new Rect(Margin, Top - 36f, 140f, 28f);
            if (GUI.Button(enemyToggleRect, enemyHidden ? "Show enemy cards" : "Hide enemy cards")) enemyHidden = !enemyHidden;
            if (enemyHidden) return 0f;
            if (enemyFrame < 0 || Time.frameCount - enemyFrame >= 10 || Time.frameCount < enemyFrame)
            {
                enemyFrame = Time.frameCount;
                var enemy = Known(false);
                enemyRows = enemy.Count > 0 ? BuildRows(enemy, null) : null;
            }
            var rows = enemyRows;
            if (rows == null) return 0f;
            EnsureStyles();
            if (rows.Count == 0) return 0f;
            float cardH = CardHeight(rows);
            const float x = Margin;
            float y = Top;
            foreach (var row in rows)
            {
                if (row.NewFlotilla) y += cardH / 3f;
                if (row.Big != null) Card(row.Big, new Rect(x, y, CardW, cardH), false, enemyRects);
                else
                {
                    // mirrored order; a single small card sits at the left edge like the big ones
                    if (row.SmallB != null)
                    {
                        Card(row.SmallA, new Rect(x + HalfW + Gap, y, HalfW, cardH), true, enemyRects);
                        Card(row.SmallB, new Rect(x, y, HalfW, cardH), true, enemyRects);
                    }
                    else Card(row.SmallA, new Rect(x, y, HalfW, cardH), true, enemyRects);
                }
                y += cardH + Gap;
            }
            PackBorders(enemyAt);
            return x + CardW;
        }

        // planning and replay: a toggle above each column hides it (own: top right, enemy: top left)
        private static bool hidden, enemyHidden;
        private static Rect toggleRect, enemyToggleRect;

        private static bool InReplay { get { return ClientReplay.Active != null && !Deployment.Active; } }

        private static void Toggle()
        {
            toggleRect = new Rect(0, 0, 0, 0);
            if (!InReplay) return;
            toggleRect = new Rect(Screen.width - Margin - 130f, Top - 36f, 130f, 28f);
            if (GUI.Button(toggleRect, hidden ? "Show unit cards" : "Hide unit cards")) hidden = !hidden;
        }

        internal static void OnGUI()
        {
            cardRects.Clear();
            ownAt.Clear();
            if (ClientReplay.Active == null) return;
            Toggle();
            if (hidden && InReplay) return;
            // OnGUI runs for every GUI event (layout, repaint, input): build the layout once per frame
            if (layoutFrame < 0 || Time.frameCount - layoutFrame >= 10 || Time.frameCount < layoutFrame)
            {
                layoutFrame = Time.frameCount;
                var own = Known(true);
                ownEscorts = new Dictionary<ulong, List<GalaxyEncounterShip>>();
                ownRows = own.Count > 0 ? BuildRows(own, ownEscorts) : new List<Row>();
                ownSquadrons = DeployedSquadrons();
            }
            var rows = ownRows;
            var escorts = ownEscorts;
            var squadrons = ownSquadrons;
            if (rows == null || rows.Count == 0) return;
            EnsureStyles();

            float cardH = CardHeight(rows);
            float x = Screen.width - CardW - Margin;

            float y = Top;
            for (int i = 0; i < rows.Count; i++)
            {
                var row = rows[i];
                if (row.NewFlotilla) y += cardH / 3f;
                if (row.Big != null)
                {
                    var r = new Rect(x, y, CardW, cardH);
                    Card(row.Big, r, false, cardRects);
                    // squadron icons hang off the card's left side; each escort card (with its own squadrons) further left
                    float edge = x - SquadronIcons(row.Big, x, y, cardH, squadrons);
                    List<GalaxyEncounterShip> list;
                    if (escorts.TryGetValue(row.Big.EncounterShip.EncounterEntityGUID, out list))
                        for (int k = 0; k < list.Count; k++)
                        {
                            var er = new Rect(edge - Gap - HalfW, y, HalfW, cardH);
                            Card(list[k], er, true, cardRects);
                            edge = er.x - SquadronIcons(list[k], er.x, y, cardH, squadrons);
                        }
                }
                else
                {
                    // small ships: their squadrons hang off the row's left side too (A's first, then B's)
                    // a lone small ship sits on the right, flush with the screen edge
                    float ax = row.SmallB == null ? x + HalfW + Gap : x;
                    var ra = new Rect(ax, y, HalfW, cardH);
                    Card(row.SmallA, ra, true, cardRects);
                    float used = SquadronIcons(row.SmallA, ax, y, cardH, squadrons);
                    if (row.SmallB != null)
                    {
                        var rb = new Rect(x + HalfW + Gap, y, HalfW, cardH);
                        Card(row.SmallB, rb, true, cardRects);
                        SquadronIcons(row.SmallB, x - used, y, cardH, squadrons);
                    }
                }
                y += cardH + Gap;
            }
            PackBorders(ownAt);
        }

        // ------------------------------------------------------------------ deployed squadrons on the cards

        /// <summary>
        /// Launched own squadrons by the card they belong to: the ship they guard, the carrier of the bombers they
        /// escort, otherwise their own carrier.
        /// </summary>
        private static Dictionary<ulong, List<GalaxyEncounterModule_Squadron>> DeployedSquadrons()
        {
            var map = new Dictionary<ulong, List<GalaxyEncounterModule_Squadron>>();
            var ge = ClientReplay.Active;
            double now = ge != null ? ge.CurrentTime : 0.0;
            var carrierOf = new Dictionary<ulong, GalaxyEncounterShip>();
            foreach (var kv in SquadronUi.OwnSquadrons()) carrierOf[SquadronUi.Guid(kv.Value)] = kv.Key;
            foreach (var kv in SquadronUi.OwnSquadrons())
            {
                var sq = kv.Value;
                ulong g = SquadronUi.Guid(sq);
                if (!SquadronUi.Alive(sq) || !SquadronControl.Controlled.Contains(g) || SquadronControl.IsDockedAt(g, now)) continue;
                ulong card = kv.Key.EncounterShip.EncounterEntityGUID;
                var o = SquadronControl.OrderOf(g);
                if (o != null && o.Kind == SquadronControl.Kind.Guard)
                {
                    var guarded = WeaponPlanning.ShipByGuid(o.Target);
                    if (guarded != null && guarded.IsValid() && Planning.IsOwn(guarded)) card = o.Target;
                }
                else if (o != null && o.Kind == SquadronControl.Kind.Escort)
                {
                    GalaxyEncounterShip bc;
                    if (carrierOf.TryGetValue(o.Target, out bc) && bc.IsValid()) card = bc.EncounterShip.EncounterEntityGUID;
                }
                List<GalaxyEncounterModule_Squadron> list;
                if (!map.TryGetValue(card, out list)) map[card] = list = new List<GalaxyEncounterModule_Squadron>();
                list.Add(sq);
            }
            return map;
        }

        private static readonly Dictionary<bool, Texture2D> typeIcons = new Dictionary<bool, Texture2D>();

        /// <summary>The game's fighter / bomber icon (the one the battle report uses).</summary>
        internal static Texture2D TypeIcon(GalaxyEncounterModule_Squadron sq, bool bomber)
        {
            Texture2D t;
            if (typeIcons.TryGetValue(bomber, out t) && t != null) return t;
            string[] names = bomber ? new[] { "DamageAppliedByBomber", "SubCategoryModuleSquadronBomber" } : new[] { "DamageAppliedByFighter", "SubCategoryModuleSquadronFighter" };
            foreach (var n in names)
                foreach (var size in new[] { Gui.ImageSize.Medium, Gui.ImageSize.Small })
                {
                    try { t = Gui.GetTexture(n, size); } catch { t = null; }
                    if (t != null) { typeIcons[bomber] = t; return t; }
                }
            var gm = sq != null && sq.EncounterModule != null ? GameTooltip.Wrap(sq.EncounterModule.Module) : null;
            t = gm != null ? GameTooltip.Icon(gm) : null;
            if (t != null) typeIcons[bomber] = t;
            return t;
        }

        private static int layoutFrame = -1;
        private static int enemyFrame = -1;
        private static List<Row> enemyRows;
        private static List<Row> ownRows;
        private static Dictionary<ulong, List<GalaxyEncounterShip>> ownEscorts;
        private static Dictionary<ulong, List<GalaxyEncounterModule_Squadron>> ownSquadrons;

        /// <summary>
        /// Draws the squadrons attached to a card in columns of 4 (the size on every card, small or big), hanging off
        /// to the left of 'edgeX'. Returns the width used.
        /// </summary>
        private static float SquadronIcons(GalaxyEncounterShip ship, float edgeX, float top, float cardH, Dictionary<ulong, List<GalaxyEncounterModule_Squadron>> map)
        {
            List<GalaxyEncounterModule_Squadron> list;
            if (map == null || !map.TryGetValue(ship.EncounterShip.EncounterEntityGUID, out list) || list.Count == 0) return 0f;
            const float pad = 2f;
            const int perColumn = 4;
            float size = (cardH - (perColumn - 1) * pad) / perColumn;
            int columns = (list.Count + perColumn - 1) / perColumn;
            var ev = Event.current;
            for (int i = 0; i < list.Count; i++)
            {
                var sq = list[i];
                int c = i / perColumn, j = i % perColumn;
                var r = new Rect(edgeX - (c + 1) * (size + pad) - pad, top + j * (size + pad), size, size);
                if (ev.type == EventType.MouseDown && ev.button == 0 && ev.clickCount == 2 && r.Contains(ev.mousePosition))
                {
                    SquadronUi.Select(sq);
                    Focus(sq);
                    ev.Use();
                }
                else if (GUI.Button(r, GUIContent.none, GUIStyle.none)) SquadronUi.Select(sq);
                cardRects.Add(r);
                bool bomber = SquadronUi.IsBomber(sq);
                if (sq == SquadronUi.Selected) GameSkin.Highlight(r);
                var tex = TypeIcon(sq, bomber);
                float inset = size * 0.18f;
                var ir = new Rect(r.x + inset * 0.6f, r.y + inset, r.width - inset * 1.6f, r.height - 2f * inset);
                if (tex != null) GUI.DrawTexture(ir, tex, ScaleMode.ScaleToFit, true);
                else GUI.Label(ir, bomber ? "B" : "F", nameStyle);
                HealthArc(r, SquadronUi.HealthRatio(sq));
            }
            return columns * (size + pad) + pad;
        }

        // ---- health: a semicircle around the right half of the icon

        private const int ArcSteps = 24, ArcTex = 64;
        private static readonly Texture2D[] arcs = new Texture2D[ArcSteps + 1];

        /// <summary>Ring texture covering the right half, from the top clockwise to fraction (0..1) of the way down.</summary>
        private static Texture2D Arc(int step)
        {
            if (arcs[step] != null) return arcs[step];
            var t = new Texture2D(ArcTex, ArcTex, TextureFormat.ARGB32, false) { hideFlags = HideFlags.HideAndDontSave, wrapMode = TextureWrapMode.Clamp };
            float limit = 180f * step / ArcSteps;
            float outer = ArcTex * 0.5f - 0.5f, inner = outer - ArcTex * 0.11f, c = (ArcTex - 1) * 0.5f;
            var px = new Color[ArcTex * ArcTex];
            for (int y = 0; y < ArcTex; y++)
                for (int x = 0; x < ArcTex; x++)
                {
                    float dx = x - c, dy = y - c; // texture rows go up
                    float d = Mathf.Sqrt(dx * dx + dy * dy);
                    float a = Mathf.Atan2(dx, dy) * Mathf.Rad2Deg; // 0 = top, 90 = right, 180 = bottom
                    float alpha = 0f;
                    if (dx >= -0.5f && a >= -0.5f && a <= limit + 0.5f)
                    {
                        // soft edges
                        alpha = Mathf.Clamp01(outer - d + 0.5f) * Mathf.Clamp01(d - inner + 0.5f);
                    }
                    px[y * ArcTex + x] = new Color(1f, 1f, 1f, alpha);
                }
            t.SetPixels(px);
            t.Apply();
            arcs[step] = t;
            return t;
        }

        private static void HealthArc(Rect icon, float health)
        {
            health = Mathf.Clamp01(health);
            var r = new Rect(icon.x - 1f, icon.y - 1f, icon.width + 2f, icon.height + 2f);
            var old = GUI.color;
            GUI.color = new Color(0f, 0f, 0f, 0.6f);
            GUI.DrawTexture(r, Arc(ArcSteps)); // track
            int step = Mathf.RoundToInt(health * ArcSteps);
            if (step > 0)
            {
                GUI.color = Color.Lerp(new Color(0.9f, 0.2f, 0.15f, 0.95f), new Color(0.4f, 0.9f, 0.35f, 0.95f), health);
                GUI.DrawTexture(r, Arc(step));
            }
            GUI.color = old;
        }

        private static readonly Dictionary<ulong, KeyValuePair<long, string>> numberCache = new Dictionary<ulong, KeyValuePair<long, string>>();

        private static readonly Dictionary<ulong, KeyValuePair<int, string[]>> nameCache = new Dictionary<ulong, KeyValuePair<int, string[]>>();

        /// <summary>
        /// The ship's name and honorific, looked up again twice a second (a rename shows up then). Wide cards:
        /// 'Name “Honorific”' on one line (honorific null); narrow (small ship) cards: the honorific '“Honorific”' apart.
        /// </summary>
        private static string CardName(GalaxyEncounterShip s, bool narrow, out string honorific)
        {
            ulong g = s.EncounterShip.EncounterEntityGUID;
            KeyValuePair<int, string[]> c;
            if (!nameCache.TryGetValue(g, out c) || Time.frameCount - c.Key >= 30 || Time.frameCount < c.Key)
            {
                string n = ShipNames.Name(s);
                string h = ShipNames.Honorific(s);
                string q = h != null ? "“" + h + "”" : null;
                c = new KeyValuePair<int, string[]>(Time.frameCount, new[] { h != null ? n + " " + q : n, n, q });
                nameCache[g] = c;
            }
            honorific = narrow ? c.Value[2] : null;
            return narrow ? c.Value[1] : c.Value[0];
        }

        private static readonly GUIStyle[] nameSizes = new GUIStyle[4];
        private static readonly Dictionary<string, int> fitCache = new Dictionary<string, int>();

        /// <summary>The name style, a size or three smaller when the text would not fit the card's width.</summary>
        private static GUIStyle NameStyleFor(string text, float width)
        {
            int key;
            string ck = text + "|" + Mathf.RoundToInt(width);
            if (!fitCache.TryGetValue(ck, out key))
            {
                if (fitCache.Count > 500) fitCache.Clear();
                key = 0;
                var gc = new GUIContent(text);
                while (key < 3 && NameSize(key).CalcSize(gc).x > width) key++;
                fitCache[ck] = key;
            }
            return NameSize(key);
        }

        private static readonly Dictionary<int, GUIStyle> honorStyles = new Dictionary<int, GUIStyle>();

        /// <summary>The honorific line: italic, two sizes under the name, smaller still if it would not fit.</summary>
        private static GUIStyle HonorStyleFor(string text, float width)
        {
            var baseStyle = NameStyleFor(text, width);
            int size = Mathf.Min(baseStyle.fontSize, nameStyle.fontSize - 2);
            GUIStyle st;
            if (!honorStyles.TryGetValue(size, out st)) honorStyles[size] = st = new GUIStyle(nameStyle) { fontSize = size, fontStyle = FontStyle.Italic };
            return st;
        }

        private static GUIStyle NameSize(int step)
        {
            if (step == 0) return nameStyle;
            if (nameSizes[step] == null) nameSizes[step] = new GUIStyle(nameStyle) { fontSize = nameStyle.fontSize - step };
            return nameSizes[step];
        }


        private static string NumberText(GalaxyEncounterShip s, bool narrow, float hp, float sh, bool shields)
        {
            ulong g = s.EncounterShip.EncounterEntityGUID;
            long key = ((long)Mathf.RoundToInt(hp) << 32) ^ ((long)Mathf.RoundToInt(sh) << 1) ^ (narrow ? 1L : 0L);
            KeyValuePair<long, string> c;
            if (numberCache.TryGetValue(g, out c) && c.Key == key) return c.Value;
            string text = narrow
                ? "H " + hp.ToString("0") + (shields ? "  S " + sh.ToString("0") : "")
                : "Hull " + hp.ToString("0") + (shields ? "   Shield " + sh.ToString("0") : "");
            numberCache[g] = new KeyValuePair<long, string>(key, text);
            return text;
        }

        private static readonly Color DeadTint = new Color(0.4f, 0.4f, 0.4f, 0.75f);

        private static void Card(GalaxyEncounterShip s, Rect r, bool narrow, List<Rect> rects)
        {
            rects.Add(r);
            (rects == enemyRects ? enemyAt : ownAt)[s] = r;
            bool alive = Deployment.Active || s.IsValid(); // before the warp-in ships are not "alive" yet
            bool selected = Planning.IsSelected(s) || s == Planning.SelectedEnemy || (Deployment.Active && Deployment.IsSelected(s));
            var old = GUI.color;
            GUI.color = alive ? Color.white : DeadTint;
            GameSkin.Box(r);
            if (selected) GameSkin.Highlight(r);

            var w = ShipPanel.Wrapper(s);
            var tex = ShipPanel.Image(s, w);
            // name | ship image | hull and shield numbers | shield bar, hull bar
            string honorific;
            string cardName = CardName(s, narrow, out honorific);
            // small ship cards: the honorific on its own line under the name, the image that much smaller
            float lineH = 20f, honorH = honorific != null ? 17f : 0f, nameH = lineH + honorH, barH = 7f, barsH = 2f * barH + 6f;
            bool strip = r.height >= 88f;
            float stripH = strip ? 18f : 0f;
            var imgRect = new Rect(r.x + 4, r.y + nameH, r.width - 8, Mathf.Max(8f, r.height - nameH - 4f - stripH - barsH));
            if (tex != null) GUI.DrawTexture(imgRect, tex, ScaleMode.ScaleAndCrop, true);
            Shadowed(new Rect(r.x + 2, r.y + 1, r.width - 4, lineH), cardName, NameStyleFor(cardName, r.width - 4));
            if (honorific != null)
                Shadowed(new Rect(r.x + 2, r.y + lineH - 1f, r.width - 4, honorH), honorific, HonorStyleFor(honorific, r.width - 4));
            GUI.color = old;

            if (!alive)
            {
                // destroyed: greyed out, dark veil over the image, no bars
                GUI.color = new Color(0f, 0f, 0f, 0.55f);
                GUI.DrawTexture(imgRect, white);
                GUI.color = new Color(0.75f, 0.75f, 0.75f, 0.9f);
                Shadowed(new Rect(imgRect.x, imgRect.y + imgRect.height * 0.5f - 10f, imgRect.width, 20f), "Lost", numberStyle);
                GUI.color = old;
                return;
            }

            if (w != null)
            {
                float hp = 0f, hpMax = 1f, sh = 0f, shMax = 0f;
                try { hp = w.Health; hpMax = w.MaximumHealth; sh = w.Shield; shMax = w.MaximumShield; } catch { }
                var shieldBar = new Rect(imgRect.x + 2, imgRect.yMax + stripH + 2f, imgRect.width - 4, barH);
                var hullBar = new Rect(shieldBar.x, shieldBar.yMax + 2f, shieldBar.width, barH);
                if (shMax > 0f) Bar(shieldBar, sh / shMax, new Color(0.35f, 0.75f, 1f, 0.9f));
                float f = hpMax > 0f ? hp / hpMax : 0f;
                Bar(hullBar, f, Color.Lerp(new Color(0.9f, 0.2f, 0.15f, 0.9f), new Color(0.4f, 0.9f, 0.35f, 0.9f), f));
                if (strip)
                {
                    // hull and shields on their own strip between the image and the bars
                    var nr = new Rect(imgRect.x, imgRect.yMax + 1f, imgRect.width, stripH - 1f);
                    var oldC = GUI.color;
                    GUI.color = new Color(0f, 0f, 0f, 0.6f);
                    GUI.DrawTexture(nr, white);
                    GUI.color = oldC;
                    string text = NumberText(s, narrow, hp, sh, shMax > 0f);
                    Shadowed(nr, text, numberStyle);
                }
            }
            AttackRuns.DrawCardBadges(s, imgRect);
            Stealth.DrawCardTag(s, imgRect);

            var ev = Event.current;
            if (ev.type == EventType.MouseDown && ev.button == 0 && ev.clickCount == 2 && r.Contains(ev.mousePosition))
            {
                Select(s, "double click");
                Focus(s);
                ev.Use();
                return;
            }
            if (GUI.Button(r, GUIContent.none, GUIStyle.none)) Select(s, "click");
        }

        private static void Select(GalaxyEncounterShip s, string how)
        {
            if (!Planning.IsOwn(s))
            {
                // enemy card: inspect it (stats and offensive weapons on the left)
                Planning.Selected = null;
                Planning.Group.Clear();
                Planning.SelectedEnemy = s;
                Plugin.Log.LogInfo(Phase0Logging.Stamp() + " PLAN inspecting enemy ship " + s.EncounterShip.ShipGUID + " from its unit card (" + how + ")");
                return;
            }
            if (Deployment.Active) Deployment.Select(s);
            bool ctrl = UnityEngine.Input.GetKey(KeyCode.LeftControl) || UnityEngine.Input.GetKey(KeyCode.RightControl);
            if (ctrl && !Deployment.Active && how == "click") Planning.ToggleInSelection(s);
            else if (how == "double click" && Planning.IsSelected(s) && Planning.Group.Count > 0) { } // keep the group, just focus
            else Planning.SelectSingle(s);
            Plugin.Log.LogInfo(Phase0Logging.Stamp() + " PLAN selected ship " + s.EncounterShip.ShipGUID + " from its unit card (" + how + ")");
        }

        // ------------------------------------------------------------------ double click: camera to the ship

        private static GalaxyEncounterEntity focusShip;
        private static Vector3 focusStart, focusDir;
        private static Quaternion focusStartRot;
        private static float focusT;

        private static EncounterCameraFPSController FreeCamera(GalaxyEncounter ge)
        {
            return ge != null ? ge.CameraFPSController as EncounterCameraFPSController : null;
        }

        private static void Focus(GalaxyEncounterEntity s)
        {
            focusGroup.Clear();
            var ge = ClientReplay.Active;
            if (ge == null) return;
            try
            {
                if (ge.CameraModeCurrent != GalaxyEncounter.CameraMode.Free) ge.CameraModeCurrent = GalaxyEncounter.CameraMode.Free;
                var cam = FreeCamera(ge);
                if (cam == null) { Plugin.Log.LogWarning("UnitCards: no free camera to focus"); return; }
                cam.SetTarget(null); // a followed target would override the position
                focusShip = s;
                focusStart = cam.CameraPosition;
                focusStartRot = cam.CameraRotation;
                focusDir = cam.CameraPosition - s.Position;
                if (focusDir.sqrMagnitude < 1f) focusDir = -(cam.CameraRotation * Vector3.forward);
                focusDir.Normalize();
                focusT = 0f;
                Plugin.Log.LogInfo(Phase0Logging.Stamp() + " CAMERA focus on " + (ulong)s.EncounterEntityGUID);
            }
            catch (System.Exception e) { Plugin.Log.LogWarning("UnitCards: camera focus failed: " + e.Message); focusShip = null; }
        }

        // ------------------------------------------------------------------ control groups

        // Ctrl + 1..0: store the selected own ships as that group. 1..0: select the group; the same key twice within
        // DoubleTap seconds also glides the camera onto the group. Groups last for the battle.
        private const float DoubleTap = 0.4f;
        private static readonly List<GalaxyEncounterShip>[] groups = new List<GalaxyEncounterShip>[10];
        private static int lastGroupKey = -1;
        private static float lastGroupTime;
        private static readonly List<GalaxyEncounterShip> focusGroup = new List<GalaxyEncounterShip>();

        private static void ControlGroups()
        {
            if (ClientReplay.Active == null || Deployment.Active || GUIUtility.keyboardControl != 0) return;
            for (int n = 0; n < 10; n++)
            {
                if (!UnityEngine.Input.GetKeyDown(KeyCode.Alpha0 + n)) continue;
                bool ctrl = UnityEngine.Input.GetKey(KeyCode.LeftControl) || UnityEngine.Input.GetKey(KeyCode.RightControl);
                if (ctrl)
                {
                    var sel = Planning.SelectionAll();
                    sel.RemoveAll(s => s == null || !s.IsValid() || !Planning.IsOwn(s));
                    groups[n] = sel;
                    WeaponPlanning.Feedback(sel.Count > 0 ? "Control group " + n + ": " + sel.Count + " ship(s)" : "Control group " + n + " cleared");
                    Plugin.Log.LogInfo(Phase0Logging.Stamp() + " GROUP " + n + " set to " + sel.Count + " ship(s)");
                    lastGroupKey = -1;
                    return;
                }
                var g = groups[n];
                if (g == null) return;
                g.RemoveAll(s => s == null || !s.IsValid());
                if (g.Count == 0) { groups[n] = null; return; }
                Planning.SelectSingle(g[0]);
                for (int i = 1; i < g.Count; i++) Planning.Group.Add(g[i]);
                bool twice = lastGroupKey == n && Time.unscaledTime - lastGroupTime <= DoubleTap;
                lastGroupKey = n;
                lastGroupTime = Time.unscaledTime;
                if (twice) FocusGroup(g);
                Plugin.Log.LogInfo(Phase0Logging.Stamp() + " GROUP " + n + " selected (" + g.Count + " ship(s))" + (twice ? ", camera on the group" : ""));
                return;
            }
        }

        private static void FocusGroup(List<GalaxyEncounterShip> g)
        {
            Focus(g[0]);
            if (focusShip == null) return;
            focusGroup.Clear();
            focusGroup.AddRange(g);
            Vector3 c = GroupCentre(out var spread);
            var cam = FreeCamera(ClientReplay.Active);
            if (cam != null)
            {
                focusDir = cam.CameraPosition - c;
                if (focusDir.sqrMagnitude < 1f) focusDir = -(cam.CameraRotation * Vector3.forward);
                focusDir.Normalize();
            }
        }

        /// <summary>Middle of the focused group's live ships, and how far the farthest one is from it.</summary>
        private static Vector3 GroupCentre(out float spread)
        {
            Vector3 sum = Vector3.zero;
            int n = 0;
            foreach (var s in focusGroup) if (s != null && s.IsValid()) { sum += s.Position; n++; }
            spread = 0f;
            if (n == 0) return focusShip != null ? focusShip.Position : Vector3.zero;
            Vector3 c = sum / n;
            foreach (var s in focusGroup) if (s != null && s.IsValid()) spread = Mathf.Max(spread, Vector3.Distance(c, s.Position));
            return c;
        }

        /// <summary>Control group keys, and the camera glide to the focused ship or group (called every frame).</summary>
        internal static void Update()
        {
            try { ControlGroups(); } catch (System.Exception e) { Plugin.Log.LogWarning("UnitCards: control groups: " + e.Message); }
            if (focusShip == null) return;
            var ge = ClientReplay.Active;
            var cam = FreeCamera(ge);
            if (cam == null || focusShip == null || ge.CameraModeCurrent != GalaxyEncounter.CameraMode.Free) { focusShip = null; focusGroup.Clear(); return; }
            focusT += Time.unscaledDeltaTime / FocusDuration;
            float k = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(focusT));
            // end FocusDistance from the ship (or far enough to see the whole group) on the side the camera came from,
            // looking straight at it
            float spread = 0f;
            Vector3 ship = focusGroup.Count > 0 ? GroupCentre(out spread) : focusShip.Position;
            Vector3 goal = ship + focusDir * (FocusDistance + spread * 2f);
            Vector3 pos = Vector3.Lerp(focusStart, goal, k);
            Vector3 look = ship - pos;
            Quaternion lookRot = look.sqrMagnitude > 0.01f ? Quaternion.LookRotation(look) : focusStartRot;
            cam.CameraPosition = pos;
            cam.CameraRotation = Quaternion.Slerp(focusStartRot, lookRot, Mathf.Clamp01(k * 1.5f));
            if (focusT >= 1f) { focusShip = null; focusGroup.Clear(); }
        }

        internal static void Clear() { focusShip = null; cardRects.Clear(); enemyRects.Clear(); knownOwn.Clear(); knownEnemy.Clear(); layoutFrame = -1; ownRows = null; enemyFrame = -1; enemyRows = null; nameCache.Clear(); numberCache.Clear(); fitCache.Clear(); for (int i = 0; i < groups.Length; i++) groups[i] = null; focusGroup.Clear(); lastGroupKey = -1; }

        /// <summary>Text with a dark drop shadow, readable over ship images.</summary>
        private static void Shadowed(Rect r, string text, GUIStyle style)
        {
            var c = style.normal.textColor;
            style.normal.textColor = new Color(0f, 0f, 0f, 0.9f);
            GUI.Label(new Rect(r.x + 1f, r.y + 1f, r.width, r.height), text, style);
            style.normal.textColor = c;
            GUI.Label(r, text, style);
        }
    }
}
