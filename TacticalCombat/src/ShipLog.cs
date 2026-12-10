using System.Collections.Generic;
using System.Text;
using Amplitude;
using Amplitude.Serialization;
using HarmonyLib;
using UnityEngine;

namespace TacticalCombat
{
    /// <summary>
    /// Ship Log (stage 1, see _Modding/ShipLog.md): a per-ship view of the ship designer, opened from the Military
    /// Status screen. With one built ship selected, the "Auto Upgrade" button next to Ship Overview becomes
    /// "Ship Log" and opens the game's designer bound to that ship (the game's own ship-bound mode: Apply Design
    /// refits this ship only). In that mode:
    ///  - the title reads SHIP LOG: name "honorific";
    ///  - the modules box sits further up and left, slightly smaller;
    ///  - the Structural Information ROLE line is free text (this ship only, display only);
    ///  - a SHIP ID box (name, honorific, motto) and an OFFICERS box are drawn next to the designer's own boxes.
    /// The name is the ship's own name (Ship.UserName, OrderRenameShip). Role, honorific and motto are saved with
    /// the ship in the save game as one extra attribute (the save format looks attributes up by name, so saves stay
    /// loadable with or without the mod).
    /// </summary>
    internal static class ShipLog
    {
        internal class Entry
        {
            public string Role = "", Honorific = "", Motto = "";
            public string EscortNote = ""; // small ships: the ship it is meant to escort (free text, optional)
            public float[] Deeds; // Deeds.Key counters (null: none yet)
            public List<Officers.Officer> Officers = new List<Officers.Officer>();
            public bool Empty
            {
                get
                {
                    if (Role.Length > 0 || Honorific.Length > 0 || Motto.Length > 0 || EscortNote.Length > 0 || Officers.Count > 0) return false;
                    if (Deeds != null) foreach (var d in Deeds) if (d > 0f) return false;
                    return true;
                }
            }
        }

        internal const int MottoMax = 100, NameMax = 32, RoleMax = 24;
        private const string SaveAttribute = "TacticalShipLog";
        private const string ButtonText = "Ship Log";

        // keyed by the ship object: a new game or a load creates new ships, so old entries never match
        private static readonly Dictionary<Ship, Entry> data = new Dictionary<Ship, Entry>();

        /// <summary>The ship whose log is open (null: the designer is in its normal mode).</summary>
        internal static Ship Current;
        private static ShipDesignModalWindow window;
        private static string pendingName; // shown while the rename order is on its way

        internal static Entry Get(Ship ship, bool create)
        {
            Entry e;
            if (ship == null) return null;
            if (data.TryGetValue(ship, out e)) return e;
            if (!create) return null;
            e = new Entry();
            data[ship] = e;
            return e;
        }

        /// <summary>Ships with Ship Log data.</summary>
        internal static List<Ship> Ships() { return new List<Ship>(data.Keys); }

        internal static string DisplayName(Ship ship)
        {
            if (ship == null) return "";
            if (ship == Current && pendingName != null)
            {
                if (ship.UserName == pendingName) pendingName = null; // order arrived
                else if (pendingName.Length > 0) return pendingName;
            }
            if (!string.IsNullOrEmpty(ship.UserName)) return ship.UserName;
            try { return GuiShip.GetTitle(ship); } catch { return "Ship"; }
        }

        // ------------------------------------------------------------------ saved with the ship

        [HarmonyPatch(typeof(Ship), nameof(Ship.SerializeAttributes))]
        private static class Save
        {
            private static void Postfix(Ship __instance, IAttributesSerializer serializer)
            {
                try
                {
                    if (serializer.Mode == Serializer.SerializationMode.Write)
                    {
                        var e = Get(__instance, false);
                        if (e != null && !e.Empty) serializer.SerializeAttribute(SaveAttribute, Encode(e));
                    }
                    else if (serializer.Mode == Serializer.SerializationMode.Read)
                    {
                        string s = serializer.SerializeAttribute<string>(SaveAttribute, null);
                        if (!string.IsNullOrEmpty(s)) data[__instance] = Decode(s);
                    }
                }
                catch (System.Exception ex) { Plugin.Log.LogWarning("ShipLog: save data: " + ex.Message); }
            }
        }

        // version 2: role|honorific|motto|deed counters (comma separated), with \ and | escaped (version 1: no counters)
        private static string Encode(Entry e)
        {
            var sb = new StringBuilder();
            if (e.Deeds != null)
                for (int i = 0; i < e.Deeds.Length; i++)
                {
                    if (i > 0) sb.Append(',');
                    sb.Append(e.Deeds[i].ToString("0.##", System.Globalization.CultureInfo.InvariantCulture));
                }
            return "4|" + Esc(e.Role) + "|" + Esc(e.Honorific) + "|" + Esc(e.Motto) + "|" + sb + "|" + Esc(TacticalCombat.Officers.Encode(e.Officers)) + "|" + Esc(e.EscortNote);
        }

        private static Entry Decode(string s)
        {
            var parts = new List<string>();
            var sb = new StringBuilder();
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                if (c == '\\' && i + 1 < s.Length) { char n = s[++i]; sb.Append(n == 'p' ? '|' : n); }
                else if (c == '|') { parts.Add(sb.ToString()); sb.Length = 0; }
                else sb.Append(c);
            }
            parts.Add(sb.ToString());
            var e = new Entry();
            if (parts.Count > 1) e.Role = parts[1];
            if (parts.Count > 2) e.Honorific = parts[2];
            if (parts.Count > 3) e.Motto = parts[3];
            if (parts.Count > 4 && parts[4].Length > 0)
            {
                var nums = parts[4].Split(',');
                e.Deeds = new float[Deeds.Count];
                for (int i = 0; i < nums.Length && i < e.Deeds.Length; i++)
                {
                    float v;
                    if (float.TryParse(nums[i], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out v)) e.Deeds[i] = v;
                }
            }
            if (parts.Count > 5) e.Officers = TacticalCombat.Officers.Decode(parts[5]);
            if (parts.Count > 6) e.EscortNote = parts[6];
            return e;
        }

        private static string Esc(string s)
        {
            return (s ?? "").Replace("\\", "\\\\").Replace("|", "\\p");
        }

        // ------------------------------------------------------------------ Military Status: Auto Upgrade -> Ship Log

        private static AgePrimitiveLabel buttonLabel;
        private static string buttonOriginalText, tooltipOriginal;
        private static bool buttonIsLog;

        /// <summary>The one built ship selected in Ships in Fleet and shown in Ship Overview (null otherwise).</summary>
        private static Ship SelectedShip()
        {
            try
            {
                var screen = Gui.GuiService.GetWindow<MilitaryScreen>();
                if (screen == null || !screen.Shown || screen.ShipsListPanel == null || screen.ShipDesignOverviewPanel == null) return null;
                var ov = screen.ShipDesignOverviewPanel;
                if (!ov.Shown || ov.GuiShipDesign == null) return null;
                var sel = screen.ShipsListPanel.GetSelectedShips();
                if (sel == null || sel.Count != 1) return null;
                var ship = sel[0];
                if (ship == null || ship.Disposed || ship.ShipDesign == null || ov.GuiShipDesign.Ship != ship) return null;
                if (ship.Empire != Gui.PlayerEmpire) return null;
                return ship;
            }
            catch { return null; }
        }

