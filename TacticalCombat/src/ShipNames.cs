using System.Collections.Generic;
using Amplitude;
using UnityEngine;

namespace TacticalCombat
{
    /// <summary>
    /// Individual ship names. The game already has a per-ship name: Ship.UserName, saved with the game, set by
    /// OrderRenameShip and shown by GuiShip.GetTitle when present (vanilla only offers renaming for motherships).
    /// What the ship designer calls a "name" is the design, i.e. the ship's block/class.
    /// </summary>
    internal static class ShipNames
    {
        // Shown right away while the rename order is on its way.
        private static readonly Dictionary<ulong, string> pending = new Dictionary<ulong, string>();
        private static readonly StaticString CommandPointsProperty = "CommandPoints";

        private static Ship GameShip(GalaxyEncounterShip s)
        {
            try { return s.EncounterShip.Ship; } catch { return null; }
        }

        internal static bool HasName(GalaxyEncounterShip s)
        {
            string p;
            if (pending.TryGetValue(s.EncounterShip.EncounterEntityGUID, out p)) return !string.IsNullOrEmpty(p);
            var ship = GameShip(s);
            return ship != null && !string.IsNullOrEmpty(ship.UserName);
        }

        /// <summary>The ship's own name, or the game's default title (design + number) if it has none.</summary>
        internal static string Name(GalaxyEncounterShip s)
        {
            string p;
            ulong guid = s.EncounterShip.EncounterEntityGUID;
            var ship = GameShip(s);
            if (pending.TryGetValue(guid, out p))
            {
                if (ship != null && ship.UserName == p) pending.Remove(guid); // order arrived
                if (!string.IsNullOrEmpty(p)) return p;
            }
            if (ship != null && !string.IsNullOrEmpty(ship.UserName)) return ship.UserName;
            string title = null;
            try { title = GuiShip.GetTitle(ship); } catch { }
            return string.IsNullOrEmpty(title) ? Planning.SizeName(s) + " ship" : title;
        }

        /// <summary>The honorific chosen in the Ship Log (its name), or null.</summary>
        internal static string Honorific(GalaxyEncounterShip s)
        {
            var e = ShipLog.Get(GameShip(s), false);
            if (e == null || string.IsNullOrEmpty(e.Honorific)) return null;
            var d = Honorifics.ById(e.Honorific);
            return d != null ? d.Name : null;
        }

        internal static readonly Color HonorificColor = new Color(0.95f, 0.8f, 0.4f, 1f);

        /// <summary>"Block, size, N CP" for the line under the name.</summary>
        internal static string Details(GalaxyEncounterShip s, string block)
        {
            var ship = GameShip(s);
            if (string.IsNullOrEmpty(block))
            {
                try { block = s.EncounterShip.ShipDesign.LocalizedName; } catch { }
            }
            float cp = 0f;
            try { cp = ship != null ? ship.GetPropertyValue(CommandPointsProperty) : 0f; } catch { }
            string size = Planning.SizeName(s);
            size = char.ToUpper(size[0]) + size.Substring(1);
            return (string.IsNullOrEmpty(block) ? "" : block + ", ") + size + " hull" + (cp > 0f ? ", " + cp.ToString("0") + " CP" : "");
        }

        internal static void Rename(GalaxyEncounterShip s, string name)
        {
            name = (name ?? string.Empty).Trim();
            var ship = GameShip(s);
            if (ship == null) return;
            try
            {
                var pc = Gui.GetActivePlayerController();
                if (pc == null || pc.Empire == null) return;
                pc.PostOrder(new OrderRenameShip(pc.Empire.Index, ship, name));
                pending[s.EncounterShip.EncounterEntityGUID] = name;
                Plugin.Log.LogInfo(Phase0Logging.Stamp() + " NAME ship " + ship.GUID + " -> '" + name + "'");
            }
            catch (System.Exception e)
            {
                Plugin.Log.LogWarning("ShipNames: rename failed: " + e.Message);
            }
        }
    }
}
