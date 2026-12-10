using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;

namespace TacticalCombat
{
    /// <summary>
    /// Client side of squadron control (see SquadronControl):
    ///  - squadron list under the weapons box for the selected own ship: icon (game tooltip on hover), type and
    ///    module, order status, health bar, Recall button; a click selects the squadron,
    ///  - launched own squadrons are marked in 3D and can be clicked,
    ///  - with a squadron selected: right-click = fly there (360°, up to its range this phase), click an enemy ship
    ///    = attack (bombers), click a friendly ship = guard it (fighters), click a friendly bomber squadron = escort
    ///    it (fighters), Esc = deselect,
    ///  - docked squadrons are hidden in the replay.
    /// </summary>
    internal static class SquadronUi
    {
        private static readonly AccessTools.FieldRef<GalaxyEncounter, List<GalaxyEncounterShip>> shipsRef =
            AccessTools.FieldRefAccess<GalaxyEncounter, List<GalaxyEncounterShip>>("ships");
        private static readonly AccessTools.FieldRef<GalaxyEncounterShip, bool> isPlayerRef =
            AccessTools.FieldRefAccess<GalaxyEncounterShip, bool>("isPlayerEmpire");

        internal static GalaxyEncounterModule_Squadron Selected;
        internal static Rect PanelRect;
        private static readonly Dictionary<ulong, float> healthRatio = new Dictionary<ulong, float>();

        internal static void Clear()
        {
            Selected = null;
            healthRatio.Clear();
            hidden.Clear();
        }

        internal static ulong Guid(GalaxyEncounterModule_Squadron s) { return s.EncounterEntityGUID; }

        internal static bool IsBomber(GalaxyEncounterModule_Squadron s)
        {
            var def = s != null && s.EncounterModule != null && s.EncounterModule.Module != null ? s.EncounterModule.Module.Definition as SquadronModuleDefinition : null;
            return def != null && def.Type == SquadronModuleDefinition.SquadronType.Bomber;
        }

        internal static bool Alive(GalaxyEncounterModule_Squadron s) { return s != null && s.Status == EncounterEntityStatus.Alive; }

        internal static IEnumerable<KeyValuePair<GalaxyEncounterShip, GalaxyEncounterModule_Squadron>> OwnSquadrons()
        {
            var ge = ClientReplay.Active;
            if (ge == null) yield break;
            var ships = shipsRef(ge);
            if (ships == null) yield break;
            foreach (var ship in ships)
            {
                if (ship == null || !isPlayerRef(ship) || ship.OwnedSquadrons == null) continue;
                foreach (var sq in ship.OwnedSquadrons)
                    if (sq != null) yield return new KeyValuePair<GalaxyEncounterShip, GalaxyEncounterModule_Squadron>(ship, sq);
            }
        }

        // ------------------------------------------------------------------ tactical view markers

        private static Texture2D botIcon;
        private static bool botIconTried;

        /// <summary>
        /// Tactical (scan) view, planning and replay: an icon over every launched squadron of both sides (fighter,
        /// bomber, repair bots), tinted by side, so they can be found among the ships. IMGUI repaint.
        /// </summary>
        internal static void DrawMarkers()
        {
            if (Event.current.type != EventType.Repaint || !Planning.InScanView()) return;
            var ge = ClientReplay.Active;
            Camera cam = Planning.ArenaCamera();
            if (ge == null || cam == null) return;
            var ships = shipsRef(ge);
            if (ships == null) return;
            double now = ge.CurrentTime;
            float size = 22f * Mathf.Max(1f, Screen.height / 1080f);
            var old = GUI.color;
            foreach (var ship in ships)
            {
                if (ship == null || ship.OwnedSquadrons == null) continue;
                bool own = isPlayerRef(ship);
                foreach (var sq in ship.OwnedSquadrons)
                {
                    if (!Alive(sq)) continue;
                    Vector3 p;
                    if (own || SquadronControl.Managed(Guid(sq)))
                    {
                        if (SquadronControl.IsDockedAt(Guid(sq), now)) continue;
                        Quaternion r;
                        if (!SquadronControl.TryOwnPose(Guid(sq), now, out p, out r)) p = sq.Position;
                    }
                    else
                    {
                        p = sq.Position;
                        Vector3 d = p - ship.Position;
                        d.y = 0f;
                        if (d.magnitude < 25f) continue; // still in the hangar
                    }
                    Vector3 sp = cam.WorldToScreenPoint(p);
                    if (sp.z <= 0f) continue;
                    var rect = new Rect(sp.x - size / 2f, Screen.height - sp.y - size / 2f, size, size);
                    bool bot = RepairBots.IsBot(sq);
                    Texture2D tex;
                    if (bot)
                    {
                        if (!botIconTried)
                        {
                            botIconTried = true;
                            try { botIcon = Gui.GetTexture("ModuleSupportRepair1", Gui.ImageSize.Small); } catch { botIcon = null; }
                        }
                        tex = botIcon;
                    }
                    else tex = UnitCards.TypeIcon(sq, IsBomber(sq));
                    if (!bot || tex == null) // the repair module icon reads on its own; a backing box only hid it
                    {
                        GUI.color = new Color(0f, 0f, 0f, 0.55f);
                        GUI.DrawTexture(new Rect(rect.x - 2f, rect.y - 2f, rect.width + 4f, rect.height + 4f), Texture2D.whiteTexture);
                    }
                    GUI.color = own ? new Color(0.65f, 1f, 0.75f, 1f) : new Color(1f, 0.55f, 0.5f, 1f);
                    if (tex != null) GUI.DrawTexture(rect, tex, ScaleMode.ScaleToFit, true);
                    else GUI.Label(rect, bot ? "R" : IsBomber(sq) ? "B" : "F");
                }
            }
            GUI.color = old;
        }