        private static void RefreshButton(ShipDesignsListPanel list)
        {
            if (list == null || list.AutoUpgradeShipDesignButton == null) return;
            var btn = list.AutoUpgradeShipDesignButton;
            if (buttonLabel == null)
                foreach (var l in btn.GetComponentsInChildren<AgePrimitiveLabel>(true))
                    if (!string.IsNullOrEmpty(l.Text)) { buttonLabel = l; break; }
            Ship ship = SelectedShip();
            var tip = btn.AgeTransform != null ? btn.AgeTransform.AgeTooltip : null;
            if (ship != null)
            {
                if (!buttonIsLog)
                {
                    if (buttonLabel != null) { buttonOriginalText = buttonLabel.Text; buttonLabel.Text = ButtonText; }
                    if (tip != null) { tooltipOriginal = tip.Content; tip.Content = "Open this ship's log: its name, honorific, motto and officers. Apply Design there refits this ship only."; }
                    buttonIsLog = true;
                }
                btn.Enable = true;
            }
            else if (buttonIsLog)
            {
                if (buttonLabel != null && buttonOriginalText != null) buttonLabel.Text = buttonOriginalText;
                if (tip != null && tooltipOriginal != null) tip.Content = tooltipOriginal;
                buttonIsLog = false;
                var d = list.SelectedGuiShipDesign;
                btn.Enable = d != null && !d.ShipDesign.IsMothershipDesign && d.ShipDesign.CanAutoUpgradeShipDesign();
            }
        }

        [HarmonyPatch(typeof(ShipDesignsListPanel), "RefreshButtons")]
        private static class ButtonOnListRefresh
        {
            private static void Postfix(ShipDesignsListPanel __instance) { RefreshButton(__instance); }
        }

        [HarmonyPatch(typeof(ShipDesignOverviewPanel), "Refresh")]
        private static class ButtonOnOverviewRefresh
        {
            private static void Postfix()
            {
                try
                {
                    var screen = Gui.GuiService.GetWindow<MilitaryScreen>();
                    if (screen != null && screen.Shown) RefreshButton(screen.ShipDesignsPanel);
                }
                catch { }
            }
        }

        [HarmonyPatch(typeof(MilitaryScreen), "ShipsListPanel_OnShipSelectionChanged")]
        private static class ButtonOnShipSelection
        {
            private static void Postfix(MilitaryScreen __instance) { RefreshButton(__instance.ShipDesignsPanel); }
        }

        [HarmonyPatch(typeof(ShipDesignsListPanel), "OnAutoUpgradeShipDesignCb")]
        private static class ButtonClick
        {
            private static bool Prefix()
            {
                if (!buttonIsLog) return true;
                Ship ship = SelectedShip();
                if (ship == null) return true;
                Open(ship);
                return false;
            }
        }

        // ------------------------------------------------------------------ open / close

        internal static void Open(Ship ship)
        {
            try
            {
                var dead = new List<Ship>();
                foreach (var k in data.Keys) if (k == null || k.Disposed) dead.Add(k);
                foreach (var k in dead) data.Remove(k);

                var w = Gui.GuiService.GetWindow<ShipDesignModalWindow>();
                if (w == null) return;
                bool captured;
                bool allowChanges = Editable(ship, out captured);
                Current = ship;
                window = w;
                pendingName = null;
                nameEdit = nameSyncedTo = ship.UserName ?? "";
                dropdownOpen = false;
                editingRole = editingMotto = false;
                focusedName = "";
                titleSearched = false;
                w.Bind(new GuiShip(ship), new GuiShipDesign(ship.ShipDesign), allowChanges);
                Gui.GuiService.ShowWindow(w);
                Plugin.Log.LogInfo("ShipLog: opened for ship " + ship.GUID + " '" + DisplayName(ship) + "'" + (allowChanges ? (captured ? " (design from elsewhere: editable here, Apply gives the ship its own design)" : "") : " (read only)"));
            }
            catch (System.Exception e)
            {
                Current = null;
                Plugin.Log.LogWarning("ShipLog: could not open: " + e);
            }
        }

        /// <summary>
        /// Whether the Ship Log may change this ship's layout. The game allows it only for the latest design of a
        /// model in the player's own design list, so a ship captured or stolen from another empire (or one whose
        /// design was deleted) stays read only everywhere. In the Ship Log such a ship may be changed too: Apply
        /// gives it a hidden design of its own (see ApplyForThisShip), so the other empire's design is never touched
        /// and nothing new appears in the design list. Designs of the player's own that are out of date or locked by
        /// prerequisites keep the game's rule.
        /// </summary>
        private static bool Editable(Ship ship, out bool captured)
        {
            captured = false;
            var design = ship.ShipDesign;
            if (design == null) return false;
            if (design.CanBeEditedBy(Gui.PlayerEmpire)) return true;
            var dod = Gui.PlayerEmpire.GetAgency<DepartmentOfDefense>();
            if (dod == null || dod.GetLatestShipDesignOfModel(design.Model) != null) return false;
            captured = true;
            return true;
        }

        private static void Close()
        {
            if (Current == null) return;
            RestoreModules();
            RestoreTitle();
            DestroyBoxes();
            Current = null;
            window = null;
            Typing = false;
            dropdownOpen = false;
            editingRole = editingMotto = false;
            focusedName = "";
            blocks.Clear();
            GUIUtility.keyboardControl = 0;
        }

        [HarmonyPatch(typeof(ShipDesignModalWindow), "OnBeginHide")]
        private static class CloseOnHide
        {
            private static void Prefix() { Close(); }
        }

        private static bool Mine(ShipDesignEditionPanel p)
        {
            return Current != null && p != null && p.GuiShip != null && p.GuiShip.Ship == Current;
        }

        private static ShipDesignEditionPanel Panel()
        {
            var p = HullRules.CurrentDesigner;
            return Mine(p) ? p : null;
        }

        /// <summary>The ship whose Ship Log shows this design (its figures then include the ship's bonuses), else null.</summary>
        internal static Ship ShipShownWith(GuiShipDesign g)
        {
            if (Current == null || g == null) return null;
            var p = Panel();
            return p != null && p.GuiShipDesign == g ? Current : null;
        }

        /// <summary>Redraws the window's damage figures (after the honorific changed).</summary>
        private static void RefreshStats()
        {
            var p = Panel();
            if (p == null) return;
            foreach (var n in new[] { "RefreshOffensiveAndDefensiveStats", "RefreshRangeEfficiency", "RefreshPowerBalance" })
                try { var m = AccessTools.Method(typeof(ShipDesignEditionPanel), n); if (m != null) m.Invoke(p, null); }
                catch (System.Exception e) { Plugin.Log.LogWarning("ShipLog: " + n + ": " + e.Message); }
        }

        // ------------------------------------------------------------------ Apply Design: a design of this ship alone

        // The game's ship-bound Apply posts OrderCreateAndApplyShipDesign with the design's own model number. That
        // would make the new layout the latest revision of the public design: it would replace it in the design list
        // and every ship of that design could refit to it. In the Ship Log the order gets a new model number instead
        // (the first time; later applies are new revisions of the ship's own model) and is hidden: the design belongs
        // to this ship only, is not listed or buildable, and fleet refits leave the ship alone.
        [HarmonyPatch(typeof(ShipDesignEditionPanel), nameof(ShipDesignEditionPanel.ApplyShipDesign))]
        private static class ApplyForThisShip
        {
            private static bool Prefix(ShipDesignEditionPanel __instance, System.EventHandler<TicketRaisedEventArgs> eventHandler)
            {
                if (!Mine(__instance) || __instance.GuiShipDesign == null || __instance.GuiShipDesign.ShipDesign == null) return true;
                try
                {
                    var pc = Gui.GetActivePlayerController();
                    var design = __instance.GuiShipDesign.ShipDesign;
                    // a ship with a design of its own gets a new revision of it; a ship from elsewhere (captured, or
                    // its hidden design came from another empire) gets a new model of the player's
                    var dod = __instance.InspectedEmpire.GetAgency<DepartmentOfDefense>();
                    bool own = Current.ShipDesign != null && Current.ShipDesign.Hidden && dod != null
                        && dod.GetLatestShipDesignOfModel(Current.ShipDesign.Model) == Current.ShipDesign;
                    var order = new OrderCreateAndApplyShipDesign(__instance.InspectedEmpire.Index, design, Current);
                    if (!own) order.Model = ShipDesign.ModelInvalid; // the server gives it a new model number
                    else order.Model = Current.ShipDesign.Model;
                    Traverse.Create(order).Property("Hidden").SetValue(true);
                    Traverse.Create(order).Property("Editable").SetValue(true);
                    pc.PostOrder(order, out var ticket, (sender, e) =>
                    {
                        Plugin.Log.LogInfo("ShipLog: ship " + order.ShipGUID + " refitted to its own design (model " + order.Model + ", result " + e.Result + ")");
                        if (eventHandler != null) eventHandler(sender, e);
                    });
                    Plugin.Log.LogInfo("ShipLog: Apply Design for ship " + Current.GUID + (own ? " (new revision of its own design)" : " (first own design)"));
                    return false;
                }
                catch (System.Exception ex)
                {
                    Plugin.Log.LogWarning("ShipLog: own design failed, using the game's apply: " + ex.Message);
                    return true;
                }
            }
        }

