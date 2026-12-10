using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;

namespace TacticalCombat
{
    /// <summary>
    /// The major-faction AI and the mod's modules (see _Modding/NewModules.md).
    ///  - The AI designs its ships itself (Amplitude.AI.Core, ComputeShipDesignComposition): every support slot gets a
    ///    list of module families to try in order, by the ship's role. Escort module families go first in those lists:
    ///    energy attackers try the energy escort, projectile attackers the kinetic one, shield defenders shield
    ///    recharge, hull defenders hull repair. Escort modules fit small hulls only and once per ship, so a medium or
    ///    large design, or a second support slot, falls through to the game's own choices. The AI assembly is loaded
    ///    at run time (Amplitude.AI.Loader): it is patched once it appears.
    ///  - One escort module per AI design (the others are emptied), and an AI redesign identical to the current
    ///    revision is skipped (it used to add a revision every time the AI looked).
    ///  - Twin slots: an AI design with a module that needs its twin slot empty (escort, Support Thrusters, Broadside
    ///    Stabilizers, Overcharge, EMP, repair bots, small hangars) has that twin emptied when the design is created.
    ///  - In battle EnemyEscorts pairs these ships with the capital they help most.
    /// </summary>
    internal static class AiModules
    {
        private static bool patched, failed;
        private static int nextLook;

        /// <summary>From Plugin.Update: patch the AI once its assembly is loaded.</summary>
        private static int nextCount = 600;

        /// <summary>Every ~10 minutes: how many ship designs the game holds (all empires, current and outdated revisions).</summary>
        private static void CountDesigns()
        {
            if (UnityEngine.Time.frameCount < nextCount) return;
            nextCount = UnityEngine.Time.frameCount + 36000;
            try
            {
                var repo = Amplitude.Unity.Framework.Services.GetService<IShipDesignRepositoryService>();
                if (repo == null) return;
                int n = 0;
                foreach (var d in repo) n++;
                Plugin.Log.LogInfo("DESIGNS: " + n + " ship designs held (all empires and revisions), " + upgradesSkipped + " AI upgrade checks settled, " + skipped + " identical AI redesigns refused so far");
            }
            catch { }
        }

        internal static void Update()
        {
            CountDesigns();
            if (patched || failed || UnityEngine.Time.frameCount < nextLook) return;
            nextLook = UnityEngine.Time.frameCount + 120;
            System.Type info = null, upgrade = null, diag = null, snapshot = null;
            Assembly aiAssembly = null;
            foreach (var a in System.AppDomain.CurrentDomain.GetAssemblies())
            {
                if (a.GetName().Name != "Amplitude.AI.Core") continue;
                aiAssembly = a;
                info = a.GetType("Amplitude.AI.Core.Brain.Strategic.Jobs.GlobalMilitary.ComputeShipDesignComposition+ShipdesignInfo");
                upgrade = a.GetType("Amplitude.AI.Core.Brain.Generators.ShipDesign.UpgradeShipDesign");
                diag = a.GetType("Amplitude.AI.Core.Modules.Diagnostics");
                snapshot = a.GetType("Amplitude.AI.Core.Snapshots.EntitySnapshots.ShipDesign.ShipDesignSnapshot");
                break;
            }
            if (info == null) return;
            try
            {
                var harmony = new Harmony(Plugin.Guid + ".ai");
                foreach (var ctor in info.GetConstructors(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic))
                    harmony.Patch(ctor, postfix: new HarmonyMethod(typeof(AiModules), nameof(AfterCreate)));
                // the AI's role list: the Support role (Escort-class hull) counts as a small Support ship, or an
                // Invader when it carries crew modules, as the game's own Protector role does
                bool roleKnown = TeachSupportRole(harmony, snapshot);
                if (roleKnown && aiAssembly != null) AiEscortClass.Patch(harmony, aiAssembly);
                if (aiAssembly != null) AiComposition.Patch(harmony, aiAssembly);
                if (aiAssembly != null) AiPackLead.Patch(harmony, aiAssembly);
                if (aiAssembly != null) AiVariants.Patch(harmony, aiAssembly);
                if (aiAssembly != null) AiFleetLog.Patch(harmony, aiAssembly);
                if (aiAssembly != null) AiLogFilter.Patch(harmony, aiAssembly);
                // fallback only if that failed: the AI then warns (with a stack trace) every time it meets the role
                if (!roleKnown && diag != null)
                {
                    var one = AccessTools.Method(diag, "LogWarning", new[] { typeof(string), typeof(object) });
                    var many = AccessTools.Method(diag, "LogWarning", new[] { typeof(string), typeof(object[]) });
                    if (one != null) harmony.Patch(one, prefix: new HarmonyMethod(typeof(AiModules), nameof(QuietOne)));
                    if (many != null) harmony.Patch(many, prefix: new HarmonyMethod(typeof(AiModules), nameof(QuietMany)));
                }
                if (snapshot != null) slotNamesOf = Getter<string[]>(snapshot, "SlotNames");
                var gen = upgrade != null && slotNamesOf != null ? AccessTools.Method(upgrade, "GenerateDecision") : null;
                if (gen != null)
                {
                    harmony.Patch(gen, prefix: new HarmonyMethod(typeof(AiModules), nameof(BeforeUpgrade)),
                                  transpiler: new HarmonyMethod(typeof(AiModules), nameof(UpgradeSlotNames)),
                                  finalizer: new HarmonyMethod(typeof(AiModules), nameof(AfterUpgrade)));
                }
                else Plugin.Log.LogWarning("AiModules: UpgradeShipDesign.GenerateDecision not found; the AI may keep asking for redesigns");
                patched = true;
                Plugin.Log.LogInfo("AiModules: AI ship design patched (escort modules in the support lists)");
            }
            catch (System.Exception e)
            {
                failed = true;
                Plugin.Log.LogWarning("AiModules: AI not patched: " + e.Message);
            }
        }

