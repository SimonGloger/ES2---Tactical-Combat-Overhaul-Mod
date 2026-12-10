using System.Collections.Generic;
using System.Text;
using Amplitude;
using HarmonyLib;
using UnityEngine;

namespace TacticalCombat
{
    /// <summary>
    /// Planner side of weapon targeting: lists the selected ship's weapons with their stats, draws their firing
    /// arcs at the ship's planned end-of-phase pose, and lets the player designate a target ship per weapon.
    ///  - Left-click an enemy ship: every weapon of the selected ship targets it (or only the weapon picked in the
    ///    list, if one is picked).
    ///  - Weapon list (left): click a weapon to pick it (shows its full stats), "auto" clears its target.
    /// Designations persist from phase to phase until changed or the target dies.
    /// </summary>
    internal static class WeaponPlanning
    {
        internal class WeaponInfo
        {
            public ulong Guid;
            public string Name;
            public string Section;
            public WeaponModuleDefinition Definition;
            public Module Module;
            public SlotDefinition Slot;
            public float MaxRange;
            public string Bands;
            public string BestBand;
            public GuiEditionModule Gui;
            public Texture2D Icon;
            public float RangeFactor = 1f; // x1.5 in Core / Prow / Heavy slots
            public bool IsFlak; // flak module (support slot): 360°, missiles / pods / squadrons only
            public bool Own;    // on a player ship
        }

        private static readonly AccessTools.FieldRef<GalaxyEncounter, List<GalaxyEncounterShip>> shipsRef =
            AccessTools.FieldRefAccess<GalaxyEncounter, List<GalaxyEncounterShip>>("ships");
        private static readonly AccessTools.FieldRef<GalaxyEncounterShip, bool> isPlayerRef =
            AccessTools.FieldRefAccess<GalaxyEncounterShip, bool>("isPlayerEmpire");

        private static readonly Dictionary<ulong, List<WeaponInfo>> weaponCache = new Dictionary<ulong, List<WeaponInfo>>();
        private static readonly Dictionary<ulong, int> weaponTries = new Dictionary<ulong, int>();
        private static readonly Dictionary<ulong, List<WeaponInfo>> flakCache = new Dictionary<ulong, List<WeaponInfo>>();
        internal static ulong PickedWeapon; // 0 = none (assign to all weapons)
        /// <summary>Tick box in the Weapons header: firing arcs are drawn only while it is on (fills and target lines always).</summary>
        internal static bool ShowArcs;
        private static GalaxyEncounterShip pickedFor;
        internal static Rect PanelRect;
        private static string feedback;
        private static float feedbackUntil;

        internal static void Clear()
        {
            weaponCache.Clear();
            weaponTries.Clear();
            flakCache.Clear();
            if (WeaponTargeting.Designations.Count > 0)
                Plugin.Log.LogInfo(Phase0Logging.Stamp() + " TARGETS cleared (new battle)");
            WeaponTargeting.ClearAll();
            PickedWeapon = 0;
            pickedFor = null;
        }

        /// <summary>Weapon reach depends on escort modules: rebuild the weapon lists.</summary>
        internal static void InvalidateRanges() { weaponCache.Clear(); weaponTries.Clear(); flakCache.Clear(); }

        internal static void Feedback(string text)
        {
            feedback = text;
            feedbackUntil = Time.realtimeSinceStartup + 4f;
        }

        // ------------------------------------------------------------------ data

        internal static float Prop(Module m, string name)
        {
            try { return m.GetPropertyValue(name); }
            catch { return 0f; }
        }

        internal static List<WeaponInfo> Weapons(GalaxyEncounterShip ship)
        {
            ulong key = ship.EncounterShip.EncounterEntityGUID;
            List<WeaponInfo> list;
            // a list whose ranges were not ready yet is built again, but only a few times (a weapon without any
            // range band would otherwise rebuild it, with all its strings, every frame)
            int tries;
            if (weaponCache.TryGetValue(key, out list) && (list.Count == 0 || list[0].MaxRange > 0f || (weaponTries.TryGetValue(key, out tries) && tries >= 5))) return list;
            weaponTries[key] = weaponTries.TryGetValue(key, out tries) ? tries + 1 : 1;
            list = new List<WeaponInfo>();
            var sections = ship.EncounterShip.Sections;
            if (sections != null)
            {
                foreach (var section in sections)
                {
                    if (section == null || section.Modules == null) continue;
                    foreach (var module in section.Modules)
                    {
                        if (module == null || module.Module == null) continue;
                        var def = module.Module.Definition as WeaponModuleDefinition;
                        if (def == null || def.Type == WeaponType.Flack || module.Module.Slot == null) continue;
                        var info = new WeaponInfo
                        {
                            Guid = module.EncounterEntityGUID,
                            Definition = def,
                            Module = module.Module,
                            Slot = module.Module.Slot.Definition,
                            Name = LocalizedName(def.Name.ToString()),
                            Section = SectionName(section),
                            Gui = GameTooltip.Wrap(module.Module),
                            Own = isPlayerRef(ship),
                        };
                        var bands = new List<string>();
                        float bestPenalty = float.MaxValue;
                        if (def.AvailableRanges != null)
                        {
                            foreach (var r in def.AvailableRanges)
                            {
                                if (r.TargetingRangeDefinition == null || r.TargetingRangeDefinition.Hidden) continue;
                                info.RangeFactor = HullRules.RangeFactor(module.Module.SimulationObject) * (1f + EscortAuras.Bonus(ship, "WeaponRange") + ShipMods.RangeBonus(ship) +
                                                   ShipMods.BroadsideBonus(ship, module.Module.Slot.Definition));
                                info.MaxRange = Mathf.Max(info.MaxRange, r.TargetingRangeDefinition.MaxValue * WeaponTargeting.RangeScale * info.RangeFactor);
                                string band = r.TargetingRangeDefinition.Name.ToString();
                                bands.Add(band);
                                float penalty = Prop(module.Module, band + "RangePenalty");
                                if (penalty < bestPenalty) { bestPenalty = penalty; info.BestBand = band; }
                            }
                        }
                        if (def.Type == WeaponType.BoardingPod) info.MaxRange = Mathf.Min(info.MaxRange, WeaponCadence.BoardingMaxRange); // fixed reach
                        info.Bands = string.Join("/", bands.ToArray());
                        if (info.Gui != null) info.Icon = GameTooltip.Icon(info.Gui);
                        list.Add(info);
                    }
                }
            }
            weaponCache[key] = list;
            return list;
        }

        /// <summary>The ship's flak modules (not hidden slaves): listed after the guns, never given ship targets.</summary>
        private static readonly List<WeaponInfo> weaponRows = new List<WeaponInfo>();

