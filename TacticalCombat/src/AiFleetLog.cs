using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Text;
using HarmonyLib;

namespace TacticalCombat
{
    /// <summary>
    /// Read-only log of what the AI empires build (AiFleets.md, stage 1). Changes no behaviour.
    ///  - AI side: after the AI's fleet plan job (ComputeTaskForceComposition.Compute) the plan is kept per empire as
    ///    text: wanted fleet CP, the (role, CP) slots, and which designs passed the AI's affordability check.
    ///  - Game side: every few turns, at the AI empire's turn start (server), its designs and its fleets are written
    ///    with that plan to BepInEx/TacticalCombat/ai_fleets.txt. Over 2 MB the file is moved to ai_fleets.old.txt.
    /// </summary>
    internal static class AiFleetLog
    {
        private static BepInEx.Configuration.ConfigEntry<bool> enabled;
        private static BepInEx.Configuration.ConfigEntry<int> interval;
        private const long MaxBytes = 2L * 1024 * 1024;

        internal static void Init(BepInEx.Configuration.ConfigFile config)
        {
            enabled = config.Bind("Debug", "AiFleetLog", false,
                "Write what the AI empires build (designs, fleet plan, fleets) to BepInEx/TacticalCombat/ai_fleets.txt every few turns. Read-only, at most 2 MB (plus one older file).");
            interval = config.Bind("Debug", "AiFleetLogEveryTurns", 5, "Turns between two entries of the AI fleet log.");
        }

        private static bool On { get { return enabled != null && enabled.Value; } }

        // ------------------------------------------------------------------ AI side: the fleet plan

        private static readonly Dictionary<int, string> plans = new Dictionary<int, string>();

        /// <summary>From AiModules once the AI assembly is loaded.</summary>
        internal static void Patch(Harmony harmony, Assembly ai)
        {
            try
            {
                var job = ai.GetType("Amplitude.AI.Core.Brain.Strategic.Jobs.GlobalMilitary.ComputeTaskForceComposition");
                var compute = job == null ? null : AccessTools.Method(job, "Compute");
                if (compute == null) { Plugin.Log.LogWarning("AiFleetLog: ComputeTaskForceComposition.Compute not found"); return; }
                harmony.Patch(compute, postfix: new HarmonyMethod(typeof(AiFleetLog), nameof(AfterPlan)) { priority = Priority.Last });
                Plugin.Log.LogInfo("AiFleetLog: watching the AI fleet plans");
            }
            catch (Exception e) { Plugin.Log.LogWarning("AiFleetLog: not patched: " + e.Message); }
        }

        private static void AfterPlan(object __instance)
        {
            if (!On) return;
            try
            {
                var t = Traverse.Create(__instance);
                int empire = t.Property("EmpireIndex").GetValue<int>();
                var military = t.Property("StrategicDataHolder").Property("MilitaryData");
                var pattern = military.Property("TaskForcePattern").GetValue();
                var sb = new StringBuilder();
                object wanted = military.Property("TaskForceMinimumCommandPoint").GetValue();
                sb.Append("  AI plan: wanted fleet CP ").Append(Num(Traverse.Create(wanted).Field("Value").GetValue()))
                  .Append(", main enemy ").Append(military.Property("BestEnemyIndex").GetValue());
                if (pattern != null)
                {
                    var pt = Traverse.Create(pattern);
                    sb.Append(", plan CP ").Append(Num(pt.Property("FleetCommandPoint").GetValue()))
                      .Append(", plan power ").Append(Num(pt.Property("MilitaryPower").GetValue())).AppendLine();
                    var counts = new SortedDictionary<string, int>();
                    var roles = pt.Property("ShipRoles").GetValue() as IList;
                    if (roles != null)
                        foreach (var r in roles)
                        {
                            var rt = Traverse.Create(r);
                            string key = rt.Property("RoleSpeciality").GetValue() + " " + Num(rt.Property("CommandPoint").GetValue()) + " CP";
                            int c; counts.TryGetValue(key, out c); counts[key] = c + 1;
                        }
                    sb.Append("    slots:");
                    if (counts.Count == 0) sb.Append(" none");
                    foreach (var kv in counts) sb.Append(' ').Append(kv.Value).Append("x ").Append(kv.Key).Append(';');
                    sb.AppendLine();
                }
                else sb.AppendLine();
                var designs = t.Field("designs").GetValue() as IList;
                sb.Append("    designs that passed the AI's cost check:");
                if (designs == null || designs.Count == 0) sb.Append(" none (plan kept from before)");
                else
                    foreach (var d in designs)
                    {
                        var s = Traverse.Create(d).Property("ShipDesignSnapshot");
                        sb.Append(' ').Append(s.Property("Name").GetValue()).Append(" (").Append(s.Property("ShipRole").GetValue())
                          .Append(' ').Append(Num(s.Property("CommandPoints").GetValue())).Append(" CP);");
                    }
                sb.AppendLine();
                lock (plans) plans[empire] = sb.ToString();
            }
            catch (Exception e) { OnceWarn("plan: " + e.Message); }
        }