        internal static GalaxyEncounterShip CarrierOf(GalaxyEncounterModule_Squadron s)
        {
            foreach (var kv in OwnSquadrons()) if (kv.Value == s) return kv.Key;
            return null;
        }

        /// <summary>Tell the server which squadrons are the player's (cheap; every frame).</summary>
        internal static void Register()
        {
            foreach (var kv in OwnSquadrons())
            {
                SquadronControl.Controlled.Add(Guid(kv.Value));
                if (!Alive(kv.Value) && kv.Value.Status == EncounterEntityStatus.Destroyed) SquadronControl.lostSquadrons.Add(Guid(kv.Value));
            }
            SquadronUnitsVisual.ApplyAll(OwnSquadrons()); // the fighter / bomber models: hidden in the hangar, on the mod's flight
            foreach (var kv in EnemySquadronPairs())
                if (!Alive(kv.Value) && kv.Value.Status == EncounterEntityStatus.Destroyed) SquadronControl.lostSquadrons.Add(Guid(kv.Value));
            SquadronUnitsVisual.ApplyAll(EnemySquadronPairs()); // enemy squadrons run by the mod: the same (others are left alone)
        }

        /// <summary>Every enemy squadron with its carrier.</summary>
        internal static IEnumerable<KeyValuePair<GalaxyEncounterShip, GalaxyEncounterModule_Squadron>> EnemySquadronPairs()
        {
            var ge = ClientReplay.Active;
            if (ge == null) yield break;
            var ships = shipsRef(ge);
            if (ships == null) yield break;
            foreach (var ship in ships)
            {
                if (ship == null || isPlayerRef(ship) || ship.OwnedSquadrons == null) continue;
                foreach (var sq in ship.OwnedSquadrons)
                    if (sq != null) yield return new KeyValuePair<GalaxyEncounterShip, GalaxyEncounterModule_Squadron>(ship, sq);
            }
        }

        internal static float HealthRatio(GalaxyEncounterModule_Squadron s) { return Ratio(s); }

        private static float Ratio(GalaxyEncounterModule_Squadron s)
        {
            float r;
            return healthRatio.TryGetValue(Guid(s), out r) ? Mathf.Clamp01(r) : 1f;
        }

        [HarmonyPatch(typeof(GalaxyEncounterModule_Squadron), nameof(GalaxyEncounterModule_Squadron.OnUpdateHealth))]
        private static class HealthCache
        {
            private static void Postfix(GalaxyEncounterModule_Squadron __instance, float newHealthRatio)
            {
                healthRatio[__instance.EncounterEntityGUID] = newHealthRatio;
            }
        }

        // ------------------------------------------------------------------ docked: hidden at the carrier

        private static readonly Dictionary<int, bool> hidden = new Dictionary<int, bool>();

        [HarmonyPatch(typeof(GalaxyEncounterModule_Squadron), nameof(GalaxyEncounterModule_Squadron.UpdateEntity))]
        private static class DockedVisual
        {
            private static void Postfix(GalaxyEncounterModule_Squadron __instance, double currentTime)
            {
                if (!TurnGate.Enabled) return;
                ulong guid = __instance.EncounterEntityGUID;
                if (!SquadronControl.Managed(guid)) return;
                bool docked = SquadronControl.IsDockedAt(guid, currentTime);
                int id = __instance.GetInstanceID();
                bool was;
                hidden.TryGetValue(id, out was);
                if (docked)
                {
                    var carrier = WeaponPlanning.ShipByGuid(__instance.EncounterModule != null ? (ulong)__instance.EncounterModule.ShipEncounterGUID : 0);
                    if (carrier != null)
                    {
                        __instance.Position = carrier.Position;
                        __instance.transform.position = carrier.Position;
                    }
                }
                if (docked == was) return;
                hidden[id] = docked;
                foreach (var r in __instance.GetComponentsInChildren<Renderer>(true)) r.enabled = !docked;
            }
        }

