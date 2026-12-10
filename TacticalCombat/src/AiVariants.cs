using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using System.Xml;
using Amplitude.Unity.Framework;
using HarmonyLib;

namespace TacticalCombat
{
    /// <summary>
    /// AI design variants and fleet-level picking (AiFleets.md, stages 4 and 5).
    ///  - Data: per major faction one empty starting design per variant ("Tactical" + variant + "_" + hull), on the hull
    ///    of its AI kind, with a readable name. Unlocked for an AI empire by order at turn start once it can build the hull.
    ///  - Design: the AI's own design job designs and upgrades every variant like its other designs (added to the job's
    ///    design list); the mod steers its slots every time: the variant's weapon family in its weapon slots (one in four
    ///    left to the AI for character), flak first on carriers and Fleet Support, repair bots on Fleet Support,
    ///    fleet and flotilla support modules on carriers and Fleet Support, the Pack Lead family on pack leaders, and no
    ///    capital-escort module on small attackers (so they can pack). Large battleships get weapon slots before
    ///    squadron bays. A variant whose weapon tech is missing is not designed.
    ///  - Building (ProduceAFleet): each ship of a kind is drawn among the ready variants of that kind (a ready variant
    ///    has its weapon or squadrons), weighted by what the main enemy fielded in battle and how the variant fared
    ///    (AiIntel), with a floor share. Per task force (the colony's hangar, plus the fleet it completes): small
    ///    attackers come in trios of one weapon (a pack), pack leaders lead an unled trio's weapon or start a new pack,
    ///    and a kind with two ships of one variant draws its next ship from the others. The same pick is kept while the
    ///    AI re-evaluates, until the ship is in the hangar.
    ///  - Vanilla's own five designs stay the fallback whenever a kind has no ready variant.
    /// </summary>
    internal static class AiVariants
    {
        private static BepInEx.Configuration.ConfigEntry<bool> enabled;
        internal static bool On { get { return enabled != null && enabled.Value && AiComposition.On; } }

        internal static void Init(BepInEx.Configuration.ConfigFile config)
        {
            enabled = config.Bind("AI", "FleetVariants", true,
                "AI empires design and build variants of each ship kind (Brawler, Laser, Beam, Missile, Carrier, Fleet Support, pack leaders), drawn per fleet by what their enemies field in battle. Needs FleetComposition.");
        }

        internal enum Profile { Brawler, Laser, Beam, Missile, Carrier, FleetSupport }
        internal enum Kind { SmallAttacker, PackLead, SmallCarrier, MediumAttacker, MediumSupport, Large }

        internal class Variant
        {
            public string Prefix, Hull, Role, Title, Description;
            public Kind Kind; public Profile Profile;
            public bool Battleship { get { return Kind == Kind.Large && IsWeapon; } }
            public bool IsWeapon { get { return Profile <= Profile.Missile; } }
        }

        private static Variant V(string key, string hull, string role, Kind kind, Profile profile, string title, string description)
        {
            return new Variant { Prefix = "Tactical" + key + "_", Hull = hull, Role = role, Kind = kind, Profile = profile, Title = title, Description = description };
        }

        internal static readonly Variant[] All =
        {
            V("Brawler", "HullSmall01", "ShipRoleSmallAttacker", Kind.SmallAttacker, Profile.Brawler, "Brawler", "Small attacker with kinetic guns for short range: strong against shields. Flies in packs."),
            V("LaserBoat", "HullSmall01", "ShipRoleSmallAttacker", Kind.SmallAttacker, Profile.Laser, "Laser Boat", "Small attacker with lasers for medium range: strong against armour. Flies in packs."),
            V("BeamBoat", "HullSmall01", "ShipRoleSmallAttacker", Kind.SmallAttacker, Profile.Beam, "Beam Boat", "Small attacker with beams, the same at every range: strong against armour and fast ships. Flies in packs."),
            V("MissileBoat", "HullSmall01", "ShipRoleSmallAttacker", Kind.SmallAttacker, Profile.Missile, "Missile Boat", "Small attacker with missiles for long range: strong against slow, shielded ships. Flies in packs."),
            V("PackLeadBrawler", "HullSmall02", "ShipRoleSmallSupport", Kind.PackLead, Profile.Brawler, "Brawler Pack Leader", "Leads a pack of Brawlers: kinetic guns and a Pack Lead module for the whole pack."),
            V("PackLeadLaser", "HullSmall02", "ShipRoleSmallSupport", Kind.PackLead, Profile.Laser, "Laser Pack Leader", "Leads a pack of Laser Boats: lasers and a Pack Lead module for the whole pack."),
            V("PackLeadBeam", "HullSmall02", "ShipRoleSmallSupport", Kind.PackLead, Profile.Beam, "Beam Pack Leader", "Leads a pack of Beam Boats: beams and a Pack Lead module for the whole pack."),
            V("PackLeadMissile", "HullSmall02", "ShipRoleSmallSupport", Kind.PackLead, Profile.Missile, "Missile Pack Leader", "Leads a pack of Missile Boats: missiles and a Pack Lead module for the whole pack."),
            V("PackLeadCarrier", "HullSmall02", "ShipRoleSmallSupport", Kind.PackLead, Profile.Carrier, "Carrier Pack Leader", "Leads a pack of Small Carriers: a squadron, flak and a squadron Pack Lead module for the whole pack."),
            V("SmallCarrier", "HullSmall02", "ShipRoleSmallSupport", Kind.SmallCarrier, Profile.Carrier, "Small Carrier", "Small ship with one squadron, flak and support modules: strong against fast, light ships, missiles and squadrons. Flies in packs."),
            V("BrawlerShip", "HullMedium01", "ShipRoleMediumAttacker", Kind.MediumAttacker, Profile.Brawler, "Brawler Ship", "Medium hunter with kinetic guns for short range: strong against shields."),
            V("LaserShip", "HullMedium01", "ShipRoleMediumAttacker", Kind.MediumAttacker, Profile.Laser, "Laser Ship", "Medium hunter with lasers for medium range: strong against armour."),
            V("BeamShip", "HullMedium01", "ShipRoleMediumAttacker", Kind.MediumAttacker, Profile.Beam, "Beam Ship", "Medium hunter with beams, the same at every range: strong against armour and fast ships."),
            V("MissileShip", "HullMedium01", "ShipRoleMediumAttacker", Kind.MediumAttacker, Profile.Missile, "Missile Ship", "Medium hunter with missiles for long range: strong against slow, shielded ships."),
            V("LightCarrier", "HullMedium02", "ShipRoleMediumSupport", Kind.MediumSupport, Profile.Carrier, "Light Carrier", "Medium coordinator with squadrons, flak and fleet support modules: strong against fast, light ships, missiles and squadrons."),
            V("LightFleetSupport", "HullMedium02", "ShipRoleMediumSupport", Kind.MediumSupport, Profile.FleetSupport, "Light Fleet Support", "Medium coordinator with support squadrons, flak and fleet and flotilla support modules: for larger fleets."),
            V("Carrier", "HullLarge01", "ShipRoleCarrier", Kind.Large, Profile.Carrier, "Carrier", "Large carrier with squadrons, flak and fleet support modules: strong against fast, light ships, missiles and squadrons."),
            V("BrawlerBattleship", "HullLarge01", "ShipRoleCarrier", Kind.Large, Profile.Brawler, "Brawler Battleship", "Large battleship with kinetic guns for short range: strong against shields."),
            V("LaserBattleship", "HullLarge01", "ShipRoleCarrier", Kind.Large, Profile.Laser, "Laser Battleship", "Large battleship with lasers for medium range: strong against armour."),
            V("BeamBattleship", "HullLarge01", "ShipRoleCarrier", Kind.Large, Profile.Beam, "Beam Battleship", "Large battleship with beams, the same at every range: strong against armour and fast ships."),
            V("MissileBattleship", "HullLarge01", "ShipRoleCarrier", Kind.Large, Profile.Missile, "Missile Battleship", "Large battleship with missiles for long range: strong against slow, shielded ships."),
            V("FleetSupport", "HullLarge01", "ShipRoleCarrier", Kind.Large, Profile.FleetSupport, "Fleet Support", "Large support ship with support squadrons, flak and fleet and flotilla support modules: for larger fleets."),
        };