        private static int skipped;

        // ------------------------------------------------------------------ AI: no endless redesign requests

        /// <summary>
        /// The AI's "Upgrade Ship Design" compares the module list it wants with the design it has and orders a
        /// redesign when they differ. The mod empties some of those slots (extra escort modules, twin slots), so the two
        /// never matched and the AI re-ordered the same design on every pass (galaxy screen slowdown). A difference
        /// that is only those emptied slots now counts as "the same".
        /// </summary>
        private static bool BeforeUpgrade(object aiPlayer, object context)
        {
            try
            {
                var ctx = Traverse.Create(context);
                uint model = ctx.Property("Model").GetValue<uint>();
                var actual = ctx.Property("SlotNames").GetValue<string[]>();
                var holder = Traverse.Create(aiPlayer).Property("StrategicDataHolder").GetValue();
                var military = holder != null ? Traverse.Create(holder).Property("MilitaryData").GetValue() : null;
                var patterns = military != null ? Traverse.Create(military).Property("ShipDesignPattern").GetValue() as System.Collections.IList : null;
                if (patterns == null || actual == null) return true;
                string[] wish = null;
                foreach (var pat in patterns)
                {
                    var pt = Traverse.Create(pat);
                    if (pt.Property("Model").GetValue<uint>() == model) { wish = pt.Property("ModuleNames").GetValue<string[]>(); break; }
                }
                if (wish == null) return true;
                if (wish.Length != actual.Length)
                {
                    // a design saved with an older slot layout of its hull (e.g. before the top and bottom sector
                    // defence slots, v0.24.0): the AI's wish is laid out on the current hull, so vanilla gave up with a
                    // warning every pass and never upgraded it. Compared against an empty layout of the wish's length,
                    // the AI orders the upgrade, which builds the new revision on the current hull layout.
                    olderLayout = new string[wish.Length];
                    for (int i = 0; i < olderLayout.Length; i++) olderLayout[i] = string.Empty;
                    bool first;
                    lock (olderLayoutLogged) first = olderLayoutLogged.Add(model);
                    if (first) Plugin.Log.LogInfo("AiModules: AI design model " + model + " has an older slot layout (" + actual.Length + " slots, hull now " + wish.Length + "): upgrade allowed");
                    return true;
                }
                if (!SameAfterCleanup(wish, actual)) return true;
                upgradesSkipped++;
                return false;
            }
            catch { return true; }
        }

