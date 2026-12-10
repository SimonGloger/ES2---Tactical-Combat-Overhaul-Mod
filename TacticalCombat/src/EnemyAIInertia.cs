using System.Collections.Generic;
using System.Text;
using BepInEx.Configuration;
using UnityEngine;

namespace TacticalCombat
{
    /// <summary>
    /// Enemy AI under Inertia movement (Inertia.md, build step 2). Same scoring as the Classic search (bearing, range
    /// band, attack angle, reach, crowding), with these differences:
    ///  - The grid is turn x pitch x tilt x thrust share, Retro shares included; lateral thrust (port / starboard) is
    ///    tried afterwards on the best few grid courses only. Every course is scored where it
    ///    really ends: Inertia.CourseEnd, so the drift counts.
    ///  - Player ships are expected where they drift to: their current velocity, as the player sees it too.
    ///  - One-phase look-ahead: from the end of this phase the ship drifts on by its new velocity. A course is
    ///    penalised by how far that next drift point lands from the wanted range, beyond what one more phase of
    ///    thrust can still correct. So the AI brakes in time and does not shoot through its band.
    ///  - Care with thrust: a small cost per unit of thrust, and a penalty for closing faster than one phase of
    ///    thrust can cancel.
    /// </summary>
    internal static partial class EnemyAI
    {
        private static ConfigEntry<float> weightLookAhead, weightOverspeed, weightThrust, weightCollision;

        private static void InitInertia(ConfigFile config)
        {
            weightLookAhead = config.Bind("EnemyAI", "InertiaWeightLookAhead", 1.2f,
                "Inertia only. How much enemies avoid courses whose next drift (one phase on) misses their range band by more than one phase of thrust can fix.");
            weightOverspeed = config.Bind("EnemyAI", "InertiaWeightOverspeed", 0.6f,
                "Inertia only. Penalty per R of speed relative to their target above R (faster than one phase of thrust can cancel).");
            weightCollision = config.Bind("EnemyAI", "InertiaWeightCollision", 10f,
                "Inertia only. Penalty per share of its own health a course's expected collisions would cost (1 = the whole ship): enemies avoid paths through where they expect other ships.");
            weightThrust = config.Bind("EnemyAI", "InertiaWeightThrust", 0.15f,
                "Inertia only. Cost of full thrust (Retro counts too): enemies prefer modest thrust when it serves almost as well.");
        }

        // thrust shares: Retro (of the Retro maximum, negative) and ahead (of R)
        private static readonly float[] RetroShares = { 1f, 0.5f };
        private static readonly float[] AheadShares = { 0f, 0.15f, 0.3f, 0.5f, 0.75f, 1f };
        // lateral shares of its own lateral cap, tried on the best grid courses only (stage 2)
        private static readonly float[] LateralShares = { -1f, -0.5f, 0.5f, 1f };
        private const int TopCourses = 6;
        private static readonly float[] topScore = new float[TopCourses];
        private static readonly Vector4[] topCourse = new Vector4[TopCourses]; // turn, pitch, roll, thrust

        // the phase being planned starts here; player ships are committed before the AI, so their velocity is read at
        // the phase start (their new velocity would give their orders away)
        private static double phaseStart;

        private static Vector3 VelocityNow(GalaxyEncounterShip s) { return TacticalMotion.VelocityAt(s.EncounterShip.EncounterEntityGUID, phaseStart); }

        private static Vector3 DriftPoint(GalaxyEncounterShip s) { return s.Position + VelocityNow(s); }