        /// <summary>While the mod moves a squadron (hangar, move, recall), the replay shows exactly the server's flight.</summary>
        [HarmonyPatch(typeof(GalaxyEncounterModule_Squadron), nameof(GalaxyEncounterModule_Squadron.UpdatePositionAndRotation))]
        private static class OwnFlight
        {
            private static void Postfix(GalaxyEncounterModule_Squadron __instance, double currentTime)
            {
                if (!TurnGate.Enabled) return;
                Vector3 p; Quaternion r;
                if (SquadronControl.TryOwnPose(__instance.EncounterEntityGUID, currentTime, out p, out r))
                {
                    __instance.Position = p;
                    __instance.Rotation = r;
                }
            }
        }

        // ------------------------------------------------------------------ picking

        internal static GalaxyEncounterModule_Squadron PickOwn(Vector3 mouse, out float pixels)
        {
            pixels = float.MaxValue;
            Camera cam = Planning.ArenaCamera();
            if (cam == null) return null;
            GalaxyEncounterModule_Squadron best = null;
            float bestDist = 30f * Mathf.Max(1f, Screen.height / 1080f);
            foreach (var kv in OwnSquadrons())
            {
                var s = kv.Value;
                if (!Alive(s) || SquadronControl.IsDocked(Guid(s))) continue;
                Vector3 sp = cam.WorldToScreenPoint(s.Position);
                if (sp.z <= 0f) continue;
                float d = Vector2.Distance(new Vector2(sp.x, sp.y), new Vector2(mouse.x, mouse.y));
                if (d < bestDist) { bestDist = d; best = s; }
            }
            pixels = bestDist;
            return best;
        }

        internal static GalaxyEncounterModule_Squadron PickOwn(Vector3 mouse) { float d; return PickOwn(mouse, out d); }

        internal static IEnumerable<GalaxyEncounterModule_Squadron> EnemySquadrons()
        {
            var ge = ClientReplay.Active;
            if (ge == null) yield break;
            var ships = shipsRef(ge);
            if (ships == null) yield break;
            foreach (var ship in ships)
            {
                if (ship == null || isPlayerRef(ship) || ship.OwnedSquadrons == null) continue;
                foreach (var sq in ship.OwnedSquadrons) if (sq != null) yield return sq;
            }
        }

        /// <summary>A launched enemy squadron right under the cursor (it must sit on it: ships nearby win otherwise).</summary>
        internal static GalaxyEncounterModule_Squadron PickEnemy(Vector3 mouse)
        {
            Camera cam = Planning.ArenaCamera();
            if (cam == null) return null;
            GalaxyEncounterModule_Squadron best = null;
            float bestDist = 14f * Mathf.Max(1f, Screen.height / 1080f);
            foreach (var s in EnemySquadrons())
            {
                if (!Alive(s) || SquadronControl.IsDocked(Guid(s))) continue; // in its hangar: not there to click
                Vector3 sp = cam.WorldToScreenPoint(s.Position);
                if (sp.z <= 0f) continue;
                float d = Vector2.Distance(new Vector2(sp.x, sp.y), new Vector2(mouse.x, mouse.y));
                if (d < bestDist) { bestDist = d; best = s; }
            }
            return best;
        }

        private static string SquadronLabel(GalaxyEncounterModule_Squadron s)
        {
            return "enemy " + (RepairBots.IsBot(s) ? "repair bots" : IsBomber(s) ? "bombers" : "fighters");
        }

        private static bool MouseOnPlane(float y, out Vector3 point)
        {
            point = Vector3.zero;
            Camera cam = Planning.ArenaCamera();
            if (cam == null) return false;
            Ray ray = cam.ScreenPointToRay(UnityEngine.Input.mousePosition);
            var plane = new Plane(Vector3.up, new Vector3(0f, y, 0f));
            float enter;
            if (!plane.Raycast(ray, out enter)) return false;
            point = ray.GetPoint(enter);
            return true;
        }

        /// <summary>Where the squadron is now (its carrier while docked).</summary>
        internal static Vector3 PositionOf(GalaxyEncounterModule_Squadron s)
        {
            if (SquadronControl.IsDocked(Guid(s)))
            {
                var c = CarrierOf(s);
                if (c != null) return c.Position;
            }
            return s.Position;
        }

        internal static float Range(GalaxyEncounterModule_Squadron s)
        {
            float r = RepairBots.IsBot(s) ? RepairBots.Range : SquadronControl.RangeOf(IsBomber(s));
            var c = CarrierOf(s);
            if (c != null && c.EncounterShip != null) r *= SquadronControl.RangeFactor((ulong)c.EncounterShip.EncounterEntityGUID, c.EncounterShip.Ship);
            return r;
        }

