using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Xml;
using Amplitude;
using Amplitude.Unity.Framework;
using Amplitude.Unity.Simulation;
using HarmonyLib;
using UnityEngine;

namespace TacticalCombat
{
    /// <summary>
    /// Ship officers (Ship Log stage 5, see _Modding/ShipLog.md). A ship can have one officer of each kind. After every
    /// battle each surviving ship rolls once for every spawn rule it meets (an officer kind it already has does not
    /// roll), and every officer it had before the battle rolls for promotion (rank I to II 20%, II to III 10%).
    /// Intelligence and Fire Control roll on every kill. Officers are saved with the ship (ShipLog entry).
    /// An officer's value is its rank value plus the flat bonus of the ship's Captain (Commanding), the best
    /// Lieutenant of its battle flotilla and the best Admiral of its fleet (these three are not boosted themselves).
    /// Supply and Lieutenant: one active per battle flotilla, Admiral: one active per fleet (the highest rank).
    /// </summary>
    internal static class Officers
    {
        internal enum Kind
        {
            Kinetics, Beam, Laser, Missile, Flak, Boarding, DamageControl, CrewChief, Medical, Supply, Propulsion,
            Commanding, Intelligence, FireControl, Engineering, Squadron, DynamicPositioning, Lieutenant, Admiral,
            Shipwright
        }

        internal class Officer { public Kind Kind; public int Rank; } // rank 1..3

        internal class Def
        {
            public Kind Kind;
            public string[] Titles;
            public float[] Values;
            public string Unit, Effect, Rule;
            public float Chance; // spawn chance
            public bool Flat;     // Captain / Lieutenant / Admiral: a flat bonus to other officers
        }

        internal static readonly List<Def> Defs = new List<Def>();
        private static readonly float[] Promotion = { 0f, 0.20f, 0.10f, 0f }; // by current rank

        private static void D(Kind k, string t1, string t2, string t3, float v1, float v2, float v3, string unit, string effect, float chance, string rule, bool flat = false)
        {
            Defs.Add(new Def { Kind = k, Titles = new[] { t1, t2, t3 }, Values = new[] { v1, v2, v3 }, Unit = unit, Effect = effect, Chance = chance, Rule = rule, Flat = flat });
        }

        private static void Std(Kind k, string name, string effect, float chance, string rule, float a = 5, float b = 10, float c = 15)
        {
            D(k, "Junior " + name, "Senior " + name, "Chief " + name, a, b, c, "%", effect, chance, rule);
        }

