using System.Collections.Generic;
using System.Reflection;
using Amplitude;
using HarmonyLib;
using UnityEngine;

namespace TacticalCombat
{
    /// <summary>
    /// Deed counters per ship (Ship Log stage 3, see _Modding/ShipLog.md). The counters are kept in the ship's
    /// ShipLog.Entry and saved with it; honorifics unlock when a counter reaches the honorific's target.
    ///  - Kills: the ship whose weapon dealt the last hit before an enemy ship was destroyed; the range band of that
    ///    shot (the weapon's own band at the launch distance) and the weapon type count.
    ///  - Survival: alive at the end of a battle with less than 20% hull.
    ///  - Escort protection: damage this ship's sector defences soaked for its escorts.
    ///  - Squadrons: fighter damage to squadrons and missiles (flak), bomber damage to medium or larger ships; credited
    ///    to the carrier.
    ///  - Flak: damage dealt by the ship's flak weapons.
    ///  - Repairs: hull and shield the ship regained during battle (and the game's healing right after it).
    ///  - Siege: the ship's siege power, every turn its fleet besieges a system.
    ///  - Curiosities: every curiosity its fleet explores.
    /// </summary>
    internal static class Deeds
    {
        internal enum Key
        {
            KillShort, KillMedium, KillLong, Survived, KillBeam, KillLaser, KillKinetic, KillMissile,
            EscortProtected, SquadronFlak, BomberDamage, Flak, RepairHealth, RepairShield, Siege, Curiosities,
            // v0.70 (appended: saved counters keep their positions)
            PackLed, PackMember, Ambush, Distance, Prototype, PrototypeBattles, Captured,
            KillSmall, KillMediumShip, KillLarge, DamageFront, DamageBack, DamageTop, DamageBottom, KillPirate, SideDamage,
            // v0.72
            KillBehemoth, BattleKillsBest
        }

        internal const int Count = 34;

        /// <summary>A pack counts for the pack deeds from this many ships (leader included).</summary>
        internal const int PackDeedShips = 4;

        internal static float Get(Ship ship, Key k)
        {
            var e = ShipLog.Get(ship, false);
            return e != null && e.Deeds != null ? e.Deeds[(int)k] : 0f;
        }

        internal static void Add(Ship ship, Key k, float amount)
        {
            if (ship == null || amount <= 0f || ship.Disposed) return;
            var e = ShipLog.Get(ship, true);
            if (e.Deeds == null) e.Deeds = new float[Count];
            float before = e.Deeds[(int)k];
            e.Deeds[(int)k] = before + amount;
            foreach (var d in Honorifics.All)
                if (d.Key == k && before < d.Target && before + amount >= d.Target)
                {
                    Plugin.Log.LogInfo(Phase0Logging.Stamp() + " DEED ship " + ship.GUID + " '" + SafeName(ship) + "' unlocked honorific " + d.Name);
                    if (ComputerShip(ship)) AutoChoose(ship, e, d);
                }
        }

        /// <summary>Ships no human chooses for (AI empires, minor factions, pirates).</summary>
        private static bool ComputerShip(Ship ship)
        {
            try { return ship.Empire != null && !(ship.Empire is MajorEmpire && !ship.Empire.IsControlledByAI); } catch { return false; }
        }

        /// <summary>
        /// A computer ship takes a newly unlocked honorific when it is of the same or a higher stage than the one it
        /// carries, so its unit card shows it and the bonus applies, as for the player's chosen honorific.
        /// </summary>
        private static void AutoChoose(Ship ship, ShipLog.Entry e, Honorifics.Def d)
        {
            var cur = Honorifics.ById(e.Honorific);
            if (cur != null && cur.Stage > d.Stage) return;
            e.Honorific = d.Id;
            HonorificEffects.SyncSoon();
            Plugin.Log.LogInfo(Phase0Logging.Stamp() + " DEED computer ship " + ship.GUID + " now carries honorific " + d.Name);
        }

        private static string SafeName(Ship s)
        {
            try { return GuiShip.GetTitle(s); } catch { return "?"; }
        }

