using System.Collections.Generic;
using HarmonyLib;
using Amplitude.Unity.Graphics;
using UnityEngine;

namespace TacticalCombat
{
    /// <summary>
    /// Missile flights (visual only: the battle simulation, and with it every hit, its timing and the time flak has to
    /// intercept a salvo in flight, is untouched).
    ///  - Straighter: a missile (and a boarding torpedo) leaves its launcher along the launcher's own axis and then
    ///    steers onto its target on the GPU; that angle makes the arc. The launch direction is turned towards the
    ///    target (Straighten = share of the way).
    ///  - Fewer: every second missile a turret would show is not drawn (a launcher fired visibly twice per salvo). Not the Blast Effect Battery: one projectile per shot.
    ///  - Followers: each drawn missile (30 % smaller) has two visual copies trailing 5-10 behind it, like wingmen.
    ///  - Faster: each drawn missile leaves half its flight time later and flies twice as fast, so it still arrives
    ///    when the simulation's hit lands. The launch waits in a small queue that the turret's own clock releases.
    /// </summary>
    internal static class MissilePaths
    {
        private const float Straighten = 0.92f; // 0 = vanilla arc, 1 = launched straight at the target (0.9 -> 0.92: the angle left 20 % smaller)
        private const float SpeedFactor = 1f;    // drawn flight speed (1: real speed, so shot-down missiles burst where the flak meets them)
        private const int ShowEvery = 2;         // one drawn missile per this many

        private static readonly AccessTools.FieldRef<GalaxyModuleTurretThreeAxis, List<Transform>> muzzlesRef =
            AccessTools.FieldRefAccess<GalaxyModuleTurretThreeAxis, List<Transform>>("muzzleTransforms");
        private static readonly AccessTools.FieldRef<GalaxyModuleTurretThreeAxis, List<HxFxCollider>> collidersRef =
            AccessTools.FieldRefAccess<GalaxyModuleTurretThreeAxis, List<HxFxCollider>>("muzzleColliders");
        private static readonly System.Reflection.MethodInfo createParticle = AccessTools.Method(typeof(GalaxyModuleTurretThreeAxis), "CreateParticle");

        // set while the turret creates a missile particle
        private static bool active;
        private static Vector3 toTarget;
        private static Transform local; // the muzzle collider the particle is expressed in, if any

        // ---- the delayed launches
        private class Pending
        {
            public GalaxyModuleTurretThreeAxis Turret;
            public object[] Args; // CreateParticle's arguments; [1] flight time (already shortened), [3] evolve time
            public float Due;     // turret time of the (delayed) launch
        }

        private static readonly List<Pending> pending = new List<Pending>();
        private static readonly Dictionary<GalaxyModuleTurretThreeAxis, int> shotCounter = new Dictionary<GalaxyModuleTurretThreeAxis, int>();
        private static bool releasing; // a queued launch is being created: no second delay
        private static int queued, launched, late, dropped, failed, skipped, seenShots; // per battle, logged on Clear
        private const int LogShots = 8; // the first shots and launches of a battle are logged one by one

        /// <summary>One-projectile launchers (the Blast Effect Battery's MissileAOE): every shot is drawn, never thinned out.</summary>
        private static bool Single(GalaxyWeaponDefinition d) { return d != null && d.name != null && d.name.IndexOf("AOE", System.StringComparison.Ordinal) >= 0; }

