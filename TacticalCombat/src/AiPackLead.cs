using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using System.Xml;
using Amplitude.Unity.Framework;
using HarmonyLib;

namespace TacticalCombat
{
    /// <summary>
    /// AI empires build dedicated Pack Lead ships (AiFleets.md / AiPacks.md, stage 3).
    ///  - Data: one starting design per Protector hull ("TacticalPackLead_" + hull, role ShipRoleSmallSupport, no modules).
    ///  - Unlock: at turn start (server) an AI empire that can build its Protector hull and has no Pack Lead design gets it
    ///    by order, as for the Escort-class.
    ///  - Design: the AI's own design job designs and upgrades it like its other designs (it is added to the job's design
    ///    list), with the Pack Lead families first in its support slots, the one matching the empire's small attacker
    ///    weapon first (kinetic: Kinetic; laser / beam: Energy; missile: Weapon Range, Accuracy). Its weapons are the
    ///    AI's own choice, which for a small hull is the same scoring as its small attackers. Vanilla's own pick of a
    ///    small Support design never takes it.
    ///  - Building: AiComposition counts packs (a Pack Lead and 2–3 small attackers) and keeps the share of Pack Leads
    ///    among the small Support slots; when the AI builds a small Support ship it takes the Pack Lead design by that
    ///    share (once the design carries a Pack Lead module), otherwise the Escort-class design.
    /// </summary>
    internal static class AiPackLead
    {
        internal const string DesignPrefix = "TacticalPackLead_";

        /// <summary>Any Pack Lead design: this generic one or a weapon variant (AiVariants, "TacticalPackLead" + weapon).</summary>
        internal static bool IsPackLeadName(string name) { return name != null && name.StartsWith("TacticalPackLead"); }

        internal static bool IsGenericPackLeadName(string name) { return name != null && name.StartsWith(DesignPrefix); }

        internal static bool IsPackModule(string module)
        {
            return module != null && module.StartsWith(EscortXml.Prefix) && module.Contains(EscortXml.PackTarget + "T");
        }

        // ------------------------------------------------------------------ data

        private static readonly string[] Factions = { "Terrans", "Sophons", "Cravers", "Vaulters", "Horatio", "Templars", "TimeLords", "Unfallen", "Vampirilis", "Venetians", "UmbralChoir", "MajorHisshos" };

        internal static int AddDesigns(XmlDocument doc)
        {
            var root = doc.DocumentElement;
            var have = new HashSet<string>();
            foreach (XmlNode n in root.ChildNodes)
                if (n is XmlElement) have.Add(((XmlElement)n).GetAttribute("Name"));
            int added = 0;
            foreach (var f in Factions)
            {
                string hull = "HullSmall02" + f, name = DesignPrefix + hull;
                if (have.Contains(name)) continue;
                var d = doc.CreateElement("ShipDesignDefinition");
                d.SetAttribute("Name", name);
                var h = doc.CreateElement("HullReference");
                h.SetAttribute("Name", hull);
                d.AppendChild(h);
                var r = doc.CreateElement("ShipRoleReference");
                r.SetAttribute("Name", "ShipRoleSmallSupport");
                d.AppendChild(r);
                root.AppendChild(d);
                added++;
            }
            return added;
        }

        /// <summary>
        /// GuiElements[ShipDesigns].xml: readable names for the AI empires' Escort-class and Pack Lead starting designs
        /// ("Escort", "Pack Leader"), with the hull's icons where the file has them. Without them the game shows the
        /// raw design name. The AI's later revisions keep the design's name.
        /// </summary>
        internal static int AddDesignGui(XmlDocument doc)
        {
            var root = doc.DocumentElement;
            var have = new HashSet<string>();
            foreach (XmlNode n in root.ChildNodes)
                if (n is XmlElement) have.Add(((XmlElement)n).GetAttribute("Name"));
            int added = 0;
            string[] factions = { "Terrans", "Sophons", "Cravers", "Vaulters", "Horatio", "Templars", "TimeLords", "Unfallen", "Vampirilis", "Venetians", "UmbralChoir", "MajorHisshos" };
            foreach (var f in factions)
            {
                added += AddName(doc, have, DesignPrefix + "HullSmall02" + f, "Pack Leader",
                    "Leads a pack of small ships: its Pack Lead module works for the whole pack.", "ShipHullSmall02" + f);
                added += AddName(doc, have, AiEscortClass.DesignPrefix + "HullSmall03" + f + SupportHull.HullSuffix, "Escort",
                    "Escort-class ship: flies with a capital and gives it its escort module's bonus.", "ShipHullSmall03" + f);
            }
            return added;
        }