        /// <summary>Military Status design list: designs of single ships (hidden) are not listed.</summary>
        [HarmonyPatch(typeof(MilitaryScreen), "BuildListOfGuiShipDesigns")]
        private static class HideOwnDesigns
        {
            private static void Postfix(MilitaryScreen __instance)
            {
                if (__instance.GuiShipDesigns != null) __instance.GuiShipDesigns.RemoveAll(g => g == null || g.ShipDesign == null || g.ShipDesign.Hidden);
            }
        }

        // ------------------------------------------------------------------ title: SHIP LOG: name "honorific"

        private static AgePrimitiveLabel titlePrefix;
        private static string titlePrefixOriginal;
        private static bool titleSearched;

        [HarmonyPatch(typeof(ShipDesignModalWindow), "RefreshTitle")]
        private static class Title
        {
            private static void Postfix(ShipDesignModalWindow __instance)
            {
                if (Current != null && __instance == window) SetTitle();
            }
        }

        private static void SetTitle()
        {
            if (window == null || window.TitleShipDesignName == null) return;
            var name = window.TitleShipDesignName;
            if (!titleSearched || titlePrefix == null)
            {
                titleSearched = true;
                titlePrefix = null;
                // "SHIP DESIGN:" is its own label on the same line, left of the design name (not inside the designer panel)
                var panel = HullRules.CurrentDesigner;
                Rect ng = name.AgeTransform.GetGlobalPosition();
                var found = new StringBuilder();
                foreach (var l in window.GetComponentsInChildren<AgePrimitiveLabel>(true))
                {
                    if (l == name || l.AgeTransform == null) continue;
                    if (panel != null && l.transform.IsChildOf(panel.transform)) continue;
                    Rect g = l.AgeTransform.GetGlobalPosition();
                    bool sameLine = Mathf.Abs(g.center.y - ng.center.y) < Mathf.Max(8f, ng.height) && g.x < ng.x;
                    if (sameLine) found.Append(" '" + l.name + "'=" + l.Text);
                    if (sameLine && titlePrefix == null && !string.IsNullOrEmpty(l.Text)) titlePrefix = l;
                }
                Plugin.Log.LogInfo("ShipLog: window title labels left of the design name:" + (found.Length > 0 ? found.ToString() : " none"));
            }
            if (titlePrefix != null)
            {
                if (titlePrefixOriginal == null) titlePrefixOriginal = titlePrefix.Text;
                titlePrefix.DisableAutoLocalize = true;
                titlePrefix.Text = "SHIP LOG:";
            }
            var e = Get(Current, false);
            var h = e != null ? Honorifics.ById(e.Honorific) : null;
            string t = DisplayName(Current) + (h != null ? " \"" + h.Name + "\"" : "");
            name.Text = titlePrefix != null ? t : "Ship Log: " + t;
        }

        private static void RestoreTitle()
        {
            if (titlePrefix != null && titlePrefixOriginal != null)
            {
                titlePrefix.Text = titlePrefixOriginal;
                titlePrefix.DisableAutoLocalize = false;
            }
            titlePrefixOriginal = null;
        }

        // ------------------------------------------------------------------ role: free text

        [HarmonyPatch(typeof(ShipDesignEditionPanel), "RefreshRole")]
        private static class Role
        {
            private static void Postfix(ShipDesignEditionPanel __instance)
            {
                if (!Mine(__instance) || __instance.RoleLabel == null) return;
                var e = Get(Current, false);
                if (e != null && e.Role.Length > 0) __instance.RoleLabel.Text = e.Role;
            }
        }

        // ------------------------------------------------------------------ modules box: up and left, narrower

        // Not scaled: the module list clips its icons to its unscaled rectangle, so a scaled list loses icons.
        // It is moved and made narrower instead (fewer columns, the rest scrolls): every part as wide as the box
        // (header line, list) gets narrower, every part on its right side (the obsolete-modules toggle) moves left.
        // The game lays out anchored parts every frame from their attach offsets (AgeTransform.ComputeExtents), so an
        // anchored part is changed through its offsets; setting X or Width directly would only move its click area.
        private const float ModulesWidth = 0.85f;
        private class Saved { public AgeTransform T; public float X, Y, W, OL, OR, OT, OB; }
        private static readonly List<Saved> saved = new List<Saved>();
        private static AgeTransform modules;

        private static void Remember(AgeTransform t)
        {
            foreach (var x in saved) if (x.T == t) return;
            saved.Add(new Saved { T = t, X = t.X, Y = t.Y, W = t.Width, OL = t.PixelOffsetLeft, OR = t.PixelOffsetRight, OT = t.PixelOffsetTop, OB = t.PixelOffsetBottom });
        }

        /// <summary>Make a part 'd' narrower, its left edge staying put.</summary>
        private static void Narrow(AgeTransform t, float d)
        {
            Remember(t);
            if (t.AttachLeft && t.AttachRight) t.PixelOffsetRight += d;
            else if (t.AttachRight) { t.Width -= d; t.PixelOffsetRight += d; }
            else t.Width -= d;
        }

        /// <summary>Move a part by (dx, dy).</summary>
        private static void Shift(AgeTransform t, float dx, float dy)
        {
            Remember(t);
            if (dx != 0f)
            {
                if (t.AttachLeft) t.PixelOffsetLeft += dx;
                if (t.AttachRight) t.PixelOffsetRight -= dx;
                if (!t.AttachLeft && !t.AttachRight) t.X += dx;
            }
            if (dy != 0f)
            {
                if (t.AttachTop) t.PixelOffsetTop += dy;
                if (t.AttachBottom) t.PixelOffsetBottom -= dy;
                if (!t.AttachTop && !t.AttachBottom) t.Y += dy;
            }
        }

        private static void LayoutModules(ShipDesignEditionPanel p)
        {
            var m = p.ModulesGroup;
            var structural = OffenseBox.StructuralBox;
            if (m == null || structural == null) return;
            if (modules != m)
            {
                RestoreModules();
                modules = m;
                PlanNarrowing(p, m);
            }
            // top level with Structural Information, a small gap to its right (the drawn position lags a frame)
            float k = GameTooltip.AgeUnitsPerPixel(m);
            Rect s = structural.GetGlobalPosition();
            float wantX = s.x + s.width * HullRules.StructuralScale + 0.03f * UnityEngine.Screen.width * k;
            float wantY = s.y;
            Rect g = m.GetGlobalPosition();
            float dx = Mathf.Abs(g.x - wantX) > 0.5f ? wantX - g.x : 0f, dy = Mathf.Abs(g.y - wantY) > 0.5f ? wantY - g.y : 0f;
            if (dx != 0f || dy != 0f) Shift(m, dx, dy);
        }

