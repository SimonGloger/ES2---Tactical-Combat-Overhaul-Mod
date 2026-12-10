using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using System.Xml;
using Amplitude.Unity.Framework;
using HarmonyLib;

namespace TacticalCombat
{
    /// <summary>
    /// The major-faction AI builds and uses the Escort-class (SupportHull):
    ///  - Data: one starting design per Escort-class hull ("TacticalEscort_" + hull name, no modules), in
    ///    ShipDesignDefinitions[MinorFactions].xml (any design file feeds the same database).
    ///  - Unlock: at every turn start (server), an AI empire that can build an Escort-class hull and has no design on it
    ///    gets that design unlocked by order, as the game does for minor factions.
    ///  - Choice: the AI's role list knows the Support role (AiModules: small Support, or Invader with crew modules);
    ///    for its small Support ships it now prefers the Escort-class design over the first one it finds (usually its
    ///    Protector). Its own design upgrades fill it, escort modules first (AiModules), one kept per ship.
    ///  - Battle: EnemyEscorts pairs AI small ships carrying escort modules with the capital they help most.
    /// </summary>
    internal static class AiEscortClass
    {
        internal const string DesignPrefix = "TacticalEscort_";

        // ------------------------------------------------------------------ data

        internal static int AddDesigns(XmlDocument doc)
        {
            var root = doc.DocumentElement;
            var have = new HashSet<string>();
            foreach (XmlNode n in root.ChildNodes)
                if (n is XmlElement) have.Add(((XmlElement)n).GetAttribute("Name"));
            int added = 0;
            foreach (var hull in SupportHulls())
            {
                string name = DesignPrefix + hull;
                if (have.Contains(name)) continue;
                var d = doc.CreateElement("ShipDesignDefinition");
                d.SetAttribute("Name", name);
                var h = doc.CreateElement("HullReference");
                h.SetAttribute("Name", hull);
                d.AppendChild(h);
                var r = doc.CreateElement("ShipRoleReference");
                r.SetAttribute("Name", SupportHull.RoleName);
                d.AppendChild(r);
                root.AppendChild(d);
                added++;
            }
            return added;
        }

        /// <summary>The Escort-class hull names (one per major faction colony ship hull).</summary>
        private static IEnumerable<string> SupportHulls()
        {
            string[] factions = { "Terrans", "Sophons", "Cravers", "Vaulters", "Horatio", "Templars", "TimeLords", "Unfallen", "Vampirilis", "Venetians", "UmbralChoir", "MajorHisshos" };
            foreach (var f in factions) yield return "HullSmall03" + f + SupportHull.HullSuffix;
        }

        // ------------------------------------------------------------------ unlock (server, every turn start)


        [HarmonyPatch(typeof(DepartmentOfDefense), "ServerAutoUpgradeUnlockableShipDesigns")]
        private static class Unlock
        {
            private static void Postfix(DepartmentOfDefense __instance)
            {
                if (!HullRules.Enabled) return;
                try
                {
                    var empire = __instance.Empire as Empire;
                    if (empire == null || !empire.IsControlledByAI || !(empire is MajorEmpire) || empire.HasBeenEliminated) return;
                    foreach (var d in __instance.AvailableShipDesigns)
                        if (d != null && d.Hull != null && d.Hull.Name.ToString().EndsWith(SupportHull.HullSuffix)) return; // has one
                    var hulls = Databases.GetDatabase<HullDefinition>();
                    var designs = Databases.GetDatabase<ShipDesignDefinition>();
                    if (hulls == null || designs == null) return;
                    var ctx = new PrerequisiteContext(empire.SimulationObject);
                    ctx.InterpreterContext.Register(Amplitude.Unity.Framework.InterpreterContext.ContextName, empire.SimulationObject);
                    foreach (var hull in hulls)
                    {
                        string hn = hull.Name.ToString();
                        if (!hn.EndsWith(SupportHull.HullSuffix)) continue;
                        if (!Amplitude.Unity.Framework.PrerequisiteHelper.CheckPrerequisites(ctx, hull, ShipDesignEditionPanel.FlagEdition)) continue;
                        string dn = DesignPrefix + hn;
                        ShipDesignDefinition def;
                        if (!designs.TryGetValue(dn, out def)) continue;
                        if (!AiVariants.MayPost(empire.Index, dn)) return; // asked lately
                        empire.PlayerControllers.Server.PostOrder(new OrderUnlockShipDesign(empire.Index, dn));
                        Plugin.Log.LogInfo("AiEscortClass: empire " + empire.Index + " (" + empire.LocalizedName + ") gets the Escort-class design " + dn);
                        return;
                    }
                }
                catch (System.Exception e) { Plugin.Log.LogWarning("AiEscortClass: unlock: " + e.Message); }
            }
        }