        static Officers()
        {
            Std(Kind.Kinetics, "Kinetics Officer", "kinetic weapon damage", 0.01f, "survived a battle with a kinetic weapon fitted");
            Std(Kind.Beam, "Beam Officer", "beam weapon damage", 0.01f, "survived a battle with a beam weapon fitted");
            Std(Kind.Laser, "Laser Officer", "laser weapon damage", 0.01f, "survived a battle with a laser weapon fitted");
            Std(Kind.Missile, "Missile Officer", "missile damage and missile health", 0.01f, "survived a battle with a missile weapon fitted");
            Std(Kind.Flak, "Flak Officer", "flak damage", 0.01f, "survived a battle with a flak weapon fitted");
            D(Kind.Boarding, "Marine Lieutenant", "Marine Captain", "Marine Major", 10, 20, 30, "%", "boarding pod health and damage", 0.20f, "survived a battle with boarding pods fitted");
            Std(Kind.DamageControl, "Damage Control Officer", "less wear on the sector defences (they lose less per hit)", 0.01f, "survived a battle");
            D(Kind.CrewChief, "Crew Chief", "Senior Crew Chief", "Master Crew Chief", 5, 10, 15, "%", "sector defence health restored every battle phase", 0.01f, "won a battle");
            Std(Kind.Medical, "Medical Officer", "less crew lost (crew losses partly restored)", 0.01f, "survived a battle");
            Std(Kind.Supply, "Supply Officer", "of destroyed enemy ships' value as Dust salvage after a won battle", 0.01f, "survived a battle");
            Std(Kind.Propulsion, "Propulsion Officer", "combat movement range", 0.01f, "survived a battle");
            D(Kind.Commanding, "Captain", "Senior Captain", "Fleet Captain", 1, 2, 3, " points", "to every other officer on this ship", 0.01f, "won a battle", true);
            Std(Kind.Intelligence, "Intelligence Officer", "critical hit chance", 0.01f, "destroyed an enemy ship (every kill)");
            Std(Kind.FireControl, "Fire Control Officer", "accuracy", 0.01f, "destroyed an enemy ship (every kill)");
            D(Kind.Engineering, "Engineer", "Senior Engineer", "Chief Engineer", 5, 10, 15, "%", "less damage to the core section", 0.01f, "survived a battle");
            D(Kind.Squadron, "Squadron Leader", "Wing Commander", "Group Captain", 10, 20, 30, "%", "squadron health and damage", 0.10f, "survived a battle with squadrons fitted");
            D(Kind.DynamicPositioning, "Helmsman", "Senior Helmsman", "Master Helmsman", 2, 4, 6, "°", "turn, pitch and tilt per battle turn", 0.01f, "survived a battle");
            D(Kind.Lieutenant, "Lieutenant", "Lieutenant Commander", "Commander", 1, 2, 3, " points", "to every officer in this ship's flotilla", 0.01f, "won a battle as a medium ship", true);
            D(Kind.Admiral, "Rear Admiral", "Vice Admiral", "Admiral", 1, 2, 3, " points", "to every officer in this ship's fleet", 0.01f, "won a battle as a large or bigger ship", true);
            // module capacity (Capacity); not boosted by Captain / Lieutenant / Admiral (flat)
            D(Kind.Shipwright, "Shipwright's Mate", "Shipwright", "Master Shipwright", 1, 2, 3, " capacity", "(module slots that can be filled)", 0.01f, "survived a battle with every slot of its capacity filled", true);
        }

        internal static Def DefOf(Kind k) { return Defs[(int)k]; }

        // ------------------------------------------------------------------ battle report: promotions and new officers

        /// <summary>The encounter whose results are being worked out (0: none).</summary>
        internal static ulong CurrentEncounter;
        private class ReportLine { public int Empire; public string Text; }
        private static readonly Dictionary<ulong, List<ReportLine>> report = new Dictionary<ulong, List<ReportLine>>();

        private static void Note(Ship ship, string text)
        {
            if (CurrentEncounter == 0 || ship == null || ship.Empire == null) return;
            List<ReportLine> list;
            if (!report.TryGetValue(CurrentEncounter, out list))
            {
                if (report.Count > 200) report.Clear();
                report[CurrentEncounter] = list = new List<ReportLine>();
            }
            list.Add(new ReportLine { Empire = ship.Empire.Index, Text = text });
        }

        /// <summary>Lines for an encounter's battle report, for one empire.</summary>
        internal static List<string> ReportFor(ulong encounter, int empire)
        {
            var result = new List<string>();
            List<ReportLine> list;
            if (report.TryGetValue(encounter, out list))
                foreach (var l in list) if (l.Empire == empire) result.Add(l.Text);
            return result;
        }

        private static readonly List<AgePrimitiveLabel> reportLabels = new List<AgePrimitiveLabel>();
        private static bool widthLogged;