        private static readonly string[] Factions = { "Terrans", "Sophons", "Cravers", "Vaulters", "Horatio", "Templars", "TimeLords", "Unfallen", "Vampirilis", "Venetians", "UmbralChoir", "MajorHisshos" };

        internal static Variant Find(string designName)
        {
            if (designName == null || !designName.StartsWith("Tactical")) return null;
            foreach (var v in All) if (designName.StartsWith(v.Prefix)) return v;
            return null;
        }

        internal static bool IsVariantName(string designName) { return Find(designName) != null; }

        // AI family names (ModuleSnapshot.Family cuts "Base" / "Strategic..." / faction names off the data family)
        private static readonly string[] KineticFamilies = { "KineticRailgun", "Kinetic", "KineticSpecial" };
        private static readonly string[] LaserFamilies = { "Laser", "LaserUnitedEmpire" };
        private static readonly string[] BeamFamilies = { "Beam", "BeamSpecial", "BeamQuest" };
        private static readonly string[] MissileFamilies = { "MissileSwarm", "Missile" };
        private static readonly string[] FlakFirst = { "Flak", "Kinetic", "Laser", "Missile", "Beam" };
        private static readonly string[] RepairBots = { "RepairBotFighterEnergy", "RepairBotFighterEnergySmall", "RepairBotFighter", "Fighter" };
        private static readonly string[] FleetFamilies = { "FleetEnhancer", "FlotillaShield", "FlotillaRepair", "FleetEngine" };

        internal static string[] WeaponFamilies(Profile p)
        {
            switch (p)
            {
                case Profile.Brawler: return KineticFamilies;
                case Profile.Laser: return LaserFamilies;
                case Profile.Beam: return BeamFamilies;
                case Profile.Missile: return MissileFamilies;
                default: return FlakFirst;
            }
        }

        /// <summary>The weapon name the Pack Lead families are chosen by (AiPackLead.PackFamilies).</summary>
        private static string WeaponWord(Profile p)
        {
            switch (p) { case Profile.Brawler: return "Kinetic"; case Profile.Laser: return "Laser"; case Profile.Beam: return "Beam"; case Profile.Missile: return "Missile"; case Profile.Carrier: return "Squadron"; }
            return null;
        }

        /// <summary>A built design is ready to be drawn once it carries what makes the variant.</summary>
        private static bool Ready(Variant v, string[] slots)
        {
            if (slots == null) return false;
            bool core = false, pack = v.Kind != Kind.PackLead;
            string token = null;
            switch (v.Profile)
            {
                case Profile.Brawler: token = "ModuleWeaponKinetic"; break;
                case Profile.Laser: token = "ModuleWeaponLaser"; break;
                case Profile.Beam: token = "ModuleWeaponBeam"; break;
                case Profile.Missile: token = "ModuleWeaponMissile"; break;
            }
            foreach (var s in slots)
            {
                if (s == null) continue;
                if (token != null) { if (s.StartsWith(token)) core = true; }
                else if (v.Profile == Profile.Carrier) { if (s.StartsWith("ModuleSquadronFighter") || s.StartsWith("ModuleSquadronBomber")) core = true; }
                else if (s.StartsWith("ModuleSquadron") || s.Contains("FleetEnhancer") || s.Contains("Flotilla")) core = true;
                if (!pack && AiPackLead.IsPackModule(s)) pack = true;
            }
            return core && pack;
        }

        // ------------------------------------------------------------------ data

        internal static int AddDesigns(XmlDocument doc)
        {
            var root = doc.DocumentElement;
            var have = new HashSet<string>();
            foreach (XmlNode n in root.ChildNodes)
                if (n is XmlElement) have.Add(((XmlElement)n).GetAttribute("Name"));
            int added = 0;
            foreach (var v in All)
                foreach (var f in Factions)
                {
                    string hull = v.Hull + f, name = v.Prefix + hull;
                    if (have.Contains(name)) continue;
                    var d = doc.CreateElement("ShipDesignDefinition");
                    d.SetAttribute("Name", name);
                    var h = doc.CreateElement("HullReference");
                    h.SetAttribute("Name", hull);
                    d.AppendChild(h);
                    var r = doc.CreateElement("ShipRoleReference");
                    r.SetAttribute("Name", v.Role);
                    d.AppendChild(r);
                    root.AppendChild(d);
                    added++;
                }
            return added;
        }