        // ------------------------------------------------------------------ battle ships -> game ships

        private static readonly Dictionary<ulong, Ship> shipOf = new Dictionary<ulong, Ship>();
        private static readonly StaticString Health = "Health", MaxHealth = "MaximumHealth", Shield = "Shield", EffectiveDamage = "EffectiveDamage";

        [HarmonyPatch(typeof(BattleSimulationShip), nameof(BattleSimulationShip.Ignite))]
        private static class MapShip
        {
            private static void Prefix(BattleSimulationShip __instance, BattleSimulation simulation, EncounterShip referenceShip, BattleSimulationFlotilla simulationFlotilla)
            {
                try
                {
                    // the battle officers' report lines belong to (kills roll for officers during the battle)
                    try { if (simulation != null && simulation.ServerEncounter != null && simulation.ServerEncounter.GetEncounter() != null) Officers.CurrentEncounter = (ulong)simulation.ServerEncounter.GetEncounter().GUID; } catch { }
                    if (referenceShip == null || referenceShip.Ship == null) return;
                    if (shipOf.Count > 4000) shipOf.Clear();
                    shipOf[(ulong)referenceShip.EncounterEntityGUID] = referenceShip.Ship; // the battle ship takes this GUID inside Ignite (its own is not set yet here)
                    if (simulationFlotilla != null) Officers.MapFlotilla(referenceShip.Ship, (ulong)simulationFlotilla.EncounterEntityGUID);
                }
                catch { }
            }
        }

        internal static Ship GameShipOf(BattleSimulationShip s) { return GameShip(s); }

        private static Ship GameShip(BattleSimulationShip s)
        {
            Ship ship;
            return s != null && shipOf.TryGetValue((ulong)s.EncounterEntityGUID, out ship) ? ship : null;
        }

        internal static BattleSimulationShip ShipOfEntity(IBattleSimulationEntity e)
        {
            var ship = e as BattleSimulationShip;
            if (ship == null && e is BattleSimulationShipSection) ship = ((BattleSimulationShipSection)e).Ship;
            return ship;
        }

        private static readonly AccessTools.FieldRef<BattleSimulationModule, BattleSimulationShipSection> sectionRef =
            AccessTools.FieldRefAccess<BattleSimulationModule, BattleSimulationShipSection>("section");

        internal static BattleSimulationShip ShipOfModule(BattleSimulationModule m)
        {
            var s = m != null ? sectionRef(m) : null;
            return s != null ? s.Ship : null;
        }

        private static int SizeClass(Ship ship)
        {
            if (ship == null) return 0;
            var tags = ship.SimulationObject.Tags;
            if (tags.Contains(TagNames.ShipSizeHuge) || tags.Contains(TagNames.ShipSizeJuggernaut)) return 3;
            if (tags.Contains(TagNames.ShipSizeLarge)) return 2;
            if (tags.Contains(TagNames.ShipSizeMedium)) return 1;
            return 0;
        }

        private static float Hull(BattleSimulationShip s, out float max)
        {
            float h = 0f;
            max = 0f;
            if (s.Sections != null)
                foreach (var sec in s.Sections)
                {
                    if (sec == null) continue;
                    h += Mathf.Max(0f, sec.GetPropertyValue(Health));
                    max += sec.GetPropertyValue(MaxHealth);
                }
            return h;
        }

        /// <summary>Hull plus shield of a squadron fight target (a ship or a squadron).</summary>
        private static float Points(IBattleSimulationEntity e)
        {
            var ship = e as BattleSimulationShip;
            float max;
            if (ship != null) return Hull(ship, out max) + Mathf.Max(0f, ship.GetPropertyValue(Shield));
            var be = e as BattleSimulationEntity;
            return be != null ? Mathf.Max(0f, be.GetPropertyValue(Health)) + Mathf.Max(0f, be.GetPropertyValue(Shield)) : 0f;
        }

        // ------------------------------------------------------------------ hits and kills

        private class LastHit { public ulong Attacker; public WeaponType Type; public int Band; }
        private static readonly Dictionary<ulong, LastHit> lastHit = new Dictionary<ulong, LastHit>();