        /// <summary>The battle report's REWARDS: one line per promotion or new officer of the player's ships.</summary>
        [HarmonyPatch(typeof(PlayerBattleGroupReportPanel), "Refresh")]
        private static class ReportRewards
        {
            private static void Postfix(PlayerBattleGroupReportPanel __instance)
            {
                try
                {
                    var template = __instance.TotalExperienceTitleLabel;
                    var group = __instance.EncounterGroup;
                    if (template == null || group == null || group.Encounter == null || Gui.PlayerEmpire == null) return;
                    var lines = ReportFor((ulong)group.Encounter.GUID, Gui.PlayerEmpire.Index);
                    reportLabels.RemoveAll(l => l == null);
                    var parent = template.transform.parent;
                    var parentAt = parent != null ? parent.GetComponent<AgeTransform>() : null;
                    var panelAt = __instance.GetComponent<AgeTransform>();
                    // bounded to the report: as wide as the rewards table (or the panel less the table's indent)
                    float width = 0f;
                    if (parentAt != null && !parentAt.AutoResizeWidth) width = parentAt.Width - 2f * parentAt.HorizontalMargin;
                    else if (panelAt != null) width = panelAt.Width - 2f * Mathf.Max(parentAt != null ? parentAt.X : 0f, 24f);
                    if (!widthLogged && lines.Count > 0)
                    {
                        widthLogged = true;
                        Plugin.Log.LogInfo("Officers: report line width " + width.ToString("0") + " (table " + (parentAt != null ? parentAt.Width.ToString("0") + (parentAt.AutoResizeWidth ? " auto" : "") + " x " + parentAt.X.ToString("0") : "-") +
                                           ", panel " + (panelAt != null ? panelAt.Width.ToString("0") : "-") + ")");
                    }
                    // "Officers:" on a line of its own, then one line per ship
                    var texts = new List<string>();
                    if (lines.Count > 0) texts.Add("Officers:");
                    foreach (var t in lines) texts.Add(t.Trim());
                    int i = 0;
                    foreach (var text in texts)
                    {
                        AgePrimitiveLabel l = i < reportLabels.Count ? reportLabels[i] : null;
                        if (l == null || l.transform.parent != parent)
                        {
                            var go = Object.Instantiate(template.gameObject);
                            go.name = "TacticalOfficerReport" + i;
                            go.transform.SetParent(parent, false);
                            l = go.GetComponent<AgePrimitiveLabel>();
                            l.DisableAutoLocalize = true;
                            if (i < reportLabels.Count) reportLabels[i] = l; else reportLabels.Add(l);
                        }
                        l.AdjustWidthToContent = false;
                        l.WordWrap = true;
                        l.AdjustHeightToContent = true;
                        if (width > 50f) l.AgeTransform.Width = width;
                        l.Text = text;
                        l.AgeTransform.Visible = true;
                        i++;
                    }
                    for (; i < reportLabels.Count; i++) if (reportLabels[i] != null) reportLabels[i].AgeTransform.Visible = false;
                    if (lines.Count > 0 && __instance.RewardsTable != null) __instance.RewardsTable.Visible = true;
                }
                catch (System.Exception e) { Plugin.Log.LogWarning("Officers: report: " + e.Message); }
            }
        }
        internal static string Title(Officer o) { return DefOf(o.Kind).Titles[Mathf.Clamp(o.Rank, 1, 3) - 1]; }

        // ------------------------------------------------------------------ data

        internal static List<Officer> Of(Ship ship)
        {
            var e = ShipLog.Get(ship, false);
            return e != null ? e.Officers : null;
        }

        internal static Officer Find(Ship ship, Kind k)
        {
            var list = Of(ship);
            if (list != null) foreach (var o in list) if (o.Kind == k) return o;
            return null;
        }

        internal static string Encode(List<Officer> list)
        {
            if (list == null || list.Count == 0) return "";
            var sb = new StringBuilder();
            foreach (var o in list) { if (sb.Length > 0) sb.Append(';'); sb.Append(o.Kind).Append(':').Append(o.Rank); }
            return sb.ToString();
        }

        internal static List<Officer> Decode(string s)
        {
            var list = new List<Officer>();
            if (string.IsNullOrEmpty(s)) return list;
            foreach (var part in s.Split(';'))
            {
                var kv = part.Split(':');
                if (kv.Length != 2) continue;
                try
                {
                    var k = (Kind)System.Enum.Parse(typeof(Kind), kv[0]);
                    int r = int.Parse(kv[1], CultureInfo.InvariantCulture);
                    list.Add(new Officer { Kind = k, Rank = Mathf.Clamp(r, 1, 3) });
                }
                catch { }
            }
            return list;
        }