        /// <summary>May this squadron take attack orders on ships (bombers, repair bots, fighters if allowed)?</summary>
        internal static bool CanAttackShips(GalaxyEncounterModule_Squadron s) { return RepairBots.IsBot(s) || SquadronControl.CanAttackShips(IsBomber(s)); }

        // ------------------------------------------------------------------ input (planning)

        /// <summary>Called by Planning.Update before ship input. True: the click was handled here.</summary>
        internal static bool HandleInput(bool overPanel)
        {
            if (Selected != null && (!Alive(Selected) || ClientReplay.Active == null)) Selected = null;
            if (UnityEngine.Input.GetKeyDown(KeyCode.Escape) && Selected != null) { Selected = null; return true; }
            Vector3 mouse = UnityEngine.Input.mousePosition;
            bool left = UnityEngine.Input.GetMouseButtonDown(0) && !overPanel && !MouseGate.CoveredByGameGui();
            bool right = UnityEngine.Input.GetMouseButtonDown(1) && !overPanel && !MouseGate.CoveredByGameGui();

            if (Selected == null)
            {
                if (!left) return false;
                float sqPx, shipPx = float.MaxValue;
                var sq = PickOwn(mouse, out sqPx);
                if (sq == null) return false;
                // A ship under the cursor wins: guarding squadrons fly right beside their ship and would otherwise
                // be picked when clicking the ship's hull away from its centre. A squadron is only picked over a ship
                // when the cursor sits right on it (and nearer than the ship's centre).
                Camera cam = Planning.ArenaCamera();
                var ship = Planning.PickAnyShip(mouse);
                if (ship != null && cam != null)
                {
                    Vector3 sp = cam.WorldToScreenPoint(ship.Position);
                    shipPx = Vector2.Distance(new Vector2(sp.x, sp.y), new Vector2(mouse.x, mouse.y));
                    if (sqPx > 10f * Mathf.Max(1f, Screen.height / 1080f)) return false;
                }
                if (shipPx < sqPx) return false;
                Select(sq);
                return true;
            }

            bool bomber = IsBomber(Selected);
            ulong me = Guid(Selected);
            if (right)
            {
                Vector3 p;
                Vector3 from = PositionOf(Selected);
                if (!MouseOnPlane(from.y, out p)) return true;
                Vector3 d = p - from;
                d.y = 0f;
                float range = Range(Selected);
                if (d.magnitude > range) p = from + d.normalized * range;
                SquadronControl.SetOrder(me, SquadronControl.Kind.Move, 0, p);
                WeaponPlanning.Feedback((bomber ? "Bombers" : "Fighters") + ": fly to the marked point" + (d.magnitude > range ? " (as far as they get this phase)" : ""));
                return true;
            }
            if (!left) return false;

            // another own squadron under the cursor?
            var otherSq = PickOwn(mouse);
            if (otherSq != null && otherSq != Selected)
            {
                if (!bomber && !RepairBots.IsBot(Selected) && IsBomber(otherSq))
                {
                    SquadronControl.SetOrder(me, SquadronControl.Kind.Escort, Guid(otherSq), Vector3.zero);
                    WeaponPlanning.Feedback("Fighters escort these bombers and take their damage first");
                }
                else Select(otherSq);
                return true;
            }
            // fighters and repair bots: an enemy squadron under the cursor is a dogfight order
            var enemySq = !bomber ? PickEnemy(mouse) : null;
            if (enemySq != null)
            {
                SquadronControl.SetOrder(me, SquadronControl.Kind.Attack, Guid(enemySq), Vector3.zero);
                WeaponPlanning.Feedback((RepairBots.IsBot(Selected) ? "Repair bots" : "Fighters") + ": attack these " + SquadronLabel(enemySq) +
                                        (IsBomber(enemySq) ? "" : " (they shoot back)"));
                return true;
            }
            var enemy = WeaponPlanning.PickEnemyShip(mouse);
            if (enemy != null && !CanAttackShips(Selected))
            {
                WeaponPlanning.Feedback("Fighters guard a friendly ship, escort bombers or attack enemy squadrons: click one of those");
                return true;
            }
            if (enemy != null)
            {
                int slot = PickedSlot > 0 ? PickedSlot : 1;
                var pr = SquadronControl.PrioritiesOf(me);
                ulong t = enemy.EncounterShip.EncounterEntityGUID;
                for (int i = 0; i < 3; i++) if (pr[i] == t) pr[i] = 0; // a target only once on the list
                pr[slot - 1] = t;
                PickedSlot = 0;
                RefreshAttack(Selected);
                WeaponPlanning.Feedback((bomber ? "Bombers" : "Fighters") + ": attack priority " + slot + " = " + ShipNames.Name(enemy));
                return true;
            }
            var own = Planning.PickOwnShip(mouse);
            if (own != null)
            {
                if (!bomber)
                {
                    ulong shipGuid = own.EncounterShip.EncounterEntityGUID;
                    var cur = SquadronControl.OrderOf(me);
                    bool already = cur != null && cur.Kind == SquadronControl.Kind.Guard && cur.Target == shipGuid;
                    int maxGuards = SquadronControl.MaxGuardsFor(own);
                    if (!already && SquadronControl.GuardsOf(shipGuid, me) >= maxGuards)
                    {
                        WeaponPlanning.Feedback(ShipNames.Name(own) + " already has " + maxGuards + " squadrons guarding it");
                        return true;
                    }
                    SquadronControl.SetOrder(me, SquadronControl.Kind.Guard, shipGuid, Vector3.zero);
                    if (RepairBots.IsBot(Selected))
                        WeaponPlanning.Feedback("Repair bots: repair " + ShipNames.Name(own) + " every turn (at most " + RepairBots.MaxRepairersPerShip + " bots per ship)");
                    else
                        WeaponPlanning.Feedback("Fighters guard " + ShipNames.Name(own) + " (intercept within " + SquadronControl.GuardRadius.ToString("0") + ")");
                    return true;
                }
                Selected = null; // bombers: a friendly ship click just selects that ship
                return false;
            }
            // empty space: drop the squadron selection (the planner then deselects the ship too)
            Selected = null;
            return false;
        }

