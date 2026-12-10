using System;
using System.IO;
using BepInEx;
using BepInEx.Logging;
using HarmonyLib;
using UnityEngine;

namespace TacticalCombat
{
    [BepInPlugin(Guid, Name, Version)]
    public class Plugin : BaseUnityPlugin
    {
        public const string Guid = "tacticalcombat.es2";
        public const string Name = "Tactical Combat";
        public const string Version = "1.5.0";

        internal static ManualLogSource Log;
        internal static string DumpDir;
        private static BepInEx.Configuration.ConfigEntry<bool> battleDumps;

        /// <summary>Per-battle dump files (BepInEx/TacticalCombat/battle_*.txt): off unless switched on for debugging.</summary>
        internal static bool DumpsOn { get { return battleDumps != null && battleDumps.Value; } }

        private static BepInEx.Configuration.ConfigEntry<bool> gameDiagnostics;

        /// <summary>The game's Diagnostics*.html log off (unless switched on); checked again now and then in case the game resets it.</summary>
        internal static void ApplyGameDiagnostics()
        {
            try
            {
                bool off = gameDiagnostics == null || !gameDiagnostics.Value;
                if (Amplitude.Unity.Framework.Application.Preferences.DisableDiagnostics != off)
                {
                    Amplitude.Unity.Framework.Application.Preferences.DisableDiagnostics = off;
                    Log.LogInfo("Game diagnostics log " + (off ? "switched off" : "on"));
                }
            }
            catch (Exception e) { Log.LogWarning("Game diagnostics switch: " + e.Message); }
        }

        private void Awake()
        {
            Log = Logger;
            DumpDir = Path.Combine(Paths.BepInExRootPath, "TacticalCombat");
            Directory.CreateDirectory(DumpDir);
            battleDumps = Config.Bind("Debug", "BattleDumpFiles", false, "Debugging only: write a large per-battle dump file (phase reports, positions) to BepInEx/TacticalCombat.");
            gameDiagnostics = Config.Bind("Debug", "GameDiagnosticsFiles", false,
                "Debugging only: the game's own diagnostics log (Documents/Endless Space 2/Temporary Files/Diagnostics*.html, every message with a full stack trace: gigabytes per long session).");
            ApplyGameDiagnostics();

            try
            {
                Planning.Init(Config);
                Squads.Init(Config);
                PlanGhosts.Init(Config);
                EnemyAI.Init(Config);
                Deployment.Init(Config);
                AdvancedZonesMap.Init(Config);
                TacticsScreen.Init(Config);
                Arc3D.Init(Config);
                ShieldFx.Init(Config);
                Spacing.Init(Config);
                Collisions.Init(Config);
                PhaseSetup.Init(Config);
                WeaponTargeting.Init(Config);
                HullRules.Init(Config);
                SectorDefense.Init(Config);
                GunVisuals.Init(Config);
            CameraSpeed.Init(Config);
            SquadronControl.Init(Config);
                WeaponDiagnostics.Init(Config);
                GameSkin.Init(Config);
                BattleBar.Init(Config);
                AiFleetLog.Init(Config);
                AiComposition.Init(Config);
                AiLogFilter.Init(Config);
                GcPause.Init(Config);
                Retreat.Init(Config);
                AiVariants.Init(Config);
                new Harmony(Guid).PatchAll(typeof(Plugin).Assembly);
                Log.LogInfo(Name + " " + Version + " loaded; dumps go to " + DumpDir);
            }
            catch (Exception e)
            {
                Log.LogError("Patching failed: " + e);
            }
        }

        // ------------------------------------------------------------------ hotkeys + overlay

        private void Update()
        {
            HitchMonitor.Frame();
            GcPause.Frame();
            Retreat.Frame();
            HitchMonitor.Begin();
            try { UpdateInner(); }
            finally { HitchMonitor.End(HitchMonitor.Update); }
        }