        // ------------------------------------------------------------------ game side: designs and fleets

        private static readonly Dictionary<int, int> lastTurn = new Dictionary<int, int>(); // empire -> turn written
        private static bool headerDone;

        [HarmonyPatch(typeof(DepartmentOfDefense), "ServerAutoUpgradeUnlockableShipDesigns")]
        private static class TurnStart
        {
            private static void Postfix(DepartmentOfDefense __instance)
            {
                if (!On) return;
                try
                {
                    var empire = __instance.Empire as Empire;
                    if (empire == null || !empire.IsControlledByAI || !(empire is MajorEmpire) || empire.HasBeenEliminated) return;
                    var game = Game.GetGame() as Game;
                    int turn = game != null ? game.Turn : -1;
                    int every = Math.Max(1, interval.Value);
                    if (turn < 0 || turn % every != 0) return;
                    int last;
                    if (lastTurn.TryGetValue(empire.Index, out last) && last == turn) return;
                    if (last > turn) headerDone = false; // an earlier turn: another game was loaded
                    lastTurn[empire.Index] = turn;
                    Write(Describe(empire, __instance, turn));
                }
                catch (Exception e) { OnceWarn("turn: " + e.Message); }
            }
        }

        private static string Describe(Empire empire, DepartmentOfDefense defense, int turn)
        {
            var sb = new StringBuilder();
            string faction = empire.Faction != null ? empire.Faction.Name.ToString() : "?";
            sb.Append("=== Turn ").Append(turn).Append(", empire ").Append(empire.Index).Append(' ').Append(empire.LocalizedName)
              .Append(" (").Append(faction).Append("), max CP per fleet ").Append(MaxFleetCp(defense)).AppendLine();
            string plan;
            lock (plans) plans.TryGetValue(empire.Index, out plan);
            sb.Append(plan ?? "  AI plan: none seen yet this session\n");

            // designs: the newest revision of each model, hidden ones left out
            var newest = new Dictionary<uint, ShipDesign>();
            foreach (var d in defense.AvailableShipDesigns)
            {
                if (d == null || d.Hidden || d.Hull == null) continue;
                ShipDesign have;
                if (!newest.TryGetValue(d.Model, out have) || d.Revision > have.Revision) newest[d.Model] = d;
            }
            sb.Append("  Designs (").Append(newest.Count).AppendLine("):");
            foreach (var d in newest.Values)
                sb.Append("    ").Append(DesignLine(d)).AppendLine();

            // fleets
            var bySize = new SortedDictionary<string, int>();
            int fleets = 0, ships = 0, oldRevisions = 0, capitalsNoEscort = 0, escorts = 0, packLeads = 0;
            var fsb = new StringBuilder();
            foreach (var fleet in defense.Fleets)
            {
                if (fleet == null || fleet.Ships == null || fleet.Ships.Count == 0) continue;
                fleets++;
                float cp = 0f;
                bool capital = false, escort = false;
                var content = new SortedDictionary<string, int>();
                foreach (var ship in fleet.Ships)
                {
                    var d = ship == null ? null : ship.ShipDesign;
                    if (d == null) continue;
                    ships++;
                    cp += ship.GetPropertyValue("CommandPoints");
                    string size = Size(d);
                    int n; bySize.TryGetValue(size, out n); bySize[size] = n + 1;
                    if (size != "Small") capital = true;
                    int kind = EscortKind(d);
                    if (kind == 1) { escort = true; escorts++; }
                    else if (kind == 2) packLeads++;
                    ShipDesign latest;
                    bool old = newest.TryGetValue(d.Model, out latest) && latest.Revision > d.Revision;
                    if (old) oldRevisions++;
                    string key = d.LocalizedName + " r" + d.Revision + (old ? " (old)" : "") + " [" + size + " " + (d.Role != null ? d.Role.Name.ToString() : "?") + "]";
                    content.TryGetValue(key, out n); content[key] = n + 1;
                }
                if (capital && !escort) capitalsNoEscort++;
                fsb.Append("    ").Append(fleet.LocalizedName).Append(": ").Append(fleet.Ships.Count).Append(" ships, ")
                   .Append(Num(cp)).Append(" / ").Append(Num(fleet.MaximumCommandPoints)).Append(" CP:");
                foreach (var kv in content) fsb.Append(' ').Append(kv.Value).Append("x ").Append(kv.Key).Append(';');
                fsb.AppendLine();
            }
            sb.Append("  Fleets (").Append(fleets).Append(", ").Append(ships).Append(" ships; by size:");
            foreach (var kv in bySize) sb.Append(' ').Append(kv.Key).Append(' ').Append(kv.Value);
            sb.Append("; escort ships ").Append(escorts).Append("; pack lead ships ").Append(packLeads).Append("; older revisions ").Append(oldRevisions).Append("; fleets with a capital but no escort module ").Append(capitalsNoEscort).AppendLine("):");
            sb.Append(fsb);
            return sb.ToString();
        }

