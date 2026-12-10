using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using System.Xml;
using Amplitude;
using Amplitude.Unity.Framework;
using Amplitude.Unity.Simulation;
using HarmonyLib;
using UnityEngine;

namespace TacticalCombat
{
    /// <summary>
    /// The bonus of a ship's chosen honorific (Ship Log stage 4, see _Modding/ShipLog.md).
    ///  - In code, at the moment it matters: damage by range band and weapon type, and flak damage (each hit, before
    ///    sector defences soak); accuracy by range band (each shot, before the hit roll); sector defence pools
    ///    (SectorDefense.Build); hull repair and shield regeneration (on top of what the ship regains in battle,
    ///    Deeds); fighter guard flak (SquadronControl).
    ///  - As game effects (descriptors generated into the simulation data): in battle, hull, shield and squadron
    ///    damage, put on the battle ship in its first phase, with its current hull and shield raised by the same
    ///    factor; on the galaxy map, siege power, vision range and movement, put on the ship and kept in step with
    ///    the chosen honorific.
    /// </summary>
    internal static class HonorificEffects
    {
        internal enum Fx
        {
            DamageShort, DamageMedium, DamageLong, DamageAll, AccShort, AccMedium, AccLong, Hull, Shield,
            DamageBeam, DamageLaser, DamageKinetic, DamageMissile, SectorDefence, SquadronFlak, BomberDamage, Flak,
            HullRepair, ShieldRegen, Siege, Vision, Movement,
            // v0.70
            PackLead, AccPack, Stealth, CritDamage, CombatMove, TurnDeg, Boarding, Crew,
            DamageSmall, DamageMediumShip, DamageLarge, DamageFront, DamageBack, DamageTop, DamageBottom, DamagePirate, Salvage, DamageSide,
            AccAll
        }

        private const int FxCount = 41;
        private static readonly Dictionary<string, float[]> table = new Dictionary<string, float[]>();

        private static void T(string id, params object[] fx)
        {
            var v = new float[FxCount];
            for (int i = 0; i + 1 < fx.Length; i += 2) v[(int)(Fx)fx[i]] = System.Convert.ToSingle(fx[i + 1]);
            table[id] = v;
        }

