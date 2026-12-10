using System.Collections.Generic;
using System.Text;
using BepInEx.Configuration;
using HarmonyLib;
using Amplitude;
using UnityEngine;

namespace TacticalCombat
{
    /// <summary>
    /// Phase 2a: client-side planning while the replay is frozen at a phase boundary.
    /// Left-click selects one of your ships, right-click sets its destination inside its movement circle,
    /// right-click-hold-and-drag sets the heading it should end the phase with. Orders are only recorded and
    /// drawn for now; Phase 2b will feed them into the next phase's trajectories.
    /// </summary>
    internal static class Planning
    {
        internal class Order
        {
            public Vector3 Start;
            public Vector3 StartFacing; // flat, normalized
            public Quaternion StartRot;  // full 3D orientation at the start of the turn (pitch included)
            public Vector3 Destination;
            public Vector3 Facing;       // flat, normalized (for the parts that still work in the plane)
            public Quaternion EndRot;    // full 3D orientation at the end of the course
            public float Turn, Pitch, Roll, Speed; // the heading box: degrees right / up / right wing down, distance along the course
            public bool Confirmed;           // only confirmed courses are flown
            // Inertia: velocity (per phase) at the start and at the end of the course; Speed is then the signed thrust
            public Vector3 StartVelocity, EndVelocity;
            public float Lateral;            // Inertia: lateral thrust, + starboard / - port (shares the budget with Speed)
        }

        private static readonly AccessTools.FieldRef<GalaxyEncounter, List<GalaxyEncounterShip>> shipsRef =
            AccessTools.FieldRefAccess<GalaxyEncounter, List<GalaxyEncounterShip>>("ships");
        private static readonly AccessTools.FieldRef<GalaxyEncounterShip, bool> isPlayerRef =
            AccessTools.FieldRefAccess<GalaxyEncounterShip, bool>("isPlayerEmpire");

        internal static readonly Dictionary<GalaxyEncounterShip, Order> Orders = new Dictionary<GalaxyEncounterShip, Order>();
        internal static GalaxyEncounterShip Selected;
        /// <summary>Further own ships selected together with Selected (box selection, Ctrl+click).</summary>
        internal static readonly List<GalaxyEncounterShip> Group = new List<GalaxyEncounterShip>();

        internal static bool IsSelected(GalaxyEncounterShip s) { return s != null && (s == Selected || Group.Contains(s)); }

        /// <summary>Selected first, then the rest of the group.</summary>
        internal static List<GalaxyEncounterShip> SelectionAll() { return SelectionInto(new List<GalaxyEncounterShip>()); }

        private static readonly List<GalaxyEncounterShip> selectionBuffer = new List<GalaxyEncounterShip>(), flakBuffer = new List<GalaxyEncounterShip>();

        /// <summary>The selection into the given list (cleared first); the overlay reuses one list every frame.</summary>
        internal static List<GalaxyEncounterShip> SelectionInto(List<GalaxyEncounterShip> list)
        {
            list.Clear();
            if (Selected != null) list.Add(Selected);
            foreach (var s in Group) if (s != null && s != Selected && !list.Contains(s)) list.Add(s);
            return list;
        }

        internal static void SelectSingle(GalaxyEncounterShip s)
        {
            Selected = s;
            Group.Clear();
            SelectedEnemy = null;
        }

        /// <summary>Ctrl+click: add an own ship to the selection or take it out again.</summary>
        internal static void ToggleInSelection(GalaxyEncounterShip s)
        {
            SelectedEnemy = null;
            if (Selected == null) { Selected = s; return; }
            if (s == Selected)
            {
                if (Group.Count == 0) return;
                Selected = Group[0];
                Group.RemoveAt(0);
                return;
            }
            if (!Group.Remove(s)) Group.Add(s);
        }

        private static readonly string[] SizeNames = { "small", "medium", "large", "huge" };
        private static readonly ConfigEntry<float>[] baseRange = new ConfigEntry<float>[4];
        private static readonly ConfigEntry<float>[] maxTurn = new ConfigEntry<float>[4];
        private static ConfigEntry<float> speedRangeMultiplier;
        private static ConfigEntry<float> slowShare, fullShare, slowBonus, halfBonus, turnReduction;

        private static int planningPhase = -1;
        private static bool boxPending, boxDragging;
        private static Vector3 boxStart;

        /// <summary>Height of the battle grid (the plane the fleets arrived on): the vertical lines end there.</summary>
        internal static float GridY;
        private static bool gridSet;

        internal static void Init(ConfigFile config)
        {
            float[] defaultRange = { 100f, 80f, 60f, 40f };
            float[] defaultTurn = { 40f, 30f, 20f, 10f };
            for (int i = 0; i < 4; i++)
            {
                string size = char.ToUpper(SizeNames[i][0]) + SizeNames[i].Substring(1);
                baseRange[i] = config.Bind("Movement", "BaseRange" + size, defaultRange[i],
                    "Base distance a " + SizeNames[i] + " ship may move per phase (before the speed bonus).");
                maxTurn[i] = config.Bind("Movement", "MaxTurnDegrees" + size, defaultTurn[i],
                    "How far a " + SizeNames[i] + " ship may steer off its heading per phase: the movement arc is +/- this, " +
                    "and its end facing may differ from its start facing by at most this.");
            }
            speedRangeMultiplier = config.Bind("Movement", "SpeedRangeMultiplier", 3f,
                "Extra movement range per point of the ship's speed (MaximumMovement, engines included).");
            TacticalMotion.DriftMotion = config.Bind("Movement", "DriftMotion", true,
                "true: ships drift in a straight line at constant speed while the prow turns linearly to the ordered heading. " +
                "false: ships fly a curved path along their heading with acceleration and braking.").Value;
            slowShare = config.Bind("Movement", "SlowAheadShare", 0.25f, "Speed Ahead: up to this share of the move range is Slow Ahead.");
            fullShare = config.Bind("Movement", "FullAheadShare", 0.75f, "Speed Ahead: from this share of the move range on is Full Ahead (between: Half Ahead).");
            slowBonus = config.Bind("Movement", "SlowAheadTurnBonus", 15f, "Extra turn and pitch limit (degrees) at Slow Ahead.");
            halfBonus = config.Bind("Movement", "HalfAheadTurnBonus", 5f, "Extra turn and pitch limit (degrees) at Half Ahead.");
            turnReduction = config.Bind("Movement", "TurnLimitReduction", 10f,
                "Taken off every MaxTurnDegrees value (turn, pitch and tilt share the limit), before auras, modules and the speed-band bonus.");
            Inertia.Init(config);
            Camera.onPostRender += OnPostRenderCallback;
        }

        /// <summary>True while the replay is frozen at a phase boundary and waiting for the player's orders.</summary>
        internal static bool IsActive
        {
            get
            {
                return TurnGate.Enabled && ClientReplay.Active != null && TurnGate.Held != null && ClientReplay.IsClamped;
            }
        }

        // ------------------------------------------------------------------ ships and ranges

        /// <summary>
        /// The player's ships in this battle. Built once per frame into a reused list (it is walked many times a
        /// frame; an iterator made new garbage on every walk). Do not keep or change the list.
        /// </summary>
        internal static List<GalaxyEncounterShip> OwnShips()
        {
            Side(true);
            return ownBuffer;
        }

        private static readonly List<GalaxyEncounterShip> ownBuffer = new List<GalaxyEncounterShip>(), enemyBuffer = new List<GalaxyEncounterShip>();
        private static int sidesFrame = -1;
        private static GalaxyEncounter sidesFor;

        internal static List<GalaxyEncounterShip> Side(bool player)
        {
            var ge = ClientReplay.Active;
            if (Time.frameCount != sidesFrame || ge != sidesFor)
            {
                sidesFrame = Time.frameCount;
                sidesFor = ge;
                ownBuffer.Clear();
                enemyBuffer.Clear();
                var ships = ge != null ? shipsRef(ge) : null;
                if (ships != null)
                    for (int i = 0; i < ships.Count; i++)
                    {
                        var s = ships[i];
                        if (s == null || !s.IsValid()) continue;
                        if (isPlayerRef(s)) ownBuffer.Add(s); else enemyBuffer.Add(s);
                    }
            }
            return player ? ownBuffer : enemyBuffer;
        }

        /// <summary>0 small, 1 medium, 2 large, 3 huge.</summary>
        internal static int SizeClass(GalaxyEncounterShip ship)
        {
            var tags = ship.EncounterShip.Ship.SimulationObject.Tags;
            if (tags.Contains(TagNames.ShipSizeHuge) || tags.Contains(TagNames.ShipSizeJuggernaut)) return 3;
            if (tags.Contains(TagNames.ShipSizeLarge)) return 2;
            if (tags.Contains(TagNames.ShipSizeMedium)) return 1;
            return 0;
        }

