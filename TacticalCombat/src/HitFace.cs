using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;

namespace TacticalCombat
{
    /// <summary>
    /// Which face of a ship a shot hits, read from the ship's 3D box (the bounds the game puts around every ship
    /// model, GalaxyEncounterEntity.LocalBounds). The line from the attacker to the ship's centre, in the ship's own
    /// frame, leaves the box through the face with the largest |offset| / half size on its axis.
    ///  - Top or bottom face: the hit goes to the core section (there is no top or bottom section with health), after
    ///    the top or bottom Ship Sector Defence pool (SectorDefense) soaked what it can.
    ///  - A side face (front, back, port, starboard): the game's own section choice by angle, but measured in the ship's
    ///    own plane, so a pitched or tilted ship is hit where it should be.
    /// Face index: 0 N (front), 1 E (starboard), 2 S (rear), 3 W (port), 4 T (top), 5 B (bottom), as HullRulesXml.Sectors.
    /// </summary>
    internal static class HitFace
    {
        internal const int Top = 4, Bottom = 5;
        private static readonly Dictionary<ulong, Vector3> halfSize = new Dictionary<ulong, Vector3>();
        private static readonly HashSet<ulong> logged = new HashSet<ulong>();
        private static readonly Dictionary<ulong, int> retryAt = new Dictionary<ulong, int>();
        private static readonly Vector3 Fallback = new Vector3(1f, 0.6f, 3f);
        private static int loggedHits;

        internal static void Reset() { halfSize.Clear(); logged.Clear(); retryAt.Clear(); loggedHits = 0; }

        /// <summary>Half size of the ship's box in its own frame (x width, y height, z length).</summary>
        internal static Vector3 HalfSize(ulong shipGuid)
        {
            Vector3 h;
            if (halfSize.TryGetValue(shipGuid, out h)) return h;
            int retry;
            if (retryAt.TryGetValue(shipGuid, out retry) && Time.frameCount < retry) return Fallback;
            retryAt[shipGuid] = Time.frameCount + 30;
            var s = WeaponPlanning.ShipByGuid(shipGuid);
            if (s != null)
            {
                Vector3 size = s.LocalBounds.size;
                if (size.x > 0.01f && size.y > 0.01f && size.z > 0.01f)
                {
                    h = size * 0.5f;
                    halfSize[shipGuid] = h;
                    if (logged.Add(shipGuid)) Plugin.Log.LogInfo("HitFace: ship " + shipGuid + " box " + size.x.ToString("0.#") + " x " + size.y.ToString("0.#") + " x " + size.z.ToString("0.#") + " (w x h x l)");
                    return h;
                }
            }
            return Fallback; // until the client model is known (looked up again every 30 frames)
        }

        /// <summary>The face of a ship (at pos, rot) that a shot from 'from' hits.</summary>
        internal static int Face(ulong shipGuid, Vector3 pos, Quaternion rot, Vector3 from)
        {
            Vector3 local = Quaternion.Inverse(rot) * (from - pos);
            if (local.sqrMagnitude < 1e-6f) return 0;
            Vector3 h = HalfSize(shipGuid);
            float rx = Mathf.Abs(local.x) / Mathf.Max(0.01f, h.x), ry = Mathf.Abs(local.y) / Mathf.Max(0.01f, h.y), rz = Mathf.Abs(local.z) / Mathf.Max(0.01f, h.z);
            if (ry >= rx && ry >= rz) return local.y > 0f ? Top : Bottom;
            return SideSector(local);
        }

        /// <summary>Quarter of the ship's own plane (N, E, S, W; 90° each) a ship-local direction falls in.</summary>
        internal static int SideSector(Vector3 local)
        {
            float a = SideAngle(local);
            if (Mathf.Abs(a) <= 45f) return 0;
            if (Mathf.Abs(a) >= 135f) return 2;
            return a > 0f ? 1 : 3;
        }

        /// <summary>Signed angle in the ship's own plane from its prow, starboard +, as the game's GetSectionFromAngle expects.</summary>
        internal static float SideAngle(Vector3 local)
        {
            if (local.x * local.x + local.z * local.z < 1e-8f) return 0f;
            return Mathf.Atan2(local.x, local.z) * Mathf.Rad2Deg;
        }

        // ------------------------------------------------------------------ server: the section a shot damages

        private static readonly System.Func<BattleSimulationShip, BattleSimulationShipSection> coreSection =
            AccessTools.MethodDelegate<System.Func<BattleSimulationShip, BattleSimulationShipSection>>(AccessTools.Method(typeof(BattleSimulationShip), "GetCoreSection"));

        [HarmonyPatch(typeof(BattleSimulationShip), nameof(BattleSimulationShip.GetEntityToTargetAtTime))]
        private static class SectionOfHit
        {
            private static bool Prefix(BattleSimulationShip __instance, IBattleSimulationEntity attacker, double shootStartTime, double hitTime,
                                       IBattleSimulationEntity preferredTarget, ref IBattleSimulationEntity __result)
            {
                if (!TurnGate.Enabled || preferredTarget != null || attacker == null || __instance.Sections == null) return true;
                try
                {
                    Vector3 pos, from;
                    Quaternion rot, ar;
                    __instance.GetPositionAndRotationAtTime(hitTime, out pos, out rot);
                    attacker.GetPositionAndRotationAtTime(shootStartTime, out from, out ar);
                    ulong guid = __instance.EncounterEntityGUID;
                    int face = Face(guid, pos, rot, from);
                    BattleSimulationShipSection section = null;
                    if (face != Top && face != Bottom)
                    {
                        var def = __instance.SectionPatternDefinition != null
                            ? __instance.SectionPatternDefinition.GetSectionFromAngle(SideAngle(Quaternion.Inverse(rot) * (from - pos))) : null;
                        if (def != null && def.Index >= 0 && def.Index < __instance.Sections.Length) section = __instance.Sections[def.Index];
                    }
                    if (section == null || section.Status != EncounterEntityStatus.Alive) section = coreSection(__instance);
                    __result = section != null ? (IBattleSimulationEntity)section : __instance;
                    if (loggedHits < 30 && (face == Top || face == Bottom))
                    {
                        loggedHits++;
                        Plugin.Log.LogInfo(Phase0Logging.Stamp() + " HITFACE ship " + guid + " hit on the " + (face == Top ? "top" : "bottom") + " -> core section");
                    }
                    return false;
                }
                catch (System.Exception e)
                {
                    Plugin.Log.LogWarning("HitFace: " + e.Message);
                    return true;
                }
            }
        }
    }
}