        private void UpdateInner()
        {
            PhaseSetup.Poll();
            AdvancedZonesMap.Update(); // Advanced battle screen: deployment zones on the map floor
            TacticsScreen.Update(); // Battle Tactics screen: vertical card lists, deployment map
            BattleBar.Update(); // battle: ship counts next to the clock
            GameSkin.Poll();
            ShipRename.Update();
            ShipLog.Update(); // Ship Log: modules box placement, closes with the designer
            HonorificEffects.Update(); // galaxy bonuses of chosen honorifics
            Capacity.Update(); // module capacity: modules over it are inactive (player's ships)
            AiModules.Update(); // the major-faction AI's ship design: escort modules
            if (Time.frameCount % 600 == 0) ApplyGameDiagnostics();
            // MemoryCensus.Update(); // off: the count itself froze the game ~1.3 s every 10 minutes // every 10 minutes: heap, Unity objects, the mod's largest collections
            MissilePaths.Update(); // straighter missile flights (once, at the first battle shown)
            Planning.Update();
            // Only accept F9 once the replay has caught up and is frozen at the phase boundary.
            if (ShipPanel.IsRenaming) { }
            else if (UnityEngine.Input.GetKeyDown(KeyCode.F9) && Deployment.Active)
            {
                Deployment.Commit(); // warp-in plays, then phase 1 planning
            }
            else if (UnityEngine.Input.GetKeyDown(KeyCode.F9) && TurnGate.Held != null && ClientReplay.IsClamped)
            {
                TurnGate.Release();
            }
            if (UnityEngine.Input.GetKeyDown(KeyCode.F10))
            {
                TurnGate.Enabled = !TurnGate.Enabled;
                Log.LogInfo("Turn gate " + (TurnGate.Enabled ? "enabled" : "disabled"));
                if (!TurnGate.Enabled) TurnGate.Release();
            }
            // F11: flip between the free camera and the top-down overview, regardless of the battle UI state.
            if (UnityEngine.Input.GetKeyDown(KeyCode.F11) && ClientReplay.Active != null)
            {
                var ge = ClientReplay.Active;
                ge.CameraModeCurrent = ge.CameraModeCurrent == GalaxyEncounter.CameraMode.Free
                    ? GalaxyEncounter.CameraMode.Overview
                    : GalaxyEncounter.CameraMode.Free;
            }
        }

        private void OnGUI()
        {
            HitchMonitor.Begin();
            try
            {
                OnGUIInner();
                if (Event.current.type == EventType.Repaint)
                {
                    // last, so the module list beside the game's ship tooltip lies above the mod's own boxes
                    long tm = HitchMonitor.Mem();
                    ShipTooltipModules.OnGUI();
                    HitchMonitor.Add("Ship tooltips", ref tm);
                }
            }
            finally { HitchMonitor.End(HitchMonitor.Gui); }
        }