        private static int upgradesSkipped;

        // ---- designs with an older slot layout: what this one upgrade check sees as the design's modules

        [System.ThreadStatic] private static string[] olderLayout; // the AI runs on worker threads
        private static readonly HashSet<uint> olderLayoutLogged = new HashSet<uint>();

        /// <summary>In UpgradeShipDesign.GenerateDecision only: context.SlotNames reads go through SlotNamesForUpgrade.</summary>
        private static IEnumerable<CodeInstruction> UpgradeSlotNames(IEnumerable<CodeInstruction> instructions)
        {
            var helper = AccessTools.Method(typeof(AiModules), nameof(SlotNamesForUpgrade));
            int n = 0;
            foreach (var ins in instructions)
            {
                var m = ins.operand as MethodInfo;
                if ((ins.opcode == System.Reflection.Emit.OpCodes.Callvirt || ins.opcode == System.Reflection.Emit.OpCodes.Call) && m != null &&
                    m.Name == "get_SlotNames" && m.DeclaringType != null && m.DeclaringType.Name == "ShipDesignSnapshot")
                {
                    n++;
                    yield return new CodeInstruction(System.Reflection.Emit.OpCodes.Call, helper) { labels = ins.labels, blocks = ins.blocks };
                    continue;
                }
                yield return ins;
            }
            if (n == 0) Plugin.Log.LogWarning("AiModules: UpgradeShipDesign reads no SlotNames; designs with an older slot layout stay as they are");
        }

        private static string[] SlotNamesForUpgrade(object snapshot)
        {
            return olderLayout ?? slotNamesOf(snapshot);
        }

        private static System.Exception AfterUpgrade(System.Exception __exception)
        {
            olderLayout = null;
            return __exception;
        }

        private static System.Func<object, string[]> slotNamesOf;

        // ---- the AI's ship role of an Escort-class design

        private static System.Func<object, string> roleOf;
        private static System.Func<object, bool> invasionOf;
        private static object supportRole, invaderRole;

        private static bool TeachSupportRole(Harmony harmony, System.Type snapshot)
        {
            try
            {
                var getter = snapshot != null ? AccessTools.PropertyGetter(snapshot, "ShipRole") : null;
                if (getter == null) { Plugin.Log.LogWarning("AiModules: ShipDesignSnapshot.ShipRole not found"); return false; }
                var roleType = getter.ReturnType;
                supportRole = System.Enum.Parse(roleType, "Support");
                invaderRole = System.Enum.Parse(roleType, "Invader");
                roleOf = Getter<string>(snapshot, "Role");
                invasionOf = Getter<bool>(snapshot, "HasInvasionModule");
                var prefix = typeof(AiModules).GetMethod(nameof(RolePrefix), BindingFlags.Static | BindingFlags.NonPublic).MakeGenericMethod(roleType);
                harmony.Patch(getter, prefix: new HarmonyMethod(prefix));
                Plugin.Log.LogInfo("AiModules: the AI knows the Support role (Escort-class: small Support, or Invader with crew modules)");
                return true;
            }
            catch (System.Exception e) { Plugin.Log.LogWarning("AiModules: Support role not taught to the AI: " + e.Message); return false; }
        }

        /// <summary>A compiled property getter on an object of a type only known at run time (no reflection per call).</summary>
        private static System.Func<object, T> Getter<T>(System.Type type, string property)
        {
            var o = System.Linq.Expressions.Expression.Parameter(typeof(object), "o");
            var body = System.Linq.Expressions.Expression.Property(System.Linq.Expressions.Expression.Convert(o, type), property);
            return System.Linq.Expressions.Expression.Lambda<System.Func<object, T>>(body, o).Compile();
        }

        private static bool RolePrefix<TRole>(object __instance, ref TRole __result)
        {
            try
            {
                if (roleOf(__instance) != SupportHull.RoleName) return true;
                __result = (TRole)(invasionOf(__instance) ? invaderRole : supportRole);
                return false;
            }
            catch { return true; }
        }

        private const string UnknownRoleWarning = "Can find valid role for ship role";