        /// <summary>Priority slot (1..3) the next enemy click fills for the selected squadron (0: none picked).</summary>
        internal static int PickedSlot;

        /// <summary>Attack order = the first priority target still there (no priorities left: an attack order ends).</summary>
        private static void RefreshAttack(GalaxyEncounterModule_Squadron sq)
        {
            ulong g = Guid(sq);
            var pr = SquadronControl.PrioritiesOf(g);
            ulong first = 0;
            for (int i = 0; i < 3 && first == 0; i++)
            {
                var s = pr[i] != 0 ? WeaponPlanning.ShipByGuid(pr[i]) : null;
                if (s != null && s.IsValid()) first = pr[i];
            }
            var cur = SquadronControl.OrderOf(g);
            if (first != 0)
            {
                if (cur == null || cur.Kind != SquadronControl.Kind.Attack || cur.Target != first)
                    SquadronControl.SetOrder(g, SquadronControl.Kind.Attack, first, Vector3.zero);
            }
            else if (cur != null && cur.Kind == SquadronControl.Kind.Attack)
                SquadronControl.SetOrder(g, SquadronControl.Kind.Move, 0, PositionOf(sq)); // nothing left to attack: hold
        }

        internal static void Select(GalaxyEncounterModule_Squadron sq)
        {
            if (ShipMods.HangarBlocked(sq))
            {
                WeaponPlanning.Feedback("This small hangar is inactive: its twin weapon slot must stay empty");
                return;
            }
            Selected = sq;
            var carrier = CarrierOf(sq);
            if (carrier != null) Planning.SelectSingle(carrier);
            Plugin.Log.LogInfo(Phase0Logging.Stamp() + " PLAN selected squadron " + Guid(sq) + (IsBomber(sq) ? " (bombers)" : " (fighters)"));
        }

        // ------------------------------------------------------------------ list (IMGUI)

        private static GUIStyle textStyle, smallStyle, buttonStyle;

        internal static string Status(GalaxyEncounterModule_Squadron s)
        {
            if (!Alive(s)) return "destroyed";
            ulong g = Guid(s);
            var o = SquadronControl.OrderOf(g);
            bool docked = SquadronControl.IsDocked(g);
            if (o == null) return docked ? "in hangar" : "returning to hangar";
            switch (o.Kind)
            {
                case SquadronControl.Kind.Move: return (docked ? "launching: " : "") + "flying to a point";
                case SquadronControl.Kind.Attack: return (docked ? "launching: " : "") + "attacking " + Label(o.Target);
                case SquadronControl.Kind.Guard: return (docked ? "launching: " : "") + "guarding " + Label(o.Target);
                case SquadronControl.Kind.Escort: return (docked ? "launching: " : "") + "escorting bombers";
                case SquadronControl.Kind.Recall: return "returning to hangar";
                default: return docked ? "in hangar" : "returning to hangar";
            }
        }

        private static string Label(ulong guid)
        {
            var s = WeaponPlanning.ShipByGuid(guid);
            if (s != null) return ShipNames.Name(s);
            foreach (var e in EnemySquadrons()) if (Guid(e) == guid) return SquadronLabel(e);
            return "target";
        }

        private static Vector2 listScroll;
        private static GalaxyEncounterShip scrollOf;

