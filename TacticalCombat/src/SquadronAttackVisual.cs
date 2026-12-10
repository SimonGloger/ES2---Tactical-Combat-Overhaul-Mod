using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;

namespace TacticalCombat
{
    /// <summary>
    /// Client, visual only. The game draws a squadron attack as one volley: every gun of every unit fires once
    /// (ProjectilesCount shots over ShootingDuration, bombers 1 shot in 0.4 s), then nothing until the next attack of
    /// its assault cycle (AssaultSequenceDuration, bombers 6 s). Against ships the attack is drawn here as
    /// AttackVolleys volleys spread evenly over that cycle, each fired by half of the guns (alternating), so the run
    /// looks like a steady bombardment at about half the intensity. Damage is the server's and does not change.
    /// Attacks on squadrons (dogfights) keep the game's single volley.
    /// Repair bots are fighter hangars underneath (fighter guns); attacking a ship they fire the bombers' missile of
    /// their line and tier instead, with the bombers' shot (1 per gun, 0.4 s) and flight time (1.25 s).
    /// </summary>
    internal static class SquadronAttackVisual
    {
        private static readonly AccessTools.FieldRef<GalaxyEncounterModule_Squadron, List<GalaxyModuleTurret>> turretsRef =
            AccessTools.FieldRefAccess<GalaxyEncounterModule_Squadron, List<GalaxyModuleTurret>>("turrets");
        private static readonly AccessTools.FieldRef<GalaxyEncounterModule_Squadron, GalaxyWeaponDefinition> weaponRef =
            AccessTools.FieldRefAccess<GalaxyEncounterModule_Squadron, GalaxyWeaponDefinition>("galaxyWeaponDefinition");

        private static int logged;
        private static readonly Dictionary<string, GalaxyWeaponDefinition> bomberWeapons = new Dictionary<string, GalaxyWeaponDefinition>();
        private const float BomberShooting = 0.4f, BomberFlight = 1.25f;

        /// <summary>The bomber missile matching a fighter projectile (same line and tier), or null.</summary>
        private static GalaxyWeaponDefinition BomberWeaponFor(string fighterPath)
        {
            if (string.IsNullOrEmpty(fighterPath)) return null;
            GalaxyWeaponDefinition w;
            if (bomberWeapons.TryGetValue(fighterPath, out w)) return w;
            string name = fighterPath.Substring(fighterPath.LastIndexOf('/') + 1), bomber = null;
            switch (name)
            {
                case "Fighters_KineticCommon01": bomber = "Bombers_MissileCommon01"; break;
                case "Fighters_KineticCommon02": bomber = "Bombers_MissileCommon02"; break;
                case "Fighters_KineticStrat03": bomber = "Bombers_MissileStrat03"; break;
                case "Fighters_EnergyCommon01": bomber = "Bombers_EnergyMissile01"; break;
                case "Fighters_EnergyCommon02": bomber = "Bombers_EnergyMissile02"; break;
                case "Fighters_EnergyStrat4": bomber = "Bombers_EnergyMissileStrat4"; break;
            }
            if (bomber == null) bomber = name.Contains("Energy") ? "Bombers_EnergyMissile01" : "Bombers_MissileCommon01";
            try
            {
                var go = Resources.Load("Prefabs/Game/Weapons/Projectiles/" + bomber) as GameObject;
                w = go != null ? go.GetComponent<GalaxyWeaponDefinition>() : null;
            }
            catch { w = null; }
            bomberWeapons[fighterPath] = w;
            Plugin.Log.LogInfo("SquadronAttackVisual: repair bots firing " + name + " use " + bomber + (w == null ? " (not found: own projectile kept)" : ""));
            return w;
        }
        internal static void Clear() { logged = 0; }

        [HarmonyPatch(typeof(GalaxyEncounterModule_Squadron), nameof(GalaxyEncounterModule_Squadron.LaunchAttack))]
        private static class Launch
        {
            private static bool Prefix(GalaxyEncounterModule_Squadron __instance, IGalaxyEncounterEntity target, double startTime, double hitTime)
            {
                if (!TurnGate.Enabled) return true;
                int volleys = SquadronControl.AttackVolleys;
                var ship = target as GalaxyEncounterShip;
                if (ship == null) return true;
                bool bot = RepairBots.IsBot(__instance);
                if (volleys <= 1 && !bot) return true;
                try
                {
                    var turrets = turretsRef(__instance);
                    var weapon = weaponRef(__instance);
                    var module = __instance.EncounterModule;
                    if (turrets == null || turrets.Count == 0 || module == null) return true;
                    var section = ship.GetSectionVisualByName("Back");
                    if (section == null) return true; // the game warns about it
                    int shots = Mathf.Max(1, Mathf.RoundToInt(module.GetPropertyValue(SimulationProperties.ShipModule_Squadron.ProjectilesCount)));
                    float shooting = module.GetPropertyValue(SimulationProperties.ShipModule_Squadron.ShootingDuration);
                    double flight = System.Math.Max(0.1, hitTime - startTime);
                    if (bot)
                    {
                        var missile = BomberWeaponFor(__instance.GetProjectilePrefabName());
                        if (missile != null) { weapon = missile; shots = 1; shooting = BomberShooting; flight = BomberFlight; }
                    }
                    float cycle = module.GetPropertyValue(SimulationProperties.ShipModule_Squadron.AssaultSequenceDuration);
                    if (cycle <= 0.5f) cycle = 6f;
                    float gap = cycle / volleys;
                    for (int v = 0; v < volleys; v++)
                    {
                        float at = (float)startTime + v * gap;
                        for (int i = 0; i < turrets.Count; i++)
                        {
                            if (turrets.Count > 1 && (i + v) % 2 != 0) continue; // half the guns, alternating
                            if (turrets[i] == null) continue;
                            float jitter = Random.Range(0f, 0.3f);
                            var order = new TurretShootOrder(
                                target: ship, targetSection: section, galaxyWeaponDefinition: weapon,
                                startShootTime: at + jitter,
                                startRandomDispersion: new Vector3(Random.value, Random.value, Random.value),
                                startImpactTime: at + (float)flight + jitter,
                                endShootTime: at + shooting + jitter,
                                endRandomDispersion: new Vector3(Random.value, Random.value, Random.value),
                                endImpactTime: at + (float)flight + shooting + jitter,
                                shootCount: shots, missProportion: 0f);
                            turrets[i].AddTurretShootOrder(order);
                        }
                    }
                    if (logged++ < 6)
                        Plugin.Log.LogInfo("SquadronAttackVisual: squadron " + (ulong)__instance.EncounterEntityGUID + " attack at " + startTime.ToString("F1") +
                                           ": " + volleys + " volleys " + gap.ToString("0.0") + " s apart, " + turrets.Count + " gun(s)");
                    return false;
                }
                catch (System.Exception e)
                {
                    Plugin.Log.LogWarning("SquadronAttackVisual: " + e.Message);
                    return true;
                }
            }
        }
    }
}