        internal static List<WeaponInfo> FlakWeapons(GalaxyEncounterShip ship)
        {
            ulong key = ship.EncounterShip.EncounterEntityGUID;
            List<WeaponInfo> list;
            if (flakCache.TryGetValue(key, out list)) return list;
            list = new List<WeaponInfo>();
            var sections = ship.EncounterShip.Sections;
            if (sections != null)
                foreach (var section in sections)
                {
                    if (section == null || section.Modules == null) continue;
                    foreach (var module in section.Modules)
                    {
                        if (module == null || module.Module == null || module.Module.IsSlave) continue;
                        var def = module.Module.Definition as WeaponModuleDefinition;
                        if (def == null || def.Type != WeaponType.Flack) continue;
                        var info = new WeaponInfo
                        {
                            Guid = module.EncounterEntityGUID,
                            Definition = def,
                            Module = module.Module,
                            Slot = module.Module.Slot != null ? module.Module.Slot.Definition : null,
                            Name = LocalizedName(def.Name.ToString()),
                            Section = SectionName(section),
                            Gui = GameTooltip.Wrap(module.Module),
                            IsFlak = true,
                            MaxRange = WeaponTargeting.FlakRange,
                            Bands = "Flak",
                            BestBand = "Flak",
                        };
                        if (info.Gui != null) info.Icon = GameTooltip.Icon(info.Gui);
                        list.Add(info);
                    }
                }
            flakCache[key] = list;
            return list;
        }

        internal static bool HasFlak(GalaxyEncounterShip ship) { return ship != null && ship.EncounterShip != null && FlakWeapons(ship).Count > 0; }

        internal static string LocalizedName(string defName)
        {
            try
            {
                string s = Gui.Localize("%" + defName + "Title");
                if (!string.IsNullOrEmpty(s) && !s.StartsWith("%")) return s;
            }
            catch { }
            try
            {
                // modules the mod adds (flak, escort) carry a literal title in their GUI element
                var db = Amplitude.Unity.Framework.Databases.GetDatabase<Amplitude.Unity.Gui.GuiElement>(false);
                Amplitude.Unity.Gui.GuiElement ge;
                if (db != null && db.TryGetValue(defName, out ge) && !string.IsNullOrEmpty(ge.Title))
                {
                    string t = ge.Title.StartsWith("%") ? Gui.Localize(ge.Title) : ge.Title;
                    if (!string.IsNullOrEmpty(t) && !t.StartsWith("%")) return t;
                }
            }
            catch { }
            return defName.StartsWith("ModuleWeapon") ? defName.Substring("ModuleWeapon".Length) : defName;
        }

        private static string Description(WeaponInfo w)
        {
            try
            {
                string s = Gui.Localize("%" + w.Definition.Name + "Description");
                if (!string.IsNullOrEmpty(s) && !s.StartsWith("%")) return s;
            }
            catch { }
            return null;
        }

        private static string SectionName(EncounterShipSection section)
        {
            try
            {
                string n = section.Section.Definition.Name.ToString();
                return n.StartsWith("Section") ? n.Substring("Section".Length) : n;
            }
            catch { return "?"; }
        }

        /// <summary>The enemy ships in this battle (a list reused every frame: do not keep or change it).</summary>
        /// <summary>Enemy ships the player can see (hidden cloaked ships left out).</summary>
        internal static List<GalaxyEncounterShip> EnemyShips()
        {
            var all = Planning.Side(false);
            bool any = false;
            foreach (var s in all) if (Stealth.IsHidden(s)) { any = true; break; }
            if (!any) return all;
            visibleEnemies.Clear();
            foreach (var s in all) if (!Stealth.IsHidden(s)) visibleEnemies.Add(s);
            return visibleEnemies;
        }

        private static readonly List<GalaxyEncounterShip> visibleEnemies = new List<GalaxyEncounterShip>();

        /// <summary>Every enemy ship, hidden ones included (the enemy AI plans its own ships).</summary>
        internal static List<GalaxyEncounterShip> AllEnemyShips() { return Planning.Side(false); }

        internal static GalaxyEncounterShip ShipByGuid(ulong guid)
        {
            var ge = ClientReplay.Active;
            if (ge == null) return null;
            var ships = shipsRef(ge);
            if (ships == null) return null;
            foreach (var s in ships)
                if (s != null && s.EncounterShip != null && (ulong)s.EncounterShip.EncounterEntityGUID == guid) return s;
            return null;
        }

        internal static GalaxyEncounterShip PickEnemyShip(Vector3 mouse)
        {
            Camera cam = Planning.ArenaCamera();
            if (cam == null) return null;
            GalaxyEncounterShip best = null;
            float bestScore = 1f;
            foreach (var s in EnemyShips())
            {
                float score = Planning.PickScore(cam, s.Position, Planning.SizeClass(s), mouse);
                if (score < bestScore) { bestScore = score; best = s; }
            }
            return best;
        }

        /// <summary>True when a screen rectangle touches one of the mod's battle boxes or a game tooltip.</summary>
        internal static bool OverPanels(Rect r)
        {
            return (PanelRect.width > 0f && PanelRect.Overlaps(r)) || (Squads.PanelRect.width > 0f && Squads.PanelRect.Overlaps(r)) ||
                   (ShipPanel.PanelRect.width > 0f && ShipPanel.PanelRect.Overlaps(r)) ||
                   (BattleUi.EndTurnRect.width > 0f && BattleUi.EndTurnRect.Overlaps(r)) ||
                   UnitCards.Overlaps(r) ||
                   (SquadronUi.PanelRect.width > 0f && SquadronUi.PanelRect.Overlaps(r)) ||
                   (EscortBox.PanelRect.width > 0f && EscortBox.PanelRect.Overlaps(r)) ||
                   (EnemyWeapons.PanelRect.width > 0f && EnemyWeapons.PanelRect.Overlaps(r)) ||
                   (HeadingBox.PanelRect.width > 0f && HeadingBox.PanelRect.Overlaps(r)) ||
                   ShipTooltipModules.Covered(r);
        }

        internal static bool MouseOverPanel()
        {
            Vector3 m = UnityEngine.Input.mousePosition;
            var p = new Vector2(m.x, Screen.height - m.y);
            return (PanelRect.width > 0f && PanelRect.Contains(p)) || (Squads.PanelRect.width > 0f && Squads.PanelRect.Contains(p)) ||
                   (ShipPanel.PanelRect.width > 0f && ShipPanel.PanelRect.Contains(p)) ||
                   (BattleUi.EndTurnRect.width > 0f && BattleUi.EndTurnRect.Contains(p)) ||
                   UnitCards.Contains(p) ||
                   (SquadronUi.PanelRect.width > 0f && SquadronUi.PanelRect.Contains(p)) ||
                   (EscortBox.PanelRect.width > 0f && EscortBox.PanelRect.Contains(p)) ||
                   (EnemyWeapons.PanelRect.width > 0f && EnemyWeapons.PanelRect.Contains(p)) ||
                   (HeadingBox.PanelRect.width > 0f && HeadingBox.PanelRect.Contains(p)) ||
                   (Stealth.ButtonRect.width > 0f && Stealth.ButtonRect.Contains(p)) ||
                   (Retreat.ButtonRect.width > 0f && Retreat.ButtonRect.Contains(p));
        }