        static HonorificEffects()
        {
            T("Brawler", Fx.DamageShort, 5); T("KnifeFighter", Fx.DamageShort, 10); T("PointBlank", Fx.DamageShort, 15, Fx.Hull, 5);
            T("LineHolder", Fx.AccMedium, 5); T("SteadyGun", Fx.AccMedium, 10); T("Broadside", Fx.AccMedium, 15, Fx.DamageAll, 5);
            T("Spotter", Fx.AccLong, 5); T("Sharpshooter", Fx.AccLong, 10); T("FarReach", Fx.AccLong, 15, Fx.DamageLong, 5);
            T("Unbroken", Fx.Hull, 10);
            T("Lancer", Fx.DamageBeam, 5); T("SearingLance", Fx.DamageBeam, 10); T("Sunspear", Fx.DamageBeam, 15);
            T("Burner", Fx.DamageLaser, 5); T("BrightBlade", Fx.DamageLaser, 10); T("Lightbringer", Fx.DamageLaser, 15);
            T("Hammer", Fx.DamageKinetic, 5); T("Anvil", Fx.DamageKinetic, 10); T("IronRain", Fx.DamageKinetic, 15);
            T("Hunter", Fx.DamageMissile, 5); T("Stalker", Fx.DamageMissile, 10); T("VolleyMaster", Fx.DamageMissile, 15);
            T("ShieldWall", Fx.SectorDefence, 5); T("Bulwark", Fx.SectorDefence, 10); T("Aegis", Fx.SectorDefence, 15, Fx.Shield, 5);
            T("Screen", Fx.SquadronFlak, 5); T("HornetsNest", Fx.SquadronFlak, 10); T("SkyWarden", Fx.SquadronFlak, 15);
            T("Wasp", Fx.BomberDamage, 5); T("ShipBreaker", Fx.BomberDamage, 10); T("LeviathanBane", Fx.BomberDamage, 15);
            T("Umbrella", Fx.Flak, 5); T("FlakWall", Fx.Flak, 10); T("SkyShroud", Fx.Flak, 15);
            T("Mender", Fx.HullRepair, 5); T("Patchwork", Fx.HullRepair, 10); T("Phoenix", Fx.HullRepair, 15);
            T("Recharger", Fx.ShieldRegen, 5); T("BrightShield", Fx.ShieldRegen, 10); T("Everlit", Fx.ShieldRegen, 15);
            T("Besieger", Fx.Siege, 5); T("Wallbreaker", Fx.Siege, 10); T("WorldCracker", Fx.Siege, 15);
            T("Wayfarer", Fx.Vision, 5); T("Pathfinder", Fx.Vision, 10, Fx.Movement, 1); T("FarWanderer", Fx.Vision, 15, Fx.Movement, 1);
            // v0.70
            T("WolfLead", Fx.PackLead, 5); T("PackAlpha", Fx.PackLead, 10); T("HuntMaster", Fx.PackLead, 15, Fx.TurnDeg, 5); // points added to the module effect
            T("Wingmate", Fx.AccPack, 5); T("Packhound", Fx.AccPack, 10); T("FangofthePack", Fx.AccPack, 15, Fx.DamageAll, 5);
            T("Ghost", Fx.Stealth, 10); T("Phantom", Fx.Stealth, 20); T("Nightfall", Fx.Stealth, 30, Fx.CritDamage, 10);
            T("Drifter", Fx.CombatMove, 5); T("Voyager", Fx.CombatMove, 10); T("LongHauler", Fx.CombatMove, 15, Fx.TurnDeg, 2);
            T("Prototype", Fx.Hull, 25); T("ProvenDesign", Fx.Hull, 50); T("ClassLeader", Fx.Hull, 75, Fx.AccAll, 25); // 5x: unique per hull type
            T("Boarder", Fx.Boarding, 10); T("Corsair", Fx.Boarding, 20); T("PrizeTaker", Fx.Boarding, 30, Fx.Crew, 10);
            T("GnatSwatter", Fx.DamageSmall, 5); T("EscortKiller", Fx.DamageSmall, 10); T("SwarmBreaker", Fx.DamageSmall, 15, Fx.AccAll, 5);
            T("CruiserHunter", Fx.DamageMediumShip, 5); T("LineBreaker", Fx.DamageMediumShip, 10); T("FleetScourge", Fx.DamageMediumShip, 15, Fx.Hull, 5);
            T("GiantSlayer", Fx.DamageLarge, 5); T("TitanKiller", Fx.DamageLarge, 10); T("DreadnoughtBane", Fx.DamageLarge, 15, Fx.Hull, 5);
            T("Jouster", Fx.DamageFront, 5); T("RamsHead", Fx.DamageFront, 10); T("Head-On", Fx.DamageFront, 15, Fx.Hull, 5);
            T("Backstabber", Fx.DamageBack, 5); T("SternChaser", Fx.DamageBack, 10); T("WolfattheDoor", Fx.DamageBack, 15, Fx.CombatMove, 5);
            T("HighGround", Fx.DamageTop, 5); T("Overhead", Fx.DamageTop, 10); T("DeathfromAbove", Fx.DamageTop, 15, Fx.AccAll, 5);
            T("KeelCutter", Fx.DamageBottom, 5); T("DeepStrike", Fx.DamageBottom, 10); T("FromtheAbyss", Fx.DamageBottom, 15, Fx.Hull, 5);
            T("PirateHunter", Fx.DamagePirate, 10); T("PrivateersBane", Fx.DamagePirate, 20); T("ScourgeoftheLanes", Fx.DamagePirate, 30, Fx.Salvage, 10);
            T("BehemothSlayer", Fx.DamageLarge, 30, Fx.Hull, 30);
            T("HatTrick", Fx.DamageAll, 10); T("Rampage", Fx.DamageAll, 20); T("Annihilator", Fx.DamageAll, 30, Fx.AccAll, 10);
            T("Gunwale", Fx.DamageSide, 5); T("RakingFire", Fx.DamageSide, 10); T("ShipoftheLine", Fx.DamageSide, 15, Fx.Shield, 5);
        }