        // ------------------------------------------------------------------ values

        // battle flotilla of each ship (set when the battle builds its ships)
        private static readonly Dictionary<Ship, ulong> flotillaOf = new Dictionary<Ship, ulong>();

        internal static void MapFlotilla(Ship ship, ulong flotilla)
        {
            if (ship == null) return;
            if (flotillaOf.Count > 4000) flotillaOf.Clear();
            flotillaOf[ship] = flotilla;
        }

        private static IEnumerable<Ship> FlotillaPeers(Ship ship)
        {
            ulong f;
            if (!flotillaOf.TryGetValue(ship, out f)) { yield return ship; yield break; }
            foreach (var kv in flotillaOf) if (kv.Value == f && kv.Key != null && !kv.Key.Disposed) yield return kv.Key;
        }

        private static IEnumerable<Ship> FleetPeers(Ship ship)
        {
            var fleet = ship.Garrison as Fleet;
            if (fleet == null || fleet.Ships == null) { yield return ship; yield break; }
            foreach (var s in fleet.Ships) if (s != null) yield return s;
        }

        /// <summary>Supply and Lieutenant (per flotilla), Admiral (per fleet): only the highest rank is active (ties: lowest ship GUID).</summary>
        internal static bool IsActive(Ship ship, Officer o)
        {
            if (o.Kind != Kind.Supply && o.Kind != Kind.Lieutenant && o.Kind != Kind.Admiral) return true;
            var peers = o.Kind == Kind.Admiral ? FleetPeers(ship) : FlotillaPeers(ship);
            foreach (var p in peers)
            {
                if (p == ship) continue;
                var other = Find(p, o.Kind);
                if (other == null) continue;
                if (other.Rank > o.Rank || other.Rank == o.Rank && (ulong)p.GUID < (ulong)ship.GUID) return false;
            }
            return true;
        }

        /// <summary>Flat bonus (points) every specialist officer of this ship gets.</summary>
        internal static float Flat(Ship ship)
        {
            float flat = 0f;
            var cap = Find(ship, Kind.Commanding);
            if (cap != null) flat += DefOf(Kind.Commanding).Values[cap.Rank - 1];
            float best = 0f;
            foreach (var p in FlotillaPeers(ship))
            {
                var l = Find(p, Kind.Lieutenant);
                if (l != null) best = Mathf.Max(best, DefOf(Kind.Lieutenant).Values[l.Rank - 1]);
            }
            flat += best;
            best = 0f;
            foreach (var p in FleetPeers(ship))
            {
                var a = Find(p, Kind.Admiral);
                if (a != null) best = Mathf.Max(best, DefOf(Kind.Admiral).Values[a.Rank - 1]);
            }
            return flat + best;
        }

        /// <summary>An officer's value in its unit (%, degrees or points), 0 without that officer or when inactive.</summary>
        internal static float Value(Ship ship, Kind k)
        {
            if (ship == null) return 0f;
            var o = Find(ship, k);
            if (o == null || !IsActive(ship, o)) return 0f;
            var d = DefOf(k);
            return d.Values[o.Rank - 1] + (d.Flat ? 0f : Flat(ship));
        }

        internal static float Pct(Ship ship, Kind k) { return Value(ship, k) / 100f; }

        internal static string EffectText(Ship ship, Officer o)
        {
            var d = DefOf(o.Kind);
            float v = d.Values[o.Rank - 1] + (d.Flat ? 0f : Flat(ship));
            string val = (d.Unit == "%" || d.Unit == "°" ? "+" + v.ToString("0") + d.Unit : "+" + v.ToString("0") + d.Unit);
            return val + " " + d.Effect + (IsActive(ship, o) ? "" : "  (inactive: another ship outranks it)");
        }

        // ------------------------------------------------------------------ rolls

        private static float Roll() { return Random.value; }

