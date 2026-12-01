using HarmonyLib;

namespace TacticalCombat
{
    /// <summary>
    /// The design revision behind a ship or design name in brackets: "Garuda (2)" instead of "Garuda 2" / "Garuda2"
    /// (or "Butterfly .4" when shortened). Replaces the game's three GetFullTitle versions (designs, ships, battle ships).
    /// </summary>
    internal static class RevisionTitles
    {
        internal static string Suffix(ShipDesign d)
        {
            return d != null && d.DisplayedRevision > 1 ? " (" + d.DisplayedRevision + ")" : "";
        }

        private static string Full(string text, string suffix, AgePrimitiveLabel label, bool wordWrap)
        {
            text = text ?? string.Empty;
            if (wordWrap || label == null || label.Font == null || label.AgeTransform == null) return text + suffix;
            string dest;
            if (suffix.Length > 0) AgeUtils.TruncateStringWithSuffix(text, suffix, label, out dest, '.');
            else AgeUtils.TruncateString(text, label, out dest, '.');
            return dest;
        }

        [HarmonyPatch(typeof(GuiShipDesign), nameof(GuiShipDesign.GetFullTitle))]
        private static class DesignTitle
        {
            private static bool Prefix(GuiShipDesign __instance, AgePrimitiveLabel label, bool wordWrap, ref string __result)
            {
                try { __result = Full(__instance.Title, Suffix(__instance.ShipDesign), label, wordWrap); return false; }
                catch { return true; }
            }
        }

        [HarmonyPatch(typeof(GuiShip), nameof(GuiShip.GetFullTitle))]
        private static class ShipTitle
        {
            private static bool Prefix(GuiShip __instance, AgePrimitiveLabel label, bool wordWrap, ref string __result)
            {
                try
                {
                    // no revision behind motherships and ships with their own name
                    bool plain = __instance.Ship is Mothership || (__instance.Ship != null && !string.IsNullOrEmpty(__instance.Ship.UserName));
                    __result = Full(__instance.Title, plain ? "" : Suffix(__instance.ShipDesign), label, wordWrap);
                    return false;
                }
                catch { return true; }
            }
        }

        [HarmonyPatch(typeof(GuiBattleShip), nameof(GuiBattleShip.GetFullTitle))]
        private static class BattleShipTitle
        {
            private static bool Prefix(GuiBattleShip __instance, AgePrimitiveLabel label, bool wordWrap, ref string __result)
            {
                try
                {
                    if (__instance.ShipDesign == null) return true;
                    // battle view: a ship with its own name shows just that name (no revision number)
                    var ship = __instance.ShipData != null ? __instance.ShipData.Ship : null;
                    if (ship != null && !string.IsNullOrEmpty(ship.UserName)) { __result = Full(ship.UserName, "", label, wordWrap); return false; }
                    __result = Full(__instance.Title, Suffix(__instance.ShipDesign), label, wordWrap);
                    return false;
                }
                catch { return true; }
            }
        }
    }
}