        /// <summary>Rows shown before the squadron box scrolls.</summary>
        private const int MaxVisibleRows = 6;

        /// <param name="maxBottom">lowest y the box may reach (more squadrons scroll)</param>
        /// <param name="readOnly">deployment: just the hangars, no orders</param>
        internal static void OnGUI(GalaxyEncounterShip ship, float x, float y, float maxBottom, bool readOnly = false)
        {
            PanelRect = new Rect(0, 0, 0, 0);
            if (ship == null || !Planning.IsOwn(ship)) return;
            if (scrollOf != ship) { scrollOf = ship; listScroll = Vector2.zero; }
            if (textStyle == null)
            {
                textStyle = new GUIStyle(GUI.skin.label) { fontSize = 15, fontStyle = FontStyle.Bold, wordWrap = false, clipping = TextClipping.Clip };
                smallStyle = new GUIStyle(GUI.skin.label) { fontSize = 13, wordWrap = false, clipping = TextClipping.Clip };
                buttonStyle = new GUIStyle(GUI.skin.button) { fontSize = 13 };
            }
            if (ship.OwnedSquadrons == null || ship.OwnedSquadrons.Count == 0)
            {
                // deployment: the squadrons do not exist yet, so list the ship's hangar modules
                if (readOnly) Hangars(ship, x, y, maxBottom);
                return;
            }
            var list = ship.OwnedSquadrons;
            float rowH = readOnly ? 60f : 84f;
            const float icon = 40f, w = 377f;
            float hdr = GameSkin.HeaderHeight(true);
            // anchored to the bottom (just above the game's Skip / Quit Battle buttons), growing upwards to 'y'
            float bottom = maxBottom;
            float h = Mathf.Min(hdr + Mathf.Min(list.Count, MaxVisibleRows) * rowH + 6f, bottom - y);
            if (h < hdr + rowH * 0.5f) return;
            y = bottom - h;
            PanelRect = new Rect(x, y, w, h);
            if (readOnly) GameSkin.Box(PanelRect, "Squadrons", "In their hangars; orders once the battle starts");
            else GameSkin.Box(PanelRect, "Squadrons", PickedSlot > 0 && Selected != null ? "Click an enemy: attack priority " + PickedSlot
                : Selected != null ? (IsBomber(Selected)
                ? "Right-click: fly there   Click enemy: attack (priority 1)"
                : "Right-click: fly there   " + (SquadronControl.FightersAttackShips ? "Click enemy: attack   " : "") + "Own ship: guard (max " + SquadronControl.MaxGuardsPerShip + ", +2 per hull size)   Bombers: escort") : "Click a squadron to give it orders");

            var view = new Rect(x + 4, y + hdr, w - 8, h - hdr - 4f);
            bool scrolls = list.Count * rowH > view.height + 0.5f;
            var content = new Rect(0, 0, view.width - (scrolls ? 18f : 0f), list.Count * rowH);
            listScroll = GUI.BeginScrollView(view, listScroll, content);
            Vector2 mouse = Event.current.mousePosition; // in the scroll view's coordinates
            GuiEditionModule hovered = null;
            float ry = 0f;
            foreach (var sq in list)
            {
                if (sq == null) continue;
                var row = new Rect(0, ry, content.width, rowH - 4);
                bool sel = sq == Selected;
                if (sel) GameSkin.Highlight(row);
                var gm = sq.EncounterModule != null ? GameTooltip.Wrap(sq.EncounterModule.Module) : null;
                var tex = UnitCards.TypeIcon(sq, IsBomber(sq)); // the game's fighter / bomber icon
                var iconRect = new Rect(row.x + 2, row.y + 6, icon, icon);
                if (tex != null) GUI.DrawTexture(iconRect, tex, ScaleMode.ScaleToFit, true);
                else GUI.Box(iconRect, IsBomber(sq) ? "B" : "F");
                float tx = row.x + icon + 8, tw = row.width - icon - 8 - (readOnly ? 0 : 64);
                string title = gm != null ? GameTooltip.Title(gm) : (IsBomber(sq) ? "Bombers" : "Fighters");
                GUI.Label(new Rect(tx, row.y, tw, 24), title, textStyle);
                GUI.Label(new Rect(tx, row.y + 23, tw, 22), readOnly ? "in hangar" : Status(sq), smallStyle);
                // health bar
                var bar = new Rect(tx, row.y + 47, tw, 6);
                var old = GUI.color;
                GUI.color = new Color(0f, 0f, 0f, 0.6f);
                GUI.DrawTexture(bar, Texture2D.whiteTexture);
                float f = Alive(sq) ? Ratio(sq) : 0f;
                GUI.color = Color.Lerp(new Color(0.9f, 0.2f, 0.15f, 0.9f), new Color(0.4f, 0.9f, 0.35f, 0.9f), f);
                GUI.DrawTexture(new Rect(bar.x, bar.y, bar.width * f, bar.height), Texture2D.whiteTexture);
                GUI.color = old;
                ulong g = Guid(sq);
                if (!readOnly && Alive(sq) && CanAttackShips(sq))
                {
                    // attack priorities 1/2/3, as for weapons: pick a slot, then click an enemy; click a filled slot to clear it
                    var pr = SquadronControl.PrioritiesOf(g);
                    float bw = (row.width - icon - 8f - 8f) / 3f;
                    for (int p = 1; p <= 3; p++)
                    {
                        var ps = pr[p - 1] != 0 ? WeaponPlanning.ShipByGuid(pr[p - 1]) : null;
                        string label = p + ": " + (ps != null && ps.IsValid() ? ShipNames.Name(ps) : "-");
                        var br = new Rect(tx + (p - 1) * (bw + 4f), row.y + 57f, bw, 22f);
                        bool active = sel && PickedSlot == p;
                        if (active) GameSkin.Highlight(br);
                        if (GUI.Button(br, label, buttonStyle))
                        {
                            if (active && pr[p - 1] != 0) { pr[p - 1] = 0; PickedSlot = 0; RefreshAttack(sq); }
                            else { if (!sel) Select(sq); PickedSlot = active ? 0 : p; }
                        }
                    }
                }
                bool canRecall = !readOnly && Alive(sq) && (!SquadronControl.IsDocked(g) || SquadronControl.OrderOf(g) != null);
                if (readOnly) { }
                else if (canRecall && GUI.Button(new Rect(row.xMax - 62, row.y + 10, 60, 24), "Recall", buttonStyle))
                {
                    SquadronControl.SetOrder(g, SquadronControl.Kind.Recall, 0, Vector3.zero);
                    if (SquadronControl.IsDocked(g)) SquadronControl.Orders.Remove(g); // not launched yet: just stay in
                }
                else if (Alive(sq) && GUI.Button(new Rect(row.x, row.y, row.width - 64, readOnly ? row.height : 54f), GUIContent.none, GUIStyle.none))
                {
                    PickedSlot = 0;
                    if (sel) Selected = null; else Select(sq);
                }
                if (row.Contains(mouse) && gm != null) hovered = gm;
                ry += rowH;
            }
            GUI.EndScrollView();
            if (Event.current.type == EventType.Repaint && hovered != null && view.Contains(Event.current.mousePosition))
            {
                Vector3 m = UnityEngine.Input.mousePosition;
                GameTooltip.Show(GameTooltip.ModuleClass, hovered, GameTooltip.Title(hovered), ship.Empire, new Vector2(m.x, Screen.height - m.y), 0.5f, PanelRect);
            }
        }

