using System.Collections.Generic;
using Amplitude.Unity.Simulation;
using HarmonyLib;
using UnityEngine;

namespace TacticalCombat
{
    /// <summary>
    /// Stealth in tactical battles (spec: _Modding/CloakingRework.md). Battle level only.
    ///  - A ship with an active Stealth Cloak (StealthXml) starts every battle hidden: it can't be targeted, the enemy
    ///    doesn't see it (no model, no tactical-view marker, no unit card, can't be picked), its flak holds fire and its
    ///    other weapons hold fire until it is ordered to open fire.
    ///  - At the start of every battle turn every enemy ship reveals hidden ships within its detection range (the table
    ///    below: cloak level against the detecting ship's Anti-Cloak level). Escort groups with a visible member reveal
    ///    their hidden members. Firing reveals a ship at once and gives its weapons 100 % critical hits for that turn
    ///    (the ambush strike); a forced reveal (detection, escort group) gives none. Revealed is final.
    ///  - Squadrons launch normally and don't reveal their carrier.
    /// Server and client share this state (single player, one process). Reveal times are simulation times, so the
    /// client (and replays) show each ship hidden exactly until its reveal.
    /// </summary>
    internal static class Stealth
    {
        // detection range: [cloak level 1..3][anti-cloak level 0..3]
        private static readonly float[,] Range =
        {
            { 1000f, 1250f, 1500f, 1750f },
            { 750f, 1000f, 1250f, 1500f },
            { 500f, 750f, 1000f, 1250f },
        };

        internal static float DetectionRange(int cloak, int anti)
        {
            if (cloak < 1) return float.MaxValue;
            return Range[Mathf.Clamp(cloak, 1, 3) - 1, Mathf.Clamp(anti, 0, 3)];
        }

        private class Levels { public int Cloak, Anti, CloakModule; public string Problem; }

        private static readonly Dictionary<ulong, Levels> levels = new Dictionary<ulong, Levels>();
        private static readonly Dictionary<ulong, double> revealedAt = new Dictionary<ulong, double>();
        private static readonly Dictionary<ulong, string> revealedWhy = new Dictionary<ulong, string>(); // short, for the unit card
        private static readonly HashSet<ulong> openFire = new HashSet<ulong>();
        private static readonly Dictionary<ulong, KeyValuePair<BattleSimulationShip, int>> strikes = new Dictionary<ulong, KeyValuePair<BattleSimulationShip, int>>();
        private static readonly Dictionary<BattleSimulationModule_Weapon, ulong> weaponShip = new Dictionary<BattleSimulationModule_Weapon, ulong>();
        private static int detectedPhase = -1;
        private static bool anyCloak;
        internal const string StrikeDescriptor = "TacticalStealthStrike";

        internal static void Clear()
        {
            levels.Clear();
            revealedAt.Clear();
            revealedWhy.Clear();
            openFire.Clear();
            strikes.Clear();
            weaponShip.Clear();
            detectedPhase = -1;
            anyCloak = false;
            ClearClient();
        }

        // ------------------------------------------------------------------ levels (from the game ship's modules)

        private static Levels LevelsOf(ulong guid, Ship ship)
        {
            Levels l;
            if (levels.TryGetValue(guid, out l)) return l;
            l = Compute(ship);
            if (ship != null) levels[guid] = l; // unknown ship: ask again later
            if (l.Cloak > 0) anyCloak = true;
            return l;
        }

        /// <summary>Cloak / anti-cloak level of a ship design, and why a fitted cloak does not work (null: it works).</summary>
        private static Levels Compute(Ship ship)
        {
            var l = new Levels();
            if (ship == null || ship.Sections == null) return l;
            foreach (var section in ship.Sections)
            {
                if (section == null || section.Modules == null) continue;
                foreach (var m in section.Modules)
                {
                    if (m == null || m.Definition == null || m.IsSlave) continue;
                    if (Capacity.IsInactive(m)) continue;
                    string n = m.Definition.Name.ToString();
                    int c = StealthXml.CloakLevelOf(n), a = StealthXml.AntiLevelOf(n);
                    if (c > l.CloakModule) l.CloakModule = c;
                    if (a > l.Anti) l.Anti = a;
                }
            }
            if (l.CloakModule == 0) return l;
            int size = SizeOf(ship);
            if (size >= 3) { l.Problem = "INACTIVE: huge hulls can't be cloaked"; return l; }
            int need = StealthXml.SlotsFor(size);
            int total, empty;
            SupportSlots(ship, out total, out empty);
            if (empty < need - 1) { l.Problem = "INACTIVE: needs " + need + " support slots (" + (need - 1) + " of them empty), " + empty + " empty"; return l; }
            l.Cloak = l.CloakModule;
            return l;
        }

