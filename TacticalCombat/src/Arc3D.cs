using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace TacticalCombat
{
    /// <summary>
    /// Firing arcs in 3D. A weapon can shoot a target only if the line to it lies inside the slot's side-to-side arc
    /// (the game's own lines of sight, measured in the ship's plane) and within the up/down limit (±30°, ±35° for
    /// slots unlocked with a strategic resource), both in the ship's own frame, so a pitched or tilted ship carries
    /// its arcs with it. Range bands use the real 3D distance.
    ///
    /// Server: the game's two shot tests (GetBestTarget over all targets, CanAttackTargetsHolderAtTime) flatten the
    /// line to the target first; a transpiler keeps its height during tactical battles, and the slot's line-of-sight
    /// test is replaced by the 3D one while those run. Flak (360° bubble) has no up/down limit.
    /// Client: the planner's predictions, the enemy AI and the drawn firing zones use the same test.
    /// </summary>
    internal static class Arc3D
    {
        private static ConfigEntry<float> verticalHalf, strategicBonus;
        internal static readonly HashSet<ulong> FillWeapons = new HashSet<ulong>();
        private static readonly Dictionary<SlotDefinition, bool> strategic = new Dictionary<SlotDefinition, bool>();
        private static int searchDepth;

        internal static void Init(ConfigFile config)
        {
            verticalHalf = config.Bind("Weapons3D", "VerticalHalfAngle", 30f, "Up and down limit of every weapon mount (degrees each way from the ship's plane).");
            strategicBonus = config.Bind("Weapons3D", "StrategicSlotBonus", 5f, "Extra up/down limit for slots unlocked with a strategic resource.");
        }

        internal static bool IsStrategic(SlotDefinition slot)
        {
            if (slot == null) return false;
            bool v;
            if (strategic.TryGetValue(slot, out v)) return v;
            v = false;
            try
            {
                var costs = slot.Costs;
                if (costs != null)
                    foreach (var c in costs)
                        if (c != null && c.ResourceName != null && c.ResourceName.ToString().StartsWith("Strategic")) { v = true; break; }
            }
            catch { }
            strategic[slot] = v;
            return v;
        }

        /// <summary>Up/down half angle of a slot in degrees.</summary>
        internal static float VerticalLimit(SlotDefinition slot)
        {
            return Mathf.Clamp(verticalHalf.Value + (IsStrategic(slot) ? strategicBonus.Value : 0f), 0f, 90f);
        }

        /// <summary>Side-to-side half angle (degrees) of one line of sight of a weapon.</summary>
        internal static float HalfAngle(WeaponModuleDefinition def, SlotDefinition.LineOfSight los)
        {
            return def != null && def.OverridesLineOfSight
                ? Mathf.Acos(Mathf.Clamp(def.LineOfSightOverridenCosHalfAngle, -1f, 1f)) * Mathf.Rad2Deg
                : los.Angle * 0.5f;
        }

        private static bool IsBubble(float cosHalf) { return cosHalf <= -0.999f; }

        /// <summary>True if the world direction 'dir' from a ship oriented 'rot' lies inside this line of sight.</summary>
        internal static bool Covers(Quaternion rot, Vector3 losDir, float cosHalf, float vLimit, Vector3 dir)
        {
            if (dir.sqrMagnitude < 1e-6f) return false;
            if (IsBubble(cosHalf)) return true;
            Vector3 local = Quaternion.Inverse(rot) * dir.normalized;
            Vector3 flat = new Vector3(local.x, 0f, local.z);
            float fm = flat.magnitude;
            float elev = Mathf.Atan2(local.y, fm) * Mathf.Rad2Deg;
            if (Mathf.Abs(elev) > vLimit + 1e-3f) return false;
            if (fm < 1e-4f) return true; // straight up or down within the limit (only with a 90° limit)
            Vector3 l = new Vector3(losDir.x, 0f, losDir.z);
            if (l.sqrMagnitude < 1e-6f) return false;
            return Vector3.Dot(l.normalized, flat / fm) >= cosHalf;
        }

        /// <summary>Line-of-sight index of this weapon toward a world direction (-1: not in any arc).</summary>
        internal static int Index(SlotDefinition slot, WeaponModuleDefinition def, Quaternion rot, Vector3 dir)
        {
            if (slot == null || slot.LinesOfSight == null) return -1;
            float v = VerticalLimit(slot);
            foreach (var los in slot.LinesOfSight)
            {
                float cosHalf = def != null && def.OverridesLineOfSight ? def.LineOfSightOverridenCosHalfAngle : los.CosHalfAngle;
                if (Covers(rot, los.Direction, cosHalf, v, dir)) return los.Index;
            }
            return -1;
        }

        internal static bool InArc(WeaponPlanning.WeaponInfo w, Quaternion rot, Vector3 dir)
        {
            return Index(w.Slot, w.Definition, rot, dir) >= 0;
        }

        // ------------------------------------------------------------------ server patches

        private static bool Tactical { get { return TurnGate.Enabled && searchDepth > 0; } }

        /// <summary>Replaces 'vector.Set(x, 0, z)' in the shot tests: keeps the height in tactical battles.</summary>
        public static void FlattenUnlessTactical(ref Vector3 v, float x, float y, float z)
        {
            if (TurnGate.Enabled) return;
            v.Set(x, y, z);
        }

        private static IEnumerable<CodeInstruction> KeepHeight(IEnumerable<CodeInstruction> instructions)
        {
            var set = AccessTools.Method(typeof(Vector3), nameof(Vector3.Set), new[] { typeof(float), typeof(float), typeof(float) });
            var repl = AccessTools.Method(typeof(Arc3D), nameof(FlattenUnlessTactical));
            int n = 0;
            foreach (var ins in instructions)
            {
                if ((ins.opcode == OpCodes.Call || ins.opcode == OpCodes.Callvirt) && ins.operand as MethodInfo == set)
                {
                    n++;
                    yield return new CodeInstruction(OpCodes.Call, repl) { labels = ins.labels, blocks = ins.blocks };
                }
                else yield return ins;
            }
            if (n != 1) Plugin.Log.LogWarning("Arc3D: expected one Vector3.Set in a shot test, replaced " + n);
        }

        [HarmonyPatch]
        private static class BestTargetHeight
        {
            private static MethodBase TargetMethod()
            {
                foreach (var m in typeof(BattleSimulationModule_Weapon).GetMethods(BindingFlags.Instance | BindingFlags.NonPublic))
                {
                    if (m.Name != "GetBestTarget") continue;
                    var ps = m.GetParameters();
                    if (ps.Length > 0 && ps[0].ParameterType == typeof(System.Collections.ObjectModel.ReadOnlyCollection<IBattleSimulationTarget>)) return m;
                }
                Plugin.Log.LogError("Arc3D: GetBestTarget(ReadOnlyCollection, ...) not found");
                return null;
            }
            private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> i) { return KeepHeight(i); }
            private static void Prefix() { searchDepth++; }
            private static void Finalizer() { if (searchDepth > 0) searchDepth--; }
        }

        [HarmonyPatch(typeof(BattleSimulationModule_Weapon), "CanAttackTargetsHolderAtTime")]
        private static class HolderHeight
        {
            private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> i) { return KeepHeight(i); }
            private static void Prefix() { searchDepth++; }
            private static void Finalizer() { if (searchDepth > 0) searchDepth--; }
        }

        private static int loggedRejects;

        [HarmonyPatch(typeof(SlotDefinition), nameof(SlotDefinition.GetAppropriateLineOfSightIndex), new[] { typeof(Quaternion), typeof(Vector3) })]
        private static class LineOfSight3D
        {
            private static bool Prefix(SlotDefinition __instance, Quaternion currentRotation, Vector3 directionToTest, ref int __result)
            {
                if (!Tactical) return true;
                __result = Index(__instance, null, currentRotation, directionToTest);
                Trace(__instance, currentRotation, directionToTest, __result);
                return false;
            }
        }

        [HarmonyPatch(typeof(SlotDefinition), nameof(SlotDefinition.GetAppropriateLineOfSightIndex), new[] { typeof(Quaternion), typeof(Vector3), typeof(float) })]
        private static class LineOfSight3DForced
        {
            private static bool Prefix(SlotDefinition __instance, Quaternion currentRotation, Vector3 directionToTest, float forcedCosHalfAngle, ref int __result)
            {
                if (!Tactical) return true;
                __result = -1;
                if (__instance.LinesOfSight == null) return false;
                float v = VerticalLimit(__instance);
                foreach (var los in __instance.LinesOfSight)
                    if (Covers(currentRotation, los.Direction, forcedCosHalfAngle, v, directionToTest)) { __result = los.Index; break; }
                return false;
            }
        }

        /// <summary>Logs the first few shots refused only by the up/down limit (the side-to-side arc would allow them).</summary>
        private static void Trace(SlotDefinition slot, Quaternion rot, Vector3 dir, int result)
        {
            if (result >= 0 || loggedRejects >= 20 || slot.LinesOfSight == null || dir.sqrMagnitude < 1e-6f) return;
            Vector3 local = Quaternion.Inverse(rot) * dir.normalized;
            float elev = Mathf.Atan2(local.y, new Vector2(local.x, local.z).magnitude) * Mathf.Rad2Deg;
            foreach (var los in slot.LinesOfSight)
                if (Covers(rot, los.Direction, los.CosHalfAngle, 90f, dir))
                {
                    loggedRejects++;
                    Plugin.Log.LogInfo(Phase0Logging.Stamp() + " ARC3D shot refused: target " + elev.ToString("0") + "° off the ship's plane, slot limit ±" + VerticalLimit(slot).ToString("0") + "°");
                    return;
                }
        }

        // ------------------------------------------------------------------ drawing

        private const int Steps = 16;

        private static Vector3 Ray(Quaternion rot, float yaw, float elev)
        {
            return rot * (Quaternion.Euler(-elev, yaw, 0f) * Vector3.forward);
        }

        private static float Yaw(Vector3 losDir) { return Mathf.Atan2(losDir.x, losDir.z) * Mathf.Rad2Deg; }

        /// <summary>
        /// Outline of one firing zone: the side-to-side arc at the up and down limit, its two side edges, the arc in
        /// the ship's plane, and the given band radii in the plane (GL.LINES).
        /// </summary>
        internal static void DrawZone(Vector3 pos, Quaternion rot, Vector3 losDir, float half, float vLimit, float range, float[] bands, Color c)
        {
            if (range <= 0.01f) return;
            bool bubble = half >= 179.5f;
            float yaw0 = Yaw(losDir);
            Color faint = new Color(c.r, c.g, c.b, c.a * 0.6f);
            int segs = Mathf.Max(4, Mathf.CeilToInt(Steps * half / 45f));
            for (int k = -1; k <= 1; k++)
            {
                float e = k * vLimit;
                Vector3 prev = pos + Ray(rot, yaw0 - half, e) * range;
                for (int i = 1; i <= segs; i++)
                {
                    Vector3 p = pos + Ray(rot, yaw0 - half + 2f * half * i / segs, e) * range;
                    Planning.DrawLine(prev, p, k == 0 ? c : faint);
                    prev = p;
                }
            }
            if (!bubble)
                for (int k = -1; k <= 1; k += 2)
                {
                    float side = k * half;
                    Vector3 prev = pos + Ray(rot, yaw0 + side, -vLimit) * range;
                    for (int i = 1; i <= 6; i++)
                    {
                        Vector3 p = pos + Ray(rot, yaw0 + side, -vLimit + 2f * vLimit * i / 6) * range;
                        Planning.DrawLine(prev, p, faint);
                        prev = p;
                    }
                    Planning.DrawLine(pos, pos + Ray(rot, yaw0 + side, 0f) * range, c);
                    Planning.DrawLine(pos, pos + Ray(rot, yaw0 + side, vLimit) * range, faint);
                    Planning.DrawLine(pos, pos + Ray(rot, yaw0 + side, -vLimit) * range, faint);
                }
            if (bands != null)
                foreach (float br in bands)
                {
                    if (br <= 0.01f || br >= range) continue;
                    Vector3 prev = pos + Ray(rot, yaw0 - half, 0f) * br;
                    for (int i = 1; i <= segs; i++)
                    {
                        Vector3 p = pos + Ray(rot, yaw0 - half + 2f * half * i / segs, 0f) * br;
                        Planning.DrawLine(prev, p, c);
                        prev = p;
                    }
                }
        }

        /// <summary>The firing zone as a solid volume at 15 %: outer surface, top, bottom and sides (GL.QUADS).</summary>
        internal static void FillZone(Vector3 pos, Quaternion rot, Vector3 losDir, float half, float vLimit, float range, Color c)
        {
            if (range <= 0.01f) return;
            bool bubble = half >= 179.5f;
            float yaw0 = Yaw(losDir);
            GL.Color(new Color(c.r, c.g, c.b, 0.15f));
            int segs = Mathf.Max(4, Mathf.CeilToInt(Steps * half / 45f));
            const int rows = 6;
            for (int i = 0; i < segs; i++)
            {
                float y0 = yaw0 - half + 2f * half * i / segs, y1 = yaw0 - half + 2f * half * (i + 1) / segs;
                for (int j = 0; j < rows; j++)
                {
                    float e0 = -vLimit + 2f * vLimit * j / rows, e1 = -vLimit + 2f * vLimit * (j + 1) / rows;
                    GL.Vertex(pos + Ray(rot, y0, e0) * range); GL.Vertex(pos + Ray(rot, y1, e0) * range);
                    GL.Vertex(pos + Ray(rot, y1, e1) * range); GL.Vertex(pos + Ray(rot, y0, e1) * range);
                }
                // top and bottom: fans from the ship
                GL.Vertex(pos); GL.Vertex(pos); GL.Vertex(pos + Ray(rot, y1, vLimit) * range); GL.Vertex(pos + Ray(rot, y0, vLimit) * range);
                GL.Vertex(pos); GL.Vertex(pos); GL.Vertex(pos + Ray(rot, y0, -vLimit) * range); GL.Vertex(pos + Ray(rot, y1, -vLimit) * range);
            }
            if (!bubble)
                for (int k = -1; k <= 1; k += 2)
                    for (int j = 0; j < rows; j++)
                    {
                        float side = k * half;
                        float e0 = -vLimit + 2f * vLimit * j / rows, e1 = -vLimit + 2f * vLimit * (j + 1) / rows;
                        GL.Vertex(pos); GL.Vertex(pos);
                        GL.Vertex(pos + Ray(rot, yaw0 + side, e1) * range); GL.Vertex(pos + Ray(rot, yaw0 + side, e0) * range);
                    }
        }
    }
}