        internal static int AddDesignGui(XmlDocument doc)
        {
            var root = doc.DocumentElement;
            var have = new HashSet<string>();
            foreach (XmlNode n in root.ChildNodes)
                if (n is XmlElement) have.Add(((XmlElement)n).GetAttribute("Name"));
            int added = 0;
            foreach (var v in All)
                foreach (var f in Factions)
                    added += AiPackLead.AddName(doc, have, v.Prefix + v.Hull + f, v.Title, v.Description, "Ship" + v.Hull + f);
            return added;
        }

        // ------------------------------------------------------------------ unlock (server, every turn start)

        private static readonly Dictionary<string, int> postedAt = new Dictionary<string, int>();

        /// <summary>
        /// An unlock order for this empire and design may go out: not asked in the last 5 turns. A later game (a new
        /// campaign or another save in the same session) asks again.
        /// </summary>
        internal static bool MayPost(int empire, string design)
        {
            var game = Game.GetGame() as Game;
            int turn = game != null ? game.Turn : 0;
            string key = empire + "|" + design;
            lock (postedAt)
            {
                int at;
                if (postedAt.TryGetValue(key, out at) && turn >= at && turn - at < 5) return false;
                postedAt[key] = turn;
                return true;
            }
        }

        [HarmonyPatch(typeof(DepartmentOfDefense), "ServerAutoUpgradeUnlockableShipDesigns")]
        private static class Unlock
        {
            private static void Postfix(DepartmentOfDefense __instance)
            {
                if (!On) return;
                try { AiIntel.Fold(); } catch (Exception e) { Plugin.Log.LogWarning("AiIntel: " + e.Message); }
                try
                {
                    var empire = __instance.Empire as Empire;
                    if (empire == null || !empire.IsControlledByAI || !(empire is MajorEmpire) || empire.HasBeenEliminated) return;
                    var have = new HashSet<string>();
                    foreach (var d in __instance.AvailableShipDesigns) if (d != null && d.DefaultName != null) have.Add(d.DefaultName);
                    var hulls = Databases.GetDatabase<HullDefinition>();
                    var designs = Databases.GetDatabase<ShipDesignDefinition>();
                    if (hulls == null || designs == null) return;
                    PrerequisiteContext ctx = null;
                    var buildable = new Dictionary<string, bool>();
                    int n = 0;
                    foreach (var v in All)
                        foreach (var f in Factions)
                        {
                            string hn = v.Hull + f, dn = v.Prefix + hn;
                            if (have.Contains(dn)) continue;
                            bool ok;
                            if (!buildable.TryGetValue(hn, out ok))
                            {
                                HullDefinition hull;
                                if (ctx == null)
                                {
                                    ctx = new PrerequisiteContext(empire.SimulationObject);
                                    ctx.InterpreterContext.Register(Amplitude.Unity.Framework.InterpreterContext.ContextName, empire.SimulationObject);
                                }
                                ok = hulls.TryGetValue(hn, out hull) && hull != null && Amplitude.Unity.Framework.PrerequisiteHelper.CheckPrerequisites(ctx, hull, ShipDesignEditionPanel.FlagEdition);
                                buildable[hn] = ok;
                            }
                            if (!ok) continue;
                            ShipDesignDefinition def;
                            if (!designs.TryGetValue(dn, out def)) continue;
                            if (!MayPost(empire.Index, dn)) continue; // asked lately
                            empire.PlayerControllers.Server.PostOrder(new OrderUnlockShipDesign(empire.Index, dn));
                            n++;
                        }
                    if (n > 0) Plugin.Log.LogInfo("AiVariants: empire " + empire.Index + " (" + empire.LocalizedName + ") gets " + n + " variant design(s)");
                }
                catch (Exception e) { Plugin.Log.LogWarning("AiVariants: unlock: " + e.Message); }
            }
        }

        internal static void ClearSession() { lock (postedAt) postedAt.Clear(); lock (memo) memo.Clear(); AiIntel.ClearSession(); }

        // ------------------------------------------------------------------ reflection helpers (AI types)

        private static readonly Dictionary<string, MemberInfo> members = new Dictionary<string, MemberInfo>();

        internal static object Get(object o, string name)
        {
            if (o == null) return null;
            var t = o.GetType();
            string key = t.FullName + "." + name;
            MemberInfo m;
            lock (members)
                if (!members.TryGetValue(key, out m))
                {
                    // own lookup: AccessTools.Property logs a warning for every name that is a field
                    const BindingFlags all = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
                    m = null;
                    for (var c = t; c != null && m == null; c = c.BaseType)
                        m = (MemberInfo)c.GetProperty(name, all) ?? c.GetField(name, all);
                    members[key] = m;
                }
            if (m is PropertyInfo) return ((PropertyInfo)m).GetValue(o, null);
            if (m is FieldInfo) return ((FieldInfo)m).GetValue(o);
            return null;
        }

        private static string NameOf(object snapshot) { return Get(snapshot, "DefaultName") as string; }

        internal static bool IsCarrierLeadSnapshot(object snapshot)
        {
            try { var v = Find(NameOf(snapshot)); return v != null && v.Kind == Kind.PackLead && v.Profile == Profile.Carrier; } catch { return false; }
        }

        internal static bool IsVariantSnapshot(object snapshot)
        {
            try { return snapshot != null && IsVariantName(NameOf(snapshot)); } catch { return false; }
        }

        // ------------------------------------------------------------------ AI: design and upgrade the variants

        private static Type infoType;
        private static MethodInfo addOneSlot, fillSlots;
        private static object catNone, catForbidden, catWeapon, catDefense, catSupport, catSquadron;

