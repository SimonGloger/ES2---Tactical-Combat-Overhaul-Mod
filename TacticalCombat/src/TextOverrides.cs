using System.Collections.Generic;
using Amplitude.Unity.Gui.Proxies;
using HarmonyLib;

namespace TacticalCombat
{
    /// <summary>
    /// Game texts the mod changes, at the point every GUI label localizes its key (GuiLocalizationProxy):
    ///  - the battle setup's "Watch" toggle reads "Manual": with it on, the player commands the battle.
    /// </summary>
    internal static class TextOverrides
    {
        private static readonly Dictionary<string, string> texts = new Dictionary<string, string>
        {
            { "%NotificationBattleSetupWatchToggleTitle", "Manual" },
            { "%ClassModuleAOETargetsFlotillaTitle", Blast.TagText },
            { "%PanelFeatureModuleEffectsShieldReloadPerPhaseTitle", ShieldRecharge.ShipText },
            { "%PanelFeatureModuleEffectsFlotillaShieldReloadPerPhaseTitle", ShieldRecharge.FlotillaText },
            // the vanilla ambush line: the effect of Cloaked Ambush / Ambusher, and the battle tooltip of every ship drawn cloaked
            { "%ModuleInvisibilityAmbushTitle", "Cloaked: can't be seen or targeted until an enemy ship comes within detection range (further with an Anti-Cloak) or it opens fire. Vanilla cloaking modules work only on the galaxy map" },
            { "%NotificationBattleSetupWatchToggleDescription", "Select to command the battle yourself (deployment and planning every battle turn). If not, the result will be immediate." },
        };

        [HarmonyPatch(typeof(GuiLocalizationProxy), nameof(GuiLocalizationProxy.LocalizeString), new[] { typeof(string), typeof(object) })]
        private static class Plain
        {
            private static void Postfix(string key, ref string __result)
            {
                string t;
                if (key != null && texts.TryGetValue(key, out t)) __result = t;
            }
        }

        [HarmonyPatch(typeof(GuiLocalizationProxy), nameof(GuiLocalizationProxy.LocalizeString), new[] { typeof(string), typeof(string), typeof(object) },
            new[] { ArgumentType.Normal, ArgumentType.Out, ArgumentType.Normal })]
        private static class Out
        {
            private static void Postfix(string key, ref string text)
            {
                string t;
                if (key != null && texts.TryGetValue(key, out t)) text = t;
            }
        }
    }
}