        internal static int AddName(XmlDocument doc, HashSet<string> have, string name, string title, string description, string iconKey)
        {
            if (have.Contains(name)) return 0;
            var g = doc.CreateElement("GuiElement");
            g.SetAttribute("Name", name);
            var t = doc.CreateElement("Title"); t.InnerText = title; g.AppendChild(t);
            var d = doc.CreateElement("Description"); d.InnerText = description; g.AppendChild(d);
            // the hull's icons, from any design of that hull in the file
            foreach (XmlElement icons in doc.GetElementsByTagName("Icons"))
            {
                bool match = false;
                foreach (XmlElement icon in icons.GetElementsByTagName("Icon"))
                    if (icon.GetAttribute("Path").Contains(iconKey)) { match = true; break; }
                if (!match) continue;
                g.AppendChild(icons.CloneNode(true));
                break;
            }
            doc.DocumentElement.AppendChild(g);
            have.Add(name);
            return 1;
        }

        // ------------------------------------------------------------------ unlock (server, every turn start)


        [HarmonyPatch(typeof(DepartmentOfDefense), "ServerAutoUpgradeUnlockableShipDesigns")]
        private static class Unlock
        {
            private static void Postfix(DepartmentOfDefense __instance)
            {
                if (!AiComposition.On) return;
                try
                {
                    var empire = __instance.Empire as Empire;
                    if (empire == null || !empire.IsControlledByAI || !(empire is MajorEmpire) || empire.HasBeenEliminated) return;
                    foreach (var d in __instance.AvailableShipDesigns)
                        if (d != null && IsGenericPackLeadName(d.DefaultName)) return; // has one
                    var hulls = Databases.GetDatabase<HullDefinition>();
                    var designs = Databases.GetDatabase<ShipDesignDefinition>();
                    if (hulls == null || designs == null) return;
                    var ctx = new PrerequisiteContext(empire.SimulationObject);
                    ctx.InterpreterContext.Register(Amplitude.Unity.Framework.InterpreterContext.ContextName, empire.SimulationObject);
                    foreach (var f in Factions)
                    {
                        HullDefinition hull;
                        if (!hulls.TryGetValue("HullSmall02" + f, out hull) || hull == null) continue;
                        if (!Amplitude.Unity.Framework.PrerequisiteHelper.CheckPrerequisites(ctx, hull, ShipDesignEditionPanel.FlagEdition)) continue;
                        string dn = DesignPrefix + hull.Name;
                        ShipDesignDefinition def;
                        if (!designs.TryGetValue(dn, out def)) continue;
                        if (!AiVariants.MayPost(empire.Index, dn)) return; // asked lately
                        empire.PlayerControllers.Server.PostOrder(new OrderUnlockShipDesign(empire.Index, dn));
                        Plugin.Log.LogInfo("AiPackLead: empire " + empire.Index + " (" + empire.LocalizedName + ") gets the Pack Lead design " + dn);
                        return;
                    }
                }
                catch (Exception e) { Plugin.Log.LogWarning("AiPackLead: unlock: " + e.Message); }
            }
        }

        // ------------------------------------------------------------------ AI: design and upgrade it

        private static Func<object, string> defaultNameOf;
        private static Func<object, string[]> slotNamesOf;

        internal static bool IsPackLeadSnapshot(object snapshot)
        {
            try { return snapshot != null && defaultNameOf != null && IsPackLeadName(defaultNameOf(snapshot)); } catch { return false; }
        }

        internal static bool HasPackModule(object snapshot)
        {
            try
            {
                var slots = slotNamesOf == null ? null : slotNamesOf(snapshot);
                if (slots == null) return false;
                foreach (var s in slots) if (IsPackModule(s)) return true;
            }
            catch { }
            return false;
        }

        private static Type infoType;