        private static void Spawn(Ship ship, Kind k, string why)
        {
            if (ship == null || Find(ship, k) != null) return;
            if (Roll() >= DefOf(k).Chance) return;
            var e = ShipLog.Get(ship, true);
            e.Officers.Add(new Officer { Kind = k, Rank = 1 });
            Note(ship, Name(ship) + ": new " + DefOf(k).Titles[0]);
            Plugin.Log.LogInfo(Phase0Logging.Stamp() + " OFFICER ship " + ship.GUID + " '" + Name(ship) + "' gains a " + DefOf(k).Titles[0] + " (" + why + ")");
        }

        private static string Name(Ship s) { try { return GuiShip.GetTitle(s); } catch { return "?"; } }

        /// <summary>An enemy ship destroyed by this ship (Deeds): Intelligence and Fire Control roll.</summary>
        internal static void OnKill(Ship killer)
        {
            Spawn(killer, Kind.Intelligence, "kill");
            Spawn(killer, Kind.FireControl, "kill");
        }

        private static readonly StaticString MainPowerDelta = "MainMilitaryPowerRelativeDelta", IndustryCost = "IndustryCost";

        [HarmonyPatch(typeof(BattleSimulation), nameof(BattleSimulation.LastPhaseStart))]
        private static class AfterBattle
        {
            private static void Postfix(BattleSimulation __instance)
            {
                try { Resolve(__instance); }
                catch (System.Exception e) { Plugin.Log.LogWarning("Officers: " + e); }
            }
        }

        private static void Resolve(BattleSimulation sim)
        {
            try { CurrentEncounter = sim.ServerEncounter != null && sim.ServerEncounter.GetEncounter() != null ? (ulong)sim.ServerEncounter.GetEncounter().GUID : 0; }
            catch { CurrentEncounter = 0; }
            if (sim.Groups == null) return;
            // the winning group: the only one left, or the one that lost the least of its military power
            var fighting = new List<BattleSimulationGroup>();
            foreach (var g in sim.Groups)
                if (g != null && (g.Role == EncounterGroupRole.Attacker || g.Role == EncounterGroupRole.Defender)) fighting.Add(g);
            BattleSimulationGroup winner = null;
            var alive = fighting.FindAll(g => g.Status == EncounterEntityStatus.Alive);
            if (alive.Count == 1) winner = alive[0];
            else if (alive.Count > 1)
            {
                float best = float.MinValue, second = float.MinValue;
                foreach (var g in alive)
                {
                    float d = g.GetPropertyValue(MainPowerDelta);
                    if (d > best) { second = best; best = d; winner = g; }
                    else if (d > second) second = d;
                }
                if (best - second < 1e-3f) winner = null; // a draw
            }

            foreach (var g in fighting)
            {
                bool won = g == winner;
                float enemyValueLost = 0f;
                if (won)
                    foreach (var other in fighting)
                        if (other != g)
                            foreach (var s in ShipsOf(other))
                                if (s.Status != EncounterEntityStatus.Alive) { var gs = Deeds.GameShipOf(s); if (gs != null) enemyValueLost += gs.GetPropertyValue(IndustryCost); }
                foreach (var s in ShipsOf(g))
                {
                    if (s.Status != EncounterEntityStatus.Alive) continue;
                    AfterBattleShip(Deeds.GameShipOf(s), won, enemyValueLost);
                }
            }
        }

        /// <summary>A ship that survived a battle: promotions, new officers, Supply salvage.</summary>
        internal static void AfterBattleShip(Ship ship, bool won, float enemyValueLost)
        {
            if (ship == null || ship.Disposed) return;
            var e = ShipLog.Get(ship, true);
            // promotions: officers that served in this battle (not the ones it brings)
            foreach (var o in e.Officers)
                if (o.Rank < 3 && Roll() < Promotion[o.Rank])
                {
                    o.Rank++;
                    Note(ship, Name(ship) + ": promoted to " + Title(o));
                    Plugin.Log.LogInfo(Phase0Logging.Stamp() + " OFFICER ship " + ship.GUID + " '" + Name(ship) + "': promoted to " + Title(o));
                }
            Rolls(ship, won);
            // Supply: salvage after a won battle
            if (won && enemyValueLost > 0f)
            {
                float pct = Pct(ship, Kind.Supply) + HonorificEffects.Of(ship, HonorificEffects.Fx.Salvage);
                if (pct > 0f) Salvage(ship, pct * enemyValueLost);
            }
        }