        private static int SizeOf(Ship ship)
        {
            try
            {
                var tags = ship.SimulationObject.Tags;
                if (tags.Contains(TagNames.ShipSizeHuge) || tags.Contains(TagNames.ShipSizeJuggernaut)) return 3;
                if (tags.Contains(TagNames.ShipSizeLarge)) return 2;
                if (tags.Contains(TagNames.ShipSizeMedium)) return 1;
            }
            catch { }
            return 0;
        }

        /// <summary>
        /// Slots that take support modules (by what the slot accepts: many are named Defense01, WeaponSupport01 and so
        /// on), and how many of them hold no module.
        /// </summary>
        private static void SupportSlots(Ship ship, out int total, out int empty)
        {
            total = empty = 0;
            try
            {
                var layout = ship.ShipDesign != null ? ship.ShipDesign.Layout : null;
                if (layout == null || layout.Slots == null) return;
                foreach (var s in layout.Slots)
                {
                    if (s == null || s.Definition == null || s.Definition.IsHidden || !s.Definition.IsEditable) continue;
                    var cats = s.Definition.RestrictedModuleCategories;
                    if (cats == null || System.Array.IndexOf(cats, ModuleCategory.Support) < 0) continue;
                    total++;
                    if (s.ModuleDefinition == null) empty++;
                }
            }
            catch { }
        }

        /// <summary>Designer: the stealth modules of this design and their state (empty if none).</summary>
        internal static void DesignerInfo(Ship ship, out int cloak, out int anti, out string problem)
        {
            var l = Compute(ship);
            cloak = l.CloakModule;
            anti = l.Anti;
            problem = l.Problem;
        }

        internal static int CloakLevel(GalaxyEncounterShip s) { return s != null && s.EncounterShip != null ? LevelsOf(Guid(s), s.EncounterShip.Ship).Cloak : 0; }
        internal static int AntiLevel(GalaxyEncounterShip s) { return s != null && s.EncounterShip != null ? LevelsOf(Guid(s), s.EncounterShip.Ship).Anti : 0; }

        private static ulong Guid(GalaxyEncounterShip s) { return (ulong)s.EncounterShip.EncounterEntityGUID; }

        // ------------------------------------------------------------------ state queries

        /// <summary>Server: is this ship hidden right now?</summary>
        private static bool CloakedServer(ulong guid, Ship ship)
        {
            return !revealedAt.ContainsKey(guid) && LevelsOf(guid, ship).Cloak > 0;
        }

        private static bool CloakedServer(BattleSimulationShip s) { return s != null && CloakedServer(s.EncounterEntityGUID, Deeds.GameShipOf(s)); }

        /// <summary>Client: is this ship hidden at the replay time?</summary>
        internal static bool IsHidden(GalaxyEncounterShip s)
        {
            if (s == null || s.EncounterShip == null) return false;
            ulong g = Guid(s);
            if (LevelsOf(g, s.EncounterShip.Ship).Cloak == 0) return false;
            double t;
            if (!revealedAt.TryGetValue(g, out t)) return true;
            return ClientReplay.Active == null || ClientReplay.Active.CurrentTime < t;
        }

        /// <summary>An enemy ship the player can't see.</summary>
        internal static bool IsHiddenEnemy(GalaxyEncounterShip s) { return s != null && !Planning.IsOwn(s) && IsHidden(s); }

        internal static bool OpenFireOrdered(GalaxyEncounterShip s) { return s != null && s.EncounterShip != null && openFire.Contains(Guid(s)); }