        [HarmonyPatch(typeof(GalaxyModuleTurretThreeAxis), "CreateParticle")]
        private static class Shot
        {
            private static bool Prefix(GalaxyModuleTurretThreeAxis __instance, Vector3 shootPosition, float flyDuration, int muzzleIndex, float evolveTime,
                                       GalaxyWeaponDefinition galaxyWeaponDefinition, int hxFxColliderTargetIndex, float oneShootDuration,
                                       int turretShootOrderFlags, int salvoIndex, float healthProportionToGetDestroyed)
            {
                active = false;
                try
                {
                    if (galaxyWeaponDefinition == null || galaxyWeaponDefinition.WeaponType != GalaxyWeaponDefinition.WeaponTypeEnum.Missile) return true;
                    DumpMaterial(galaxyWeaponDefinition);
                    if (!releasing && createParticle != null)
                    {
                        if (seenShots++ < LogShots)
                            Plugin.Log.LogInfo(Phase0Logging.Stamp() + " MISSILE shot by turret " + __instance.name + " (" + galaxyWeaponDefinition.name + "), flight " + flyDuration.ToString("0.00") +
                                               " s, turret time " + __instance.CurrentTime().ToString("0.00") + ", evolve " + evolveTime.ToString("0.000"));
                        // fewer: only every second missile of this turret is drawn
                        int n;
                        shotCounter.TryGetValue(__instance, out n);
                        shotCounter[__instance] = n + 1;
                        if (n % ShowEvery != 0 && !Single(galaxyWeaponDefinition)) { skipped++; return false; }
                        // faster: launched later by half the flight, flown in the other half
                        if (SpeedFactor > 1f && flyDuration > 0.05f) // faster than real: launched late from a queue
                        {
                            float delay = flyDuration * (1f - 1f / SpeedFactor);
                            float shotTime = __instance.CurrentTime() + __instance.CurrentDeltaTime() - evolveTime;
                            if (pending.Count > 400) pending.RemoveAt(0);
                            queued++;
                            pending.Add(new Pending
                            {
                                Turret = __instance,
                                Due = shotTime + delay,
                                Args = new object[] { shootPosition, flyDuration - delay, muzzleIndex, 0f, galaxyWeaponDefinition, hxFxColliderTargetIndex,
                                                      oneShootDuration, turretShootOrderFlags, salvoIndex, healthProportionToGetDestroyed }
                            });
                            return false;
                        }
                    }
                    var muzzles = muzzlesRef(__instance);
                    if (muzzles == null || muzzleIndex < 0 || muzzleIndex >= muzzles.Count || muzzles[muzzleIndex] == null) return true;
                    Vector3 d = shootPosition - muzzles[muzzleIndex].position;
                    if (d.sqrMagnitude < 1e-4f) return true;
                    toTarget = d.normalized;
                    var cols = collidersRef(__instance);
                    local = cols != null && muzzleIndex < cols.Count && cols[muzzleIndex] != null ? cols[muzzleIndex].transform : null;
                    active = true;
                }
                catch { active = false; }
                return true;
            }

            private static void Finalizer() { active = false; }
        }

        /// <summary>After each turret's own update: launch its queued missiles that are due on its clock.</summary>
        [HarmonyPatch(typeof(GalaxyModuleTurretThreeAxis), nameof(GalaxyModuleTurretThreeAxis.LateUpdate))]
        private static class Release
        {
            private static void Postfix(GalaxyModuleTurretThreeAxis __instance)
            {
                if (pending.Count == 0) return;
                float now = 0f;
                bool timed = false;
                for (int i = 0; i < pending.Count; i++)
                {
                    var p = pending[i];
                    if (p.Turret != __instance) continue;
                    if (!timed)
                    {
                        try { now = __instance.CurrentTime() + __instance.CurrentDeltaTime(); } catch { return; }
                        timed = true;
                    }
                    float flight = (float)p.Args[1];
                    if (now < p.Due - 2f * flight - 1f) { pending.RemoveAt(i--); dropped++; continue; } // the replay went back in time
                    if (now < p.Due) continue;
                    pending.RemoveAt(i--);
                    if (now - p.Due >= flight) { late++; continue; } // already arrived (a long frame or a jump forward): nothing to show
                    p.Args[3] = now - p.Due;
                    releasing = true;
                    try
                    {
                        createParticle.Invoke(__instance, p.Args);
                        if (launched++ < LogShots)
                            Plugin.Log.LogInfo(Phase0Logging.Stamp() + " MISSILE launched (delayed) by turret " + __instance.name + " at turret time " + now.ToString("0.00") + ", flight " + flight.ToString("0.00") + " s");
                    }
                    catch (System.Exception e)
                    {
                        failed++;
                        if (failed <= 3) Plugin.Log.LogWarning("MissilePaths: delayed launch failed: " + (e.InnerException ?? e));
                    }
                    finally { releasing = false; }
                }
            }
        }

