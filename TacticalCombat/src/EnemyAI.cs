using System.Collections.Generic;
using System.Text;
using BepInEx.Configuration;
using UnityEngine;

namespace TacticalCombat
{
    /// <summary>
    /// Enemy ships under the same movement rules as the player's: the 3D course model of the heading box (turn,
    /// pitch and tilt relative to its own orientation, Speed Ahead with the Slow / Half Ahead turn bonus, size-based
    /// range and turn limit). Every turn, at the moment the player commits, each enemy ship picks the best course
    /// among a grid of speeds x turns x pitches x tilts, scored by:
    ///  - range: closeness (3D) to the middle of the range band its weapons deal the most damage in,
    ///  - bearing: share of its weapon DPS that can hit its target from the end pose (real 3D arcs and reach),
    ///  - attack angle: a bonus when its target would be hit on its top or bottom face (HitFace, from its box),
    ///  - no reach: a penalty when no weapon can reach any of the nearest player ships from that pose,
    ///  - crowding: penalty for ending close to an ally's planned end position.
    /// Its target is the nearest player ship; all its weapons are designated on it (falling back to automatic
    /// targeting when that ship cannot be shot). Decisions use start-of-turn positions only, so both sides
    /// move simultaneously without knowing each other's orders.
    /// </summary>
    internal static partial class EnemyAI
    {
        private static ConfigEntry<bool> enabled, designateTargets;
        private static ConfigEntry<float> weightRange, weightBearing, weightCrowding, crowdingRadius, weightAttackAngle, weightNoReach;

        internal static bool Enabled { get { return enabled.Value; } }

        internal static void Init(ConfigFile config)
        {
            enabled = config.Bind("EnemyAI", "Enabled", true,
                "Enemy ships get orders under the same movement rules as yours. false: they fly their vanilla routes.");
            designateTargets = config.Bind("EnemyAI", "DesignateTargets", true,
                "Enemy ships focus all their weapons on the ship they manoeuvre against.");
            weightRange = config.Bind("EnemyAI", "WeightRange", 1.5f, "How much enemies care about reaching their best range band.");
            weightBearing = config.Bind("EnemyAI", "WeightBearing", 2f, "How much enemies care about bringing their weapons to bear.");
            weightCrowding = config.Bind("EnemyAI", "WeightCrowding", 1f, "How much enemies avoid ending next to each other.");
            crowdingRadius = config.Bind("EnemyAI", "CrowdingRadius", 40f, "Distance below which two enemy ships count as crowded.");
            weightAttackAngle = config.Bind("EnemyAI", "WeightAttackAngle", 0.6f, "Bonus for ending where its shots hit the target's top or bottom (scaled by bearing).");
            weightNoReach = config.Bind("EnemyAI", "WeightNoReach", 0.75f, "Penalty for ending where no weapon reaches any of the nearest player ships.");
            InitInertia(config);
        }

        private static readonly string[] Bands = { "Short", "Medium", "Long" };
        private static readonly string[] BandNames = { "Slow", "Half", "Full" };

        /// <summary>Band index (0 short, 1 medium, 2 long) for a distance, or -1 beyond long range.</summary>
        private static int BandOf(float distance)
        {
            float rs = WeaponTargeting.RangeScale;
            if (distance <= WeaponTargeting.ShortMax * rs) return 0;
            if (distance <= WeaponTargeting.MediumMax * rs) return 1;
            if (distance <= WeaponTargeting.LongMax * rs) return 2;
            return -1;
        }

        /// <summary>The band (0 short, 1 medium, 2 long) the enemy AI plans this ship's course for; 1 without weapons.</summary>
        internal static int BestBand(GalaxyEncounterShip ship)
        {
            int band;
            PreferredDistance(WeaponPlanning.Weapons(ship), out band);
            return band;
        }

        /// <summary>Distance the ship wants to fight at: inside the band where its weapons do the most DPS.</summary>
        private static float PreferredDistance(List<WeaponPlanning.WeaponInfo> weapons, out int band)
        {
            var dps = new float[3];
            foreach (var w in weapons)
                for (int b = 0; b < 3; b++)
                    if (w.Bands.Contains(Bands[b])) dps[b] += WeaponPlanning.Prop(w.Module, "DamagePerSecond" + Bands[b]);
            band = 1;
            for (int b = 0; b < 3; b++) if (dps[b] > dps[band] + 0.001f) band = b;
            float rs = WeaponTargeting.RangeScale;
            switch (band)
            {
                // the middle of the band (live bands: WeaponTargeting.ShortMax / MediumMax / LongMax x RangeScale)
                case 0: return 0.5f * WeaponTargeting.ShortMax * rs;
                case 2: return 0.5f * (WeaponTargeting.MediumMax + WeaponTargeting.LongMax) * rs;
                default: return 0.5f * (WeaponTargeting.ShortMax + WeaponTargeting.MediumMax) * rs;
            }
        }