        private static bool QuietOne(string format, object args0)
        {
            return !(args0 is string && (string)args0 == SupportHull.RoleName && format != null && format.StartsWith(UnknownRoleWarning));
        }

        private static bool QuietMany(string format, object[] args)
        {
            return !(args != null && args.Length == 1 && args[0] is string && (string)args[0] == SupportHull.RoleName && format != null && format.StartsWith(UnknownRoleWarning));
        }

        /// <summary>
        /// True when the design differs from the AI's wish only in slots the mod empties: extra or misplaced escort
        /// modules, and the mirror slot of each twin module the design carries (one emptied slot per twin module).
        /// A design without any module never counts as the same: before (until 2026-12-06) any twin module in the wish
        /// excused every empty slot, so new Pack Leader, Small Carrier and Escort designs stayed empty hulls forever.
        /// </summary>
        private static bool SameAfterCleanup(string[] wish, string[] actual)
        {
            int twinsPresent = 0;
            bool any = false;
            foreach (var a in actual)
            {
                if (string.IsNullOrEmpty(a)) continue;
                any = true;
                if (NeedsTwin(a)) twinsPresent++;
            }
            if (!any)
            {
                foreach (var w in wish) if (!string.IsNullOrEmpty(w)) return false;
                return true;
            }
            for (int j = 0; j < wish.Length; j++)
            {
                string w = wish[j] ?? "", a = actual[j] ?? "";
                if (w == a) continue;
                if (a.Length == 0 && w.StartsWith(EscortXml.Prefix)) continue; // an extra escort module, or one on a bigger hull
                if (a.Length == 0 && twinsPresent > 0) { twinsPresent--; continue; } // the mirror slot of a twin module
                return false;
            }
            return true;
        }

        private static readonly string[][] EscortFirst =
        {
            new[] { "energyAttackerSupport", EscortXml.Prefix + "EnergyAlly" },
            new[] { "projectileAttackerSupport", EscortXml.Prefix + "KineticAlly" },
            new[] { "defenserShieldSupport", EscortXml.Prefix + "ShieldRechargeAlly" },
            new[] { "defenserHullSupport", EscortXml.Prefix + "HullRechargeAlly" },
            new[] { "tractorBeam", EscortXml.Prefix + "AccuracyAlly" },
        };