        internal static void SetOpenFire(GalaxyEncounterShip s, bool on)
        {
            if (s == null || s.EncounterShip == null) return;
            ulong g = Guid(s);
            if (on ? openFire.Add(g) : openFire.Remove(g))
                Plugin.Log.LogInfo(Phase0Logging.Stamp() + " STEALTH ship " + s.EncounterShip.ShipGUID + (on ? " ordered to open fire (reveals on its first shot)" : " holds fire again"));
        }

        /// <summary>
        /// A priority target given to a weapon of an own hidden ship is an order to shoot: that ship opens fire (it
        /// reveals on its first shot). True if this ship was holding fire until now.
        /// </summary>
        internal static bool OpenFireOnAssign(GalaxyEncounterShip s)
        {
            if (s == null || !Planning.IsOwn(s) || !IsHidden(s) || OpenFireOrdered(s)) return false;
            SetOpenFire(s, true);
            return true;
        }

        /// <summary>"The cloaked Name opens fire: Ambush Strike!" (names joined for several ships; empty for none).</summary>
        internal static string OpenFireNote(List<GalaxyEncounterShip> ships)
        {
            if (ships == null || ships.Count == 0) return "";
            var names = new List<string>();
            foreach (var s in ships) names.Add(ShipNames.Name(s));
            string joined = names.Count == 1 ? names[0] : string.Join(", ", names.GetRange(0, names.Count - 1).ToArray()) + " and " + names[names.Count - 1];
            return ". The cloaked " + joined + (names.Count == 1 ? " opens" : " open") + " fire: Ambush Strike!";
        }

        // ------------------------------------------------------------------ server: detection at the start of every battle turn

        /// <summary>Before battle turn 'phase' (from the turn gate's hold, or the first ship's PhaseStart).</summary>
        internal static void Detect(BattleSimulation sim, int phase)
        {
            if (sim == null || phase == detectedPhase || sim.Groups == null) return;
            detectedPhase = phase;
            try { DetectInner(sim, phase); }
            catch (System.Exception e) { Plugin.Log.LogWarning("Stealth: detection failed: " + e); }
        }

        private class Entry { public BattleSimulationShip Ship; public ulong Guid, Group; public Levels L; public Vector3 Pos; }