        /// <summary>Share (0..1) of the ship's weapon DPS that can hit 'target' from pose (pos, facing).</summary>
        internal static float Bearing(List<WeaponPlanning.WeaponInfo> weapons, Vector3 pos, Vector3 facing, Vector3 target)
        {
            return Bearing(weapons, pos, Quaternion.LookRotation(facing, Vector3.up), target);
        }

        /// <summary>A weapon's damage per band, read once per turn (property reads are slow inside the move search).</summary>
        private struct WeaponDps
        {
            public WeaponPlanning.WeaponInfo W;
            public float Best, Short, Medium, Long;
            public bool HasShort, HasMedium, HasLong;
            public float Of(int band) { return band == 0 ? Short : band == 1 ? Medium : Long; }
            public bool Has(int band) { return band == 0 ? HasShort : band == 1 ? HasMedium : HasLong; }
        }

        private static List<WeaponDps> Table(List<WeaponPlanning.WeaponInfo> weapons)
        {
            var list = new List<WeaponDps>(weapons.Count);
            foreach (var w in weapons)
            {
                var d = new WeaponDps { W = w };
                d.HasShort = w.Bands.Contains(Bands[0]); d.HasMedium = w.Bands.Contains(Bands[1]); d.HasLong = w.Bands.Contains(Bands[2]);
                if (d.HasShort) d.Short = WeaponPlanning.Prop(w.Module, "DamagePerSecond" + Bands[0]);
                if (d.HasMedium) d.Medium = WeaponPlanning.Prop(w.Module, "DamagePerSecond" + Bands[1]);
                if (d.HasLong) d.Long = WeaponPlanning.Prop(w.Module, "DamagePerSecond" + Bands[2]);
                d.Best = Mathf.Max(d.Short, Mathf.Max(d.Medium, d.Long));
                if (d.Best <= 0f) d.Best = 1f;
                list.Add(d);
            }
            return list;
        }

        /// <summary>Bearing from a precomputed weapon table (same result as the list version).</summary>
        private static float Bearing(List<WeaponDps> table, Vector3 pos, Quaternion rot, Vector3 target)
        {
            Vector3 to = target - pos;
            float d = to.magnitude;
            if (d < 0.01f) return 0f;
            to /= d;
            float total = 0f, bearing = 0f;
            for (int i = 0; i < table.Count; i++)
            {
                var t = table[i];
                total += t.Best;
                var w = t.W;
                int band = BandOf(d / w.RangeFactor);
                if (band < 0 || d > w.MaxRange || !t.Has(band) || w.Slot == null || w.Slot.LinesOfSight == null) continue;
                if (Arc3D.InArc(w, rot, to)) bearing += t.Of(band);
            }
            return total > 0f ? Mathf.Clamp01(bearing / total) : 0f;
        }

        /// <summary>Share (0..1) of the ship's weapon DPS that can hit 'target' from pose (pos, rot): 3D arcs and reach.</summary>
        internal static float Bearing(List<WeaponPlanning.WeaponInfo> weapons, Vector3 pos, Quaternion rot, Vector3 target)
        {
            Vector3 to = target - pos; // 3D: height counts for range and the up/down limit
            float d = to.magnitude;
            if (d < 0.01f) return 0f;
            to /= d;
            float total = 0f, bearing = 0f;
            foreach (var w in weapons)
            {
                float best = 0f;
                for (int b = 0; b < 3; b++)
                    if (w.Bands.Contains(Bands[b])) best = Mathf.Max(best, WeaponPlanning.Prop(w.Module, "DamagePerSecond" + Bands[b]));
                if (best <= 0f) best = 1f;
                total += best;
                int band = BandOf(d / w.RangeFactor);
                if (band < 0 || d > w.MaxRange || !w.Bands.Contains(Bands[band]) || w.Slot == null || w.Slot.LinesOfSight == null) continue;
                if (Arc3D.InArc(w, rot, to)) bearing += WeaponPlanning.Prop(w.Module, "DamagePerSecond" + Bands[band]);
            }
            return total > 0f ? Mathf.Clamp01(bearing / total) : 0f;
        }