        private static void PlanNarrowing(ShipDesignEditionPanel p, AgeTransform m)
        {
            Rect mg = m.GetGlobalPosition();
            float w0 = mg.width, delta = w0 * (1f - ModulesWidth);
            var table = p.ModulesTable != null ? p.ModulesTable.transform : null;
            var narrowed = new HashSet<AgeTransform>();
            var moved = new HashSet<AgeTransform>();
            var log = new StringBuilder();
            Narrow(m, delta);
            narrowed.Add(m);
            log.Append(" box(" + Anchors(m) + ")");
            foreach (var t in m.GetComponentsInChildren<AgeTransform>(true))
            {
                if (t == m) continue;
                if (table != null && (t.transform == table || t.transform.IsChildOf(table))) continue; // the module icons
                AgeTransform parent = null;
                for (var q = t.transform.parent; q != null; q = q.parent)
                {
                    var qa = q.GetComponent<AgeTransform>();
                    if (qa != null && (narrowed.Contains(qa) || moved.Contains(qa))) { parent = qa; break; }
                    if (q == m.transform) break;
                }
                if (parent != null && moved.Contains(parent)) continue; // moves with its parent
                if (parent == t.Parent && t.AttachRight)
                {
                    // follows its narrowed parent's right edge: narrower too if it is stretched, moved along if not
                    if (t.AttachLeft) narrowed.Add(t); else moved.Add(t);
                    continue;
                }
                Rect g = t.GetGlobalPosition();
                if (g.width >= 0.6f * w0)
                {
                    Narrow(t, delta);
                    narrowed.Add(t);
                    log.Append(" narrow '" + t.name + "'(" + Anchors(t) + ")");
                }
                else if (g.x + 0.5f * g.width - mg.x > 0.6f * w0)
                {
                    Shift(t, -delta, 0f);
                    moved.Add(t);
                    log.Append(" move '" + t.name + "'(" + Anchors(t) + ")");
                }
            }
            Plugin.Log.LogInfo("ShipLog: modules box" + log);
        }

        private static string Anchors(AgeTransform t)
        {
            return (t.AttachLeft ? "L" : "") + (t.AttachRight ? "R" : "") + (t.AttachTop ? "T" : "") + (t.AttachBottom ? "B" : "");
        }

        private static void RestoreModules()
        {
            for (int i = saved.Count - 1; i >= 0; i--)
            {
                var x = saved[i];
                if (x.T == null) continue;
                x.T.PixelOffsetLeft = x.OL; x.T.PixelOffsetRight = x.OR; x.T.PixelOffsetTop = x.OT; x.T.PixelOffsetBottom = x.OB;
                x.T.Width = x.W; x.T.X = x.X; x.T.Y = x.Y;
            }
            saved.Clear();
            modules = null;
        }

        /// <summary>Screen rectangle (GUI pixels, y down) of an unscaled AGE transform.</summary>
        private static Rect OnScreen(AgeTransform t, float scale, bool pivotRight)
        {
            Rect g = t.GetGlobalPosition();
            float k = GameTooltip.AgeUnitsPerPixel(t);
            float w = g.width * scale, h = g.height * scale;
            float x = pivotRight ? g.xMax - w : g.x;
            return new Rect(x / k, g.y / k, w / k, h / k);
        }

        /// <summary>A child of a scaled box (top-left pivot) on screen.</summary>
        private static Rect ChildScreen(AgeTransform child, AgeTransform box, float scale)
        {
            Rect b = box.GetGlobalPosition(), c = child.GetGlobalPosition();
            float k = GameTooltip.AgeUnitsPerPixel(box);
            return new Rect((b.x + (c.x - b.x) * scale) / k, (b.y + (c.y - b.y) * scale) / k, c.width * scale / k, c.height * scale / k);
        }

        // ------------------------------------------------------------------ the two new boxes (game look)

        private static GameBox idBox, officersBox;
        private static Rect idRect, officersRect;
        private static bool officersShown;
        private const float MottoLines = 3f;

        private static float BoxScale { get { return HullRules.StatsScale; } }

        private static void DestroyBoxes()
        {
            if (idBox != null) idBox.Destroy();
            if (officersBox != null) officersBox.Destroy();
            idBox = officersBox = null;
        }

        private static void LayoutBoxes(ShipDesignEditionPanel p)
        {
            var stats = HullRules.StatsBox;
            var slots = p.ShipDesignSlotItemsContainer;
            if (stats == null || modules == null || slots == null || slots.transform.parent == null) return;
            if (idBox == null || idBox.Box == null)
            {
                int index = slots.transform.GetSiblingIndex();
                idBox = GameBox.Clone(stats, slots.transform.parent, index, "SHIP ID", "TacticalShipIdBox");
                officersBox = GameBox.Clone(stats, slots.transform.parent, index, "OFFICERS", "TacticalOfficersBox");
                Plugin.Log.LogInfo("ShipLog: Ship ID and Officers boxes built from '" + stats.name + "'");
            }
            float W = UnityEngine.Screen.width, H = UnityEngine.Screen.height;
            Rect st = OnScreen(stats, HullRules.StatsScale, true);
            Rect md = OnScreen(modules, 1f, false);
            float x0 = md.xMax + 0.015f * W, x1 = st.x - 0.015f * W;
            float w = Mathf.Max(0.13f * W, x1 - x0);
            if (x0 + w > st.x - 4f) x0 = st.x - 4f - w;
            float header = idBox.HeaderPixels(BoxScale);
            float h = header + 6f + 4f * (Caption + 4f) + 3f * (Field + 10f) + MottoLines * MottoLineH + 10f + 16f;
            if (IsSmall(Current)) h += Caption + 4f + Field + 10f; // the escort note
            idRect = new Rect(x0, st.y, w, h);
            idBox.Place(idRect, BoxScale);

            Rect sec;
            officersShown = SectorBox.ScreenRect(out sec);
            if (officersShown)
            {
                float top = sec.yMax + 0.01f * H, bottom = 0.925f * H;
                officersShown = bottom - top > 60f;
                officersRect = new Rect(sec.x, top, sec.width, bottom - top);
            }
            if (officersShown) officersBox.Place(officersRect, BoxScale);
            else officersBox.Hide();
        }

        // ------------------------------------------------------------------ per frame

        internal static void Update()
        {
            if (Current == null) return;
            if (window == null || !window.Shown || Current.Disposed) { Close(); return; }
            var p = Panel();
            if (p == null || !p.Shown) return;
            try
            {
                LayoutModules(p);
                LayoutBoxes(p);
            }
            catch (System.Exception ex)
            {
                if (!layoutError) Plugin.Log.LogWarning("ShipLog: layout: " + ex);
                layoutError = true;
            }
        }

        private static bool layoutError;

        // ------------------------------------------------------------------ input: our boxes take the mouse and keys

        private static readonly List<Rect> blocks = new List<Rect>();
        /// <summary>True while one of the log's text fields has the keyboard.</summary>
        internal static bool Typing;

        private static bool MouseOnBox()
        {
            if (Current == null || blocks.Count == 0) return false;
            Vector2 m = UnityEngine.Input.mousePosition;
            m.y = UnityEngine.Screen.height - m.y;
            foreach (var r in blocks) if (r.Contains(m)) return true;
            return false;
        }

        [HarmonyPatch(typeof(AgeManager), "UpdateInteractivity")]
        private static class HideMouseFromGameGui
        {
            private static void Prefix(AgeManager __instance, out KeyValuePair<bool, Vector3> __state)
            {
                __state = new KeyValuePair<bool, Vector3>(__instance.ForceCursorPosition, __instance.ForcedCursorPosition);
                if (!MouseOnBox()) return;
                __instance.ForceCursorPosition = true;
                __instance.ForcedCursorPosition = new Vector3(-100f, -100f, 0f); // off screen: no game control sees the press
            }