        private static void DetectInner(BattleSimulation sim, int phase)
        {
            var all = new List<Entry>();
            foreach (var g in sim.Groups)
            {
                if (g == null || g.Flotillas == null) continue;
                foreach (var f in g.Flotillas)
                {
                    if (f == null || f.Ships == null) continue;
                    foreach (var s in f.Ships)
                    {
                        if (s == null || s.Status == EncounterEntityStatus.Destroyed || s.Status == EncounterEntityStatus.Eliminated) continue;
                        ulong guid = s.EncounterEntityGUID;
                        // the pose at this time (the mod's motion): the ship's Position field is only written in its own
                        // update, so at the start of battle turn 1 it still held the game's arrival placement
                        all.Add(new Entry { Ship = s, Guid = guid, Group = s.GroupEncounterGUID, L = LevelsOf(guid, Deeds.GameShipOf(s)), Pos = s.GetPositionAtTime(sim.CurrentTime) });
                    }
                }
            }
            // last turn's ambush strikes end
            foreach (var kv in new List<KeyValuePair<ulong, KeyValuePair<BattleSimulationShip, int>>>(strikes))
                if (kv.Value.Value < phase) EndStrike(kv.Key, sim, "turn over");
            if (!anyCloak) return;
            // hidden ships can't be targeted (the game's squadron missions read this property; weapons: IsTargetValid)
            foreach (var e in all)
                if (e.L.Cloak > 0 && !revealedAt.ContainsKey(e.Guid)) SetTargetable(e.Ship, false, sim);
            // detection spheres
            foreach (var h in all)
            {
                if (h.L.Cloak == 0 || revealedAt.ContainsKey(h.Guid)) continue;
                foreach (var o in all)
                {
                    if (o.Group == h.Group) continue;
                    float range = DetectionRange(h.L.Cloak, o.L.Anti) * (1f - HonorificEffects.Of(Deeds.GameShipOf(h.Ship), HonorificEffects.Fx.Stealth));
                    float d = Vector3.Distance(o.Pos, h.Pos);
                    if (d > range) continue;
                    Reveal(h.Ship, sim, "detected by ship " + o.Guid + (o.L.Anti > 0 ? " (Anti-Cloak " + o.L.Anti + ")" : "") + " at " + d.ToString("0") + " (range " + range.ToString("0") + "; hidden ship at " +
                           h.Pos.ToString("F0") + ", detecting ship at " + o.Pos.ToString("F0") + ")", true);
                    break;
                }
            }
            // escort groups: a visible member reveals the hidden ones
            foreach (var c in all)
            {
                var escorts = Squads.EscortsOf(c.Guid);
                if (escorts == null || escorts.Count == 0) continue;
                var members = new List<Entry> { c };
                foreach (var eg in escorts)
                    foreach (var e in all) if (e.Guid == eg) members.Add(e);
                bool visible = false, hidden = false;
                foreach (var m in members)
                {
                    bool h = m.L.Cloak > 0 && !revealedAt.ContainsKey(m.Guid);
                    if (h) hidden = true; else visible = true;
                }
                if (!visible || !hidden) continue;
                foreach (var m in members)
                    if (m.L.Cloak > 0 && !revealedAt.ContainsKey(m.Guid))
                        Reveal(m.Ship, sim, "its escort group (capital " + c.Guid + ") has a visible ship", true);
            }
            int stillHidden = 0;
            foreach (var e in all) if (e.L.Cloak > 0 && !revealedAt.ContainsKey(e.Guid)) stillHidden++;
            if (stillHidden > 0) Plugin.Log.LogInfo(Phase0Logging.Stamp() + " STEALTH turn " + phase + ": " + stillHidden + " ship(s) still hidden");
        }

        private static void SetTargetable(BattleSimulationShip s, bool targetable, BattleSimulation sim)
        {
            try { s.SetPropertyBaseValue(SimulationProperties.EncounterShip.CannotBeTargeted, targetable ? 0f : 1f, sim); }
            catch (System.Exception e) { Plugin.Log.LogWarning("Stealth: CannotBeTargeted: " + e.Message); }
        }

        private static void Reveal(BattleSimulationShip s, BattleSimulation sim, string why, bool forced)
        {
            ulong guid = s.EncounterEntityGUID;
            if (revealedAt.ContainsKey(guid)) return;
            // a hair before now: the client, clamped at the end of the last turn, shows a turn-start reveal while planning
            revealedAt[guid] = sim.CurrentTime - 0.001;
            revealedWhy[guid] = !forced ? FiredText : why.StartsWith("detected") ? "Revealed: detected" : "Revealed: escort seen";
            SetTargetable(s, true, sim);
            Plugin.Log.LogInfo(Phase0Logging.Stamp() + " STEALTH ship " + guid + " revealed: " + why + (forced ? "" : " -> ambush strike: 100% critical hits this turn"));
            if (forced) { EndStrike(guid, sim, "forced reveal"); return; }
            Deeds.Add(Deeds.GameShipOf(s), Deeds.Key.Ambush, 1f);
            var db = Amplitude.Unity.Framework.Databases.GetDatabase<SimulationDescriptor>();
            SimulationDescriptor d;
            if (db == null || !db.TryGetValue(StrikeDescriptor, out d)) { Plugin.Log.LogWarning("Stealth: descriptor " + StrikeDescriptor + " not found"); return; }
            s.AddDescriptor(d, sim);
            strikes[guid] = new KeyValuePair<BattleSimulationShip, int>(s, sim.CurrentPhaseIndex);
        }

