using System.Collections.Generic;
using System.Text;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace TacticalCombat
{
    /// <summary>
    /// Deployment turn before the warp-in.
    ///
    /// The server has already computed the arrival phase and holds before battle phase 1. During deployment the
    /// client replay clock is held at 0, before any ship has warped in. Each flotilla (as set up in the pre-battle
    /// screen) gets a deployment zone, centred where that flotilla would have ended its vanilla arrival. The player
    /// places a ghost of every own ship anywhere inside its flotilla's zone, with any facing:
    ///  - left-click a ghost to select it, right-click to place it, right-drag to set its facing, Tab to cycle.
    ///  - left-drag a box over own ghosts to select several (Shift / Ctrl adds; Shift / Ctrl-click toggles one).
    ///    Right-click moves the selected ships as a formation (their layout as picked up, around its centre);
    ///    holding and dragging turns the formation, and every ship with it, to face the drag.
    /// Enemy zones are shown in outline, enemy ships as circles by size class only (fog of war).
    /// On confirm (end-turn button / F9) every ship gets a fixed pose for the whole arrival phase, so the warp-in
    /// plays with all ships arriving at their deployed positions; phase 1 planning starts when it ends.
    /// The server never looks at ship positions during arrival and reads the same poses from phase 1 on.
    /// </summary>
    internal static class Deployment
    {
        internal class Zone
        {
            public GalaxyEncounterFlotilla Flotilla;
            public Vector3 Center;
            public Vector3 Facing;
            public bool Own;
            public int Index;              // flotilla index: 0 F1 (right), 1 F2 (centre), 2 F3 (left)
            public bool Reinforcement;
            public Vector3 VanillaCenter;  // where the vanilla arrival would have put the flotilla
            public Vector3 VanillaFacing;
            public DeploymentLayouts.Area Area;
            public string Label;
            public float StartShare, StartCourse; // Inertia: starting speed (share of R) and course off the zone's facing (StartingSpeeds)
        }

        internal class Ghost
        {
            public GalaxyEncounterShip Ship;
            public Zone Zone;
            public Vector3 Position;
            public Vector3 Facing;
        }

        private static readonly AccessTools.FieldRef<GalaxyEncounter, List<GalaxyEncounterShip>> shipsRef =
            AccessTools.FieldRefAccess<GalaxyEncounter, List<GalaxyEncounterShip>>("ships");
        private static readonly AccessTools.FieldRef<GalaxyEncounterShip, bool> isPlayerRef =
            AccessTools.FieldRefAccess<GalaxyEncounterShip, bool>("isPlayerEmpire");

        private static ConfigEntry<bool> enabled;
        private static ConfigEntry<bool> showModels;

        internal static bool Active { get; private set; }
        private static bool initialized;
        private static GalaxyEncounter encounter;
        private static double arrivalEnd;
        private static readonly List<Zone> zones = new List<Zone>();
        private static readonly List<Ghost> ghosts = new List<Ghost>();
        internal static Ghost Selected;
        /// <summary>Every selected own ghost (Selected is one of them: the one the panels show).</summary>
        internal static readonly List<Ghost> Group = new List<Ghost>();
        private static bool rightDragging;

        // ------------------------------------------------------------------ start camera: on the lead ship

        private const float LeadCameraDistance = 300f, LeadCameraPitch = 35f;
        private static Vector3 ownForwardDir = Vector3.forward;
        private static Ghost lead;
        private static int leadCameraFrames;

        /// <summary>The own ship with the most command points (a random one among equals).</summary>
        private static void PickLead()
        {
            lead = null;
            leadCameraFrames = 0;
            var best = new List<Ghost>();
            float most = float.MinValue;
            foreach (var g in ghosts)
            {
                if (!g.Zone.Own || g.Ship == null || g.Ship.EncounterShip == null) continue;
                float cp = 0f;
                try { var ship = g.Ship.EncounterShip.Ship; if (ship != null) cp = ship.GetPropertyValue("CommandPoints"); } catch { }
                if (cp > most + 0.01f) { most = cp; best.Clear(); }
                if (Mathf.Abs(cp - most) <= 0.01f) best.Add(g);
            }
            if (best.Count == 0) return;
            lead = best[Random.Range(0, best.Count)];
            leadCameraFrames = 5; // set it for a few frames: the camera switch to free mode settles first
            Plugin.Log.LogInfo(Phase0Logging.Stamp() + " DEPLOY lead ship " + lead.Ship.EncounterShip.ShipGUID + " (" + most.ToString("0.#") + " command points, " + best.Count + " equal)");
        }

        /// <summary>Free camera LeadCameraDistance from the lead ship, behind it and above, looking at it.</summary>
        private static void LeadCamera()
        {
            if (leadCameraFrames <= 0 || lead == null || encounter == null) return;
            try
            {
                if (encounter.CameraModeCurrent != GalaxyEncounter.CameraMode.Free) return; // Planning switches it
                var cam = encounter.CameraFPSController as EncounterCameraFPSController;
                if (cam == null) return;
                leadCameraFrames--;
                cam.SetTarget(null);
                float a = LeadCameraPitch * Mathf.Deg2Rad;
                Vector3 dir = -ownForwardDir * Mathf.Cos(a) + Vector3.up * Mathf.Sin(a);
                cam.CameraPosition = lead.Position + dir * LeadCameraDistance;
                cam.CameraRotation = Quaternion.LookRotation(lead.Position - cam.CameraPosition, Vector3.up);
            }
            catch (System.Exception e) { Plugin.Log.LogWarning("Deployment: lead camera: " + e.Message); leadCameraFrames = 0; }
        }
        private static Vector3 rightPressMouse;

        // left button: click or box
        private static bool leftPressed, boxing;
        private static Vector3 leftPressMouse;
        private const float BoxThreshold = 6f;

        // formation move (right button with several selected): the layout as it was when the button went down
        private static Vector3 formationAnchor, formationFacing;
        private static readonly List<Vector3> formationOffsets = new List<Vector3>(), formationFacings = new List<Vector3>();

        internal static bool IsSelected(GalaxyEncounterShip ship)
        {
            foreach (var g in Group) if (g.Ship == ship) return true;
            return Selected != null && Selected.Ship == ship;
        }

        private static void SelectOnly(Ghost g)
        {
            Group.Clear();
            if (g != null) Group.Add(g);
            Selected = g;
        }

        private static void Toggle(Ghost g)
        {
            if (Group.Count == 0 && Selected != null) Group.Add(Selected);
            if (Group.Remove(g)) { if (Selected == g) Selected = Group.Count > 0 ? Group[0] : null; }
            else { Group.Add(g); Selected = g; }
        }

        private static bool AddKey()
        {
            return UnityEngine.Input.GetKey(KeyCode.LeftShift) || UnityEngine.Input.GetKey(KeyCode.RightShift) ||
                   UnityEngine.Input.GetKey(KeyCode.LeftControl) || UnityEngine.Input.GetKey(KeyCode.RightControl);
        }

        internal static void Init(ConfigFile config)
        {
            enabled = config.Bind("Deployment", "Enabled", true, "Deployment turn before the warp-in.");
            DeploymentLayouts.Init(config);
            showModels = config.Bind("Deployment", "ShowShipModels", true, "Show your real ship models during deployment. false: outline markers, ship models untouched.");
        }

        /// <summary>Called when the 3D replay starts (only the arrival report is in).</summary>
        internal static void Begin(GalaxyEncounter ge)
        {
            Active = enabled.Value && TurnGate.Enabled && ge != null && ge.Encounter != null &&
                     TurnGate.HasHeld(ge.Encounter.GUID.ToString()) && ge.Encounter.PhaseReports.Count == 1;
            encounter = ge;
            initialized = false;
            zones.Clear();
            ghosts.Clear();
            Selected = null;
            Group.Clear();
            leftPressed = boxing = rightDragging = false;
            if (Active) Plugin.Log.LogInfo(Phase0Logging.Stamp() + " DEPLOY started");
        }

        internal static void End()
        {
            Active = false;
            encounter = null;
            zones.Clear();
            ghosts.Clear();
            Selected = null;
            Group.Clear();
            leftPressed = boxing = rightDragging = false;
        }

        private static IEnumerable<GalaxyEncounterShip> AllShips()
        {
            if (encounter == null) yield break;
            var ships = shipsRef(encounter);
            if (ships == null) yield break;
            foreach (var s in ships)
                if (s != null && s.EncounterShip != null && s.GalaxyEncounterFlotilla != null) yield return s;
        }

        private static Vector3 Flat(Vector3 v)
        {
            v.y = 0f;
            return v.sqrMagnitude > 1e-6f ? v.normalized : Vector3.forward;
        }

        private static bool TryInitialize()
        {
            if (initialized) return true;
            if (encounter == null || encounter.Encounter == null || encounter.Encounter.PhaseReports.Count < 1) return false;
            // flotilla paths get their phase durations when the battle starts running
            if (encounter.State != GalaxyEncounter.GalaxyEncounterState.Running) return false;
            arrivalEnd = encounter.Encounter.PhaseReports[0].PhaseDuration;
            var byFlotilla = new Dictionary<GalaxyEncounterFlotilla, Zone>();
            var vanillaPose = new Dictionary<Ghost, Vector3>();
            foreach (var s in AllShips())
            {
                var f = s.GalaxyEncounterFlotilla;
                Zone z;
                if (!byFlotilla.TryGetValue(f, out z))
                {
                    Vector3 c;
                    Quaternion r;
                    if (f.MotionController != null) f.MotionController.GetPositionAndRotationAtTime(arrivalEnd, out c, out r, false);
                    else f.GetPositionAndRotationAtTime(arrivalEnd, out c, out r);
                    z = new Zone { Flotilla = f, Center = c, VanillaCenter = c, Facing = Flat(r * Vector3.forward), Own = isPlayerRef(s) };
                    z.VanillaFacing = z.Facing;
                    var ef = f.EncounterFlotilla;
                    if (ef != null) { z.Index = ef.Index; z.Reinforcement = ef.Reinforcement; }
                    byFlotilla[f] = z;
                    zones.Add(z);
                }
                Vector3 p;
                Quaternion q;
                s.GetPositionAndRotationAtTime(arrivalEnd, out p, out q);
                var g = new Ghost { Ship = s, Zone = z, Position = p, Facing = Flat(q * Vector3.forward) };
                vanillaPose[g] = p;
                ghosts.Add(g);
            }
            if (ghosts.Count == 0) return false;

            // Everyone deploys on one plane (the mean height of all vanilla arrival spots): leaving it is a choice
            // made during the battle.
            PlaneY = 0f;
            foreach (var g in ghosts) PlaneY += vanillaPose[g].y;
            PlaneY /= ghosts.Count;
            // The two sides face each other across the midpoint of their vanilla arrival spots; each side's zones
            // come from its own tactic card.
            Vector3 ownAvg = Vector3.zero, enemyAvg = Vector3.zero;
            int nOwn = 0, nEnemy = 0;
            foreach (var z in zones)
            {
                if (z.Reinforcement) continue;
                if (z.Own) { ownAvg += z.VanillaCenter; nOwn++; } else { enemyAvg += z.VanillaCenter; nEnemy++; }
            }
            if (nOwn == 0 || nEnemy == 0)
            {
                ownAvg = enemyAvg = Vector3.zero;
                nOwn = nEnemy = 0;
                foreach (var z in zones) { if (z.Own) { ownAvg += z.VanillaCenter; nOwn++; } else { enemyAvg += z.VanillaCenter; nEnemy++; } }
            }
            if (nOwn == 0 || nEnemy == 0) Plugin.Log.LogWarning("DEPLOY: one side has no flotilla; zones not placed");
            else
            {
                ownAvg /= nOwn;
                enemyAvg /= nEnemy;
                Vector3 mid = (ownAvg + enemyAvg) * 0.5f;
                Vector3 ownForward = Flat(enemyAvg - ownAvg);
                ownForwardDir = ownForward;
                var sb0 = new StringBuilder();
                sb0.Append(Phase0Logging.Stamp()).Append(" DEPLOY layout: centre ").Append(mid.ToString("F0")).Append(", own forward ").Append(ownForward.ToString("F2"));
                for (int side = 0; side < 2; side++)
                {
                    bool own = side == 0;
                    Vector3 fwd = own ? ownForward : -ownForward;
                    Vector3 right = Vector3.Cross(Vector3.up, fwd);
                    var play = SidePlay(own);
                    var layout = DeploymentLayouts.For(DeploymentLayouts.PlayName(play));
                    sb0.Append("\n  ").Append(own ? "own" : "enemy").Append(" card ").Append(DeploymentLayouts.PlayName(play) ?? "none")
                       .Append(" -> layout ").Append(layout.Name).Append(", reinforcements ").Append(layout.Reinforcements);
                    // which side the vanilla arrival put F1 on (the mod puts it on the left)
                    Zone f1 = zones.Find(q => q.Own == own && !q.Reinforcement && q.Index == 0);
                    Zone f3 = zones.Find(q => q.Own == own && !q.Reinforcement && q.Index == 2);
                    if (f1 != null && f3 != null)
                        sb0.Append(", vanilla F1 is ").Append(Vector3.Dot(f1.VanillaCenter - f3.VanillaCenter, right) >= 0f ? "right" : "left").Append(" of F3");
                    int reinf = 0;
                    var list = zones.FindAll(q => q.Own == own);
                    list.Sort((x, y) => x.Reinforcement != y.Reinforcement ? (x.Reinforcement ? 1 : -1) : x.Index.CompareTo(y.Index));
                    foreach (var z in list)
                    {
                        // the outer zones swapped: flotilla 1 takes the layout's third zone (left), flotilla 3 its first (right)
                        if (z.Reinforcement) StartingSpeeds.Reinforcement(layout, reinf, out z.StartShare, out z.StartCourse);
                        else StartingSpeeds.Zone(layout, 2 - Mathf.Clamp(z.Index, 0, 2), out z.StartShare, out z.StartCourse);
                        DeploymentLayouts.Spec spec = z.Reinforcement ? DeploymentLayouts.Reinforcement(layout, reinf++) : layout.Zones[2 - Mathf.Clamp(z.Index, 0, 2)];
                        Vector3 c = mid;
                        c.y = PlaneY;
                        z.Area = DeploymentLayouts.Place(c, fwd, spec);
                        z.Center = z.Area.Center;
                        z.Facing = Flat(fwd);
                        z.Label = z.Reinforcement ? "Reinforcements" : "Zone " + (z.Index + 1);
                        sb0.Append("\n    ").Append(z.Label).Append(": advance ").Append(spec.Advance.ToString("0")).Append(", lateral ").Append(spec.Lateral.ToString("0"))
                           .Append(spec.Angle != 0f ? ", angle " + spec.Angle.ToString("0") : "").Append(" at ").Append(z.Center.ToString("F0"));
                        if (Inertia.On) sb0.Append(", start speed ").Append(z.StartShare.ToString("0.##")).Append(" x ").Append(StartingSpeeds.Scale.ToString("0.##"))
                                           .Append(" R, course ").Append(z.StartCourse.ToString("+0;-0;0"));
                    }
                }
                Plugin.Log.LogInfo(sb0.ToString());
                // ships keep their vanilla formation offsets, carried over into their zone, all turned toward the enemy
                foreach (var g in ghosts)
                {
                    var z = g.Zone;
                    Vector3 off = vanillaPose[g] - z.VanillaCenter;
                    Vector3 vr = Vector3.Cross(Vector3.up, z.VanillaFacing);
                    float of = Vector3.Dot(off, z.VanillaFacing), orr = Vector3.Dot(off, vr);
                    Vector3 p = z.Center + z.Area.Forward * of + z.Area.Right * orr;
                    g.Position = Clamp(z, p);
                    g.Facing = z.Facing;
                }
            }
            PlaceEnemyPacks();
            // Keep ships inside their zone and out of each other's envelopes.
            var placed = new List<Spacing.Obstacle>();
            foreach (var g in ghosts)
            {
                var zone = g.Zone;
                Vector3 p = Clamp(zone, g.Position);
                if (!Spacing.Resolve(g.Ship, ref p, placed, q => Clamp(zone, q)))
                    p = FindClearSpot(g.Ship, zone, Clamp(zone, g.Position), placed);
                g.Position = p;
                placed.Add(new Spacing.Obstacle { Ship = g.Ship, Position = p });
            }
            initialized = true;
            PickLead();
            // Own ships: show the real models at their deployment spot right away.
            foreach (var g in ghosts)
            {
                // every ship stands at its deployment pose now (so its battle card is there too); only own models are shown
                if (g.Zone.Own && showModels.Value) SetArrived(g.Ship, true);
                ApplyPose(g);
            }
            var sb = new StringBuilder();
            sb.Append(Phase0Logging.Stamp()).Append(" DEPLOY zones=").Append(zones.Count).Append(" ships=").Append(ghosts.Count)
              .Append(" arrivalEnd=").Append(arrivalEnd.ToString("F1"));
            foreach (var z in zones) sb.Append("\n  zone ").Append(z.Own ? "own " : "enemy ").Append(z.Label).Append(" at ").Append(z.Center.ToString("F0"));
            Plugin.Log.LogInfo(sb.ToString());
            return true;
        }

        /// <summary>Show (true) or hide again before the warp-in (false) a ship's models.</summary>
        // a pack member's spot around its leader: right / left abeam, then right / left 55° forward, 60 out (inside
        // the 50-70 pack envelope, and at least the escorts' 50 apart)
        private static readonly int[] PackSides = { 1, -1, 1, -1 };
        private static readonly float[] PackAngles = { 0f, 0f, 55f, 55f };

        /// <summary>
        /// Enemy packs deploy together (AiPacks.md, rule 4): the packs of each enemy flotilla are grouped as at the first
        /// turn (EnemyPacks.Plan, own flotilla only), and each member is placed next to its leader. EnemyPacks then
        /// forms exactly these packs at the first planning turn.
        /// </summary>
        private static void PlaceEnemyPacks()
        {
            try
            {
                var byShip = new Dictionary<GalaxyEncounterShip, Ghost>();
                foreach (var g in ghosts) if (!g.Zone.Own && !g.Zone.Reinforcement) byShip[g.Ship] = g;
                var groups = EnemyPacks.Plan(byShip.Keys, s => byShip[s].Position, false);
                int n = 0;
                foreach (var grp in groups)
                {
                    Ghost lead;
                    if (!byShip.TryGetValue(grp.Leader, out lead)) continue;
                    var z = lead.Zone;
                    for (int i = 0; i < grp.Members.Count && i < PackSides.Length; i++)
                    {
                        Ghost m;
                        if (!byShip.TryGetValue(grp.Members[i], out m) || m.Zone != z) continue;
                        Vector3 local = Squads.Offset(PackSides[i], 0.5f * (Squads.PackMin + Squads.PackMax), PackAngles[i]);
                        m.Position = Clamp(z, lead.Position + z.Area.Right * local.x + z.Area.Forward * local.z);
                        m.Facing = lead.Facing;
                        n++;
                    }
                }
                EnemyPacks.Planned(groups);
                if (n > 0) Plugin.Log.LogInfo(Phase0Logging.Stamp() + " DEPLOY enemy packs: " + n + " ship(s) placed next to their Pack Lead");
            }
            catch (System.Exception e) { Plugin.Log.LogWarning("DEPLOY enemy packs: " + e.Message); }
        }

        private static void SetArrived(GalaxyEncounterShip s, bool arrived)
        {
            try
            {
                var visuals = s.Visuals;
                if (visuals == null) return;
                foreach (var v in visuals) if (v != null) v.SetInitialStatus(arrived, GalaxyModuleStatusModifier.None);
            }
            catch (System.Exception e)
            {
                Plugin.Log.LogWarning("Deployment: cannot set arrived=" + arrived + " on ship " + s.EncounterShip.ShipGUID + ": " + e.Message);
            }
        }

        /// <summary>Live pose plan for the whole arrival phase: the model stands where it is deployed.</summary>
        private static void ApplyPose(Ghost g)
        {
            Quaternion rot = Quaternion.LookRotation(g.Facing, Vector3.up);
            TacticalMotion.AddSegment(g.Ship.EncounterShip.EncounterEntityGUID, 0.0, arrivalEnd, g.Position, rot, g.Position, g.Facing);
            ApplyStartSpeed(g);
        }

        /// <summary>
        /// Inertia: the ship leaves the arrival with its zone's starting speed and course (StartingSpeeds). A flotilla
        /// starts together: the speed comes from its slowest ship's R.
        /// </summary>
        private static Vector3 ApplyStartSpeed(Ghost g)
        {
            if (!Inertia.On || g == null || g.Ship == null || g.Zone == null) return Vector3.zero;
            float share;
            Vector3 v = StartVelocity(g.Zone, out share);
            if (v == Vector3.zero) return Vector3.zero;
            TacticalMotion.SetCarry(g.Ship.EncounterShip.EncounterEntityGUID, v);
            return v;
        }

        /// <summary>Inertia: a zone's starting velocity (per phase) and its share of R; zero when it starts still.</summary>
        private static Vector3 StartVelocity(Zone z, out float share)
        {
            share = 0f;
            if (!Inertia.On || z == null) return Vector3.zero;
            share = z.StartShare * StartingSpeeds.Scale;
            if (share <= 0f) return Vector3.zero;
            float r = float.MaxValue;
            foreach (var o in ghosts) if (o.Zone == z && o.Ship != null) r = Mathf.Min(r, Planning.Range(o.Ship));
            if (r == float.MaxValue) return Vector3.zero;
            Vector3 dir = Quaternion.AngleAxis(z.StartCourse, Vector3.up) * Flat(z.Area.Forward);
            return dir * (share * r);
        }

        /// <summary>Where a zone's starting-velocity arrow begins: just outside the middle of its right edge.</summary>
        private static Vector3 ArrowBase(Zone z)
        {
            Vector3 p = z.Area.Center + Flat(z.Area.Right) * (z.Area.HalfWidth + 25f);
            p.y = z.Center.y;
            return p;
        }

        private const float StartArrowLength = 17f;
        private static readonly Color StartArrowColor = new Color(1f, 0.85f, 0.4f, 0.8f);

        /// <summary>
        /// Own zones (Inertia): beside the zone an arrow of fixed length along the flotilla's starting course, or a dot
        /// when it starts still (the speed in R is the label next to it, OnGUILabels).
        /// </summary>
        private static void DrawStartArrows()
        {
            if (!Inertia.On) return;
            foreach (var z in zones)
            {
                if (!z.Own) continue;
                float share;
                Vector3 v = StartVelocity(z, out share);
                Vector3 c = ArrowBase(z);
                if (v == Vector3.zero)
                {
                    Vector3 prev = c + new Vector3(4f, 0f, 0f);
                    for (int i = 1; i <= 12; i++)
                    {
                        float a = 2f * Mathf.PI * i / 12f;
                        Vector3 q = c + new Vector3(Mathf.Cos(a) * 4f, 0f, Mathf.Sin(a) * 4f);
                        Planning.DrawSoftLine(prev, q, StartArrowColor, 1.2f);
                        prev = q;
                    }
                    continue;
                }
                Vector3 d = v.normalized, side = Vector3.Cross(Vector3.up, d);
                Vector3 tail = c - d * (StartArrowLength * 0.5f), tip = c + d * (StartArrowLength * 0.5f);
                Planning.DrawSoftLine(tail, tip, StartArrowColor, 0.7f);
                float head = 4f;
                Planning.DrawSoftLine(tip, tip - d * head + side * head * 0.6f, StartArrowColor, 0.7f);
                Planning.DrawSoftLine(tip, tip - d * head - side * head * 0.6f, StartArrowColor, 0.7f);
            }
        }

        private static List<Spacing.Obstacle> Others(Ghost except)
        {
            var list = new List<Spacing.Obstacle>();
            foreach (var g in ghosts) if (g != except) list.Add(new Spacing.Obstacle { Ship = g.Ship, Position = g.Position });
            return list;
        }

        /// <summary>Nearest clear spot to 'desired' inside the zone (a 10-unit grid over the zone), or 'desired'.</summary>
        private static Vector3 FindClearSpot(GalaxyEncounterShip ship, Zone z, Vector3 desired, List<Spacing.Obstacle> others)
        {
            Vector3 best = desired;
            float bestD = float.MaxValue;
            var a = z.Area;
            for (float f = -a.HalfDepth; f <= a.HalfDepth + 0.01f; f += 10f)
                for (float r = -a.HalfWidth; r <= a.HalfWidth + 0.01f; r += 10f)
                {
                    Vector3 p = a.Center + a.Forward * f + a.Right * r;
                    p.y = PlaneY;
                    float d = (p - desired).sqrMagnitude;
                    if (d >= bestD) continue;
                    GalaxyEncounterShip blocker;
                    if (!Spacing.IsClear(ship, p, others, out blocker)) continue;
                    bestD = d;
                    best = p;
                }
            if (bestD == float.MaxValue)
                Plugin.Log.LogWarning("Deployment: no clear spot in zone for ship " + ship.EncounterShip.ShipGUID);
            return best;
        }

        /// <summary>Height of the deployment plane (every ship deploys on it).</summary>
        internal static float PlaneY;

        /// <summary>Inside the zone and on the deployment plane.</summary>
        private static Vector3 Clamp(Zone z, Vector3 p)
        {
            p = z.Area.Clamp(p);
            p.y = PlaneY;
            return p;
        }

        /// <summary>The tactic card of the player's side (own) or the enemy's.</summary>
        private static EncounterPlayDefinition SidePlay(bool own)
        {
            foreach (var z in zones)
            {
                if (z.Own != own || z.Flotilla == null || z.Flotilla.EncounterFlotilla == null) continue;
                var group = z.Flotilla.EncounterFlotilla.Parent as EncounterGroup;
                if (group == null) continue;
                try
                {
                    var play = group.PlayDefinition;
                    if (play == null && group.Setup != null) play = group.Setup.PlayDefinition;
                    if (play != null) return play;
                }
                catch { }
            }
            return null;
        }

        // ------------------------------------------------------------------ input

        internal static Ghost PickGhost(Vector3 mouse)
        {
            Camera cam = Planning.ArenaCamera();
            if (cam == null) return null;
            Ghost best = null;
            float bestScore = 1f;
            foreach (var g in ghosts)
            {
                if (!g.Zone.Own) continue;
                float score = Planning.PickScore(cam, g.Position, g.Ship != null ? Planning.SizeClass(g.Ship) : 0, mouse);
                if (score < bestScore) { bestScore = score; best = g; }
            }
            return best;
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

        internal static void Update()
        {
            if (!Active || !TryInitialize()) return;
            LeadCamera();
            MouseGate.Poll();
            if (UnityEngine.Input.GetKeyDown(KeyCode.Tab))
            {
                var own = ghosts.FindAll(g => g.Zone.Own);
                if (own.Count > 0) SelectOnly(own[(own.IndexOf(Selected) + 1) % own.Count]);
            }
            if (UnityEngine.Input.GetKeyDown(KeyCode.Escape)) SelectOnly(null);
            bool overPanel = WeaponPlanning.MouseOverPanel();
            LeftButton(overPanel);
            if (Selected == null) return;
            if (Group.Count > 1) { FormationButton(overPanel); return; }
            if (UnityEngine.Input.GetMouseButtonDown(1) && MouseGate.Owns(1) && !overPanel)
            {
                Vector3 p;
                if (MouseOnPlane(PlaneY, out p))
                {
                    var zone = Selected.Zone;
                    p = Clamp(zone, p);
                    if (Spacing.Resolve(Selected.Ship, ref p, Others(Selected), q => Clamp(zone, q)))
                    {
                        Selected.Position = p;
                        ApplyPose(Selected);
                    }
                    else WeaponPlanning.Feedback("Too close to another ship: no room there");
                }
                rightDragging = true;
                rightPressMouse = UnityEngine.Input.mousePosition;
            }
            if (rightDragging)
            {
                if ((UnityEngine.Input.mousePosition - rightPressMouse).magnitude >= 12f)
                {
                    Vector3 p;
                    if (MouseOnPlane(PlaneY, out p) && (p - Selected.Position).sqrMagnitude > 0.25f)
                    {
                        Selected.Facing = Flat(p - Selected.Position);
                        ApplyPose(Selected);
                    }
                }
                if (UnityEngine.Input.GetMouseButtonUp(1) || !UnityEngine.Input.GetMouseButton(1)) rightDragging = false;
            }
        }

        /// <summary>Left button: a click selects (Shift / Ctrl toggles), a drag selects every own ghost in the box.</summary>
        private static void LeftButton(bool overPanel)
        {
            var mouse = UnityEngine.Input.mousePosition;
            if (UnityEngine.Input.GetMouseButtonDown(0) && !overPanel && MouseGate.Owns(0))
            {
                leftPressed = true;
                boxing = false;
                leftPressMouse = mouse;
            }
            if (!leftPressed) return;
            if (!boxing && (mouse - leftPressMouse).magnitude >= BoxThreshold) boxing = true;
            if (UnityEngine.Input.GetMouseButton(0) && !UnityEngine.Input.GetMouseButtonUp(0)) return;
            leftPressed = false;
            bool add = AddKey();
            if (boxing)
            {
                boxing = false;
                Camera cam = Planning.ArenaCamera();
                if (cam == null) return;
                Rect box = ScreenBox(leftPressMouse, mouse);
                if (!add) SelectOnly(null);
                else if (Group.Count == 0 && Selected != null) Group.Add(Selected);
                int n = 0;
                foreach (var g in ghosts)
                {
                    if (!g.Zone.Own || Group.Contains(g)) continue;
                    Vector3 sp = cam.WorldToScreenPoint(g.Position);
                    if (sp.z <= 0f || !box.Contains(new Vector2(sp.x, sp.y))) continue;
                    Group.Add(g);
                    n++;
                }
                if (Group.Count > 0 && (Selected == null || !Group.Contains(Selected))) Selected = Group[0];
                if (n > 0) Plugin.Log.LogInfo(Phase0Logging.Stamp() + " DEPLOY box selected " + n + " ship(s), " + Group.Count + " in the selection");
                return;
            }
            var hit = PickGhost(leftPressMouse);
            if (hit != null) { if (add) Toggle(hit); else SelectOnly(hit); }
            else if (!add)
            {
                // empty space: drop the selection, also the planner's (a unit-card click sets both) and an inspected enemy
                SelectOnly(null);
                Planning.Selected = null;
                Planning.Group.Clear();
                Planning.SelectedEnemy = null;
            }
        }

        /// <summary>Screen rectangle (Unity screen space, y up) between two mouse positions.</summary>
        private static Rect ScreenBox(Vector3 a, Vector3 b)
        {
            return Rect.MinMaxRect(Mathf.Min(a.x, b.x), Mathf.Min(a.y, b.y), Mathf.Max(a.x, b.x), Mathf.Max(a.y, b.y));
        }

        /// <summary>Right button with several selected: move the formation there; hold and drag to turn it.</summary>
        private static void FormationButton(bool overPanel)
        {
            if (UnityEngine.Input.GetMouseButtonDown(1) && MouseGate.Owns(1) && !overPanel)
            {
                Vector3 p;
                if (!MouseOnPlane(PlaneY, out p)) return;
                // the layout as picked up: offsets from its centre, facings, and the formation's facing (their average)
                Vector3 c = Vector3.zero, f = Vector3.zero;
                foreach (var g in Group) { c += g.Position; f += g.Facing; }
                c /= Group.Count;
                formationFacing = f.sqrMagnitude > 1e-4f ? Flat(f) : Flat(Selected.Facing);
                formationOffsets.Clear();
                formationFacings.Clear();
                foreach (var g in Group) { var o = g.Position - c; o.y = 0f; formationOffsets.Add(o); formationFacings.Add(g.Facing); }
                formationAnchor = p;
                rightDragging = true;
                rightPressMouse = UnityEngine.Input.mousePosition;
                PlaceFormation(0f, true);
            }
            if (!rightDragging) return;
            if ((UnityEngine.Input.mousePosition - rightPressMouse).magnitude >= 12f)
            {
                Vector3 p;
                if (MouseOnPlane(PlaneY, out p))
                {
                    Vector3 d = p - formationAnchor;
                    d.y = 0f;
                    if (d.sqrMagnitude > 0.25f) PlaceFormation(SignedYaw(formationFacing, d.normalized), false);
                }
            }
            if (UnityEngine.Input.GetMouseButtonUp(1) || !UnityEngine.Input.GetMouseButton(1)) rightDragging = false;
        }

        private static float SignedYaw(Vector3 from, Vector3 to)
        {
            return Mathf.Atan2(Vector3.Dot(Vector3.up, Vector3.Cross(from, to)), Vector3.Dot(from, to)) * Mathf.Rad2Deg;
        }

        /// <summary>
        /// Every selected ship at the anchor + its offset turned by 'yaw', facing its own facing turned by 'yaw'; each
        /// kept in its own zone and clear of the other ships (those not moving, and those already placed).
        /// </summary>
        private static void PlaceFormation(float yaw, bool report)
        {
            Quaternion turn = Quaternion.AngleAxis(yaw, Vector3.up);
            var moving = new HashSet<Ghost>(Group);
            var placed = new List<Spacing.Obstacle>();
            foreach (var g in ghosts) if (!moving.Contains(g)) placed.Add(new Spacing.Obstacle { Ship = g.Ship, Position = g.Position });
            int blocked = 0;
            for (int i = 0; i < Group.Count; i++)
            {
                var g = Group[i];
                var zone = g.Zone;
                Vector3 p = Clamp(zone, formationAnchor + turn * formationOffsets[i]);
                if (Spacing.Resolve(g.Ship, ref p, placed, q => Clamp(zone, q))) g.Position = p;
                else blocked++;
                g.Facing = Flat(turn * formationFacings[i]);
                ApplyPose(g);
                placed.Add(new Spacing.Obstacle { Ship = g.Ship, Position = g.Position });
            }
            if (report && blocked > 0) WeaponPlanning.Feedback(blocked + " ship(s) had no room there and stayed");
        }

        /// <summary>Select an own ship for placement (from its unit card); with Shift / Ctrl added to the selection.</summary>
        internal static void Select(GalaxyEncounterShip ship)
        {
            foreach (var g in ghosts)
                if (g.Ship == ship && g.Zone.Own) { if (AddKey()) Toggle(g); else SelectOnly(g); return; }
        }

        /// <summary>Mouse ownership for MouseGate while deploying: left for selecting (click or box), right with a selection.</summary>
        internal static bool WantsPress(int button)
        {
            if (button == 0) return true;
            return Selected != null;
        }

        /// <summary>The selection box while dragging (IMGUI, from Plugin.OnGUI).</summary>
        internal static void DrawBox()
        {
            if (!Active || !boxing) return;
            BattleUi.DrawSelectionRect(leftPressMouse, UnityEngine.Input.mousePosition);
        }

        /// <summary>End of deployment: fix every ship's pose for the arrival phase and let the warp-in play.</summary>
        internal static void Commit()
        {
            if (!Active) return;
            if (!TryInitialize()) { End(); return; }
            var sb = new StringBuilder();
            sb.Append(Phase0Logging.Stamp()).Append(" DEPLOY committed ").Append(ghosts.Count).Append(" ship(s), warp-in to 0..")
              .Append(arrivalEnd.ToString("F1"));
            foreach (var g in ghosts)
            {
                Quaternion rot = Quaternion.LookRotation(g.Facing, Vector3.up);
                TacticalMotion.AddSegment(g.Ship.EncounterShip.EncounterEntityGUID, 0.0, arrivalEnd, g.Position, rot, g.Position, g.Facing);
                Vector3 sv = ApplyStartSpeed(g);
                // Models stay in the "arrived" state: hiding them again (SetInitialStatus(false)) broke their rendering
                // after the warp-in, so the arrival event takes over from the arrived state.
                sb.Append("\n  ").Append(g.Zone.Own ? "own" : "enemy").Append(" ship ").Append(g.Ship.EncounterShip.ShipGUID)
                  .Append(" at ").Append(g.Position.ToString("F0")).Append(" yaw ").Append(rot.eulerAngles.y.ToString("F0"));
                if (sv.sqrMagnitude > 0f) sb.Append(" start v ").Append(sv.magnitude.ToString("0")).Append(" yaw ").Append(Planning.Yaw(sv).ToString("0"));
            }
            Plugin.Log.LogInfo(sb.ToString());
            End();
        }

        // ------------------------------------------------------------------ drawing (called from Planning's render hook)

        private static readonly Color OwnZoneColor = new Color(1f, 0.6f, 0.2f, 0.4f);
        private static readonly Color ReinforcementZoneColor = new Color(0.55f, 0.8f, 1f, 0.4f);
        private static readonly Color GhostColor = new Color(0.5f, 0.9f, 1f, 0.45f);
        private static readonly Color GhostSelectedColor = new Color(0.6f, 1f, 1f, 0.9f);
        private static readonly Color EnemyGhostColor = new Color(1f, 0.3f, 0.25f, 0.5f);

        private static float GhostSize(GalaxyEncounterShip s)
        {
            switch (Planning.SizeClass(s)) { case 1: return 14f; case 2: return 22f; case 3: return 30f; default: return 8f; }
        }

        /// <summary>Thin lines (inside GL.LINES).</summary>
        internal static void DrawLines()
        {
            if (!Active || !initialized) return;
            foreach (var g in ghosts)
            {
                float size = GhostSize(g.Ship);
                if (!g.Zone.Own)
                {
                    // fog of war: size class only
                    Planning.DrawCircle(g.Position, size * 0.6f, EnemyGhostColor, 20);
                    continue;
                }
                if (!showModels.Value)
                {
                    // fallback: outline marker instead of the real model
                    Color c = g == Selected ? GhostSelectedColor : GhostColor;
                    Vector3 f = g.Facing, side = Vector3.Cross(Vector3.up, f);
                    Vector3 nose = g.Position + f * size * 0.6f;
                    Vector3 l = g.Position - f * size * 0.4f - side * size * 0.35f;
                    Vector3 r = g.Position - f * size * 0.4f + side * size * 0.35f;
                    Vector3 tail = g.Position - f * size * 0.2f;
                    Planning.DrawLine(nose, l, c);
                    Planning.DrawLine(l, tail, c);
                    Planning.DrawLine(tail, r, c);
                    Planning.DrawLine(r, nose, c);
                }
                if (g != Selected && Group.Contains(g)) Planning.DrawCircle(g.Position, size * 0.9f, GhostColor, 24);
                // mark the selected ship, its envelopes and its firing arcs
                if (g == Selected)
                {
                    Planning.DrawCircle(g.Position, size * 0.9f, GhostSelectedColor, 24);
                    Spacing.DrawRings(g.Ship, g.Position, Others(g));
                    WeaponPlanning.Draw(g.Ship, g.Position, g.Facing);
                }
            }
        }

        /// <summary>Soft lines (inside GL.QUADS): own deployment zones in the movement-line style, orange.</summary>
        internal static void DrawSoft()
        {
            if (!Active || !initialized) return;
            foreach (var z in zones)
            {
                if (!z.Own) continue;
                Color c = z.Reinforcement ? ReinforcementZoneColor : OwnZoneColor;
                Vector3 fl = z.Area.Corner(1f, -1f), fr = z.Area.Corner(1f, 1f), br = z.Area.Corner(-1f, 1f), bl = z.Area.Corner(-1f, -1f);
                fl.y = fr.y = br.y = bl.y = z.Center.y;
                // the same soft look as the movement arcs (half width 0.55)
                Planning.DrawSoftLine(fl, fr, c, 0.55f);
                Planning.DrawSoftLine(fr, br, c, 0.55f);
                Planning.DrawSoftLine(br, bl, c, 0.55f);
                Planning.DrawSoftLine(bl, fl, c, 0.55f);
            }
            DrawStartArrows();
            DrawEnvelopes();
        }

        private static readonly Color EnvelopeColor = new Color(0.75f, 0.9f, 1f, 0.4f);

        /// <summary>
        /// Flat envelope circles (soft, thinner than the zone outline) around the ships of a zone: with a ship
        /// selected, around the others in its zone at the distance they must keep from it; otherwise around every own
        /// ship at its own envelope.
        /// </summary>
        private static void DrawEnvelopes()
        {
            var sel = Selected;
            foreach (var g in ghosts)
            {
                if (g == null || g.Ship == null || !g.Zone.Own) continue;
                if (sel != null && (g == sel || g.Zone != sel.Zone)) continue;
                float r = sel != null && sel.Ship != null ? Spacing.MinDistance(sel.Ship, g.Ship) : Spacing.OwnEnvelope(g.Ship);
                if (r <= 0.5f) continue;
                const int n = 48;
                Vector3 prev = g.Position + new Vector3(r, 0f, 0f);
                for (int i = 1; i <= n; i++)
                {
                    float a = 2f * Mathf.PI * i / n;
                    Vector3 q = g.Position + new Vector3(Mathf.Cos(a) * r, 0f, Mathf.Sin(a) * r);
                    Planning.DrawSoftLine(prev, q, EnvelopeColor, 0.3f);
                    prev = q;
                }
            }
        }

        private static GUIStyle labelStyle;

        /// <summary>Zone names over the own zones (IMGUI, every repaint while deploying).</summary>
        internal static void OnGUILabels()
        {
            if (!Active || !initialized || Event.current.type != EventType.Repaint) return;
            DrawBox();
            Camera cam = Planning.ArenaCamera();
            if (cam == null) return;
            if (labelStyle == null)
            {
                labelStyle = new GUIStyle(GUI.skin.label) { alignment = TextAnchor.MiddleCenter, fontSize = 15 };
                if (GameSkin.BodyFont != null) labelStyle.font = GameSkin.BodyFont;
            }
            foreach (var z in zones)
            {
                if (!z.Own) continue;
                Vector3 front = z.Area.Center + z.Area.Forward * z.Area.HalfDepth;
                Vector3 sp = cam.WorldToScreenPoint(front);
                if (sp.z <= 0f) continue;
                var r = new Rect(sp.x - 80f, Screen.height - sp.y - 24f, 160f, 20f);
                var old = GUI.color;
                GUI.color = new Color(0f, 0f, 0f, 0.7f);
                GUI.Label(new Rect(r.x + 1f, r.y + 1f, r.width, r.height), z.Label, labelStyle);
                GUI.color = z.Reinforcement ? new Color(0.7f, 0.9f, 1f, 0.95f) : new Color(1f, 0.75f, 0.45f, 0.95f);
                GUI.Label(r, z.Label, labelStyle);
                // Inertia: the starting speed in R under the zone's arrow (or dot)
                float share;
                StartVelocity(z, out share);
                if (Inertia.On)
                {
                    Vector3 tp = cam.WorldToScreenPoint(ArrowBase(z));
                    if (tp.z > 0f)
                    {
                        string text = Mathf.Max(0f, share).ToString("0.0#") + " R";
                        var tr = new Rect(tp.x - 80f, Screen.height - tp.y + 10f, 160f, 20f);
                        GUI.color = new Color(0f, 0f, 0f, 0.7f);
                        GUI.Label(new Rect(tr.x + 1f, tr.y + 1f, tr.width, tr.height), text, labelStyle);
                        GUI.color = StartArrowColor;
                        GUI.Label(tr, text, labelStyle);
                    }
                }
                GUI.color = old;
            }
        }

        internal static string SelectedLabel()
        {
            if (Selected == null) return null;
            return Planning.SizeName(Selected.Ship) + " ship";
        }
    }
}
