using System.Collections.Generic;
using Amplitude;
using Amplitude.Unity.Framework;
using Amplitude.Unity.Simulation;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace TacticalCombat
{
    /// <summary>
    /// Phase 3: turn the vanilla sequence (Arrival, 3 x 40 s battle, Report) into Arrival, N x D s battle, Report.
    ///
    /// The sequence definition is rewritten in memory once the game databases are loaded (no data files are
    /// touched). Consequences handled here:
    ///  - GroupPhase1..3 descriptors (end-of-phase repairs and per-phase report stats) are put on 3 of the N
    ///    phases, spread evenly, so repair strength over a battle stays as in vanilla.
    ///  - Vanilla flotilla paths have one sub-curve per vanilla phase (5). Their middle sub-curves are stretched
    ///    over all battle phases, so enemies still fly their whole vanilla route, just over N phases.
    ///  - The per-phase "current range" label (FlotillaRange descriptor) comes from the battle-plan match table,
    ///    which only covers 3 phases. It is now derived from the real distance to the nearest enemy.
    /// </summary>
    internal static class PhaseSetup
    {
        private static ConfigEntry<int> battlePhases;
        private static ConfigEntry<float> battlePhaseDuration;
        private static ConfigEntry<bool> rangeLabelFromDistance;
        private static readonly HashSet<EncounterSequenceDefinition> rewritten = new HashSet<EncounterSequenceDefinition>();
        private static int lastPollFrame = -1000;

        /// <summary>Cheap periodic check from Plugin.Update.</summary>
        internal static void Poll()
        {
            int frame = Time.frameCount;
            if (frame - lastPollFrame < 30) return;
            lastPollFrame = frame;
            FixRegistryStatics();
            TryApply();
        }

        /// <summary>
        /// Patching ServerEncounter and Encounter at plugin load runs their static constructors before the game
        /// registry is loaded, so values they read from the registry come out empty/zero:
        ///  - ServerEncounter.encounterSequenceName (battle fails to load)
        ///  - Encounter.BattleScale (x20 scale for every range band and formation offset: 0 means no weapon is
        ///    ever in range and all ships of a flotilla sit on one point)
        /// Re-read them once the registry has them.
        /// </summary>
        internal static void FixRegistryStatics()
        {
            if (StaticString.IsNullOrEmpty(ServerEncounter.encounterSequenceName))
            {
                string name = null;
                try { name = Amplitude.Unity.Runtime.Runtime.Registry.GetValue<string>("Gameplay/Encounter/BattleSequenceName"); }
                catch { }
                if (!string.IsNullOrEmpty(name))
                {
                    ServerEncounter.encounterSequenceName = name;
                    Plugin.Log.LogInfo("Registry fix: battle sequence name set to " + name);
                }
            }
            if (Encounter.BattleScale <= 0.0001f)
            {
                float scale = 0f;
                try { scale = Amplitude.Unity.Runtime.Runtime.Registry.GetValue<float>("Gameplay/Encounter/BattleScale"); }
                catch { }
                if (scale > 0f)
                {
                    Encounter.BattleScale = scale;
                    Plugin.Log.LogInfo("Registry fix: Encounter.BattleScale set to " + scale);
                }
            }
        }

        [HarmonyPatch(typeof(ServerEncounter), nameof(ServerEncounter.CreateEncounterController))]
        private static class BeforeBattle
        {
            private static void Prefix()
            {
                FixRegistryStatics();
                if (StaticString.IsNullOrEmpty(ServerEncounter.encounterSequenceName))
                {
                    ServerEncounter.encounterSequenceName = "DefaultSequence";
                    Plugin.Log.LogInfo("Registry fix: battle sequence name defaulted to DefaultSequence");
                }
                if (Encounter.BattleScale <= 0.0001f)
                {
                    Encounter.BattleScale = 20f;
                    Plugin.Log.LogWarning("Registry fix: BattleScale unreadable, defaulted to 20");
                }
                TryApply();
            }
        }

        [HarmonyPatch(typeof(RealizationEventController), "Start")]
        private static class BeforeDirector
        {
            private static void Prefix() { TryApply(); }
        }

        internal static void Init(ConfigFile config)
        {
            battlePhases = config.Bind("Phases", "BattlePhases", 10, "Number of battle phases (turns). Vanilla is 3.");
            battlePhaseDuration = config.Bind("Phases", "BattlePhaseDurationSeconds", 15f, "Length of each battle phase in seconds. Vanilla is 40.");
            rangeLabelFromDistance = config.Bind("Phases", "RangeLabelFromDistance", true,
                "Set each flotilla's per-phase range band (short/medium/long, used by some battle-plan bonuses and the report) " +
                "from the real distance to the nearest enemy at phase start, instead of the battle-plan table.");
        }

        private static readonly FastInvokeHandler setPhases =
            MethodInvoker.GetHandler(AccessTools.PropertySetter(typeof(EncounterSequenceDefinition), "Phases"));
        private static readonly FastInvokeHandler setName =
            MethodInvoker.GetHandler(AccessTools.PropertySetter(typeof(EncounterPhaseDefinition), "Name"));
        private static readonly FastInvokeHandler setDuration =
            MethodInvoker.GetHandler(AccessTools.PropertySetter(typeof(EncounterPhaseDefinition), "Duration"));
        private static readonly FastInvokeHandler setIsBattle =
            MethodInvoker.GetHandler(AccessTools.PropertySetter(typeof(EncounterPhaseDefinition), "IsBattlePhase"));

        /// <summary>
        /// Rewrites every sequence definition that is not rewritten yet. The game reloads its databases (e.g. when
        /// a game is started or loaded), which replaces our rewritten definitions with fresh vanilla ones, so this
        /// is polled regularly and also called right before a battle and the camera director read the sequence.
        /// </summary>
        internal static void TryApply()
        {
            IDatabase<EncounterSequenceDefinition> db;
            try { db = Databases.GetDatabase<EncounterSequenceDefinition>(); }
            catch { return; } // services not up yet
            if (db == null) return;
            EncounterSequenceDefinition[] all;
            try { all = db.GetValues(); }
            catch { return; }
            if (all == null || all.Length == 0) return;

            int n = Mathf.Clamp(Inertia.On ? Inertia.BattlePhases : battlePhases.Value, 1, 30);
            double duration = Mathf.Max(1f, battlePhaseDuration.Value);
            foreach (var seq in all)
            {
                if (seq == null || seq.Phases == null || rewritten.Contains(seq)) continue;
                rewritten.Add(seq);
                var old = seq.Phases;
                var battle = new List<EncounterPhaseDefinition>();
                foreach (var p in old) if (p.IsBattlePhase) battle.Add(p);
                if (old.Length < 3 || battle.Count == 0 || old[0].IsBattlePhase || old[old.Length - 1].IsBattlePhase)
                {
                    Plugin.Log.LogWarning("PhaseSetup: sequence " + seq.Name + " has an unexpected layout, left unchanged");
                    continue;
                }

                var phases = new EncounterPhaseDefinition[n + 2];
                phases[0] = old[0];
                phases[n + 1] = old[old.Length - 1];
                for (int k = 1; k <= n; k++)
                {
                    var p = new EncounterPhaseDefinition();
                    setName(p, (StaticString)("Battle" + k.ToString("00")));
                    setDuration(p, duration);
                    setIsBattle(p, true);
                    p.XmlSerializableSimulationDescriptorReferences = new SimulationDescriptorReference[0];
                    phases[k] = p;
                }
                // Vanilla battle phase j's descriptors (GroupPhase{j}) go on battle phase round(n*j/count).
                for (int j = 1; j <= battle.Count; j++)
                {
                    int k = Mathf.Clamp(Mathf.RoundToInt((float)n * j / battle.Count), 1, n);
                    var refs = battle[j - 1].XmlSerializableSimulationDescriptorReferences;
                    if (refs != null && refs.Length > 0)
                    {
                        var merged = new List<SimulationDescriptorReference>(phases[k].XmlSerializableSimulationDescriptorReferences);
                        merged.AddRange(refs);
                        phases[k].XmlSerializableSimulationDescriptorReferences = merged.ToArray();
                    }
                }
                // Wrap explicitly: an EncounterPhaseDefinition[] would otherwise be taken AS the params object[].
                setPhases(seq, new object[] { phases });
                if (seq.Phases == null || seq.Phases.Length != phases.Length || seq.Phases[1] != phases[1])
                {
                    Plugin.Log.LogError("PhaseSetup: rewriting " + seq.Name + " failed, restoring the original phases");
                    setPhases(seq, new object[] { old });
                    continue;
                }

                var desc = new System.Text.StringBuilder();
                for (int k = 0; k < phases.Length; k++)
                {
                    var r = phases[k].XmlSerializableSimulationDescriptorReferences;
                    desc.Append(k == 0 ? "" : ", ").Append(phases[k].Name).Append(' ').Append(phases[k].Duration.ToString("0.#")).Append('s');
                    if (r != null && r.Length > 0) desc.Append('[').Append(r[0].Name).Append(']');
                }
                Plugin.Log.LogInfo("PhaseSetup: sequence " + seq.Name + " -> " + desc);
            }
        }

        // ------------------------------------------------------------------ stretch vanilla paths over N phases

        [HarmonyPatch(typeof(EncounterFlotillaMotionController), nameof(EncounterFlotillaMotionController.SetPathStepDurations))]
        private static class StretchPaths
        {
            private static void Prefix(EncounterFlotillaMotionController __instance, ref double[] pathStepDurations)
            {
                if (pathStepDurations == null || __instance.PathInterpolation == null) return;
                int subCurves = __instance.PathInterpolation.SubCurves.Length;
                int phases = pathStepDurations.Length;
                if (subCurves >= phases || subCurves < 3 || phases < 3) return;
                // first sub-curve = arrival, last = report, the ones in between share all battle phases evenly
                var remapped = new double[subCurves];
                remapped[0] = pathStepDurations[0];
                remapped[subCurves - 1] = pathStepDurations[phases - 1];
                double battleTotal = 0.0;
                for (int i = 1; i < phases - 1; i++) battleTotal += pathStepDurations[i];
                for (int i = 1; i < subCurves - 1; i++) remapped[i] = battleTotal / (subCurves - 2);
                pathStepDurations = remapped;
            }
        }

        // ------------------------------------------------------------------ range band from real distance

        private static readonly StaticString FlotillaRangeType = "FlotillaRange";

        internal static string RangeBandName(float distance)
        {
            IDatabase<EncounterTargetingRangeDefinition> db = Databases.GetDatabase<EncounterTargetingRangeDefinition>();
            if (db == null) return null;
            string longest = null;
            float longestMax = -1f;
            foreach (var def in db.GetValues())
            {
                if (def.Hidden) continue;
                if (def.IsInRange(distance, Encounter.BattleScale)) return def.Name;
                if (def.MaxValue > longestMax) { longestMax = def.MaxValue; longest = def.Name; }
            }
            return longest; // beyond every band: treat as the longest
        }

        [HarmonyPatch(typeof(BattleSimulationFlotilla), nameof(BattleSimulationFlotilla.PhaseStart))]
        private static class RangeLabel
        {
            private static void Postfix(BattleSimulationFlotilla __instance, BattleSimulation simulation)
            {
                if (!rangeLabelFromDistance.Value || simulation == null || simulation.Groups == null) return;
                if (__instance.Status != EncounterEntityStatus.Alive) return;
                var phases = simulation.ServerEncounter.EncounterController.EncounterSequenceDefinition.Phases;
                int phase = simulation.CurrentPhaseIndex;
                if (phase < 0 || phase >= phases.Length || !phases[phase].IsBattlePhase) return;

                Vector3 me;
                Quaternion rot;
                __instance.GetPositionAndRotationAtTime(simulation.CurrentTime, out me, out rot);
                float best = float.MaxValue;
                foreach (var g in simulation.Groups)
                {
                    if (g == null || g.Flotillas == null || g.EncounterEntityGUID == __instance.GroupEncounterGUID) continue;
                    foreach (var f in g.Flotillas)
                    {
                        if (f == null || f.Status != EncounterEntityStatus.Alive) continue;
                        Vector3 p;
                        Quaternion r;
                        f.GetPositionAndRotationAtTime(simulation.CurrentTime, out p, out r);
                        float d = Vector3.Distance(new Vector3(p.x, 0f, p.z), new Vector3(me.x, 0f, me.z));
                        if (d < best) best = d;
                    }
                }
                if (best == float.MaxValue) return;
                string band = RangeBandName(best);
                if (band == null) return;

                IDatabase<SimulationDescriptor> descriptors = Databases.GetDatabase<SimulationDescriptor>();
                SimulationDescriptor wanted;
                if (descriptors == null || !descriptors.TryGetValue("FlotillaRange" + band, out wanted)) return;
                SimulationDescriptor current = __instance.GetDescriptorFromType(FlotillaRangeType);
                if (current == wanted) return;
                if (current != null) __instance.RemoveDescriptor(current, simulation);
                __instance.AddDescriptor(wanted, simulation);
            }
        }
    }
}