        /// <summary>Kill credit for damage the mod applies itself (Blast Effect Battery splash): no range band.</summary>
        internal static void CreditHit(BattleSimulationShip target, BattleSimulationShip attacker, WeaponType type)
        {
            if (target == null || attacker == null || target == attacker) return;
            lastHit[(ulong)target.EncounterEntityGUID] = new LastHit { Attacker = (ulong)attacker.EncounterEntityGUID, Type = type, Band = -1 };
        }
        private static readonly MethodInfo bestRange = AccessTools.Method(typeof(BattleSimulationModule_Weapon), "GetBestRangeFromTargetDistance");
        private static readonly HashSet<string> loggedRanges = new HashSet<string>();
        private static float squadronBefore;
        private static bool squadronMeasuring;

        /// <summary>0 short, 1 medium, 2 long (the weapon's own band for the launch distance), -1 none.</summary>
        internal static int Band(BattleSimulationSalvo salvo, BattleSimulationShip target)
        {
            if (salvo.Launcher == null) return -1;
            Vector3 tp;
            Quaternion tr;
            target.GetPositionAndRotationAtTime(salvo.LaunchTime, out tp, out tr);
            return BandAt(salvo.Launcher, (tp - salvo.StartingPosition).magnitude);
        }

        /// <summary>Band of a weapon against a ship at a given time (before the shot is launched).</summary>
        internal static int BandNow(BattleSimulationModule_Weapon weapon, BattleSimulationShip target, double time)
        {
            var own = ShipOfModule(weapon);
            if (own == null) return -1;
            Vector3 tp, op;
            Quaternion tr, or;
            target.GetPositionAndRotationAtTime(time, out tp, out tr);
            own.GetPositionAndRotationAtTime(time, out op, out or);
            return BandAt(weapon, (tp - op).magnitude);
        }

        private static int BandAt(BattleSimulationModule_Weapon weapon, float d)
        {
            if (bestRange == null) return -1;
            var args = new object[] { d, 0f };
            var def = bestRange.Invoke(weapon, args) as EncounterTargetingRangeDefinition;
            if (def == null) return -1;
            string n = def.Name.ToString().ToLowerInvariant();
            if (loggedRanges.Add(n)) Plugin.Log.LogInfo("Deeds: range band '" + def.Name + "'");
            if (n.Contains("short")) return 0;
            if (n.Contains("medium")) return 1;
            if (n.Contains("long")) return 2;
            return -1;
        }

        [HarmonyPatch]
        private static class BattleEvents
        {
            private static MethodBase TargetMethod()
            {
                return AccessTools.Method(typeof(BattleSimulation), nameof(BattleSimulation.RaiseBattleSimulationEvent));
            }

            private static void Prefix(BattleSimulation __instance, EncounterEventType eventType, IBattleSimulationEntity initiator, IBattleSimulationEntity target)
            {
                try
                {
                    switch (eventType)
                    {
                        case EncounterEventType.Attack_HitTarget: OnSalvoHit(initiator as BattleSimulationSalvo, target); break;
                        case EncounterEventType.Destruction: OnDestroyed(initiator as BattleSimulationShip, __instance); break;
                        case EncounterEventType.Squadron_MatchAction_Hit:
                            squadronMeasuring = initiator is BattleSimulationModule_Squadron && target != null;
                            if (squadronMeasuring) squadronBefore = Points(target);
                            break;
                    }
                }
                catch (System.Exception e) { Report(e); }
            }

            private static void Postfix(EncounterEventType eventType, IBattleSimulationEntity initiator, IBattleSimulationEntity target)
            {
                if (eventType != EncounterEventType.Squadron_MatchAction_Hit || !squadronMeasuring) return;
                squadronMeasuring = false;
                try { OnSquadronHit(initiator as BattleSimulationModule_Squadron, target, squadronBefore - Points(target)); }
                catch (System.Exception e) { Report(e); }
            }
        }

        private static bool reported;
        private static void Report(System.Exception e)
        {
            if (reported) return;
            reported = true;
            Plugin.Log.LogWarning("Deeds: " + e);
        }