        internal static string SizeName(GalaxyEncounterShip ship) { return SizeNames[SizeClass(ship)]; }

        internal static float MaxTurn(GalaxyEncounterShip ship)
        {
            float baseTurn = Mathf.Max(0f, maxTurn[SizeClass(ship)].Value - turnReduction.Value);
            return Mathf.Clamp(baseTurn * (1f + EscortAuras.Bonus(ship, "TurnAngle")) + ShipMods.TurnDegrees(ship) + Officers.Value(GameShipOf(ship), Officers.Kind.DynamicPositioning) +
                               HonorificEffects.Of(GameShipOf(ship), HonorificEffects.Fx.TurnDeg), 0f, 180f);
        }

        private static readonly StaticString MaximumMovementProperty = "MaximumMovement";

        internal static float MovementPoints(GalaxyEncounterShip ship)
        {
            return ship.EncounterShip.Ship.GetPropertyValue(MaximumMovementProperty);
        }

        internal static float Range(GalaxyEncounterShip ship)
        {
            return Mathf.Max(0f, baseRange[SizeClass(ship)].Value + Mathf.Max(0f, MovementPoints(ship)) * speedRangeMultiplier.Value) *
                   (1f + EscortAuras.Bonus(ship, "MoveRange") + ShipMods.MoveBonus(ship) + Officers.Pct(GameShipOf(ship), Officers.Kind.Propulsion) +
                    HonorificEffects.Of(GameShipOf(ship), HonorificEffects.Fx.CombatMove));
        }

        private static Ship GameShipOf(GalaxyEncounterShip s)
        {
            try { return s != null && s.EncounterShip != null ? s.EncounterShip.Ship : null; } catch { return null; }
        }

        // ------------------------------------------------------------------ 3D course (heading box)

        /// <summary>Speed Ahead band of a distance: 0 Slow, 1 Half, 2 Full.</summary>
        internal static int SpeedBand(GalaxyEncounterShip ship, float speed)
        {
            float r = Mathf.Max(0.01f, Range(ship)), f = speed / r;
            return f <= slowShare.Value + 1e-4f ? 0 : f < fullShare.Value - 1e-4f ? 1 : 2;
        }

        internal static float SlowShare { get { return slowShare.Value; } }
        internal static float SlowBonus { get { return slowBonus.Value; } }
        internal static float HalfBonus { get { return halfBonus.Value; } }
        internal static float FullShare { get { return fullShare.Value; } }

        /// <summary>Turn and pitch limit for a course of the given length: the ship's turn limit plus the speed-band bonus.</summary>
        internal static float CourseLimit(GalaxyEncounterShip ship, float speed)
        {
            if (Inertia.On) return Inertia.CourseLimit(ship, speed, Inertia.Moving(ship));
            int band = SpeedBand(ship, speed);
            float bonus = band == 0 ? slowBonus.Value : band == 1 ? halfBonus.Value : 0f;
            return Mathf.Clamp(MaxTurn(ship) + bonus, 0f, 180f);
        }

        /// <summary>
        /// End of a course: the ship turns 'turn' degrees (right +) and 'pitch' degrees (up +) relative to its own
        /// orientation and travels 'dist' along a smooth curve, ending pointed along the new course.
        /// </summary>
        internal static void CourseEnd(Vector3 start, Quaternion rot, float turn, float pitch, float dist, out Vector3 end, out Quaternion endRot)
        {
            CourseEnd(start, rot, turn, pitch, 0f, dist, out end, out endRot);
        }

        /// <summary>As above, and the ship tilts 'roll' degrees about its new course (right wing down +); tilt does not change the path.</summary>
        internal static void CourseEnd(Vector3 start, Quaternion rot, float turn, float pitch, float roll, float dist, out Vector3 end, out Quaternion endRot)
        {
            endRot = rot * Quaternion.AngleAxis(turn, Vector3.up) * Quaternion.AngleAxis(-pitch, Vector3.right);
            Vector3 f0 = rot * Vector3.forward, f1 = endRot * Vector3.forward;
            float theta = Vector3.Angle(f0, f1) * Mathf.Deg2Rad;
            // circular arc of length 'dist' from f0 to f1: the chord runs along the bisector
            float chord = theta < 1e-3f ? dist : dist * Mathf.Sin(theta * 0.5f) / (theta * 0.5f);
            Vector3 dir = f0 + f1;
            dir = dir.sqrMagnitude > 1e-6f ? dir.normalized : f1;
            end = start + dir * chord;
            if (Mathf.Abs(roll) > 0.01f) endRot = endRot * Quaternion.AngleAxis(-roll, Vector3.forward);
        }

        /// <summary>Pitch of an orientation in degrees (nose up +).</summary>
        internal static float PitchOf(Quaternion q)
        {
            Vector3 f = q * Vector3.forward;
            return Mathf.Asin(Mathf.Clamp(f.y, -1f, 1f)) * Mathf.Rad2Deg;
        }

        /// <summary>Sets the draft course of one ship from the heading box (clamped to its limits); it must be confirmed again.</summary>
        internal static void SetCourse(GalaxyEncounterShip ship, float turn, float pitch, float speed)
        {
            Order o0;
            SetCourse(ship, turn, pitch, Orders.TryGetValue(ship, out o0) ? o0.Roll : 0f, speed);
        }

        internal static void SetCourse(GalaxyEncounterShip ship, float turn, float pitch, float roll, float speed)
        {
            Order o0;
            SetCourse(ship, turn, pitch, roll, speed, Orders.TryGetValue(ship, out o0) ? o0.Lateral : 0f);
        }

        internal static void SetCourse(GalaxyEncounterShip ship, float turn, float pitch, float roll, float speed, float lateral)
        {
            var o = GetOrCreateOrder(ship);
            if (Inertia.On)
            {
                // signed thrust: Retro down to -RetroShare x R; lateral within its limit; both inside one budget
                Inertia.ClampThrust(ship, ref speed, ref lateral);
                o.Speed = speed;
                o.Lateral = lateral;
                float il = CourseLimit(ship, o.Speed);
                o.Turn = Mathf.Clamp(turn, -il, il);
                o.Pitch = Mathf.Clamp(pitch, -il, il);
                o.Roll = Mathf.Clamp(roll, -il, il);
                Vector3 ie, iv;
                Quaternion ir;
                Inertia.CourseEnd(o.Start, o.StartRot, o.StartVelocity, o.Turn, o.Pitch, o.Roll, o.Speed, o.Lateral, Inertia.Cap(ship), out ie, out ir, out iv);
                o.Destination = ie;
                o.EndRot = ir;
                o.EndVelocity = iv;
                o.Facing = Flat(ir * Vector3.forward);
                o.Confirmed = false;
                return;
            }
            o.Speed = Mathf.Clamp(speed, 0f, Range(ship));
            float lim = CourseLimit(ship, o.Speed);
            o.Turn = Mathf.Clamp(turn, -lim, lim);
            o.Pitch = Mathf.Clamp(pitch, -lim, lim);
            o.Roll = Mathf.Clamp(roll, -lim, lim);
            Vector3 end;
            Quaternion endRot;
            CourseEnd(o.Start, o.StartRot, o.Turn, o.Pitch, o.Roll, o.Speed, out end, out endRot);
            o.Destination = o.Speed < TacticalMotion.InPlaceDistance ? o.Start : end;
            o.EndRot = endRot;
            o.Facing = Flat(endRot * Vector3.forward);
            o.Confirmed = false;
        }

        /// <summary>Confirm Heading: the draft becomes the ship's order, unless it ends inside another ship's envelope.</summary>
        internal static string ConfirmCourse(GalaxyEncounterShip ship)
        {
            Order o;
            if (!Orders.TryGetValue(ship, out o)) o = GetOrCreateOrder(ship);
            GalaxyEncounterShip blocker;
            if (Inertia.On)
            {
                // Collisions (Inertia.md): own ships keep the ban; pure drift is always allowed (a ship always has a
                // legal order); against enemies (only their current positions are known) it is a warning.
                bool drift = Mathf.Abs(o.Speed) < 0.01f && Mathf.Abs(o.Lateral) < 0.01f && Mathf.Abs(o.Turn) < 0.01f && Mathf.Abs(o.Pitch) < 0.01f && Mathf.Abs(o.Roll) < 0.01f;
                if (!drift)
                {
                    var all = EnvelopeObstacles(ship);
                    var own = new List<Spacing.Obstacle>();
                    var enemies = new List<Spacing.Obstacle>();
                    foreach (var ob in all) (isPlayerRef(ob.Ship) ? own : enemies).Add(ob);
                    if (!Spacing.IsClear(ship, o.Destination, own, out blocker))
                        return "Too close to one of your ships at the end of that course (drifting without thrust is always allowed)";
                    if (!Spacing.IsClear(ship, o.Destination, enemies, out blocker))
                        WeaponPlanning.Feedback("Warning: that course ends inside an enemy ship's envelope (where it is now): a collision is likely");
                }
                o.Confirmed = true;
                return null;
            }
            if ((o.Destination - o.Start).sqrMagnitude > 0.01f && !Spacing.IsClear(ship, o.Destination, EnvelopeObstacles(ship), out blocker))
                return "Too close to another ship at the end of that course";
            o.Confirmed = true;
            return null;
        }