        /// <summary>A ship's bonus from its chosen honorific: a fraction (0.05 = +5%), or points for Movement.</summary>
        internal static float Of(Ship ship, Fx fx)
        {
            var e = ShipLog.Get(ship, false);
            float[] v;
            if (e == null || e.Honorific.Length == 0 || !table.TryGetValue(e.Honorific, out v)) return 0f;
            return fx == Fx.Movement || fx == Fx.TurnDeg ? v[(int)fx] : v[(int)fx] / 100f;
        }

        // ------------------------------------------------------------------ descriptors (simulation data)

        private const string GalaxyType = "TacticalHonorific", BattleType = "TacticalHonorificBattle";
        internal static string GalaxyName(string id) { return "TacticalHonorific" + id; }
        internal static string BattleName(string id) { return "TacticalHonorificBattle" + id; }
        /// <summary>Hull only, for a battle ship that came without the galaxy descriptor (the hull bonus is a galaxy one).</summary>
        internal static string HullName(string id) { return "TacticalHonorificHull" + id; }
        private const string HullType = "TacticalHonorificHull";
        // the game's own path for a ship's sections (core sections carry ClassSectionCore)
        private const string SectionsPath = "ClassShip/ClassSection,ClassSectionCore";

        private static bool HasGalaxy(float[] v) { return v[(int)Fx.Siege] > 0f || v[(int)Fx.Vision] > 0f || v[(int)Fx.Movement] > 0f || v[(int)Fx.Crew] > 0f || v[(int)Fx.Hull] > 0f; }
        private static bool HasBattle(float[] v) { return v[(int)Fx.Shield] > 0f || v[(int)Fx.SquadronFlak] > 0f || v[(int)Fx.BomberDamage] > 0f; }

        internal static void AddDescriptors(XmlDocument doc)
        {
            var root = doc.DocumentElement;
            foreach (XmlElement x in doc.GetElementsByTagName("SimulationDescriptor"))
                if (x.GetAttribute("Name").StartsWith("TacticalHonorific")) return;
            foreach (var kv in table)
            {
                var v = kv.Value;
                if (HasGalaxy(v))
                {
                    var d = Descriptor(doc, GalaxyName(kv.Key), GalaxyType);
                    if (v[(int)Fx.Siege] > 0f) Mod(doc, d, "SiegePower", "Percent", v[(int)Fx.Siege] / 100f, "ClassShip");
                    if (v[(int)Fx.Vision] > 0f) Mod(doc, d, "VisionRange", "Percent", v[(int)Fx.Vision] / 100f, "ClassShip");
                    if (v[(int)Fx.Movement] > 0f) Mod(doc, d, "MaximumMovement", "Addition", v[(int)Fx.Movement], "ClassShip");
                    if (v[(int)Fx.Crew] > 0f) Mod(doc, d, "MaximumShipManpower", "Percent", v[(int)Fx.Crew] / 100f, "ClassShip");
                    if (v[(int)Fx.Hull] > 0f) Mod(doc, d, "MaximumHealth", "Percent", v[(int)Fx.Hull] / 100f, SectionsPath);
                    root.AppendChild(d);
                }
                if (v[(int)Fx.Hull] > 0f)
                {
                    var h = Descriptor(doc, HullName(kv.Key), HullType);
                    Mod(doc, h, "MaximumHealth", "Percent", v[(int)Fx.Hull] / 100f, SectionsPath);
                    root.AppendChild(h);
                }
                if (HasBattle(v))
                {
                    var d = Descriptor(doc, BattleName(kv.Key), BattleType);
                    if (v[(int)Fx.Shield] > 0f) Mod(doc, d, "MaximumShield", "Percent", v[(int)Fx.Shield] / 100f, "ClassShip");
                    float sq = v[(int)Fx.SquadronFlak] + v[(int)Fx.BomberDamage];
                    if (sq > 0f) Mod(doc, d, "Damage", "Percent", sq / 100f, "ClassShip/ClassSection/ClassModuleSquadron");
                    root.AppendChild(d);
                }
            }
        }

        private static XmlElement Descriptor(XmlDocument doc, string name, string type)
        {
            var d = doc.CreateElement("SimulationDescriptor");
            d.SetAttribute("Name", name);
            d.SetAttribute("Type", type);
            return d;
        }