        private static void EndStrike(ulong guid, BattleSimulation sim, string why)
        {
            KeyValuePair<BattleSimulationShip, int> kv;
            if (!strikes.TryGetValue(guid, out kv)) return;
            strikes.Remove(guid);
            var db = Amplitude.Unity.Framework.Databases.GetDatabase<SimulationDescriptor>();
            SimulationDescriptor d;
            try { if (db != null && db.TryGetValue(StrikeDescriptor, out d)) kv.Key.RemoveDescriptor(d, sim); }
            catch (System.Exception e) { Plugin.Log.LogWarning("Stealth: strike removal: " + e.Message); }
            Plugin.Log.LogInfo(Phase0Logging.Stamp() + " STEALTH ship " + guid + " ambush strike ends (" + why + ")");
        }

        [HarmonyPatch(typeof(BattleSimulationShip), nameof(BattleSimulationShip.PhaseStart))]
        private static class AtPhaseStart
        {
            private static void Postfix(BattleSimulation simulation)
            {
                if (!TurnGate.Enabled || simulation == null || !simulation.IsBattlePhase) return;
                Detect(simulation, simulation.CurrentPhaseIndex);
            }
        }

        // ------------------------------------------------------------------ server: holding fire, firing reveals, targeting

        private static ulong ShipGuidOf(BattleSimulationModule_Weapon w)
        {
            ulong g;
            if (weaponShip.TryGetValue(w, out g)) return g;
            var s = Deeds.ShipOfModule(w);
            g = s != null ? (ulong)s.EncounterEntityGUID : 0;
            if (s != null) weaponShip[w] = g;
            return g;
        }

        [HarmonyPatch(typeof(BattleSimulationModule_Weapon), nameof(BattleSimulationModule_Weapon.PhaseUpdate))]
        private static class HoldFire
        {
            private static bool Prefix(BattleSimulationModule_Weapon __instance)
            {
                if (!anyCloak) return true;
                try
                {
                    ulong g = ShipGuidOf(__instance);
                    Levels l;
                    if (g == 0 || revealedAt.ContainsKey(g) || !levels.TryGetValue(g, out l) || l.Cloak == 0) return true;
                    if (FlakCover.IsFlak(__instance)) return false; // hidden ships' flak never fires
                    return openFire.Contains(g);
                }
                catch { return true; }
            }
        }

        [HarmonyPatch(typeof(BattleSimulationModule_Weapon), "StartShootingPreparation")]
        private static class FiringReveals
        {
            private static void Postfix(BattleSimulationModule_Weapon __instance, BattleSimulation simulation)
            {
                if (!anyCloak) return;
                try
                {
                    var s = Deeds.ShipOfModule(__instance);
                    if (s != null && CloakedServer(s)) Reveal(s, simulation, "it opened fire", false);
                }
                catch (System.Exception e) { Plugin.Log.LogWarning("Stealth: " + e.Message); }
            }
        }

        [HarmonyPatch(typeof(BattleSimulationModule_Weapon), "IsTargetValid", new[] { typeof(IBattleSimulationTarget) })]
        private static class NotTargetable
        {
            private static bool Prefix(IBattleSimulationTarget target, ref bool __result)
            {
                if (!anyCloak || target == null) return true;
                try
                {
                    var s = Deeds.ShipOfEntity(target as IBattleSimulationEntity);
                    if (s != null && CloakedServer(s)) { __result = false; return false; }
                }
                catch { }
                return true;
            }
        }

        // ------------------------------------------------------------------ client: hiding enemies, own cloak shimmer

        private class Shown { public Renderer[] Renderers; public int Frame; public readonly List<Renderer> Off = new List<Renderer>(); public bool Hidden; public bool Shimmer; public float FlashUntil; }
        private static readonly Dictionary<int, Shown> shown = new Dictionary<int, Shown>();
        private static readonly AccessTools.FieldRef<GalaxyEncounter, List<GalaxyEncounterShip>> shipsRef =
            AccessTools.FieldRefAccess<GalaxyEncounter, List<GalaxyEncounterShip>>("ships");

        private static void ClearClient()
        {
            foreach (var kv in shown) foreach (var r in kv.Value.Off) if (r != null) r.enabled = true;
            shown.Clear();
            hullShip.Clear();
            ambushers.Clear();
        }

