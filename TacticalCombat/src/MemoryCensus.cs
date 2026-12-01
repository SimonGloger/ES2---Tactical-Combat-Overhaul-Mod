using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using System.Text;
using UnityEngine;

namespace TacticalCombat
{
    /// <summary>
    /// Every 10 minutes: what is alive, to tell a growing heap caused by the mod from one caused by the game.
    ///  - the managed heap (no forced collection);
    ///  - Unity objects by type (all loaded ones, including hidden and inactive: GameObject, Texture2D, RenderTexture,
    ///    Mesh, Material, AgeTransform);
    ///  - the 10 largest static collections of the mod (every static List / Dictionary / HashSet, found by reflection).
    /// Log line: "CENSUS". The Unity counts take a moment, so the census runs rarely and never in battle.
    /// </summary>
    internal static class MemoryCensus
    {
        private const float Interval = 600f;
        private static float next = 120f;
        private static List<FieldInfo> fields;

        internal static void Update()
        {
            if (Time.realtimeSinceStartup < next) return;
            next = Time.realtimeSinceStartup + Interval;
            if (ClientReplay.Active != null) { next = Time.realtimeSinceStartup + 60f; return; } // not during a battle
            try { Log(); }
            catch (System.Exception e) { Plugin.Log.LogWarning("MemoryCensus: " + e.Message); }
        }

        private static void Log()
        {
            var sb = new StringBuilder();
            sb.Append(Phase0Logging.Stamp()).Append(" CENSUS heap ").Append((System.GC.GetTotalMemory(false) / (1024 * 1024)).ToString()).Append(" MB");
            sb.Append(" | objects: GameObject ").Append(Resources.FindObjectsOfTypeAll<GameObject>().Length)
              .Append(", Texture2D ").Append(Resources.FindObjectsOfTypeAll<Texture2D>().Length)
              .Append(", RenderTexture ").Append(Resources.FindObjectsOfTypeAll<RenderTexture>().Length)
              .Append(", Mesh ").Append(Resources.FindObjectsOfTypeAll<Mesh>().Length)
              .Append(", Material ").Append(Resources.FindObjectsOfTypeAll<Material>().Length)
              .Append(", AgeTransform ").Append(Resources.FindObjectsOfTypeAll<AgeTransform>().Length);
            if (fields == null)
            {
                fields = new List<FieldInfo>();
                foreach (var t in typeof(MemoryCensus).Assembly.GetTypes())
                    foreach (var f in t.GetFields(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic))
                        if (typeof(ICollection).IsAssignableFrom(f.FieldType) && !f.FieldType.IsArray) fields.Add(f);
            }
            var sizes = new List<KeyValuePair<string, int>>();
            foreach (var f in fields)
            {
                ICollection c = null;
                try { c = f.GetValue(null) as ICollection; } catch { }
                if (c != null && c.Count > 0) sizes.Add(new KeyValuePair<string, int>(f.DeclaringType.Name + "." + f.Name, c.Count));
            }
            sizes.Sort((a, b) => b.Value.CompareTo(a.Value));
            sb.Append(" | largest mod collections:");
            for (int i = 0; i < sizes.Count && i < 10; i++) sb.Append(' ').Append(sizes[i].Key).Append('=').Append(sizes[i].Value);
            Plugin.Log.LogInfo(sb.ToString());
        }
    }
}