        // ------------------------------------------------------------------ input (called from Planning.Update)

        /// <summary>Ctrl + click: every weapon of the selected ship's whole squadron (capital and escorts).</summary>
        internal static void AssignSquad(GalaxyEncounterShip ship, GalaxyEncounterShip target)
        {
            ulong capitalGuid;
            GalaxyEncounterShip capital = Squads.IsEscort(ship, out capitalGuid) ? ShipByGuid(capitalGuid) : ship;
            var members = new List<GalaxyEncounterShip>();
            if (capital != null) members.Add(capital);
            var sq = capital != null ? Squads.SquadOf(capital) : null;
            if (sq != null) foreach (var e in sq.Escorts) { var s = ShipByGuid(e); if (s != null && s.IsValid()) members.Add(s); }
            if (members.Count == 0) members.Add(ship);
            ulong t = target.EncounterShip.EncounterEntityGUID;
            int n = 0;
            var cloaked = new List<GalaxyEncounterShip>();
            foreach (var m in members)
                foreach (var w in Weapons(m)) { SetPriority(w.Guid, 1, t); n++; if (Stealth.OpenFireOnAssign(m)) cloaked.Add(m); }
            Feedback(n + " weapon(s) on " + members.Count + " ship(s) now target " + TargetLabel(target) + Stealth.OpenFireNote(cloaked));
            Plugin.Log.LogInfo(Phase0Logging.Stamp() + " TARGETS squad assign " + n + " weapon(s) on " + members.Count + " ship(s) -> " + t);
        }

        /// <summary>Several selected ships: every weapon of each (Ctrl: of each one's whole squadron) gets priority 1 on the target.</summary>
        internal static void AssignGroup(List<GalaxyEncounterShip> ships, GalaxyEncounterShip target, bool squads)
        {
            ulong t = target.EncounterShip.EncounterEntityGUID;
            var members = new List<GalaxyEncounterShip>();
            foreach (var s in ships)
            {
                if (s == null || !s.IsValid()) continue;
                if (!members.Contains(s)) members.Add(s);
                if (!squads) continue;
                ulong capitalGuid;
                var capital = Squads.IsEscort(s, out capitalGuid) ? ShipByGuid(capitalGuid) : s;
                if (capital != null && !members.Contains(capital)) members.Add(capital);
                var sq = capital != null ? Squads.SquadOf(capital) : null;
                if (sq != null) foreach (var e in sq.Escorts) { var es = ShipByGuid(e); if (es != null && es.IsValid() && !members.Contains(es)) members.Add(es); }
            }
            int n = 0;
            var cloaked = new List<GalaxyEncounterShip>();
            foreach (var m in members)
                foreach (var w in Weapons(m)) { SetPriority(w.Guid, 1, t); n++; if (Stealth.OpenFireOnAssign(m)) cloaked.Add(m); }
            PickedWeapon = 0;
            Feedback(n + " weapon(s) on " + members.Count + " ship(s): priority 1 = " + TargetLabel(target) + Stealth.OpenFireNote(cloaked));
            Plugin.Log.LogInfo(Phase0Logging.Stamp() + " TARGETS group assign " + n + " weapon(s) on " + members.Count + " ship(s) -> " + t);
        }

        internal static void Assign(GalaxyEncounterShip ship, GalaxyEncounterShip target)
        {
            if (ship != pickedFor) PickedWeapon = 0;
            ulong t = target.EncounterShip.EncounterEntityGUID;
            int slot = PickedWeapon != 0 ? PickedSlot : 1;
            int n = 0;
            foreach (var w in Weapons(ship))
            {
                if (PickedWeapon != 0 && w.Guid != PickedWeapon) continue;
                SetPriority(w.Guid, slot, t);
                n++;
            }
            string label = TargetLabel(target);
            var cloaked = new List<GalaxyEncounterShip>();
            if (n > 0 && Stealth.OpenFireOnAssign(ship)) cloaked.Add(ship);
            Feedback(n == 0 ? "This ship has no weapons to assign" : n + " weapon(s): priority " + slot + " = " + label + Stealth.OpenFireNote(cloaked));
            Plugin.Log.LogInfo(Phase0Logging.Stamp() + " TARGETS assign " + n + " weapon(s) of ship " +
                               ship.EncounterShip.EncounterEntityGUID + " priority " + slot + " -> " + t +
                               (PickedWeapon != 0 ? " (picked weapon " + PickedWeapon + ")" : ""));
        }

        /// <summary>Priority slot (1-3) the next enemy click fills for the picked weapon.</summary>
        internal static int PickedSlot = 1;

        /// <summary>Set one priority slot; a ship can only hold one slot per weapon.</summary>
        private static void SetPriority(ulong weapon, int slot, ulong target)
        {
            for (int p = 1; p <= 3; p++)
            {
                ulong existing;
                if (p != slot && WeaponTargeting.Slot(p).TryGetValue(weapon, out existing) && existing == target)
                    WeaponTargeting.Slot(p).Remove(weapon);
            }
            WeaponTargeting.Slot(slot)[weapon] = target;
        }

        /// <summary>
        /// The ship this weapon will shoot from the given pose: its first priority target it can hit, otherwise the
        /// predicted automatic target. priority = 1-3 for a priority target, 0 for automatic.
        /// </summary>
        internal static GalaxyEncounterShip EffectiveTarget(WeaponInfo w, Vector3 pos, Quaternion rot, out int priority)
        {
            if (WeaponTargeting.HoldFire.Contains(w.Guid)) { priority = 0; return null; }
            for (int p = 1; p <= 3; p++)
            {
                ulong t;
                if (!WeaponTargeting.Slot(p).TryGetValue(w.Guid, out t)) continue;
                var s = ShipByGuid(t);
                if (s != null && s.IsValid() && CanHit(w, pos, rot, s.Position)) { priority = p; return s; }
            }
            priority = 0;
            if (WeaponCadence.NeedsPriority(w.Definition) && OwnWeapon(w)) return null; // no fire at will
            return PredictAutoTarget(w, pos, rot);
        }

        private static bool OwnWeapon(WeaponInfo w) { return w.Own; }