        private static void Mod(XmlDocument doc, XmlElement d, string prop, string op, float value, string path)
        {
            var m = doc.CreateElement("Modifier");
            m.SetAttribute("TargetProperty", prop);
            m.SetAttribute("Operation", op);
            m.SetAttribute("Value", value.ToString(CultureInfo.InvariantCulture));
            m.SetAttribute("Path", path);
            d.AppendChild(m);
        }

        private static SimulationDescriptor Find(string name)
        {
            var db = Databases.GetDatabase<SimulationDescriptor>();
            SimulationDescriptor d;
            return db != null && db.TryGetValue(name, out d) ? d : null;
        }

        // ------------------------------------------------------------------ galaxy: keep each ship's descriptor in step

        private static readonly Dictionary<Ship, string> galaxyApplied = new Dictionary<Ship, string>();
        private static int nextSync;

        /// <summary>From Plugin.Update: every two seconds, and right after a change in the Ship Log.</summary>
        internal static void Update()
        {
            if (Time.frameCount < nextSync) return;
            nextSync = Time.frameCount + 120;
            try { Sync(); }
            catch (System.Exception e) { if (!syncError) Plugin.Log.LogWarning("HonorificEffects: " + e.Message); syncError = true; }
        }

        private static bool syncError;
        internal static void SyncSoon() { nextSync = 0; Capacity.SyncSoon(); }

        /// <summary>An honorific of the third rank (its main bonus +15 %): +2 module capacity (Capacity).</summary>
        internal static bool IsTopRank(string id)
        {
            var d = Honorifics.ById(id);
            return d != null && d.Stage >= 3;
        }

        private static void Sync()
        {
            var dead = new List<Ship>();
            foreach (var kv in galaxyApplied) if (kv.Key == null || kv.Key.Disposed) dead.Add(kv.Key);
            foreach (var s in dead) galaxyApplied.Remove(s);
            foreach (var ship in ShipLog.Ships())
            {
                if (ship == null || ship.Disposed || ship.SimulationObject == null) continue;
                var e = ShipLog.Get(ship, false);
                float[] v;
                string want = e != null && e.Honorific.Length > 0 && table.TryGetValue(e.Honorific, out v) && HasGalaxy(v) ? GalaxyName(e.Honorific) : "";
                string have;
                if (galaxyApplied.TryGetValue(ship, out have) && have == want) continue;
                float max0 = ship.MaximumHealth, ratio = max0 > 0f ? Mathf.Clamp01(ship.Health / max0) : 1f;
                ship.SimulationObject.RemoveDescriptorsByType(GalaxyType); // also one restored from a save
                if (want.Length > 0)
                {
                    var d = Find(want);
                    if (d == null) { Plugin.Log.LogWarning("HonorificEffects: descriptor " + want + " not found"); want = ""; }
                    else ship.AddDescriptor(d);
                }
                ship.Refresh();
                if (Mathf.Abs(ship.MaximumHealth - max0) > 0.5f) { ship.SetHealth(ratio); ship.Refresh(); } // as damaged as before, in share of its hull
                galaxyApplied[ship] = want;
                Plugin.Log.LogInfo("HonorificEffects: ship " + ship.GUID + (want.Length > 0 ? " gains " + want : " has no galaxy honorific bonus"));
            }
        }

        // ------------------------------------------------------------------ battle: hull, shield, squadrons

        private static readonly HashSet<ulong> battleApplied = new HashSet<ulong>();
        private static readonly StaticString Health = "Health", MaxHealth = "MaximumHealth", Shield = "Shield", MaxShield = "MaximumShield";