        // ------------------------------------------------------------------ the AI prefers it for small Support

        private static System.Func<object, object> snapshotOf;
        private static System.Func<object, string> roleOf;
        private static System.Func<object, float> pointsOf;
        private static System.Func<object, object> shipRoleOf;
        private static object supportRole;

        /// <summary>From AiModules once the AI assembly is loaded.</summary>
        internal static void Patch(Harmony harmony, Assembly ai)
        {
            try
            {
                var job = ai.GetType("Amplitude.AI.Core.Brain.Strategic.Jobs.GlobalMilitary.ComputeShipDesignComposition");
                var data = ai.GetType("Amplitude.AI.Core.Brain.Analysis.Data.ShipDesignData");
                var snap = ai.GetType("Amplitude.AI.Core.Snapshots.EntitySnapshots.ShipDesign.ShipDesignSnapshot");
                var roleType = ai.GetType("Amplitude.AI.Core.Snapshots.ShipPattern+ShipRole");
                if (job == null || data == null || snap == null || roleType == null) { Plugin.Log.LogWarning("AiEscortClass: AI types not found"); return; }
                MethodInfo target = null;
                foreach (var m in job.GetMethods(BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public))
                    if (m.Name == "GetTargetShipDesignSnapshot" && m.GetParameters().Length == 3) target = m;
                if (target == null) { Plugin.Log.LogWarning("AiEscortClass: GetTargetShipDesignSnapshot not found"); return; }
                snapshotOf = Compile<object>(data, "ShipDesignSnapshot");
                roleOf = Compile<string>(snap, "Role");
                pointsOf = Compile<float>(snap, "CommandPoints");
                shipRoleOf = Compile<object>(snap, "ShipRole");
                supportRole = System.Enum.Parse(roleType, "Support");
                var prefix = typeof(AiEscortClass).GetMethod(nameof(Prefer), BindingFlags.Static | BindingFlags.NonPublic).MakeGenericMethod(snap, roleType);
                harmony.Patch(target, prefix: new HarmonyMethod(prefix));
                Plugin.Log.LogInfo("AiEscortClass: the AI prefers the Escort-class for its small Support ships");
            }
            catch (System.Exception e) { Plugin.Log.LogWarning("AiEscortClass: not patched: " + e.Message); }
        }

        private static System.Func<object, T> Compile<T>(System.Type type, string property)
        {
            var o = System.Linq.Expressions.Expression.Parameter(typeof(object), "o");
            System.Linq.Expressions.Expression body = System.Linq.Expressions.Expression.Property(System.Linq.Expressions.Expression.Convert(o, type), property);
            if (body.Type != typeof(T)) body = System.Linq.Expressions.Expression.Convert(body, typeof(T));
            return System.Linq.Expressions.Expression.Lambda<System.Func<object, T>>(body, o).Compile();
        }

        private static bool Prefer<TSnap, TRole>(object snapshots, float commandPoint, TRole shipRole, ref TSnap __result) where TSnap : class
        {
            try
            {
                var list = snapshots as IList;
                if (list == null) return true;
                if (!Equals(shipRole, supportRole))
                {
                    // the AI's own design of a kind is never one of the mod's variants (they have their own pass, AiVariants)
                    for (int i = 0; i < list.Count; i++)
                    {
                        var s = snapshotOf(list[i]);
                        if (s == null || pointsOf(s) != commandPoint || !Equals(shipRoleOf(s), shipRole) || AiVariants.IsVariantSnapshot(s)) continue;
                        __result = (TSnap)s;
                        return false;
                    }
                    return true;
                }
                object fallback = null;
                for (int i = 0; i < list.Count; i++)
                {
                    var s = snapshotOf(list[i]);
                    if (s == null || pointsOf(s) != commandPoint || AiPackLead.IsPackLeadSnapshot(s) || AiVariants.IsVariantSnapshot(s)) continue; // Pack Lead and variant designs have their own pass
                    if (commandPoint == 1f && roleOf(s) == SupportHull.RoleName) { __result = (TSnap)s; return false; }
                    if (fallback == null && Equals(shipRoleOf(s), shipRole)) fallback = s;
                }
                if (fallback != null) { __result = (TSnap)fallback; return false; }
            }
            catch { }
            return true;
        }
    }
}
