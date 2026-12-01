using System.Diagnostics;
using UnityEngine;

namespace TacticalCombat
{
    /// <summary>
    /// Logs frames that take noticeably long ("HITCH"), with how much of that time the mod's own code took, whether a
    /// garbage collection ran and where the player was. Every 30 s of a battle it also logs how much memory the mod's
    /// code allocated per second ("ALLOC", by section) next to the whole game's: allocations are what makes the
    /// (stop-the-world, whole-heap) garbage collector run, and with a large heap each run is a visible hitch.
    /// </summary>
    internal static class HitchMonitor
    {
        internal const int Update = 0, Gui = 1, Draw = 2;
        private static readonly string[] SectionNames = { "Update", "OnGUI", "drawing" };

        private const float Threshold = 0.12f; // seconds
        private static readonly Stopwatch watch = new Stopwatch();
        private static double modMsThisFrame, modMsLastFrame;
        private static int lastFrame = -1, lastGc;
        private static float lastLog;

        private static long sectionStart;
        private static readonly long[] allocated = new long[3];
        private static long heapAtReport = -1;
        private static int gcAtReport;
        private static float reportStart;

        /// <summary>Call at the very start of Plugin.Update (once per frame).</summary>
        internal static void Frame()
        {
            int frame = Time.frameCount;
            if (frame == lastFrame) return;
            lastFrame = frame;
            modMsLastFrame = modMsThisFrame;
            modMsThisFrame = 0.0;
            int gc = System.GC.CollectionCount(0);
            int gcs = gc - lastGc;
            lastGc = gc;
            Report();
            float dt = Time.unscaledDeltaTime;
            if (dt < Threshold || Time.realtimeSinceStartup - lastLog < 1f) return;
            lastLog = Time.realtimeSinceStartup;
            bool designer = HullRules.CurrentDesigner != null && HullRules.CurrentDesigner.Shown;
            Plugin.Log.LogInfo(Phase0Logging.Stamp() + " HITCH frame " + (dt * 1000f).ToString("0") + " ms, mod code " + modMsLastFrame.ToString("0.0") +
                               " ms, GC runs " + gcs + ", heap " + (System.GC.GetTotalMemory(false) / (1024 * 1024)) + " MB" +
                               (designer ? ", ship designer open" : "") + (ClientReplay.Active != null ? ", battle" : "") +
                               (Planning.IsActive ? " (planning)" : ""));
        }

        private static void Report()
        {
            float now = Time.realtimeSinceStartup;
            if (heapAtReport < 0) { Restart(now); return; }
            float span = now - reportStart;
            if (span < 30f) return;
            bool designer = HullRules.CurrentDesigner != null && HullRules.CurrentDesigner.Shown;
            if (ClientReplay.Active != null || designer)
            {
                // the whole game's allocation rate is only measurable between collections; skip it across one
                long heap = System.GC.GetTotalMemory(false);
                bool gcRan = System.GC.CollectionCount(0) != gcAtReport;
                long mod = allocated[0] + allocated[1] + allocated[2];
                var sb = new System.Text.StringBuilder();
                sb.Append(Phase0Logging.Stamp()).Append(" ALLOC mod ").Append((mod / 1024f / span).ToString("0")).Append(" KB/s (");
                for (int i = 0; i < 3; i++) sb.Append(i > 0 ? ", " : "").Append(SectionNames[i]).Append(' ').Append((allocated[i] / 1024f / span).ToString("0"));
                sb.Append(")");
                if (named.Count > 0)
                {
                    var parts = new System.Collections.Generic.List<System.Collections.Generic.KeyValuePair<string, long>>(named);
                    parts.Sort((a, b) => b.Value.CompareTo(a.Value));
                    sb.Append(" [parts:");
                    foreach (var kv in parts) sb.Append(' ').Append(kv.Key).Append(' ').Append((kv.Value / 1024f / span).ToString("0"));
                    sb.Append(']');
                }
                sb.Append(gcRan ? ", game: a GC ran" : ", game " + ((heap - heapAtReport) / 1024f / span).ToString("0") + " KB/s");
                sb.Append(designer ? " (ship designer)" : Planning.IsActive ? " (planning)" : " (replay)");
                Plugin.Log.LogInfo(sb.ToString());
            }
            Restart(now);
        }

        private static void Restart(float now)
        {
            heapAtReport = System.GC.GetTotalMemory(false);
            gcAtReport = System.GC.CollectionCount(0);
            reportStart = now;
            for (int i = 0; i < 3; i++) allocated[i] = 0;
            named.Clear();
        }

        private static readonly System.Collections.Generic.Dictionary<string, long> named = new System.Collections.Generic.Dictionary<string, long>();

        internal static long Mem() { return System.GC.GetTotalMemory(false); }

        /// <summary>Adds the memory allocated since 'mark' to a named part, and moves 'mark' on.</summary>
        internal static void Add(string part, ref long mark)
        {
            long now = System.GC.GetTotalMemory(false);
            long d = now - mark;
            mark = now;
            if (d <= 0) return;
            long cur;
            named.TryGetValue(part, out cur);
            named[part] = cur + d;
        }

        internal static void Begin()
        {
            watch.Reset();
            watch.Start();
            sectionStart = System.GC.GetTotalMemory(false);
        }

        internal static void End(int section)
        {
            watch.Stop();
            modMsThisFrame += watch.Elapsed.TotalMilliseconds;
            long d = System.GC.GetTotalMemory(false) - sectionStart;
            if (d > 0) allocated[section] += d; // negative: a collection ran inside
        }
    }
}
