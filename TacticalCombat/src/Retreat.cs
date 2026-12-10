using System.Collections.Generic;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace TacticalCombat
{
    /// <summary>
    /// Retreat (the player's ships, tactical battles). The retreat line is the game's own free camera box
    /// (CameraSpeed.VanillaMin / VanillaMax, side to side and front to back; height does not count), drawn as a
    /// striped border when the camera or one of your ships comes near it. A ship that starts a planning turn beyond
    /// it gets a Retreat button above the heading box: it flies that turn as planned and leaves the battle at its end,
    /// with its escorts. It warps out (the game's own ship leave state, as a ship that arrives in reverse).
    ///  - Simulation: at the end of that battle turn the ship is set Inactive (like a reinforcement that has not
    ///    arrived): nothing can target it and it no longer acts. Just before the battle ends it is set Alive again,
    ///    so it counts as a survivor everywhere (battle XP, honorifics, deeds, officers, the battle result).
    ///  - When the last ship of your side that can still fight has left, the battle ends.
    ///  - Blocked as the game blocks a retreat: an enemy that prevents retreat, a fleet that can't move, an attached
    ///    mothership that can't detach. Also: a carrier with squadrons out (recall them first).
    ///  - Enemies don't retreat.
    /// </summary>
    internal static class Retreat
    {
        private static ConfigEntry<bool> enabled;
        private static ConfigEntry<float> showDistance;

        internal static void Init(ConfigFile config)
        {
            enabled = config.Bind("Retreat", "Enabled", true,
                "Your ships beyond the retreat line (the game's own camera box) can leave the battle: a Retreat button above the heading box.");
            showDistance = config.Bind("Retreat", "LineShowDistance", 400f,
                "The striped retreat line shows where the camera or one of your ships is within this distance of it.");
        }

        internal static bool On { get { return enabled == null || enabled.Value; } }

        // ------------------------------------------------------------------ state

        private static readonly HashSet<ulong> pending = new HashSet<ulong>();               // planning: ordered for the coming turn
        private static readonly Dictionary<ulong, int> committed = new Dictionary<ulong, int>(); // ship -> battle turn it leaves at the end of
        private static readonly HashSet<ulong> gone = new HashSet<ulong>();                  // simulation: left the battle
        private static readonly Dictionary<ulong, double> departAt = new Dictionary<ulong, double>(); // ship -> battle time it is gone

        internal static void Clear()
        {
            pending.Clear(); committed.Clear(); gone.Clear(); departAt.Clear(); exits.Clear();
        }

        internal static bool Gone(ulong ship) { return gone.Contains(ship); }

        // ------------------------------------------------------------------ the line

        internal static bool Beyond(Vector3 p)
        {
            Vector3 lo = CameraSpeed.VanillaMin, hi = CameraSpeed.VanillaMax;
            return p.x < lo.x || p.x > hi.x || p.z < lo.z || p.z > hi.z;
        }

        /// <summary>Distance (side to side and front to back) from p to the line, outside or in.</summary>
        private static float DistanceToLine(Vector3 p)
        {
            Vector3 lo = CameraSpeed.VanillaMin, hi = CameraSpeed.VanillaMax;
            if (!Beyond(p)) return Mathf.Min(Mathf.Min(p.x - lo.x, hi.x - p.x), Mathf.Min(p.z - lo.z, hi.z - p.z));
            float dx = Mathf.Max(0f, Mathf.Max(lo.x - p.x, p.x - hi.x)), dz = Mathf.Max(0f, Mathf.Max(lo.z - p.z, p.z - hi.z));
            return Mathf.Sqrt(dx * dx + dz * dz);
        }

        private static readonly Color StripeA = new Color(1f, 0.82f, 0.2f, 0.85f);
        private static readonly Color StripeEdge = new Color(1f, 0.82f, 0.2f, 0.5f);
        private const float Step = 20f, Band = 14f;
        private static readonly List<Vector3> nearPoints = new List<Vector3>(64);

        /// <summary>Inside Planning's GL.LINES block: the striped border where the camera or an own ship is near it.</summary>
        internal static void DrawLine()
        {
            if (!On) return;
            float show = Mathf.Max(50f, showDistance.Value);
            nearPoints.Clear();
            var cam = Planning.DrawCamera;
            if (cam != null && DistanceToLine(cam.transform.position) < show) nearPoints.Add(cam.transform.position);
            foreach (var s in Planning.OwnShips()) if (DistanceToLine(s.Position) < show) nearPoints.Add(s.Position);
            if (nearPoints.Count == 0) return;
            Vector3 lo = CameraSpeed.VanillaMin, hi = CameraSpeed.VanillaMax;
            float y = Planning.GridY;
            // the four sides, each with its outward direction
            Side(new Vector3(lo.x, y, lo.z), new Vector3(hi.x, y, lo.z), new Vector3(0f, 0f, -1f), show);
            Side(new Vector3(hi.x, y, lo.z), new Vector3(hi.x, y, hi.z), new Vector3(1f, 0f, 0f), show);
            Side(new Vector3(hi.x, y, hi.z), new Vector3(lo.x, y, hi.z), new Vector3(0f, 0f, 1f), show);
            Side(new Vector3(lo.x, y, hi.z), new Vector3(lo.x, y, lo.z), new Vector3(-1f, 0f, 0f), show);
        }

        private static void Side(Vector3 a, Vector3 b, Vector3 outward, float show)
        {
            Vector3 d = b - a;
            float len = d.magnitude;
            if (len < 1f) return;
            Vector3 u = d / len;
            int n = Mathf.CeilToInt(len / Step);
            for (int i = 0; i < n; i++)
            {
                Vector3 p0 = a + u * (i * Step), p1 = a + u * Mathf.Min(len, (i + 1) * Step);
                float near = float.MaxValue;
                for (int k = 0; k < nearPoints.Count; k++)
                {
                    Vector3 q = nearPoints[k];
                    float dd = new Vector2(q.x - p0.x, q.z - p0.z).magnitude;
                    if (dd < near) near = dd;
                }
                float fade = 1f - near / (show * 1.5f);
                if (fade <= 0f) continue;
                Color edge = new Color(StripeEdge.r, StripeEdge.g, StripeEdge.b, StripeEdge.a * fade);
                Color stripe = new Color(StripeA.r, StripeA.g, StripeA.b, StripeA.a * fade);
                Planning.DrawLine(p0, p1, edge);                                 // the line itself
                Planning.DrawLine(p0 + outward * Band, p1 + outward * Band, edge); // the band's outer edge
                Planning.DrawLine(p0, p1 + outward * Band, stripe);              // a diagonal stripe per step
            }
        }

        // ------------------------------------------------------------------ planning: the button

        internal static Rect ButtonRect;

        /// <summary>Why this own ship can't retreat now (null: it can).</summary>
        internal static string Blocked(GalaxyEncounterShip ship)
        {
            if (!Beyond(ship.Position)) return "inside";
            var es = ship.EncounterShip;
            var gs = es != null ? es.Ship : null;
            if (gs != null)
            {
                var fleet = gs.Garrison as Fleet;
                if (fleet != null && fleet.CannotMove) return "Can't retreat: its fleet can't move";
                var ms = gs as Mothership;
                if (ms != null && ms.IsAttached && !ms.CanDetach()) return "Can't retreat: the mothership can't detach";
            }
            var ge = ClientReplay.Active;
            var enc = ge != null ? ge.Encounter : null;
            if (enc != null && enc.Groups != null && es != null)
                foreach (var g in enc.Groups)
                {
                    if (g == null) continue;
                    bool mine = false;
                    foreach (var s in g.GetEncounterShips()) if (s == es) { mine = true; break; }
                    if (!mine) continue;
                    var enemy = enc.GetEnemyGroup(g.Index);
                    if (enemy != null && enemy.PreventsEnemyRetreat()) return "Can't retreat: the enemy prevents retreat";
                    break;
                }
            foreach (var kv in SquadronUi.OwnSquadrons())
                if (kv.Key == ship && SquadronUi.Alive(kv.Value) && !SquadronControl.IsDocked(SquadronUi.Guid(kv.Value)))
                    return "Can't retreat: recall its squadrons first";
            return null;
        }

        /// <summary>Planning: the Retreat button above the heading box (above the stealth button when that shows).</summary>
        internal static void OnGUI(GalaxyEncounterShip own)
        {
            ButtonRect = new Rect(0, 0, 0, 0);
            if (!On || own == null || !own.IsValid() || !Planning.IsActive || Deployment.Active || SquadronUi.Selected != null) return;
            ulong cap;
            if (Squads.IsEscort(own, out cap)) return; // escorts leave with their capital
            string why = Blocked(own);
            if (why == "inside") { pending.Remove(Guid(own)); return; }
            Rect anchor = HeadingBox.PanelRect.width > 0f ? HeadingBox.PanelRect : HeadingBox.SlotRect();
            float top = Stealth.ButtonRect.width > 0f ? Stealth.ButtonRect.y : anchor.y;
            ButtonRect = new Rect(anchor.x, top - 34f, anchor.width, 28f);
            ulong g = Guid(own);
            int escorts = Squads.EscortsOf(g).Count;
            string with = escorts > 0 ? " with its " + escorts + (escorts == 1 ? " escort" : " escorts") : "";
            if (why != null)
            {
                pending.Remove(g);
                bool old = GUI.enabled;
                GUI.enabled = false;
                GUI.Button(ButtonRect, why);
                GUI.enabled = old;
                return;
            }
            bool on = pending.Contains(g);
            string text = on ? "Retreating" + with + ": leaves the battle at the end of this turn  ✓"
                             : "Beyond the retreat line: click to retreat" + with + " at the end of this turn";
            if (GUI.Button(ButtonRect, text))
            {
                if (on) pending.Remove(g); else pending.Add(g);
                Plugin.Log.LogInfo(Phase0Logging.Stamp() + " RETREAT ship " + g + (on ? " retreat cancelled" : " ordered to retreat" + with));
            }
        }

        /// <summary>Unit cards and the like: is this own ship ordered to retreat this turn?</summary>
        internal static bool Ordered(GalaxyEncounterShip s) { return s != null && pending.Contains(Guid(s)); }

        private static ulong Guid(GalaxyEncounterShip s) { return s.EncounterShip.EncounterEntityGUID; }

        /// <summary>TurnGate.Release: this turn's retreat orders leave at the end of battle turn 'phase'.</summary>
        internal static void Commit(int phase)
        {
            foreach (var g in pending)
            {
                committed[g] = phase;
                foreach (var e in Squads.EscortsOf(g)) committed[e] = phase;
                Plugin.Log.LogInfo(Phase0Logging.Stamp() + " RETREAT ship " + g + " (and " + Squads.EscortsOf(g).Count + " escort(s)) leaves at the end of battle turn " + phase);
            }
            pending.Clear();
        }

        // ------------------------------------------------------------------ simulation

        private static readonly AccessTools.FieldRef<BattleSimulation, bool> interrupt =
            AccessTools.FieldRefAccess<BattleSimulation, bool>("battleHasToBeInterrupted");

        [HarmonyPatch(typeof(BattleSimulationShip), nameof(BattleSimulationShip.PhaseEnd))]
        private static class Leave
        {
            private static void Postfix(BattleSimulationShip __instance, BattleSimulation simulation)
            {
                try
                {
                    if (simulation == null || __instance == null || committed.Count == 0) return;
                    ulong g = (ulong)__instance.EncounterEntityGUID;
                    int phase;
                    if (!committed.TryGetValue(g, out phase) || phase != simulation.CurrentPhaseIndex) return;
                    committed.Remove(g);
                    if (__instance.Status != EncounterEntityStatus.Alive) return;
                    __instance.SetStatus(EncounterEntityStatus.Inactive, simulation, true);
                    gone.Add(g);
                    departAt[g] = simulation.CurrentTime;
                    Plugin.Log.LogInfo(Phase0Logging.Stamp() + " RETREAT ship " + g + " left the battle at t=" + simulation.CurrentTime.ToString("0.00") + " (battle turn " + phase + ")");
                    if (!SideCanFight(simulation, __instance))
                    {
                        interrupt(simulation) = true;
                        Plugin.Log.LogInfo(Phase0Logging.Stamp() + " RETREAT no ship of that side is left to fight: the battle ends");
                    }
                }
                catch (System.Exception e) { Plugin.Log.LogWarning("Retreat: " + e.Message); }
            }
        }

        private static bool SideCanFight(BattleSimulation sim, BattleSimulationShip ship)
        {
            if (sim.Groups == null) return true;
            foreach (var grp in sim.Groups)
            {
                if (grp == null || grp.Flotillas == null) continue;
                bool mine = false, alive = false;
                foreach (var f in grp.Flotillas)
                {
                    if (f == null || f.Ships == null) continue;
                    foreach (var s in f.Ships)
                    {
                        if (s == null) continue;
                        if (s == ship) mine = true;
                        if (s.Status == EncounterEntityStatus.Alive) alive = true;
                    }
                }
                if (mine) return alive;
            }
            return true;
        }

        /// <summary>A ship that left does nothing more (its weapons, squadron bays and repairs stop).</summary>
        [HarmonyPatch(typeof(BattleSimulationShip), nameof(BattleSimulationShip.PhaseUpdate))]
        private static class Idle
        {
            private static bool Prefix(BattleSimulationShip __instance)
            {
                return gone.Count == 0 || __instance == null || !gone.Contains((ulong)__instance.EncounterEntityGUID);
            }
        }

        /// <summary>Before the battle-end processing (and before every other mod hook there): the ships that left are alive again, so they survive.</summary>
        [HarmonyPatch(typeof(BattleSimulation), nameof(BattleSimulation.LastPhaseStart))]
        [HarmonyPriority(Priority.First)]
        private static class Survive
        {
            private static void Prefix(BattleSimulation __instance)
            {
                if (gone.Count == 0 || __instance.Groups == null) return;
                try
                {
                    foreach (var grp in __instance.Groups)
                    {
                        if (grp == null || grp.Flotillas == null) continue;
                        foreach (var f in grp.Flotillas)
                        {
                            if (f == null || f.Ships == null) continue;
                            foreach (var s in f.Ships)
                            {
                                if (s == null || !gone.Contains((ulong)s.EncounterEntityGUID) || s.Status != EncounterEntityStatus.Inactive) continue;
                                s.SetStatus(EncounterEntityStatus.Alive, __instance, true);
                                Plugin.Log.LogInfo(Phase0Logging.Stamp() + " RETREAT ship " + (ulong)s.EncounterEntityGUID + " survives the battle (retreated)");
                            }
                        }
                    }
                }
                catch (System.Exception e) { Plugin.Log.LogWarning("Retreat: " + e.Message); }
            }
        }

        [HarmonyPatch(typeof(ServerEncounter), nameof(ServerEncounter.CreateEncounterController))]
        private static class NewBattle
        {
            private static void Prefix() { Clear(); }
        }

        // ------------------------------------------------------------------ replay: the warp-out

        // The game's warp-in, run backwards in order: the ship's FTL module fires its arrive effects (the portal; some
        // are timed before the arrival moment), then the ship covers 500 units in 0.25 s (the arrival glide,
        // Registry ArrivalAttackerStartingOffset / ArrivalAttackerMotionDuration) while its hull is in the Arriving
        // state. Here the portal opens 500 units ahead of the ship, the ship accelerates into it over 0.25 s and its
        // visuals leave as it goes in. The glide is added to the mod's own pose (ExitOffset); the game's formation
        // offset is overwritten by the tactical motion. All of it is keyed to replay time, so a rewind undoes it.
        private const float ExitDistance = 500f, ExitDuration = 0.25f;
        private const double ExitLead = 0.6; // the glide starts this long before the turn ends

        private class Exit
        {
            public readonly List<KeyValuePair<double, object[]>> fx = new List<KeyValuePair<double, object[]>>(); // fire time -> (module, fx, offset)
            public int next;
            public bool left;
        }

        private static readonly Dictionary<GalaxyEncounterShip, Exit> exits = new Dictionary<GalaxyEncounterShip, Exit>();
        private static readonly System.Reflection.MethodInfo hideAll = AccessTools.Method(typeof(GalaxyEncounterShip), "HideAllVisuals");
        private static readonly System.Reflection.FieldInfo arriveEvents = AccessTools.Field(typeof(GalaxyModuleFTL), "ftlArriveEvents");
        private static readonly System.Reflection.MethodInfo launchFx = AccessTools.Method(typeof(GalaxyModuleFTL), "LaunchFx");
        private static bool warned;

        private static double GlideStart(double departTime) { return departTime - ExitLead; }

        /// <summary>The exit glide (units straight ahead) of a retreating ship at replay time t (0: none).</summary>
        internal static float ExitOffset(ulong ship, double t)
        {
            double at;
            if (departAt.Count == 0 || !departAt.TryGetValue(ship, out at)) return 0f;
            double x = (t - GlideStart(at)) / ExitDuration;
            if (x <= 0) return 0f;
            if (x > 1) x = 1;
            return ExitDistance * (float)(x * x); // accelerating, the arrival's deceleration reversed
        }

        /// <summary>The portal: the FTL modules' arrive effects, at their own delays around the glide's start.</summary>
        private static Exit Plan(GalaxyEncounterShip s, double depart)
        {
            var e = new Exit();
            double start = GlideStart(depart);
            var sb = new System.Text.StringBuilder();
            if (arriveEvents != null && launchFx != null)
                foreach (var ftl in s.GetComponentsInChildren<GalaxyModuleFTL>(true))
                {
                    var evs = arriveEvents.GetValue(ftl) as GalaxyModuleFTL.FTLEvent[];
                    if (evs == null) continue;
                    foreach (var ev in evs)
                    {
                        if (ev == null || ev.Fx == null) continue;
                        double at = System.Math.Min(start + ev.Delay, depart - 0.05); // the replay stops at the turn's end
                        e.fx.Add(new KeyValuePair<double, object[]>(at, new object[] { ftl, ev.Fx, ev.Offset }));
                        sb.Append(' ').Append(ev.Delay.ToString("0.00"));
                    }
                }
            e.fx.Sort((a, b) => a.Key.CompareTo(b.Key));
            Plugin.Log.LogInfo("RETREAT ship " + s.EncounterShip.EncounterEntityGUID + " exit: " + e.fx.Count + " portal effect(s), delays" + (sb.Length > 0 ? sb.ToString() : " none"));
            return e;
        }

        private static void Fire(GalaxyEncounterShip s, object[] f, float late)
        {
            var ftl = (GalaxyModuleFTL)f[0];
            // 500 ahead along the ship's heading, as an offset local to the FTL module (LaunchFx applies TransformPoint)
            Vector3 world = ftl.transform.TransformPoint((Vector3)f[2]) + s.Rotation * Vector3.forward * ExitDistance;
            launchFx.Invoke(ftl, new object[] { f[1], ftl.transform.InverseTransformPoint(world), late });
        }

        /// <summary>Every frame: the portal effects and the ships leaving, by replay time; back in if the replay rewinds.</summary>
        internal static void Frame()
        {
            if (departAt.Count == 0) return;
            var ge = ClientReplay.Active;
            if (ge == null) return;
            var ships = Planning.AllShips();
            if (ships == null) return;
            double now = ge.CurrentTime;
            for (int i = 0; i < ships.Count; i++)
            {
                var s = ships[i];
                if (s == null || s.EncounterShip == null) continue;
                double depart;
                ulong guid = s.EncounterShip.EncounterEntityGUID;
                if (!departAt.TryGetValue(guid, out depart)) continue;
                try
                {
                    Exit e;
                    if (!exits.TryGetValue(s, out e)) exits[s] = e = Plan(s, depart);
                    double start = GlideStart(depart);
                    double first = e.fx.Count > 0 ? System.Math.Min(e.fx[0].Key, start) : start;
                    if (now < first - 0.01)
                    {
                        // before the exit (or the replay was rewound to before it)
                        if (e.left)
                        {
                            foreach (var m in s.GetComponentsInChildren<IGalaxyModule>(true)) m.ArriveIn(0f, GalaxyModuleStatusModifier.None);
                            Plugin.Log.LogInfo(Phase0Logging.Stamp() + " RETREAT ship " + guid + " back in view (replay rewound)");
                        }
                        e.left = false;
                        e.next = 0;
                        continue;
                    }
                    while (e.next < e.fx.Count && e.fx[e.next].Key <= now)
                    {
                        Fire(s, e.fx[e.next].Value, (float)(now - e.fx[e.next].Key));
                        e.next++;
                    }
                    if (!e.left && now >= start)
                    {
                        // the hull, turrets and shields leave over the glide
                        if (hideAll != null) hideAll.Invoke(s, new object[] { (double)ExitDuration });
                        else foreach (var m in s.GetComponentsInChildren<IGalaxyModule>(true)) m.LeaveIn(ExitDuration);
                        e.left = true;
                        Plugin.Log.LogInfo(Phase0Logging.Stamp() + " RETREAT ship " + guid + " warps out at replay time " + now.ToString("0.00"));
                    }
                }
                catch (System.Exception ex)
                {
                    departAt.Remove(guid);
                    if (!warned) { warned = true; Plugin.Log.LogWarning("Retreat: warp-out failed: " + ex); }
                }
            }
        }
    }
}