        /// <summary>The full 3D orientation a ship will have at the end of this turn under the current plan.</summary>
        internal static Quaternion PlannedEndRotation(GalaxyEncounterShip s)
        {
            ulong capitalGuid;
            if (Squads.IsEscort(s, out capitalGuid))
            {
                var cap = WeaponPlanning.ShipByGuid(capitalGuid);
                if (cap != null) return PlannedEndRotation(cap);
            }
            Order o;
            if (Orders.TryGetValue(s, out o)) return o.EndRot;
            return s.Rotation;
        }


        internal static float Yaw(Vector3 v) { return Mathf.Atan2(v.x, v.z) * Mathf.Rad2Deg; }

        internal static Vector3 FromYaw(float yaw) { return Quaternion.Euler(0f, yaw, 0f) * Vector3.forward; }

        /// <summary>Clamps a direction to within +/- limit degrees of the reference direction.</summary>
        private static Vector3 ClampDirection(Vector3 reference, Vector3 dir, float limit, out float excess)
        {
            float refYaw = Yaw(reference);
            float delta = Mathf.DeltaAngle(refYaw, Yaw(dir));
            float clamped = Mathf.Clamp(delta, -limit, limit);
            excess = Mathf.Abs(delta - clamped);
            return FromYaw(refYaw + clamped);
        }

        private static Vector3 Flat(Vector3 v)
        {
            v.y = 0f;
            return v.sqrMagnitude > 1e-6f ? v.normalized : Vector3.forward;
        }

        internal static Vector3 Forward(GalaxyEncounterShip ship)
        {
            return Flat(ship.Rotation * Vector3.forward);
        }

        // ------------------------------------------------------------------ picking

        internal static Camera ArenaCamera()
        {
            var ge = ClientReplay.Active;
            if (ge == null || ge.GalaxyEncounterArena == null) return null;
            var cams = ge.GalaxyEncounterArena.ArenaCameras;
            if (cams == null || cams.Length == 0) return null;
            return cams[0];
        }

        /// <summary>The camera drawn last among the arena cameras, so lines end up on top.</summary>
        private static Camera OverlayCamera()
        {
            var ge = ClientReplay.Active;
            if (ge == null || ge.GalaxyEncounterArena == null) return null;
            var cams = ge.GalaxyEncounterArena.ArenaCameras;
            if (cams == null || cams.Length == 0) return null;
            Camera best = null;
            for (int i = 0; i < cams.Length; i++)
            {
                if (cams[i] == null || !cams[i].isActiveAndEnabled) continue;
                if (best == null || cams[i].depth > best.depth) best = cams[i];
            }
            return best ?? cams[0];
        }

        /// <summary>Own ship under the mouse (see PickScore).</summary>
        internal static GalaxyEncounterShip PickOwnShip(Vector3 mouse)
        {
            Camera cam = ArenaCamera();
            if (cam == null) return null;
            GalaxyEncounterShip best = null;
            float bestScore = 1f;
            foreach (var s in OwnShips())
            {
                float score = PickScore(cam, s.Position, SizeClass(s), mouse);
                if (score < bestScore) { bestScore = score; best = s; }
            }
            return best;
        }

        // rough half length of a hull in world units, by size class (the model, not the spacing envelope)
        private static readonly float[] PickWorldRadius = { 12f, 24f, 40f, 55f };

        /// <summary>
        /// How well the mouse hits a ship: distance on screen over the ship's pick radius (below 1 is a hit, smaller is
        /// better). The radius is the hull's size as drawn at the current zoom, at least 40 pixels, so a carrier is
        /// picked anywhere over its model and not only near its centre.
        /// </summary>
        internal static float PickScore(Camera cam, Vector3 pos, int sizeClass, Vector3 mouse)
        {
            Vector3 sp = cam.WorldToScreenPoint(pos);
            if (sp.z <= 0f) return float.MaxValue;
            Vector3 edge = cam.WorldToScreenPoint(pos + cam.transform.right * PickWorldRadius[Mathf.Clamp(sizeClass, 0, 3)]);
            float radius = Mathf.Max(40f * Mathf.Max(1f, Screen.height / 1080f), Vector2.Distance(new Vector2(sp.x, sp.y), new Vector2(edge.x, edge.y)));
            return Vector2.Distance(new Vector2(sp.x, sp.y), new Vector2(mouse.x, mouse.y)) / radius;
        }

        private static bool MouseOnPlane(float y, out Vector3 point)
        {
            point = Vector3.zero;
            Camera cam = ArenaCamera();
            if (cam == null) return false;
            Ray ray = cam.ScreenPointToRay(UnityEngine.Input.mousePosition);
            var plane = new Plane(Vector3.up, new Vector3(0f, y, 0f));
            float enter;
            if (!plane.Raycast(ray, out enter)) return false;
            point = ray.GetPoint(enter);
            return true;
        }

        // ------------------------------------------------------------------ per-frame logic (called from Plugin.Update)

        private static GalaxyEncounter planningEncounter;

        /// <summary>Enemy ship being inspected (stats panel, its firing arcs).</summary>
        internal static GalaxyEncounterShip SelectedEnemy;
        /// <summary>Ship (either side) under the mouse this frame.</summary>
        internal static GalaxyEncounterShip Hovered;
        private static bool freeCameraPending;

        internal static bool IsOwn(GalaxyEncounterShip s) { return s != null && isPlayerRef(s); }

        /// <summary>Left-click selection while a phase replays (no orders, just the stats panel).</summary>
        private static void ReplaySelection()
        {
            MouseGate.Poll();
            if (!UnityEngine.Input.GetMouseButtonDown(0) || WeaponPlanning.MouseOverPanel()) return;
            if (MouseGate.CoveredByGameGui()) return;
            var ship = PickAnyShip(UnityEngine.Input.mousePosition);
            if (ship == null) { Selected = null; SelectedEnemy = null; return; }
            if (IsOwn(ship)) { Selected = ship; SelectedEnemy = null; }
            else { SelectedEnemy = ship; Selected = null; }
        }

        internal static GalaxyEncounterShip PickAnyShip(Vector3 mouse)
        {
            var own = PickOwnShip(mouse);
            return own ?? WeaponPlanning.PickEnemyShip(mouse);
        }

        /// <summary>
        /// Replay of the finished battle (BattleReplay): the display state starts over, the battle's data (ship courses,
        /// squadron launches, weapon and escort state) stays for the replay to show.
        /// </summary>
        internal static void ResetForReplay()
        {
            ShipPanel.Clear();
            BattleUi.Clear();
            GunVisuals.Clear();
            UnitCards.Clear();
            MottoBanner.Clear();
            SquadronUi.Clear();
            GameTooltip.ClearCache();
            SquadronUnitsVisual.Clear(); SquadronAttackVisual.Clear(); BattleEventGuard.Clear();
            PlanGhosts.Clear();
            freeCameraPending = true;
            Selected = null;
            SelectedEnemy = null;
            Group.Clear();
        }

        /// <summary>Battles start in the free camera (once the 3D battle is running).</summary>
        private static void ApplyStartCamera()
        {
            var ge = ClientReplay.Active;
            if (!freeCameraPending || ge == null || ge.State != GalaxyEncounter.GalaxyEncounterState.Running) return;
            freeCameraPending = false;
            try
            {
                ge.CameraModeCurrent = GalaxyEncounter.CameraMode.Free;
                Plugin.Log.LogInfo(Phase0Logging.Stamp() + " CAMERA start in free camera");
            }
            catch (System.Exception e) { Plugin.Log.LogWarning("Start camera: " + e.Message); }
        }

