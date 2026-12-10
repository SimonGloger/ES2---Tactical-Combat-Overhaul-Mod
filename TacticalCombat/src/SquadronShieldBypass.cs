using System.Xml;

namespace TacticalCombat
{
    /// <summary>
    /// Squadron attacks on ships ignore shields. In the vanilla data a squadron hit on a ship with shield left goes
    /// through the shield first (BattleAction Squadron_MatchAction_AttackShip_HitShield: the shield soaks, the rest
    /// reaches the hull). That action's prerequisite is made impossible, so the full damage goes on to hull plating
    /// and the hull. Ship Sector Defences (SectorDefense) only soak weapon salvos, never squadron hits.
    /// </summary>
    internal static class SquadronShieldBypass
    {
        private const string Action = "Squadron_MatchAction_AttackShip_HitShield";

        /// <summary>BattleActionDefinitions.xml.</summary>
        internal static int Edit(XmlDocument doc)
        {
            int n = 0;
            foreach (XmlElement a in doc.GetElementsByTagName("BattleAction"))
            {
                if (a.GetAttribute("Name") != Action) continue;
                foreach (XmlElement p in a.GetElementsByTagName("InterpreterPrerequisite"))
                {
                    p.InnerText = "Property(Context, @ClassShip, Shield) lt 0";
                    n++;
                }
            }
            Plugin.Log.LogInfo("SquadronShieldBypass: " + (n > 0 ? "squadron hits on ships ignore shields (" + n + " prerequisite(s) changed)" : "action " + Action + " not found, squadron hits still meet shields"));
            return n;
        }
    }
}
