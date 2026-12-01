using HarmonyLib;

namespace TacticalCombat
{
    /// <summary>
    /// When the Military screen closes as a battle starts, the ship designer clears its 3D preview. If the preview
    /// renderer is not loaded (the battle unloaded it), clearing it loads it again first, while the battle's own
    /// renderer is up. Its camera hook is then registered twice ("An element with the same key already exists"),
    /// which breaks the battle's camera effects: the map background details and the tactical (scan) view.
    /// An unloaded preview has nothing to clear, so the mod skips that call.
    /// </summary>
    internal static class PreviewGuard
    {
        private static readonly System.Reflection.FieldInfo rendererField = AccessTools.Field(typeof(ShipDesignBasePanel), "shipDesignRendererService");
        private static readonly System.Reflection.FieldInfo loadedField = AccessTools.Field(typeof(ShipDesignRenderer), "loaded");

        [HarmonyPatch(typeof(ShipDesignBasePanel), "HideShipView")]
        private static class SkipUnloadedPreview
        {
            private static bool Prefix(ShipDesignBasePanel __instance)
            {
                try
                {
                    var weak = rendererField.GetValue(__instance);
                    var target = weak == null ? null : weak.GetType().GetProperty("Target").GetValue(weak, null) as ShipDesignRenderer;
                    if (target == null || loadedField == null) return true;
                    if ((bool)loadedField.GetValue(target)) return true;
                    Plugin.Log.LogInfo("PreviewGuard: ship preview not loaded, skipped clearing it (" + __instance.name + ")");
                    return false;
                }
                catch { return true; }
            }
        }
    }
}
