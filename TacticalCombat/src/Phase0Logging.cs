using System;
using System.Collections.Generic;
using System.Text;
using Amplitude.Math;
using Amplitude.Unity.Simulation;
using HarmonyLib;
using UnityEngine;

namespace TacticalCombat
{
    /// <summary>
    /// Phase 0: read-only instrumentation. Nothing here changes game behaviour.
    /// Answers: in what order do server states run, does the server compute phases
    /// ahead of the client replay, what does a phase report contain, what do the
    /// flotilla paths look like, and which ship stats are available.
    /// </summary>
    internal static class Phase0Logging
    {
        private static readonly HashSet<string> setupDumped = new HashSet<string>();

        internal static string Key(ServerEncounter se)
        {
            return se == null ? "unknown" : se.EncounterGUID.ToString();
        }

        internal static string Stamp()
        {
            return string.Format("[frame {0} t={1:0.000}s]", Time.frameCount, Time.realtimeSinceStartup);
        }

        // ---------------------------------------------------------------- server state machine

        [HarmonyPatch(typeof(ServerEncounterState), nameof(ServerEncounterState.Begin))]
        private static class ServerStateBegin
        {
            private static void Postfix(ServerEncounterState __instance, object[] parameters)
            {
                try
                {
                    string args = parameters == null ? "" : string.Join(", ", Array.ConvertAll(parameters, p => p == null ? "null" : p.ToString()));
                    string line = Stamp() + " SERVER STATE -> " + __instance.GetType().Name + " (" + args + ")";
                    Plugin.Log.LogInfo(line);
                    Plugin.Dump(Key(__instance.ServerEncounter), line);
                }
                catch (Exception e) { Plugin.Log.LogWarning("ServerStateBegin: " + e.Message); }
            }
        }

        // ---------------------------------------------------------------- server phase report

        [HarmonyPatch(typeof(BattleSimulation), nameof(BattleSimulation.FillEncounterReport))]
        private static class FillReport
        {
            private static void Postfix(BattleSimulation __instance, EncounterPhaseReport report)
            {
                if (!Plugin.DumpsOn) return; // the report text is large: only built for the dump files
                try
                {
                    string key = Key(__instance.ServerEncounter);
                    if (setupDumped.Add(key))
                    {
                        Plugin.Dump(key, DumpSetup(__instance));
                    }
                    var sb = new StringBuilder();
                    sb.AppendLine(Stamp() + " SERVER FILLED REPORT phase=" + report.PhaseIndex +
                                  " instructions=" + report.Instructions.Count + " last=" + report.IsLastPhase);
                    sb.AppendLine(DumpShipPositions(__instance, "end of phase " + report.PhaseIndex));
                    sb.AppendLine(report.Display());
                    Plugin.Dump(key, sb.ToString());
                    Plugin.Log.LogInfo(Stamp() + " report phase " + report.PhaseIndex + " -> " + report.Instructions.Count + " instructions");
                }
                catch (Exception e) { Plugin.Log.LogWarning("FillReport: " + e); }
            }
        }

        // ---------------------------------------------------------------- client receipt

        [HarmonyPatch(typeof(Encounter), nameof(Encounter.OnPhaseReportReceived))]
        private static class ClientReceived
        {
            private static void Postfix(Encounter __instance, EncounterPhaseReport phaseReport)
            {
                try
                {
                    string line = Stamp() + " CLIENT RECEIVED phase=" + phaseReport.PhaseIndex +
                                  " duration=" + phaseReport.PhaseDuration + " last=" + phaseReport.IsLastPhase;
                    Plugin.Log.LogInfo(line);
                    Plugin.Dump(__instance.GUID.ToString(), line);
                }
                catch (Exception e) { Plugin.Log.LogWarning("ClientReceived: " + e.Message); }
            }
        }

        // ---------------------------------------------------------------- dump helpers

