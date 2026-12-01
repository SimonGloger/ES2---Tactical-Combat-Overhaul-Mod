using HarmonyLib;

namespace TacticalCombat
{
    /// <summary>
    /// Renaming individual ships in the Military screen (fleets / refit). The game already stores a name per ship
    /// (Ship.UserName, saved with the game, set by OrderRenameShip), but only motherships can be renamed in vanilla.
    /// The Military screen's Rename button renames the fleet (as in the game); a ship is named in its Ship Log or by
    /// clicking its name in the Ship Overview panel.
    /// </summary>
    internal static class ShipRename
    {
        // The Military screen's Rename button renames the fleet again (as in the game); ships are named in the Ship Log.

        // ---- Ship Overview panel: the name ("The name of this Ship") shows the ship's own name and is clickable

        [HarmonyPatch(typeof(ShipDesignOverviewPanel), "Refresh")]
        private static class ShowShipName
        {
            private static void Postfix(ShipDesignOverviewPanel __instance)
            {
                try
                {
                    var ship = __instance.GuiShipDesign != null ? __instance.GuiShipDesign.Ship : null;
                    if (ship != null && !string.IsNullOrEmpty(ship.UserName)) __instance.NameLabel.Text = ship.UserName + RevisionTitles.Suffix(ship.ShipDesign);
                }
                catch { }
            }
        }

        /// <summary>Polled from Plugin.Update: a left click on the Ship Overview's name opens the rename dialog.</summary>
        internal static void Update()
        {
            if (!UnityEngine.Input.GetMouseButtonDown(0) || AgeManager.Instance == null) return;
            var over = AgeManager.Instance.OverrolledTransform;
            if (over == null) return;
            try
            {
                var screen = Gui.GuiService.GetWindow<MilitaryScreen>();
                if (screen == null || !screen.Shown || screen.ShipDesignOverviewPanel == null) return;
                var panel = screen.ShipDesignOverviewPanel;
                // only clicks inside the overview panel itself (the ship designer opened on top must keep its own name field)
                if (!over.transform.IsChildOf(panel.transform)) return;
                if (HullRules.CurrentDesigner != null && HullRules.CurrentDesigner.Shown) return;
                var nameT = panel.NameLabel != null ? panel.NameLabel.AgeTransform : null;
                bool onName = over == nameT ||
                              (over.AgeTooltip != null && over.AgeTooltip.Content == "%ShipStatNameDescription") ||
                              (nameT != null && over.transform.IsChildOf(nameT.transform));
                if (!onName) return;
                var ship = panel.GuiShipDesign != null ? panel.GuiShipDesign.Ship : null;
                if (ship == null)
                {
                    var selected = screen.ShipsListPanel != null ? screen.ShipsListPanel.GetSelectedShips() : null;
                    if (selected != null && selected.Count == 1) ship = selected[0];
                }
                if (ship != null) OpenDialog(ship);
            }
            catch (System.Exception e)
            {
                Plugin.Log.LogWarning("ShipRename: " + e.Message);
            }
        }

        private static void OpenDialog(Ship ship)
        {
            {
                string current = GuiShip.GetTitle(ship);
                Gui.GuiService.RequestNewName("Rename ship " + current, current, 32,
                    (string previous, string newName, ref string failure) =>
                    {
                        if (string.IsNullOrEmpty(newName) || newName.Trim().Length == 0) { failure = "RenameEmpty"; return false; }
                        if (newName == previous) { failure = "RenameIdentical"; return false; }
                        return true;
                    },
                    newName =>
                    {
                        var pc = Gui.GetActivePlayerController();
                        if (pc == null || pc.Empire == null) return;
                        pc.PostOrder(new OrderRenameShip(pc.Empire.Index, ship, newName.Trim()));
                        Plugin.Log.LogInfo("ShipRename: ship " + ship.GUID + " -> '" + newName.Trim() + "'");
                    });
            }
        }
    }
}