        /// <summary>From AiModules once the AI assembly is loaded.</summary>
        internal static void Patch(Harmony harmony, Assembly ai)
        {
            try
            {
                var job = ai.GetType("Amplitude.AI.Core.Brain.Strategic.Jobs.GlobalMilitary.ComputeShipDesignComposition");
                infoType = ai.GetType("Amplitude.AI.Core.Brain.Strategic.Jobs.GlobalMilitary.ComputeShipDesignComposition+ShipdesignInfo");
                var produce = ai.GetType("Amplitude.AI.Core.Brain.Generators.Economy.StarSystemManagement.ProduceAFleet");
                if (job == null || infoType == null || produce == null) { Plugin.Log.LogWarning("AiVariants: AI types not found"); return; }
                addOneSlot = AccessTools.Method(infoType, "AddOneSlot");
                fillSlots = AccessTools.Method(infoType, "FillSlots");
                var catType = addOneSlot == null ? null : addOneSlot.GetParameters()[0].ParameterType;
                if (catType != null)
                {
                    catNone = Enum.Parse(catType, "None"); catForbidden = Enum.Parse(catType, "Forbidden");
                    catWeapon = Enum.Parse(catType, "Weapon"); catDefense = Enum.Parse(catType, "Defense");
                    catSupport = Enum.Parse(catType, "Support"); catSquadron = Enum.Parse(catType, "Squadron");
                }
                harmony.Patch(AccessTools.Method(job, "DefineTaskForceShipDesigns"), postfix: new HarmonyMethod(typeof(AiVariants), nameof(AfterDefine)));
                var hullCost = AccessTools.Method(job, "RemoveHullStrategicCost");
                if (hullCost != null) harmony.Patch(hullCost, prefix: new HarmonyMethod(typeof(AiVariants), nameof(BeforeHullCost)), finalizer: new HarmonyMethod(typeof(AiVariants), nameof(AfterHullCost)));
                harmony.Patch(AccessTools.Method(infoType, "ComputeSlotCategories"), postfix: new HarmonyMethod(typeof(AiVariants), nameof(AfterCategories)));
                harmony.Patch(AccessTools.Method(infoType, "ComputeSlotTypes"), postfix: new HarmonyMethod(typeof(AiVariants), nameof(AfterTypes)));

                var gen = AccessTools.Method(produce, "GenerateDecision");
                if (gen != null) harmony.Patch(gen, prefix: new HarmonyMethod(typeof(AiVariants), nameof(BeforeProduce)), finalizer: new HarmonyMethod(typeof(AiVariants), nameof(AfterProduce)));
                var pick = AccessTools.Method(produce, "TryGetBestShipDesign");
                if (pick != null)
                {
                    var dataType = pick.GetParameters()[2].ParameterType.GetElementType();
                    var prefix = typeof(AiVariants).GetMethod(nameof(Pick), BindingFlags.Static | BindingFlags.NonPublic).MakeGenericMethod(dataType);
                    harmony.Patch(pick, prefix: new HarmonyMethod(prefix));
                }
                else Plugin.Log.LogWarning("AiVariants: TryGetBestShipDesign not found; the AI builds its first design of each kind");
                Plugin.Log.LogInfo("AiVariants: the AI designs and builds ship variants (" + All.Length + " per faction)");
            }
            catch (Exception e) { Plugin.Log.LogWarning("AiVariants: not patched: " + e.Message); }
        }

        /// <summary>After the AI picked its designs: every unlocked variant joins the list the job designs.</summary>
        private static void AfterDefine(object __instance, IList shipDesignSnapshots, object hullDatabase)
        {
            if (!On || shipDesignSnapshots == null) return;
            try
            {
                var designs = Get(__instance, "designs") as IList;
                var modules = Get(__instance, "modulesOrdered") as IList;
                if (designs == null) return;
                var families = new HashSet<string>();
                if (modules != null) foreach (var m in modules) { var f = Get(m, "Family") as string; if (f != null) families.Add(f); }
                var done = new HashSet<string>();
                foreach (var d in designs) { var n = NameOf(Get(d, "Snapshot")); if (n != null) done.Add(n); }
                var taken = new HashSet<string>();
                foreach (var d in shipDesignSnapshots)
                {
                    var snap = Get(d, "ShipDesignSnapshot");
                    string name = NameOf(snap);
                    var v = Find(name);
                    if (v == null || done.Contains(name) || !taken.Add(v.Prefix)) continue;
                    if (!Available(v, families)) continue;
                    var info = AiPackLead.NewInfo(__instance, snap, hullDatabase);
                    if (info != null) designs.Add(info);
                }
            }
            catch (Exception e) { OnceWarn("design: " + e.Message); }
        }

        /// <summary>
        /// The job takes every listed design's hull strategic cost off one shared stock (once per design, for the fleet it
        /// plans). The mod's extra designs (variants, Pack Lead) are one-offs: they stay out of that, or six large
        /// variants would use up the stock and no design would get strategic modules.
        /// </summary>
        private static void BeforeHullCost(object __instance, out List<object> __state)
        {
            __state = null;
            try
            {
                var designs = Get(__instance, "designs") as IList;
                if (designs == null) return;
                for (int i = designs.Count - 1; i >= 0; i--)
                {
                    string n = NameOf(Get(designs[i], "Snapshot"));
                    if (!IsVariantName(n) && !AiPackLead.IsPackLeadName(n)) continue;
                    if (__state == null) __state = new List<object>();
                    __state.Insert(0, designs[i]);
                    designs.RemoveAt(i);
                }
            }
            catch { }
        }

        private static Exception AfterHullCost(object __instance, List<object> __state, Exception __exception)
        {
            try
            {
                var designs = Get(__instance, "designs") as IList;
                if (designs != null && __state != null) foreach (var d in __state) designs.Add(d);
            }
            catch { }
            return __exception;
        }

        private static bool Available(Variant v, HashSet<string> families)
        {
            if (v.IsWeapon) { foreach (var f in WeaponFamilies(v.Profile)) if (families.Contains(f)) return true; return false; }
            if (v.Profile == Profile.Carrier) return families.Contains("Fighter") || families.Contains("Bomber");
            return true; // Fleet Support: support modules and flak, squadrons when there are any
        }