        /// <summary>From AiModules once the AI assembly is loaded.</summary>
        internal static void Patch(Harmony harmony, Assembly ai)
        {
            try
            {
                var snap = ai.GetType("Amplitude.AI.Core.Snapshots.EntitySnapshots.ShipDesign.ShipDesignSnapshot");
                var job = ai.GetType("Amplitude.AI.Core.Brain.Strategic.Jobs.GlobalMilitary.ComputeShipDesignComposition");
                infoType = ai.GetType("Amplitude.AI.Core.Brain.Strategic.Jobs.GlobalMilitary.ComputeShipDesignComposition+ShipdesignInfo");
                var produce = ai.GetType("Amplitude.AI.Core.Brain.Generators.Economy.StarSystemManagement.ProduceAFleet");
                if (snap == null || job == null || infoType == null || produce == null) { Plugin.Log.LogWarning("AiPackLead: AI types not found"); return; }
                defaultNameOf = Compile<string>(snap, "DefaultName");
                slotNamesOf = Compile<string[]>(snap, "SlotNames");
                var define = AccessTools.Method(job, "DefineTaskForceShipDesigns");
                if (define == null) { Plugin.Log.LogWarning("AiPackLead: DefineTaskForceShipDesigns not found"); return; }
                harmony.Patch(define, postfix: new HarmonyMethod(typeof(AiPackLead), nameof(AfterDefine)));
                // which small Support design gets built: AiVariants' pick (Roll)
                Plugin.Log.LogInfo("AiPackLead: the AI designs and builds Pack Lead ships");
            }
            catch (Exception e) { Plugin.Log.LogWarning("AiPackLead: not patched: " + e.Message); }
        }

        private static Func<object, T> Compile<T>(Type type, string property)
        {
            var o = System.Linq.Expressions.Expression.Parameter(typeof(object), "o");
            System.Linq.Expressions.Expression body = System.Linq.Expressions.Expression.Property(System.Linq.Expressions.Expression.Convert(o, type), property);
            if (body.Type != typeof(T)) body = System.Linq.Expressions.Expression.Convert(body, typeof(T));
            return System.Linq.Expressions.Expression.Lambda<Func<object, T>>(body, o).Compile();
        }

        private static readonly string[] SupportLists = { "defenserShieldSupport", "defenserHullSupport", "energyAttackerSupport", "projectileAttackerSupport" };

        /// <summary>After the AI picked its five designs: the Pack Lead design joins the list the job designs.</summary>
        private static void AfterDefine(object __instance, IList shipDesignSnapshots, object hullDatabase)
        {
            if (!AiComposition.On) return;
            try
            {
                var t = Traverse.Create(__instance);
                var designs = t.Field("designs").GetValue() as IList;
                if (designs == null || shipDesignSnapshots == null) return;
                object snapshot = null;
                foreach (var d in shipDesignSnapshots)
                {
                    var s = Traverse.Create(d).Property("ShipDesignSnapshot").GetValue();
                    try { if (s != null && IsGenericPackLeadName(defaultNameOf(s))) { snapshot = s; break; } } catch { }
                }
                if (snapshot == null) return;
                string weapon = null;
                foreach (var info in designs)
                {
                    var it = Traverse.Create(info);
                    if (it.Property("Rolespeciality").GetValue().ToString() == "Attacker" && Convert.ToSingle(it.Property("CommandPoint").GetValue()) == 1f)
                    { weapon = it.Property("MainWeaponFamily").GetValue<string>(); break; }
                }
                var pack = NewInfo(__instance, snapshot, hullDatabase);
                if (pack == null) return;
                var first = PackFamilies(weapon);
                foreach (var name in SupportLists)
                {
                    var f = infoType.GetField(name, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
                    var list = f == null ? null : f.GetValue(pack) as string[];
                    if (list == null) continue;
                    var longer = new List<string>(first);
                    foreach (var s in list) if (!longer.Contains(s)) longer.Add(s);
                    f.SetValue(pack, longer.ToArray());
                }
                designs.Add(pack);
            }
            catch (Exception e) { OnceWarn("design: " + e.Message); }
        }

        /// <summary>
        /// A design entry for the AI's design job (ShipdesignInfo), set up as the job does for its own designs: the
        /// snapshot, its hull layout and hull, Number 1. Null when the layout or hull is not known.
        /// </summary>
        internal static object NewInfo(object job, object snapshot, object hullDatabase)
        {
            if (infoType == null) return null;
            var major = Traverse.Create(job).Field("majorEmpireSnapshot").GetValue();
            string hullName = Traverse.Create(snapshot).Property("Hull").GetValue<string>();
            var layout = Traverse.Create(major).Method("GetLayoutContextData", hullName).GetValue();
            if (layout == null) return null;
            object hull = null;
            var args = new object[] { Traverse.Create(layout).Property("HullName").GetValue<string>(), null };
            var tryGet = HullTryGet(hullDatabase.GetType());
            if (tryGet == null || !(bool)tryGet.Invoke(hullDatabase, args) || (hull = args[1]) == null) return null;
            var info = Activator.CreateInstance(infoType, job);
            var it = Traverse.Create(info);
            it.Method("Init", snapshot, layout, hull).GetValue();
            it.Property("Number").SetValue(1);
            return info;
        }

        private static Type hullDbType;
        private static MethodInfo hullTryGet;

        /// <summary>
        /// The hull database's TryGetValue(string, out T): IDatabase also has a generic TryGetValue&lt;TReturn&gt;, so a
        /// lookup by name alone is ambiguous.
        /// </summary>
        private static MethodInfo HullTryGet(Type db)
        {
            if (db == hullDbType) return hullTryGet;
            MethodInfo found = null;
            foreach (var m in db.GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic))
            {
                if (m.Name != "TryGetValue" || m.IsGenericMethodDefinition) continue;
                var ps = m.GetParameters();
                if (ps.Length == 2 && ps[0].ParameterType == typeof(string) && ps[1].ParameterType.IsByRef) { found = m; break; }
            }
            hullDbType = db;
            hullTryGet = found;
            return found;
        }