        internal static void ReportMissedClick(Vector3 mouse, bool coveredByGui)
        {
            Camera cam = Planning.ArenaCamera();
            float best = float.MaxValue;
            if (cam != null)
            {
                foreach (var s in EnemyShips())
                {
                    Vector3 sp = cam.WorldToScreenPoint(s.Position);
                    if (sp.z <= 0f) continue;
                    best = Mathf.Min(best, Vector2.Distance(new Vector2(sp.x, sp.y), new Vector2(mouse.x, mouse.y)));
                }
            }
            string over = "";
            if (coveredByGui && AgeManager.Instance != null && AgeManager.Instance.OverrolledTransform != null)
                over = " over GUI '" + AgeManager.Instance.OverrolledTransform.name + "'";
            string msg = coveredByGui ? "Click went to the game's GUI" + over
                       : best < float.MaxValue ? "No ship under the cursor (nearest enemy " + best.ToString("0") + " px away)"
                       : "No enemy ships visible";
            Feedback(msg);
            Plugin.Log.LogInfo(Phase0Logging.Stamp() + " TARGETS missed click: " + msg);
        }

        private static void Unassign(WeaponInfo w, string why)
        {
            if (WeaponTargeting.Priorities(w.Guid).Count > 0)
                Plugin.Log.LogInfo(Phase0Logging.Stamp() + " TARGETS cleared weapon " + w.Guid + " (" + why + ")");
            WeaponTargeting.ClearWeapon(w.Guid);
        }

        // ------------------------------------------------------------------ drawing (inside Planning's GL block)

        private static readonly Color ArcColor = new Color(1f, 0.45f, 0.35f, 0.22f);
        private static readonly Color ArcPickedColor = new Color(1f, 0.55f, 0.4f, 0.7f);
        // port and starboard lines of sight: a pinker red, so a side zone stands apart from the front zone beside it
        private static readonly Color SideArcColor = new Color(1f, 0.3f, 0.65f, 0.22f);
        private static readonly Color SideArcPickedColor = new Color(1f, 0.4f, 0.75f, 0.7f);
        private static readonly Color SideFillColor = new Color(1f, 0.35f, 0.7f, 0.15f);
        private const float TargetLineWidth = 2f; // pixels: target lines (whole pixels only, 1.5x rounds up)

        /// <summary>A line of sight pointing more to port or starboard than ahead or astern (ship-local direction).</summary>
        private static bool IsSideArc(Vector3 losDir) { return Mathf.Abs(losDir.x) > Mathf.Abs(losDir.z); }
        private static readonly Color TargetLineColor = new Color(1f, 0.3f, 0.25f, 0.75f);
        private static readonly Color EnemyColor = new Color(1f, 0.3f, 0.25f, 0.35f);

        internal static void Draw(GalaxyEncounterShip selected, Vector3 pos, Vector3 facing)
        {
            Draw(selected, pos, Quaternion.LookRotation(facing.sqrMagnitude > 1e-6f ? facing : Vector3.forward, Vector3.up));
        }

        /// <summary>The selected ship's firing zones (3D: side-to-side arc times the up/down limit) at its planned end pose.</summary>
        internal static void Draw(GalaxyEncounterShip selected, Vector3 pos, Quaternion rot)
        {
            foreach (var e in EnemyShips()) Planning.DrawCircle(e.Position, 6f, EnemyColor, 16);
            if (selected == null) return;
            if (selected != pickedFor) { PickedWeapon = 0; pickedFor = selected; }

            float br0 = WeaponTargeting.ShortMax * WeaponTargeting.RangeScale, br1 = WeaponTargeting.MediumMax * WeaponTargeting.RangeScale; // scaled per weapon below
            foreach (var w in Weapons(selected))
            {
                bool picked = w.Guid == PickedWeapon;
                if (PickedWeapon != 0 && !picked) continue; // only the picked weapon's arc when one is picked
                if (ShowArcs && w.Slot != null && w.Slot.LinesOfSight != null)
                {
                    foreach (var los in w.Slot.LinesOfSight)
                    {
                        bool sideArc = IsSideArc(los.Direction);
                        Color c = sideArc ? (picked ? SideArcPickedColor : SideArcColor) : (picked ? ArcPickedColor : ArcColor);
                        float half = w.Definition.OverridesLineOfSight
                            ? Mathf.Acos(Mathf.Clamp(w.Definition.LineOfSightOverridenCosHalfAngle, -1f, 1f)) * Mathf.Rad2Deg
                            : los.Angle * 0.5f;
                        Arc3D.DrawZone(pos, rot, los.Direction, half, Arc3D.VerticalLimit(w.Slot), w.MaxRange,
                                       Bands2(br0 * w.RangeFactor, br1 * w.RangeFactor), c);
                    }
                }
                // red line to the ship this weapon will shoot (priority target bright, automatic dimmer)
                int prio;
                var eff = EffectiveTarget(w, pos, rot, out prio);
                if (eff != null) Planning.DrawWideLine(pos, eff.Position, prio > 0 ? TargetLineColor : AutoTargetLineColor, TargetLineWidth);
            }
            // the ship's own envelope: no other ship may end a turn inside it
            Planning.DrawCircle(pos, Spacing.OwnEnvelope(selected), EnvelopeColor, 48);
        }

        private static readonly float[] bands2 = new float[2];
        private static float[] Bands2(float a, float b) { bands2[0] = a; bands2[1] = b; return bands2; }

        private static readonly Color FillColor = new Color(1f, 0.5f, 0.35f, 0.15f);

        /// <summary>Firing zones of the selected ship's weapons whose fill is toggled on, solid at 15 % (GL.QUADS).</summary>
        internal static void DrawFills(GalaxyEncounterShip selected, Vector3 pos, Quaternion rot)
        {
            if (selected == null || Arc3D.FillWeapons.Count == 0) return;
            foreach (var w in Weapons(selected))
            {
                if (!Arc3D.FillWeapons.Contains(w.Guid) || w.Slot == null || w.Slot.LinesOfSight == null) continue;
                foreach (var los in w.Slot.LinesOfSight)
                    Arc3D.FillZone(pos, rot, los.Direction, Arc3D.HalfAngle(w.Definition, los), Arc3D.VerticalLimit(w.Slot), w.MaxRange,
                                   IsSideArc(los.Direction) ? SideFillColor : FillColor);
            }
        }

        private static readonly Color AutoTargetLineColor = new Color(1f, 0.3f, 0.25f, 0.4f);
        private static readonly Color EnvelopeColor = new Color(1f, 1f, 1f, 0.2f);

        private static readonly Color ScanOwnArc = new Color(0.4f, 0.9f, 1f, 0.12f);
        private static readonly Color ScanOwnTarget = new Color(1f, 0.35f, 0.3f, 0.5f);
        private static readonly Color ScanEnemyArc = new Color(1f, 0.3f, 0.25f, 0.1f);