        internal static void Update()
        {
            ApplyStartCamera();
            if (ClientReplay.Active != null && ClientReplay.Active != planningEncounter)
            {
                planningEncounter = ClientReplay.Active;
                planningPhase = -1;
                gridSet = false;
                TacticalMotion.Clear();
                WeaponPlanning.Clear();
                Squads.Clear();
                PlanGhosts.Clear();
                ShipPanel.Clear();
                BattleUi.Clear();
                GunVisuals.Clear();
                UnitCards.Clear();
                MissilePaths.Clear();
                MottoBanner.Clear();
                SquadronUi.Clear();
                EscortAuras.ClearBattle();
                Emp.ClearBattle();
                RepairBots.ClearBattle();
                EnemyEscorts.Clear();
                EnemyPacks.Clear();
                ShipMods.Clear();
                GameTooltip.ClearCache();
                SquadronUnitsVisual.Clear(); SquadronAttackVisual.Clear(); BattleEventGuard.Clear();
                freeCameraPending = true;
                Selected = null;
                SelectedEnemy = null;
                Group.Clear();
            }
            BattleUi.Update();
            BattleUi.UpdateCardRings();
            GunVisuals.Update();
            UnitCards.Update();
            PlanGhosts.Update();
            if (ClientReplay.Active != null) SquadronUi.Register();
            Stealth.ClientUpdate(); // hidden enemy ships stay unseen, own cloaked ships shimmer
            if (Deployment.Active) { ApplyStartCamera(); Deployment.Update(); return; }
            Group.RemoveAll(g => g == null || !g.IsValid() || g == Selected);
            if (Selected != null && !Selected.IsValid()) Selected = null;
            if (Selected == null && Group.Count > 0) { Selected = Group[0]; Group.RemoveAt(0); }
            if (SelectedEnemy != null && !SelectedEnemy.IsValid()) SelectedEnemy = null;
            if (!IsActive)
            {
                boxPending = boxDragging = false;
                // While the phase replays: ships can still be selected to look at their stats.
                if (ClientReplay.Active != null) ReplaySelection();
                return;
            }

            if (TurnGate.HeldPhase != planningPhase)
            {
                planningPhase = TurnGate.HeldPhase;
                Orders.Clear();
                WeaponTargeting.HoldFire.Clear(); // hold fire lasts one phase
                if (!gridSet) SetGrid();
                LogShipPositions();
            }

            MouseGate.Poll();

            // Tab cycles through own ships (handy when they overlap on screen). Not while typing a ship name.
            bool typing = ShipPanel.IsRenaming;
            if (!typing && UnityEngine.Input.GetKeyDown(KeyCode.Tab)) CycleSelection();
            if (!typing && UnityEngine.Input.GetKeyDown(KeyCode.Escape) && SquadronUi.Selected == null) { Selected = null; SelectedEnemy = null; Group.Clear(); }
            if (!typing && UnityEngine.Input.GetKeyDown(KeyCode.Backspace) && Selected != null) foreach (var s in SelectionAll()) Orders.Remove(s);

            bool overPanel = WeaponPlanning.MouseOverPanel();
            if (SquadronUi.HandleInput(overPanel)) { Hovered = null; return; }
            UpdateBoxSelection(overPanel);
            if (UnityEngine.Input.GetMouseButtonDown(0) && MouseGate.Owns(0) && !overPanel)
            {
                bool shift = UnityEngine.Input.GetKey(KeyCode.LeftShift) || UnityEngine.Input.GetKey(KeyCode.RightShift);
                bool ctrl = UnityEngine.Input.GetKey(KeyCode.LeftControl) || UnityEngine.Input.GetKey(KeyCode.RightControl);
                var own = PickOwnShip(UnityEngine.Input.mousePosition);
                if (own != null && shift && Selected != null && own != Selected)
                {
                    string msg = Squads.ShiftClick(Selected, own);
                    if (msg != null) WeaponPlanning.Feedback(msg);
                }
                else if (own != null && ctrl) ToggleInSelection(own);
                else if (own != null) SelectSingle(own);
                else
                {
                    var enemy = WeaponPlanning.PickEnemyShip(UnityEngine.Input.mousePosition);
                    if (enemy != null && Selected != null && Group.Count > 0)
                        WeaponPlanning.AssignGroup(SelectionAll(), enemy, ctrl);
                    else if (enemy != null && Selected != null)
                    {
                        if (ctrl) WeaponPlanning.AssignSquad(Selected, enemy);
                        else WeaponPlanning.Assign(Selected, enemy);
                    }
                    else if (enemy != null)
                    {
                        SelectedEnemy = enemy; // no own ship selected: inspect the enemy
                    }
                }
            }
            else if (UnityEngine.Input.GetMouseButtonDown(0) && !overPanel && (Selected != null || SelectedEnemy != null))
            {
                // Click on empty space: deselect, so right-drag goes back to rotating the camera.
                // Clicks on the game's GUI leave the selection alone.
                bool shiftHeld = UnityEngine.Input.GetKey(KeyCode.LeftShift) || UnityEngine.Input.GetKey(KeyCode.RightShift);
                if (!MouseGate.CoveredByGameGui() && !shiftHeld)
                {
                    Selected = null;
                    SelectedEnemy = null;
                    Group.Clear();
                    Plugin.Log.LogInfo(Phase0Logging.Stamp() + " PLAN deselected (click on empty space)");
                }
            }
            if (SelectedEnemy != null && !SelectedEnemy.IsValid()) SelectedEnemy = null;
            Hovered = overPanel || MouseGate.CoveredByGameGui() ? null : PickAnyShip(UnityEngine.Input.mousePosition);

            if (Selected == null || SquadronUi.Selected != null) return;

        }

        private static void CycleSelection()
        {
            var list = new List<GalaxyEncounterShip>(OwnShips());
            if (list.Count == 0) { Selected = null; return; }
            int i = Selected == null ? -1 : list.IndexOf(Selected);
            Selected = list[(i + 1) % list.Count];
        }

        internal static Order GetOrCreateOrder(GalaxyEncounterShip ship)
        {
            Order o;
            if (!Orders.TryGetValue(ship, out o))
            {
                o = new Order
                {
                    Start = ship.Position, StartFacing = Forward(ship), StartRot = ship.Rotation,
                    Destination = ship.Position, Facing = Forward(ship), EndRot = ship.Rotation,
                };
                if (Inertia.On)
                {
                    // true start pose (no visual roll); no thrust yet: the course is the drift
                    Inertia.StartPose(ship, out o.Start, out o.StartRot);
                    o.StartFacing = o.Facing = Flat(o.StartRot * Vector3.forward);
                    o.EndRot = o.StartRot;
                    o.StartVelocity = o.EndVelocity = Inertia.Velocity(ship);
                    o.Destination = o.Start + o.StartVelocity;
                }
                Orders[ship] = o;
            }
            return o;
        }

        private static void SetGrid()
        {
            float sum = 0f;
            int n = 0;
            foreach (var s in OwnShips()) { sum += s.Position.y; n++; }
            foreach (var e in WeaponPlanning.AllEnemyShips()) { sum += e.Position.y; n++; }
            if (n == 0) return;
            GridY = sum / n;
            gridSet = true;
        }

        /// <summary>Other ships' end-of-turn positions as far as the player knows them: own ships' plans, enemies now.</summary>
        private static readonly List<Spacing.Obstacle> obstacleBuffer = new List<Spacing.Obstacle>();

        /// <summary>Every other ship's planned end position (a reused list: use it right away, do not keep it).</summary>
        internal static List<Spacing.Obstacle> EnvelopeObstacles(GalaxyEncounterShip except)
        {
            var list = obstacleBuffer;
            list.Clear();
            foreach (var s in OwnShips())
            {
                if (s == except) continue;
                Vector3 p, f;
                PlannedEndPose(s, out p, out f);
                list.Add(new Spacing.Obstacle { Ship = s, Position = p });
            }
            foreach (var e in WeaponPlanning.EnemyShips())
                list.Add(new Spacing.Obstacle { Ship = e, Position = e.Position });
            return list;
        }

        /// <summary>Called by the turn gate right before a phase is released.</summary>
        internal static void OnRelease(ServerEncounter held, int phase)
        {
            if (ClientReplay.Active != null && ClientReplay.IsClamped)
                CommitOrders(held, phase);
            var sb = new StringBuilder();
            sb.Append(Phase0Logging.Stamp()).Append(" ORDERS for battle phase ").Append(phase).Append(": ").Append(Orders.Count).AppendLine(" ship(s)");
            foreach (var kv in Orders)
            {
                var s = kv.Key;
                var o = kv.Value;
                sb.Append("  ship ").Append(s.EncounterShip.ShipGUID)
                  .Append(o.Confirmed ? " confirmed" : " NOT confirmed (holds)")
                  .Append(" turn ").Append(o.Turn.ToString("0")).Append(" pitch ").Append(o.Pitch.ToString("0")).Append(" tilt ").Append(o.Roll.ToString("0"))
                  .Append(" speed ").Append(o.Speed.ToString("0")).Append("/").Append(Range(s).ToString("0"))
                  .Append(Inertia.On && Mathf.Abs(o.Lateral) >= 0.5f ? " lateral " + o.Lateral.ToString("0") : "")
                  .Append(" from ").Append(o.Start.ToString("F1"))
                  .Append(" to ").Append(o.Destination.ToString("F1")).AppendLine();
            }
            Plugin.Log.LogInfo(sb.ToString().TrimEnd());
            var wsb = new StringBuilder();
            wsb.Append(Phase0Logging.Stamp()).Append(" TARGETS for battle phase ").Append(phase).Append(": ")
               .Append(WeaponTargeting.Designations.Count).Append(" designated weapon(s)");
            foreach (var kv in WeaponTargeting.Designations)
                wsb.Append("\n  weapon ").Append(kv.Key).Append(" -> ship ").Append(kv.Value);
            Plugin.Log.LogInfo(wsb.ToString());
            Orders.Clear();
        }