        private static Variant VariantOf(object info)
        {
            try { return Find(NameOf(Get(info, "Snapshot"))); } catch { return null; }
        }

        /// <summary>
        /// Escorts and weapon pack leaders fit a squadron only now and then: the AI's Support role puts a squadron in
        /// their weapon-or-squadron slot whenever it has squadron tech. Per empire and design, one 30-turn window in
        /// three keeps it; in the others that slot takes a weapon. A window (not each revision) so the AI does not
        /// redesign on every pass; ships built in different windows differ.
        /// </summary>
        private static void SquadronsNowAndThen(object info)
        {
            var snap = Get(info, "Snapshot");
            string name = NameOf(snap);
            var v = Find(name);
            bool escort = Convert.ToString(Get(snap, "Role")) == SupportHull.RoleName;
            bool lead = v != null ? v.Kind == Kind.PackLead && v.Profile != Profile.Carrier : AiPackLead.IsGenericPackLeadName(name);
            if (!escort && !lead) return;
            int empire = 0;
            try { empire = Convert.ToInt32(Get(Get(info, "computeShipDesignComposition"), "EmpireIndex")); } catch { }
            var game = Game.GetGame() as Game;
            int window = (game != null ? game.Turn : 0) / 30;
            uint h = 2166136261;
            foreach (char ch in empire + "|" + (v != null ? v.Prefix : escort ? "escort" : "lead") + "|" + window) h = (h ^ ch) * 16777619;
            if (h % 3 == 0) return; // squadrons this window
            var cats = Get(info, "SlotCategories") as Array;
            var slots = Get(Get(info, "Layout"), "Slots") as Array;
            if (cats == null || slots == null) return;
            for (int i = 0; i < cats.Length && i < slots.Length; i++)
            {
                if (!Equals(cats.GetValue(i), catSquadron)) continue;
                var slot = slots.GetValue(i);
                var contains = slot == null ? null : AccessTools.Method(slot.GetType(), "ContainsCategory");
                bool weapon = contains != null && (bool)contains.Invoke(slot, new[] { catWeapon });
                cats.SetValue(weapon ? catWeapon : catNone, i);
            }
        }

        /// <summary>Battleships: weapon slots before squadron bays (the Carrier role fills bays first).</summary>
        private static void AfterCategories(object __instance)
        {
            if (!On || addOneSlot == null || fillSlots == null) return;
            try
            {
                SquadronsNowAndThen(__instance);
                var v = VariantOf(__instance);
                if (v == null || !v.Battleship) return;
                var cats = Get(__instance, "SlotCategories") as Array;
                var order = Get(__instance, "IndexOrder") as IList;
                if (cats == null || order == null) return;
                for (int i = 0; i < cats.Length; i++)
                    if (!Equals(cats.GetValue(i), catForbidden)) cats.SetValue(catNone, i);
                order.Clear();
                addOneSlot.Invoke(__instance, new[] { catWeapon });
                addOneSlot.Invoke(__instance, new[] { catDefense });
                addOneSlot.Invoke(__instance, new[] { catSupport });
                fillSlots.Invoke(__instance, new[] { catWeapon });
                fillSlots.Invoke(__instance, new[] { catDefense });
                fillSlots.Invoke(__instance, new[] { catSupport });
                fillSlots.Invoke(__instance, new[] { catSquadron });
            }
            catch (Exception e) { OnceWarn("slots: " + e.Message); }
        }

        /// <summary>The variant's module families, slot by slot (redone on every design pass, so upgrades keep the variant).</summary>
        private static void AfterTypes(object __instance)
        {
            if (!On) return;
            try
            {
                var v = VariantOf(__instance);
                if (v == null) return;
                var cats = Get(__instance, "SlotCategories") as Array;
                var types = Get(__instance, "SlotTypes") as string[][];
                var order = Get(__instance, "IndexOrder") as IList;
                if (cats == null || types == null || order == null) return;
                var keep = new[] { Get(__instance, "engineSupport"), Get(__instance, "detectionSupport"), Get(__instance, "invisibilitySupport") };
                bool fleet = v.Profile == Profile.Carrier || v.Profile == Profile.FleetSupport;
                string[] pack = v.Kind == Kind.PackLead ? AiPackLead.PackFamilies(WeaponWord(v.Profile)) : null;
                int weapons = 0, bays = 0, supports = 0;
                foreach (var o in order)
                {
                    int i = (int)o;
                    if (i < 0 || i >= types.Length) continue;
                    var c = cats.GetValue(i);
                    if (Equals(c, catWeapon))
                    {
                        // a slot that takes none of the families (the flak-only sector slots) stays the AI's choice:
                        // forced, it stayed empty ("Could not find or pay for module", 2026-12-06)
                        var families = fleet ? FlakFirst : WeaponFamilies(v.Profile);
                        if (!Fits(__instance, i, families)) continue;
                        if (fleet) types[i] = families;
                        else if (weapons % 4 != 3) types[i] = families; // one in four left to the AI
                        weapons++;
                    }
                    else if (Equals(c, catSquadron))
                    {
                        if (v.Profile == Profile.FleetSupport) types[i] = RepairBots;
                        bays++;
                    }
                    else if (Equals(c, catSupport))
                    {
                        var cur = types[i];
                        if (cur == null || Array.IndexOf(keep, cur) >= 0) continue; // engine, detection, cloak
                        // one Pack Lead module per ship (a second is emptied, AiModules): the first support slot
                        if (pack != null && supports == 0) types[i] = Concat(pack, fleet ? Rotate(FleetFamilies, supports, NoEscorts(cur)) : NoEscorts(cur));
                        else if (pack != null && !fleet) types[i] = NoEscorts(cur);
                        else if (fleet) types[i] = Rotate(FleetFamilies, supports, NoEscorts(cur));
                        else if (v.Kind == Kind.SmallAttacker) types[i] = NoEscorts(cur);
                        supports++;
                    }
                }
            }
            catch (Exception e) { OnceWarn("slot types: " + e.Message); }
        }