        private static void OnSalvoHit(BattleSimulationSalvo salvo, IBattleSimulationEntity subTarget)
        {
            if (salvo == null || salvo.Launcher == null) return;
            var attacker = ShipOfModule(salvo.Launcher);
            if (attacker == null) return;
            var def = salvo.Launcher.WeaponModuleDefinition;
            WeaponType type = def != null ? def.Type : WeaponType.Undefined;
            if (type == WeaponType.Flack)
            {
                Add(GameShip(attacker), Key.Flak, salvo.GetPropertyValue(EffectiveDamage));
                return;
            }
            var target = ShipOfEntity(subTarget ?? salvo.SubTarget);
            if (target == null || target == attacker) return;
            lastHit[(ulong)target.EncounterEntityGUID] = new LastHit { Attacker = (ulong)attacker.EncounterEntityGUID, Type = type, Band = Band(salvo, target) };
            if (type == WeaponType.BoardingPod) { lastBoarder[(ulong)target.EncounterEntityGUID] = (ulong)attacker.EncounterEntityGUID; return; }
            if (target.GroupEncounterGUID == attacker.GroupEncounterGUID) return;
            float dmg = salvo.GetPropertyValue(EffectiveDamage);
            if (dmg <= 0f) return;
            var ship = GameShip(attacker);
            switch (FaceHit(salvo, target))
            {
                case 0: Add(ship, Key.DamageFront, dmg); break;
                case 2: Add(ship, Key.DamageBack, dmg); break;
                case HitFace.Top: Add(ship, Key.DamageTop, dmg); break;
                case HitFace.Bottom: Add(ship, Key.DamageBottom, dmg); break;
            }
            if (ShipMods.IsSide(salvo.Launcher.SlotDefinition)) Add(ship, Key.SideDamage, dmg);
        }

        /// <summary>Hull face of the target the salvo strikes (0 front, 1 right, 2 back, 3 left, HitFace.Top / Bottom).</summary>
        internal static int FaceHit(BattleSimulationSalvo salvo, BattleSimulationShip target)
        {
            Vector3 ap, tp;
            Quaternion ar, tr;
            salvo.Launcher.GetPositionAndRotationAtTime(salvo.LaunchTime, out ap, out ar);
            target.GetPositionAndRotationAtTime(salvo.HitTime, out tp, out tr);
            return HitFace.Face(target.EncounterEntityGUID, tp, tr, ap);
        }

        // ------------------------------------------------------------------ captures (boarding)

        private static readonly Dictionary<ulong, ulong> lastBoarder = new Dictionary<ulong, ulong>();

        [HarmonyPatch(typeof(BattleSimulationShip), nameof(BattleSimulationShip.UpdateStatus))]
        private static class CaptureWatch
        {
            private static void Prefix(BattleSimulationShip __instance, out EncounterEntityStatus __state) { __state = __instance.Status; }

            private static void Postfix(BattleSimulationShip __instance, EncounterEntityStatus __state)
            {
                if (__state != EncounterEntityStatus.Alive || __instance.Status != EncounterEntityStatus.Deactivated || !__instance.IsBeingBoarded) return;
                try
                {
                    ulong boarder;
                    if (!lastBoarder.TryGetValue((ulong)__instance.EncounterEntityGUID, out boarder)) return;
                    Ship ship;
                    if (!shipOf.TryGetValue(boarder, out ship) || ship == null) return;
                    Add(ship, Key.Captured, 1f);
                    Plugin.Log.LogInfo(Phase0Logging.Stamp() + " DEED ship " + ship.GUID + " captured battle ship " + (ulong)__instance.EncounterEntityGUID + " by boarding");
                }
                catch (System.Exception e) { Report(e); }
            }
        }