        [HarmonyPatch(typeof(BattleSimulationShip), nameof(BattleSimulationShip.PhaseStart))]
        private static class BattleDescriptor
        {
            private static void Postfix(BattleSimulationShip __instance, BattleSimulation simulation)
            {
                if (__instance.Status != EncounterEntityStatus.Alive) return;
                ulong guid = __instance.EncounterEntityGUID;
                if (battleApplied.Contains(guid)) return;
                try
                {
                    var ship = Deeds.GameShipOf(__instance);
                    if (ship == null) return;
                    battleApplied.Add(guid);
                    if (battleApplied.Count > 4000) battleApplied.Clear();
                    var e = ShipLog.Get(ship, false);
                    float[] v;
                    if (e == null || e.Honorific.Length == 0 || !table.TryGetValue(e.Honorific, out v)) return;
                    var add = new List<SimulationDescriptor>();
                    if (HasBattle(v)) add.Add(Find(BattleName(e.Honorific)));
                    if (v[(int)Fx.Hull] > 0f && !__instance.SimulationObject.Tags.Contains(GalaxyName(e.Honorific))) add.Add(Find(HullName(e.Honorific)));
                    if (add.Count == 0) return;
                    if (add.Contains(null)) { Plugin.Log.LogWarning("HonorificEffects: battle descriptor for " + e.Honorific + " not found"); return; }
                    // current hull and shield rise with their maximum (the ship starts the battle as healthy as before)
                    var before = new List<KeyValuePair<BattleSimulationShipSection, float>>();
                    if (__instance.Sections != null)
                        foreach (var s in __instance.Sections)
                            if (s != null) before.Add(new KeyValuePair<BattleSimulationShipSection, float>(s, s.GetPropertyValue(MaxHealth)));
                    float shieldMax0 = __instance.GetPropertyValue(MaxShield);
                    foreach (var d in add) __instance.AddDescriptor(d, simulation);
                    foreach (var kv in before)
                    {
                        float max1 = kv.Key.GetPropertyValue(MaxHealth), cur = kv.Key.GetPropertyValue(Health);
                        if (kv.Value > 0f && max1 > kv.Value + 0.5f) kv.Key.SetPropertyBaseValue(Health, cur * max1 / kv.Value, simulation);
                    }
                    float shieldMax1 = __instance.GetPropertyValue(MaxShield), sh = __instance.GetPropertyValue(Shield);
                    if (shieldMax0 > 0f && shieldMax1 > shieldMax0 + 0.5f) __instance.SetPropertyBaseValue(Shield, sh * shieldMax1 / shieldMax0, simulation);
                    foreach (var d in add) Plugin.Log.LogInfo(Phase0Logging.Stamp() + " HONORIFIC battle ship " + guid + " gains " + d.Name);
                }
                catch (System.Exception ex) { Plugin.Log.LogWarning("HonorificEffects: battle: " + ex.Message); }
            }
        }

        // ------------------------------------------------------------------ battle: damage (each hit) and accuracy (each shot)

        private static readonly HashSet<BattleSimulationSalvo> boosted = new HashSet<BattleSimulationSalvo>();
        private static readonly StaticString EffectiveDamage = "EffectiveDamage", Accuracy = "Accuracy";

        [HarmonyPatch]
        [HarmonyPriority(Priority.First)] // before SectorDefense soaks the damage
        private static class SalvoEvents
        {
            private static MethodBase TargetMethod()
            {
                return AccessTools.Method(typeof(BattleSimulation), nameof(BattleSimulation.RaiseBattleSimulationEvent));
            }

            private static void Prefix(BattleSimulation __instance, EncounterEventType eventType, IBattleSimulationEntity initiator, IBattleSimulationEntity target)
            {
                if (eventType != EncounterEventType.Attack_HitShield && eventType != EncounterEventType.Attack_PrepareHitTarget &&
                    eventType != EncounterEventType.Attack_PrepareSalvoLaunched) return;
                var salvo = initiator as BattleSimulationSalvo;
                if (salvo == null || salvo.Launcher == null) return;
                try
                {
                    if (eventType == EncounterEventType.Attack_PrepareSalvoLaunched) { AddAccuracy(salvo, target, __instance.CurrentTime); OfficerLaunch(salvo); Overcharge.OnLaunch(salvo, __instance); }
                    else if (Emp.OnHit(salvo, eventType, target, __instance)) { } // EMP: no damage, disables on the real hit
                    else if (boosted.Add(salvo)) AddDamage(salvo);
                    if (eventType == EncounterEventType.Attack_PrepareHitTarget) CoreArmour(salvo, target);
                    if (boosted.Count > 20000) boosted.Clear();
                }
                catch (System.Exception e) { if (!hitError) Plugin.Log.LogWarning("HonorificEffects: hit: " + e.Message); hitError = true; }
            }
        }

        private static bool hitError;

