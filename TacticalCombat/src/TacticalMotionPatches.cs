using HarmonyLib;
using UnityEngine;

namespace TacticalCombat
{
    /// <summary>Server side: make the battle simulation use the tactical poses.</summary>
    internal static class ServerMotionPatches
    {
        private static readonly FastInvokeHandler setPosition =
            MethodInvoker.GetHandler(AccessTools.PropertySetter(typeof(BattleSimulationEntity), nameof(BattleSimulationEntity.Position)));
        private static readonly FastInvokeHandler setRotation =
            MethodInvoker.GetHandler(AccessTools.PropertySetter(typeof(BattleSimulationEntity), nameof(BattleSimulationEntity.Rotation)));
        private static readonly FastInvokeHandler refreshBarycenter =
            MethodInvoker.GetHandler(AccessTools.Method(typeof(BattleSimulationFlotilla), "RefreshShipsPositionBarycenter"));
        private static readonly AccessTools.FieldRef<BattleSimulationModule, BattleSimulationShipSection> moduleSection =
            AccessTools.FieldRefAccess<BattleSimulationModule, BattleSimulationShipSection>("section");

        private static void Apply(BattleSimulationEntity entity, Vector3 p, Quaternion r)
        {
            setPosition(entity, p);
            setRotation(entity, r);
        }

        private static ulong Guid(BattleSimulationShip ship) { return ship.EncounterEntityGUID; }

        // ---- ships

        [HarmonyPatch(typeof(BattleSimulationShip), nameof(BattleSimulationShip.PhaseStart))]
        private static class ShipPhaseStart
        {
            private static void Postfix(BattleSimulationShip __instance, BattleSimulation simulation)
            {
                Vector3 p; Quaternion r;
                if (TacticalMotion.TryPose(Guid(__instance), simulation.CurrentTime, out p, out r)) Apply(__instance, p, r);
            }
        }

        [HarmonyPatch(typeof(BattleSimulationShip), nameof(BattleSimulationShip.PhaseUpdate))]
        private static class ShipPhaseUpdate
        {
            private static void Postfix(BattleSimulationShip __instance, BattleSimulation simulation)
            {
                Vector3 p; Quaternion r;
                if (TacticalMotion.TryPose(Guid(__instance), simulation.CurrentTime, out p, out r)) Apply(__instance, p, r);
            }
        }

        // Vanilla ship PhaseUpdate sets Position/Rotation from its flight path and then updates its sections (and
        // their weapons) before our postfix runs - so weapons would aim and check arcs from the vanilla pose.
        // Apply the tactical pose again right before each section updates.
        [HarmonyPatch(typeof(BattleSimulationShipSection), nameof(BattleSimulationShipSection.PhaseUpdate))]
        private static class SectionPhaseUpdate
        {
            private static void Prefix(BattleSimulationShipSection __instance, BattleSimulation simulation)
            {
                var ship = __instance.Ship;
                if (ship == null || simulation == null) return;
                Vector3 p; Quaternion r;
                if (TacticalMotion.TryPose(Guid(ship), simulation.CurrentTime, out p, out r)) Apply(ship, p, r);
            }
        }

        [HarmonyPatch(typeof(BattleSimulationShip), nameof(BattleSimulationShip.GetPositionAndRotationAtTime))]
        private static class ShipPoseAtTime
        {
            private static void Postfix(BattleSimulationShip __instance, double time, ref Vector3 position, ref Quaternion rotation)
            {
                Vector3 p; Quaternion r;
                if (TacticalMotion.TryPose(Guid(__instance), time, out p, out r)) { position = p; rotation = r; }
            }
        }

        [HarmonyPatch(typeof(BattleSimulationShip), nameof(BattleSimulationShip.GetPositionAtTime))]
        private static class ShipPositionAtTime
        {
            private static void Postfix(BattleSimulationShip __instance, double time, ref Vector3 __result)
            {
                Vector3 p; Quaternion r;
                if (TacticalMotion.TryPose(Guid(__instance), time, out p, out r)) __result = p;
            }
        }

        // ---- flotillas: targeting ranges and enemy aim use the flotilla pose, so make it follow its ships

        private static bool FlotillaPose(BattleSimulationFlotilla flotilla, double time, out Vector3 position, out Quaternion rotation)
        {
            position = Vector3.zero;
            rotation = Quaternion.identity;
            if (flotilla.Ships == null) return false;
            int n = 0;
            bool any = false;
            Vector3 sum = Vector3.zero;
            for (int i = 0; i < flotilla.Ships.Length; i++)
            {
                var s = flotilla.Ships[i];
                if (s == null || s.Status != EncounterEntityStatus.Alive) continue;
                Vector3 p; Quaternion r;
                if (TacticalMotion.TryPose(Guid(s), time, out p, out r))
                {
                    if (!any) rotation = r;
                    any = true;
                }
                else
                {
                    p = s.Position;
                }
                sum += p;
                n++;
            }
            if (!any || n == 0) return false;
            position = sum / n;
            return true;
        }