        private static void OnSquadronHit(BattleSimulationModule_Squadron sq, IBattleSimulationEntity target, float damage)
        {
            if (sq == null || damage <= 0f) return;
            var carrier = ShipOfModule(sq);
            if (carrier == null) return;
            bool bomber = sq.SquadronModuleDefinition != null && sq.SquadronModuleDefinition.Type == SquadronModuleDefinition.SquadronType.Bomber;
            var targetShip = target as BattleSimulationShip;
            if (targetShip != null)
            {
                lastHit[(ulong)targetShip.EncounterEntityGUID] = new LastHit { Attacker = (ulong)carrier.EncounterEntityGUID, Type = WeaponType.Undefined, Band = -1 };
                if (bomber && SizeClass(GameShip(targetShip)) >= 1) Add(GameShip(carrier), Key.BomberDamage, damage);
            }
            else if (!bomber) Add(GameShip(carrier), Key.SquadronFlak, damage);
        }

        /// <summary>Fighters guarding a ship shoot down missiles (SquadronControl): squadron flak for the carrier.</summary>
        internal static void FighterFlak(BattleSimulationModule_Squadron sq, float damage)
        {
            try { Add(GameShip(ShipOfModule(sq)), Key.SquadronFlak, damage); } catch { }
        }

        /// <summary>Sector defences of a capital soaked damage for one of its escorts (SectorDefense).</summary>
        internal static void EscortProtected(BattleSimulationShip capital, float damage)
        {
            try { Add(GameShip(capital), Key.EscortProtected, damage); } catch { }
        }

        private static readonly Dictionary<Ship, int> battleKills = new Dictionary<Ship, int>();

        /// <summary>A kill for this ship: the victim's size, behemoth and pirate deeds (victim may be null: size from the battle).</summary>
        internal static void CreditVictim(Ship killer, Ship victim, int size, bool behemoth)
        {
            if (victim != null) { size = SizeClass(victim); behemoth = victim.SimulationObject != null && victim.SimulationObject.Tags.Contains(TagNames.ShipSizeJuggernaut); }
            Add(killer, size == 0 ? Key.KillSmall : size == 1 ? Key.KillMediumShip : Key.KillLarge, 1f);
            if (behemoth) Add(killer, Key.KillBehemoth, 1f);
            if (victim != null && victim.Empire is PirateEmpire) Add(killer, Key.KillPirate, 1f);
        }

        /// <summary>Kills in one battle: the deed holds the ship's best battle so far.</summary>
        internal static void BattleKills(Ship ship, int kills)
        {
            float best = Get(ship, Key.BattleKillsBest);
            if (kills > best) Add(ship, Key.BattleKillsBest, kills - best);
        }

        /// <summary>A kill for this ship: its range band (0-2, -1 none) and weapon type deeds.</summary>
        internal static void CreditKill(Ship killer, WeaponType type, int band)
        {
            if (band == 0) Add(killer, Key.KillShort, 1f);
            else if (band == 1) Add(killer, Key.KillMedium, 1f);
            else if (band == 2) Add(killer, Key.KillLong, 1f);
            switch (type)
            {
                case WeaponType.Beam: Add(killer, Key.KillBeam, 1f); break;
                case WeaponType.Laser: Add(killer, Key.KillLaser, 1f); break;
                case WeaponType.Kinetic:
                case WeaponType.KineticRailgun: Add(killer, Key.KillKinetic, 1f); break;
                case WeaponType.Missile: Add(killer, Key.KillMissile, 1f); break;
            }
        }

        private static void OnDestroyed(BattleSimulationShip dead, BattleSimulation simulation)
        {
            if (dead == null) return;
            LastHit h;
            ulong key = (ulong)dead.EncounterEntityGUID;
            if (!lastHit.TryGetValue(key, out h)) return;
            lastHit.Remove(key);
            Ship killer;
            if (!shipOf.TryGetValue(h.Attacker, out killer) || killer == null) return;
            Ship victim = GameShip(dead);
            if (victim != null && killer.Empire == victim.Empire) return;
            Officers.OnKill(killer);
            CreditKill(killer, h.Type, h.Band);
            CreditVictim(killer, victim, SquadronControl.SizeClass(dead), dead.SimulationObject != null && dead.SimulationObject.Tags.Contains(TagNames.ShipSizeJuggernaut));
            int n;
            battleKills.TryGetValue(killer, out n);
            battleKills[killer] = n + 1;
            MottoBanner.OnKill(killer, simulation);
            Plugin.Log.LogInfo(Phase0Logging.Stamp() + " DEED kill: ship " + killer.GUID + " destroyed battle ship " + key +
                               " (" + h.Type + ", band " + (h.Band >= 0 ? new[] { "Short", "Medium", "Long" }[h.Band] : "-") + ")");
        }