        /// <summary>
        /// Whether a slot takes a known module of one of the families: the slot's module list on the hull layout
        /// (Layout.ModuleBySlot) against the job's modules (modulesOrdered), as ComputeModules matches them.
        /// </summary>
        private static bool Fits(object info, int slot, string[] families)
        {
            try
            {
                var bySlot = Get(Get(info, "Layout"), "ModuleBySlot") as IDictionary;
                var modules = Get(Get(info, "computeShipDesignComposition"), "modulesOrdered") as IList;
                if (bySlot == null || modules == null) return true;
                var allowed = bySlot.Contains(slot) ? bySlot[slot] as IList : null;
                if (allowed == null) return false;
                foreach (var m in modules)
                {
                    var family = Get(m, "Family") as string;
                    if (family == null || Array.IndexOf(families, family) < 0) continue;
                    if (allowed.Contains(Get(m, "Name") as string)) return true;
                }
                return false;
            }
            catch { return true; }
        }

        private static string[] NoEscorts(string[] list)
        {
            var l = new List<string>();
            foreach (var s in list) if (s != null && !s.StartsWith(EscortXml.Prefix)) l.Add(s);
            return l.ToArray();
        }

        private static string[] Concat(string[] first, string[] rest)
        {
            var l = new List<string>(first);
            foreach (var s in rest) if (!l.Contains(s)) l.Add(s);
            return l.ToArray();
        }

        /// <summary>The fleet families, starting one further on per slot (a mix rather than one family in every slot).</summary>
        private static string[] Rotate(string[] first, int by, string[] rest)
        {
            var l = new List<string>();
            for (int k = 0; k < first.Length; k++) l.Add(first[(k + by) % first.Length]);
            foreach (var s in rest) if (!l.Contains(s)) l.Add(s);
            return l.ToArray();
        }

        // ------------------------------------------------------------------ AI: which design a new ship gets (stage 4 + 5)

        [ThreadStatic] private static object curAi, curColony, curTaskForce;

        private static void BeforeProduce(object aiPlayer, object context, object parent) { curAi = aiPlayer; curColony = context; curTaskForce = parent; }
        private static Exception AfterProduce(Exception __exception) { curAi = null; curColony = null; curTaskForce = null; return __exception; }

        private class Memo { public int Count; public string Design; }
        private static readonly Dictionary<string, Memo> memo = new Dictionary<string, Memo>();
        private static readonly System.Random random = new System.Random();

        private class Cand { public object Data; public Variant V; public string Name; }

        private static bool Pick<TData>(object colony, object bestPattern, ref TData bestDesign, ref bool __result)
        {
            if (!AiComposition.On) return true;
            try
            {
                string role = Convert.ToString(Get(bestPattern, "RoleSpeciality"));
                float cp = Convert.ToSingle(Get(bestPattern, "CommandPoint"));
                int empire = Convert.ToInt32(Get(colony, "EmpireIndex"));
                bool smallSupport = role == "Support" && cp == 1f;
                if (!On && !smallSupport) return true;

                // what this task force already has: its colony's hangar, and the fleet it completes
                var present = new List<object>();
                string tf = "e" + empire;
                if (curColony != null)
                {
                    tf = Convert.ToString(Get(curColony, "GameEntityGuid"));
                    var hangar = Get(curColony, "Hangar");
                    var ships = hangar == null ? null : Get(hangar, "Ships") as IList;
                    if (ships != null) foreach (var s in ships) { var d = Get(s, "ShipDesignSnapshot"); if (d != null) present.Add(d); }
                    if (curTaskForce != null && Convert.ToString(Get(curTaskForce, "BuildingType")) == "Merge" && curAi != null)
                    {
                        object target = Get(curTaskForce, "FleetToCompleteGuid");
                        tf += "|" + target;
                        var fleets = Get(Get(curAi, "ControlledEmpireSnapshot"), "Fleets") as IList;
                        if (fleets != null)
                            foreach (var f in fleets)
                                if (Equals(Get(f, "GameEntityGuid"), target))
                                {
                                    var fs = Get(f, "Ships") as IList;
                                    if (fs != null) foreach (var s in fs) { var d = Get(s, "ShipDesignSnapshot"); if (d != null) present.Add(d); }
                                    break;
                                }
                    }
                }
                int count = 0;
                foreach (var d in present)
                    if (Convert.ToString(Get(d, "ShipRole")) == role && Convert.ToSingle(Get(d, "CommandPoints")) == cp) count++;

                string memoKey = tf + "|" + role + "|" + cp;
                var list = DesignsOf(colony);
                if (list == null) return true;

                // the same pick while the AI re-evaluates, until the ship is in the hangar
                Memo m;
                lock (memo) memo.TryGetValue(memoKey, out m);
                if (m != null && m.Count == count)
                {
                    foreach (var d in list)
                        if (NameOf(Get(d, "ShipDesignSnapshot")) == m.Design) { bestDesign = (TData)d; __result = true; return false; }
                }

                object pick = null;
                string why = null;
                if (smallSupport)
                {
                    object escort, generic;
                    bool lead = AiPackLead.Roll(empire, out escort, out generic);
                    int which = On ? SmallSupportByPlan(empire, present) : -1; // 0 escort, 1 Pack Leader, 2 Carrier Pack Leader, 3 Small Carrier
                    if (which >= 0) lead = which != 0;
                    if (which == 2 || which == 3)
                    {
                        var c = Candidates(list, v => which == 2 ? v.Kind == Kind.PackLead && v.Profile == Profile.Carrier : v.Kind == Kind.SmallCarrier);
                        if (c.Count > 0) { pick = c[0].Data; why = which == 2 ? "leads a carrier pack" : "carrier packmate"; }
                        else lead = false;
                    }
                    if (pick == null && !lead) pick = escort ?? generic;
                    else if (pick == null)
                    {
                        pick = On ? PickPackLead(list, present, empire, out why) : null;
                        if (pick == null) pick = generic ?? escort;
                    }
                    if (pick != null && !IsFilled(Get(pick, "ShipDesignSnapshot"))) { pick = null; why = null; }
                }
                else pick = PickVariant(list, present, role, cp, empire, out why);
                if (pick == null)
                {
                    // vanilla's pick (first design of the role and size) without our designs the design job has not
                    // filled yet: those are empty hulls (2026-12-06 campaign: weaponless Brawler r0 ships)
                    pick = FirstFilled(list, role, cp);
                    if (pick == null) { __result = false; return false; }
                    bestDesign = (TData)pick;
                    __result = true;
                    return false;
                }

                string name = NameOf(Get(pick, "ShipDesignSnapshot"));
                lock (memo)
                {
                    if (memo.Count > 600) memo.Clear();
                    memo[memoKey] = new Memo { Count = count, Design = name };
                }
                if (why != null) Plugin.Log.LogInfo("AiVariants: empire " + empire + " builds " + Title(name) + " (" + why + ")");
                bestDesign = (TData)pick;
                __result = true;
                return false;
            }
            catch (Exception e) { OnceWarn("pick: " + e.Message); return true; }
        }