        [HarmonyPatch(typeof(BattleSimulationFlotilla), nameof(BattleSimulationFlotilla.PhaseUpdate))]
        private static class FlotillaPhaseUpdate
        {
            private static void Postfix(BattleSimulationFlotilla __instance, BattleSimulation simulation)
            {
                Vector3 p; Quaternion r;
                if (!FlotillaPose(__instance, simulation.CurrentTime, out p, out r)) return;
                Apply(__instance, p, r);
                refreshBarycenter(__instance); // ships moved after the vanilla refresh ran
            }
        }

        [HarmonyPatch(typeof(BattleSimulationFlotilla), nameof(BattleSimulationFlotilla.GetPositionAndRotationAtTime))]
        private static class FlotillaPoseAtTime
        {
            private static void Postfix(BattleSimulationFlotilla __instance, double time, ref Vector3 position, ref Quaternion rotation)
            {
                Vector3 p; Quaternion r;
                if (FlotillaPose(__instance, time, out p, out r)) { position = p; rotation = r; }
            }
        }

        // ---- weapon modules fire from (and check firing arcs against) the flotilla; always use their own ship instead

        [HarmonyPatch(typeof(BattleSimulationModule), nameof(BattleSimulationModule.Position), MethodType.Getter)]
        private static class ModulePosition
        {
            private static void Postfix(BattleSimulationModule __instance, ref Vector3 __result)
            {
                var section = moduleSection(__instance);
                if (section != null && section.Ship != null && TurnGate.Enabled)
                    __result = section.Ship.Position;
            }
        }

        [HarmonyPatch(typeof(BattleSimulationModule), nameof(BattleSimulationModule.Rotation), MethodType.Getter)]
        private static class ModuleRotation
        {
            private static void Postfix(BattleSimulationModule __instance, ref Quaternion __result)
            {
                var section = moduleSection(__instance);
                if (section != null && section.Ship != null && TurnGate.Enabled)
                    __result = section.Ship.Rotation;
            }
        }
    }

    /// <summary>Client side: make the 3D replay show the tactical poses.</summary>
    internal static class ClientMotionPatches
    {
        private static ulong Guid(GalaxyEncounterShip ship) { return ship.EncounterShip.EncounterEntityGUID; }

        [HarmonyPatch(typeof(GalaxyEncounterShip), nameof(GalaxyEncounterShip.UpdatePositionAndRotation))]
        private static class ShipUpdate
        {
            private static void Postfix(GalaxyEncounterShip __instance, double currentTime)
            {
                Vector3 p; Quaternion r;
                if (__instance.EncounterShip != null && TacticalMotion.TryPose(Guid(__instance), currentTime, out p, out r))
                {
                    __instance.Position = p;
                    __instance.Rotation = r;
                }
                if (__instance.EncounterShip != null)
                {
                    float exit = Retreat.ExitOffset(Guid(__instance), currentTime); // a retreating ship's warp-out glide
                    if (exit > 0f) __instance.Position += __instance.Rotation * Vector3.forward * exit;
                }
            }
        }

        [HarmonyPatch(typeof(GalaxyEncounterShip), nameof(GalaxyEncounterShip.GetPositionAndRotationAtTime))]
        private static class ShipPoseAtTime
        {
            private static void Postfix(GalaxyEncounterShip __instance, double time, ref Vector3 position, ref Quaternion rotation)
            {
                Vector3 p; Quaternion r;
                if (__instance.EncounterShip != null && TacticalMotion.TryPose(Guid(__instance), time, out p, out r))
                {
                    position = p;
                    rotation = r;
                }
            }
        }

        [HarmonyPatch(typeof(GalaxyEncounterShip), nameof(GalaxyEncounterShip.GetPositionAndRotationAtTimeWithOffset))]
        private static class ShipPoseAtTimeWithOffset
        {
            private static void Postfix(GalaxyEncounterShip __instance, double time, Vector3 offset, ref Vector3 position, ref Quaternion rotation)
            {
                Vector3 p; Quaternion r;
                if (__instance.EncounterShip != null && TacticalMotion.TryPose(Guid(__instance), time, out p, out r))
                {
                    position = p + r * offset;
                    rotation = r;
                }
            }
        }
    }
}