        private static void Rolls(Ship ship, bool won)
        {
            bool kinetic = false, beam = false, laser = false, missile = false, flak = false, pods = false, squadrons = false;
            if (ship.Sections != null)
                foreach (var sec in ship.Sections)
                {
                    if (sec == null || sec.Modules == null) continue;
                    foreach (var m in sec.Modules)
                    {
                        if (m == null || m.Definition == null) continue;
                        if (m.Definition is SquadronModuleDefinition) { squadrons = true; continue; }
                        var w = m.Definition as WeaponModuleDefinition;
                        if (w == null) continue;
                        switch (w.Type)
                        {
                            case WeaponType.Kinetic: case WeaponType.KineticRailgun: kinetic = true; break;
                            case WeaponType.Beam: beam = true; break;
                            case WeaponType.Laser: laser = true; break;
                            case WeaponType.Missile: missile = true; break;
                            case WeaponType.Flack: flak = true; break;
                            case WeaponType.BoardingPod: pods = true; break;
                        }
                    }
                }
            if (kinetic) Spawn(ship, Kind.Kinetics, "survived with kinetics");
            if (beam) Spawn(ship, Kind.Beam, "survived with beams");
            if (laser) Spawn(ship, Kind.Laser, "survived with lasers");
            if (missile) Spawn(ship, Kind.Missile, "survived with missiles");
            if (flak) Spawn(ship, Kind.Flak, "survived with flak");
            if (pods) Spawn(ship, Kind.Boarding, "survived with boarding pods");
            if (squadrons) Spawn(ship, Kind.Squadron, "survived with squadrons");
            Spawn(ship, Kind.DamageControl, "survived");
            Spawn(ship, Kind.Medical, "survived");
            Spawn(ship, Kind.Supply, "survived");
            Spawn(ship, Kind.Propulsion, "survived");
            Spawn(ship, Kind.Engineering, "survived");
            Spawn(ship, Kind.DynamicPositioning, "survived");
            if (Capacity.Full(ship)) Spawn(ship, Kind.Shipwright, "survived at full capacity");
            if (won)
            {
                Spawn(ship, Kind.CrewChief, "won");
                Spawn(ship, Kind.Commanding, "won");
                int size = SizeClass(ship);
                if (size == 1) Spawn(ship, Kind.Lieutenant, "won as a medium ship");
                if (size >= 2) Spawn(ship, Kind.Admiral, "won as a large ship");
            }
        }

        private static int SizeClass(Ship ship)
        {
            var tags = ship.SimulationObject.Tags;
            if (tags.Contains(TagNames.ShipSizeHuge) || tags.Contains(TagNames.ShipSizeJuggernaut)) return 3;
            if (tags.Contains(TagNames.ShipSizeLarge)) return 2;
            if (tags.Contains(TagNames.ShipSizeMedium)) return 1;
            return 0;
        }

        private static readonly StaticString Dust = "EmpireMoney";

        private static void Salvage(Ship ship, float amount)
        {
            var empire = ship.Empire;
            if (empire == null || amount < 1f) return;
            var treasury = empire.GetAgency<DepartmentOfTheTreasury>();
            if (treasury != null && treasury.TryTransferResources(empire, Dust, Mathf.Round(amount)))
                Plugin.Log.LogInfo(Phase0Logging.Stamp() + " OFFICER ship " + ship.GUID + " Supply Officer salvaged " + Mathf.Round(amount) + " Dust");
        }