        /// <summary>
        /// Which small Support ship this task force needs most by the plan (escorts, Pack Leaders, Carrier Pack Leaders,
        /// Small Carriers per fleet) against what it has; leaders before their packmates. -1 when nothing is missing.
        /// </summary>
        private static int SmallSupportByPlan(int empire, List<object> present)
        {
            var planned = AiPackLead.Planned(empire);
            if (planned == null || planned.Length < 4) return -1;
            var have = new int[4];
            foreach (var d in present)
            {
                if (Convert.ToString(Get(d, "ShipRole")) != "Support" || Convert.ToSingle(Get(d, "CommandPoints")) != 1f) continue;
                string name = NameOf(d);
                var v = Find(name);
                if (v != null && v.Kind == Kind.SmallCarrier) have[3]++;
                else if (v != null && v.Kind == Kind.PackLead && v.Profile == Profile.Carrier) have[2]++;
                else if (AiPackLead.IsPackLeadName(name)) have[1]++;
                else have[0]++;
            }
            int best = -1, gap = 0;
            foreach (int k in new[] { 0, 2, 1, 3 })
            {
                int g = planned[k] - have[k];
                if (k == 3 && have[2] == 0 && planned[2] > 0) continue; // the Carrier Pack Leader first
                if (g > gap) { gap = g; best = k; }
            }
            return best;
        }

        /// <summary>The first design of the role and size, as vanilla picks, skipping variants and Pack Leaders not yet filled.</summary>
        private static object FirstFilled(IList list, string role, float cp)
        {
            foreach (var d in list)
            {
                var snap = Get(d, "ShipDesignSnapshot");
                if (snap == null || Convert.ToString(Get(snap, "ShipRole")) != role || Convert.ToSingle(Get(snap, "CommandPoints")) != cp) continue;
                if (!IsFilled(snap)) continue;
                return d;
            }
            return null;
        }

        /// <summary>False for a variant or Pack Lead design that does not carry its modules yet.</summary>
        internal static bool IsFilled(object snapshot)
        {
            var slotNames = Get(snapshot, "SlotNames") as string[];
            bool any = false;
            if (slotNames != null) foreach (var s in slotNames) if (!string.IsNullOrEmpty(s)) { any = true; break; }
            if (!any) return false; // an empty hull (a design the AI has not filled yet)
            string name = NameOf(snapshot);
            var v = Find(name);
            if (v != null) return Ready(v, Get(snapshot, "SlotNames") as string[]);
            if (AiPackLead.IsPackLeadName(name)) return AiPackLead.HasPackModule(snapshot);
            return true;
        }

        private static string Title(string name)
        {
            var v = Find(name);
            return v != null ? v.Title : name;
        }

        private static MethodInfo analysisOf;

        /// <summary>The empire's buildable designs, as vanilla's own pick reads them (NodeData.ShipDesigns of the colony).</summary>
        private static IList DesignsOf(object colony)
        {
            var node = Get(colony, "StarSystemNode");
            if (node == null) return null;
            if (analysisOf == null)
            {
                var nodeData = node.GetType().Assembly.GetType("Amplitude.AI.Core.Brain.Analysis.Data.NodeData");
                foreach (var mi in node.GetType().GetMethods())
                    if (mi.Name == "GetAnalysisData" && mi.IsGenericMethodDefinition && mi.GetParameters().Length == 1 && mi.GetParameters()[0].ParameterType == typeof(int))
                    { analysisOf = mi.MakeGenericMethod(nodeData); break; }
                if (analysisOf == null) return null;
            }
            var data = analysisOf.Invoke(node, new object[] { Convert.ToInt32(Get(colony, "EmpireIndex")) });
            return Get(data, "ShipDesigns") as IList;
        }

        private static List<Cand> Candidates(IList list, Func<Variant, bool> want)
        {
            var c = new List<Cand>();
            var seenPrefix = new HashSet<string>();
            foreach (var d in list)
            {
                var snap = Get(d, "ShipDesignSnapshot");
                string name = NameOf(snap);
                var v = Find(name);
                if (v == null || !want(v) || !seenPrefix.Add(v.Prefix)) continue;
                if (!Ready(v, Get(snap, "SlotNames") as string[])) continue;
                c.Add(new Cand { Data = d, V = v, Name = name });
            }
            return c;
        }

        private static int Enemy()
        {
            try { return Convert.ToInt32(Get(Get(Get(curAi, "StrategicDataHolder"), "MilitaryData"), "BestEnemyIndex")); }
            catch { return -1; }
        }

        private static object PickVariant(IList list, List<object> present, string role, float cp, int empire, out string why)
        {
            why = null;
            var cands = Candidates(list, v => v.Kind != Kind.PackLead);
            cands.RemoveAll(c => Convert.ToString(Get(Get(c.Data, "ShipDesignSnapshot"), "ShipRole")) != role || Convert.ToSingle(Get(Get(c.Data, "ShipDesignSnapshot"), "CommandPoints")) != cp);
            if (cands.Count == 0) return null;
            var kind = cands[0].V.Kind;

