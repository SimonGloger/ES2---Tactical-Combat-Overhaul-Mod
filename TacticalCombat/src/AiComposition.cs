using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using System.Text;
using HarmonyLib;

namespace TacticalCombat
{
    /// <summary>
    /// AI empires plan their fleets by composition rules (AiFleets.md, part A, stage 2) instead of "the biggest hull first".
    /// After the AI's own fleet plan job (ComputeTaskForceComposition.Compute) the task force pattern is rebuilt from the
    /// same inputs: the designs that passed the AI's own cost check and the fleet size it wants (TaskForceMinimumCommandPoint).
    ///  - Capitals come in packages: the capital, its escorts (2 per medium, 4 per large) and as many free small ships.
    ///    Packages take turns, two medium for every large one: large, medium attacker, medium support... while a whole
    ///    package fits.
    ///  - The rest is filled with small attackers.
    ///  - Packs (once the Pack Lead design carries a Pack Lead module, AiPackLead): of every 4 free small attackers one
    ///    becomes a Pack Lead (a small Support slot), 3 left over make one more pack (Pack Lead and 2).
    ///  - A package never goes in without its escorts: a capital that does not fit with them is left out.
    /// Everything downstream (building, fleet topping-up, fronts) reads the pattern as before. Behemoths are a special
    /// role outside the pattern and are not touched. Without a usable design set the vanilla pattern stays.
    /// </summary>
    internal static class AiComposition
    {
        private static BepInEx.Configuration.ConfigEntry<bool> enabled;
        internal static bool On { get { return enabled != null && enabled.Value; } }
        internal const int EscortsPerMedium = 2, EscortsPerLarge = 4;

        internal static void Init(BepInEx.Configuration.ConfigFile config)
        {
            enabled = config.Bind("AI", "FleetComposition", true,
                "AI empires plan fleets by composition: capitals with their escorts (2 per medium, 4 per large) and as many free small ships, then small attackers. Off: the game's own plan (biggest hull first).");
        }

        private static Type patternType;

        /// <summary>From AiModules once the AI assembly is loaded; before AiFleetLog, so the log shows the result.</summary>
        internal static void Patch(Harmony harmony, Assembly ai)
        {
            try
            {
                var job = ai.GetType("Amplitude.AI.Core.Brain.Strategic.Jobs.GlobalMilitary.ComputeTaskForceComposition");
                patternType = ai.GetType("Amplitude.AI.Core.Snapshots.ShipPattern");
                var compute = job == null ? null : AccessTools.Method(job, "Compute");
                if (compute == null || patternType == null) { Plugin.Log.LogWarning("AiComposition: AI types not found"); return; }
                var post = new HarmonyMethod(typeof(AiComposition), nameof(AfterPlan)) { priority = Priority.First };
                harmony.Patch(compute, postfix: post);
                Plugin.Log.LogInfo("AiComposition: AI fleets are planned by composition rules");
            }
            catch (Exception e) { Plugin.Log.LogWarning("AiComposition: not patched: " + e.Message); }
        }

        private class Kind
        {
            public object Role; public float Cp; public float Off, Def; public bool PackLead, CarrierLead, SmallCarrier;
        }

        private static readonly Dictionary<int, string> lastPlan = new Dictionary<int, string>();