        private static void AddDamage(BattleSimulationSalvo salvo)
        {
            var ship = Deeds.GameShipOf(Deeds.ShipOfModule(salvo.Launcher));
            if (ship == null) return;
            var def = salvo.Launcher.WeaponModuleDefinition;
            WeaponType type = def != null ? def.Type : WeaponType.Undefined;
            float bonus;
            if (type == WeaponType.Flack) bonus = Of(ship, Fx.Flak) + Officers.Pct(ship, Officers.Kind.Flak);
            else if (type == WeaponType.BoardingPod) bonus = Officers.Pct(ship, Officers.Kind.Boarding) + Of(ship, Fx.Boarding);
            else
            {
                bonus = TypeShare(ship, type) + ShipMods.ForwardBonus(ship, salvo.Launcher) + TargetShare(ship, salvo);
                if (Of(ship, Fx.DamageShort) + Of(ship, Fx.DamageMedium) + Of(ship, Fx.DamageLong) > 0f)
                {
                    var target = Deeds.ShipOfEntity(salvo.SubTarget);
                    int band = target != null ? Deeds.Band(salvo, target) : -1;
                    if (band == 0) bonus += Of(ship, Fx.DamageShort);
                    else if (band == 1) bonus += Of(ship, Fx.DamageMedium);
                    else if (band == 2) bonus += Of(ship, Fx.DamageLong);
                }
            }
            float flat = Overcharge.FlatFor(salvo);
            if (bonus <= 0f && flat <= 0f) return;
            float dmg = salvo.GetPropertyValue(EffectiveDamage);
            if (dmg <= 0f) return;
            salvo.SetPropertyBaseValue(EffectiveDamage, (dmg + flat) * (1f + bonus));
            salvo.Refresh();
        }

        private static void AddAccuracy(BattleSimulationSalvo salvo, IBattleSimulationEntity target, double now)
        {
            var ship = Deeds.GameShipOf(Deeds.ShipOfModule(salvo.Launcher));
            if (ship == null) return;
            float s = Of(ship, Fx.AccShort), m = Of(ship, Fx.AccMedium), l = Of(ship, Fx.AccLong);
            float bonus = Officers.Pct(ship, Officers.Kind.FireControl) + Of(ship, Fx.AccAll);
            float pack = Of(ship, Fx.AccPack);
            ulong leader;
            var own = Deeds.ShipOfModule(salvo.Launcher);
            if (pack > 0f && own != null && Squads.PackLeaderOf((ulong)own.EncounterEntityGUID, out leader)) bonus += pack;
            if (s + m + l > 0f)
            {
                var targetShip = Deeds.ShipOfEntity(target);
                int band = targetShip != null ? Deeds.BandNow(salvo.Launcher, targetShip, now) : -1;
                bonus += band == 0 ? s : band == 1 ? m : band == 2 ? l : 0f;
            }
            if (bonus <= 0f) return;
            float baseValue = salvo.SimulationObject.GetPropertyBaseValue(Accuracy);
            salvo.SetPropertyBaseValue(Accuracy, baseValue + bonus);
            salvo.Refresh();
        }

        private static readonly StaticString SalvoHealth = "Health", CritDamageBonus = "CriticalHitDamageBonus";

        /// <summary>Raise the salvo's final accuracy by 'points' (0.05 = 5 points), whatever percent modifiers apply on top of its base.</summary>
        private static void AddAbsoluteAccuracy(BattleSimulationSalvo salvo, float points)
        {
            float b = salvo.SimulationObject.GetPropertyBaseValue(Accuracy), f = salvo.GetPropertyValue(Accuracy);
            float scale = b > 0f && f > 0f ? f / b : 1f;
            salvo.SetPropertyBaseValue(Accuracy, b + points / scale);
            salvo.Refresh();
        }