        /// <summary>The Pack Lead families, the one matching the pack's weapon first.</summary>
        internal static string[] PackFamilies(string weapon)
        {
            string p = EscortXml.Prefix, s = EscortXml.PackTarget;
            string w = weapon ?? "";
            if (w.Contains("Kinetic")) return new[] { p + "Kinetic" + s, p + "Accuracy" + s, p + "HullRecharge" + s, p + "ShieldRecharge" + s };
            if (w.Contains("Laser") || w.Contains("Beam") || w.Contains("Energy")) return new[] { p + "Energy" + s, p + "Accuracy" + s, p + "ShieldRecharge" + s, p + "HullRecharge" + s };
            if (w.Contains("Squadron")) return new[] { p + "Squadron" + s, p + "SquadronRange" + s, p + "HullRecharge" + s, p + "ShieldRecharge" + s };
            if (w.Contains("Missile")) return new[] { p + "WeaponRange" + s, p + "Accuracy" + s, p + "HullRecharge" + s, p + "ShieldRecharge" + s };
            return new[] { p + "Accuracy" + s, p + "Kinetic" + s, p + "Energy" + s, p + "HullRecharge" + s, p + "ShieldRecharge" + s };
        }

        // ------------------------------------------------------------------ AI: which small Support design gets built

        private class Choice { public object Escort, PackLead; public float Share; public int[] Planned; }
        private static readonly Dictionary<int, Choice> choices = new Dictionary<int, Choice>();
        private static readonly Random random = new Random();

        /// <summary>
        /// From AiComposition: the small Support designs (boxed ShipDesignData), the Pack Lead share, and the planned
        /// small Support ships per fleet: escorts, weapon Pack Leaders, Carrier Pack Leaders, Small Carriers.
        /// </summary>
        internal static void SetChoice(int empire, object escort, object packLead, float share, int[] planned)
        {
            lock (choices) choices[empire] = new Choice { Escort = escort, PackLead = packLead, Share = share, Planned = planned };
        }

        /// <summary>The planned small Support ships per fleet (escorts, Pack Leaders, Carrier Pack Leaders, Small Carriers).</summary>
        internal static int[] Planned(int empire)
        {
            Choice c;
            lock (choices) return choices.TryGetValue(empire, out c) ? c.Planned : null;
        }

        /// <summary>
        /// For a small Support ship to build: true for a Pack Lead (by the planned share), false for an escort. Gives the
        /// Escort-class design and AiComposition's Pack Lead design (boxed ShipDesignData) as fallbacks. AiVariants picks
        /// which Pack Lead (its weapon) when the variants are ready.
        /// </summary>
        internal static bool Roll(int empire, out object escort, out object packLead)
        {
            escort = packLead = null;
            Choice c;
            lock (choices) if (!choices.TryGetValue(empire, out c)) return false;
            escort = c.Escort; packLead = c.PackLead;
            if (c.PackLead == null) return false;
            lock (random) return random.NextDouble() < c.Share;
        }

        private static bool warned;
        private static void OnceWarn(string what)
        {
            if (warned) return;
            warned = true;
            Plugin.Log.LogWarning("AiPackLead: " + what);
        }
    }
}