        private static void AfterCreate(object __instance)
        {
            try
            {
                var t = __instance.GetType();
                foreach (var e in EscortFirst)
                {
                    var f = t.GetField(e[0], BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
                    var list = f != null ? f.GetValue(__instance) as string[] : null;
                    if (list == null || System.Array.IndexOf(list, e[1]) >= 0) continue;
                    var longer = new string[list.Length + 1];
                    longer[0] = e[1];
                    System.Array.Copy(list, 0, longer, 1, list.Length);
                    f.SetValue(__instance, longer);
                }
            }
            catch (System.Exception ex) { Plugin.Log.LogWarning("AiModules: " + ex.Message); }
        }

        // ------------------------------------------------------------------ AI designs: twin slots emptied

        internal static bool NeedsTwin(string module)
        {
            if (string.IsNullOrEmpty(module)) return false;
            if (module.StartsWith(EscortXml.Prefix) && !module.StartsWith(EscortXml.SummaryPrefix)) return true;
            if (module.StartsWith(Emp.Prefix) || ShipModsXml.IsSmallHangar(module) || ShieldRecharge.IsModule(module)) return true; // repair bots: only their small-hull copies
            ShipModsXml.Kind k; int tier;
            return ShipModsXml.Parse(module, out k, out tier) && k.Twin;
        }

        [HarmonyPatch(typeof(DepartmentOfDefense), "CreateShipDesignPreprocessor")]
        private static class EmptyTwins
        {
            private static bool Prefix(DepartmentOfDefense __instance, OrderCreateShipDesign order, ref bool __result)
            {
                try
                {
                    var empire = __instance.Empire as Empire;
                    if (empire == null || !empire.IsControlledByAI || order == null || order.Layout == null || order.Layout.Slots == null) return true;
                    var slots = order.Layout.Slots;
                    int emptied = 0;
                    // one escort module per ship (only one works): the AI's lists put one in every support slot
                    bool escortSeen = false;
                    foreach (var s in slots)
                    {
                        if (s == null || s.ModuleDefinition == null) continue;
                        string mn = s.ModuleDefinition.Name.ToString();
                        if (!mn.StartsWith(EscortXml.Prefix) || mn.StartsWith(EscortXml.SummaryPrefix)) continue;
                        if (escortSeen) { s.UnbindModule(true); emptied++; }
                        escortSeen = true;
                    }
                    // escort modules work on small hulls only (the AI's own module filter does not check that)
                    HullDefinition hull = null;
                    var hulls = Amplitude.Unity.Framework.Databases.GetDatabase<HullDefinition>();
                    bool small = hulls != null && hulls.TryGetValue(order.HullName, out hull) && hull != null && hull.Size.ToString() == "ShipSizeSmall";
                    if (!small)
                        foreach (var s in slots)
                            if (s != null && s.ModuleDefinition != null && s.ModuleDefinition.Name.ToString().StartsWith(EscortXml.Prefix)) { s.UnbindModule(true); emptied++; }
                    foreach (var s in slots)
                    {
                        if (s == null || s.ModuleDefinition == null || s.Definition == null || s.SectionDefinition == null) continue;
                        if (!NeedsTwin(s.ModuleDefinition.Name.ToString())) continue;
                        string slot = s.Definition.Name.ToString(), sec = s.SectionDefinition.Name.ToString();
                        string mirror = HullRulesXml.MirrorSection(sec) ?? sec;
                        bool isCopy = slot.EndsWith(HullRulesXml.CopySuffix);
                        string twin = isCopy ? slot.Substring(0, slot.Length - HullRulesXml.CopySuffix.Length) : slot + HullRulesXml.CopySuffix;
                        foreach (var o in slots)
                            if (o != null && o != s && o.ModuleDefinition != null && o.Definition != null && o.SectionDefinition != null &&
                                o.SectionDefinition.Name.ToString() == mirror && o.Definition.Name.ToString() == twin)
                            {
                                o.UnbindModule(true);
                                emptied++;
                            }
                    }
                    string logKey = order.UserName + "|" + emptied;
                    if (emptied > 0 && logged.Add(logKey)) Plugin.Log.LogInfo("AiModules: AI design " + order.UserName + ": " + emptied + " slot(s) emptied (extra escort modules, twins of escort / twin modules, escort modules on bigger hulls)");
                    // the AI asks again whenever its wish differs from what it got: after the changes above that is
                    // often the same design as the current revision. Skip it instead of adding one revision per turn.
                    if (SameAsCurrent(__instance, order))
                    {
                        AiModules.skipped++;
                        if (AiModules.skipped == 1) Plugin.Log.LogInfo("AiModules: AI redesigns identical to the current revision are skipped (count in the DESIGNS line)");
                        __result = false;
                        return false;
                    }
                }
                catch (System.Exception e) { Plugin.Log.LogWarning("AiModules: twins: " + e.Message); }
                return true;
            }

            private static readonly HashSet<string> logged = new HashSet<string>(); // each design's message once

            private static bool SameAsCurrent(DepartmentOfDefense dod, OrderCreateShipDesign order)
            {
                if (order.Model == ShipDesign.ModelInvalid || dod.AvailableShipDesigns == null) return false;
                var current = DepartmentOfDefense.GetShipDesignByModel(dod.AvailableShipDesigns, order.Model);
                if (current == null || current.Layout == null || current.Layout.Slots == null || current.Hull == null || current.Role == null) return false;
                if (current.Hull.Name.ToString() != order.HullName.ToString() || current.Role.Name.ToString() != order.RoleName.ToString()) return false;
                var a = current.Layout.Slots;
                var b = order.Layout.Slots;
                if (a.Count != b.Count) return false;
                for (int i = 0; i < a.Count; i++)
                {
                    var ma = a[i] != null ? a[i].ModuleDefinition : null;
                    var mb = b[i] != null ? b[i].ModuleDefinition : null;
                    if ((ma == null) != (mb == null)) return false;
                    if (ma != null && ma.Name != mb.Name) return false;
                }
                return true;
            }
        }
    }
}