        // ------------------------------------------------------------------ repairs (hull and shield regained) and survival

        private class Sample { public float Hull, Shield, Crew; }
        private static readonly StaticString Crew = "ShipManpowerStock";
        private static readonly Dictionary<ulong, Sample> samples = new Dictionary<ulong, Sample>();

        private static void SampleShip(BattleSimulationShip s, BattleSimulation sim)
        {
            if (s == null || s.Status != EncounterEntityStatus.Alive) return;
            float max;
            float hull = Hull(s, out max), shield = Mathf.Max(0f, s.GetPropertyValue(Shield));
            ulong key = (ulong)s.EncounterEntityGUID;
            Sample prev;
            if (samples.TryGetValue(key, out prev))
            {
                var ship = GameShip(s);
                if (hull > prev.Hull + 0.5f)
                {
                    Add(ship, Key.RepairHealth, hull - prev.Hull);
                    hull += Boost(s, sim, true, (hull - prev.Hull) * HonorificEffects.Of(ship, HonorificEffects.Fx.HullRepair));
                }
                if (shield > prev.Shield + 0.5f)
                {
                    Add(ship, Key.RepairShield, shield - prev.Shield);
                    shield += Boost(s, sim, false, (shield - prev.Shield) * HonorificEffects.Of(ship, HonorificEffects.Fx.ShieldRegen));
                }
                // Medical: part of every crew loss comes back
                float crew = s.GetPropertyValue(Crew);
                if (crew < prev.Crew - 0.01f && sim != null)
                {
                    float back = (prev.Crew - crew) * Officers.Pct(ship, Officers.Kind.Medical);
                    if (back > 0f) { crew += back; s.SetPropertyBaseValue(Crew, crew, sim); }
                }
                prev.Crew = crew;
                prev.Hull = hull;
                prev.Shield = shield;
            }
            else
            {
                if (samples.Count > 4000) samples.Clear();
                samples[key] = new Sample { Hull = hull, Shield = shield, Crew = s.GetPropertyValue(Crew) };
            }
        }

        /// <summary>Honorific bonus on a repair: extra hull (section by section) or shield; returns what was added.</summary>
        private static float Boost(BattleSimulationShip s, BattleSimulation sim, bool hull, float extra)
        {
            if (extra <= 0.5f || sim == null) return 0f;
            float added = 0f;
            if (!hull)
            {
                float max = s.GetPropertyValue(MaxShieldProp), cur = s.GetPropertyValue(Shield);
                float to = Mathf.Min(max, cur + extra);
                if (to > cur) { s.SetPropertyBaseValue(Shield, to, sim); added = to - cur; }
                return added;
            }
            if (s.Sections == null) return 0f;
            foreach (var sec in s.Sections)
            {
                if (sec == null || sec.Status != EncounterEntityStatus.Alive || extra - added <= 0.5f) continue;
                float max = sec.GetPropertyValue(MaxHealth), cur = sec.GetPropertyValue(Health);
                float to = Mathf.Min(max, cur + (extra - added));
                if (to > cur) { sec.SetPropertyBaseValue(Health, to, sim); added += to - cur; }
            }
            return added;
        }

        private static readonly StaticString MaxShieldProp = "MaximumShield";

        [HarmonyPatch(typeof(BattleSimulationShip), nameof(BattleSimulationShip.PhaseUpdate))]
        private static class Repairs
        {
            private static void Postfix(BattleSimulationShip __instance, BattleSimulation simulation)
            {
                try { SampleShip(__instance, simulation); SampleDistance(__instance, simulation); } catch (System.Exception e) { Report(e); }
            }
        }