        /// <summary>Scan view: firing arcs (outline only) and designated targets of one ship, any side.</summary>
        internal static void DrawFiringSolution(GalaxyEncounterShip ship, Vector3 pos, Quaternion rot, bool own)
        {
            Color arc = own ? ScanOwnArc : ScanEnemyArc;
            foreach (var w in Weapons(ship))
            {
                if (ShowArcs && w.Slot != null && w.Slot.LinesOfSight != null)
                {
                    foreach (var los in w.Slot.LinesOfSight)
                    {
                        float half = w.Definition.OverridesLineOfSight
                            ? Mathf.Acos(Mathf.Clamp(w.Definition.LineOfSightOverridenCosHalfAngle, -1f, 1f)) * Mathf.Rad2Deg
                            : los.Angle * 0.5f;
                        Arc3D.DrawZone(pos, rot, los.Direction, half, Arc3D.VerticalLimit(w.Slot), w.MaxRange, null, arc);
                    }
                }
                ulong target;
                if (own && WeaponTargeting.Designations.TryGetValue(w.Guid, out target))
                {
                    var t = ShipByGuid(target);
                    if (t != null && t.IsValid()) Planning.DrawWideLine(pos, t.Position, ScanOwnTarget, TargetLineWidth);
                }
            }
        }

        // ------------------------------------------------------------------ weapon list (IMGUI)

        private static GUIStyle rowStyle, rowPickedStyle, headerStyle, detailStyle, slotStyle, slotActiveStyle, feedbackStyle;
        private static string feedbackMeasured;
        private static float feedbackH;
        private static Vector2 scroll;

        internal const float BoxWidth = 342f; // as wide as the ship detail panel above it

        /// <summary>Height of the weapons box at its full 6 rows.</summary>
        internal static float FullHeight { get { return GameSkin.HeaderHeight(true) + 6 * 96f + 6f; } }

        internal static void OnGUI(GalaxyEncounterShip selected, float x, float y)
        {
            PanelRect = new Rect(0, 0, 0, 0);
            if (rowStyle == null)
            {
                rowStyle = new GUIStyle(GUI.skin.button) { alignment = TextAnchor.MiddleLeft, fontSize = 15, wordWrap = false };
                rowPickedStyle = new GUIStyle(rowStyle) { fontStyle = FontStyle.Bold };
                rowPickedStyle.normal.textColor = new Color(1f, 0.75f, 0.5f);
                headerStyle = new GUIStyle(GUI.skin.box) { alignment = TextAnchor.UpperLeft, fontSize = 16, wordWrap = true };
                detailStyle = new GUIStyle(GUI.skin.label) { fontSize = 15, wordWrap = true };
                slotStyle = new GUIStyle(GUI.skin.button) { fontSize = 13, alignment = TextAnchor.MiddleLeft, clipping = TextClipping.Clip };
                slotActiveStyle = new GUIStyle(slotStyle) { fontStyle = FontStyle.Bold };
                slotActiveStyle.normal.textColor = new Color(1f, 0.75f, 0.5f);
            }
            if (feedback != null && Time.realtimeSinceStartup < feedbackUntil)
                {
                // order confirmations (targets, squadrons ...): bold, centred, the box as tall as the text
                if (feedbackStyle == null)
                {
                    feedbackStyle = new GUIStyle(GUI.skin.label) { fontSize = 17, fontStyle = FontStyle.Bold, wordWrap = true, alignment = TextAnchor.MiddleCenter, padding = new RectOffset(0, 0, 0, 0) };
                    if (GameSkin.BodyFont != null) feedbackStyle.font = GameSkin.BodyFont;
                }
                const float fw = 560f, pad = 10f;
                if (feedback != feedbackMeasured) { feedbackMeasured = feedback; feedbackH = feedbackStyle.CalcHeight(new GUIContent(feedback), fw - 2f * pad); }
                var fr = new Rect(Mathf.Round((Screen.width - fw) / 2f), 90f, fw, feedbackH + 2f * pad);
                GameSkin.Box(fr);
                GUI.Label(new Rect(fr.x + pad, fr.y + pad, fr.width - 2f * pad, feedbackH), feedback, feedbackStyle);
            }
            if (selected == null) { GameTooltip.HideIf(GameTooltip.ModuleClass); return; }

            // Compact column of module icons (as in the ship designer). Hover: the game's module tooltip.
            // Click: pick that weapon (next enemy click assigns only it). Small "x": back to auto targeting.
            var weapons = weaponRows; // reused every frame
            weapons.Clear();
            weapons.AddRange(Weapons(selected));
            weapons.AddRange(FlakWeapons(selected)); // flak at the very bottom
            const float icon = 52f, textH = 64f, rowH = 96f, textW = BoxWidth - icon - 40f, w = BoxWidth;
            const int maxRows = 6; // more weapons scroll
            float maxH = BattleUi.LeftBottom - y;
            float hdr = GameSkin.HeaderHeight(true);
            float h = hdr + Mathf.Clamp(weapons.Count, 1, maxRows) * rowH + 6f;
            h = Mathf.Min(h, maxH);
            PanelRect = new Rect(x, y, w, h);
            GameSkin.Box(PanelRect, "Weapons", PickedWeapon == 0 ? "Click an enemy: ALL weapons, priority 1" : PickedSubtitle[Mathf.Clamp(PickedSlot, 0, 3)]);
            bool arcs = GUI.Toggle(new Rect(x + w - 104f, y + 8f, 96f, 22f), ShowArcs, " Show arcs");
            if (arcs != ShowArcs) { ShowArcs = arcs; Plugin.Log.LogInfo(Phase0Logging.Stamp() + " PLAN weapon arcs " + (arcs ? "shown" : "hidden")); }

            var view = new Rect(x + 4, y + hdr, w - 8, h - hdr - 4f);
            var content = new Rect(0, 0, w - 28, Mathf.Max(1, weapons.Count) * rowH + 2f);
            scroll = GUI.BeginScrollView(view, scroll, content);
            Vector2 mouse = Event.current.mousePosition;
            WeaponInfo hovered = null;
            float ry = 0f;
            if (weapons.Count == 0) GUI.Label(new Rect(4, ry, content.width - 8, 24f), "no weapons");
            for (int i = 0; i < weapons.Count; i++)
            {
                var wi = weapons[i];
                bool isPicked = wi.Guid == PickedWeapon;
                var iconRect = new Rect(2, ry, icon, icon);
                var rowRect = new Rect(0, ry - 2, content.width - 26, textH + 4);
                // "x" first: GUI.Button uses the click, so the row button below does not also get it.
                if (!wi.IsFlak && WeaponTargeting.Priorities(wi.Guid).Count > 0 &&
                    GUI.Button(new Rect(content.width - 22, ry, 22, 20), "x"))
                    Unassign(wi, "x button");
                // hold fire for the coming phase (below the "x"); highlighted while active
                bool holding = WeaponTargeting.HoldFire.Contains(wi.Guid);
                var holdRect = new Rect(content.width - 22, ry + 23, 22, 20);
                if (holding) GameSkin.Highlight(holdRect);
                if (GUI.Button(holdRect, holding ? HoldOn : HoldOff, holding ? slotActiveStyle : slotStyle))
                {
                    if (holding) WeaponTargeting.HoldFire.Remove(wi.Guid); else WeaponTargeting.HoldFire.Add(wi.Guid);
                    Plugin.Log.LogInfo(Phase0Logging.Stamp() + " TARGETS weapon " + wi.Guid + (holding ? " fires again" : " holds fire this phase"));
                }
                if (!wi.IsFlak)
                {
                    bool filled = Arc3D.FillWeapons.Contains(wi.Guid);
                    var fillRect = new Rect(content.width - 22, ry + 46, 22, 20);
                    if (filled) GameSkin.Highlight(fillRect);
                    if (GUI.Button(fillRect, filled ? FillOn : FillOff, filled ? slotActiveStyle : slotStyle))
                    {
                        if (filled) Arc3D.FillWeapons.Remove(wi.Guid); else Arc3D.FillWeapons.Add(wi.Guid);
                    }
                }
                if (isPicked) GameSkin.Highlight(rowRect);
                if (wi.Icon == null && wi.Gui != null) wi.Icon = GameTooltip.Icon(wi.Gui); // texture may have been unloaded
                iconContent.image = wi.Icon;
                iconContent.text = wi.Icon != null ? null : wi.Name;
                GUI.Box(iconRect, iconContent, isPicked ? rowPickedStyle : rowStyle);
                GUI.Label(new Rect(icon + 8, ry, textW, textH), CachedRowText(i, wi, selected), detailStyle);
                // priority buttons 1/2/3 under the text: pick the slot the next enemy click fills; click again to clear
                float bw = (textW - 8f) / 3f;
                for (int p = 1; p <= 3 && !wi.IsFlak; p++)
                {
                    ulong pt;
                    var ps = WeaponTargeting.Slot(p).TryGetValue(wi.Guid, out pt) ? ShipByGuid(pt) : null;
                    string label = PriorityLabel(p, ps);
                    var br = new Rect(icon + 8 + (p - 1) * (bw + 4f), ry + textH + 4f, bw, 22f);
                    bool active = isPicked && PickedSlot == p;
                    if (GUI.Button(br, label, active ? slotActiveStyle : slotStyle))
                    {
                        if (active && ps != null)
                        {
                            WeaponTargeting.Slot(p).Remove(wi.Guid);
                            Plugin.Log.LogInfo(Phase0Logging.Stamp() + " TARGETS cleared priority " + p + " of weapon " + wi.Guid);
                        }
                        else
                        {
                            PickedWeapon = wi.Guid;
                            PickedSlot = p;
                        }
                    }
                }
                // the whole row (icon and text) picks the weapon (priority 1)
                if (!wi.IsFlak && GUI.Button(rowRect, GUIContent.none, GUIStyle.none))
                {
                    PickedWeapon = isPicked ? 0 : wi.Guid;
                    PickedSlot = 1;
                }
                if (rowRect.Contains(mouse)) hovered = wi;
                ry += rowH;
            }
            GUI.EndScrollView();

            if (Event.current.type == EventType.Repaint)
            {
                if (hovered != null && hovered.Gui != null)
                {
                    Vector3 m = UnityEngine.Input.mousePosition;
                    GameTooltip.Show(hovered.Gui, selected.Empire, new Vector2(m.x, Screen.height - m.y));
                }
                else GameTooltip.HideIf(GameTooltip.ModuleClass);
            }
        }