        private static string DesignLine(ShipDesign d)
        {
            string role = d.Role != null ? d.Role.Name.ToString() : "?";
            float cp = 0f;
            try { if (d.Ship != null) cp = d.Ship.GetPropertyValue("CommandPoints"); } catch { }
            return d.LocalizedName + " r" + d.Revision + " | " + d.Hull.Name + " | " + Size(d) + " | " + role +
                   (cp > 0f ? " | " + Num(cp) + " CP" : "") + " | weapons: " + Families(d, true) + " | other: " + Families(d, false);
        }

        private static string Size(ShipDesign d)
        {
            string s = d.Hull != null ? d.Hull.Size.ToString() : "?";
            return s.StartsWith("ShipSize") ? s.Substring(8) : s;
        }

        /// <summary>Module families of a design with counts: the weapons (by module class) or everything else.</summary>
        private static string Families(ShipDesign d, bool weapons)
        {
            var counts = new SortedDictionary<string, int>();
            try
            {
                if (d.Layout == null) return "-";
                foreach (var m in d.BuildModuleList())
                {
                    if (m == null) continue;
                    bool weapon = m.GetType().Name.Contains("Weapon");
                    if (weapon != weapons) continue;
                    string f = m.Family.ToString();
                    if (string.IsNullOrEmpty(f)) f = m.Name.ToString();
                    int n; counts.TryGetValue(f, out n); counts[f] = n + 1;
                }
            }
            catch { }
            if (counts.Count == 0) return "-";
            var sb = new StringBuilder();
            foreach (var kv in counts) { if (sb.Length > 0) sb.Append(", "); sb.Append(kv.Key); if (kv.Value > 1) sb.Append(" x").Append(kv.Value); }
            return sb.ToString();
        }

        /// <summary>0 none, 1 an escort module (helps a capital), 2 a Pack Lead module.</summary>
        private static int EscortKind(ShipDesign d)
        {
            int kind = 0;
            try
            {
                if (d.Layout == null) return 0;
                foreach (var m in d.BuildModuleList())
                {
                    string f = m == null ? null : m.Family.ToString();
                    if (f == null || !f.StartsWith("ModuleEscort")) continue;
                    if (f.EndsWith("Pack")) kind = Math.Max(kind, 2);
                    else return 1;
                }
            }
            catch { }
            return kind;
        }

        private static int MaxFleetCp(DepartmentOfDefense defense)
        {
            try
            {
                foreach (var f in defense.Fleets) if (f != null) return UnityEngine.Mathf.RoundToInt(f.MaximumCommandPoints);
            }
            catch { }
            return -1;
        }

        // ------------------------------------------------------------------ file

        private static void Write(string text)
        {
            try
            {
                string file = Path.Combine(Plugin.DumpDir, "ai_fleets.txt");
                var info = new FileInfo(file);
                if (info.Exists && info.Length > MaxBytes)
                {
                    string old = Path.Combine(Plugin.DumpDir, "ai_fleets.old.txt");
                    if (File.Exists(old)) File.Delete(old);
                    File.Move(file, old);
                }
                if (!headerDone)
                {
                    headerDone = true;
                    text = "######## " + DateTime.Now.ToString("yyyy-MM-dd HH:mm") + " session, TacticalCombat " + Plugin.Version + Environment.NewLine + text;
                }
                File.AppendAllText(file, text);
            }
            catch (Exception e) { OnceWarn("write: " + e.Message); }
        }

        private static string Num(object v)
        {
            if (v is float) return ((float)v).ToString("0.#", System.Globalization.CultureInfo.InvariantCulture);
            return v == null ? "?" : v.ToString();
        }

        private static readonly HashSet<string> warned = new HashSet<string>();

        private static void OnceWarn(string what)
        {
            lock (warned) { if (!warned.Add(what)) return; }
            Plugin.Log.LogWarning("AiFleetLog: " + what);
        }
    }
}
