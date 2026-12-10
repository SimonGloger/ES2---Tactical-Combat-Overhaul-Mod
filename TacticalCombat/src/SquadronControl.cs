using System.Collections.Generic;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace TacticalCombat
{
    /// <summary>
    /// Server side of player-controlled fighter and bomber squadrons in tactical battles. Single player, one
    /// process: the planner (client) writes the orders, the battle simulation (server) reads them.
    ///
    /// The player's squadrons start every battle phase 1 docked in their carrier's hangar (pinned to it, not
    /// targetable, hidden on the client) and stay there until ordered out:
    ///  - Move: fly to a point (360°), then hold there.
    ///  - Attack (bombers): the game's own assault mission, restricted to the ordered ship.
    ///  - Guard (fighters): the game's own escort mission on that friendly ship; its intercept missions only react
    ///    to enemy squadrons within GuardRadius of the guarded ship (fighters as flak).
    ///  - Escort (fighters): the game's own bomber-escort mission (offensive stance) on that friendly bomber
    ///    squadron; damage to the bomber is taken by its escorts first (shared health pool).
    ///  - Recall: fly back to the carrier and dock.
    /// Every squadron (both sides) flies at most FighterRange / BomberRange per phase.
    /// Enemy squadrons are run the same way (AiManaged): in the hangar until the mod's enemy AI (EnemySquadrons) orders
    /// them out; with EnemySquadronsByMod off they keep the game's AI.
    /// </summary>
    internal static class SquadronControl
    {
        internal enum Kind { Hangar, Move, Attack, Guard, Escort, Recall }

        internal class Order
        {
            public Kind Kind;
            public ulong Target;
            public Vector3 Point;
            public int Version;
        }

        private class State
        {
            public bool Seen, Docked;
            public int AppliedVersion = -1;
            public double LastTime = -1;
            public double NextShot;
            public float OrbitAngle = float.NaN;
            public Vector3 Station;       // guard: direction of its spot on the sphere around the guarded ship (zero: none yet)
            public ulong StationFor;      // the ship that spot belongs to
            public bool Engaged;          // attack: in the game's attack run (until the target changes or it is far away)
            public ulong EngagedTarget;
            public int GuardMode = -1;    // 0 orbit, 1 intercept (logged on change)
        }

        /// <summary>Squadron encounter GUID -> order (missing: stay docked / dock again).</summary>
        internal static readonly Dictionary<ulong, Order> Orders = new Dictionary<ulong, Order>();
        /// <summary>Player squadron GUIDs (registered by the client).</summary>
        internal static readonly HashSet<ulong> Controlled = new HashSet<ulong>();
        /// <summary>AI squadrons the mod runs the same way (hangar, orders from EnemySquadrons), registered by the server.</summary>
        internal static readonly HashSet<ulong> AiManaged = new HashSet<ulong>();

        /// <summary>Run by the mod's orders (the player's, or the enemy AI's): hangar, launch, flight, missions restricted.</summary>
        internal static bool Managed(ulong squadron) { return Controlled.Contains(squadron) || AiManaged.Contains(squadron); }

        internal static bool AiSquadrons { get { return aiSquadrons == null || aiSquadrons.Value; } }
        private static readonly Dictionary<ulong, State> states = new Dictionary<ulong, State>();
        /// <summary>Docked / launched history per squadron (simulation time, docked) for the client replay.</summary>
        private static readonly Dictionary<ulong, List<KeyValuePair<double, bool>>> history = new Dictionary<ulong, List<KeyValuePair<double, bool>>>();
        private static int versionCounter;

        private static ConfigEntry<float> fighterRange, bomberRange, guardRadius, dockDistance, guardFlakInterval, guardFlakDamage;
        private static ConfigEntry<int> maxGuards;
        private static ConfigEntry<float> selfFlakRadius, orbitRadius;
        private static ConfigEntry<bool> fightersAttackShips, aiSquadrons;
        private static ConfigEntry<float> dogfightRange, dogfightInterval;
        private static ConfigEntry<float> squadronSpacing;
        private static ConfigEntry<int> attackVolleys;

        /// <summary>Launched squadrons keep this far apart (no collisions, only a push while the mod flies them).</summary>
        internal static float SquadronSpacing { get { return squadronSpacing != null ? Mathf.Max(0f, squadronSpacing.Value) : 10f; } }

        /// <summary>Volleys the client draws per squadron attack on a ship (1 = vanilla).</summary>
        internal static int AttackVolleys { get { return attackVolleys != null ? Mathf.Clamp(attackVolleys.Value, 1, 6) : 3; } }

        // launched squadrons (both sides) at their last update: the spacing push looks at these
        private struct Spot { public Vector3 P; public double T; }
        private static readonly Dictionary<ulong, Spot> spots = new Dictionary<ulong, Spot>();

        /// <summary>Off by default: the attack priority list and attack orders are for bombers only. The code paths for
        /// fighters exist (UI slots, orders, server priorities) and are switched on by this setting.</summary>
        internal static bool FightersAttackShips { get { return fightersAttackShips != null && fightersAttackShips.Value; } }

        /// <summary>May this squadron be given attack orders / priorities against ships?</summary>
        internal static bool CanAttackShips(bool bomber) { return bomber || FightersAttackShips; }

        /// <summary>Attack priorities per squadron (encounter GUIDs of enemy ships, slot 1..3; 0 = empty).</summary>
        internal static readonly Dictionary<ulong, ulong[]> Priorities = new Dictionary<ulong, ulong[]>();

        internal static ulong[] PrioritiesOf(ulong squadron)
        {
            ulong[] p;
            if (!Priorities.TryGetValue(squadron, out p)) Priorities[squadron] = p = new ulong[3];
            return p;
        }
        internal static int MaxGuardsPerShip { get { return Mathf.Max(1, maxGuards.Value); } }

        /// <summary>Guards a ship may have: MaxGuardsPerShip on small hulls, 2 more per size class above (medium +2, large +4, huge +6).</summary>
        internal static int MaxGuardsFor(GalaxyEncounterShip ship) { return MaxGuardsPerShip + 2 * (ship != null ? Planning.SizeClass(ship) : 0); }
        internal static float FighterRange { get { return Mathf.Max(10f, fighterRange.Value) * Inertia.Arena; } }
        internal static float BomberRange { get { return Mathf.Max(10f, bomberRange.Value) * Inertia.Arena; } }
        internal static float GuardRadius { get { return Mathf.Max(10f, guardRadius.Value); } }
        private static float phaseDuration = 15f;
        internal static float PhaseDuration { get { return phaseDuration; } }

        internal static void Init(ConfigFile config)
        {
            fighterRange = config.Bind("Squadrons", "FighterRange", 400f, "Distance a fighter squadron may fly per phase.");
            bomberRange = config.Bind("Squadrons", "BomberRange", 300f, "Distance a bomber squadron may fly per phase.");
            guardRadius = config.Bind("Squadrons", "GuardRadius", 150f, "Fighters guarding a ship intercept enemy squadrons within this distance of it.");
            guardFlakInterval = config.Bind("Squadrons", "GuardFlakInterval", 1f, "Seconds between two shots of a guarding fighter squadron at incoming missiles / boarding pods.");
            guardFlakDamage = config.Bind("Squadrons", "GuardFlakDamageFactor", 1f, "Damage of such a shot, as a share of the squadron's own damage (scaled by its surviving fighters).");
            maxGuards = config.Bind("Squadrons", "MaxGuardsPerShip", 2, "How many squadrons may guard the same small ship (fighters and repair bots); 2 more per larger hull size.");
            dockDistance = config.Bind("Squadrons", "DockDistance", 25f, "A recalled squadron docks once it is this close to its carrier.");
            fightersAttackShips = config.Bind("Squadrons", "FightersAttackShips", false, "Let fighter squadrons take attack orders and attack priorities against ships (bombers always can).");
            orbitRadius = config.Bind("Squadrons", "GuardOrbitRadius", 50f, "Guarding fighters circle their ship at this distance while nothing comes to intercept.");
            dogfightRange = config.Bind("Squadrons", "DogfightRange", 40f, "Fighters and repair bots ordered onto an enemy squadron shoot at it from within this distance.");
            dogfightInterval = config.Bind("Squadrons", "DogfightInterval", 2f, "Seconds between two shots of a squadron at the enemy squadron it was ordered to attack (an enemy fighter squadron shoots back as often).");
            selfFlakRadius = config.Bind("Squadrons", "FighterFlakRadius", 50f, "Fighters that are not guarding a ship shoot down missiles and boarding pods within this distance of themselves.");
            squadronSpacing = config.Bind("Squadrons", "SquadronSpacing", 10f, "Launched squadrons keep at least this far apart while the mod flies them (approach, move, recall, guard spots). They never collide; they only push apart. 0 = off.");
            attackVolleys = config.Bind("Squadrons", "AttackVolleys", 3, "Visual only: each squadron attack on a ship is drawn as this many volleys spread over the time until its next attack, each fired by half of its guns. 1 = the game's single volley. Damage is unchanged.");
            aiSquadrons = config.Bind("Squadrons", "EnemySquadronsByMod", true, "Enemy squadrons start in their carrier's hangar like the player's and take orders from the mod's enemy AI each battle turn (fighters guard ships or bombers, or hunt launched player squadrons; bombers attack; repair bots repair). Off: the game's own squadron AI.");
        }

        internal static void Clear()
        {
            Orders.Clear();
            Priorities.Clear();
            Controlled.Clear();
            AiManaged.Clear();
            humanGroups.Clear();
            states.Clear();
            history.Clear();
            samples.Clear();
            spots.Clear();
            lostSquadrons.Clear();
            AttackRuns.Clear();
            Stealth.Clear();
            Blast.Clear();
            WeaponCadence.Clear();
            CitadelBattery.Clear();
        }

        internal static Order OrderOf(ulong squadron)
        {
            Order o;
            return Orders.TryGetValue(squadron, out o) ? o : null;
        }

        internal static void SetOrder(ulong squadron, Kind kind, ulong target, Vector3 point)
        {
            Orders[squadron] = new Order { Kind = kind, Target = target, Point = point, Version = ++versionCounter };
            Plugin.Log.LogInfo(Phase0Logging.Stamp() + " SQUADRON " + squadron + " order " + kind + (target != 0 ? " target " + target : "") +
                               (kind == Kind.Move ? " point " + point.ToString("F0") : ""));
        }

        internal static float RangeOf(bool bomber) { return bomber ? BomberRange : FighterRange; }

        /// <summary>Is the squadron in its hangar at this simulation time (client replay)?</summary>
        internal static bool IsDockedAt(ulong squadron, double time)
        {
            List<KeyValuePair<double, bool>> h;
            if (!history.TryGetValue(squadron, out h) || h.Count == 0) return false;
            if (time < h[0].Key) return h[0].Value; // before the first record: as it started (in its hangar)
            bool docked = false;
            for (int i = 0; i < h.Count; i++)
            {
                if (h[i].Key > time + 1e-6) break;
                docked = h[i].Value;
            }
            return docked;
        }

        /// <summary>Docked now on the server (latest state).</summary>
        internal static bool IsDocked(ulong squadron)
        {
            State s;
            return states.TryGetValue(squadron, out s) && s.Docked;
        }

        // ------------------------------------------------------------------ helpers

        private static readonly AccessTools.FieldRef<BattleSimulationModule, BattleSimulationShipSection> sectionRef =
            AccessTools.FieldRefAccess<BattleSimulationModule, BattleSimulationShipSection>("section");
        private static readonly AccessTools.FieldRef<BattleSimulationModule_Squadron, SquadronMainMission> currentMissionRef =
            AccessTools.FieldRefAccess<BattleSimulationModule_Squadron, SquadronMainMission>("currentMainMission");
        private static readonly AccessTools.FieldRef<BattleSimulationModule_Squadron, SquadronMainMission> pendingMissionRef =
            AccessTools.FieldRefAccess<BattleSimulationModule_Squadron, SquadronMainMission>("pendingMainMission");
        private static readonly FastInvokeHandler setStance =
            MethodInvoker.GetHandler(AccessTools.PropertySetter(typeof(BattleSimulationModule_Squadron), nameof(BattleSimulationModule_Squadron.StanceDefinition)));

        internal static bool IsTactical(BattleSimulation simulation)
        {
            // a battle with a human in manual mode is gated from its first battle phase on; its arrival counts too
            return TurnGate.Enabled && simulation != null && simulation.ServerEncounter != null &&
                   (TurnGate.HasHeld(Phase0Logging.Key(simulation.ServerEncounter)) || TurnGate.HasManualHuman(simulation.ServerEncounter.GetEncounter()));
        }

        private static BattleSimulationShip Carrier(BattleSimulationModule_Squadron sq)
        {
            var section = sectionRef(sq);
            return section != null ? section.Ship : null;
        }

        private static bool IsBomber(BattleSimulationModule_Squadron sq)
        {
            return sq.SquadronModuleDefinition != null && sq.SquadronModuleDefinition.Type == SquadronModuleDefinition.SquadronType.Bomber;
        }

        internal static IBattleSimulationEntity Entity(BattleSimulation sim, ulong guid)
        {
            IBattleSimulationEntity e;
            return guid != 0 && sim.TryGetValue(guid, out e) ? e : null;
        }

        private static readonly Dictionary<ulong, bool> humanGroups = new Dictionary<ulong, bool>();

        /// <summary>Is this group (by encounter GUID) a human player's? Known on the server from the first tick.</summary>
        private static bool HumanGroup(BattleSimulation sim, ulong group)
        {
            bool human;
            if (humanGroups.TryGetValue(group, out human)) return human;
            human = false;
            var enc = sim.ServerEncounter != null ? sim.ServerEncounter.GetEncounter() : null;
            if (enc != null && enc.Groups != null)
                foreach (var g in enc.Groups)
                {
                    if (g == null || (ulong)g.EncounterEntityGUID != group || g.Contenders == null) continue;
                    foreach (var c in g.Contenders)
                        if (c != null && c.Empire != null && !c.Empire.IsControlledByAI) human = true;
                }
            humanGroups[group] = human;
            return human;
        }

        /// <summary>A player squadron: registered by the client, or (before the client knows it) in a human group.</summary>
        private static bool Mine(BattleSimulationModule_Squadron sq, BattleSimulation sim)
        {
            ulong guid = sq.EncounterEntityGUID;
            if (Controlled.Contains(guid)) return true;
            if (!HumanGroup(sim, (ulong)sq.GroupEncounterGUID)) return false;
            Controlled.Add(guid);
            return true;
        }

        private static bool Gone(EncounterEntityStatus s) { return s == EncounterEntityStatus.Destroyed || s == EncounterEntityStatus.Eliminated; }

        private static bool Alive(IBattleSimulationEntity e)
        {
            var be = e as BattleSimulationEntity;
            return be != null && be.Status == EncounterEntityStatus.Alive;
        }

        private static State StateOf(ulong guid)
        {
            State s;
            if (!states.TryGetValue(guid, out s)) states[guid] = s = new State();
            return s;
        }

        private static void Record(ulong guid, double time, bool docked)
        {
            List<KeyValuePair<double, bool>> h;
            if (!history.TryGetValue(guid, out h)) history[guid] = h = new List<KeyValuePair<double, bool>>();
            h.Add(new KeyValuePair<double, bool>(time, docked));
        }

        private static void StopMissions(BattleSimulationModule_Squadron sq)
        {
            try
            {
                var cur = currentMissionRef(sq);
                if (cur != null) { cur.Stop(true); cur.Dispose(); }
                var pen = pendingMissionRef(sq);
                if (pen != null) pen.Dispose();
            }
            catch (System.Exception e) { Plugin.Log.LogWarning("SquadronControl: stopping missions failed: " + e.Message); }
            currentMissionRef(sq) = null;
            pendingMissionRef(sq) = null;
            if (sq.CurrentMotionIntention != null)
            {
                try { sq.CurrentMotionIntention.Dispose(); } catch { }
                sq.CurrentMotionIntention = null;
            }
        }

        private static void SetStance(BattleSimulationModule_Squadron sq, BattleSimulation sim, SquadronStanceDefinition.StanceType type)
        {
            var selector = sq.SquadronModuleDefinition != null ? sq.SquadronModuleDefinition.StanceSelectorDefinition : null;
            var stance = selector != null ? selector.GetFirstStanceFromType(type) : null;
            if (stance == null || stance == sq.StanceDefinition) return;
            sim.Unregister(sq);
            setStance(sq, stance);
            sim.Register(sq);
            Plugin.Log.LogInfo(Phase0Logging.Stamp() + " SQUADRON " + (ulong)sq.EncounterEntityGUID + " stance -> " + stance.Name);
        }

        private static void Pin(BattleSimulationModule_Squadron sq)
        {
            var c = Carrier(sq);
            if (c == null) return;
            sq.SetPosition(c.Position);
            sq.SetRotation(c.Rotation);
        }

        private static void Dock(BattleSimulationModule_Squadron sq, BattleSimulation sim, State st, string why)
        {
            StopMissions(sq);
            st.Docked = true;
            Pin(sq);
            Record(sq.EncounterEntityGUID, sim.CurrentTime, true);
            Plugin.Log.LogInfo(Phase0Logging.Stamp() + " SQUADRON " + (ulong)sq.EncounterEntityGUID + " docked (" + why + ") t=" + sim.CurrentTime.ToString("F1"));
        }

        // ------------------------------------------------------------------ the squadron's update

        [HarmonyPatch(typeof(BattleSimulationModule_Squadron), nameof(BattleSimulationModule_Squadron.PhaseUpdate))]
        private static class Update
        {
            // __state: the mod moved the squadron itself this tick (hangar, move, recall)
            private static void Postfix(BattleSimulationModule_Squadron __instance, BattleSimulation simulation, bool __state)
            {
                if (!IsTactical(simulation) || !Managed(__instance.EncounterEntityGUID)) return;
                RecordSample(__instance, simulation.CurrentTime, __state || IsDocked(__instance.EncounterEntityGUID));
            }

            private static readonly HashSet<string> reported = new HashSet<string>();

            private static System.Exception Finalizer(System.Exception __exception, BattleSimulationModule_Squadron __instance)
            {
                if (__exception == null) return null;
                string key = (ulong)__instance.EncounterEntityGUID + ":" + __exception.GetType().Name + ":" + __exception.Message;
                if (reported.Add(key))
                    Plugin.Log.LogWarning("SquadronControl: squadron " + (ulong)__instance.EncounterEntityGUID + " update threw (contained, the other entities keep updating): " + __exception);
                return null;
            }

            private static bool Prefix(BattleSimulationModule_Squadron __instance, BattleSimulation simulation, out bool __state)
            {
                __state = false;
                bool run = Run(__instance, simulation);
                __state = !run;
                return run;
            }

            private static bool Run(BattleSimulationModule_Squadron __instance, BattleSimulation simulation)
            {
                if (!IsTactical(simulation)) return true;
                try
                {
                    if (simulation.PhasesDuration != null && simulation.CurrentPhaseIndex >= 0 && simulation.CurrentPhaseIndex < simulation.PhasesDuration.Length)
                        phaseDuration = Mathf.Max(1f, (float)simulation.PhasesDuration[simulation.CurrentPhaseIndex]);
                    ulong guid = __instance.EncounterEntityGUID;
                    // every squadron that is not destroyed: squadrons in a hangar can still be "Inactive" (the game
                    // only makes them "Alive" when their carrier's spawn completes), and those were left to the game
                    if (!Mine(__instance, simulation))
                    {
                        // the enemy AI's squadrons: the same hangar and orders, given by EnemySquadrons
                        if (!AiSquadrons) return true;
                        if (!Gone(__instance.Status) && AiManaged.Add(guid))
                            Plugin.Log.LogInfo(Phase0Logging.Stamp() + " SQUADRON " + guid + " (enemy) run by the mod: hangar until the enemy AI orders it out");
                    }
                    if (Gone(__instance.Status)) return true;
                    var st = StateOf(guid);
                    if (!st.Seen)
                    {
                        var carrier = Carrier(__instance);
                        Plugin.Log.LogInfo(Phase0Logging.Stamp() + " SQUADRON " + guid + " first update: status " + __instance.Status +
                                           ", phase " + simulation.CurrentPhaseIndex + (simulation.IsBattlePhase ? " (battle)" : " (arrival)") +
                                           ", carrier " + (carrier != null ? (ulong)carrier.EncounterEntityGUID + " at " + Vector3.Distance(carrier.Position, __instance.Position).ToString("0") : "none"));
                        st.Seen = true;
                        Dock(__instance, simulation, st, "battle start"); // in the hangar until ordered out
                    }
                    double dt = st.LastTime < 0 ? 0 : simulation.CurrentTime - st.LastTime;
                    st.LastTime = simulation.CurrentTime;
                    if (!simulation.IsBattlePhase) { Pin(__instance); return false; } // arrival: stays docked
                    var order = OrderOf(guid);
                    Kind kind = order != null ? order.Kind : Kind.Hangar;
                    if (kind == Kind.Attack && AttackRuns.TakeFinished(guid))
                    {
                        // the attack run is over (2 battle turns): break off and fly home; a new run needs a new approach
                        SetOrder(guid, Kind.Recall, 0, Vector3.zero);
                        order = OrderOf(guid);
                        kind = Kind.Recall;
                    }
                    if (order != null && order.Version != st.AppliedVersion)
                    {
                        st.AppliedVersion = order.Version;
                        Apply(__instance, simulation, st, order);
                    }
                    else if (order == null && st.AppliedVersion != 0 && !st.Docked)
                    {
                        st.AppliedVersion = 0;
                        StopMissions(__instance); // no order any more: back to the hangar
                    }

                    if (st.Docked) { spots.Remove(guid); Pin(__instance); return false; }
                    spots[guid] = new Spot { P = __instance.Position, T = simulation.CurrentTime };
                    bool bot = RepairBots.IsBot(__instance);
                    if (!IsBomber(__instance) && !bot && kind != Kind.Guard)
                        GuardFlak(__instance, simulation, st, __instance, FighterFlakRadius);
                    switch (kind)
                    {
                        case Kind.Hangar:
                        case Kind.Recall:
                            {
                                var c = Carrier(__instance);
                                if (c == null || c.Status != EncounterEntityStatus.Alive) return true; // carrier lost: free flight
                                if (Vector3.Distance(__instance.Position, c.Position) <= dockDistance.Value)
                                {
                                    Dock(__instance, simulation, st, "recalled");
                                    Orders.Remove(guid);
                                    return false;
                                }
                                FlyTowards(__instance, c.Position, dt, true, simulation.CurrentTime);
                                return false;
                            }
                        case Kind.Move:
                            FlyTowards(__instance, order.Point, dt, false, simulation.CurrentTime);
                            return false;
                        default:
                            // attack / guard / escort: the game's own missions, restricted to the ordered target
                            var target = Entity(simulation, order.Target);
                            if (kind == Kind.Attack && (target == null || GoneEntity(target)))
                            {
                                // that target is destroyed: the next one on the priority list
                                ulong next = NextPriority(simulation, guid, order.Target);
                                if (next != 0)
                                {
                                    Plugin.Log.LogInfo(Phase0Logging.Stamp() + " SQUADRON " + guid + " target " + order.Target + " gone: next priority " + next);
                                    SetOrder(guid, Kind.Attack, next, Vector3.zero);
                                    return false;
                                }
                            }
                            if (target != null && !GoneEntity(target) && !Alive(target)) return false; // not spawned yet: wait
                            if (target == null || !Alive(target))
                            {
                                // target gone: hold where it is
                                var be = target as BattleSimulationEntity;
                                Plugin.Log.LogInfo(Phase0Logging.Stamp() + " SQUADRON " + guid + " target " + order.Target +
                                                   (target == null ? " not found" : " is " + (be != null ? be.Status.ToString() : target.GetType().Name)) + ": holding");
                                SetOrder(guid, Kind.Move, 0, __instance.Position);
                                return false;
                            }
                            if (kind == Kind.Attack && target is BattleSimulationModule_Squadron && IsDocked(order.Target))
                            {
                                // the squadron it was hunting went back into its hangar: hold here (out of reach in there)
                                Plugin.Log.LogInfo(Phase0Logging.Stamp() + " SQUADRON " + guid + " target squadron " + order.Target + " docked: holding");
                                SetOrder(guid, Kind.Move, 0, __instance.Position);
                                return false;
                            }
                            if (kind == Kind.Attack && target is BattleSimulationModule_Squadron)
                            {
                                // fighters / repair bots on an enemy squadron: the mod's dogfight (the game has no mission for it)
                                Dogfight(__instance, simulation, st, (BattleSimulationModule_Squadron)target, dt);
                                return false;
                            }
                            if (kind == Kind.Attack)
                            {
                                var te = target as BattleSimulationEntity;
                                if (te != null)
                                {
                                    if (st.EngagedTarget != order.Target) { st.Engaged = false; st.EngagedTarget = order.Target; }
                                    float d = Vector3.Distance(__instance.Position, te.Position);
                                    // the attack starts inside the target's envelope (by its size); the game's attack passes may swing
                                    // out of it, so only well outside (3 envelopes) does the mod fly the squadron back in
                                    float engage = Spacing.EnvelopeOf(SizeClass(te));
                                    if (!st.Engaged && d <= engage) { st.Engaged = true; Plugin.Log.LogInfo(Phase0Logging.Stamp() + " SQUADRON " + guid + " in the envelope of " + order.Target + " (" + engage.ToString("0") + "): attack run"); }
                                    else if (st.Engaged && d > engage * 3f) st.Engaged = false;
                                    if (!st.Engaged)
                                    {
                                        FlyTowards(__instance, te.Position, dt, true, simulation.CurrentTime);
                                        return false;
                                    }
                                }
                            }
                            if (kind == Kind.Guard && bot)
                            {
                                // repair bots: orbit the ship close in and repair it once per battle turn (no flak, no intercepts)
                                var patient = target as BattleSimulationEntity;
                                if (patient != null)
                                {
                                    Station(__instance, st, order.Target, patient.Position, dt, simulation.CurrentTime, SizeClass(patient));
                                    RepairBots.Repair(__instance, patient, simulation);
                                }
                                return false;
                            }
                            if (kind == Kind.Guard)
                            {
                                var guarded = target as BattleSimulationEntity;
                                GuardFlak(__instance, simulation, st, guarded, GuardRadius);
                                // nothing to intercept: circle the guarded ship (the game's mission takes over when enemy squadrons come close)
                                bool intercept = guarded == null || EnemySquadronNear(simulation, __instance, guarded.Position, GuardRadius);
                                if ((intercept ? 1 : 0) != st.GuardMode)
                                {
                                    st.GuardMode = intercept ? 1 : 0;
                                    Plugin.Log.LogInfo(Phase0Logging.Stamp() + " SQUADRON " + guid + (intercept ? " guard: intercepting" : " guard: circling") + " ship " + order.Target);
                                }
                                if (!intercept)
                                {
                                    Station(__instance, st, order.Target, guarded.Position, dt, simulation.CurrentTime, SizeClass(guarded));
                                    return false;
                                }
                            }
                            if (kind == Kind.Escort)
                            {
                                // escorting fighters circle their bombers close in (the game's escort mission left them
                                // parked beside them); enemy squadrons near the bombers: the game's mission intercepts
                                var bomber = target as BattleSimulationEntity;
                                if (bomber != null && !EnemySquadronNear(simulation, __instance, bomber.Position, GuardRadius))
                                {
                                    Orbit(__instance, st, bomber.Position, dt, simulation.CurrentTime, EscortOrbitRadius);
                                    return false;
                                }
                            }
                            return true;
                    }
                }
                catch (System.Exception e)
                {
                    Plugin.Log.LogWarning("SquadronControl: update failed: " + e);
                    return true;
                }
            }
        }

        // ------------------------------------------------------------------ guarding fighters as flak

        private static readonly Amplitude.StaticString SalvoHealth = SimulationProperties.Salvo.Health;
        private static readonly Amplitude.StaticString SquadronDamage = "Damage";

        /// <summary>
        /// A guarding fighter squadron near its ship shoots at the nearest enemy missile or boarding pod (the salvos
        /// that can be shot down) within GuardRadius of the guarded ship, every GuardFlakInterval seconds. Damage:
        /// the squadron's Damage x surviving share x GuardFlakDamageFactor, taken off the salvo's health like flak.
        /// </summary>
        internal const float LargeOrbitExtra = 40f, EscortOrbitRadius = 20f;
        internal static float OrbitRadius { get { return Mathf.Max(10f, orbitRadius.Value); } }
        internal static float FighterFlakRadius { get { return Mathf.Max(5f, selfFlakRadius.Value); } }

        private static bool EnemySquadronNear(BattleSimulation sim, BattleSimulationModule_Squadron sq, Vector3 centre, float radius)
        {
            if (sim.Targets == null) return false;
            float r2 = radius * radius;
            for (int i = 0; i < sim.Targets.Count; i++)
            {
                var other = sim.Targets[i] as BattleSimulationModule_Squadron;
                if (other == null || other.Status != EncounterEntityStatus.Alive || other.GroupEncounterGUID == sq.GroupEncounterGUID) continue;
                if ((other.Position - centre).sqrMagnitude <= r2) return true;
            }
            return false;
        }

        /// <summary>
        /// Guard (fighters, repair bots) with nothing to do: hold a spot at a random point of a sphere 'radius' around
        /// the guarded ship, moving along with it. The spot is chosen once per guarded ship. (Circling it drew a
        /// hexagonal course that cut through the oblong hulls.)
        /// </summary>
        private static void Station(BattleSimulationModule_Squadron sq, State st, ulong ship, Vector3 centre, double dt, double now, int sizeClass)
        {
            if (st.StationFor != ship || st.Station == Vector3.zero)
            {
                st.StationFor = ship;
                // distance by hull size, random within its band: small 15-25, medium 20-30, large 30-40, huge 40-50
                int c = Mathf.Clamp(sizeClass, 0, 3);
                float r = StationMin[c] + (float)rng.NextDouble() * (StationMax[c] - StationMin[c]);
                st.Station = RandomDirection() * r;
            }
            // flies there at its own speed; once there it keeps pace with the ship (each step reaches the moving spot)
            FlyTowards(sq, centre + st.Station, dt, true, now, GameSpeed(sq));
        }

        private static readonly float[] StationMin = { 15f, 20f, 30f, 40f }, StationMax = { 25f, 30f, 40f, 50f };

        private static readonly System.Random rng = new System.Random(); // the simulation may run off the main thread

        /// <summary>Any bearing, 10-25 degrees above or below the horizontal plane (reads best from the battle camera).</summary>
        private static Vector3 RandomDirection()
        {
            double a = rng.NextDouble() * 2.0 * System.Math.PI;
            double e = (10.0 + rng.NextDouble() * 15.0) * System.Math.PI / 180.0 * (rng.NextDouble() < 0.5 ? -1.0 : 1.0);
            double r = System.Math.Cos(e);
            return new Vector3((float)(r * System.Math.Cos(a)), (float)System.Math.Sin(e), (float)(r * System.Math.Sin(a)));
        }


        /// <summary>Circle 'centre' at OrbitRadius: fly to the ring first, then along it at the squadron's speed.</summary>
        private static void Orbit(BattleSimulationModule_Squadron sq, State st, Vector3 centre, double dt, double now)
        {
            Orbit(sq, st, centre, dt, now, OrbitRadius);
        }

        private static void Orbit(BattleSimulationModule_Squadron sq, State st, Vector3 centre, double dt, double now, float radius)
        {
            Vector3 rel = sq.Position - centre;
            rel.y = 0f;
            if (float.IsNaN(st.OrbitAngle)) st.OrbitAngle = Mathf.Atan2(rel.z, rel.x);
            if (rel.magnitude > radius * 1.4f)
            {
                // still on the way: head for the nearest point of the ring
                st.OrbitAngle = Mathf.Atan2(rel.z, rel.x);
            }
            else
            {
                float angular = GameSpeed(sq) / radius; // radians per second
                st.OrbitAngle += angular * (float)dt;
            }
            Vector3 point = centre + new Vector3(Mathf.Cos(st.OrbitAngle), 0f, Mathf.Sin(st.OrbitAngle)) * radius;
            point.y = sq.Position.y;
            FlyTowards(sq, point, dt, true, now, GameSpeed(sq));
        }

        private static bool GoneEntity(IBattleSimulationEntity e)
        {
            var be = e as BattleSimulationEntity;
            return be != null && Gone(be.Status);
        }

        /// <summary>The first priority target after 'current' (or any, if 'current' is not on the list) that is not destroyed.</summary>
        private static ulong NextPriority(BattleSimulation sim, ulong squadron, ulong current)
        {
            ulong[] p;
            if (!Priorities.TryGetValue(squadron, out p)) return 0;
            for (int i = 0; i < p.Length; i++)
            {
                if (p[i] == 0 || p[i] == current) continue;
                var e = Entity(sim, p[i]);
                if (e != null && !GoneEntity(e)) return p[i];
            }
            return 0;
        }

        /// <summary>
        /// Flak by a fighter squadron: the nearest enemy missile or boarding pod within 'radius' of 'centre' (the guarded
        /// ship, or the squadron itself), every GuardFlakInterval seconds.
        /// </summary>
        private static void GuardFlak(BattleSimulationModule_Squadron sq, BattleSimulation sim, State st, BattleSimulationEntity guarded, float radius)
        {
            if (guarded == null || sim.CurrentTime < st.NextShot || sim.Targets == null) return;
            if (Vector3.Distance(sq.Position, guarded.Position) > radius) return; // not on station yet
            BattleSimulationSalvo_Target best = null;
            float bestD = float.MaxValue;
            for (int i = 0; i < sim.Targets.Count; i++)
            {
                var salvo = sim.Targets[i] as BattleSimulationSalvo_Target;
                if (salvo == null || salvo.Status != EncounterEntityStatus.Alive || salvo.GroupEncounterGUID == sq.GroupEncounterGUID) continue;
                float d = Vector3.Distance(salvo.Position, guarded.Position);
                if (d <= radius && d < bestD) { bestD = d; best = salvo; }
            }
            if (best == null) return;
            st.NextShot = sim.CurrentTime + Mathf.Max(0.1f, guardFlakInterval.Value);
            float dmg = sq.GetPropertyValue(SquadronDamage);
            float baseUnits = sq.GetPropertyValue(SimulationProperties.ShipModule_Squadron.BaseUnitsCount);
            float units = sq.GetPropertyValue(SimulationProperties.EncounterModule_Squadron.RemainingUnitsCount);
            if (baseUnits > 0f && units > 0f) dmg *= Mathf.Clamp01(units / baseUnits);
            dmg *= Mathf.Max(0f, guardFlakDamage.Value);
            dmg *= 1f + HonorificEffects.Of(Deeds.GameShipOf(Deeds.ShipOfModule(sq)), HonorificEffects.Fx.SquadronFlak);
            if (dmg <= 0f) return;
            float h = best.GetPropertyValue(SalvoHealth);
            best.SetPropertyBaseValue(SalvoHealth, h - dmg, sim);
            best.UpdateStatus(sim);
            Deeds.FighterFlak(sq, Mathf.Min(Mathf.Max(0f, h), dmg));
            Plugin.Log.LogInfo(Phase0Logging.Stamp() + " SQUADRON " + (ulong)sq.EncounterEntityGUID + (guarded == sq ? " (flak)" : " (guard)") + " shot salvo " + (ulong)best.EncounterEntityGUID +
                               " for " + dmg.ToString("0") + " (" + h.ToString("0") + " -> " + (h - dmg).ToString("0") + (best.Status != EncounterEntityStatus.Alive ? ", destroyed" : "") + ")");
        }

        /// <summary>
        /// A fighter squadron or repair bots ordered onto an enemy squadron: fly to it (per-turn range), then stay on it
        /// and shoot every DogfightInterval seconds, the game's squadron-against-squadron damage (Damage x surviving
        /// share / the target's SquadronDefense). An enemy fighter squadron shoots back at the same rate; bombers don't.
        /// </summary>
        private static void Dogfight(BattleSimulationModule_Squadron sq, BattleSimulation sim, State st, BattleSimulationModule_Squadron enemy, double dt)
        {
            float range = Mathf.Max(5f, dogfightRange.Value);
            float d = Vector3.Distance(sq.Position, enemy.Position);
            if (d > range * 1.5f) { FlyTowards(sq, enemy.Position, dt, true, sim.CurrentTime); return; }
            Orbit(sq, st, enemy.Position, dt, sim.CurrentTime, range * 0.6f);
            if (d > range || sim.CurrentTime < st.NextShot) return;
            st.NextShot = sim.CurrentTime + Mathf.Max(0.2f, dogfightInterval.Value);
            float dealt = SquadronShot(sq, enemy, sim);
            float back = 0f;
            if (enemy.Status == EncounterEntityStatus.Alive && !IsBomber(enemy) && !RepairBots.IsBot(enemy)) back = SquadronShot(enemy, sq, sim);
            Plugin.Log.LogInfo(Phase0Logging.Stamp() + " SQUADRON " + (ulong)sq.EncounterEntityGUID + " dogfight with " + (ulong)enemy.EncounterEntityGUID + ": dealt " + dealt.ToString("0") +
                               (back > 0f ? ", took " + back.ToString("0") : "") + (enemy.Status != EncounterEntityStatus.Alive ? ", enemy squadron destroyed" : ", enemy health " + enemy.GetPropertyValue(HealthProp).ToString("0")));
        }

        private static float SquadronShot(BattleSimulationModule_Squadron from, BattleSimulationModule_Squadron to, BattleSimulation sim)
        {
            float dmg = from.GetPropertyValue(SquadronDamage);
            float baseUnits = from.GetPropertyValue(SimulationProperties.ShipModule_Squadron.BaseUnitsCount);
            float units = from.GetPropertyValue(SimulationProperties.EncounterModule_Squadron.RemainingUnitsCount);
            if (baseUnits > 0f && units > 0f) dmg *= Mathf.Clamp01(units / baseUnits);
            float def = to.GetPropertyValue(SquadronDefenseProp);
            if (def > 0.01f) dmg /= def;
            if (dmg <= 0f) return 0f;
            float h = to.GetPropertyValue(HealthProp);
            to.SetPropertyBaseValue(HealthProp, h - dmg, sim);
            to.UpdateStatus(sim);
            return Mathf.Min(Mathf.Max(0f, h), dmg);
        }

        private static readonly Amplitude.StaticString SquadronDefenseProp = "SquadronDefense";

        /// <summary>Alive squadrons, other than 'except', guarding this ship.</summary>
        internal static int GuardsOf(ulong ship, ulong except)
        {
            int n = 0;
            foreach (var kv in Orders)
                if (kv.Key != except && kv.Value.Kind == Kind.Guard && kv.Value.Target == ship && !lostSquadrons.Contains(kv.Key)) n++;
            return n;
        }

        /// <summary>Squadrons the client saw destroyed (they no longer count as guards).</summary>
        internal static readonly HashSet<ulong> lostSquadrons = new HashSet<ulong>();

        // ------------------------------------------------------------------ pose samples for the client replay

        internal struct Sample
        {
            public double Time;
            public Vector3 Position;
            public Quaternion Rotation;
            public bool Ours;
        }

        private static readonly Dictionary<ulong, List<Sample>> samples = new Dictionary<ulong, List<Sample>>();

        private static void RecordSample(BattleSimulationModule_Squadron sq, double time, bool ours)
        {
            List<Sample> list;
            ulong g = sq.EncounterEntityGUID;
            if (!samples.TryGetValue(g, out list)) samples[g] = list = new List<Sample>();
            if (list.Count > 0)
            {
                var last = list[list.Count - 1];
                if (time < last.Time) return;
                if (time - last.Time < 0.2 && last.Ours == ours) return;
            }
            list.Add(new Sample { Time = time, Position = sq.Position, Rotation = sq.Rotation, Ours = ours });
        }

        /// <summary>The server pose at this time, if the mod (not the game's missions) was moving the squadron then.</summary>
        internal static bool TryOwnPose(ulong squadron, double time, out Vector3 p, out Quaternion r)
        {
            p = Vector3.zero; r = Quaternion.identity;
            List<Sample> list;
            if (!samples.TryGetValue(squadron, out list) || list.Count == 0 || time < list[0].Time) return false;
            int lo = 0, hi = list.Count - 1;
            if (time >= list[hi].Time)
            {
                if (!list[hi].Ours) return false;
                p = list[hi].Position; r = list[hi].Rotation;
                return true;
            }
            while (hi - lo > 1) { int mid = (lo + hi) / 2; if (list[mid].Time <= time) lo = mid; else hi = mid; }
            var a = list[lo]; var b = list[hi];
            if (!a.Ours || !b.Ours) return false;
            float t = (float)((time - a.Time) / System.Math.Max(1e-6, b.Time - a.Time));
            p = Vector3.Lerp(a.Position, b.Position, t);
            r = Quaternion.Slerp(a.Rotation, b.Rotation, t);
            return true;
        }

        private static void Apply(BattleSimulationModule_Squadron sq, BattleSimulation sim, State st, Order order)
        {
            ulong guid = sq.EncounterEntityGUID;
            if (order.Kind == Kind.Hangar || order.Kind == Kind.Recall)
            {
                if (!st.Docked) StopMissions(sq);
                return;
            }
            if (st.Docked)
            {
                st.Docked = false;
                Pin(sq);
                if (sq.Status != EncounterEntityStatus.Alive)
                {
                    Plugin.Log.LogInfo(Phase0Logging.Stamp() + " SQUADRON " + guid + " was " + sq.Status + " in its hangar: spawned on launch");
                    sq.OnSpawned();
                }
                Record(guid, sim.CurrentTime, false);
                Plugin.Log.LogInfo(Phase0Logging.Stamp() + " SQUADRON " + guid + " launched t=" + sim.CurrentTime.ToString("F1"));
            }
            StopMissions(sq); // the new order replaces whatever it was doing
            if (!IsBomber(sq) && !RepairBots.IsBot(sq)) // repair bots use the bombers' stances: left as they are
            {
                if (order.Kind == Kind.Escort) SetStance(sq, sim, SquadronStanceDefinition.StanceType.Offensive);
                else if (order.Kind == Kind.Guard) SetStance(sq, sim, SquadronStanceDefinition.StanceType.Defensive);
            }
            if (order.Kind == Kind.Move)
                sq.CurrentMotionIntention = new MoveIntention(sim.CurrentTime, sq, order.Point, SpeedOf(sq));
        }

        private static float SpeedOf(BattleSimulationModule_Squadron sq) { return (RepairBots.IsBot(sq) ? RepairBots.Range : RangeOf(IsBomber(sq))) * RangeFactor(sq) / phaseDuration; }

        /// <summary>
        /// 1 + the carrier's squadron range bonuses: its Squadron Relay Array support module and Squadron Range
        /// escort / Pack Lead effects it gets (escorted ship, escort itself, pack).
        /// </summary>
        internal static float RangeFactor(ulong carrierGuid, Ship carrier)
        {
            float f = 1f;
            try { f += EscortAuras.Bonus(carrierGuid, "SquadronRange"); } catch { }
            try { f += ShipMods.SquadronRangeBonus(carrier); } catch { }
            return f;
        }

        private static float RangeFactor(BattleSimulationModule_Squadron sq)
        {
            var c = Deeds.ShipOfModule(sq);
            return c != null ? RangeFactor((ulong)c.EncounterEntityGUID, Deeds.GameShipOf(c)) : 1f;
        }

        /// <summary>Straight flight at the squadron's per-phase range; reports the motion to the client on change.</summary>
        private static void FlyTowards(BattleSimulationModule_Squadron sq, Vector3 point, double dt, bool followCarrier, double now)
        {
            FlyTowards(sq, point, dt, followCarrier, now, SpeedOf(sq));
        }

        /// <summary>The squadron's own speed in the game (its Speed property), at least the per-turn travel speed.</summary>
        private static float GameSpeed(BattleSimulationModule_Squadron sq)
        {
            float v = 0f;
            try { v = sq.SimulationObject.GetPropertyValue(SimulationProperties.ShipModule_Squadron.Speed); } catch { }
            return Mathf.Max(SpeedOf(sq), v);
        }

        internal static int SizeClass(BattleSimulationEntity e)
        {
            try
            {
                var tags = e.SimulationObject.Tags;
                if (tags.Contains(TagNames.ShipSizeHuge) || tags.Contains(TagNames.ShipSizeJuggernaut)) return 3;
                if (tags.Contains(TagNames.ShipSizeLarge)) return 2;
                if (tags.Contains(TagNames.ShipSizeMedium)) return 1;
            }
            catch { }
            return 0;
        }

        private static void FlyTowards(BattleSimulationModule_Squadron sq, Vector3 point, double dt, bool followCarrier, double now, float speed)
        {
            var mi = sq.CurrentMotionIntention as MoveIntention;
            if (mi == null || (mi.Destination - point).sqrMagnitude > (followCarrier ? 100f : 1f))
                sq.CurrentMotionIntention = mi = new MoveIntention(now, sq, point, speed);
            Vector3 p = sq.Position;
            Vector3 d = point - p;
            float step = speed * (float)dt;
            if (d.magnitude <= step) p = point; else p += d.normalized * step;
            p += SpacingPush(sq.EncounterEntityGUID, p, d, step, now);
            if (d.sqrMagnitude > 0.01f) sq.SetRotation(Quaternion.LookRotation(new Vector3(d.x, 0f, d.z).sqrMagnitude > 0.001f ? new Vector3(d.x, 0f, d.z) : Vector3.forward));
            sq.SetPosition(p);
        }

        /// <summary>
        /// Push away from every other launched squadron closer than SquadronSpacing: half the overlap (the other one
        /// takes the other half), at most one step per tick so it is a drift, never a jump. Two squadrons on exactly
        /// the same spot split sideways to their course, by GUID.
        /// </summary>
        private static Vector3 SpacingPush(ulong guid, Vector3 p, Vector3 course, float step, double now)
        {
            float sep = SquadronSpacing;
            if (sep <= 0f || step <= 0f) return Vector3.zero;
            Vector3 push = Vector3.zero;
            foreach (var kv in spots)
            {
                if (kv.Key == guid || now - kv.Value.T > 1.0) continue;
                Vector3 away = p - kv.Value.P;
                float dist = away.magnitude;
                if (dist >= sep) continue;
                Vector3 dir;
                if (dist > 0.01f) dir = away / dist;
                else
                {
                    Vector3 side = Vector3.Cross(Vector3.up, course.sqrMagnitude > 0.01f ? course.normalized : Vector3.forward);
                    dir = guid > kv.Key ? side : -side;
                }
                push += dir * (sep - dist) * 0.5f;
            }
            float m = push.magnitude;
            return m > step ? push * (step / m) : push;
        }

        /// <summary>Our own "go to a point" motion: reported as the game's GoTo intention with a destination.</summary>
        private class MoveIntention : SquadronMotionIntention
        {
            public readonly Vector3 Destination;
            public override MotionType Type { get { return MotionType.GoTo; } }

            public MoveIntention(double start, BattleSimulationModule_Squadron sq, Vector3 destination, float speed)
                : base(start, start + Mathf.Max(0.1f, Vector3.Distance(sq.Position, destination) / Mathf.Max(0.1f, speed)))
            {
                Destination = destination;
            }

            public override EncounterReportInstruction_SquadronMotionIntention BuildReportInstruction(BattleSimulationModule_Squadron squadron)
            {
                return new EncounterReportInstruction_SquadronMotionIntention(StartTime, squadron, Type, EndTime, GameEntityGUID.Zero, Destination);
            }

            public override void Update(BattleSimulationModule_Squadron squadron, double currentTime) { } // moved by FlyTowards
        }

        // ------------------------------------------------------------------ mission targets: only the ordered one

        private static Order ControlledOrder(IBattleSimulationEntity squadron)
        {
            var sq = squadron as BattleSimulationModule_Squadron;
            if (sq == null || !Managed(sq.EncounterEntityGUID)) return null;
            return OrderOf(sq.EncounterEntityGUID);
        }

        private static bool TargetAllowed(Order order, BattleSimulationModule_Squadron sq, IBattleSimulationTarget target, bool fromEvent)
        {
            if (target == null) return false;
            var e = target as BattleSimulationEntity;
            if (e == null) return false;
            ulong t = e.EncounterEntityGUID;
            switch (order.Kind)
            {
                case Kind.Attack:
                    // the ordered ship, or answering a dogfight against itself
                    return t == order.Target || (fromEvent && e is BattleSimulationModule_Squadron);
                case Kind.Guard:
                case Kind.Escort:
                    if (!fromEvent) return t == order.Target;
                    // intercepts: enemy squadrons near the guarded ship / escorted bomber only
                    if (!(e is BattleSimulationModule_Squadron)) return false;
                    var guarded = sq != null && sq.EncounterEntityGUID != 0 ? FindEntity(sq, order.Target) : null;
                    return guarded != null && Vector3.Distance(e.Position, guarded.Position) <= GuardRadius;
                default:
                    return false;
            }
        }

        private static BattleSimulation lastSimulation;
        private static string lastEncounterKey;

        private static BattleSimulationEntity FindEntity(BattleSimulationModule_Squadron sq, ulong guid)
        {
            if (lastSimulation == null) return null;
            return Entity(lastSimulation, guid) as BattleSimulationEntity;
        }

        [HarmonyPatch(typeof(BattleSimulation), nameof(BattleSimulation.PhaseUpdate))]
        private static class RememberSimulation
        {
            private static void Prefix(BattleSimulation __instance)
            {
                // keyed by the encounter, not the simulation object (in case the game builds one per phase)
                string key = __instance.ServerEncounter != null ? Phase0Logging.Key(__instance.ServerEncounter) : null;
                if (key != null && key != lastEncounterKey)
                {
                    if (lastEncounterKey != null) Plugin.Log.LogInfo(Phase0Logging.Stamp() + " SQUADRON state cleared for battle " + key);
                    Clear();
                    lastEncounterKey = key;
                }
                lastSimulation = __instance;
            }
        }

        [HarmonyPatch(typeof(SquadronMissionTargetSelectionMethodDefinition_Scan), nameof(SquadronMissionTargetSelectionMethodDefinition_Scan.GetBestTarget))]
        private static class ScanTarget
        {
            private static void Postfix(SquadronMissionTargetSelectionMethodDefinition_Scan __instance, IBattleSimulationEntity squadron, object[] parameters, ref IBattleSimulationTarget __result)
            {
                var order = ControlledOrder(squadron);
                if (order == null) return;
                var sq = squadron as BattleSimulationModule_Squadron;
                if (TargetAllowed(order, sq, __result, false)) return;
                __result = null;
                // offer the ordered target itself when this mission can take it
                var targets = parameters != null && parameters.Length > 0 ? parameters[0] as System.Collections.ObjectModel.ReadOnlyCollection<IBattleSimulationTarget> : null;
                if (targets == null || order.Kind == Kind.Move || order.Kind == Kind.Hangar || order.Kind == Kind.Recall) return;
                for (int i = 0; i < targets.Count; i++)
                {
                    var e = targets[i] as BattleSimulationEntity;
                    if (e == null || (ulong)e.EncounterEntityGUID != order.Target) continue;
                    if (__instance.CheckPrerequisites(targets[i]) && __instance.IsTargetValid(targets[i], squadron)) __result = targets[i];
                    return;
                }
            }
        }

        [HarmonyPatch(typeof(SquadronMissionTargetSelectionMethodDefinition_EventContext), nameof(SquadronMissionTargetSelectionMethodDefinition_EventContext.GetBestTarget))]
        private static class EventTarget
        {
            private static void Postfix(IBattleSimulationEntity squadron, ref IBattleSimulationTarget __result)
            {
                var order = ControlledOrder(squadron);
                if (order == null || __result == null) return;
                if (!TargetAllowed(order, squadron as BattleSimulationModule_Squadron, __result, true)) __result = null;
            }
        }

        /// <summary>Docked squadrons are not missions' targets (enemy fighters, escorts).</summary>
        [HarmonyPatch(typeof(SquadronMissionTargetSelectionMethodDefinition), nameof(SquadronMissionTargetSelectionMethodDefinition.IsTargetValid))]
        private static class DockedNotTargetable
        {
            private static void Postfix(IBattleSimulationTarget target, ref bool __result)
            {
                var sq = target as BattleSimulationModule_Squadron;
                if (__result && sq != null && IsDocked(sq.EncounterEntityGUID)) __result = false;
            }
        }

        /// <summary>... and not weapons' (flak) targets.</summary>
        [HarmonyPatch(typeof(BattleSimulationModule_Weapon), "IsTargetValid")]
        private static class DockedNotShot
        {
            private static void Postfix(IBattleSimulationTarget target, ref bool __result)
            {
                var sq = target as BattleSimulationModule_Squadron;
                if (__result && sq != null && IsDocked(sq.EncounterEntityGUID)) __result = false;
            }
        }

        // ------------------------------------------------------------------ speed: at most the per-phase range

        [HarmonyPatch(typeof(SquadronMotionDurationDefinition_SquadronSpeed), nameof(SquadronMotionDurationDefinition_SquadronSpeed.ComputeDuration))]
        private static class SpeedCap
        {
            private static void Postfix(BattleSimulationModule_Squadron squadron, Vector3 targetPosition, ref float __result)
            {
                if (!TurnGate.Enabled || squadron == null || lastSimulation == null || !IsTactical(lastSimulation)) return;
                float d = Vector3.Distance(squadron.Position, targetPosition);
                if (d < 80f) return; // manoeuvres at the target keep the game's own speed
                float speed = SpeedOf(squadron);
                if (speed > 0f) __result = Mathf.Max(__result, d / speed);
            }
        }

        // ------------------------------------------------------------------ escorts take the bomber's damage first

        private static int eventDepth;
        private static readonly List<KeyValuePair<BattleSimulationModule_Squadron, float>> snapshot = new List<KeyValuePair<BattleSimulationModule_Squadron, float>>();
        private static readonly Amplitude.StaticString HealthProp = SimulationProperties.ShipModule_Squadron.Health;

        [HarmonyPatch(typeof(BattleSimulation), nameof(BattleSimulation.RaiseBattleSimulationEvent))]
        private static class EscortShield
        {
            private static void Prefix(BattleSimulation __instance)
            {
                if (eventDepth++ > 0) return;
                snapshot.Clear();
                if (Orders.Count == 0) return;
                foreach (var kv in Orders)
                {
                    if (kv.Value.Kind != Kind.Escort) continue;
                    var bomber = Entity(__instance, kv.Value.Target) as BattleSimulationModule_Squadron;
                    if (bomber == null || bomber.Status != EncounterEntityStatus.Alive) continue;
                    bool listed = false;
                    foreach (var s in snapshot) if (s.Key == bomber) listed = true;
                    if (!listed) snapshot.Add(new KeyValuePair<BattleSimulationModule_Squadron, float>(bomber, bomber.GetPropertyValue(HealthProp)));
                }
            }

            // runs whether or not the event handlers threw, so the nesting depth stays right
            private static System.Exception Finalizer(BattleSimulation __instance, System.Exception __exception)
            {
                Finish(__instance);
                return __exception;
            }

            private static void Finish(BattleSimulation sim)
            {
                if (--eventDepth > 0 || snapshot.Count == 0) return;
                try
                {
                    foreach (var kv in snapshot)
                    {
                        var bomber = kv.Key;
                        float lost = kv.Value - bomber.GetPropertyValue(HealthProp);
                        if (lost <= 0.001f) continue;
                        float covered = 0f;
                        foreach (var o in Orders)
                        {
                            if (lost - covered <= 0.001f) break;
                            if (o.Value.Kind != Kind.Escort || o.Value.Target != (ulong)bomber.EncounterEntityGUID) continue;
                            var fighter = Entity(sim, o.Key) as BattleSimulationModule_Squadron;
                            if (fighter == null || fighter.Status != EncounterEntityStatus.Alive || IsDocked(o.Key)) continue;
                            if (Vector3.Distance(fighter.Position, bomber.Position) > GuardRadius) continue; // must be with it
                            float fh = fighter.GetPropertyValue(HealthProp);
                            float take = Mathf.Min(fh, lost - covered);
                            if (take <= 0f) continue;
                            fighter.SetPropertyBaseValue(HealthProp, fh - take, sim);
                            fighter.UpdateStatus(sim);
                            covered += take;
                        }
                        if (covered > 0f)
                        {
                            bomber.SetPropertyBaseValue(HealthProp, bomber.GetPropertyValue(HealthProp) + covered, sim);
                            Plugin.Log.LogInfo(Phase0Logging.Stamp() + " SQUADRON escorts of bomber " + (ulong)bomber.EncounterEntityGUID + " took " + covered.ToString("0") + " of " + lost.ToString("0") + " damage");
                        }
                    }
                }
                catch (System.Exception e) { Plugin.Log.LogWarning("SquadronControl: escort damage transfer failed: " + e.Message); }
                finally { snapshot.Clear(); }
            }
        }
    }
}