        private static GUIStyle arcLabelStyle, arcShadowStyle;

        /// <summary>
        /// While a weapon is picked: label its short, medium and long range sectors (Best / Medium / Worst by
        /// accuracy) at the middle of each band, in every firing arc of that weapon. Same font as the ship card title.
        /// </summary>
        private static readonly string[] ArcBands = { "Short", "Medium", "Long" };
        private static readonly string[] ArcPenalty = { "ShortRangePenalty", "MediumRangePenalty", "LongRangePenalty" };
        private static readonly float[] arcInner = new float[3], arcOuter = new float[3], arcAcc = new float[3];
        private static readonly bool[] arcAvailable = new bool[3];
        private static readonly List<int> arcRanked = new List<int>(3);
        private static readonly string[] arcLabel = new string[3];
        private static readonly Dictionary<int, string> arcLabelTexts = new Dictionary<int, string>();

        /// <summary>"Best  90%" and the like, made once per kind and percentage.</summary>
        private static string ArcLabelText(int kind, int pct)
        {
            int key = kind * 1000 + pct;
            string t;
            if (!arcLabelTexts.TryGetValue(key, out t))
                arcLabelTexts[key] = t = (kind == 0 ? "Best" : kind == 2 ? "Worst" : "Medium") + "  " + pct + "%";
            return t;
        }

