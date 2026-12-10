using System;
using System.Reflection;
using HarmonyLib;

namespace TacticalCombat
{
    /// <summary>
    /// The game's AI writes an info line, each with a stack trace, to the Diagnostics log
    /// (Documents\Endless Space 2\Temporary Files\Diagnostics*.html) for every diplomatic contract it considers on
    /// every decision: about 30 MB an hour, 85% of the file. Its Log() calls are skipped (no formatting, no stack
    /// trace); the AI's warnings and errors are still written.
    /// </summary>
    internal static class AiLogFilter
    {
        private static BepInEx.Configuration.ConfigEntry<bool> keep;

        internal static void Init(BepInEx.Configuration.ConfigFile config)
        {
            keep = config.Bind("Debug", "AiInfoLog", false,
                "Write the game AI's info lines to the game's Diagnostics log (Documents\\Endless Space 2\\Temporary Files). Off: only its warnings and errors (the info lines fill about 30 MB an hour).");
        }

        /// <summary>From AiModules once the AI assembly is loaded.</summary>
        internal static void Patch(Harmony harmony, Assembly ai)
        {
            try
            {
                var diag = ai.GetType("Amplitude.AI.Core.Modules.Diagnostics");
                if (diag == null) { Plugin.Log.LogWarning("AiLogFilter: AI Diagnostics type not found"); return; }
                var prefix = new HarmonyMethod(typeof(AiLogFilter), nameof(Skip));
                int n = 0;
                foreach (var m in diag.GetMethods(BindingFlags.Public | BindingFlags.Static | BindingFlags.DeclaredOnly))
                {
                    if (m.Name != "Log") continue;
                    harmony.Patch(m, prefix: prefix);
                    n++;
                }
                Plugin.Log.LogInfo("AiLogFilter: " + n + " AI info log call(s) " + (keep != null && keep.Value ? "kept ([Debug] AiInfoLog)" : "skipped"));
            }
            catch (Exception e) { Plugin.Log.LogWarning("AiLogFilter: not patched: " + e.Message); }
        }

        private static bool Skip()
        {
            return keep != null && keep.Value;
        }
    }
}