        private static void AfterPlan(object __instance)
        {
            if (enabled == null || !enabled.Value) return;
            try
            {
                var t = Traverse.Create(__instance);
                var designs = t.Field("designs").GetValue() as IList;
                if (designs == null || designs.Count == 0) return; // vanilla kept the last plan
                var military = t.Property("StrategicDataHolder").Property("MilitaryData");
                var pattern = military.Property("TaskForcePattern").GetValue();
                var roles = pattern == null ? null : Traverse.Create(pattern).Property("ShipRoles").GetValue() as IList;
                if (roles == null) return;
                object wanted = military.Property("TaskForceMinimumCommandPoint").GetValue();
                float budget = Convert.ToSingle(Traverse.Create(wanted).Field("Value").GetValue());
                if (budget < 1f) return;

                // the first design of each kind, as vanilla picks them
                Kind large = null, medAtt = null, medSup = null, escort = null, small = null;
                object escortData = null, packData = null, supportData = null;
                foreach (var d in designs)
                {
                    var s = Traverse.Create(d).Property("ShipDesignSnapshot");
                    var snap = s.GetValue();
                    bool packLead = AiPackLead.IsPackLeadSnapshot(snap);
                    if (packLead)
                    {
                        if (packData == null && AiPackLead.HasPackModule(snap) && !AiVariants.IsCarrierLeadSnapshot(snap)) packData = d;
                        continue; // never a kind of its own: it fills small Support slots (packs)
                    }
                    if (AiVariants.IsVariantSnapshot(snap)) continue; // variants are drawn per ship (AiVariants), the kind is the vanilla design
                    var k = new Kind
                    {
                        Role = s.Property("ShipRole").GetValue(),
                        Cp = Convert.ToSingle(s.Property("CommandPoints").GetValue()),
                        Off = Convert.ToSingle(s.Property("OffensiveMilitaryPower").GetValue()),
                        Def = Convert.ToSingle(s.Property("DefensiveMilitaryPower").GetValue()),
                    };
                    string role = k.Role.ToString();
                    if (k.Cp <= 0f) continue;
                    if (k.Cp >= 5f) { if (large == null || k.Cp > large.Cp) large = k; }
                    else if (k.Cp >= 2f)
                    {
                        if (role == "Attacker") { if (medAtt == null) medAtt = k; }
                        else if (medSup == null) medSup = k;
                    }
                    else if (role == "Attacker") { if (small == null) small = k; }
                    else
                    {
                        if (escort == null) escort = k;
                        if (supportData == null) supportData = d;
                        if (escortData == null && s.Property("Role").GetValue<string>() == SupportHull.RoleName) escortData = d;
                    }
                }
                var freeSmall = small ?? escort;   // a free small ship: an attacker, else a small support ship
                var escortKind = escort ?? small;  // an escort: the small support (Escort-class) ship, else an attacker
                if (large == null && medAtt == null && medSup == null && freeSmall == null) return;

                var plan = new List<Kind>();
                float rem = budget;
                // capital packages, taking turns
                // two medium ships for every large one: large, medium attacker, medium support (or two of whichever
                // medium kind the empire has)
                var cycle = new List<Kind>();
                if (large != null) cycle.Add(large);
                if (medAtt != null) cycle.Add(medAtt);
                if (medSup != null) cycle.Add(medSup);
                if (large != null && (medAtt == null) != (medSup == null)) cycle.Add(medAtt ?? medSup);
                int i = 0, misses = 0;
                while (cycle.Count > 0 && misses < cycle.Count)
                {
                    var cap = cycle[i % cycle.Count];
                    i++;
                    int escorts = escortKind == null ? 0 : (cap.Cp >= 5f ? EscortsPerLarge : EscortsPerMedium);
                    int free = freeSmall == null ? 0 : escorts;
                    float cost = cap.Cp + escorts * (escortKind != null ? escortKind.Cp : 0f) + free * (freeSmall != null ? freeSmall.Cp : 0f);
                    if (cost > rem) { misses++; continue; }
                    misses = 0;
                    plan.Add(cap);
                    for (int e = 0; e < escorts; e++) plan.Add(escortKind);
                    for (int f = 0; f < free; f++) plan.Add(freeSmall);
                    rem -= cost;
                }
                // fill: small attackers (or medium attackers when the empire has no small design)
                var fill = freeSmall ?? medAtt;
                while (fill != null && rem >= fill.Cp) { plan.Add(fill); rem -= fill.Cp; }
                if (plan.Count == 0) return;

                // packs: among the free small attackers, a Pack Lead (a small Support slot) and 2-3 packmates
                int escortsPlanned = 0, packs = 0;
                if (packData != null && small != null && escort != null)
                {
                    int freeAttackers = 0;
                    foreach (var k in plan) if (k == small) freeAttackers++;
                    foreach (var k in plan) if (k == escort) escortsPlanned++;
                    if (escortKind != escort) escortsPlanned = 0;
                    packs = freeAttackers / 4 + (freeAttackers % 4 == 3 ? 1 : 0);
                    var lead = new Kind { Role = escort.Role, Cp = escort.Cp, Off = escort.Off, Def = escort.Def, PackLead = true };
                    for (int p = 0, j = 0; p < packs && j < plan.Count; j++)
                        if (plan[j] == small && lead.Cp == small.Cp) { plan[j] = lead; p++; }
                }
                int empireIndex = t.Property("EmpireIndex").GetValue<int>();

                // carrier packs: some packs become a Carrier Pack Leader and up to 3 Small Carriers (small Support
                // slots), by the enemy-weighted share of carriers among the small pack kinds (AiVariants)
                int carrierPacks = 0, carriers = 0;
                if (packs > 0)
                {
                    int enemy = -1;
                    try { enemy = Convert.ToInt32(military.Property("BestEnemyIndex").GetValue()); } catch { }
                    float carrierShare = AiVariants.CarrierPackShare(empireIndex, enemy, designs);
                    if (carrierShare > 0f)
                    {
                        var game = Game.GetGame() as Game;
                        int turn = game != null ? game.Turn : 0;
                        var rnd = new Random(empireIndex * 7919 + turn / 10); // the same plan for 10 turns
                        var cl = new Kind { Role = escort.Role, Cp = escort.Cp, Off = escort.Off, Def = escort.Def, PackLead = true, CarrierLead = true };
                        var sc = new Kind { Role = escort.Role, Cp = escort.Cp, Off = escort.Off, Def = escort.Def, SmallCarrier = true };
                        for (int j = 0; j < plan.Count; j++)
                        {
                            if (!plan[j].PackLead || plan[j].CarrierLead || rnd.NextDouble() >= carrierShare) continue;
                            plan[j] = cl;
                            carrierPacks++;
                            for (int m = 0, x = 0; m < 3 && x < plan.Count; x++)
                                if (plan[x] == small) { plan[x] = sc; m++; carriers++; }
                        }
                    }
                }
                int weaponPacks = packs - carrierPacks;
                float share = packs + escortsPlanned > 0 ? packs / (float)(packs + escortsPlanned) : 0f;
                AiPackLead.SetChoice(empireIndex, escortData ?? supportData, packs > 0 ? packData : null, share,
                    new[] { escortsPlanned, weaponPacks, carrierPacks, carriers });

                roles.Clear();
                float power = 0f, offensive = 0f;
                foreach (var k in plan)
                {
                    roles.Add(Activator.CreateInstance(patternType, k.Role, k.Cp));
                    power += k.Off + k.Def;
                    offensive += k.Off;
                }
                var pt = Traverse.Create(pattern);
                pt.Property("MilitaryPower").SetValue(power);
                pt.Property("OffensiveMilitaryPower").SetValue(offensive);

                int empire = empireIndex;
                string text = Describe(plan, budget);
                bool changed;
                lock (lastPlan) { string old; changed = !lastPlan.TryGetValue(empire, out old) || old != text; lastPlan[empire] = text; }
                if (changed) Plugin.Log.LogInfo("AiComposition: empire " + empire + " plans " + text);
            }
            catch (Exception e) { OnceWarn(e.GetType().Name + ": " + e.Message); }
        }

        private static string Describe(List<Kind> plan, float budget)
        {
            var counts = new SortedDictionary<string, int>();
            float cp = 0f;
            foreach (var k in plan)
            {
                string key = k.CarrierLead ? "Carrier Pack Lead " + k.Cp : k.PackLead ? "Pack Lead " + k.Cp : k.SmallCarrier ? "Small Carrier " + k.Cp : k.Role + " " + k.Cp;
                int n; counts.TryGetValue(key, out n); counts[key] = n + 1;
                cp += k.Cp;
            }
            var sb = new StringBuilder();
            foreach (var kv in counts) sb.Append(kv.Value).Append("x ").Append(kv.Key).Append("; ");
            sb.Append("(").Append(cp).Append(" of ").Append(budget).Append(" CP)");
            return sb.ToString();
        }

        private static bool warned;
        private static void OnceWarn(string what)
        {
            if (warned) return;
            warned = true;
            Plugin.Log.LogWarning("AiComposition: " + what);
        }
    }
}