            private static void Postfix(AgeManager __instance, KeyValuePair<bool, Vector3> __state)
            {
                __instance.ForceCursorPosition = __state.Key;
                __instance.ForcedCursorPosition = __state.Value;
            }
        }

        [HarmonyPatch(typeof(ShipDesignModalWindow), "HandleInput")]
        private static class KeysToTextFieldWindow
        {
            private static bool Prefix(ref bool __result)
            {
                if (!Typing) return true;
                __result = true;
                return false;
            }
        }

        [HarmonyPatch(typeof(InputManager), "HandleInput")]
        private static class KeysToTextFieldInput
        {
            private static bool Prefix(ref bool __result)
            {
                if (!Typing) return true;
                __result = true;
                return false;
            }
        }

        // ------------------------------------------------------------------ drawing (OnGUI)

        private const float Caption = 22f, Field = 32f, MottoLineH = 26f;
        private static GUIStyle caption, field, area, motto, hint, rowName, rowSmall, rowLocked, invisible, listStyle;
        private static string nameEdit = "", roleEdit = "", nameSyncedTo = "";
        private static bool dropdownOpen, editingRole, editingMotto, focusMotto, focusRole;
        private static Vector2 dropdownScroll;
        private static Texture2D fieldBack, fieldFocus, barBack, barFill, rowHover, listBack, rowBand, rowLine;
        private static GUIStyle rowLockedSmall;
        private static GUIStyle rowRight, rowRightDim, rowRightUnlocked, rowUnlocked;
        private static Texture2D stripeProgress;
        private static string focusedName = "";
        private static bool drawError;
        private static Rect honorificButton;

        private static void Styles()
        {
            if (caption != null) return;
            Font body = GameSkin.BodyFont;
            fieldBack = Bordered(new Color(0.02f, 0.04f, 0.06f, 0.55f), new Color(0.55f, 0.62f, 0.68f, 0.55f));
            fieldFocus = Bordered(new Color(0.02f, 0.04f, 0.06f, 0.75f), new Color(0.25f, 0.85f, 0.95f, 0.9f));
            caption = new GUIStyle(GUI.skin.label) { fontSize = 16, wordWrap = false, clipping = TextClipping.Clip, padding = new RectOffset(0, 0, 0, 0), alignment = TextAnchor.LowerLeft };
            caption.normal.textColor = new Color(0.62f, 0.68f, 0.72f, 1f);
            field = new GUIStyle(GUI.skin.textField) { fontSize = 19, wordWrap = false, clipping = TextClipping.Clip, padding = new RectOffset(8, 8, 4, 4), alignment = TextAnchor.MiddleLeft, border = new RectOffset(2, 2, 2, 2) };
            field.normal.background = fieldBack; field.hover.background = fieldBack;
            field.focused.background = fieldFocus; field.active.background = fieldFocus; field.onNormal.background = fieldBack;
            field.normal.textColor = field.hover.textColor = field.focused.textColor = field.active.textColor = new Color(0.92f, 0.95f, 0.97f, 1f);
            area = new GUIStyle(field) { wordWrap = true, alignment = TextAnchor.UpperLeft };
            motto = new GUIStyle(GUI.skin.label) { fontSize = 19, wordWrap = true, fontStyle = FontStyle.Italic, padding = new RectOffset(8, 8, 4, 4), alignment = TextAnchor.UpperLeft };
            motto.normal.textColor = motto.hover.textColor = new Color(0.9f, 0.93f, 0.95f, 1f);
            hint = new GUIStyle(motto) { fontSize = 18 };
            hint.normal.textColor = hint.hover.textColor = new Color(0.55f, 0.6f, 0.65f, 1f);
            rowName = new GUIStyle(GUI.skin.label) { fontSize = 19, wordWrap = false, clipping = TextClipping.Clip, padding = new RectOffset(0, 0, 0, 0), alignment = TextAnchor.MiddleLeft };
            rowName.normal.textColor = Color.white;
            rowSmall = new GUIStyle(rowName) { fontSize = 16 };
            rowSmall.normal.textColor = new Color(0.75f, 0.8f, 0.85f, 1f);
            rowLocked = new GUIStyle(rowName);
            rowLocked.normal.textColor = new Color(0.5f, 0.53f, 0.56f, 1f);
            rowLockedSmall = new GUIStyle(rowSmall); // locked deed and bonus lines: as small as the others (the name style cut long ones off)
            rowLockedSmall.normal.textColor = rowLocked.normal.textColor;
            invisible = new GUIStyle();
            if (body != null) foreach (var s in new[] { caption, field, area, motto, hint, rowName, rowSmall, rowLocked, rowLockedSmall }) s.font = body;
            barBack = Solid(new Color(0.15f, 0.17f, 0.19f, 1f));
            barFill = Solid(new Color(0.3f, 0.85f, 0.35f, 1f));
            rowHover = Solid(new Color(0.25f, 0.85f, 0.95f, 0.15f));
            rowBand = Solid(new Color(1f, 1f, 1f, 0.05f));
            rowLine = Solid(new Color(0.55f, 0.62f, 0.68f, 0.55f));
            rowRight = new GUIStyle(rowSmall) { alignment = TextAnchor.MiddleRight };
            rowRightDim = new GUIStyle(rowRight);
            rowRightDim.normal.textColor = new Color(0.5f, 0.53f, 0.56f, 1f);
            rowRightUnlocked = new GUIStyle(rowRight) { fontStyle = FontStyle.Bold };
            rowRightUnlocked.normal.textColor = new Color(0.45f, 0.95f, 0.5f, 1f);
            rowUnlocked = new GUIStyle(rowName) { fontStyle = FontStyle.Bold };
            rowUnlocked.normal.textColor = new Color(0.75f, 1f, 0.78f, 1f);
            stripeProgress = Solid(new Color(0.25f, 0.75f, 0.95f, 1f));
            listBack = Bordered(new Color(0.05f, 0.07f, 0.09f, 0.97f), new Color(0.55f, 0.62f, 0.68f, 0.6f));
            // drawn as a 9-slice box: a plain stretched texture would blow its 1-pixel border up into wide grey bands
            listStyle = new GUIStyle { border = new RectOffset(2, 2, 2, 2) };
            listStyle.normal.background = listBack;
        }

        private static Texture2D Solid(Color c)
        {
            var t = new Texture2D(1, 1) { hideFlags = HideFlags.HideAndDontSave };
            t.SetPixel(0, 0, c);
            t.Apply();
            return t;
        }

        private static Texture2D Bordered(Color fill, Color border)
        {
            var t = new Texture2D(6, 6, TextureFormat.ARGB32, false) { hideFlags = HideFlags.HideAndDontSave, filterMode = FilterMode.Point };
            for (int x = 0; x < 6; x++)
                for (int y = 0; y < 6; y++)
                    t.SetPixel(x, y, x == 0 || y == 0 || x == 5 || y == 5 ? border : fill);
            t.Apply();
            return t;
        }