        /// <summary>
        /// Turns this phase's orders into motion segments. Every own ship comes under tactical control at its
        /// first release; ships without an order hold position and keep their facing.
        /// </summary>
        private static void CommitOrders(ServerEncounter held, int phase)
        {
            double[] durations = null;
            if (held != null && held.EncounterController != null && held.EncounterController.Simulation != null)
                durations = held.EncounterController.Simulation.PhasesDuration;
            if (durations == null || phase < 0 || phase >= durations.Length)
            {
                Plugin.Log.LogError("Planning: no phase durations, orders for phase " + phase + " not applied");
                return;
            }
            double t0 = 0.0;
            for (int i = 0; i < phase; i++) t0 += durations[i];
            double t1 = t0 + durations[phase];

            var sb = new StringBuilder();
            sb.Append(Phase0Logging.Stamp()).Append(" MOTION phase ").Append(phase).Append(" window ")
              .Append(t0.ToString("F2")).Append("..").Append(t1.ToString("F2"))
              .Append(" (client clock ").Append(ClientReplay.Active.CurrentTime.ToString("F2")).AppendLine(")");
            Squads.Prune();
            EnemyEscorts.PairOnce();
            EnemyPacks.FormOnce(); // after the escorts: escorts are never taken into packs
            Emp.CommitPhase = phase;
            try
            {
            foreach (var s in OwnShips())
            {
                ulong capitalGuid;
                if (Squads.IsEscort(s, out capitalGuid)) continue; // escorts follow their capital, added below
                Order o;
                if (Inertia.On)
                {
                    // no confirmed course: no thrust, no turn, the ship drifts on
                    bool go = Orders.TryGetValue(s, out o) && o.Confirmed;
                    sb.Append("  ship ").Append(s.EncounterShip.ShipGUID).Append(go ? " course" : " drifts").AppendLine();
                    Vector3 ip;
                    Quaternion ir;
                    Inertia.StartPose(s, out ip, out ir);
                    Inertia.Commit(s, t0, t1, go ? o.Start : ip, go ? o.StartRot : ir,
                                   go ? o.Turn : 0f, go ? o.Pitch : 0f, go ? o.Roll : 0f, go ? o.Speed : 0f, go ? o.Lateral : 0f, sb);
                    continue;
                }
                Vector3 start = s.Position;
                Quaternion startRot = s.Rotation;
                Vector3 dest = start;
                Quaternion endRot = startRot; // no confirmed course: hold, keeping the current orientation (pitch too)
                if (Orders.TryGetValue(s, out o) && o.Confirmed) { start = o.Start; startRot = o.StartRot; dest = o.Destination; endRot = o.EndRot; }
                var seg = TacticalMotion.AddCourseSegment(s.EncounterShip.EncounterEntityGUID, t0, t1, start, startRot, dest, endRot);
                sb.Append("  ship ").Append(s.EncounterShip.ShipGUID)
                  .Append(seg.InPlace ? " hold" : " course len=" + seg.Length.ToString("F1"))
                  .Append(" to ").Append(dest.ToString("F1"))
                  .Append(" yaw ").Append(endRot.eulerAngles.y.ToString("F0")).Append(" pitch ").Append(PitchOf(endRot).ToString("F0")).AppendLine();
            }
            Squads.CommitEscorts(t0, t1, sb);
            EnemyAI.PlanTurn(t0, t1, sb);
            Collisions.Resolve(t0, t1, sb); // Inertia only: every path of the turn is known now
            }
            finally { Emp.CommitPhase = -1; }
            Plugin.Log.LogInfo(sb.ToString().TrimEnd());
        }

        internal static bool InScanView()
        {
            try { return Gui.GuiGameWindowServiceAvailable && Gui.GuiGameWindowService.IsInScanView; }
            catch { return false; }
        }

        /// <summary>Where a ship will be at the end of this turn under the current plan (escorts: their slot).</summary>
        internal static void PlannedEndPose(GalaxyEncounterShip s, out Vector3 pos, out Vector3 facing)
        {
            ulong capitalGuid;
            if (Squads.IsEscort(s, out capitalGuid))
            {
                var cap = WeaponPlanning.ShipByGuid(capitalGuid);
                var sq = cap != null ? Squads.SquadOf(cap) : null;
                if (cap != null && sq != null)
                {
                    Vector3 cp, cf;
                    PlannedEndPose(cap, out cp, out cf);
                    int index = sq.Escorts.IndexOf(s.EncounterShip.EncounterEntityGUID);
                    pos = cp + PlannedEndRotation(cap) * Squads.SlotOffset(sq, Mathf.Max(0, index));
                    facing = cf;
                    return;
                }
            }
            Order o;
            if (Orders.TryGetValue(s, out o)) { pos = o.Destination; facing = o.Facing; }
            else { pos = Inertia.On ? s.Position + Inertia.Velocity(s) : s.Position; facing = Forward(s); }
        }

        private static void LogShipPositions()
        {
            var sb = new StringBuilder();
            sb.Append(Phase0Logging.Stamp()).Append(" PLAN client ship positions at hold before phase ").Append(planningPhase)
              .Append(" t=").Append(ClientReplay.Active.CurrentTime.ToString("F2")).AppendLine();
            foreach (var s in OwnShips())
            {
                sb.Append("  ship ").Append(s.EncounterShip.ShipGUID).Append(' ').Append(SizeName(s))
                  .Append(" pos=").Append(s.Position.ToString("F1"))
                  .Append(" yaw=").Append(s.Rotation.eulerAngles.y.ToString("F0"))
                  .Append(" speed=").Append(MovementPoints(s).ToString("F1"))
                  .Append(" maxTurn=").Append(MaxTurn(s).ToString("F0"))
                  .Append(" range=").Append(Range(s).ToString("F1")).AppendLine();
            }
            Plugin.Log.LogInfo(sb.ToString().TrimEnd());
        }

        // ------------------------------------------------------------------ drawing (world space, so it works in every camera)

        private static Material lineMaterial;

        private static bool EnsureMaterial()
        {
            if (lineMaterial != null) return true;
            Shader shader = Shader.Find("Hidden/Internal-Colored");
            if (shader == null)
            {
                Plugin.Log.LogError("Planning: shader Hidden/Internal-Colored not found; cannot draw overlay");
                return false;
            }
            lineMaterial = new Material(shader) { hideFlags = HideFlags.HideAndDontSave };
            lineMaterial.SetInt("_SrcBlend", (int)UnityEngine.Rendering.BlendMode.SrcAlpha);
            lineMaterial.SetInt("_DstBlend", (int)UnityEngine.Rendering.BlendMode.OneMinusSrcAlpha);
            lineMaterial.SetInt("_Cull", (int)UnityEngine.Rendering.CullMode.Off);
            lineMaterial.SetInt("_ZWrite", 0);
            lineMaterial.SetInt("_ZTest", (int)UnityEngine.Rendering.CompareFunction.Always);
            return true;
        }

        private static readonly Color RangeColor = new Color(0.35f, 0.85f, 1f, 0.18f);
        private static readonly Color RangeSelectedColor = new Color(0.35f, 0.85f, 1f, 0.6f);
        private static readonly Color OrderColor = new Color(1f, 0.85f, 0.3f, 0.85f);
        private static readonly Color FacingColor = new Color(0.6f, 1f, 0.6f, 0.9f);
        private static readonly Color FacingLimitColor = new Color(0.6f, 1f, 0.6f, 0.3f);

        private static void OnPostRenderCallback(Camera cam)
        {
            if (!IsActive || cam == null || cam != OverlayCamera()) return;
            if (!EnsureMaterial()) return;
            HitchMonitor.Begin();
            drawCam = cam;
            try { DrawOverlay(); }
            finally { HitchMonitor.End(HitchMonitor.Draw); }
        }