        /// <summary>
        /// What an enemy ship must keep its envelope against: allies that already chose (their planned end), allies
        /// still to choose (where they are now) and player ships (where they are now; their orders are not known).
        /// </summary>
        private static List<Spacing.Obstacle> Obstacles(GalaxyEncounterShip self, List<GalaxyEncounterShip> enemies,
                                                        List<GalaxyEncounterShip> plannedShips, List<Vector3> planned,
                                                        List<GalaxyEncounterShip> players)
        {
            var list = new List<Spacing.Obstacle>();
            for (int i = 0; i < plannedShips.Count; i++) list.Add(new Spacing.Obstacle { Ship = plannedShips[i], Position = planned[i] });
            foreach (var e in enemies)
                if (e != self && !plannedShips.Contains(e)) list.Add(new Spacing.Obstacle { Ship = e, Position = e.Position });
            foreach (var p in players) list.Add(new Spacing.Obstacle { Ship = p, Position = p.Position });
            return list;
        }

        /// <summary>Plans one turn for every enemy ship. Called from Planning.CommitOrders.</summary>
        internal static void PlanTurn(double t0, double t1, StringBuilder log)
        {
            if (!enabled.Value) return;
            var watch = System.Diagnostics.Stopwatch.StartNew();
            int planCount = 0;
            var players = new List<GalaxyEncounterShip>(Planning.OwnShips());
            var targets = new List<GalaxyEncounterShip>(players);
            targets.RemoveAll(Stealth.IsHidden); // hidden player ships: the AI does not know they are there
            var enemies = new List<GalaxyEncounterShip>(WeaponPlanning.AllEnemyShips());
            if (enemies.Count == 0) return;
            // big ships first, so smaller ones spread around them
            enemies.Sort((a, b) => Planning.SizeClass(b).CompareTo(Planning.SizeClass(a)));
            var planned = new List<Vector3>();
            var plannedShips = new List<GalaxyEncounterShip>();

            foreach (var e in enemies)
            {
                ulong escortOf;
                if (Squads.IsEscort(e, out escortOf)) continue; // flies in its capital's formation (EnemyEscorts)
                if (Inertia.On)
                {
                    PlanInertia(e, enemies, plannedShips, planned, players, targets, t0, t1, log); // EnemyAIInertia.cs
                    planCount++;
                    continue;
                }
                Vector3 start = e.Position;
                Quaternion rot0 = e.Rotation;
                float range = Planning.Range(e);

                GalaxyEncounterShip target = null;
                float nearest = float.MaxValue;
                var near = new List<GalaxyEncounterShip>(targets);
                near.Sort((a, b) => (a.Position - start).sqrMagnitude.CompareTo((b.Position - start).sqrMagnitude));
                if (near.Count > 3) near.RemoveRange(3, near.Count - 3);
                foreach (var t in targets)
                {
                    float d = Vector3.Distance(t.Position, start);
                    if (d < nearest) { nearest = d; target = t; }
                }

                Vector3 bestPos = start;
                Quaternion bestRot = rot0;
                float bestScore = float.MinValue, bestBearing = 0f, preferred = 0f, bestTurn = 0f, bestPitch = 0f, bestRoll = 0f, bestSpeed = 0f;
                bool bestFromAbove = false;
                int band = 1;
                if (target != null)
                {
                    var weapons = WeaponPlanning.Weapons(e);
                    var table = Table(weapons);
                    preferred = PreferredDistance(weapons, out band);
                    var obstacles = Obstacles(e, enemies, plannedShips, planned, players);
                    Vector3 tp = target.Position;
                    Quaternion tr = target.Rotation;
                    ulong tg = target.EncounterShip.EncounterEntityGUID;
                    float[] shares = { 0f, 0.2f, 0.45f, 0.7f, 1f };
                    const int turnSteps = 7, pitchSteps = 5;
                    foreach (float share in shares)
                    {
                        float speed = share * range;
                        bool inPlace = speed < TacticalMotion.InPlaceDistance;
                        float lim = Planning.CourseLimit(e, speed);
                        for (int ti = 0; ti < turnSteps; ti++)
                        {
                            float turn = lim <= 0f ? 0f : -lim + 2f * lim * ti / (turnSteps - 1);
                            for (int pi = 0; pi < pitchSteps; pi++)
                            {
                                float pitch = lim <= 0f ? 0f : -lim + 2f * lim * pi / (pitchSteps - 1);
                                Vector3 pos;
                                Quaternion r0;
                                Planning.CourseEnd(start, rot0, turn, pitch, 0f, speed, out pos, out r0);
                                if (inPlace) pos = start;
                                GalaxyEncounterShip blocker;
                                if (!inPlace && !Spacing.IsClear(e, pos, obstacles, out blocker))
                                    continue; // envelopes: never end a move too close to another ship
                                float dist = Vector3.Distance(pos, tp);
                                float rangeErr = Mathf.Abs(dist - preferred) / Mathf.Max(1f, preferred);
                                float crowd = 0f;
                                foreach (var p in planned)
                                {
                                    float dd = Vector3.Distance(p, pos);
                                    if (dd < crowdingRadius.Value) crowd += (crowdingRadius.Value - dd) / crowdingRadius.Value;
                                }
                                int face = HitFace.Face(tg, tp, tr, pos);
                                bool topBottom = face == HitFace.Top || face == HitFace.Bottom;
                                for (int ri = 0; ri < 3; ri++)
                                {
                                    float roll = ri == 0 ? 0f : ri == 1 ? -lim : lim;
                                    if (ri > 0 && lim <= 0f) continue;
                                    Quaternion r = Mathf.Abs(roll) > 0.01f ? r0 * Quaternion.AngleAxis(-roll, Vector3.forward) : r0;
                                    float bearing = Bearing(table, pos, r, tp);
                                    float reach = bearing;
                                    for (int ni = 0; ni < near.Count && reach <= 0f; ni++)
                                        if (near[ni] != target) reach = Bearing(table, pos, r, near[ni].Position);
                                    float score = weightBearing.Value * bearing - weightRange.Value * rangeErr - weightCrowding.Value * crowd
                                                + (topBottom ? weightAttackAngle.Value * bearing : 0f)
                                                - (reach <= 0f ? weightNoReach.Value : 0f)
                                                - 0.02f * (Mathf.Abs(turn) + Mathf.Abs(pitch) + Mathf.Abs(roll)) / Mathf.Max(1f, lim); // tie-break: smaller manoeuvres
                                    if (score > bestScore)
                                    {
                                        bestScore = score; bestPos = pos; bestRot = r; bestBearing = bearing;
                                        bestTurn = turn; bestPitch = pitch; bestRoll = roll; bestSpeed = inPlace ? 0f : speed; bestFromAbove = topBottom;
                                    }
                                }
                            }
                        }
                    }
                    if (designateTargets.Value)
                        foreach (var w in weapons) WeaponTargeting.Designations[w.Guid] = target.EncounterShip.EncounterEntityGUID;
                }
                // a hidden ship opens fire once its target is inside its best band at the end of the move
                if (target != null && Stealth.IsHidden(e) && !Stealth.OpenFireOrdered(e))
                {
                    float rsc = WeaponTargeting.RangeScale;
                    float outer = (band == 0 ? WeaponTargeting.ShortMax : band == 1 ? WeaponTargeting.MediumMax : WeaponTargeting.LongMax) * rsc;
                    if (Vector3.Distance(bestPos, target.Position) <= outer) Stealth.SetOpenFire(e, true);
                }
                planned.Add(bestPos);
                plannedShips.Add(e);
                planCount++;
                var seg = TacticalMotion.AddCourseSegment(e.EncounterShip.EncounterEntityGUID, t0, t1, start, rot0, bestPos, bestRot);
                log.Append("  enemy ").Append(e.EncounterShip.ShipGUID).Append(' ').Append(Planning.SizeName(e))
                   .Append(seg.InPlace ? " holds" : " moves " + Vector3.Distance(start, bestPos).ToString("0"))
                   .Append(" target=").Append(target == null ? "none" : target.EncounterShip.ShipGUID.ToString())
                   .Append(" wants ").Append(Bands[band]).Append(" (").Append(preferred.ToString("0")).Append(")")
                   .Append(" endDist=").Append(target == null ? "-" : Vector3.Distance(bestPos, target.Position).ToString("0"))
                   .Append(" bearing=").Append((bestBearing * 100f).ToString("0")).Append('%')
                   .Append(" course turn ").Append(bestTurn.ToString("0")).Append(" pitch ").Append(bestPitch.ToString("0"))
                   .Append(" tilt ").Append(bestRoll.ToString("0")).Append(" speed ").Append(bestSpeed.ToString("0"))
                   .Append(" (").Append(BandNames[Planning.SpeedBand(e, bestSpeed)]).Append(')')
                   .Append(bestFromAbove ? " hits top/bottom" : "").Append(" height ").Append((bestPos.y - Planning.GridY).ToString("+0;-0;0")).AppendLine();
            }
            try { EnemySquadrons.PlanTurn(log); } // after the ships: squadrons follow where their carriers and targets go
            catch (System.Exception ex) { Plugin.Log.LogWarning("EnemySquadrons: " + ex); }
            log.Append("  enemy AI planned ").Append(planCount).Append(" ship(s) in ").Append(watch.Elapsed.TotalMilliseconds.ToString("0.0")).AppendLine(" ms");
        }
    }
}