        private static readonly List<Module> hangarBuffer = new List<Module>();
        private static GalaxyEncounterShip hangarsOf;

        /// <summary>Deployment: one row per hangar module of the ship (icon, name, game tooltip on hover).</summary>
        private static void Hangars(GalaxyEncounterShip ship, float x, float y, float maxBottom)
        {
            if (hangarsOf != ship)
            {
                hangarsOf = ship;
                hangarBuffer.Clear();
                var sections = ship.EncounterShip != null ? ship.EncounterShip.Sections : null;
                if (sections != null)
                    foreach (var section in sections)
                    {
                        if (section == null || section.Modules == null) continue;
                        foreach (var m in section.Modules)
                            if (m != null && m.Module != null && !m.Module.IsSlave && m.Module.Definition is SquadronModuleDefinition) hangarBuffer.Add(m.Module);
                    }
            }
            if (hangarBuffer.Count == 0) return;
            const float rowH = 48f, icon = 40f, w = 377f;
            float hdr = GameSkin.HeaderHeight(true);
            float h = Mathf.Min(hdr + Mathf.Min(hangarBuffer.Count, MaxVisibleRows) * rowH + 6f, maxBottom - y);
            if (h < hdr + rowH * 0.5f) return;
            y = maxBottom - h;
            PanelRect = new Rect(x, y, w, h);
            GameSkin.Box(PanelRect, "Squadrons", "In their hangars; orders once the battle starts");
            var view = new Rect(x + 4f, y + hdr, w - 8f, h - hdr - 4f);
            bool scrolls = hangarBuffer.Count * rowH > view.height + 0.5f;
            var content = new Rect(0, 0, view.width - (scrolls ? 18f : 0f), hangarBuffer.Count * rowH);
            listScroll = GUI.BeginScrollView(view, listScroll, content);
            float ry = 0f;
            GuiEditionModule hovered = null;
            Vector2 mouse = Event.current.mousePosition; // in the scroll view's coordinates
            foreach (var m in hangarBuffer)
            {
                var row = new Rect(0f, ry, content.width, rowH - 4f);
                var def = (SquadronModuleDefinition)m.Definition;
                bool bomber = def.Type == SquadronModuleDefinition.SquadronType.Bomber;
                var gm = GameTooltip.Wrap(m);
                var tex = UnitCards.TypeIcon(null, bomber);
                var iconRect = new Rect(row.x + 2, row.y + 2, icon, icon);
                if (tex != null) GUI.DrawTexture(iconRect, tex, ScaleMode.ScaleToFit, true);
                else GUI.Box(iconRect, bomber ? "B" : "F");
                float tx = row.x + icon + 8, tw = row.width - icon - 8;
                GUI.Label(new Rect(tx, row.y, tw, 24), gm != null ? GameTooltip.Title(gm) : bomber ? "Bombers" : "Fighters", textStyle);
                GUI.Label(new Rect(tx, row.y + 22, tw, 20), bomber ? "bombers, in hangar" : "fighters, in hangar", smallStyle);
                if (row.Contains(mouse) && gm != null) hovered = gm;
                ry += rowH;
            }
            GUI.EndScrollView();
            if (Event.current.type == EventType.Repaint && hovered != null && view.Contains(Event.current.mousePosition))
            {
                Vector3 mp = UnityEngine.Input.mousePosition;
                GameTooltip.Show(GameTooltip.ModuleClass, hovered, GameTooltip.Title(hovered), ship.Empire, new Vector2(mp.x, Screen.height - mp.y), 0.5f, PanelRect);
            }
        }