        internal static void DrawArcLabels(GalaxyEncounterShip selected)
        {
            if (selected == null || PickedWeapon == 0 || !ShowArcs) return;
            WeaponInfo w = null;
            foreach (var wi in Weapons(selected)) if (wi.Guid == PickedWeapon) w = wi;
            if (w == null || w.Slot == null || w.Slot.LinesOfSight == null) return;
            Camera cam = Planning.ArenaCamera();
            if (cam == null) return;
            if (arcLabelStyle == null)
            {
                arcLabelStyle = new GUIStyle(GUI.skin.label) { fontSize = 15, fontStyle = FontStyle.Bold, alignment = TextAnchor.MiddleCenter };
                arcShadowStyle = new GUIStyle(arcLabelStyle);
                arcShadowStyle.normal.textColor = new Color(0f, 0f, 0f, 0.8f);
            }

            // Rank the bands this weapon can use by accuracy.
            // (reused arrays: drawn every frame while a weapon is picked)
            string[] bands = ArcBands;
            float rs = WeaponTargeting.RangeScale;
            rs *= w.RangeFactor;
            float[] inner = arcInner, outer = arcOuter, acc = arcAcc;
            inner[0] = 0f; inner[1] = WeaponTargeting.ShortMax * rs; inner[2] = WeaponTargeting.MediumMax * rs;
            outer[0] = WeaponTargeting.ShortMax * rs; outer[1] = WeaponTargeting.MediumMax * rs; outer[2] = WeaponTargeting.LongMax * rs;
            var available = arcAvailable;
            var ranked = arcRanked;
            ranked.Clear();
            for (int b = 0; b < 3; b++)
            {
                acc[b] = 0f;
                available[b] = w.Bands.Contains(bands[b]) && inner[b] < w.MaxRange;
                if (!available[b]) continue;
                acc[b] = 1f - Prop(w.Module, ArcPenalty[b]);
                ranked.Add(b);
            }
            // best accuracy first (at most three entries: a plain insertion sort, no comparison delegate)
            for (int i = 1; i < ranked.Count; i++)
                for (int j = i; j > 0 && acc[ranked[j]] > acc[ranked[j - 1]]; j--) { int t = ranked[j]; ranked[j] = ranked[j - 1]; ranked[j - 1] = t; }
            var label = arcLabel;
            label[0] = label[1] = label[2] = null;
            for (int i = 0; i < ranked.Count; i++)
            {
                int b = ranked[i];
                bool tiedBest = Mathf.Abs(acc[b] - acc[ranked[0]]) < 0.005f;
                bool tiedWorst = Mathf.Abs(acc[b] - acc[ranked[ranked.Count - 1]]) < 0.005f;
                label[b] = ArcLabelText(tiedBest ? 0 : tiedWorst ? 2 : 1, Mathf.RoundToInt(acc[b] * 100f));
            }

            Vector3 pos, facing;
            Planning.PlannedEndPose(selected, out pos, out facing);
            Quaternion rot = Deployment.Active ? Quaternion.LookRotation(facing, Vector3.up) : Planning.PlannedEndRotation(selected);
            foreach (var los in w.Slot.LinesOfSight)
            {
                Vector3 dir = (rot * los.Direction).normalized;
                for (int b = 0; b < 3; b++)
                {
                    if (!available[b]) continue;
                    float r = (inner[b] + Mathf.Min(outer[b], w.MaxRange)) * 0.5f;
                    Vector3 sp = cam.WorldToScreenPoint(pos + dir * r);
                    if (sp.z <= 0f) continue;
                    var rect = new Rect(sp.x - 80f, Screen.height - sp.y - 12f, 160f, 24f);
                    GUI.Label(new Rect(rect.x + 1, rect.y + 1, rect.width, rect.height), label[b], arcShadowStyle);
                    GUI.Label(rect, label[b], arcLabelStyle);
                }
            }
        }

        // ---- texts of the weapons box, made at most every 10 frames (OnGUI runs several times a frame)

        private static readonly GUIContent HoldOn = new GUIContent("||", "Holding fire this phase (click to fire again)");
        private static readonly GUIContent HoldOff = new GUIContent("||", "Do not fire this phase");
        private static readonly GUIContent FillOn = new GUIContent("F", "Firing zone filled (click to clear)");
        private static readonly GUIContent FillOff = new GUIContent("F", "Fill this weapon's firing zone");
        private static readonly GUIContent iconContent = new GUIContent();
        private static readonly string[] PickedSubtitle =
            { "Click an enemy: picked weapon", "Click an enemy: picked weapon, priority 1", "Click an enemy: picked weapon, priority 2", "Click an enemy: picked weapon, priority 3" };

        private struct TimedText { public int Frame; public string Text; }
        private static readonly Dictionary<ulong, TimedText> rowTexts = new Dictionary<ulong, TimedText>();
        private static readonly Dictionary<long, TimedText> priorityTexts = new Dictionary<long, TimedText>();

        private static string CachedRowText(int i, WeaponInfo wi, GalaxyEncounterShip ship)
        {
            TimedText t;
            ulong key = wi.Guid ^ ((ulong)(uint)i << 48);
            if (rowTexts.TryGetValue(key, out t) && Time.frameCount - t.Frame < 10 && Time.frameCount >= t.Frame) return t.Text;
            if (rowTexts.Count > 500) rowTexts.Clear();
            t.Frame = Time.frameCount;
            t.Text = RowText(i, wi, ship);
            rowTexts[key] = t;
            return t.Text;
        }

        private static string PriorityLabel(int p, GalaxyEncounterShip target)
        {
            bool valid = target != null && target.IsValid();
            long key = valid ? ((long)(ulong)target.EncounterShip.EncounterEntityGUID << 2) | (long)p : -p;
            TimedText t;
            if (priorityTexts.TryGetValue(key, out t) && Time.frameCount - t.Frame < 30 && Time.frameCount >= t.Frame) return t.Text;
            if (priorityTexts.Count > 500) priorityTexts.Clear();
            t.Frame = Time.frameCount;
            t.Text = p + ": " + (valid ? ShipNames.Name(target) : "-");
            priorityTexts[key] = t;
            return t.Text;
        }

        private static string RowText(int i, WeaponInfo wi, GalaxyEncounterShip ship)
        {
            if (wi.IsFlak)
                return (i + 1) + ". " + wi.Name + "  [" + wi.Section + "]\n" +
                       "Flak: 360°, 0–" + WeaponTargeting.FlakRange.ToString("0") + "\n" +
                       (WeaponTargeting.HoldFire.Contains(wi.Guid) ? "HOLDING FIRE this phase" : Prop(wi.Module, "DamagePerSecond").ToString("0") + " DPS vs missiles, pods, squadrons");
            Vector3 pos, facing;
            Planning.PlannedEndPose(ship, out pos, out facing);
            int prio;
            var eff = EffectiveTarget(wi, pos, Deployment.Active ? Quaternion.LookRotation(facing, Vector3.up) : Planning.PlannedEndRotation(ship), out prio);
            int wait = WeaponCadence.TurnsLeftForPlanning(wi.Guid, wi.Definition);
            bool needsTarget = eff == null && WeaponCadence.NeedsPriority(wi.Definition) && OwnWeapon(wi);
            string target = WeaponTargeting.HoldFire.Contains(wi.Guid) ? "HOLDING FIRE this phase"
                          : wait > 0 ? "recharging: can fire again in " + wait + (wait == 1 ? " turn" : " turns")
                          : needsTarget ? "needs a priority target in arc and range (no fire at will)"
                          : eff == null ? "fires at: nothing in arc and range"
                          : "fires at: " + TargetLabel(eff) + (prio > 0 ? "  (priority " + prio + ")" : "  (auto)");
            return (i + 1) + ". " + wi.Name + "  [" + wi.Section + "]\n" +
                   "best " + (wi.BestBand ?? "?") + ", reach " + wi.MaxRange.ToString("0") + "\n" + target;
        }

        private static readonly string[] BandNames = { "Short", "Medium", "Long" };

        private static int BandIndex(float distance)
        {
            float rs = WeaponTargeting.RangeScale;
            if (distance <= WeaponTargeting.ShortMax * rs) return 0;
            if (distance <= WeaponTargeting.MediumMax * rs) return 1;
            if (distance <= WeaponTargeting.LongMax * rs) return 2;
            return -1;
        }