        private static void DrawOverlay()
        {

            lineMaterial.SetPass(0);
            GL.PushMatrix();
            if (Deployment.Active)
            {
                GL.Begin(GL.LINES);
                Deployment.DrawLines();
                GL.End();
                GL.Begin(GL.QUADS);
                Deployment.DrawSoft();
                GL.End();
                GL.PopMatrix();
                return;
            }
            long dm = HitchMonitor.Mem(); // allocation by part ("draw: ..." in the ALLOC log lines)
            bool scanView = Inertia.On && InScanView();
            GL.Begin(GL.LINES);
            foreach (var s in OwnShips())
            {
                Order o;
                bool hasOrder = Orders.TryGetValue(s, out o);
                Vector3 start = hasOrder ? o.Start : s.Position;
                Vector3 startFacing = hasOrder ? o.StartFacing : Forward(s);
                bool sel = IsSelected(s) && SquadronUi.Selected == null;
                ulong capitalOfThis;
                if (Squads.IsEscort(s, out capitalOfThis))
                {
                    // escorts have no movement area of their own
                    if (sel) Circle(s.Position, 4f, RangeSelectedColor, 12);
                    continue;
                }
                // Movement area only for the selected ship (drawn soft and broad below); orders always.
                if (sel)
                {
                    // current facing
                    Line(start, start + startFacing * 8f, new Color(1f, 1f, 1f, 0.5f));
                }
                if (Inertia.On)
                {
                    InertiaHud.DriftLine(s, hasOrder ? o : null, sel);
                    if (!sel && scanView) InertiaHud.NextTurnLine(s, hasOrder ? o : null); // two turns of ghosts in the tactical view
                }
                if (hasOrder && (o.Destination - start).sqrMagnitude > 0.01f)
                {
                    if (!sel) CoursePolyline(o, o.Confirmed ? OrderColor : new Color(OrderColor.r, OrderColor.g, OrderColor.b, 0.35f));
                    if (!PlanGhosts.Shows(s)) Circle(o.Destination, 1.5f, OrderColor, 16);
                }
            }
            // height: a thin line from every ship (and every planned end position) down to the battle grid
            foreach (var s in OwnShips())
            {
                Stalk(s.Position, new Color(1f, 1f, 1f, 0.28f));
                Order so2;
                if (Orders.TryGetValue(s, out so2) && (so2.Destination - so2.Start).sqrMagnitude > 0.01f)
                    Stalk(so2.Destination, so2.Confirmed ? new Color(1f, 0.85f, 0.35f, 0.45f) : new Color(1f, 0.85f, 0.35f, 0.25f));
            }
            foreach (var e in WeaponPlanning.EnemyShips()) Stalk(e.Position, new Color(1f, 0.45f, 0.4f, 0.28f));
            Retreat.DrawLine(); // the striped retreat line where the camera or an own ship is near it
            HitchMonitor.Add("draw: orders and stalks", ref dm);
            // weapon arcs at the selected ship's planned end pose, target lines, enemy markers
            Squads.DrawLinks();
            HitchMonitor.Add("draw: escort links", ref dm);
            SquadronUi.DrawLines();
            HitchMonitor.Add("draw: squadrons", ref dm);
            // sector defence rings (shield outside, health inside) under every ship that has sector defences
            // (tactical view only: in the free and overview cameras they crowd the ships)
            if (InScanView())
            {
                foreach (var s in OwnShips()) SectorDefense.DrawRing(s);
                foreach (var e in WeaponPlanning.EnemyShips()) SectorDefense.DrawRing(e);
            }
            HitchMonitor.Add("draw: sector rings", ref dm);
            Stealth.DrawRings(Selected ?? SelectedEnemy); // Anti-Cloak detection rings (tactical view)
            if (Selected != null)
            {
                Vector3 endPos, endFacing;
                PlannedEndPose(Selected, out endPos, out endFacing);
                WeaponPlanning.Draw(Selected, endPos, PlannedEndRotation(Selected));
                Squads.Draw(Selected, endPos, endFacing);
                if (SquadronUi.Selected == null) Squads.DrawEnvelopeHints(Selected);
                Spacing.DrawRings(Selected, endPos, EnvelopeObstacles(Selected));
            }
            else WeaponPlanning.Draw(null, Vector3.zero, Vector3.forward);
            HitchMonitor.Add("draw: selected ship", ref dm);

            // Firing arcs of other ships only while hovered (own: at the planned end pose, with targets) or, for an
            // enemy, while it is selected for inspection.
            if (Hovered != null && Hovered != Selected && Hovered.IsValid())
            {
                bool own = isPlayerRef(Hovered);
                Vector3 p, f;
                if (own) PlannedEndPose(Hovered, out p, out f);
                else { p = Hovered.Position; f = Forward(Hovered); }
                WeaponPlanning.DrawFiringSolution(Hovered, p, own ? PlannedEndRotation(Hovered) : Hovered.Rotation, own);
                if (own) Squads.Draw(Hovered, p, f);
            }
            if (SelectedEnemy != null && SelectedEnemy != Hovered && SelectedEnemy.IsValid())
                WeaponPlanning.DrawFiringSolution(SelectedEnemy, SelectedEnemy.Position, SelectedEnemy.Rotation, false);
            GL.End();
            HitchMonitor.Add("draw: hovered and inspected", ref dm);

            // Flak envelopes of the selected, hovered and inspected ships (soft yellow-orange disc)
            GL.Begin(GL.QUADS);
            SquadronUi.DrawSoft();
            var selection = SelectionInto(selectionBuffer);
            var flakShips = flakBuffer;
            flakShips.Clear();
            flakShips.AddRange(selection);
            if (Hovered != null && !flakShips.Contains(Hovered)) flakShips.Add(Hovered);
            if (SelectedEnemy != null && !flakShips.Contains(SelectedEnemy)) flakShips.Add(SelectedEnemy);
            foreach (var fs in flakShips)
            {
                if (fs == null || !fs.IsValid() || !WeaponPlanning.HasFlak(fs)) continue;
                Vector3 fp = fs.Position, ff;
                if (isPlayerRef(fs)) PlannedEndPose(fs, out fp, out ff);
                SoftDisc(fp, WeaponTargeting.FlakRange, FlakColor);
            }
            HitchMonitor.Add("draw: flak discs", ref dm);
            PlanGhosts.Draw();
            HitchMonitor.Add("draw: plan ghosts", ref dm);
            if (Selected != null && SquadronUi.Selected == null)
            {
                Vector3 fillPos, fillFacing;
                PlannedEndPose(Selected, out fillPos, out fillFacing);
                WeaponPlanning.DrawFills(Selected, fillPos, PlannedEndRotation(Selected));
            }
            GL.End();

            // Selected ships: movement area and planned path in the broad, soft style of the old flotilla lanes.
            foreach (var sel in selection)
            {
                if (sel == null || !sel.IsValid() || SquadronUi.Selected != null) continue;
                ulong cap;
                if (!Squads.IsEscort(sel, out cap))
                {
                    Order so;
                    bool has = Orders.TryGetValue(sel, out so);
                    GL.Begin(GL.QUADS);
                    DrawEnvelope(sel, has ? so : null, sel == Selected ? SoftAreaColor : SoftGroupAreaColor, sel == Selected && HeadingBox.FillMovement);
                    if (has && (so.Destination - so.Start).sqrMagnitude > 0.01f)
                        SoftCourse(so, so.Confirmed ? SoftPathColor : new Color(SoftPathColor.r, SoftPathColor.g, SoftPathColor.b, 0.35f));
                    GL.End();
                }
            }
            HitchMonitor.Add("draw: fills and envelopes", ref dm);
            GL.PopMatrix();
        }

        private static readonly Color SoftAreaColor = new Color(0.45f, 0.85f, 1f, 0.35f);
        private static readonly Color SoftPathColor = new Color(1f, 0.85f, 0.35f, 0.7f);
        private static readonly Color SoftGroupAreaColor = new Color(0.45f, 0.85f, 1f, 0.2f);
        private static readonly Color FlakColor = new Color(1f, 0.72f, 0.28f, 0.3f);

        /// <summary>Faint filled disc with a soft rim (call inside GL.QUADS).</summary>
        internal static void SoftDisc(Vector3 center, float radius, Color c)
        {
            if (radius <= 0.01f) return;
            const int segments = 72;
            Color inner = new Color(c.r, c.g, c.b, c.a * 0.12f), rim = new Color(c.r, c.g, c.b, c.a * 0.35f);
            float band = Mathf.Max(1.5f, radius * 0.04f);
            for (int i = 0; i < segments; i++)
            {
                float a0 = i * Mathf.PI * 2f / segments, a1 = (i + 1) * Mathf.PI * 2f / segments;
                Vector3 d0 = new Vector3(Mathf.Cos(a0), 0f, Mathf.Sin(a0)), d1 = new Vector3(Mathf.Cos(a1), 0f, Mathf.Sin(a1));
                // fill: transparent centre -> faint just inside the rim
                GL.Color(new Color(c.r, c.g, c.b, 0f)); GL.Vertex(center); GL.Vertex(center);
                GL.Color(inner); GL.Vertex(center + d1 * (radius - band)); GL.Vertex(center + d0 * (radius - band));
                // rim: faint -> bright edge
                GL.Color(rim); GL.Vertex(center + d0 * (radius - band)); GL.Vertex(center + d1 * (radius - band));
                GL.Color(c); GL.Vertex(center + d1 * radius); GL.Vertex(center + d0 * radius);
            }
        }

        // ------------------------------------------------------------------ box selection and group orders