            // the variants this task force already has, of this kind
            var have = new Dictionary<Profile, int>();
            var leads = new Dictionary<Profile, int>();
            int total = 0;
            foreach (var d in present)
            {
                var v = Find(NameOf(d));
                if (v == null) continue;
                if (v.Kind == Kind.PackLead) { int l; leads.TryGetValue(v.Profile, out l); leads[v.Profile] = l + 1; continue; }
                if (v.Kind != kind) continue;
                int n; have.TryGetValue(v.Profile, out n); have[v.Profile] = n + 1;
                total++;
            }

            if (kind == Kind.SmallAttacker)
            {
                // finish an open trio, then fill a led pack
                foreach (var c in cands) { int n; have.TryGetValue(c.V.Profile, out n); if (n % 3 != 0) { why = "packmate, " + (n % 3 + 1) + " of 3 in its trio"; return c.Data; } }
                foreach (var c in cands)
                {
                    int n, l; have.TryGetValue(c.V.Profile, out n); leads.TryGetValue(c.V.Profile, out l);
                    if (l * 3 > n) { why = "packmate of its " + c.V.Profile + " Pack Leader"; return c.Data; }
                }
            }
            // never one-trick: once two ships of the kind (a trio for small attackers) are all one variant, the next one differs
            if (have.Count == 1 && total >= (kind == Kind.SmallAttacker ? 3 : 2) && cands.Count > 1)
            {
                Profile only = default(Profile);
                foreach (var k in have.Keys) only = k;
                cands.RemoveAll(c => c.V.Profile == only);
            }
            var pick = Draw(cands, empire, out why);
            if (kind == Kind.SmallAttacker) why = "new pack; " + why;
            return pick;
        }

        private static object PickPackLead(IList list, List<object> present, int empire, out string why)
        {
            why = null;
            var cands = Candidates(list, v => v.Kind == Kind.PackLead && v.Profile != Profile.Carrier);
            if (cands.Count == 0) return null;
            var have = new Dictionary<Profile, int>();
            var leads = new Dictionary<Profile, int>();
            foreach (var d in present)
            {
                var v = Find(NameOf(d));
                if (v == null) continue;
                var into = v.Kind == Kind.PackLead ? leads : v.Kind == Kind.SmallAttacker ? have : null;
                if (into == null) continue;
                int n; into.TryGetValue(v.Profile, out n); into[v.Profile] = n + 1;
            }
            // lead a trio that has no leader yet
            foreach (var c in cands)
            {
                int n, l; have.TryGetValue(c.V.Profile, out n); leads.TryGetValue(c.V.Profile, out l);
                if (n >= 2 && n > l * 3) { why = "leads the " + c.V.Profile + " trio"; return c.Data; }
            }
            // a new pack: only weapons whose small attacker variant is ready, so the packmates match
            var mates = Candidates(list, v => v.Kind == Kind.SmallAttacker);
            var withMates = cands.FindAll(c => mates.Exists(m => m.V.Profile == c.V.Profile));
            var pick = Draw(withMates.Count > 0 ? withMates : cands, empire, out why);
            why = "new pack; " + why;
            return pick;
        }

        /// <summary>
        /// For the fleet plan (AiComposition): the share of packs that are carrier packs, the enemy-weighted share of the
        /// Small Carrier among the small pack kinds the empire has ready (its small attacker variants, or its standard
        /// small attacker), with the floor. 0 until both the Small Carrier and the Carrier Pack Leader are ready.
        /// </summary>
        internal static float CarrierPackShare(int empire, int enemy, IList designs)
        {
            if (!On || designs == null) return 0f;
            try
            {
                bool carrier = false, lead = false;
                var profiles = new List<Variant>();
                foreach (var d in designs)
                {
                    var snap = Get(d, "ShipDesignSnapshot");
                    var v = Find(NameOf(snap));
                    if (v == null || !Ready(v, Get(snap, "SlotNames") as string[])) continue;
                    if (v.Kind == Kind.SmallCarrier) carrier = true;
                    else if (v.Kind == Kind.PackLead && v.Profile == Profile.Carrier) lead = true;
                    else if (v.Kind == Kind.SmallAttacker && !profiles.Contains(v)) profiles.Add(v);
                }
                if (!carrier || !lead) return 0f;
                Variant sc = null;
                foreach (var v in All) if (v.Kind == Kind.SmallCarrier) sc = v;
                float c = AiIntel.Score(empire, enemy, sc), sum = c;
                if (profiles.Count == 0) sum += 1f; // the standard small attacker
                foreach (var v in profiles) sum += AiIntel.Score(empire, enemy, v);
                int n = Math.Max(2, profiles.Count + 1);
                float floor = Math.Min(Floor, 1f / n);
                return floor + (1f - floor * n) * c / sum;
            }
            catch { return 0f; }
        }

        private const float Floor = 0.1f;

        /// <summary>Weighted by AiIntel; every candidate keeps at least the floor share.</summary>
        private static object Draw(List<Cand> cands, int empire, out string why)
        {
            int enemy = Enemy();
            var w = new float[cands.Count];
            float sum = 0f;
            for (int i = 0; i < cands.Count; i++) { w[i] = AiIntel.Score(empire, enemy, cands[i].V); sum += w[i]; }
            float floor = Math.Min(Floor, 1f / cands.Count);
            float rest = 1f - floor * cands.Count;
            var text = new System.Text.StringBuilder("drawn vs empire " + enemy + ":");
            for (int i = 0; i < cands.Count; i++)
            {
                w[i] = floor + rest * (sum > 0f ? w[i] / sum : 1f / cands.Count);
                text.Append(' ').Append(cands[i].V.Title).Append(' ').Append(Math.Round(w[i] * 100f)).Append('%');
            }
            double r;
            lock (random) r = random.NextDouble();
            int pick = cands.Count - 1;
            for (int i = 0; i < cands.Count; i++) { r -= w[i]; if (r <= 0) { pick = i; break; } }
            why = text.ToString();
            return cands[pick].Data;
        }

        private static bool warned;
        private static void OnceWarn(string what)
        {
            if (warned) return;
            warned = true;
            Plugin.Log.LogWarning("AiVariants: " + what);
        }
    }
}