        /// <summary>Same checks as the real targeting: range band available, within reach, inside a firing arc.</summary>
        internal static bool CanHit(WeaponInfo w, Vector3 pos, Quaternion rot, Vector3 target)
        {
            Vector3 to = target - pos; // 3D: range and the up/down limit count height
            float d = to.magnitude;
            if (d < 0.01f || d > w.MaxRange) return false;
            int band = BandIndex(d / w.RangeFactor);
            if (band < 0 || !w.Bands.Contains(BandNames[band]) || w.Slot == null || w.Slot.LinesOfSight == null) return false;
            return Arc3D.InArc(w, rot, to);
        }

        /// <summary>
        /// Which enemy automatic targeting would most likely pick from this pose: among ships the weapon can hit,
        /// the best accuracy at that range times the game's size preference (small 1, medium 8, large 16).
        /// A prediction: enemies move during the turn and the game also spreads fire between targets.
        /// </summary>
        internal static GalaxyEncounterShip PredictAutoTarget(WeaponInfo w, Vector3 pos, Quaternion rot)
        {
            GalaxyEncounterShip best = null;
            float bestScore = float.MinValue;
            foreach (var e in EnemyShips())
            {
                if (!CanHit(w, pos, rot, e.Position)) continue;
                float d = Vector3.Distance(e.Position, pos);
                int band = BandIndex(d / w.RangeFactor);
                float accuracy = 1f - Prop(w.Module, BandNames[band] + "RangePenalty");
                int size = Planning.SizeClass(e);
                float sizeWeight = size == 0 ? 1f : size == 1 ? 8f : 16f;
                float score = accuracy * sizeWeight - d * 0.0001f;
                if (score > bestScore) { bestScore = score; best = e; }
            }
            return best;
        }

        private static string Details(WeaponInfo wi)
        {
            var m = wi.Module;
            var sb = new StringBuilder();
            sb.Append(wi.Name).Append("  (").Append(wi.Definition.Type).Append(", section ").Append(wi.Section).Append(")\n");
            sb.Append("Damage ").Append(Prop(m, "Damage").ToString("0.#")).Append(" x ").Append(Prop(m, "ShotsCountPerSalvo").ToString("0"))
              .Append(" shots, every ").Append(Prop(m, "Cooldown").ToString("0.0#")).Append(" s,  crit ")
              .Append((Prop(m, "CriticalHitChance") * 100f).ToString("0")).Append("%\n");
            sb.Append("Range bands (accuracy / DPS):  ");
            string[] bands = { "Short", "Medium", "Long" };
            string[] limits = { "0-" + (WeaponTargeting.ShortMax * WeaponTargeting.RangeScale).ToString("0"),
                                (WeaponTargeting.ShortMax * WeaponTargeting.RangeScale).ToString("0") + "-" + (WeaponTargeting.MediumMax * WeaponTargeting.RangeScale).ToString("0"),
                                (WeaponTargeting.MediumMax * WeaponTargeting.RangeScale).ToString("0") + "-" + (WeaponTargeting.LongMax * WeaponTargeting.RangeScale).ToString("0") };
            for (int b = 0; b < 3; b++)
            {
                bool available = wi.Bands.Contains(bands[b]);
                sb.Append(bands[b]).Append(' ').Append(limits[b]).Append(": ");
                if (!available) sb.Append("-");
                else sb.Append(((1f - Prop(m, bands[b] + "RangePenalty")) * 100f).ToString("0")).Append("% / ")
                       .Append(Prop(m, "DamagePerSecond" + bands[b]).ToString("0.#"));
                sb.Append(b < 2 ? "   " : "\n");
            }
            sb.Append("Penetration: shields ").Append((Prop(m, "ShieldPenetrationFactor") * 100f).ToString("0"))
              .Append("%, hull plating ").Append((Prop(m, "HullPlatingPenetrationFactor") * 100f).ToString("0")).Append("%");
            float speed = Prop(m, "ProjectileSpeed");
            if (speed > 0f) sb.Append(",  projectile speed ").Append(speed.ToString("0"));
            sb.Append('\n');
            float vsS = Prop(m, "DamageAgainstSmallShipsModifier"), vsM = Prop(m, "DamageAgainstMediumShipsModifier"),
                  vsL = Prop(m, "DamageAgainstLargeShipsModifier");
            if (vsS != 0f || vsM != 0f || vsL != 0f)
                sb.Append("Damage vs size: small ").Append(Signed(vsS)).Append(", medium ").Append(Signed(vsM))
                  .Append(", large ").Append(Signed(vsL)).Append('\n');
            float missileHp = Prop(m, "MissileHealth");
            if (missileHp > 0f) sb.Append("Missile health ").Append(missileHp.ToString("0")).Append(" (can be shot down by flak)\n");
            float splash = Prop(m, "SplashFlotillaDamagePercent");
            if (splash > 0f) sb.Append("Splash: ").Append((splash * 100f).ToString("0")).Append("% to the rest of the flotilla\n");
            float bonusOne = Prop(m, "DamageBonusIfOneShip");
            if (bonusOne > 1.001f) sb.Append("Damage x").Append(bonusOne.ToString("0.##")).Append(" against a lone ship\n");
            sb.Append("Firing arc: ");
            if (wi.Slot != null && wi.Slot.LinesOfSight != null)
            {
                for (int i = 0; i < wi.Slot.LinesOfSight.Count; i++)
                {
                    var los = wi.Slot.LinesOfSight[i];
                    float yaw = Mathf.Atan2(los.Direction.x, los.Direction.z) * Mathf.Rad2Deg;
                    float angle = wi.Definition.OverridesLineOfSight
                        ? 2f * Mathf.Acos(Mathf.Clamp(wi.Definition.LineOfSightOverridenCosHalfAngle, -1f, 1f)) * Mathf.Rad2Deg
                        : los.Angle;
                    sb.Append(i > 0 ? ", " : "").Append(angle.ToString("0")).Append("° wide, pointing ").Append(Bearing(yaw));
                }
            }
            string desc = Description(wi);
            if (desc != null) sb.Append("\n").Append(desc);
            return sb.ToString();
        }

        private static string Signed(float v) { return (v >= 0 ? "+" : "") + (v * 100f).ToString("0") + "%"; }

        private static string Bearing(float yaw)
        {
            yaw = Mathf.Repeat(yaw + 360f, 360f);
            if (yaw < 22.5f || yaw >= 337.5f) return "forward";
            if (yaw < 67.5f) return "forward-right";
            if (yaw < 112.5f) return "right";
            if (yaw < 157.5f) return "back-right";
            if (yaw < 202.5f) return "back";
            if (yaw < 247.5f) return "back-left";
            if (yaw < 292.5f) return "left";
            return "forward-left";
        }

        private static string TargetLabel(GalaxyEncounterShip t)
        {
            return ShipNames.Name(t) + " (" + Planning.SizeName(t) + ")";
        }
    }
}