        private static IEnumerable<BattleSimulationShip> ShipsOf(BattleSimulationGroup g)
        {
            if (g.Flotillas == null) yield break;
            foreach (var f in g.Flotillas)
            {
                if (f == null || f.Ships == null) continue;
                foreach (var s in f.Ships) if (s != null) yield return s;
            }
        }

        // ------------------------------------------------------------------ battle effects: squadrons (descriptor), crew chief (per phase)

        internal const int SquadronSteps = 80;
        internal static string SquadronDescriptor(int pct) { return "TacticalOfficerSquadron" + pct; }

        internal static void AddDescriptors(XmlDocument doc)
        {
            var root = doc.DocumentElement;
            foreach (XmlElement x in doc.GetElementsByTagName("SimulationDescriptor"))
                if (x.GetAttribute("Name").StartsWith("TacticalOfficer")) return;
            for (int pct = 1; pct <= SquadronSteps; pct++)
            {
                var d = doc.CreateElement("SimulationDescriptor");
                d.SetAttribute("Name", SquadronDescriptor(pct));
                d.SetAttribute("Type", SquadronDescriptor(pct));
                foreach (var prop in new[] { "Damage", "MaximumHealth" })
                {
                    var m = doc.CreateElement("Modifier");
                    m.SetAttribute("TargetProperty", prop);
                    m.SetAttribute("Operation", "Percent");
                    m.SetAttribute("Value", (pct / 100f).ToString(CultureInfo.InvariantCulture));
                    m.SetAttribute("Path", "ClassShip/ClassSection/ClassModuleSquadron");
                    d.AppendChild(m);
                }
                root.AppendChild(d);
            }
        }

        private static readonly Dictionary<ulong, int> phaseSeen = new Dictionary<ulong, int>();

        [HarmonyPatch(typeof(BattleSimulationShip), nameof(BattleSimulationShip.PhaseStart))]
        private static class PhaseEffects
        {
            private static void Postfix(BattleSimulationShip __instance, BattleSimulation simulation)
            {
                if (__instance.Status != EncounterEntityStatus.Alive || !simulation.IsBattlePhase) return;
                try
                {
                    var ship = Deeds.GameShipOf(__instance);
                    if (ship == null || Of(ship) == null || Of(ship).Count == 0) return;
                    ulong guid = __instance.EncounterEntityGUID;
                    int last;
                    bool first = !phaseSeen.TryGetValue(guid, out last);
                    if (!first && last == simulation.CurrentPhaseIndex) return;
                    phaseSeen[guid] = simulation.CurrentPhaseIndex;
                    if (phaseSeen.Count > 4000) phaseSeen.Clear();
                    if (first)
                    {
                        int sq = Mathf.Clamp(Mathf.RoundToInt(Value(ship, Kind.Squadron)), 0, SquadronSteps);
                        if (sq > 0)
                        {
                            var db = Databases.GetDatabase<SimulationDescriptor>();
                            SimulationDescriptor d;
                            if (db != null && db.TryGetValue(SquadronDescriptor(sq), out d))
                            {
                                __instance.AddDescriptor(d, simulation);
                                Plugin.Log.LogInfo(Phase0Logging.Stamp() + " OFFICER battle ship " + guid + " squadrons +" + sq + "%");
                            }
                        }
                        return;
                    }
                    // Crew Chief: part of the sector defences' health back every battle phase
                    float cc = Pct(ship, Kind.CrewChief);
                    if (cc > 0f)
                    {
                        var p = SectorDefense.Get(guid);
                        if (p != null && p.Any)
                        {
                            float max = 0f;
                            foreach (var h in p.HealthMax) max += h;
                            float used = SectorDefense.Refill(guid, false, max * cc);
                            if (used > 0f) Plugin.Log.LogInfo(Phase0Logging.Stamp() + " OFFICER battle ship " + guid + " Crew Chief restored " + used.ToString("0") + " sector health");
                        }
                    }
                }
                catch (System.Exception e) { Plugin.Log.LogWarning("Officers: phase: " + e.Message); }
            }
        }
    }
}