        // ------------------------------------------------------------------ distance travelled, pack turns (tactical battles)

        private static readonly Dictionary<ulong, Vector3> lastPos = new Dictionary<ulong, Vector3>();
        private static readonly Dictionary<ulong, float> travelled = new Dictionary<ulong, float>();
        private class PackTurns { public int Turns, Led, Member; public int LastPhase = -1; }
        private static readonly Dictionary<ulong, PackTurns> packTurns = new Dictionary<ulong, PackTurns>();

        private static void SampleDistance(BattleSimulationShip s, BattleSimulation sim)
        {
            if (s.Status != EncounterEntityStatus.Alive || sim == null || !sim.IsBattlePhase || !SquadronControl.IsTactical(sim)) return;
            ulong key = (ulong)s.EncounterEntityGUID;
            // the pose at this time: this postfix may run before the one that puts the mod's pose back on the
            // Position field (the game's own update writes its flight path there first)
            Vector3 p = s.GetPositionAtTime(sim.CurrentTime), prev;
            if (lastPos.TryGetValue(key, out prev))
            {
                float d = (p - prev).magnitude;
                if (d > 0.01f && d < 500f) { float t; travelled.TryGetValue(key, out t); travelled[key] = t + d; }
            }
            lastPos[key] = p;
        }

        [HarmonyPatch(typeof(BattleSimulationShip), nameof(BattleSimulationShip.PhaseStart))]
        private static class PackSample
        {
            private static void Postfix(BattleSimulationShip __instance, BattleSimulation simulation)
            {
                try
                {
                    if (__instance.Status != EncounterEntityStatus.Alive || simulation == null || !simulation.IsBattlePhase || !SquadronControl.IsTactical(simulation)) return;
                    ulong key = (ulong)__instance.EncounterEntityGUID;
                    PackTurns t;
                    if (!packTurns.TryGetValue(key, out t)) packTurns[key] = t = new PackTurns();
                    if (t.LastPhase == simulation.CurrentPhaseIndex) return;
                    t.LastPhase = simulation.CurrentPhaseIndex;
                    t.Turns++;
                    ulong leader;
                    if (Squads.PackLeaderOf(key, out leader) && 1 + Squads.EscortsOf(leader).Count >= PackDeedShips)
                    {
                        if (leader == key) t.Led++; else t.Member++;
                    }
                }
                catch (System.Exception e) { Report(e); }
            }
        }

        /// <summary>Battle end: distance travelled, pack battles (in a pack for most of the battle), prototype battles.</summary>
        private static void BattleDeeds(BattleSimulation sim)
        {
            foreach (var s in Ships(sim))
            {
                ulong key = (ulong)s.EncounterEntityGUID;
                var ship = GameShip(s);
                float d;
                if (travelled.TryGetValue(key, out d) && d > 0f) Add(ship, Key.Distance, d);
                if (s.Status != EncounterEntityStatus.Alive) continue;
                PackTurns t;
                if (packTurns.TryGetValue(key, out t) && t.Turns > 0)
                {
                    if (2 * t.Led > t.Turns) Add(ship, Key.PackLed, 1f);
                    else if (2 * t.Member > t.Turns) Add(ship, Key.PackMember, 1f);
                    if (2 * (t.Led + t.Member) > t.Turns)
                        Plugin.Log.LogInfo(Phase0Logging.Stamp() + " DEED battle ship " + key + " fought in a pack: led " + t.Led + ", member " + t.Member + " of " + t.Turns + " turns");
                }
                if (Get(ship, Key.Prototype) >= 1f) Add(ship, Key.PrototypeBattles, 1f);
            }
            foreach (var kv in battleKills) BattleKills(kv.Key, kv.Value);
            battleKills.Clear();
            travelled.Clear();
            lastPos.Clear();
            packTurns.Clear();
            lastBoarder.Clear();
        }