        internal static void OnGUI()
        {
            if (Current == null || window == null || !window.Shown || idBox == null) return;
            var p = Panel();
            if (p == null || !p.Shown) return;
            if (Covered())
            {
                // a message box (e.g. "lose your changes?") lies over the designer: draw nothing, take no input
                if (Event.current.type == EventType.Repaint) blocks.Clear();
                if (Typing) { GUIUtility.keyboardControl = 0; Typing = false; }
                dropdownOpen = false;
                return;
            }
            try
            {
                Styles();
                var ev = Event.current;
                if (ev.type == EventType.Repaint) blocks.Clear();
                Entry e = Get(Current, true);
                string before = focusedName;

                // the ship's name, unless the player is typing in the field
                if (pendingName != null && Current.UserName == pendingName) pendingName = null;
                if (before != "ShipLogName" && pendingName == null && (Current.UserName ?? "") != nameSyncedTo)
                {
                    nameSyncedTo = Current.UserName ?? "";
                    nameEdit = nameSyncedTo;
                }

                // Enter commits, Escape leaves the field (handled before the fields so the keys never reach them)
                if (ev.type == EventType.KeyDown && before.StartsWith("ShipLog") &&
                    (ev.keyCode == KeyCode.Return || ev.keyCode == KeyCode.KeypadEnter || ev.keyCode == KeyCode.Escape))
                {
                    if (ev.keyCode == KeyCode.Escape && before == "ShipLogName") nameEdit = nameSyncedTo;
                    if (ev.keyCode == KeyCode.Escape && before == "ShipLogRole") { editingRole = false; roleEdit = ""; }
                    GUI.FocusControl("");
                    GUIUtility.keyboardControl = 0;
                    ev.Use();
                }

                // the open honorific list lies over other controls: they must not take its clicks (they are drawn first)
                bool shield = dropdownOpen && ev.type != EventType.Repaint && DropdownRect().Contains(ev.mousePosition);
                bool was = GUI.enabled;
                if (shield) GUI.enabled = false;
                DrawIdBox(e);
                DrawOfficers();
                DrawRole(p, e);
                GUI.enabled = was;
                if (dropdownOpen) DrawDropdown(e);

                // which field has the keyboard now (only known after the named fields were drawn)
                string now = GUI.GetNameOfFocusedControl() ?? "";
                if (now != before)
                {
                    if (before == "ShipLogName") CommitName();
                    if (before == "ShipLogRole") CommitRole(p, e);
                    if (before == "ShipLogMotto") editingMotto = false;
                    focusedName = now;
                }
                Typing = now.StartsWith("ShipLog");
                if (Typing && AgeManager.Instance != null && AgeManager.Instance.FocusedControl != null) AgeManager.Instance.FocusedControl = null;
            }
            catch (System.Exception ex)
            {
                if (!drawError) Plugin.Log.LogWarning("ShipLog: drawing: " + ex);
                drawError = true;
            }
        }

        private static MessageBoxWindow messageBox;

        /// <summary>True while one of the game's message boxes is open (it is drawn over the designer).</summary>
        internal static bool Covered()
        {
            try
            {
                if (messageBox == null) messageBox = Gui.GuiService.GetWindow<MessageBoxWindow>();
                return messageBox != null && messageBox.Shown;
            }
            catch { return false; }
        }

        private static GuiShip levelShip;
        private static string levelText = "";
        private static int levelAt;

        /// <summary>"Rookie III   1 / 60 XP" (refreshed twice a second).</summary>
        private static string LevelText()
        {
            if (levelShip == null || levelShip.Ship != Current || Time.frameCount >= levelAt)
            {
                levelAt = Time.frameCount + 30;
                try
                {
                    if (levelShip == null || levelShip.Ship != Current) levelShip = new GuiShip(Current);
                    string lvl = LevelName(levelShip.Level.ToString());
                    float xp = levelShip.CurrentExperience, next = levelShip.NextLevelExperience;
                    levelText = (string.IsNullOrEmpty(lvl) ? "Level ?" : lvl) + "      " + Mathf.Floor(xp).ToString("0") +
                                (next > 0f ? " / " + Mathf.Ceil(next).ToString("0") : "") + " XP";
                }
                catch { levelText = "-"; }
            }
            return levelText;
        }

        private static readonly string[] LevelNames = { "Recruit", "Green", "Trained", "Seasoned", "Veteran", "Elite", "Ace", "Legendary", "Mythic" };

        /// <summary>"ShipLevel02" -> "Green (level 2)" (the game has no texts for these levels).</summary>
        internal static string LevelName(string descriptor)
        {
            int n = 0;
            foreach (char c in descriptor ?? "") if (c >= '0' && c <= '9') n = n * 10 + (c - '0');
            if (n <= 0) return "Level ?";
            return LevelNames[Mathf.Clamp(n, 0, LevelNames.Length - 1)] + " (level " + n + ")";
        }

        private static void DrawIdBox(Entry e)
        {
            Rect r = idRect;
            var ev = Event.current;
            if (ev.type == EventType.Repaint) blocks.Add(r);
            const float pad = 12f;
            float x = r.x + pad, iw = r.width - 2f * pad;
            float y = r.y + idBox.HeaderPixels(BoxScale) + 6f;

            // SHIP NAME
            GUI.Label(new Rect(x, y, iw, Caption), "SHIP NAME", caption);
            y += Caption + 4f;
            var nameRect = new Rect(x, y, iw, Field);
            GUI.SetNextControlName("ShipLogName");
            nameEdit = GUI.TextField(nameRect, nameEdit ?? "", NameMax, field);
            if (nameEdit.Length == 0 && focusedName != "ShipLogName" && ev.type == EventType.Repaint)
                GUI.Label(nameRect, UnnamedText(), hint);
            y += Field + 10f;

            // ESCORT FOR (small ships, optional): the ship it is meant to escort
            if (IsSmall(Current))
            {
                GUI.Label(new Rect(x, y, iw, Caption), "ESCORT FOR (OPTIONAL)", caption);
                y += Caption + 4f;
                var noteRect = new Rect(x, y, iw, Field);
                GUI.SetNextControlName("ShipLogEscortNote");
                e.EscortNote = GUI.TextField(noteRect, e.EscortNote ?? "", NameMax, field);
                if (e.EscortNote.Length == 0 && focusedName != "ShipLogEscortNote" && ev.type == EventType.Repaint)
                    GUI.Label(noteRect, "The ship it escorts", hint);
                y += Field + 10f;
            }

            // LEVEL
            GUI.Label(new Rect(x, y, iw, Caption), "LEVEL", caption);
            y += Caption + 4f;
            GUI.Label(new Rect(x, y, iw, Field), LevelText(), levelStyle ?? (levelStyle = new GUIStyle(field) { normal = { background = null }, hover = { background = null } }));
            y += Field + 10f;

            // HONORIFIC
            GUI.Label(new Rect(x, y, iw, Caption), "HONORIFIC", caption);
            y += Caption + 4f;
            honorificButton = new Rect(x, y, iw, Field);
            var hd = Honorifics.ById(e.Honorific);
            if (GUI.Button(honorificButton, (hd != null ? hd.Name : "None"), field)) dropdownOpen = !dropdownOpen;
            if (ev.type == EventType.Repaint)
                GUI.Label(new Rect(honorificButton.xMax - 26f, honorificButton.y, 20f, Field), dropdownOpen ? "▲" : "▼", rowSmall);
            y += Field + 10f;

            // MOTTO
            GUI.Label(new Rect(x, y, iw, Caption), "MOTTO" + (editingMotto ? "  " + e.Motto.Length + "/" + MottoMax : ""), caption);
            y += Caption + 4f;
            var mr = new Rect(x, y, iw, MottoLines * MottoLineH + 8f);
            if (editingMotto)
            {
                GUI.SetNextControlName("ShipLogMotto");
                string t = GUI.TextArea(mr, e.Motto, MottoMax, area);
                e.Motto = t.Replace("\n", " ").Replace("\r", "");
                if (focusMotto) { GUI.FocusControl("ShipLogMotto"); focusMotto = false; }
            }
            else
            {
                string shown = e.Motto.Length > 0 ? "“" + e.Motto + "”" : "Click to write a motto";
                if (GUI.Button(mr, shown, e.Motto.Length > 0 ? motto : hint)) { editingMotto = true; focusMotto = true; }
            }
        }

