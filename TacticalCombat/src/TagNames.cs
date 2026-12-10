using Amplitude;

namespace TacticalCombat
{
    /// <summary>
    /// Simulation tags made once. Tags.Contains("text") converts the text to a new StaticString on every call: in
    /// per-frame code (ship size checks for every card, ring and line) that was a steady stream of garbage.
    /// </summary>
    internal static class TagNames
    {
        internal static readonly StaticString ShipSizeSmall = "ShipSizeSmall", ShipSizeMedium = "ShipSizeMedium", ShipSizeLarge = "ShipSizeLarge",
                                              ShipSizeHuge = "ShipSizeHuge", ShipSizeJuggernaut = "ShipSizeJuggernaut", ClassSectionCore = "ClassSectionCore";
    }
}