        private const float BoxThresholdPixels = 8f;

        /// <summary>Left-drag from empty space: select every own ship inside the box (Shift: add to the selection).</summary>
        private static void UpdateBoxSelection(bool overPanel)
        {
            if (UnityEngine.Input.GetMouseButtonDown(0) && !overPanel && !MouseGate.CoveredByGameGui() &&
                PickAnyShip(UnityEngine.Input.mousePosition) == null)
            {
                boxPending = true;
                boxDragging = false;
                boxStart = UnityEngine.Input.mousePosition;
            }
            if (!boxPending) return;
            if (!boxDragging && (UnityEngine.Input.mousePosition - boxStart).magnitude >= BoxThresholdPixels)
            {
                boxDragging = true;
                Plugin.Log.LogInfo(Phase0Logging.Stamp() + " PLAN box drag started");
            }
            if (UnityEngine.Input.GetMouseButtonUp(0) || !UnityEngine.Input.GetMouseButton(0))
            {
                if (boxDragging) FinishBox(UnityEngine.Input.mousePosition);
                boxPending = boxDragging = false;
            }
        }

        private static Rect ScreenBox(Vector3 a, Vector3 b)
        {
            return Rect.MinMaxRect(Mathf.Min(a.x, b.x), Mathf.Min(a.y, b.y), Mathf.Max(a.x, b.x), Mathf.Max(a.y, b.y));
        }

        private static void FinishBox(Vector3 end)
        {
            Camera cam = ArenaCamera();
            if (cam == null) return;
            var r = ScreenBox(boxStart, end);
            var inside = new List<GalaxyEncounterShip>();
            foreach (var s in OwnShips())
            {
                Vector3 sp = cam.WorldToScreenPoint(s.Position);
                if (sp.z > 0f && r.Contains(new Vector2(sp.x, sp.y))) inside.Add(s);
            }
            bool shift = UnityEngine.Input.GetKey(KeyCode.LeftShift) || UnityEngine.Input.GetKey(KeyCode.RightShift);
            if (inside.Count == 0) { Plugin.Log.LogInfo(Phase0Logging.Stamp() + " PLAN box selected nothing"); return; }
            if (!shift) { Selected = null; Group.Clear(); }
            // biggest ship leads (its panel is shown)
            inside.Sort((a, b) => SizeClass(b).CompareTo(SizeClass(a)));
            foreach (var s in inside)
            {
                if (IsSelected(s)) continue;
                if (Selected == null) Selected = s; else Group.Add(s);
            }
            SelectedEnemy = null;
            Plugin.Log.LogInfo(Phase0Logging.Stamp() + " PLAN box selected " + inside.Count + " ship(s), selection now " + SelectionAll().Count);
        }

        /// <summary>Selection rectangle while dragging (called from OnGUI).</summary>
        internal static void DrawSelectionBox()
        {
            if (!boxPending || !boxDragging) return;
            BattleUi.DrawSelectionRect(boxStart, UnityEngine.Input.mousePosition);
        }

        /// <summary>Broad line with a bright core fading to transparent edges (call inside GL.QUADS).</summary>
        private static void SoftLine(Vector3 a, Vector3 b, Color c, float halfWidth)
        {
            Vector3 d = b - a;
            d.y = 0f;
            if (d.sqrMagnitude < 1e-6f) return;
            Vector3 side = Vector3.Cross(Vector3.up, d.normalized) * halfWidth;
            Color edge = new Color(c.r, c.g, c.b, 0f);
            // left half: edge -> core
            GL.Color(edge); GL.Vertex(a - side); GL.Vertex(b - side);
            GL.Color(c); GL.Vertex(b); GL.Vertex(a);
            // right half: core -> edge
            GL.Color(c); GL.Vertex(a); GL.Vertex(b);
            GL.Color(edge); GL.Vertex(b + side); GL.Vertex(a + side);
        }

        private static void SoftWedge(Vector3 center, Vector3 facing, float radius, float halfAngle, Color c, float halfWidth)
        {
            if (radius <= 0.01f) return;
            float yaw = Yaw(facing);
            int segments = Mathf.Max(6, Mathf.CeilToInt(halfAngle * 2f / 2f));
            Vector3 first = center + FromYaw(yaw - halfAngle) * radius;
            Vector3 last = center + FromYaw(yaw + halfAngle) * radius;
            SoftLine(center, first, c, halfWidth);
            SoftLine(center, last, c, halfWidth);
            Vector3 prev = first;
            for (int i = 1; i <= segments; i++)
            {
                Vector3 p = center + FromYaw(yaw - halfAngle + 2f * halfAngle * i / segments) * radius;
                SoftLine(prev, p, c, halfWidth);
                prev = p;
            }
        }

        internal static void DrawLine(Vector3 a, Vector3 b, Color c) { Line(a, b, c); }

        private static Camera drawCam; // the camera of the overlay being drawn
        internal static Camera DrawCamera { get { return drawCam; } }

        /// <summary>Every ship of the battle on screen, alive or not (null without a battle).</summary>
        internal static List<GalaxyEncounterShip> AllShips() { var ge = ClientReplay.Active; return ge != null ? shipsRef(ge) : null; }

        /// <summary>
        /// A line 'px' pixels wide on screen (inside a GL.LINES block): parallel 1-pixel lines a pixel apart, offset
        /// across the line as the camera sees it. Falls back to one line without a camera.
        /// </summary>
        internal static void DrawWideLine(Vector3 a, Vector3 b, Color c, float px)
        {
            var cam = drawCam;
            int n = Mathf.Max(1, Mathf.RoundToInt(px));
            if (cam == null || n == 1) { Line(a, b, c); return; }
            Vector3 sa = cam.WorldToScreenPoint(a), sb = cam.WorldToScreenPoint(b);
            if (sa.z <= 0.01f || sb.z <= 0.01f) { Line(a, b, c); return; } // behind the camera: no screen offset
            Vector2 d = new Vector2(sb.x - sa.x, sb.y - sa.y);
            if (d.sqrMagnitude < 1e-4f) { Line(a, b, c); return; }
            d.Normalize();
            Vector3 perp = new Vector3(-d.y, d.x, 0f);
            for (int i = 0; i < n; i++)
            {
                float k = i - (n - 1) * 0.5f;
                Line(cam.ScreenToWorldPoint(sa + perp * k), cam.ScreenToWorldPoint(sb + perp * k), c);
            }
        }
        internal static void DrawSoftLine(Vector3 a, Vector3 b, Color c, float halfWidth) { SoftLine(a, b, c, halfWidth); }
        internal static void DrawCircle(Vector3 center, float radius, Color c, int segments) { Circle(center, radius, c, segments); }
        internal static void DrawWedge(Vector3 center, Vector3 facing, float radius, float halfAngle, Color c) { Wedge(center, facing, radius, halfAngle, c); }

        /// <summary>Just the curved part of a wedge.</summary>
        internal static void DrawArc(Vector3 center, Vector3 facing, float radius, float halfAngle, Color c)
        {
            float yaw = Yaw(facing);
            int segments = Mathf.Max(4, Mathf.CeilToInt(halfAngle * 2f / 3f));
            Vector3 prev = center + FromYaw(yaw - halfAngle) * radius;
            for (int i = 1; i <= segments; i++)
            {
                Vector3 p = center + FromYaw(yaw - halfAngle + 2f * halfAngle * i / segments) * radius;
                Line(prev, p, c);
                prev = p;
            }
        }

        private static void Line(Vector3 a, Vector3 b, Color c)
        {
            GL.Color(c);
            GL.Vertex(a);
            GL.Vertex(b);
        }

        private static void Circle(Vector3 center, float radius, Color c, int segments)
        {
            if (radius <= 0.01f) return;
            GL.Color(c);
            Vector3 prev = center + new Vector3(radius, 0f, 0f);
            for (int i = 1; i <= segments; i++)
            {
                float a = i * Mathf.PI * 2f / segments;
                Vector3 p = center + new Vector3(Mathf.Cos(a) * radius, 0f, Mathf.Sin(a) * radius);
                GL.Vertex(prev);
                GL.Vertex(p);
                prev = p;
            }
        }

        /// <summary>Movement area: a circular sector of the given radius, +/- halfAngle around the facing.</summary>
        private static void Wedge(Vector3 center, Vector3 facing, float radius, float halfAngle, Color c)
        {
            if (radius <= 0.01f) return;
            float yaw = Yaw(facing);
            int segments = Mathf.Max(4, Mathf.CeilToInt(halfAngle * 2f / 3f));
            Vector3 first = center + FromYaw(yaw - halfAngle) * radius;
            Vector3 last = center + FromYaw(yaw + halfAngle) * radius;
            Line(center, first, c);
            Line(center, last, c);
            Vector3 prev = first;
            for (int i = 1; i <= segments; i++)
            {
                Vector3 p = center + FromYaw(yaw - halfAngle + 2f * halfAngle * i / segments) * radius;
                Line(prev, p, c);
                prev = p;
            }
        }

