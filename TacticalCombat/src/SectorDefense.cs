using System.Collections.Generic;
using System.Reflection;
using Amplitude;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace TacticalCombat
{
    /// <summary>
    /// Ship Sector Defences: each ship has 6 sectors (N = front, E = starboard, S = rear, W = port, 90 degrees each in
    /// the ship's own plane, T = top, B = bottom; which one a hit comes through is HitFace.Face, from the ship's box),
    /// each with its own shield and health pool filled by the modules in that sector's two SectorDefense slots.
    /// A hit coming from a sector is soaked by that sector's shield, then its health, before the ship's own shields,
    /// plating and hull see the rest. Pools are kept here (single process: server simulation writes, display reads).
    /// </summary>
    internal static class SectorDefense
    {
        internal class Pools
        {
            public readonly float[] Shield = new float[Count], ShieldMax = new float[Count];
            public readonly float[] Health = new float[Count], HealthMax = new float[Count];
            public bool Any;
        }

        internal const int Count = 6;
        private static readonly Dictionary<ulong, Pools> pools = new Dictionary<ulong, Pools>();
        private static readonly Dictionary<ulong, Ship> shipsByEncounterGuid = new Dictionary<ulong, Ship>();
        private static readonly HashSet<BattleSimulationSalvo> processed = new HashSet<BattleSimulationSalvo>();
        private static ConfigEntry<float> shieldRegen;

        private static readonly StaticString ShipHealthBonus = "ShipHealthBonus", SectionHealthBonus = "SectionHealthBonus",
                                             ShieldBonus = "ShieldBonus", EffectiveDamage = "EffectiveDamage";

        internal static void Init(ConfigFile config)
        {
            shieldRegen = config.Bind("ShipDesign", "SectorShieldRegenPerPhase", 0f,
                "Share of a sector's shield restored at the start of every battle phase (0 = no regeneration).");
        }

        internal static void Reset()
        {
            pools.Clear();
            shipsByEncounterGuid.Clear();
            HitFace.Reset();
            processed.Clear();
        }

        internal static Pools Get(ulong shipEncounterGuid)
        {
            Pools p;
            if (pools.TryGetValue(shipEncounterGuid, out p)) return p;
            Ship ship;
            if (!shipsByEncounterGuid.TryGetValue(shipEncounterGuid, out ship)) return null;
            p = Build(ship);
            pools[shipEncounterGuid] = p;
            return p;
        }

        internal static Pools Get(GalaxyEncounterShip s)
        {
            if (s == null || s.EncounterShip == null) return null;
            ulong guid = s.EncounterShip.EncounterEntityGUID;
            if (!shipsByEncounterGuid.ContainsKey(guid) && s.EncounterShip.Ship != null) shipsByEncounterGuid[guid] = s.EncounterShip.Ship;
            return Get(guid);
        }

        /// <summary>Pool sizes from the modules mounted in the ship's SectorDefense slots.</summary>
        internal static Pools Build(Ship ship)
        {
            var p = new Pools();
            if (ship == null || ship.Sections == null) return p;
            foreach (var section in ship.Sections)
            {
                if (section == null || section.Modules == null) continue;
                foreach (var module in section.Modules)
                {
                    if (module == null || module.Slot == null || module.Slot.Definition == null || Capacity.IsInactive(module)) continue;
                    string slot = module.Slot.Definition.Name.ToString();
                    if (!slot.StartsWith(HullRulesXml.SectorSlotPrefix)) continue;
                    int sector = System.Array.IndexOf(HullRulesXml.Sectors, slot.Substring(HullRulesXml.SectorSlotPrefix.Length, 1));
                    if (sector < 0) continue;
                    float hp = module.GetPropertyValue(ShipHealthBonus) + module.GetPropertyValue(SectionHealthBonus);
                    float sh = module.GetPropertyValue(ShieldBonus);
                    p.HealthMax[sector] += Mathf.Max(0f, hp);
                    p.ShieldMax[sector] += Mathf.Max(0f, sh);
                }
            }
            float honor = 1f + HonorificEffects.Of(ship, HonorificEffects.Fx.SectorDefence);
            for (int i = 0; i < Count; i++)
            {
                p.HealthMax[i] *= honor;
                p.ShieldMax[i] *= honor;
                p.Health[i] = p.HealthMax[i];
                p.Shield[i] = p.ShieldMax[i];
                if (p.HealthMax[i] > 0f || p.ShieldMax[i] > 0f) p.Any = true;
            }
            return p;
        }

        // ---- remember each battle ship's galaxy ship (for its modules) when the battle simulation builds it

        [HarmonyPatch(typeof(BattleSimulationShip), nameof(BattleSimulationShip.Ignite))]
        private static class RegisterShip
        {
            private static void Prefix(EncounterShip referenceShip)
            {
                if (referenceShip != null && referenceShip.Ship != null)
                    shipsByEncounterGuid[referenceShip.EncounterEntityGUID] = referenceShip.Ship;
            }
        }

        [HarmonyPatch(typeof(ServerEncounter), nameof(ServerEncounter.CreateEncounterController))]
        private static class NewBattle
        {
            private static void Prefix() { Reset(); }
        }

        // ---- sector of a hit: angle between the ship's facing and the direction to the attacker

        internal static int SectorOf(Vector3 shipPos, Quaternion shipRot, Vector3 attackerPos)
        {
            Vector3 to = attackerPos - shipPos;
            to.y = 0f;
            if (to.sqrMagnitude < 1e-6f) return 0;
            Vector3 fwd = shipRot * Vector3.forward;
            fwd.y = 0f;
            float a = Vector3.Angle(fwd, to);
            if (a <= 45f) return 0;      // N
            if (a >= 135f) return 2;     // S
            return Vector3.Cross(fwd, to).y > 0f ? 1 : 3; // E (starboard) / W (port)
        }

        // ---- hits: the sector pool soaks the raw damage first (at the first shield or hit event of each salvo)

        [HarmonyPatch]
        private static class AbsorbHit
        {
            private static MethodBase TargetMethod()
            {
                return AccessTools.Method(typeof(BattleSimulation), nameof(BattleSimulation.RaiseBattleSimulationEvent));
            }

            private static void Prefix(EncounterEventType eventType, IBattleSimulationEntity initiator)
            {
                if (eventType != EncounterEventType.Attack_HitShield && eventType != EncounterEventType.Attack_PrepareHitTarget) return;
                var salvo = initiator as BattleSimulationSalvo;
                if (salvo == null || !HullRules.Enabled || !processed.Add(salvo)) return;
                try { Absorb(salvo); }
                catch (System.Exception e) { Plugin.Log.LogWarning("SectorDefense: " + e.Message); }
            }
        }

        private static void Absorb(BattleSimulationSalvo salvo)
        {
            var ship = salvo.Target as BattleSimulationShip;
            if (ship == null && salvo.Target is BattleSimulationShipSection) ship = ((BattleSimulationShipSection)salvo.Target).Ship;
            if (ship == null || salvo.Launcher == null) return;
            float damage = salvo.GetPropertyValue(EffectiveDamage);
            if (damage <= 0f) return;
            Vector3 ap;
            Quaternion ar;
            salvo.Launcher.GetPositionAndRotationAtTime(salvo.LaunchTime, out ap, out ar);
            float left = damage;
            // the ship's own sector defences first
            Soak(ship, salvo.HitTime, ap, ref left);
            // an escort is also covered by the sector defences of the ship it escorts (sector seen from that ship)
            ulong capital;
            if (left > 1e-3f && Squads.CapitalOf(ship.EncounterEntityGUID, out capital) && !Squads.IsPackSquad(capital))
            {
                var cap = FindShip(ship, capital);
                if (cap != null && cap.Status == EncounterEntityStatus.Alive)
                {
                    float before = left;
                    Soak(cap, salvo.HitTime, ap, ref left);
                    if (left < before - 1e-3f) Deeds.EscortProtected(cap, before - left);
                    if (left < before - 1e-3f)
                        Plugin.Log.LogInfo(Phase0Logging.Stamp() + " SECTOR escort " + (ulong)ship.EncounterEntityGUID + " covered by " + capital + ": " + (before - left).ToString("0") + " soaked");
                }
            }
            if (left >= damage - 1e-3f) return;
            salvo.SetPropertyBaseValue(EffectiveDamage, left);
            salvo.Refresh();
        }

        /// <summary>Soak damage with the ship's pool of the sector facing the attacker (shield, then health).</summary>
        private static void Soak(BattleSimulationShip ship, double hitTime, Vector3 attackerPos, ref float left)
        {
            var p = Get(ship.EncounterEntityGUID);
            if (p == null || !p.Any) return;
            Vector3 sp;
            Quaternion sr;
            ship.GetPositionAndRotationAtTime(hitTime, out sp, out sr);
            int sector = HitFace.Face(ship.EncounterEntityGUID, sp, sr, attackerPos);
            // Damage Control officer: the pool loses only (1 - x) of what it soaks
            float wear = Mathf.Clamp(1f - Officers.Pct(Deeds.GameShipOf(ship), Officers.Kind.DamageControl), 0.05f, 1f);
            float fromShield = Mathf.Min(left, p.Shield[sector] / wear);
            p.Shield[sector] = Mathf.Max(0f, p.Shield[sector] - fromShield * wear);
            left -= fromShield;
            float fromHealth = Mathf.Min(left, p.Health[sector] / wear);
            p.Health[sector] = Mathf.Max(0f, p.Health[sector] - fromHealth * wear);
            left -= fromHealth;
        }

        private static BattleSimulationShip FindShip(BattleSimulationShip any, ulong guid)
        {
            var sim = any.BattleSimulationEventController as BattleSimulation;
            IBattleSimulationEntity e;
            return sim != null && sim.TryGetValue(guid, out e) ? e as BattleSimulationShip : null;
        }

        /// <summary>
        /// Restore up to 'amount' spread equally over the damaged sectors (shield or health pools), each capped at
        /// its maximum; what one sector cannot take goes to the others. Returns what was used.
        /// </summary>
        internal static float Refill(ulong shipGuid, bool shields, float amount)
        {
            var p = Get(shipGuid);
            if (p == null || !p.Any || amount <= 0f) return 0f;
            float[] cur = shields ? p.Shield : p.Health, max = shields ? p.ShieldMax : p.HealthMax;
            float used = 0f;
            for (int pass = 0; pass < Count && amount - used > 1e-3f; pass++)
            {
                int damaged = 0;
                for (int i = 0; i < Count; i++) if (max[i] - cur[i] > 1e-3f) damaged++;
                if (damaged == 0) break;
                float share = (amount - used) / damaged;
                for (int i = 0; i < Count; i++)
                {
                    float missing = max[i] - cur[i];
                    if (missing <= 1e-3f) continue;
                    float add = Mathf.Min(share, missing);
                    cur[i] += add;
                    used += add;
                }
            }
            return used;
        }

        /// <summary>Called at each battle phase start (from the server phase hook).</summary>
        internal static void OnPhaseStart()
        {
            processed.Clear();
            float regen = Mathf.Clamp01(shieldRegen.Value);
            if (regen <= 0f) return;
            foreach (var p in pools.Values)
                for (int i = 0; i < Count; i++) p.Shield[i] = Mathf.Min(p.ShieldMax[i], p.Shield[i] + p.ShieldMax[i] * regen);
        }

        [HarmonyPatch(typeof(BattleSimulation), nameof(BattleSimulation.PhaseStart))]
        private static class PhaseStartHook
        {
            private static void Prefix() { OnPhaseStart(); }
        }

        // ---- display: four arcs around the ship (shield outside, health inside) and the numbers in scan view

        private static readonly Color ShieldColor = new Color(0.4f, 0.75f, 1f, 0.8f);
        private static readonly Color HealthColor = new Color(0.45f, 1f, 0.5f, 0.8f);
        private static readonly Color EmptyColor = new Color(1f, 1f, 1f, 0.12f);

        internal static float RingRadius(GalaxyEncounterShip s)
        {
            switch (Planning.SizeClass(s)) { case 1: return 22f; case 2: return 32f; case 3: return 42f; default: return 14f; }
        }

        /// <summary>Inside a GL.LINES block.</summary>
        internal static void DrawRing(GalaxyEncounterShip s)
        {
            var p = Get(s);
            if (p == null || !p.Any) return;
            Vector3 c = s.Position;
            float yaw = Planning.Yaw(Planning.Forward(s));
            float r = RingRadius(s);
            for (int i = 0; i < 4; i++)
            {
                float center = yaw + i * 90f;
                DrawFraction(c, center, r + 2.5f, p.ShieldMax[i] > 0f ? p.Shield[i] / p.ShieldMax[i] : -1f, ShieldColor);
                DrawFraction(c, center, r, p.HealthMax[i] > 0f ? p.Health[i] / p.HealthMax[i] : -1f, HealthColor);
            }
            // top and bottom: full small rings above and below the ship (in its own up direction)
            Vector3 up = s.Rotation * Vector3.up;
            for (int i = HitFace.Top; i <= HitFace.Bottom; i++)
            {
                Vector3 at = c + up * (i == HitFace.Top ? r * 0.5f : -r * 0.5f);
                DrawRingFraction(at, yaw, r * 0.4f + 2.5f, p.ShieldMax[i] > 0f ? p.Shield[i] / p.ShieldMax[i] : -1f, ShieldColor);
                DrawRingFraction(at, yaw, r * 0.4f, p.HealthMax[i] > 0f ? p.Health[i] / p.HealthMax[i] : -1f, HealthColor);
            }
        }

        private static void DrawRingFraction(Vector3 c, float yaw, float radius, float fraction, Color color)
        {
            if (fraction < 0f) return;
            Planning.DrawArc(c, Planning.FromYaw(yaw), radius, 180f, EmptyColor);
            float f = Mathf.Clamp01(fraction);
            if (f > 0.001f) Planning.DrawArc(c, Planning.FromYaw(yaw), radius, 180f * f, color);
        }

        private static void DrawFraction(Vector3 c, float centerYaw, float radius, float fraction, Color color)
        {
            if (fraction < 0f) return;
            const float half = 40f; // small gaps between sectors
            Planning.DrawArc(c, Planning.FromYaw(centerYaw), radius, half, EmptyColor);
            float f = Mathf.Clamp01(fraction);
            if (f <= 0.001f) return;
            // filled part grows from the sector's centre outward
            Planning.DrawArc(c, Planning.FromYaw(centerYaw), radius, half * f, color);
        }

        private static GUIStyle labelStyle;

        /// <summary>IMGUI: numbers next to each sector (shield / health) for one ship.</summary>
        private static readonly Dictionary<ulong, string[]> labelText = new Dictionary<ulong, string[]>();
        private static readonly Dictionary<ulong, int[]> labelKey = new Dictionary<ulong, int[]>();

        private static string LabelText(ulong ship, int i, Pools p)
        {
            string[] texts; int[] keys;
            if (!labelText.TryGetValue(ship, out texts)) { labelText[ship] = texts = new string[Count]; labelKey[ship] = keys = new int[Count]; }
            else keys = labelKey[ship];
            int key = Mathf.RoundToInt(p.Shield[i]) * 7919 + Mathf.RoundToInt(p.Health[i]) * 31 + (p.ShieldMax[i] > 0f ? 1 : 0) + (p.HealthMax[i] > 0f ? 2 : 0);
            if (texts[i] != null && keys[i] == key) return texts[i];
            keys[i] = key;
            texts[i] = (p.ShieldMax[i] > 0f ? "<color=#6EC0FFA8>" + p.Shield[i].ToString("0") + "</color>" : "") +
                       (p.ShieldMax[i] > 0f && p.HealthMax[i] > 0f ? " " : "") +
                       (p.HealthMax[i] > 0f ? "<color=#78FF80A8>" + p.Health[i].ToString("0") + "</color>" : "");
            return texts[i];
        }

        internal static void DrawLabels(GalaxyEncounterShip s)
        {
            if (Event.current.type != EventType.Repaint) return; // labels only: nothing to do in input events
            var p = Get(s);
            if (p == null || !p.Any) return;
            Camera cam = Planning.ArenaCamera();
            if (cam == null) return;
            if (labelStyle == null)
            {
                labelStyle = new GUIStyle(GUI.skin.label) { fontSize = 9, alignment = TextAnchor.MiddleCenter, richText = true };
                labelStyle.normal.textColor = Color.white;
            }
            float yaw = Planning.Yaw(Planning.Forward(s));
            float r = RingRadius(s) + 9f;
            Vector3 up = s.Rotation * Vector3.up;
            for (int i = 0; i < Count; i++)
            {
                if (p.ShieldMax[i] <= 0f && p.HealthMax[i] <= 0f) continue;
                Vector3 world = i < 4 ? s.Position + Planning.FromYaw(yaw + i * 90f) * r
                              : s.Position + up * (i == HitFace.Top ? RingRadius(s) * 0.5f + 7f : -RingRadius(s) * 0.5f - 7f);
                Vector3 sp = cam.WorldToScreenPoint(world);
                if (sp.z <= 0f) continue;
                // only the numbers' own width counts against the menus (the label rect is wider than its text)
                var lr = new Rect(sp.x - 50f, Screen.height - sp.y - 8f, 100f, 16f);
                if (WeaponPlanning.OverPanels(new Rect(sp.x - 22f, lr.y + 2f, 44f, 12f))) continue;
                string text = LabelText(s.EncounterShip.EncounterEntityGUID, i, p);
                GUI.Label(lr, text, labelStyle);
            }
        }

        /// <summary>"N 400/800 | E ..." for the ship panel.</summary>
        internal static string Summary(GalaxyEncounterShip s)
        {
            var p = Get(s);
            if (p == null || !p.Any) return null;
            var sb = new System.Text.StringBuilder("<b>Sector defences</b> (shield / health):"); // rich text: the ship detail panel
            for (int i = 0; i < Count; i++)
            {
                if (p.ShieldMax[i] <= 0f && p.HealthMax[i] <= 0f) continue;
                sb.Append("\n  <b>").Append(HullRulesXml.Sectors[i]).Append("</b>  ")
                  .Append(p.Shield[i].ToString("0")).Append('/').Append(p.ShieldMax[i].ToString("0")).Append("   ")
                  .Append(p.Health[i].ToString("0")).Append('/').Append(p.HealthMax[i].ToString("0"));
            }
            return sb.ToString();
        }
    }
}