        private void OnGUIInner()
        {
            if (Event.current.type == EventType.Layout) return; // no GUILayout anywhere in the mod: nothing to lay out
            long guiMem = HitchMonitor.Mem();
            GameSkin.Apply(); // the game's fonts and look for everything the mod draws
            HitchMonitor.Add("Game skin", ref guiMem);
            HullRules.DesignerOverlay(); // ship designer: sector defence totals next to Ship Statistics
            guiMem = HitchMonitor.Mem();
            OffenseBox.ScrollGUI(); // designer: the Offensive Systems box's scroll bar and mouse wheel
            HitchMonitor.Add("Offense scroll", ref guiMem);
            ShipLog.OnGUI(); // Ship Log: Ship ID and Officers boxes, role text
            HitchMonitor.Add("Ship Log", ref guiMem);
            MottoBanner.OnGUIOutcome(); // battle end: the last kill's motto under "Decisive Victory" / "Defeat"
            if (ClientReplay.Active == null) return; // nothing to show until the 3D battle is running
            Collisions.OnGUI(); // Inertia: damage numbers where ships collided

            // Bottom-right end-turn style button: shows the phase, executes the turn while planning.
            int battlePhases = Mathf.Max(1, TurnGate.PhaseCount - 2);
            if (Deployment.Active)
            {
                if (BattleUi.EndTurnButton("Deployment", "Warp in"))
                {
                    Log.LogInfo(Phase0Logging.Stamp() + " end-turn button pressed (deployment)");
                    Deployment.Commit();
                }
                var ghost = Deployment.Selected;
                ShipPanel.OnGUI(ghost != null ? ghost.Ship : null, 16f, 100f, 342f);
                var gs = ghost != null ? ghost.Ship : null;
                WeaponPlanning.OnGUI(gs, 16f, ShipPanel.PanelRect.height > 0f ? ShipPanel.PanelRect.yMax + 6f : 100f);
                // hangars too, like the weapons (no orders before the battle): right of the weapons box
                float dwy = ShipPanel.PanelRect.height > 0f ? ShipPanel.PanelRect.yMax + 6f : 100f;
                // escort / pack lead module right of the stats, as while planning; the hangars below it
                EscortBox.OnGUI(gs, 16f + 342f + 8f, 100f, 0f);
                SquadronUi.OnGUI(gs, 16f + 342f + 8f, Mathf.Max(dwy, EscortBox.PanelRect.yMax + 6f), Screen.height - 16f, true);
                WeaponPlanning.DrawArcLabels(gs);
                Squads.PanelRect = new Rect(0, 0, 0, 0);
                UnitCards.OnGUI();
                Deployment.DrawBox(); // last: over the cards
                return;
            }
            if (!TurnGate.Enabled)
            {
                BattleUi.EndTurnButton("Tactical off", "F10");
            }
            else if (TurnGate.Held != null && ClientReplay.IsClamped)
            {
                if (BattleUi.EndTurnButton("Planning phase", TurnGate.HeldPhase + " / " + battlePhases))
                {
                    Log.LogInfo(Phase0Logging.Stamp() + " end-turn button pressed");
                    TurnGate.Release();
                }
            }
            else if (TurnGate.Held != null)
            {
                BattleUi.EndTurnButton("Replaying", "→ " + TurnGate.HeldPhase + " / " + battlePhases);
            }
            else if (ClientReplay.IsClamped)
            {
                BattleUi.EndTurnButton("Waiting", "…");
            }
            else
            {
                BattleUi.EndTurnRect = new Rect(0, 0, 0, 0);
            }

            const float top = 100f, blockWidth = 342f;
            SquadronUi.DrawMarkers(); // tactical view: an icon over every launched squadron (under the panels and cards)
            AttackRuns.DrawShipBadges(); // ships under an attack run (red bomber) or being repaired (repair icon)
            if (Planning.IsActive)
            {
                // enemy unit cards (tactical view, if shown) on the left edge: the panels move right of them
                float enemyColumn = UnitCards.OnGUIEnemies();
                float left = enemyColumn > 0f ? enemyColumn + 8f : 16f;
                var own = Planning.Selected;
                var inspected = own ?? Planning.SelectedEnemy;
                // Ship stats on top, weapons right below (own ships only); escorts to the right of the stats.
                long mem = HitchMonitor.Mem();
                ShipPanel.OnGUI(inspected, left, top, blockWidth);
                HitchMonitor.Add("ShipPanel", ref mem);
                float wy = ShipPanel.PanelRect.height > 0f ? ShipPanel.PanelRect.yMax + 6f : top;
                WeaponPlanning.OnGUI(own, left, wy);
                HitchMonitor.Add("Weapons", ref mem);
                EnemyWeapons.OnGUI(own == null ? Planning.SelectedEnemy : null, left, wy);
                HitchMonitor.Add("EnemyWeapons", ref mem);
                // right of the stats and weapons (both as wide): escort module, escort formation, then the squadrons,
                // each only as tall as it needs, stacked downwards
                float sideX = left + blockWidth + 8f;
                EscortBox.OnGUI(inspected, sideX, top, 0f);
                Squads.OnGUI(own, sideX, EscortBox.PanelRect.height > 0f ? EscortBox.PanelRect.yMax + 6f : top);
                HitchMonitor.Add("Escort boxes", ref mem);
                float sqTop = Mathf.Max(wy, Mathf.Max(EscortBox.PanelRect.yMax, Squads.PanelRect.yMax) + 6f);
                SquadronUi.OnGUI(own, sideX, sqTop, Screen.height - 16f); // same margin to the bottom as the weapons box to the left
                HitchMonitor.Add("Squadrons", ref mem);
                WeaponPlanning.DrawArcLabels(own);
                HeadingBox.OnGUI(own); // pitch / turn / tilt / speed above the clock
                Stealth.OnGUIOpenFire(own); // hidden ship: hold fire / open fire
                Retreat.OnGUI(own); // beyond the retreat line: retreat at the end of this turn
                // sector defence numbers: tactical (scan) view only, every ship
                if (Planning.InScanView())
                {
                    foreach (var s in Planning.OwnShips()) SectorDefense.DrawLabels(s);
                    foreach (var e in WeaponPlanning.EnemyShips()) SectorDefense.DrawLabels(e);
                }
                HitchMonitor.Add("Sector labels", ref mem);
                BattleUi.ScanTooltip();
                Planning.DrawSelectionBox();
                HitchMonitor.Add("Other", ref mem);
            }
            else
            {
                // Replay: enemy unit cards on the left edge; the stats of the selected ship (own or enemy) beside them.
                float enemyCards = UnitCards.OnGUIEnemies();
                float rl = enemyCards > 0f ? enemyCards + 8f : 16f;
                ShipPanel.OnGUI(Planning.Selected ?? Planning.SelectedEnemy, rl, top, blockWidth);
                WeaponPlanning.PanelRect = new Rect(0, 0, 0, 0);
                Squads.PanelRect = new Rect(0, 0, 0, 0);
                GameTooltip.Hide();
                var enemy = Planning.Selected == null ? Planning.SelectedEnemy : null;
                EnemyWeapons.OnGUI(enemy, rl, ShipPanel.PanelRect.height > 0f ? ShipPanel.PanelRect.yMax + 6f : top);
            }
            long cm = HitchMonitor.Mem();
            UnitCards.OnGUI();
            HitchMonitor.Add("UnitCards", ref cm);
            MottoBanner.OnGUI(Planning.IsActive); // a killer's motto at the start of a planning phase
        }

        /// <summary>Appends text to a per-battle dump file.</summary>
        internal static void Dump(string battleKey, string text)
        {
            if (!DumpsOn) return;
            try
            {
                string file = Path.Combine(DumpDir, "battle_" + battleKey + ".txt");
                File.AppendAllText(file, text + Environment.NewLine);
            }
            catch (Exception e)
            {
                Log.LogWarning("Dump failed: " + e.Message);
            }
        }
    }
}
