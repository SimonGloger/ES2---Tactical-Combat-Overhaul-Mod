using System.Collections.Generic;
using System.Text;
using Amplitude;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace TacticalCombat
{
    /// <summary>
    /// Collisions under Inertia movement (Inertia.md, "Collisions"). Classic has none.
    ///
    /// Motion: every ship's course for a battle turn is fixed when the turn is released (player orders, escorts,
    /// enemy AI); Resolve then lists the pairs to watch. While the server plays the turn, Advance samples all paths
    /// up to the battle clock (a ship destroyed before an impact skips it: no bounce, no damage). The first time two ships come closer
    /// than their envelope (Spacing.MinDistance) while closing, they collide; a contact closing slower than MinClosing
    /// (x R) is only a brush: eased apart, no damage, no log. Damage is dealt first. The bounce is the impulse of an
    /// inelastic collision (restitution e, masses by hull size) along the line between them only, so the part of the
    /// motion across that line is kept and ships glance off; each ship takes it x the push factor of the face it was
    /// struck on (front 0.35, rear 0.6, sides / top / bottom 1.0), x 0.5 if the other ship was destroyed (plowing
    /// through). A ship may be stopped along its old direction of travel but never thrown backwards, unless the other
    /// is at least twice as heavy. Headings are unchanged; both ships are pushed apart to the envelope edge, and the 2R cap applies. Their motion from that
    /// moment is replaced (TacticalMotion.SplitAt): thrust and turning go on as ordered. Then the search goes on
    /// from that moment. A pair collides at most once per turn. Ships that fly together (escorts and their
    /// capital, a pack) never collide with each other.
    ///
    /// Damage is dealt at the same moment, from the health the ships
    /// have then: pool = K x (H1 + H2) x (v / R)^2, where H is core health plus sector defence health, v is the
    /// closing speed along the line between them, and R is the two ships' mean move range. Each ship takes the pool
    /// x the other's mass share x its hit-direction factor (front 0.9, rear 1.0, sides / top / bottom 1.4, by the
    /// sector-defence arcs) x its Strengthened Superstructure, or x 0.2 on a front hit with a Ram Prow (alone). A
    /// Ram Prow that strikes with its front adds its bonus to the damage it deals. Shields don't protect: the sector
    /// defence facing the impact loses health first, then the core.
    /// </summary>
    internal static class Collisions
    {
        private static ConfigEntry<float> kFactor, restitution, frontFactor, rearFactor, sideFactor, ramFactor, labelSeconds;
        private static ConfigEntry<float> pushFront, pushRear, pushSide, minClosing, reverseMass;
        private static ConfigEntry<int> samples;
        private static readonly ConfigEntry<float>[] mass = new ConfigEntry<float>[5]; // small, medium, large, huge, mothership

        internal static void Init(ConfigFile config)
        {
            kFactor = config.Bind("Collisions", "DamageFactor", 0.075f,
                "Inertia only. K in pool = K x (H1 + H2) x (closing speed / R)^2. H: current core plus sector defence health of each ship.");
            restitution = config.Bind("Collisions", "Restitution", 0.2f,
                "Inertia only. Bounce of a collision: 0 = the ships move off together, 1 = a perfect bounce.");
            frontFactor = config.Bind("Collisions", "FrontHitFactor", 0.9f, "Inertia only. Collision damage taken on the front (sector defence arcs).");
            rearFactor = config.Bind("Collisions", "RearHitFactor", 1f, "Inertia only. Collision damage taken on the rear.");
            sideFactor = config.Bind("Collisions", "SideHitFactor", 1.4f, "Inertia only. Collision damage taken on the sides, top or bottom.");
            ramFactor = config.Bind("Collisions", "RamProwFrontFactor", 0.2f,
                "Inertia only. Collision damage taken on the front with a Ram Prow (replaces the front factor; Strengthened Superstructure does not add to it).");
            pushFront = config.Bind("Collisions", "PushFront", 0.35f,
                "Inertia only. Share of the bounce (the push along the line between the ships) a ship takes when struck on its front; the part across that line is kept, so ships glance off.");
            pushRear = config.Bind("Collisions", "PushRear", 0.6f, "Inertia only. Share of the bounce a ship takes when struck on its rear.");
            pushSide = config.Bind("Collisions", "PushSide", 1f, "Inertia only. Share of the bounce a ship takes when struck on a side, top or bottom.");
            minClosing = config.Bind("Collisions", "MinClosing", 0.05f,
                "Inertia only. Contacts closing slower than this (in R, the two ships' mean move range) are no collision: no damage, no label, no log; the ships are only eased apart to the envelope edge.");
            reverseMass = config.Bind("Collisions", "ReverseMassRatio", 2f,
                "Inertia only. A collision can stop a ship along its direction of travel but not throw it backwards, unless the other ship is at least this many times as heavy.");
            samples = config.Bind("Collisions", "SamplesPerTurn", 60, "Inertia only. Path samples per battle turn when looking for collisions.");
            string[] names = { "Small", "Medium", "Large", "Huge", "Mothership" };
            float[] defaults = { 1f, 3f, 6f, 10f, 4f };
            for (int i = 0; i < 5; i++)
                mass[i] = config.Bind("Collisions", "Mass" + names[i], defaults[i], "Inertia only. Collision mass of a " + names[i].ToLower() + " ship (Command Points by size).");
            labelSeconds = config.Bind("Collisions", "LabelSeconds", 4f, "Inertia only. How long the damage numbers of a collision stay on screen.");
        }

        internal static float K { get { return Mathf.Max(0f, kFactor.Value); } }
        internal static float SideFactor { get { return sideFactor.Value; } }

        // ------------------------------------------------------------------ the bodies

        private class Body
        {
            public GalaxyEncounterShip Ship;
            public ulong Guid;
            public float Mass, R, Cap;
            public Vector3 P; // position at the current sample
        }

        internal static float MassOf(GalaxyEncounterShip s)
        {
            try { if (s.EncounterShip.Ship is Mothership) return Mathf.Max(0.01f, mass[4].Value); } catch { }
            return Mathf.Max(0.01f, mass[Mathf.Clamp(Planning.SizeClass(s), 0, 3)].Value);
        }

        /// <summary>A collision, settled on the server when the battle clock reaches it (bounce and damage).</summary>
        internal class Event
        {
            public double T;
            public ulong A, B;
            public ulong IdA, IdB; // ShipGUIDs for the log
            public Vector3 Where;
            public float Closing, R, MassA, MassB;
            public int FaceA, FaceB;           // face of A hit (seen from B), face of B hit
            public float FactorA, FactorB;     // taken x dealt multipliers for each ship's part
            public string WhyA, WhyB;          // how the factors came about (log)
            public bool Applied;
            public float DamageA = -1f, DamageB = -1f;
        }

        private static readonly List<Event> events = new List<Event>();
        private static readonly object gate = new object();

        internal static void Reset() { lock (gate) { events.Clear(); turn = null; } }

        // ------------------------------------------------------------------ resolve (client, when a turn is released)

        private static readonly string[] FaceNames = { "front", "starboard", "rear", "port", "top", "bottom" };

        /// <summary>The turn being played: its ships and the pairs that can collide.</summary>
        private class Turn
        {
            public double T0, T1, Checked;
            public List<Body> Bodies;
            public int[] A, B;
            public float[] Min;
            public bool[] Done, Inside;
        }

        private static Turn turn;

        /// <summary>
        /// After all courses of the turn [t0, t1] are committed (Planning.CommitOrders): the ships and pairs to watch.
        /// The search itself runs on the server as the battle clock advances (Advance), so a ship destroyed before an
        /// impact takes no part in it. The server plays the whole turn before the client shows it (ClientReplay), so the
        /// replaced courses are in place before they are drawn.
        /// </summary>
        internal static void Resolve(double t0, double t1, StringBuilder log)
        {
            if (!Inertia.On || t1 <= t0) return;
            lock (gate)
            {
                turn = null;
                events.RemoveAll(e => e.T >= t0 - 1e-6); // the turn is planned again: its old collisions go
                var bodies = new List<Body>();
                foreach (var list in new[] { Planning.OwnShips(), WeaponPlanning.AllEnemyShips() })
                    foreach (var s in list)
                    {
                        if (s == null || s.EncounterShip == null) continue;
                        ulong g = s.EncounterShip.EncounterEntityGUID;
                        if (!TacticalMotion.HasPlan(g)) continue;
                        bodies.Add(new Body { Ship = s, Guid = g, Mass = MassOf(s), R = Mathf.Max(1f, Planning.Range(s)), Cap = Inertia.Cap(s) });
                    }
                var pa = new List<int>();
                var pb = new List<int>();
                var pMin = new List<float>();
                for (int i = 0; i < bodies.Count; i++)
                    for (int j = i + 1; j < bodies.Count; j++)
                    {
                        if (Spacing.Exempt(bodies[i].Ship, bodies[j].Ship)) continue;
                        pa.Add(i); pb.Add(j); pMin.Add(Spacing.MinDistance(bodies[i].Ship, bodies[j].Ship));
                    }
                if (pa.Count == 0) return;
                turn = new Turn
                {
                    T0 = t0, T1 = t1, Checked = t0 - 1e-6, Bodies = bodies, A = pa.ToArray(), B = pb.ToArray(), Min = pMin.ToArray(),
                    Done = new bool[pa.Count], Inside = new bool[pa.Count],
                };
                if (log != null) log.Append("  collisions: watching ").Append(pa.Count).Append(" pair(s) of ").Append(bodies.Count).AppendLine(" ships");
            }
        }

        /// <summary>
        /// Server, every simulation update: looks for contacts between the last check and 'now' and settles them in
        /// time order (a bounce changes the paths after it, so the search goes on from each impact).
        /// </summary>
        private static void Advance(BattleSimulation sim, double now)
        {
            var st = turn;
            if (st == null) return;
            double until = System.Math.Min(now, st.T1);
            if (until <= st.Checked) return;
            double dt = (st.T1 - st.T0) / Mathf.Clamp(samples.Value, 4, 600);
            var bodies = st.Bodies;
            int pairs = st.A.Length;
            double from = System.Math.Max(st.Checked, st.T0);
            for (int guard = 0; guard < 64; guard++)
            {
                // the state at 'from'; a pair already overlapping there counts as a contact if it is closing
                Sample(bodies, from);
                int hit = -1;
                double hitT = double.MaxValue;
                for (int p = 0; p < pairs; p++)
                {
                    if (st.Done[p]) { st.Inside[p] = false; continue; }
                    st.Inside[p] = Dist(bodies, st.A[p], st.B[p]) < st.Min[p];
                    if (st.Inside[p] && Closing(bodies[st.A[p]], bodies[st.B[p]], from) > 1e-3f && from < hitT) { hit = p; hitT = from; }
                }
                // march on until the first pair enters an envelope
                double prev = from;
                while (hit < 0 && prev < until - 1e-9)
                {
                    double tt = System.Math.Min(prev + dt, until);
                    Sample(bodies, tt);
                    for (int p = 0; p < pairs; p++)
                    {
                        if (st.Done[p]) continue;
                        bool inNow = Dist(bodies, st.A[p], st.B[p]) < st.Min[p];
                        if (inNow && !st.Inside[p])
                        {
                            double te = Entry(bodies[st.A[p]].Guid, bodies[st.B[p]].Guid, st.Min[p], prev, tt);
                            if (te < hitT) { hitT = te; hit = p; }
                        }
                        st.Inside[p] = inNow;
                    }
                    prev = tt;
                }
                if (hit < 0) { st.Checked = until; return; }
                st.Done[hit] = true;
                Body a = bodies[st.A[hit]], b = bodies[st.B[hit]];
                var sa = ShipOf(sim, a.Guid);
                var sb = ShipOf(sim, b.Guid);
                bool deadA = sa == null || sa.Status != EncounterEntityStatus.Alive, deadB = sb == null || sb.Status != EncounterEntityStatus.Alive;
                if (deadA || deadB)
                    Plugin.Log.LogInfo(Phase0Logging.Stamp() + " COLLISION skipped: ship " + (deadA ? a.Ship.EncounterShip.ShipGUID : b.Ship.EncounterShip.ShipGUID) +
                                       " destroyed before impact (with ship " + (deadA ? b.Ship.EncounterShip.ShipGUID : a.Ship.EncounterShip.ShipGUID) + ", t=" + hitT.ToString("0.00") + ")");
                else Collide(sim, sa, sb, a, b, st.Min[hit], hitT, st.T1 - st.T0);
                from = hitT;
                st.Checked = hitT;
            }
            st.Checked = until;
        }

        private static void Sample(List<Body> bodies, double t)
        {
            foreach (var b in bodies)
            {
                Quaternion r;
                if (!TacticalMotion.TryPose(b.Guid, t, out b.P, out r)) b.P = b.Ship.Position;
            }
        }

        private static float Dist(List<Body> bodies, int i, int j) { return Vector3.Distance(bodies[i].P, bodies[j].P); }

        /// <summary>Closing speed (per turn) along the line from a to b at t: positive while they come together.</summary>
        private static float Closing(Body a, Body b, double t)
        {
            Vector3 d = b.P - a.P;
            if (d.sqrMagnitude < 1e-6f) return 1f;
            Vector3 rel = TacticalMotion.VelocityAt(b.Guid, t) - TacticalMotion.VelocityAt(a.Guid, t);
            return -Vector3.Dot(rel, d.normalized);
        }

        /// <summary>Moment (bisection) between lo (apart) and hi (inside) when the two ships reach 'min'.</summary>
        private static double Entry(ulong a, ulong b, float min, double lo, double hi)
        {
            for (int i = 0; i < 12; i++)
            {
                double mid = (lo + hi) * 0.5;
                Vector3 p, q;
                Quaternion r;
                TacticalMotion.TryPose(a, mid, out p, out r);
                TacticalMotion.TryPose(b, mid, out q, out r);
                if (Vector3.Distance(p, q) < min) hi = mid; else lo = mid;
            }
            return hi;
        }

        private static bool Collide(BattleSimulation sim, BattleSimulationShip sa, BattleSimulationShip sb, Body a, Body b, float min, double t, double phaseLen)
        {
            Vector3 pa, pb;
            Quaternion ra, rb;
            TacticalMotion.TryPose(a.Guid, t, out pa, out ra);
            TacticalMotion.TryPose(b.Guid, t, out pb, out rb);
            Vector3 va = TacticalMotion.VelocityAt(a.Guid, t), vb = TacticalMotion.VelocityAt(b.Guid, t);
            Vector3 d = pb - pa;
            Vector3 nrm = d.sqrMagnitude > 1e-6f ? d.normalized : (va - vb).sqrMagnitude > 1e-6f ? (va - vb).normalized : Vector3.forward;
            float vn = Vector3.Dot(vb - va, nrm);
            if (vn >= -1e-3f) return false; // touching but already parting
            float closing = -vn;
            float ma = a.Mass, mb = b.Mass, e = Mathf.Clamp01(restitution.Value);
            float rMean = (a.R + b.R) * 0.5f;
            // pushed apart to the envelope edge, the lighter ship more
            float overlap = Mathf.Max(0f, min - d.magnitude) + 0.05f;
            Vector3 pa2 = pa - nrm * (overlap * mb / (ma + mb)), pb2 = pb + nrm * (overlap * ma / (ma + mb));

            if (closing < Mathf.Max(0f, minClosing.Value) * rMean)
            {
                // a brush (ships flying side by side at the envelope edge): no collision; eased apart and the closing part taken out
                float j0 = closing / (1f / ma + 1f / mb);
                TacticalMotion.SplitAt(a.Guid, t, phaseLen, pa2, va - nrm * (j0 / ma), a.Cap);
                TacticalMotion.SplitAt(b.Guid, t, phaseLen, pb2, vb + nrm * (j0 / mb), b.Cap);
                return false;
            }

            var ev = new Event
            {
                T = t, A = a.Guid, B = b.Guid, IdA = (ulong)a.Ship.EncounterShip.ShipGUID, IdB = (ulong)b.Ship.EncounterShip.ShipGUID,
                Where = (pa + pb) * 0.5f, Closing = closing, R = rMean, MassA = ma, MassB = mb,
            };
            bool frontA, frontB;
            ev.FaceA = FaceOf(a.Ship, pa, ra, pb, out frontA);
            ev.FaceB = FaceOf(b.Ship, pb, rb, pa, out frontB);
            string whyA, whyB;
            float takenA = Taken(a.Ship, ev.FaceA, frontA, out whyA), takenB = Taken(b.Ship, ev.FaceB, frontB, out whyB);
            float ramA = frontA ? ShipMods.RamDamage(a.Ship) : 0f, ramB = frontB ? ShipMods.RamDamage(b.Ship) : 0f;
            ev.FactorA = takenA * (1f + ramB) * mb / (ma + mb);
            ev.FactorB = takenB * (1f + ramA) * ma / (ma + mb);
            ev.WhyA = whyA + (ramB > 0f ? ", rammed +" + (ramB * 100f).ToString("0") + "%" : "");
            ev.WhyB = whyB + (ramA > 0f ? ", rammed +" + (ramA * 100f).ToString("0") + "%" : "");
            events.Add(ev); // under 'gate' (Advance runs inside the lock)

            // damage first: the bounce depends on whether a ship is destroyed
            Apply(sim, sa, sb, ev);
            bool deadA = sa.Status != EncounterEntityStatus.Alive, deadB = sb.Status != EncounterEntityStatus.Alive;

            // the bounce: only along the line between the ships, each ship scaled by the face it was struck on
            float j = (1f + e) * closing / (1f / ma + 1f / mb);
            float kA = Push(ev.FaceA), kB = Push(ev.FaceB);
            if (deadB && !deadA) kA *= 0.5f; // plowing through
            if (deadA && !deadB) kB *= 0.5f;
            Vector3 va2 = NoReversal(va, va - nrm * (j / ma * kA), mb / ma), vb2 = NoReversal(vb, vb + nrm * (j / mb * kB), ma / mb);
            TacticalMotion.SplitAt(a.Guid, t, phaseLen, pa2, va2, a.Cap);
            TacticalMotion.SplitAt(b.Guid, t, phaseLen, pb2, vb2, b.Cap);

            var line = new StringBuilder();
            line.Append(Phase0Logging.Stamp()).Append(" COLLISION at t=").Append(t.ToString("0.00")).Append(" ship ").Append(ev.IdA).Append(" (mass ").Append(ma.ToString("0.#"))
               .Append(", hit on its ").Append(FaceNames[ev.FaceA]).Append(", x").Append(ev.FactorA.ToString("0.###")).Append(": ").Append(ev.WhyA)
               .Append(", push x").Append(kA.ToString("0.##")).Append(deadA ? ", destroyed" : "")
               .Append(") and ship ").Append(ev.IdB).Append(" (mass ").Append(mb.ToString("0.#"))
               .Append(", hit on its ").Append(FaceNames[ev.FaceB]).Append(", x").Append(ev.FactorB.ToString("0.###")).Append(": ").Append(ev.WhyB)
               .Append(", push x").Append(kB.ToString("0.##")).Append(deadB ? ", destroyed" : "")
               .Append("), closing ").Append(closing.ToString("0")).Append(" (").Append((closing / ev.R).ToString("0.00")).Append(" R)")
               .Append(", v ").Append(va.magnitude.ToString("0")).Append(" -> ").Append(Mathf.Min(va2.magnitude, a.Cap).ToString("0"))
               .Append(" bent ").Append(Vector3.Angle(va, va2).ToString("0")).Append("°")
               .Append(" / ").Append(vb.magnitude.ToString("0")).Append(" -> ").Append(Mathf.Min(vb2.magnitude, b.Cap).ToString("0"))
               .Append(" bent ").Append(Vector3.Angle(vb, vb2).ToString("0")).Append("°")
               .Append(", pushed ").Append(overlap.ToString("0.0"));
            Plugin.Log.LogInfo(line.ToString());
            return true;
        }

        /// <summary>Share of the bounce a ship takes by the face it was struck on (front, rear, sides / top / bottom).</summary>
        private static float Push(int face)
        {
            return Mathf.Max(0f, face == 0 ? pushFront.Value : face == 2 ? pushRear.Value : pushSide.Value);
        }

        /// <summary>
        /// A collision may stop a ship along its old direction of travel but not throw it backwards, unless the other ship is
        /// at least ReverseMassRatio times as heavy ('otherOverOwn': the other ship's mass / this ship's).
        /// </summary>
        private static Vector3 NoReversal(Vector3 before, Vector3 after, float otherOverOwn)
        {
            if (otherOverOwn >= reverseMass.Value || before.sqrMagnitude < 1e-6f) return after;
            Vector3 u = before.normalized;
            float along = Vector3.Dot(after, u);
            return along < 0f ? after - u * along : after;
        }

        /// <summary>
        /// The face of 'ship' (at pos, rot) a collision from 'other' strikes: the sector-defence arcs (HitFace.Face). With a
        /// Ram Prow the front arc is wider by its extra degrees (in the ship's own plane). 'front': the front was struck.
        /// </summary>
        private static int FaceOf(GalaxyEncounterShip ship, Vector3 pos, Quaternion rot, Vector3 other, out bool front)
        {
            int face = HitFace.Face(ship.EncounterShip.EncounterEntityGUID, pos, rot, other);
            float extra = ShipMods.RamArc(ship);
            if (face != 0 && extra > 0f && (face == 1 || face == 3))
            {
                float a = HitFace.SideAngle(Quaternion.Inverse(rot) * (other - pos));
                if (Mathf.Abs(a) <= 45f + extra) face = 0;
            }
            front = face == 0;
            return face;
        }

        private static float Taken(GalaxyEncounterShip ship, int face, bool front, out string why)
        {
            if (front && ShipMods.RamArc(ship) > 0f) { why = "Ram Prow front x" + ramFactor.Value.ToString("0.##"); return Mathf.Max(0f, ramFactor.Value); }
            float f = face == 0 ? frontFactor.Value : face == 2 ? rearFactor.Value : sideFactor.Value;
            float sup = Mathf.Clamp01(ShipMods.Superstructure(ship));
            why = FaceNames[face] + " x" + f.ToString("0.##") + (sup > 0f ? ", Superstructure -" + (sup * 100f).ToString("0.#") + "%" : "");
            return Mathf.Max(0f, f * (1f - sup));
        }

        // ------------------------------------------------------------------ damage (server, at the moment of impact)

        private static readonly StaticString Health = "Health";

        // BattleSimulation.PhaseUpdate is a coroutine: a patch on it runs once, when the phase starts. The effect update runs
        // inside its loop on every simulation step, before weapons and the end of the phase, so collisions are settled
        // in time, and a last-turn collision is settled before the battle-end processing.
        [HarmonyPatch(typeof(BattleEffectController), nameof(BattleEffectController.UpdateActiveBattleEffects))]
        private static class Tick
        {
            private static void Prefix(IEncounterReportInstructionsContainer instructionsContainer)
            {
                var sim = instructionsContainer as BattleSimulation;
                if (sim == null || turn == null || !Inertia.On) return;
                try
                {
                    lock (gate) Advance(sim, sim.CurrentTime);
                }
                catch (System.Exception ex) { Plugin.Log.LogWarning("Collisions: " + ex.Message); }
            }
        }

        // The last simulation step can stop just short of the turn's end: settle the rest when the phase ends, before
        // the next turn is planned (Resolve drops the old turn) and before the battle-end processing.
        [HarmonyPatch(typeof(BattleSimulation), nameof(BattleSimulation.PhaseEnd))]
        private static class Flush
        {
            private static void Prefix(BattleSimulation __instance)
            {
                if (turn == null || !Inertia.On) return;
                try
                {
                    lock (gate) Advance(__instance, double.MaxValue);
                }
                catch (System.Exception ex) { Plugin.Log.LogWarning("Collisions: " + ex.Message); }
            }
        }

        [HarmonyPatch(typeof(ServerEncounter), nameof(ServerEncounter.CreateEncounterController))]
        private static class NewBattle
        {
            private static void Prefix() { Reset(); }
        }

        /// <summary>Damage of a collision, from both ships' health at the impact (both alive).</summary>
        private static void Apply(BattleSimulation sim, BattleSimulationShip a, BattleSimulationShip b, Event e)
        {
            e.Applied = true;
            float ha = HealthOf(a), hb = HealthOf(b);
            float x = e.Closing / Mathf.Max(1f, e.R);
            float pool = K * (ha + hb) * x * x;
            // A collision kill is credited to the other ship (last hit), not to whoever shot it before.
            Deeds.CreditHit(a, b, WeaponType.Undefined);
            Deeds.CreditHit(b, a, WeaponType.Undefined);
            e.DamageA = Damage(sim, a, e.FaceA, pool * e.FactorA);
            e.DamageB = Damage(sim, b, e.FaceB, pool * e.FactorB);
            string da = a.Status != EncounterEntityStatus.Alive ? " destroyed" : "", db = b.Status != EncounterEntityStatus.Alive ? " destroyed" : "";
            Plugin.Log.LogInfo(Phase0Logging.Stamp() + " COLLISION damage: ship " + e.IdA + " " + e.DamageA.ToString("0") + " (health " + ha.ToString("0") + da +
                               "), ship " + e.IdB + " " + e.DamageB.ToString("0") + " (health " + hb.ToString("0") + db + "); pool " + pool.ToString("0") +
                               " = " + K.ToString("0.###") + " x " + (ha + hb).ToString("0") + " x " + x.ToString("0.00") + "^2");
        }

        private static BattleSimulationShip ShipOf(BattleSimulation sim, ulong guid)
        {
            IBattleSimulationEntity ent;
            return sim.TryGetValue(guid, out ent) ? ent as BattleSimulationShip : null;
        }

        private static BattleSimulationShipSection Core(BattleSimulationShip ship)
        {
            if (ship.Sections == null) return null;
            foreach (var sec in ship.Sections)
                if (sec != null && sec.Status == EncounterEntityStatus.Alive && sec.SimulationObject != null && sec.SimulationObject.Tags.Contains(TagNames.ClassSectionCore)) return sec;
            return null;
        }

        /// <summary>Core health plus all sector defence health.</summary>
        private static float HealthOf(BattleSimulationShip ship)
        {
            var core = Core(ship);
            float h = core != null ? Mathf.Max(0f, core.GetPropertyValue(Health)) : 0f;
            var p = SectorDefense.Get(ship.EncounterEntityGUID);
            if (p != null) for (int i = 0; i < SectorDefense.Count; i++) h += p.Health[i];
            return h;
        }

        /// <summary>The sector defence facing the impact loses health first (no shields), then the core.</summary>
        private static float Damage(BattleSimulation sim, BattleSimulationShip ship, int face, float amount)
        {
            if (amount <= 0f) return 0f;
            float left = amount;
            var p = SectorDefense.Get(ship.EncounterEntityGUID);
            if (p != null && face >= 0 && face < SectorDefense.Count)
            {
                float take = Mathf.Min(left, p.Health[face]);
                p.Health[face] -= take;
                left -= take;
            }
            var core = Core(ship);
            if (left > 0f && core != null)
            {
                float cur = core.GetPropertyValue(Health);
                float to = Mathf.Max(0f, cur - left);
                core.SetPropertyBaseValue(Health, to, sim);
                left -= cur - to;
            }
            return amount - left;
        }

        // ------------------------------------------------------------------ display (client)

        private static GUIStyle labelStyle;

        /// <summary>Damage numbers at the impact point for a few seconds after it (battle playback, tactical view only).</summary>
        internal static void OnGUI()
        {
            if (!Inertia.On || events.Count == 0 || UnityEngine.Event.current.type != EventType.Repaint) return;
            if (!Planning.InScanView()) return; // tactical (scan) view only: in the normal view the label floats over the battle
            var ge = ClientReplay.Active;
            Camera cam = Planning.ArenaCamera();
            if (ge == null || cam == null) return;
            double now = ge.CurrentTime;
            if (labelStyle == null)
            {
                labelStyle = new GUIStyle(GUI.skin.label) { fontSize = 13, fontStyle = FontStyle.Bold, alignment = TextAnchor.MiddleCenter, richText = true };
                labelStyle.normal.textColor = Color.white;
            }
            lock (gate)
                foreach (var e in events)
                {
                    if (now < e.T || now > e.T + labelSeconds.Value) continue;
                    Vector3 sp = cam.WorldToScreenPoint(e.Where);
                    if (sp.z <= 0f) continue;
                    string text = "<color=#FFB060>COLLISION</color>" + (e.DamageA >= 0f ? "\n<color=#FF7060>-" + e.DamageA.ToString("0") + "  /  -" + e.DamageB.ToString("0") + "</color>" : "");
                    var r = new Rect(sp.x - 90f, Screen.height - sp.y - 40f, 180f, 40f);
                    GUI.color = new Color(0f, 0f, 0f, 0.8f);
                    GUI.Label(new Rect(r.x + 1f, r.y + 1f, r.width, r.height), text.Replace("FFB060", "000000").Replace("FF7060", "000000"), labelStyle);
                    GUI.color = Color.white;
                    GUI.Label(r, text, labelStyle);
                }
        }

        // ------------------------------------------------------------------ enemy AI (expected damage of a contact)

        /// <summary>
        /// Share of its own health a ship of mass 'ms' and health 'hs' would lose bumping a ship of mass 'mo' and health
        /// 'ho' at closing speed v (R: reference speed), struck on a side (the worst case).
        /// </summary>
        internal static float ExpectedLoss(float hs, float ho, float ms, float mo, float v, float r)
        {
            if (hs <= 0f) return 0f;
            float x = v / Mathf.Max(1f, r);
            return K * (hs + ho) * x * x * mo / (ms + mo) * Mathf.Max(1f, sideFactor.Value) / hs;
        }

        /// <summary>A ship's health as the battle UI shows it (0 if unknown).</summary>
        internal static float ClientHealth(GalaxyEncounterShip s)
        {
            try { var w = ShipPanel.Wrapper(s); return w != null ? Mathf.Max(0f, w.Health) : 0f; }
            catch { return 0f; }
        }
    }
}