        /// <summary>Every frame (Planning.Update), deployment and replays included.</summary>
        internal static void ClientUpdate()
        {
            var ge = ClientReplay.Active;
            if (ge == null) return;
            var ships = shipsRef(ge);
            if (ships == null) return;
            ShowAmbushMotto(); // the ambushers gathered in the frames before
            foreach (var s in ships)
            {
                if (s == null || s.EncounterShip == null) continue;
                if (LevelsOf(Guid(s), s.EncounterShip.Ship).CloakModule == 0) continue;
                bool hidden = IsHidden(s);
                int id = s.GetInstanceID();
                Shown st;
                if (!shown.TryGetValue(id, out st)) shown[id] = st = new Shown();
                if (st.Hidden && !hidden)
                {
                    st.FlashUntil = Time.realtimeSinceStartup + 8f; // just revealed
                    // an own ship decloaking by its own fire (the ambush strike): its motto, once the moment's ambushers are in
                    string why;
                    if (Planning.IsOwn(s) && !BattleReplay.Watching && revealedWhy.TryGetValue(Guid(s), out why) && why == FiredText && s.EncounterShip.Ship != null)
                    {
                        if (ambushers.Count == 0) ambushFirst = Time.realtimeSinceStartup;
                        if (!ambushers.Contains(s.EncounterShip.Ship)) ambushers.Add(s.EncounterShip.Ship);
                    }
                }
                st.Hidden = hidden;
                if (Planning.IsOwn(s))
                {
                    if (st.Shimmer != hidden)
                    {
                        try { s.SetInvisibility(hidden); st.Shimmer = hidden; } catch { } // the game's own cloak look
                    }
                    continue;
                }
                if (st.Renderers == null || Time.frameCount - st.Frame > 60)
                {
                    st.Renderers = s.GetComponentsInChildren<Renderer>(true);
                    st.Frame = Time.frameCount;
                }
                if (hidden)
                {
                    foreach (var r in st.Renderers)
                        if (r != null && r.enabled) { r.enabled = false; st.Off.Add(r); }
                }
                else if (st.Off.Count > 0)
                {
                    foreach (var r in st.Off) if (r != null) r.enabled = true;
                    st.Off.Clear();
                }
            }
        }

        // ambush strikes seen decloaking in the replay, gathered for a moment so one of several is picked for the motto
        private static readonly List<Ship> ambushers = new List<Ship>();
        private static float ambushFirst;
        private const float AmbushGather = 0.4f;
        private const string FiredText = "Revealed: fired";

        private static void ShowAmbushMotto()
        {
            if (ambushers.Count == 0 || Time.realtimeSinceStartup - ambushFirst < AmbushGather) return;
            try { MottoBanner.ShowAmbush(ambushers); } catch (System.Exception e) { Plugin.Log.LogWarning("Stealth: ambush motto: " + e.Message); }
            ambushers.Clear();
        }

        private static readonly Dictionary<int, GalaxyEncounterShip> hullShip = new Dictionary<int, GalaxyEncounterShip>();

        /// <summary>Tactical view: no hull marker for a hidden enemy ship.</summary>
        [HarmonyPatch(typeof(GalaxyModuleHull), nameof(GalaxyModuleHull.UpdateGPUData))]
        private static class NoScanMarker
        {
            private static void Postfix(GalaxyModuleHull __instance, ref ScanViewBattleRenderer.GPUHullData hullData)
            {
                if (!anyCloak || !hullData.IsVisible) return;
                try
                {
                    int id = __instance.GetInstanceID();
                    GalaxyEncounterShip s;
                    if (!hullShip.TryGetValue(id, out s)) hullShip[id] = s = __instance.GetComponentInParent<GalaxyEncounterShip>();
                    if (s != null && IsHiddenEnemy(s)) hullData.IsVisible = false;
                }
                catch { }
            }
        }

        // ------------------------------------------------------------------ client: UI

        private static readonly Color RingColor = new Color(0.35f, 1f, 0.45f, 0.35f);
        private static readonly Color DangerColor = new Color(1f, 0.45f, 0.3f, 0.4f);