        /// <summary>Damage share that depends on the target and the weapon slot: target size, pirates, hull face hit, side-mounted weapon.</summary>
        private static float TargetShare(Ship ship, BattleSimulationSalvo salvo)
        {
            float b = 0f;
            if (Of(ship, Fx.DamageSide) > 0f && ShipMods.IsSide(salvo.Launcher.SlotDefinition)) b += Of(ship, Fx.DamageSide);
            var target = Deeds.ShipOfEntity(salvo.SubTarget ?? salvo.Target);
            if (target == null) return b;
            int size = SquadronControl.SizeClass(target);
            b += Of(ship, size == 0 ? Fx.DamageSmall : size == 1 ? Fx.DamageMediumShip : Fx.DamageLarge);
            float pirate = Of(ship, Fx.DamagePirate);
            if (pirate > 0f) { var gs = Deeds.GameShipOf(target); if (gs != null && gs.Empire is PirateEmpire) b += pirate; }
            if (Of(ship, Fx.DamageFront) + Of(ship, Fx.DamageBack) + Of(ship, Fx.DamageTop) + Of(ship, Fx.DamageBottom) > 0f)
            {
                switch (Deeds.FaceHit(salvo, target))
                {
                    case 0: b += Of(ship, Fx.DamageFront); break;
                    case 2: b += Of(ship, Fx.DamageBack); break;
                    case HitFace.Top: b += Of(ship, Fx.DamageTop); break;
                    case HitFace.Bottom: b += Of(ship, Fx.DamageBottom); break;
                }
            }
            return b;
        }

        /// <summary>At launch: Intelligence (an extra critical hit roll), Missile and Boarding officers (more salvo health).</summary>
        private static void OfficerLaunch(BattleSimulationSalvo salvo)
        {
            var ship = Deeds.GameShipOf(Deeds.ShipOfModule(salvo.Launcher));
            if (ship == null || Officers.Of(ship) == null || Officers.Of(ship).Count == 0) return;
            float crit = Officers.Pct(ship, Officers.Kind.Intelligence);
            if (crit > 0f && UnityEngine.Random.value < crit && BattleSimulationModule_Weapon.CriticalHitDescriptor != null)
            {
                salvo.AddDescriptor(BattleSimulationModule_Weapon.CriticalHitDescriptor);
                salvo.Refresh();
            }
            float critDmg = Of(ship, Fx.CritDamage);
            if (critDmg > 0f) { salvo.SetPropertyBaseValue(CritDamageBonus, salvo.SimulationObject.GetPropertyBaseValue(CritDamageBonus) + critDmg); salvo.Refresh(); }
            var def = salvo.Launcher.WeaponModuleDefinition;
            WeaponType type = def != null ? def.Type : WeaponType.Undefined;
            float hp = type == WeaponType.Missile ? Officers.Pct(ship, Officers.Kind.Missile) : type == WeaponType.BoardingPod ? Officers.Pct(ship, Officers.Kind.Boarding) : 0f;
            if (hp > 0f)
            {
                float h = salvo.GetPropertyValue(SalvoHealth);
                if (h > 0f) { salvo.SetPropertyBaseValue(SalvoHealth, h * (1f + hp)); salvo.Refresh(); }
            }
        }

        /// <summary>Engineering: less damage to the target ship's core section.</summary>
        private static void CoreArmour(BattleSimulationSalvo salvo, IBattleSimulationEntity target)
        {
            var section = (target ?? salvo.SubTarget) as BattleSimulationShipSection;
            if (section == null || section.Ship == null || section.SimulationObject == null || !section.SimulationObject.Tags.Contains(TagNames.ClassSectionCore)) return;
            float cut = Officers.Pct(Deeds.GameShipOf(section.Ship), Officers.Kind.Engineering);
            if (cut <= 0f) return;
            float dmg = salvo.GetPropertyValue(EffectiveDamage);
            if (dmg <= 0f) return;
            salvo.SetPropertyBaseValue(EffectiveDamage, dmg * Mathf.Max(0f, 1f - cut));
            salvo.Refresh();
        }

        internal static void ClearBattle() { boosted.Clear(); }

        // ------------------------------------------------------------------ shown figures: the ship's damage includes its bonus

        /// <summary>
        /// The always-on damage share of a weapon type for this ship (0.1 = +10%): honorific (all weapons and the
        /// type) and officer of the type. The same share is added to each hit (AddDamage).
        /// </summary>
        internal static float TypeShare(Ship ship, WeaponType type)
        {
            if (ship == null) return 0f;
            float b = Of(ship, Fx.DamageAll);
            switch (type)
            {
                case WeaponType.Beam: b += Of(ship, Fx.DamageBeam) + Officers.Pct(ship, Officers.Kind.Beam); break;
                case WeaponType.Laser: b += Of(ship, Fx.DamageLaser) + Officers.Pct(ship, Officers.Kind.Laser); break;
                case WeaponType.Kinetic: case WeaponType.KineticRailgun: b += Of(ship, Fx.DamageKinetic) + Officers.Pct(ship, Officers.Kind.Kinetics); break;
                case WeaponType.Missile: b += Of(ship, Fx.DamageMissile) + Officers.Pct(ship, Officers.Kind.Missile); break;
            }
            return b;
        }

