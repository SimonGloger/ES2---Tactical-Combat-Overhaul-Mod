using System.Collections.Generic;
using Amplitude.Serialization;
using HarmonyLib;

namespace TacticalCombat
{
    /// <summary>
    /// "First of its hull type" deeds: the first ship an empire builds of each hull type, counted from the moment the
    /// mod tracks it, becomes that hull's prototype (Deeds.Key.Prototype). Each hull type has one prototype ever: the
    /// claimed hull types are saved with the empire, so a later ship of the same hull never qualifies, even after the
    /// prototype is lost. Ships built before the mod tracked this don't claim anything.
    /// </summary>
    internal static class Prototypes
    {
        private const string SaveAttribute = "TacticalPrototypeHulls";
        private static readonly Dictionary<Empire, HashSet<string>> claimed = new Dictionary<Empire, HashSet<string>>();

        private static HashSet<string> Of(Empire e)
        {
            HashSet<string> set;
            if (!claimed.TryGetValue(e, out set)) claimed[e] = set = new HashSet<string>();
            return set;
        }

        [HarmonyPatch(typeof(EventShipConstructed), MethodType.Constructor, new[] { typeof(Empire), typeof(Ship) })]
        private static class Built
        {
            private static void Postfix(Empire empire, Ship ship)
            {
                try
                {
                    if (empire == null || ship == null || ship.ShipDesign == null || ship.ShipDesign.Hull == null) return;
                    string hull = ship.ShipDesign.Hull.Name.ToString();
                    if (!Of(empire).Add(hull)) return;
                    Deeds.Add(ship, Deeds.Key.Prototype, 1f);
                    Plugin.Log.LogInfo("DEED ship " + ship.GUID + " is the prototype of hull " + hull + " for empire " + empire.Index);
                }
                catch (System.Exception e) { Plugin.Log.LogWarning("Prototypes: " + e.Message); }
            }
        }

        [HarmonyPatch(typeof(Empire), nameof(Empire.SerializeAttributes))]
        private static class Save
        {
            private static void Postfix(Empire __instance, IAttributesSerializer serializer)
            {
                try
                {
                    if (serializer.Mode == Serializer.SerializationMode.Write)
                    {
                        HashSet<string> set;
                        if (claimed.TryGetValue(__instance, out set) && set.Count > 0) serializer.SerializeAttribute(SaveAttribute, string.Join(",", new List<string>(set).ToArray()));
                    }
                    else if (serializer.Mode == Serializer.SerializationMode.Read)
                    {
                        string s = serializer.SerializeAttribute<string>(SaveAttribute, null);
                        var set = Of(__instance);
                        set.Clear();
                        if (!string.IsNullOrEmpty(s)) foreach (var h in s.Split(',')) if (h.Length > 0) set.Add(h);
                    }
                }
                catch (System.Exception e) { Plugin.Log.LogWarning("Prototypes: save data: " + e.Message); }
            }
        }
    }
}