        /// <summary>
        /// Selected own hidden ship (every camera): around every visible enemy ship, the range at which it detects this
        /// ship at the start of a battle turn (brighter when the ship's planned end position is inside).
        /// Otherwise, tactical view, selected ship with an Anti-Cloak: its detection range against each cloak level.
        /// </summary>
        internal static void DrawRings(GalaxyEncounterShip s)
        {
            if (s == null || !s.IsValid() || IsHiddenEnemy(s)) return;
            if (Planning.IsOwn(s) && IsHidden(s))
            {
                int cloak = CloakLevel(s);
                float honor = 1f - HonorificEffects.Of(s.EncounterShip.Ship, HonorificEffects.Fx.Stealth);
                Vector3 end, facing;
                Planning.PlannedEndPose(s, out end, out facing);
                foreach (var e in WeaponPlanning.EnemyShips())
                {
                    if (e == null || !e.IsValid() || IsHiddenEnemy(e)) continue;
                    float r = DetectionRange(cloak, AntiLevel(e)) * honor;
                    Vector3 d = end - e.Position; d.y = 0f;
                    bool inside = d.magnitude <= r;
                    Planning.DrawCircle(e.Position, r, inside ? new Color(1f, 0.3f, 0.2f, 0.7f) : DangerColor, 96);
                }
                return;
            }
            if (!Planning.InScanView()) return;
            int anti = AntiLevel(s);
            if (anti == 0) return;
            for (int c = 1; c <= 3; c++)
                Planning.DrawCircle(s.Position, DetectionRange(c, anti), new Color(RingColor.r, RingColor.g, RingColor.b, RingColor.a * (1f - 0.25f * (c - 1))), 96);
        }

        private static GUIStyle tagStyle;

        /// <summary>Unit card: "Cloaked" on own hidden ships, a short "Revealed" flash on any ship just revealed.</summary>
        internal static void DrawCardTag(GalaxyEncounterShip s, Rect image)
        {
            if (Event.current.type != EventType.Repaint || s == null) return;
            Shown st;
            bool hidden = IsHidden(s);
            bool flash = shown.TryGetValue(s.GetInstanceID(), out st) && Time.realtimeSinceStartup < st.FlashUntil;
            if (!hidden && !flash) return;
            if (tagStyle == null) tagStyle = new GUIStyle(GUI.skin.label) { fontSize = 11, alignment = TextAnchor.MiddleCenter, fontStyle = FontStyle.Bold };
            var r = new Rect(image.x + 2f, image.yMax - 17f, image.width - 4f, 15f);
            var old = GUI.color;
            GUI.color = new Color(0f, 0f, 0f, 0.65f);
            GUI.DrawTexture(r, Texture2D.whiteTexture);
            GUI.color = hidden ? new Color(0.55f, 0.85f, 1f, 1f) : new Color(1f, 0.85f, 0.35f, 1f);
            string why;
            if (hidden || !revealedWhy.TryGetValue(Guid(s), out why)) why = "Revealed";
            GUI.Label(r, hidden ? "Cloaked " + CloakLevel(s) + (OpenFireOrdered(s) ? " · open fire" : "") : why, tagStyle);
            GUI.color = old;
        }

        internal static Rect ButtonRect;

        /// <summary>Planning: hold fire / open fire for the selected own hidden ship(s), above the heading box.</summary>
        internal static void OnGUIOpenFire(GalaxyEncounterShip own)
        {
            ButtonRect = new Rect(0, 0, 0, 0);
            if (own == null || !Planning.IsActive || !IsHidden(own)) return;
            Rect anchor = HeadingBox.PanelRect.width > 0f ? HeadingBox.PanelRect : HeadingBox.SlotRect();
            ButtonRect = new Rect(anchor.x, anchor.y - 34f, anchor.width, 28f);
            bool on = OpenFireOrdered(own);
            string text = on ? "Open fire ordered: reveals on the first shot (100% crits)" : "Cloaked: holding fire. Click to open fire";
            if (GUI.Button(ButtonRect, text))
            {
                foreach (var s in Planning.SelectionAll())
                    if (Planning.IsOwn(s) && IsHidden(s)) SetOpenFire(s, !on);
            }
        }
    }
}