        private static void Arrow(Vector3 from, Vector3 dir, float length, Color c)
        {
            Vector3 tip = from + dir * length;
            Vector3 side = Vector3.Cross(Vector3.up, dir) * (length * 0.3f);
            Vector3 back = tip - dir * (length * 0.35f);
            Line(from, tip, c);
            Line(tip, back + side, c);
            Line(tip, back - side, c);
        }

        // ------------------------------------------------------------------ overlay text

        // ------------------------------------------------------------------ 3D course drawing

        /// <summary>Thin line from a point down (or up) to the battle grid, with a small ring at its foot (GL.LINES).</summary>
        private static void Stalk(Vector3 p, Color c)
        {
            if (!gridSet || Mathf.Abs(p.y - GridY) < 0.5f) return;
            Vector3 foot = new Vector3(p.x, GridY, p.z);
            Line(p, foot, c);
            Circle(foot, 2.5f, c, 12);
        }

        private static Vector3 CoursePoint(Order o, float u)
        {
            float h = Vector3.Distance(o.Start, o.Destination) / 3f;
            Vector3 p0 = o.Start, p1 = o.Start + (o.StartRot * Vector3.forward) * h, p2 = o.Destination - (o.EndRot * Vector3.forward) * h, p3 = o.Destination;
            if (Inertia.On) { p1 = o.Start + o.StartVelocity / 3f; p2 = o.Destination - o.EndVelocity / 3f; } // the parabola flown
            float v = 1f - u;
            return v * v * v * p0 + 3f * v * v * u * p1 + 3f * v * u * u * p2 + u * u * u * p3;
        }

        /// <summary>The planned course as thin lines (GL.LINES).</summary>
        private static void CoursePolyline(Order o, Color c)
        {
            Vector3 prev = o.Start;
            for (int i = 1; i <= 16; i++)
            {
                Vector3 p = CoursePoint(o, i / 16f);
                Line(prev, p, c);
                prev = p;
            }
        }

        /// <summary>The planned course in the soft style (GL.QUADS).</summary>
        private static void SoftCourse(Order o, Color c)
        {
            Vector3 prev = o.Start;
            for (int i = 1; i <= 16; i++)
            {
                Vector3 p = CoursePoint(o, i / 16f);
                SoftLine(prev, p, c, 0.75f);
                prev = p;
            }
        }

        private static readonly Vector3[,] envelope = new Vector3[11, 11];

        /// <summary>
        /// Where the ship can get to this turn at the chosen Speed Ahead (full range while it is 0): the surface of all
        /// course ends within the turn and pitch limits, its outline in the soft style, filled at 15 % when 'fill'.
        /// GL.QUADS.
        /// </summary>
        private static void DrawEnvelope(GalaxyEncounterShip s, Order o, Color c, bool fill)
        {
            Vector3 start = o != null ? o.Start : s.Position;
            Quaternion rot = o != null ? o.StartRot : s.Rotation;
            float full = Range(s);
            if (Inertia.On)
            {
                // reach envelope around the drift point: full thrust, and the chosen thrust (Retro too) when it differs
                Vector3 v0 = o != null ? o.StartVelocity : Inertia.Velocity(s);
                float lat = o != null ? o.Lateral : 0f;
                bool side = Mathf.Abs(lat) >= 0.5f;
                bool picked = o != null && Mathf.Abs(o.Speed) >= 0.5f && (o.Speed < full - 0.5f || side);
                if (picked) EnvelopeSurface(start, rot, s, full, new Color(c.r, c.g, c.b, c.a * 0.45f), false, false, v0, 0f);
                EnvelopeSurface(start, rot, s, picked ? o.Speed : full, c, fill, true, v0, picked ? lat : 0f);
                return;
            }
            bool chosen = o != null && o.Speed >= TacticalMotion.InPlaceDistance && o.Speed < full - 0.5f;
            if (chosen) EnvelopeSurface(start, rot, s, full, new Color(c.r, c.g, c.b, c.a * 0.45f), false, false); // maximum range
            EnvelopeSurface(start, rot, s, chosen ? o.Speed : full, c, fill, true);
        }

        /// <summary>One envelope surface: the course ends at distance 'speed' within the turn and pitch limits (GL.QUADS).</summary>
        private static void EnvelopeSurface(Vector3 start, Quaternion rot, GalaxyEncounterShip s, float speed, Color c, bool fill, bool levelLine)
        {
            EnvelopeSurface(start, rot, s, speed, c, fill, levelLine, Vector3.zero, 0f);
        }

        /// <summary>As above; Inertia: 'speed' is the thrust, the ends come from the velocity 'v0' and the cone starts at the drift point.</summary>
        private static void EnvelopeSurface(Vector3 start, Quaternion rot, GalaxyEncounterShip s, float speed, Color c, bool fill, bool levelLine, Vector3 v0, float lateral)
        {
            bool inertia = Inertia.On;
            if (inertia ? Mathf.Abs(speed) <= 0.01f : speed <= 0.01f) return;
            float lim = CourseLimit(s, speed);
            float cap = inertia ? Inertia.Cap(s) : 0f;
            const int n = 10;
            for (int i = 0; i <= n; i++)
                for (int j = 0; j <= n; j++)
                {
                    Quaternion r;
                    if (inertia)
                    {
                        Vector3 v1;
                        Inertia.CourseEnd(start, rot, v0, -lim + 2f * lim * i / n, -lim + 2f * lim * j / n, 0f, speed, lateral, cap, out envelope[i, j], out r, out v1);
                    }
                    else CourseEnd(start, rot, -lim + 2f * lim * i / n, -lim + 2f * lim * j / n, speed, out envelope[i, j], out r);
                }
            if (inertia) start += v0; // the cone's apex: the drift point
            if (fill)
            {
                Color f = new Color(c.r, c.g, c.b, 0.15f);
                GL.Color(f);
                for (int i = 0; i < n; i++)
                    for (int j = 0; j < n; j++)
                    {
                        GL.Vertex(envelope[i, j]); GL.Vertex(envelope[i + 1, j]); GL.Vertex(envelope[i + 1, j + 1]); GL.Vertex(envelope[i, j + 1]);
                    }
                // sides of the cone, from the ship to the outer edge
                for (int k = 0; k < n; k++)
                {
                    GL.Vertex(start); GL.Vertex(start); GL.Vertex(envelope[k, 0]); GL.Vertex(envelope[k + 1, 0]);
                    GL.Vertex(start); GL.Vertex(start); GL.Vertex(envelope[k, n]); GL.Vertex(envelope[k + 1, n]);
                    GL.Vertex(start); GL.Vertex(start); GL.Vertex(envelope[0, k]); GL.Vertex(envelope[0, k + 1]);
                    GL.Vertex(start); GL.Vertex(start); GL.Vertex(envelope[n, k]); GL.Vertex(envelope[n, k + 1]);
                }
            }
            for (int k = 0; k < n; k++)
            {
                SoftLine(envelope[k, 0], envelope[k + 1, 0], c, 0.55f);
                SoftLine(envelope[k, n], envelope[k + 1, n], c, 0.55f);
                SoftLine(envelope[0, k], envelope[0, k + 1], c, 0.55f);
                SoftLine(envelope[n, k], envelope[n, k + 1], c, 0.55f);
                // level line through the middle (no pitch) for orientation
                if (levelLine) SoftLine(envelope[k, n / 2], envelope[k + 1, n / 2], new Color(c.r, c.g, c.b, c.a * 0.5f), 0.4f);
            }
            SoftLine(start, envelope[0, 0], c, 0.55f);
            SoftLine(start, envelope[n, 0], c, 0.55f);
            SoftLine(start, envelope[0, n], c, 0.55f);
            SoftLine(start, envelope[n, n], c, 0.55f);
        }


        internal static string HelpText()
        {
            var sb = new StringBuilder();
            sb.Append("PLANNING: battle phase ").Append(TurnGate.HeldPhase).Append(" of ").Append(TurnGate.PhaseCount - 2)
              .Append("   orders: ").Append(Orders.Count).Append('\n');
            if (Selected == null)
            {
                sb.Append("Left-click / Tab: select ship    F9: execute");
            }
            else
            {
                sb.Append("Selected ").Append(SizeName(Selected)).Append(" ship, range ").Append(Range(Selected).ToString("F0"))
                  .Append(", turn ").Append(MaxTurn(Selected).ToString("F0")).Append('°')
                  .Append("\nHeading box: Pitch, Turn, Speed Ahead, then Confirm Heading   Drag a box / Ctrl+click: select several   Click enemy: target (Ctrl: whole squadron)   Shift+click own small ship: escort or pack   F9: execute");
            }
            return sb.ToString();
        }
    }
}