        private static string DumpSetup(BattleSimulation sim)
        {
            var sb = new StringBuilder();
            sb.AppendLine("==================== BATTLE SETUP " + Stamp());
            var seq = sim.ServerEncounter.EncounterController.EncounterSequenceDefinition;
            for (int i = 0; i < seq.Phases.Length; i++)
            {
                var p = seq.Phases[i];
                double d = sim.PhasesDuration != null && i < sim.PhasesDuration.Length ? sim.PhasesDuration[i] : double.NaN;
                sb.AppendLine(string.Format("  phase[{0}] {1} xmlDuration={2} simDuration={3} battle={4}", i, p.Name, p.Duration, d, p.IsBattlePhase));
            }

            for (int g = 0; g < sim.Groups.Length; g++)
            {
                var group = sim.Groups[g];
                sb.AppendLine(string.Format("GROUP {0} role={1} play={2} flotillas={3}",
                    g, group.Role, group.PlayDefinition == null ? "null" : group.PlayDefinition.Name.ToString(), group.Flotillas.Length));
                foreach (var flotilla in group.Flotillas)
                {
                    sb.AppendLine(string.Format("  FLOTILLA idx={0} spawnPhase={1} ships={2} trajectory={3}",
                        flotilla.FlotillaIndex, flotilla.SpawnPhaseIndex, flotilla.Ships.Length,
                        flotilla.Trajectory == null ? "null" : flotilla.Trajectory.Definition.Name.ToString()));
                    DumpPath(sb, flotilla.Trajectory == null ? null : flotilla.Trajectory.BezierPath);
                    if (flotilla.MotionController != null && flotilla.MotionController.PathStepsDuration != null)
                    {
                        sb.AppendLine("    pathStepDurations=" + string.Join(",", Array.ConvertAll(flotilla.MotionController.PathStepsDuration, x => x.ToString("0.##"))));
                    }
                    foreach (var ship in flotilla.Ships)
                    {
                        sb.AppendLine("    SHIP " + ship.ShipEncounterGUID + " state=" + ship.State);
                        DumpSimulationObject(sb, ship.SimulationObject, "      ", 0);
                    }
                }
            }
            return sb.ToString();
        }

        private static void DumpPath(StringBuilder sb, BezierPathDetailedInterpolation path)
        {
            if (path == null) { sb.AppendLine("    path: null"); return; }
            sb.AppendLine(string.Format("    path: length={0:0.0} controlPoints={1} subCurves={2}",
                path.CurveLength, path.ControlPoints == null ? 0 : path.ControlPoints.Count,
                path.SubCurves == null ? 0 : path.SubCurves.Length));
            if (path.ControlPoints != null)
            {
                foreach (var cp in path.ControlPoints)
                    sb.AppendLine(string.Format("      cp ({0:0.0}, {1:0.0}, {2:0.0})", cp.X, cp.Y, cp.Z));
            }
            if (path.SubCurves != null)
            {
                for (int i = 0; i < path.SubCurves.Length; i++)
                    sb.AppendLine(string.Format("      sub[{0}] length={1:0.0}", i, path.SubCurves[i].CurveLength));
            }
        }

        private static string DumpShipPositions(BattleSimulation sim, string label)
        {
            var sb = new StringBuilder();
            sb.AppendLine("  positions (" + label + "), sim time now " + sim.CurrentPhaseStartTime.ToString("0.0") + ":");
            foreach (var group in sim.Groups)
                foreach (var flotilla in group.Flotillas)
                    foreach (var ship in flotilla.Ships)
                        sb.AppendLine(string.Format("    g{0} f{1} {2} pos={3} state={4}",
                            Array.IndexOf(sim.Groups, group), flotilla.FlotillaIndex, ship.ShipEncounterGUID, ship.Position, ship.State));
            return sb.ToString();
        }

        private static void DumpSimulationObject(StringBuilder sb, SimulationObject obj, string indent, int depth)
        {
            if (obj == null) return;
            sb.AppendLine(indent + "[" + obj.Name + "] tags=" + obj.Tags);
            var props = obj.Properties;
            for (int i = 0; i < props.Count; i++)
            {
                var p = props.Data[i];
                if (p != null)
                    sb.AppendLine(indent + "  " + p.Name + " = " + p.Value);
            }
            if (depth < 2 && obj.Children != null)
            {
                foreach (var child in obj.Children)
                    DumpSimulationObject(sb, child, indent + "    ", depth + 1);
            }
        }
    }
}