        [HarmonyPatch(typeof(HxFxSystemComponentShurikenNewParticle), nameof(HxFxSystemComponentShurikenNewParticle.AddParticle),
            new[] { typeof(HxShurikenNewParticle), typeof(float), typeof(HxFxEvolverDescriptor) })]
        private static class Emit
        {
            private static void Prefix(HxFxSystemComponentShurikenNewParticle __instance, ref HxShurikenNewParticle particle, float evolveTime, HxFxEvolverDescriptor evolver)
            {
                if (!active) return;
                active = false;
                bool isLocal = local != null && (particle.Flag & HxShurikenNewParticle.LocalParticleFlag) != 0;
                Vector3 target = toTarget;
                if (isLocal) target = local.worldToLocalMatrix.MultiplyVector(target).normalized;
                Vector3 dir = particle.Direction.normalized;
                if (dir.sqrMagnitude < 0.5f) return;
                Vector3 bent = Vector3.Slerp(dir, target, Straighten).normalized;
                Vector3 up = particle.Up - Vector3.Dot(particle.Up, bent) * bent;
                particle.Direction = bent;
                if (up.sqrMagnitude > 1e-4f) particle.Up = up.normalized;
                particle.SizeMultiplier *= SizeFactor;
                Followers(__instance, particle, evolveTime, evolver, isLocal);
            }
        }

        /// <summary>
        /// Like a squadron's wingmen: two purely visual missiles follow each drawn missile, FollowMin to FollowMax
        /// behind it (and a little to either side, so they do not overlap), on the same course. Visual only.
        /// </summary>
        private const float FollowMin = 5f, FollowMax = 10f, FollowSide = 1.2f; // side offset 20 % tighter (was 1.5)
        private const float SizeFactor = 0.7f; // missile effects drawn 30 % smaller

        private static void Followers(HxFxSystemComponentShurikenNewParticle adder, HxShurikenNewParticle p, float evolveTime, HxFxEvolverDescriptor evolver, bool isLocal)
        {
            if (adder == null) return;
            try
            {
                Vector3 fwd = isLocal ? local.localToWorldMatrix.MultiplyVector(p.Direction).normalized : p.Direction.normalized;
                Vector3 side = Vector3.Cross(fwd, Random.onUnitSphere);
                if (side.sqrMagnitude < 1e-4f) side = Vector3.Cross(fwd, Vector3.up);
                if (side.sqrMagnitude < 1e-4f) return;
                side.Normalize();
                for (int k = 0; k < 2; k++)
                {
                    // behind the parent, one to each side: the distance to it stays within FollowMin..FollowMax
                    float back = Random.Range(FollowMin, FollowMax - 1f);
                    Vector3 off = -fwd * back + (k == 0 ? side : -side) * FollowSide;
                    if (isLocal) off = local.worldToLocalMatrix.MultiplyVector(off);
                    var c = p;
                    c.Pos = p.Pos + off;
                    c.UniqueId = adder.GetNewParticleUniqueId();
                    adder.AddParticle(c, evolveTime, evolver); // 'active' is false: the prefix leaves the copy alone
                }
            }
            catch { }
        }

        internal static void Update() { }

        // ---- probe: what the GPU flight (the arc) is made of. Each missile material's settings, once per game session.
        private static readonly HashSet<string> dumped = new HashSet<string>();
        private static readonly System.Reflection.FieldInfo floatTablesField = AccessTools.Field(typeof(HxFxEvolverMaterial), "FloatTables");
        private static readonly System.Reflection.FieldInfo gradientTablesField = AccessTools.Field(typeof(HxFxEvolverMaterial), "GradientTables");