        // ------------------------------------------------------------------ drawing (inside GL.LINES / GL.QUADS of the planner)

        private static readonly Color FighterColor = new Color(0.45f, 0.9f, 1f, 0.9f);
        private static readonly Color BomberColor = new Color(1f, 0.6f, 0.3f, 0.9f);
        private static readonly Color RangeColor = new Color(0.45f, 0.85f, 1f, 0.35f);
        private static readonly Color GuardColor = new Color(1f, 0.72f, 0.28f, 0.35f);
        private static readonly Color FlakColor = new Color(1f, 0.72f, 0.28f, 0.3f); // as the ships' flak envelopes

        internal static void DrawLines()
        {
            foreach (var kv in OwnSquadrons())
            {
                var s = kv.Value;
                if (!Alive(s)) continue;
                ulong g = Guid(s);
                bool docked = SquadronControl.IsDocked(g);
                Vector3 p = PositionOf(s);
                Color c = IsBomber(s) ? BomberColor : FighterColor;
                if (!docked) Planning.DrawCircle(p, s == Selected ? 5f : 3f, c, 16);
                if (s == Selected && docked) Planning.DrawCircle(p, 6f, c, 16);
                var o = SquadronControl.OrderOf(g);
                if (o == null) continue;
                if (o.Kind == SquadronControl.Kind.Move) { Planning.DrawLine(p, o.Point, c); Planning.DrawCircle(o.Point, 2f, c, 12); }
                else if (o.Target != 0)
                {
                    Vector3 tp;
                    if (TargetPosition(o.Target, out tp)) Planning.DrawLine(p, tp, new Color(c.r, c.g, c.b, 0.5f));
                }
            }
        }

        internal static void DrawSoft()
        {
            if (Selected == null || !Alive(Selected)) return;
            Planning.SoftDisc(PositionOf(Selected), Range(Selected), RangeColor);
            var o = SquadronControl.OrderOf(Guid(Selected));
            Vector3 tp;
            if (IsBomber(Selected))
            {
                if (o != null && o.Kind == SquadronControl.Kind.Escort && TargetPosition(o.Target, out tp))
                    Planning.SoftDisc(tp, SquadronControl.GuardRadius, GuardColor);
                return;
            }
            // fighters act as flak once out of the hangar: around the guarded ship, otherwise around themselves
            if (SquadronControl.IsDocked(Guid(Selected))) return;
            if (o != null && o.Kind == SquadronControl.Kind.Guard && TargetPosition(o.Target, out tp))
                Planning.SoftDisc(tp, SquadronControl.GuardRadius, FlakColor);
            else
                Planning.SoftDisc(PositionOf(Selected), SquadronControl.FighterFlakRadius, FlakColor);
        }

        private static bool TargetPosition(ulong guid, out Vector3 p)
        {
            var ship = WeaponPlanning.ShipByGuid(guid);
            if (ship != null) { p = ship.Position; return true; }
            foreach (var kv in OwnSquadrons()) if (Guid(kv.Value) == guid) { p = kv.Value.Position; return true; }
            foreach (var e in EnemySquadrons()) if (Guid(e) == guid) { p = e.Position; return true; }
            p = Vector3.zero;
            return false;
        }
    }
}
