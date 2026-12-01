using System.Collections.Generic;
using System.Reflection;
using System.Text;
using Amplitude.Unity.Graphics;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace TacticalCombat
{
    /// <summary>
    /// The ships' hexagon shield bubble is drawn by the game's GPU effect system from the effect materials of the
    /// ship's HxFxShieldData (impacts, boost, collapse). Each of those materials is dimmed once, when a shield module
    /// loads: its colours and gradients (rgb) and its intensity-like floats are scaled by [Visuals] ShieldVisualScale.
    /// Visual only. Every material's properties are logged once ("SHIELDFX") so the right value can be singled out.
    /// </summary>
    internal static class ShieldFx
    {
        private static ConfigEntry<float> scale;
        private static readonly HashSet<int> done = new HashSet<int>();
        private static readonly string[] floatWords = { "intens", "opacity", "alpha", "bright", "emiss", "glow", "power" };

        internal static void Init(ConfigFile config)
        {
            scale = config.Bind("Visuals", "ShieldVisualScale", 0.5f, "Brightness of the ships' shield bubble effects (1 = as the game draws them).");
        }

        private static readonly FieldInfo[] shieldMaterialFields = MaterialFields();
        private static readonly FieldInfo gradientTablesField = AccessTools.Field(typeof(HxFxEvolverMaterial), "GradientTables");

        private static FieldInfo[] MaterialFields()
        {
            var list = new List<FieldInfo>();
            foreach (var f in typeof(HxFxShieldData).GetFields(BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public))
                if (f.FieldType == typeof(HxFxEvolverMaterial)) list.Add(f);
            return list.ToArray();
        }

        [HarmonyPatch]
        private static class OnLoad
        {
            private static MethodBase TargetMethod() { return AccessTools.Method(typeof(GalaxyModuleShield), "Load", new System.Type[0]); }

            private static void Postfix(GalaxyModuleShield __instance)
            {
                try
                {
                    Dim(Traverse.Create(__instance).Field("defaultShieldData").GetValue<HxFxShieldData>());
                    Dim(Traverse.Create(__instance).Field("shieldData").GetValue<HxFxShieldData>());
                }
                catch (System.Exception e) { Plugin.Log.LogWarning("ShieldFx: " + e.Message); }
            }
        }

        [HarmonyPatch(typeof(GalaxyModuleShield), nameof(GalaxyModuleShield.SetDefaultShieldData))]
        private static class OnSetDefault
        {
            private static void Postfix(HxFxShieldData shieldData)
            {
                try { Dim(shieldData); } catch (System.Exception e) { Plugin.Log.LogWarning("ShieldFx: " + e.Message); }
            }
        }

        private static void Dim(HxFxShieldData data)
        {
            if (data == null || scale == null) return;
            float k = Mathf.Clamp(scale.Value, 0f, 2f);
            foreach (var f in shieldMaterialFields)
            {
                var m = f.GetValue(data) as HxFxEvolverMaterial;
                if (m == null || !done.Add(m.GetInstanceID())) continue;
                var log = new StringBuilder();
                log.Append("SHIELDFX ").Append(data.name).Append('.').Append(f.Name).Append(" = ").Append(m.name).Append(" (x").Append(k.ToString("0.##")).Append(')');
                if (m.Colors != null)
                    foreach (var c in m.Colors)
                    {
                        if (c == null) continue;
                        log.Append("\n  colour ").Append(c.Name).Append(' ').Append(c.Value.ToString("F2"));
                        if (k != 1f) c.Value = Rgb(c.Value, k);
                    }
                if (m.Floats != null)
                    foreach (var fl in m.Floats)
                    {
                        if (fl == null) continue;
                        bool hit = Matches(fl.Name);
                        log.Append("\n  float ").Append(fl.Name).Append(' ').Append(fl.Value.ToString("0.###")).Append(hit ? " (scaled)" : "");
                        if (hit && k != 1f) fl.Value *= k;
                    }
                var tables = gradientTablesField != null ? gradientTablesField.GetValue(m) as HxFxEvolverMaterial.SavedPropertyGradientTable[] : null;
                if (tables != null)
                    foreach (var g in tables)
                    {
                        if (g == null) continue;
                        log.Append("\n  gradient ").Append(g.Name).Append(" type ").Append(g.TableType).Append(' ').Append(g.Value.ToString("F2"));
                        if (k == 1f) continue;
                        g.Value = Rgb(g.Value, k);
                        g.OtherValue = Rgb(g.OtherValue, k);
                        g.Gradient = Scaled(g.Gradient, k);
                        g.OtherGradient = Scaled(g.OtherGradient, k);
                    }
                m.Refresh();
                Plugin.Log.LogInfo(log.ToString());
            }
        }

        private static bool Matches(string name)
        {
            if (string.IsNullOrEmpty(name)) return false;
            string n = name.ToLowerInvariant();
            foreach (var w in floatWords) if (n.Contains(w)) return true;
            return false;
        }

        private static Color Rgb(Color c, float k) { return new Color(c.r * k, c.g * k, c.b * k, c.a); }

        private static Gradient Scaled(Gradient g, float k)
        {
            if (g == null) return null;
            var keys = g.colorKeys;
            for (int i = 0; i < keys.Length; i++) keys[i].color = Rgb(keys[i].color, k);
            var n = new Gradient();
            n.SetKeys(keys, g.alphaKeys);
            n.mode = g.mode;
            return n;
        }
    }
}