        internal static bool IsSmall(Ship ship)
        {
            try { return ship != null && ship.SimulationObject.Tags.Contains(TagNames.ShipSizeSmall); } catch { return false; }
        }

        /// <summary>' "Honorific" (escort note)' for the ship tooltip's title; "" if neither is set.</summary>
        /// <summary>
        /// The ship tooltip's title: name, "Honorific", (escort note). A note written into the name itself in brackets
        /// at its end ("Scomber (Incarmine)") is moved behind the honorific as well.
        /// </summary>
        internal static string TooltipTitle(Ship ship, string name)
        {
            var e = Get(ship, false);
            if (e == null) return name;
            var h = Honorifics.ById(e.Honorific);
            string note = (e.EscortNote ?? "").Trim();
            string n = name.TrimEnd();
            if (note.Length == 0 && h != null && !string.IsNullOrEmpty(ship.UserName) && n.EndsWith(")")) // not the revision "(2)" of an unnamed ship
            {
                int open = n.LastIndexOf(" (");
                if (open > 0) { note = n.Substring(open + 2, n.Length - open - 3); n = n.Substring(0, open); }
            }
            if (h == null && note.Length == 0) return name;
            return n + (h != null ? " “" + h.Name + "”" : "") + (note.Length > 0 ? " (" + note + ")" : "");
        }

        internal static string TitleSuffix(Ship ship)
        {
            var e = Get(ship, false);
            if (e == null) return "";
            var h = Honorifics.ById(e.Honorific);
            string s = h != null ? " \u201C" + h.Name + "\u201D" : "";
            if (!string.IsNullOrEmpty(e.EscortNote)) s += " (" + e.EscortNote.Trim() + ")";
            return s;
        }

        private static string unnamedText;
        private static Ship unnamedFor;

        private static string UnnamedText()
        {
            if (unnamedFor != Current || unnamedText == null) { unnamedFor = Current; unnamedText = "Unnamed (" + DesignName() + ")"; }
            return unnamedText;
        }

        private static string DesignName()
        {
            try { return Current.ShipDesign.LocalizedName; } catch { return "design name"; }
        }

        private static void CommitName()
        {
            string n = (nameEdit ?? "").Trim();
            if (n == nameSyncedTo) return;
            try
            {
                var pc = Gui.GetActivePlayerController();
                if (pc == null || pc.Empire == null) return;
                pc.PostOrder(new OrderRenameShip(pc.Empire.Index, Current, n));
                pendingName = n;
                nameSyncedTo = n;
                nameEdit = n;
                Plugin.Log.LogInfo("ShipLog: ship " + Current.GUID + " named '" + n + "'");
                SetTitle();
            }
            catch (System.Exception ex) { Plugin.Log.LogWarning("ShipLog: rename failed: " + ex.Message); }
        }

        private static void DrawOfficers()
        {
            if (!officersShown) return;
            Rect r = officersRect;
            if (Event.current.type == EventType.Repaint) blocks.Add(r);
            float y = r.y + officersBox.HeaderPixels(BoxScale) + 6f;
            var list = TacticalCombat.Officers.Of(Current);
            if (list == null || list.Count == 0)
            {
                GUI.Label(new Rect(r.x + 12f, y, r.width - 24f, 40f), "No officers serve on this ship yet.", hint);
                return;
            }
            if (officerName == null)
            {
                officerName = new GUIStyle(rowName) { fontSize = 15 };
                officerText = new GUIStyle(rowSmall) { fontSize = 12, wordWrap = true, clipping = TextClipping.Clip };
            }
            float iw = r.width - 24f, lineH = 42f;
            float contentH = list.Count * lineH;
            var view = new Rect(r.x + 8f, y, r.width - 12f, r.yMax - y - 8f);
            officerScroll = GUI.BeginScrollView(view, officerScroll, new Rect(0f, 0f, view.width - (contentH > view.height ? 18f : 0f), contentH));
            float oy = 0f;
            foreach (var o in list)
            {
                string[] lines = OfficerLines(o);
                GUI.Label(new Rect(4f, oy, iw, 20f), lines[0], officerName);
                GUI.Label(new Rect(4f, oy + 19f, iw, 20f), lines[1], officerText);
                oy += lineH;
            }
            GUI.EndScrollView();
        }

        private static GUIStyle officerName, officerText, levelStyle;
        private static readonly Dictionary<TacticalCombat.Officers.Officer, string[]> officerLines = new Dictionary<TacticalCombat.Officers.Officer, string[]>();
        private static int officerLinesAt;
        private static readonly string[] RankNumerals = { "I", "II", "III" };

        /// <summary>Title and effect line of an officer, rebuilt twice a second.</summary>
        private static string[] OfficerLines(TacticalCombat.Officers.Officer o)
        {
            if (Time.frameCount >= officerLinesAt) { officerLines.Clear(); officerLinesAt = Time.frameCount + 30; }
            string[] l;
            if (!officerLines.TryGetValue(o, out l))
            {
                l = new[] { TacticalCombat.Officers.Title(o) + "  (rank " + RankNumerals[Mathf.Clamp(o.Rank, 1, 3) - 1] + ")", TacticalCombat.Officers.EffectText(Current, o) };
                officerLines[o] = l;
            }
            return l;
        }
        private static Vector2 officerScroll;

        private static void DrawRole(ShipDesignEditionPanel p, Entry e)
        {
            var label = p.RoleLabel;
            var box = OffenseBox.StructuralBox;
            if (label == null || box == null || label.AgeTransform == null) return;
            Rect r = ChildScreen(label.AgeTransform, box, HullRules.StructuralScale);
            if (r.width < 4f || r.height < 4f) return;
            var ev = Event.current;
            if (ev.type == EventType.Repaint) blocks.Add(r);
            if (editingRole)
            {
                var fr = new Rect(r.x - 4f, r.y - 3f, Mathf.Max(r.width, 160f), Mathf.Max(r.height + 6f, Field));
                if (ev.type == EventType.Repaint) blocks.Add(fr);
                GUI.SetNextControlName("ShipLogRole");
                roleEdit = GUI.TextField(fr, roleEdit, RoleMax, field);
                if (focusRole) { GUI.FocusControl("ShipLogRole"); focusRole = false; }
            }
            else
            {
                if (ev.type == EventType.Repaint && r.Contains(ev.mousePosition)) GUI.DrawTexture(r, rowHover);
                if (GUI.Button(r, GUIContent.none, invisible))
                {
                    roleEdit = e.Role.Length > 0 ? e.Role : label.Text;
                    editingRole = true;
                    focusRole = true;
                }
            }
        }

        private static void CommitRole(ShipDesignEditionPanel p, Entry e)
        {
            if (!editingRole) return;
            editingRole = false;
            string t = (roleEdit ?? "").Trim();
            e.Role = t;
            if (t.Length > 0) p.RoleLabel.Text = t;
            else p.Dirty = true; // back to the design's role
            Plugin.Log.LogInfo("ShipLog: ship " + Current.GUID + " role '" + t + "'");
        }

        private const float RowH = 90f;

        private static Rect DropdownRect()
        {
            int visible = Mathf.Min(5, Honorifics.All.Count + 1);
            return new Rect(honorificButton.x, honorificButton.yMax + 2f, honorificButton.width, visible * RowH + 6f);
        }

        // row texts are built twice a second, not on every GUI event (that fed the garbage collector)
        private class RowText { public string Deed, Have; public float Progress; public bool Unlocked, Visible; public float DeedH, BonusH, H, ForWidth; }

        // the deed and bonus lines wrap: each row is as tall as its text (measured once per text and width)
        private static GUIStyle wrapSmall, wrapLockedSmall;
        private const float LineH = 20f;