        /// <summary>One enemy ship's course under Inertia; adds its end to 'planned'.</summary>
        private static void PlanInertia(GalaxyEncounterShip e, List<GalaxyEncounterShip> enemies, List<GalaxyEncounterShip> plannedShips,
                                        List<Vector3> planned, List<GalaxyEncounterShip> players, List<GalaxyEncounterShip> targets,
                                        double t0, double t1, StringBuilder log)
        {
            phaseStart = t0;
            var clock = System.Diagnostics.Stopwatch.StartNew();
            double setupMs = 0, searchMs = 0;
            int courses = 0, clear = 0;
            Vector3 start;
            Quaternion rot0;
            Inertia.StartPose(e, out start, out rot0);
            Vector3 v0 = VelocityNow(e);
            float cap = Inertia.Cap(e), range = Mathf.Max(1f, Planning.Range(e));
            Vector3 drift0 = start + v0;

            // target: nearest player ship by where both drift to
            GalaxyEncounterShip target = null;
            // (drift points worked out once, not inside the sort's comparisons)
            var near = new List<GalaxyEncounterShip>(targets.Count);
            var nearDrift = new List<Vector3>(targets.Count);
            var nearD2 = new List<float>(targets.Count);
            foreach (var t in targets)
            {
                Vector3 dp = DriftPoint(t);
                float d2 = (dp - drift0).sqrMagnitude;
                int at = 0;
                while (at < nearD2.Count && nearD2[at] <= d2) at++; // nearest first; ties keep their order
                near.Insert(at, t); nearDrift.Insert(at, dp); nearD2.Insert(at, d2);
            }
            if (near.Count > 0) target = near[0];
            if (near.Count > 3) { near.RemoveRange(3, near.Count - 3); nearDrift.RemoveRange(3, nearDrift.Count - 3); }

            float bestScore = float.MinValue, bestBearing = 0f, preferred = 0f, bestTurn = 0f, bestPitch = 0f, bestRoll = 0f, bestThrust = 0f, bestLateral = 0f;
            bool bestFromAbove = false;
            int band = 1;
            float bestLook = 0f, bestCollide = 0f;
            if (target != null)
            {
                var weapons = WeaponPlanning.Weapons(e);
                var table = Table(weapons);
                preferred = PreferredDistance(weapons, out band);
                // obstacles: allies that already chose (their planned end), everyone else where they drift to
                // Same test as Spacing.IsClear, prepared once per ship: exemptions and envelope sizes (tag lookups) are
                // the same for all ~840 courses, so only the squared distances are left in the loop.
                var obsPos = new List<Vector3>();
                var obsMin2 = new List<float>();
                System.Action<GalaxyEncounterShip, Vector3> addObstacle = (o, at) =>
                {
                    if (o == e || Spacing.Exempt(e, o)) return;
                    float m = Spacing.MinDistance(e, o) - 0.01f;
                    if (m <= 0f) return; // a distance is never below zero
                    obsPos.Add(at);
                    obsMin2.Add(m * m);
                };
                // Escorts and pack members fly their capital's (leader's) course: once it has chosen, their follow
                // segments (added before the AI plans) give where they really are; before that, their drift.
                var plannedGuids = new HashSet<ulong>();
                foreach (var p in plannedShips) plannedGuids.Add(p.EncounterShip.EncounterEntityGUID);
                System.Func<GalaxyEncounterShip, bool> follows = o =>
                {
                    ulong c;
                    return Squads.IsEscort(o, out c) && plannedGuids.Contains(c);
                };
                for (int i = 0; i < plannedShips.Count; i++) addObstacle(plannedShips[i], planned[i]);
                foreach (var o in enemies)
                    if (o != e && !plannedShips.Contains(o))
                    {
                        Vector3 endP;
                        Quaternion endR;
                        if (follows(o) && TacticalMotion.TryPose(o.EncounterShip.EncounterEntityGUID, t1, out endP, out endR)) addObstacle(o, endP);
                        else addObstacle(o, DriftPoint(o));
                    }
                foreach (var p in players) addObstacle(p, DriftPoint(p));
                int obsCount = obsPos.Count;

                // Collisions: where the other ships are expected along the turn (u = 1/4 .. 1). Allies that already
                // chose: their committed course; the rest (other enemies, player ships): their drift.
                const int pathSamples = 4;
                double span = t1 - t0;
                float ownMass = Collisions.MassOf(e), ownHealth = Collisions.ClientHealth(e);
                var mover = new List<Vector3[]>();
                var moverVel = new List<Vector3[]>();
                var moverMin = new List<float>();
                var moverMass = new List<float>();
                var moverHealth = new List<float>();
                var moverR = new List<float>();
                var moverShip = new List<GalaxyEncounterShip>();
                if (ownHealth > 0f)
                {
                    System.Action<GalaxyEncounterShip, bool> addMover = (o, committed) =>
                    {
                        if (o == e || Spacing.Exempt(e, o)) return;
                        var ps = new Vector3[pathSamples];
                        var vs = new Vector3[pathSamples];
                        ulong og = o.EncounterShip.EncounterEntityGUID;
                        Vector3 ov = VelocityNow(o);
                        for (int k = 0; k < pathSamples; k++)
                        {
                            float u = (k + 1f) / pathSamples;
                            Quaternion qr;
                            if (committed && TacticalMotion.TryPose(og, t0 + span * u, out ps[k], out qr)) vs[k] = TacticalMotion.VelocityAt(og, t0 + span * u);
                            else { ps[k] = o.Position + ov * u; vs[k] = ov; }
                        }
                        mover.Add(ps); moverVel.Add(vs);
                        moverMin.Add(Spacing.MinDistance(e, o));
                        moverMass.Add(Collisions.MassOf(o));
                        moverHealth.Add(Collisions.ClientHealth(o));
                        moverR.Add(0.5f * (range + Mathf.Max(1f, Planning.Range(o))));
                        moverShip.Add(o);
                    };
                    foreach (var o in plannedShips) addMover(o, true);
                    foreach (var o in enemies) if (!plannedShips.Contains(o)) addMover(o, follows(o));
                    foreach (var p in players) addMover(p, false);
                }
                int moverCount = mover.Count;

                // Its own escorts (or pack) fly this course with it, each in its slot: their contacts count too, each as
                // a share of that escort's health. A newly attached escort drifts into its slot over the phase.
                var escOff = new List<Vector3>();
                var escStart = new List<Vector3>();
                var escJoin = new List<bool>();
                var escHealth = new List<float>();
                var escMass = new List<float>();
                var escMin = new List<float[]>(); // per mover
                var escR = new List<float[]>();   // per mover
                foreach (ulong eg in Squads.EscortsOf(e.EncounterShip.EncounterEntityGUID))
                {
                    var es = WeaponPlanning.ShipByGuid(eg);
                    ulong cap0;
                    Vector3 off;
                    if (es == null || !es.IsValid() || !Squads.SlotOf(eg, out cap0, out off)) continue;
                    float eh = Collisions.ClientHealth(es);
                    if (eh <= 0f) continue;
                    Vector3 slot0 = start + rot0 * off;
                    escOff.Add(off);
                    escStart.Add(es.Position);
                    escJoin.Add(Vector3.Distance(new Vector3(slot0.x, 0f, slot0.z), new Vector3(es.Position.x, 0f, es.Position.z)) > 1f);
                    escHealth.Add(eh);
                    escMass.Add(Collisions.MassOf(es));
                    float er = Mathf.Max(1f, Planning.Range(es));
                    var mins = new float[moverCount];
                    var rs = new float[moverCount];
                    for (int mi = 0; mi < moverCount; mi++)
                    {
                        mins[mi] = Spacing.Exempt(es, moverShip[mi]) ? 0f : Spacing.MinDistance(es, moverShip[mi]);
                        rs[mi] = 0.5f * (er + Mathf.Max(1f, Planning.Range(moverShip[mi])));
                    }
                    escMin.Add(mins);
                    escR.Add(rs);
                }
                int escCount = escOff.Count;
                var escHit = new bool[escCount * Mathf.Max(1, moverCount)];
                float crowdR = crowdingRadius.Value;

                Vector3 vt = VelocityNow(target);
                Vector3 tp = target.Position + vt, tp2 = tp + vt; // the target at the end of this phase and of the next
                Quaternion tr = target.Rotation;
                ulong tg = target.EncounterShip.EncounterEntityGUID;
                float pref = Mathf.Max(1f, preferred);
                const int turnSteps = 7, pitchSteps = 5;

                var thrusts = new List<float>();
                float retro = Inertia.RetroShareOf(e); // its own cap (Retrothrusters)
                foreach (float s in RetroShares) thrusts.Add(-s * retro * range);
                foreach (float s in AheadShares) thrusts.Add(s * range);
                setupMs = clock.Elapsed.TotalMilliseconds;

                // One course: its score, or float.MinValue when it ends inside another ship's envelope.
                float Score(float turn, float pitch, float roll, float thrust, float lateral, float lim, out float bearingOut, out float lookOut, out float collideOut, out bool topBottomOut)
                {
                    bearingOut = lookOut = collideOut = 0f;
                    topBottomOut = false;
                    Vector3 pos, v1;
                    Quaternion r;
                    Inertia.CourseEnd(start, rot0, v0, turn, pitch, roll, thrust, lateral, cap, out pos, out r, out v1);
                    courses++;
                    for (int oi = 0; oi < obsCount; oi++) // envelopes: never end too close to another ship
                        if ((pos - obsPos[oi]).sqrMagnitude < obsMin2[oi]) return float.MinValue;
                    clear++;

                    float rangeErr = Mathf.Abs(Vector3.Distance(pos, tp) - preferred) / pref;
                    float crowd = 0f;
                    foreach (var q in planned)
                    {
                        float dd = Vector3.Distance(q, pos);
                        if (dd < crowdR) crowd += (crowdR - dd) / crowdR;
                    }
                    int face = HitFace.Face(tg, tp, tr, pos);
                    bool topBottom = face == HitFace.Top || face == HitFace.Bottom;
                    float bearing = Bearing(table, pos, r, tp);
                    float reach = bearing;
                    for (int ni = 0; ni < near.Count && reach <= 0f; ni++)
                        if (near[ni] != target) reach = Bearing(table, pos, r, nearDrift[ni]);

                    // look-ahead: next phase's drift point, less what a phase of thrust can still correct (about R/2)
                    float look = Mathf.Max(0f, Mathf.Abs(Vector3.Distance(pos + v1, tp2) - preferred) - 0.5f * range) / pref;
                    float overspeed = Mathf.Max(0f, (v1 - vt).magnitude - range) / range;

                    // collisions on the way: expected share of own health lost (first contact with each ship)
                    float collide = 0f;
                    for (int mi = 0; mi < moverCount; mi++)
                    {
                        var ps = mover[mi];
                        for (int k = 0; k < pathSamples; k++)
                        {
                            float u = (k + 1f) / pathSamples;
                            Vector3 sp = start + v0 * u + 0.5f * (v1 - v0) * (u * u), sv = v0 + (v1 - v0) * u;
                            Vector3 d = ps[k] - sp;
                            if (d.sqrMagnitude >= moverMin[mi] * moverMin[mi]) continue;
                            float closing = d.sqrMagnitude > 1e-6f ? Mathf.Max(0f, -Vector3.Dot(moverVel[mi][k] - sv, d.normalized)) : (moverVel[mi][k] - sv).magnitude;
                            collide += Collisions.ExpectedLoss(ownHealth, moverHealth[mi], ownMass, moverMass[mi], closing, moverR[mi]);
                            break;
                        }
                    }
                    if (escCount > 0 && moverCount > 0)
                    {
                        System.Array.Clear(escHit, 0, escHit.Length);
                        for (int k = 0; k < pathSamples; k++)
                        {
                            float u = (k + 1f) / pathSamples;
                            Vector3 sp = start + v0 * u + 0.5f * (v1 - v0) * (u * u), sv = v0 + (v1 - v0) * u;
                            Quaternion ru = Quaternion.Slerp(rot0, r, u); // Inertia turns evenly about one axis
                            for (int j = 0; j < escCount; j++)
                            {
                                Vector3 slot = sp + ru * escOff[j];
                                Vector3 ep = escJoin[j] ? Vector3.Lerp(escStart[j], slot, u) : slot;
                                var mins = escMin[j];
                                for (int mi = 0; mi < moverCount; mi++)
                                {
                                    int hi = j * moverCount + mi;
                                    if (escHit[hi] || mins[mi] <= 0f) continue;
                                    Vector3 d = mover[mi][k] - ep;
                                    if (d.sqrMagnitude >= mins[mi] * mins[mi]) continue;
                                    escHit[hi] = true; // first contact with each ship only
                                    Vector3 ov = moverVel[mi][k];
                                    float closing = d.sqrMagnitude > 1e-6f ? Mathf.Max(0f, -Vector3.Dot(ov - sv, d.normalized)) : (ov - sv).magnitude;
                                    collide += Collisions.ExpectedLoss(escHealth[j], moverHealth[mi], escMass[j], moverMass[mi], closing, escR[j][mi]);
                                }
                            }
                        }
                    }
                    bearingOut = bearing; lookOut = look; collideOut = collide; topBottomOut = topBottom;
                    return weightBearing.Value * bearing - weightRange.Value * rangeErr - weightCrowding.Value * crowd
                         + (topBottom ? weightAttackAngle.Value * bearing : 0f)
                         - (reach <= 0f ? weightNoReach.Value : 0f)
                         - weightLookAhead.Value * look
                         - weightOverspeed.Value * overspeed
                         - weightThrust.Value * (Mathf.Abs(thrust) + (thrust > 0f ? Inertia.LateralCost : 1f) * Mathf.Abs(lateral)) / range // lateral shares the budget ahead, not Retro
                         - weightCollision.Value * collide
                         - 0.02f * (Mathf.Abs(turn) + Mathf.Abs(pitch) + Mathf.Abs(roll)) / Mathf.Max(1f, lim); // tie-break: smaller manoeuvres
                }

                // Stage 1: the grid without lateral thrust, keeping the best few courses.
                // Stage 2: lateral thrust (port / starboard, half and full of its cap) tried on those only. Lateral in the
                // full grid would triple the search (the AI hitches were an issue); this adds 4 x TopCourses courses.
                int kept = 0;
                for (int i = 0; i < TopCourses; i++) topScore[i] = float.MinValue;
                foreach (float thrust in thrusts)
                {
                    float lim = Planning.CourseLimit(e, thrust);
                    for (int ti = 0; ti < turnSteps; ti++)
                    {
                        float turn = lim <= 0f ? 0f : -lim + 2f * lim * ti / (turnSteps - 1);
                        for (int pi = 0; pi < pitchSteps; pi++)
                        {
                            float pitch = lim <= 0f ? 0f : -lim + 2f * lim * pi / (pitchSteps - 1);
                            for (int ri = 0; ri < 3; ri++)
                            {
                                float roll = ri == 0 ? 0f : ri == 1 ? -lim : lim;
                                if (ri > 0 && lim <= 0f) continue;
                                float bearing, look, collide;
                                bool topBottom;
                                float score = Score(turn, pitch, roll, thrust, 0f, lim, out bearing, out look, out collide, out topBottom);
                                if (score == float.MinValue) continue;
                                if (score > bestScore)
                                {
                                    bestScore = score; bestBearing = bearing; bestLook = look; bestCollide = collide;
                                    bestTurn = turn; bestPitch = pitch; bestRoll = roll; bestThrust = thrust; bestLateral = 0f; bestFromAbove = topBottom;
                                }
                                // keep the best TopCourses (insertion into a small sorted array)
                                if (score > topScore[TopCourses - 1])
                                {
                                    int at = TopCourses - 1;
                                    while (at > 0 && topScore[at - 1] < score) { topScore[at] = topScore[at - 1]; topCourse[at] = topCourse[at - 1]; at--; }
                                    topScore[at] = score;
                                    topCourse[at] = new Vector4(turn, pitch, roll, thrust);
                                    if (kept < TopCourses) kept++;
                                }
                            }
                        }
                    }
                }
                float latMax = Inertia.LateralShareOf(e) * range;
                if (latMax >= 0.5f)
                    for (int i = 0; i < kept; i++)
                    {
                        var c = topCourse[i];
                        foreach (float ls in LateralShares)
                        {
                            float thrust = c.w, lateral = ls * latMax;
                            Inertia.ClampThrust(e, ref thrust, ref lateral);
                            // the turn limit follows the thrust band; a course past the new limit is left out
                            float lim = Planning.CourseLimit(e, thrust);
                            if (Mathf.Abs(c.x) > lim + 0.01f || Mathf.Abs(c.y) > lim + 0.01f || Mathf.Abs(c.z) > lim + 0.01f) continue;
                            float bearing, look, collide;
                            bool topBottom;
                            float score = Score(c.x, c.y, c.z, thrust, lateral, lim, out bearing, out look, out collide, out topBottom);
                            if (score > bestScore)
                            {
                                bestScore = score; bestBearing = bearing; bestLook = look; bestCollide = collide;
                                bestTurn = c.x; bestPitch = c.y; bestRoll = c.z; bestThrust = thrust; bestLateral = lateral; bestFromAbove = topBottom;
                            }
                        }
                    }
                if (designateTargets.Value)
                    foreach (var w in weapons) WeaponTargeting.Designations[w.Guid] = target.EncounterShip.EncounterEntityGUID;
                searchMs = clock.Elapsed.TotalMilliseconds - setupMs;
            }

            double commitFrom = clock.Elapsed.TotalMilliseconds;
            var seg = Inertia.Commit(e, t0, t1, start, rot0, bestTurn, bestPitch, bestRoll, bestThrust, bestLateral, null);
            Vector3 end = seg.P3;
            // a hidden ship opens fire once its target is inside its best band at the end of the move
            if (target != null && Stealth.IsHidden(e) && !Stealth.OpenFireOrdered(e))
            {
                float rsc = WeaponTargeting.RangeScale;
                float outer = (band == 0 ? WeaponTargeting.ShortMax : band == 1 ? WeaponTargeting.MediumMax : WeaponTargeting.LongMax) * rsc;
                if (Vector3.Distance(end, DriftPoint(target)) <= outer) Stealth.SetOpenFire(e, true);
            }
            double commitMs = clock.Elapsed.TotalMilliseconds - commitFrom;
            planned.Add(end);
            plannedShips.Add(e);
            int tb = Inertia.Band(e, bestThrust);
            log.Append("  enemy ").Append(e.EncounterShip.ShipGUID).Append(' ').Append(Planning.SizeName(e))
               .Append(" inertia v ").Append(seg.V0.magnitude.ToString("0")).Append(" -> ").Append(seg.V1.magnitude.ToString("0"))
               .Append(" thrust ").Append(bestThrust.ToString("0")).Append(" (").Append(tb < 0 ? "Retro" : BandNames[tb]).Append(')')
               .Append(Mathf.Abs(bestLateral) >= 0.5f ? (bestLateral > 0f ? " lateral starboard " : " lateral port ") + Mathf.Abs(bestLateral).ToString("0") : "")
               .Append(" target=").Append(target == null ? "none" : target.EncounterShip.ShipGUID.ToString())
               .Append(" wants ").Append(Bands[band]).Append(" (").Append(preferred.ToString("0")).Append(")")
               .Append(" endDist=").Append(target == null ? "-" : Vector3.Distance(end, DriftPoint(target)).ToString("0"))
               .Append(" lookMiss=").Append((bestLook * Mathf.Max(1f, preferred)).ToString("0"))
               .Append(bestCollide > 0f ? " collideRisk=" + (bestCollide * 100f).ToString("0.#") + "%" : "")
               .Append(" bearing=").Append((bestBearing * 100f).ToString("0")).Append('%')
               .Append(" turn ").Append(bestTurn.ToString("0")).Append(" pitch ").Append(bestPitch.ToString("0")).Append(" tilt ").Append(bestRoll.ToString("0"))
               .Append(bestFromAbove ? " hits top/bottom" : "").Append(" height ").Append((end.y - Planning.GridY).ToString("+0;-0;0"))
               .Append(" | ").Append(clock.Elapsed.TotalMilliseconds.ToString("0.0")).Append(" ms: setup ").Append(setupMs.ToString("0.0"))
               .Append(" search ").Append(searchMs.ToString("0.0")).Append(" (").Append(clear).Append('/').Append(courses).Append(" clear)")
               .Append(" commit ").Append(commitMs.ToString("0.0")).AppendLine();
        }
    }
}