        private static void DumpMaterial(GalaxyWeaponDefinition w)
        {
            var m = w.ProjectileMaterial;
            if (m == null || !dumped.Add(m.name)) return;
            try
            {
                var log = new System.Text.StringBuilder();
                log.Append("MISSILEFX material ").Append(m.name).Append(" of ").Append(w.name)
                   .Append(", evolver ").Append(m.Evolver != null ? m.Evolver.name : "none")
                   .Append(", speed ").Append(w.ProjectileSpeed.ToString("0.##"));
                if (m.Floats != null) foreach (var f in m.Floats) if (f != null) log.Append("\n  float ").Append(f.Name).Append(' ').Append(f.Value.ToString("0.####"));
                if (m.Vectors != null) foreach (var v in m.Vectors) if (v != null) log.Append("\n  vector ").Append(v.Name).Append(' ').Append(v.Value.ToString("F3"));
                if (m.Colors != null) foreach (var c in m.Colors) if (c != null) log.Append("\n  colour ").Append(c.Name).Append(' ').Append(c.Value.ToString("F2"));
                var ft = floatTablesField != null ? floatTablesField.GetValue(m) as HxFxEvolverMaterial.SavedPropertyFloatTable[] : null;
                if (ft != null)
                    foreach (var t in ft)
                    {
                        if (t == null) continue;
                        log.Append("\n  table ").Append(t.Name).Append(" type ").Append(t.TableType).Append(' ').Append(t.Value.ToString("0.####"))
                           .Append(" / ").Append(t.OtherValue.ToString("0.####")).Append(" time x").Append(t.TimeModifier.ToString("0.##"));
                        if (t.Curve != null && t.Curve.keys != null)
                        {
                            log.Append(" curve");
                            foreach (var k in t.Curve.keys) log.Append(' ').Append(k.time.ToString("0.##")).Append(':').Append(k.value.ToString("0.###"));
                        }
                    }
                var gt = gradientTablesField != null ? gradientTablesField.GetValue(m) as System.Array : null;
                if (gt != null) log.Append("\n  ").Append(gt.Length).Append(" gradient table(s)");
                Plugin.Log.LogInfo(log.ToString());
                Calm(m);
            }
            catch (System.Exception e) { Plugin.Log.LogWarning("MissilePaths: material dump: " + e.Message); }
        }

        /// <summary>
        /// The GPU guidance of the basic missile (01_MissileCommon), which flies a calm arc. The strategic missiles carry
        /// other values (03_MissileStrategic: 5, 0.1, 0.3, 0.1) that make wide, wobbling paths, so every missile
        /// material is given these. Visual only: hits and their timing come from the simulation.
        /// </summary>
        private static readonly Vector4 CalmGuidance = new Vector4(1f, 0.1f, 0.2f, 1f);

        private const float StrategicOpacity = 0.7f; // strategic missiles drawn 30 % dimmer in flight

        private static void Calm(HxFxEvolverMaterial m)
        {
            if (m.name.Contains("Strat"))
            {
                var ft = floatTablesField != null ? floatTablesField.GetValue(m) as HxFxEvolverMaterial.SavedPropertyFloatTable[] : null;
                if (ft != null)
                    foreach (var t in ft)
                    {
                        if (t == null || t.Name != "Opacity") continue;
                        t.Value *= StrategicOpacity;
                        t.OtherValue *= StrategicOpacity;
                        if (t.Curve != null && t.Curve.keys != null && t.Curve.keys.Length > 0)
                        {
                            var keys = t.Curve.keys;
                            for (int i = 0; i < keys.Length; i++) keys[i].value *= StrategicOpacity;
                            t.Curve.keys = keys;
                        }
                        Plugin.Log.LogInfo("MISSILEFX " + m.name + ": opacity x" + StrategicOpacity.ToString("0.##") + " -> " + t.Value.ToString("0.###"));
                    }
                m.Refresh();
            }
            if (m.Vectors == null) return;
            foreach (var v in m.Vectors)
            {
                if (v == null || v.Name != "GuidanceSettings" || v.Value == CalmGuidance) continue;
                Plugin.Log.LogInfo("MISSILEFX " + m.name + ": GuidanceSettings " + v.Value.ToString("F3") + " -> " + CalmGuidance.ToString("F3"));
                v.Value = CalmGuidance;
                m.Refresh();
                return;
            }
        }

        internal static void Clear()
        {
            if (queued + skipped > 0)
                Plugin.Log.LogInfo("MissilePaths: last battle " + queued + " missile(s) delayed, " + launched + " shown, " + late + " too late, " + dropped + " dropped (time went back), " +
                                   failed + " failed, " + skipped + " not drawn (every second), " + pending.Count + " still queued");
            queued = launched = late = dropped = failed = skipped = seenShots = 0;
            pending.Clear();
            shotCounter.Clear();
        }
    }
}