        [HarmonyPatch(typeof(BattleSimulation), nameof(BattleSimulation.LastPhaseStart))]
        private static class BattleEnd
        {
            // before the game's end-of-battle healing: survival with less than 20% hull
            private static void Prefix(BattleSimulation __instance)
            {
                try
                {
                    BattleDeeds(__instance);
                    foreach (var s in Ships(__instance))
                    {
                        if (s.Status != EncounterEntityStatus.Alive) continue;
                        SampleShip(s, __instance);
                        float max, hull = Hull(s, out max);
                        if (max > 0f && hull / max < 0.2f)
                        {
                            Add(GameShip(s), Key.Survived, 1f);
                            Plugin.Log.LogInfo(Phase0Logging.Stamp() + " DEED battle ship " + (ulong)s.EncounterEntityGUID + " survived with " + (100f * hull / max).ToString("0") + "% hull");
                        }
                    }
                }
                catch (System.Exception e) { Report(e); }
            }

            // after it: the healing counts as repairs
            private static void Postfix(BattleSimulation __instance)
            {
                try { foreach (var s in Ships(__instance)) SampleShip(s, __instance); }
                catch (System.Exception e) { Report(e); }
            }
        }

        private static IEnumerable<BattleSimulationShip> Ships(BattleSimulation sim)
        {
            if (sim.Groups == null) yield break;
            foreach (var g in sim.Groups)
            {
                if (g == null || g.Flotillas == null) continue;
                foreach (var f in g.Flotillas)
                {
                    if (f == null || f.Ships == null) continue;
                    foreach (var s in f.Ships) if (s != null) yield return s;
                }
            }
        }

        // ------------------------------------------------------------------ galaxy: siege and curiosities

        private static readonly StaticString SiegePower = "SiegePower";

        [HarmonyPatch(typeof(SiegeStarSystemAction), nameof(SiegeStarSystemAction.ClientEndTurn))]
        private static class Siege
        {
            private static void Postfix(SiegeStarSystemAction __instance)
            {
                try
                {
                    var system = Traverse.Create(__instance).Property("ColonizedStarSystem").GetValue<ColonizedStarSystem>();
                    if (system == null || system.Node == null) return;
                    var game = Game.GetGame();
                    if (game != null && system.GetLastInvasionTurn() == game.Turn) return;
                    foreach (var entity in system.Node.DockedEntities)
                    {
                        var fleet = entity as Fleet;
                        if (fleet == null || fleet.IsDestroyed || fleet.Empire == system.Empire || fleet.Ships == null) continue;
                        if (fleet.GetPropertyValue(SiegePower) <= 0f) continue;
                        foreach (var ship in fleet.Ships) Add(ship, Key.Siege, ship.GetPropertyValue(SiegePower));
                    }
                }
                catch (System.Exception e) { Report(e); }
            }
        }

        private static bool HasExplorationModule(Ship ship)
        {
            if (ship == null || ship.Sections == null) return false;
            foreach (var sec in ship.Sections)
            {
                if (sec == null || sec.Modules == null) continue;
                foreach (var m in sec.Modules)
                    if (m != null && m.Definition != null && m.Definition.Name.ToString().Contains("Exploration")) return true;
            }
            return false;
        }

        [HarmonyPatch(typeof(EventCuriosityDiscoveredWithFleet), MethodType.Constructor,
            new[] { typeof(Empire), typeof(Curiosity), typeof(List<CuriosityEffectInfo>), typeof(bool), typeof(Fleet) })]
        private static class CuriosityExplored
        {
            private static void Postfix(Fleet fleet)
            {
                try
                {
                    if (fleet == null || fleet.Ships == null) return;
                    // the ships that explore: those with an exploration module (all of them if none has one)
                    var explorers = new List<Ship>();
                    foreach (var ship in fleet.Ships) if (HasExplorationModule(ship)) explorers.Add(ship);
                    if (explorers.Count == 0) explorers.AddRange(fleet.Ships);
                    foreach (var ship in explorers) Add(ship, Key.Curiosities, 1f);
                    Plugin.Log.LogInfo("DEED fleet " + fleet.GUID + " explored a curiosity (" + fleet.Ships.Count + " ship(s))");
                }
                catch (System.Exception e) { Report(e); }
            }
        }
    }
}