        private static void Measure(RowText t, string bonus, float width)
        {
            if (t.ForWidth == width && t.H > 0f) return;
            if (wrapSmall == null) { wrapSmall = new GUIStyle(rowSmall) { wordWrap = true }; wrapLockedSmall = new GUIStyle(rowLockedSmall) { wordWrap = true }; }
            t.ForWidth = width;
            t.DeedH = Mathf.Max(LineH, wrapSmall.CalcHeight(new GUIContent(t.Deed ?? ""), width));
            t.BonusH = bonus != null ? Mathf.Max(LineH, wrapSmall.CalcHeight(new GUIContent(bonus), width)) : 0f;
            t.H = Mathf.Max(RowH, 31f + t.DeedH + t.BonusH + 19f);
        }
        private static RowText[] rowTexts;
        private static Ship rowsFor;
        private static int rowsAt;

        private static RowText[] Rows()
        {
            if (rowTexts == null || rowsFor != Current || Time.frameCount >= rowsAt)
            {
                rowsFor = Current;
                rowsAt = Time.frameCount + 30;
                if (rowTexts == null || rowTexts.Length != Honorifics.All.Count) rowTexts = new RowText[Honorifics.All.Count];
                for (int i = 0; i < rowTexts.Length; i++)
                {
                    var d = Honorifics.All[i];
                    var t = rowTexts[i] ?? (rowTexts[i] = new RowText());
                    t.Progress = Honorifics.Progress(Current, d);
                    t.Unlocked = t.Progress >= 1f;
                    string deed = d.Note != null ? d.Deed + " (" + d.Note + ")" : d.Deed;
                    if (deed != t.Deed) { t.Deed = deed; t.H = 0f; }
                    t.Have = t.Unlocked ? "unlocked" : Amount(Deeds.Get(Current, d.Key)) + " / " + Amount(d.Target);
                    // a line's later stages stay hidden until the stage before them is unlocked (unlocked ones always show)
                    bool firstOfLine = i == 0 || Honorifics.All[i - 1].Stage >= d.Stage; // a new line starts (single ranks too)
                    t.Visible = firstOfLine || t.Unlocked || rowTexts[i - 1].Unlocked;
                }
            }
            return rowTexts;
        }

        private static void DrawDropdown(Entry e)
        {
            var r = DropdownRect();
            var evt = Event.current;
            if (evt.type == EventType.Repaint) { blocks.Add(r); listStyle.Draw(r, false, false, false, false); }
            if (evt.type == EventType.MouseDown && !r.Contains(evt.mousePosition) && !honorificButton.Contains(evt.mousePosition))
            {
                dropdownOpen = false;
                return;
            }
            var rows = Rows();
            var view = new Rect(r.x + 3f, r.y + 3f, r.width - 6f, r.height - 6f);
            float cw = view.width - 18f, textW = cw - 2f * 8f - 4f, total = RowH;
            for (int i = 0; i < Honorifics.All.Count; i++) { if (!rows[i].Visible) continue; Measure(rows[i], Honorifics.All[i].Bonus, textW); total += rows[i].H; }
            var content = new Rect(0f, 0f, cw, total);
            dropdownScroll = GUI.BeginScrollView(view, dropdownScroll, content);
            float y = 0f;
            if (Row(new Rect(0f, y, content.width, RowH), 0, "None", "No honorific", null, null, 1f, true, e.Honorific.Length == 0, LineH, 0f))
            { e.Honorific = ""; dropdownOpen = false; SetTitle(); HonorificEffects.SyncSoon(); RefreshStats(); }
            y += RowH;
            int shown = 0;
            // by progress: unlocked first, then the furthest along; ties keep the list order
            var order = new List<int>(Honorifics.All.Count);
            for (int i = 0; i < Honorifics.All.Count; i++) order.Add(i);
            order.Sort((a, b) =>
            {
                float pa = Mathf.Min(1f, rows[a].Progress), pb = Mathf.Min(1f, rows[b].Progress);
                return pa != pb ? pb.CompareTo(pa) : a.CompareTo(b);
            });
            foreach (int i in order)
            {
                var d = Honorifics.All[i];
                var t = rows[i];
                if (!t.Visible && e.Honorific != d.Id) continue;
                if (t.H <= 0f) Measure(t, d.Bonus, textW);
                if (Row(new Rect(0f, y, content.width, t.H), ++shown, d.Name, t.Deed, d.Bonus, t.Have, t.Progress, t.Unlocked, e.Honorific == d.Id, t.DeedH, t.BonusH))
                {
                    e.Honorific = d.Id;
                    dropdownOpen = false;
                    SetTitle();
                    HonorificEffects.SyncSoon();
                    RefreshStats();
                    Plugin.Log.LogInfo("ShipLog: ship " + Current.GUID + " honorific '" + d.Name + "'");
                }
                y += t.H;
            }
            GUI.EndScrollView();
        }

        private static string Amount(float v)
        {
            return v >= 1000f ? v.ToString("#,0", System.Globalization.CultureInfo.InvariantCulture) : Mathf.Floor(v).ToString("0");
        }

        /// <summary>
        /// One honorific: name (progress on the right), deed, bonus, and the progress bar along the bottom; every other
        /// row on a slightly lighter band and a line between rows. True when an unlocked row is clicked.
        /// </summary>
        private static bool Row(Rect r, int index, string name, string deed, string bonus, string have, float progress, bool unlocked, bool chosen, float deedH, float bonusH)
        {
            var evt = Event.current;
            const float pad = 8f;
            if (evt.type == EventType.Repaint)
            {
                if (index % 2 == 1) GUI.DrawTexture(r, rowBand);
                if (chosen || unlocked && r.Contains(evt.mousePosition)) GUI.DrawTexture(r, rowHover);
                GUI.DrawTexture(new Rect(r.x, r.yMax - 2f, r.width, 2f), rowLine); // between rows
                // state stripe on the left: green unlocked, blue in progress, none not started
                if (unlocked) GUI.DrawTexture(new Rect(r.x, r.y, 4f, r.height - 2f), barFill);
                else if (progress > 0f) GUI.DrawTexture(new Rect(r.x, r.y, 4f, r.height - 2f), stripeProgress);
                if (!unlocked && progress > 0f)
                {
                    var bar = new Rect(r.x + pad, r.yMax - 12f, r.width - 2f * pad, 5f);
                    GUI.DrawTexture(bar, barBack);
                    GUI.DrawTexture(new Rect(bar.x, bar.y, bar.width * Mathf.Clamp01(progress), bar.height), barFill);
                }
            }
            bool started = !unlocked && progress > 0f;
            GUI.Label(new Rect(r.x + pad + 4f, r.y + 6f, r.width - 2f * pad, 24f), name, unlocked ? rowUnlocked : started ? rowName : rowLocked);
            if (have != null) GUI.Label(new Rect(r.x + pad, r.y + 6f, r.width - 2f * pad, 24f), unlocked ? "UNLOCKED" : started ? have : "not started", unlocked ? rowRightUnlocked : started ? rowRight : rowRightDim);
            if (wrapSmall == null) { wrapSmall = new GUIStyle(rowSmall) { wordWrap = true }; wrapLockedSmall = new GUIStyle(rowLockedSmall) { wordWrap = true }; }
            GUI.Label(new Rect(r.x + pad + 4f, r.y + 31f, r.width - 2f * pad - 4f, deedH), deed, unlocked || started ? wrapSmall : wrapLockedSmall);
            if (bonus != null) GUI.Label(new Rect(r.x + pad + 4f, r.y + 31f + deedH, r.width - 2f * pad - 4f, bonusH), bonus, unlocked ? wrapSmall : wrapLockedSmall);
            return unlocked && GUI.Button(r, GUIContent.none, invisible);
        }
    }
}