        private static WeaponType TypeOfGetter(string getter)
        {
            switch (getter)
            {
                case "get_KineticPower": return WeaponType.Kinetic;
                case "get_MissilePower": return WeaponType.Missile;
                case "get_LaserPower": return WeaponType.Laser;
                case "get_BeamPower": return WeaponType.Beam;
            }
            return WeaponType.Undefined;
        }

        /// <summary>A range band's DPS: the type shares weighted by the design's damage per type, plus the band's honorific.</summary>
        private static float BandShare(Ship ship, Ship design, int band)
        {
            float k = design.GetPropertyValue(SimulationProperties.Ship.DamagePerSecondKinetic), m = design.GetPropertyValue(SimulationProperties.Ship.DamagePerSecondMissile),
                  l = design.GetPropertyValue(SimulationProperties.Ship.DamagePerSecondLaser), b = design.GetPropertyValue(SimulationProperties.Ship.DamagePerSecondBeam);
            float sum = k + m + l + b;
            float share = sum > 0f
                ? (k * TypeShare(ship, WeaponType.Kinetic) + m * TypeShare(ship, WeaponType.Missile) + l * TypeShare(ship, WeaponType.Laser) + b * TypeShare(ship, WeaponType.Beam)) / sum
                : Of(ship, Fx.DamageAll);
            return share + Of(ship, band == 0 ? Fx.DamageShort : band == 1 ? Fx.DamageMedium : Fx.DamageLong);
        }

        /// <summary>
        /// Ship Log (the game's design window bound to one ship): its kinetic / missile / laser / beam power and its
        /// short / medium / long range DPS include the ship's honorific and officer damage bonuses. The game takes
        /// these figures from the design, which knows nothing of the ship's honorific.
        /// </summary>
        [HarmonyPatch]
        private static class LogFigures
        {
            private static IEnumerable<MethodBase> TargetMethods()
            {
                foreach (var n in new[] { "KineticPower", "MissilePower", "LaserPower", "BeamPower", "DPSAtShortRange", "DPSAtMediumRange", "DPSAtLongRange" })
                {
                    var g = AccessTools.PropertyGetter(typeof(GuiShipDesign), n);
                    if (g != null) yield return g;
                }
            }

            private static void Postfix(GuiShipDesign __instance, MethodBase __originalMethod, ref float __result)
            {
                if (__result <= 0f) return;
                try
                {
                    var ship = ShipLog.ShipShownWith(__instance);
                    if (ship == null || __instance.ShipDesign == null || __instance.ShipDesign.Ship == null) return;
                    string n = __originalMethod.Name;
                    float share = n == "get_DPSAtShortRange" ? BandShare(ship, __instance.ShipDesign.Ship, 0)
                                : n == "get_DPSAtMediumRange" ? BandShare(ship, __instance.ShipDesign.Ship, 1)
                                : n == "get_DPSAtLongRange" ? BandShare(ship, __instance.ShipDesign.Ship, 2)
                                : TypeShare(ship, TypeOfGetter(n));
                    if (share != 0f) __result *= 1f + share;
                }
                catch { }
            }
        }

        /// <summary>Ship panels and tooltips (GuiShip: one real ship): the weapon type powers include the same bonus.</summary>
        [HarmonyPatch]
        private static class ShipFigures
        {
            private static IEnumerable<MethodBase> TargetMethods()
            {
                foreach (var n in new[] { "KineticPower", "MissilePower", "LaserPower", "BeamPower" })
                {
                    var g = AccessTools.PropertyGetter(typeof(GuiShip), n);
                    if (g != null) yield return g;
                }
            }

            private static void Postfix(GuiShip __instance, MethodBase __originalMethod, ref float __result)
            {
                if (__result <= 0f) return;
                try
                {
                    float share = TypeShare(__instance.Ship, TypeOfGetter(__originalMethod.Name));
                    if (share != 0f) __result *= 1f + share;
                }
                catch { }
            }
        }
    }
}
