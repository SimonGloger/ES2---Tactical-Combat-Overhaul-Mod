using System.Collections.Generic;
using System.Globalization;
using System.Xml;
using HarmonyLib;
using UnityEngine;

namespace TacticalCombat
{
    /// <summary>
    /// EMP Missiles (see _Modding/NewModules.md). A missile weapon module in two tiers: T2 (Antimatter, Mk4 weapon
    /// tech, a copy of the base Missile 4) and T3 (Quadrinix, Mk5 tech, a copy of Missile 5). It takes a weapon slot and
    /// its twin (the twin must stay empty) and works only in a front-facing slot; otherwise it does not fire.
    /// A hit does no damage: the ship hit has its weapons and engines disabled for the next 1 (T2) or 2 (T3) battle
    /// turns. A disabled ship does not fire and keeps its heading, coasting at half the speed of its last own turn.
    /// </summary>
    internal static class Emp
    {
        internal const string Prefix = "ModuleTacticalEMP";
        internal const string ClassName = "ModuleTacticalEMP";
        private static readonly int[] Tiers = { 2, 3 };
        private static readonly string[] Source = { "ModuleWeaponMissile4", "ModuleWeaponMissile5" };
        private static readonly string[] Strategic = { "Strategic4", "Strategic6" };
        private static readonly string[] Technology = { "TechnologyStageMilitary4", "TechnologyStageMilitary5" }; // Military eras 4 and 5 (never exclusive)
        private static readonly string[] Icons = { "ModuleSupportJammer1Strategic3", "ModuleSupportJammer2Strategic5" };

        internal static string Name(int tier) { return Prefix + "T" + tier; }
        internal static int TurnsOf(int tier) { return tier >= 3 ? 2 : 1; }

        internal static int TierOf(string moduleName)
        {
            if (moduleName == null || !moduleName.StartsWith(Prefix)) return 0;
            foreach (int t in Tiers) if (moduleName == Name(t)) return t;
            return 0;
        }

        // ------------------------------------------------------------------ data

        /// <summary>ModuleDefinitions[Weapon].xml: the two EMP modules, copies of base missiles.</summary>
        internal static int AddModules(XmlDocument doc)
        {
            var root = doc.DocumentElement;
            var byName = new Dictionary<string, XmlElement>();
            foreach (XmlNode n in root.ChildNodes)
            {
                var e = n as XmlElement;
                if (e != null && e.HasAttribute("Name")) byName[e.GetAttribute("Name")] = e;
            }
            int added = 0;
            for (int i = 0; i < Tiers.Length; i++)
            {
                XmlElement src;
                if (byName.ContainsKey(Name(Tiers[i])) || !byName.TryGetValue(Source[i], out src)) continue;
                var c = (XmlElement)src.CloneNode(true);
                c.SetAttribute("Name", Name(Tiers[i]));
                c.SetAttribute("Family", ClassName);
                c.SetAttribute("GuiCategory", "Category" + Strategic[i]);
                var drop = new List<XmlNode>();
                XmlNode firstRef = null;
                foreach (XmlNode n in c.ChildNodes)
                {
                    var e = n as XmlElement;
                    if (e == null) continue;
                    if (e.Name == "TechnologyPrerequisite") e.InnerText = Technology[i];
                    if (e.Name == "Cost" && e.GetAttribute("ResourceName") != "SystemProduction") drop.Add(e);
                    if (e.Name == "SimulationDescriptorReference" && firstRef == null) firstRef = e;
                }
                foreach (var n in drop) c.RemoveChild(n);
                XmlNode cost = null;
                foreach (XmlNode n in c.ChildNodes) if (n.Name == "Cost") cost = n;
                var strat = doc.CreateElement("Cost");
                strat.SetAttribute("ResourceName", Strategic[i]);
                strat.SetAttribute("Instant", "true");
                strat.InnerText = "1";
                if (cost != null) c.InsertAfter(strat, cost); else c.PrependChild(strat);
                foreach (var refName in new[] { ClassName, "ModuleTypeStrategic", InfoName(Tiers[i]), InfoTwin })
                {
                    var r = doc.CreateElement("SimulationDescriptorReference");
                    r.SetAttribute("Name", refName);
                    if (firstRef != null) c.InsertBefore(r, firstRef); else c.AppendChild(r);
                }
                src.ParentNode.InsertAfter(c, src);
                added++;
            }
            return added;
        }

        private const string InfoTwin = "TacticalModInfoEmpTwin";
        private static string InfoName(int tier) { return "TacticalModInfoEmpT" + tier; }
        private static string InfoText(int tier)
        {
            int n = TurnsOf(tier);
            return "No damage: a ship hit has weapons and engines disabled for " + n + (n == 1 ? " battle turn" : " battle turns") + " and coasts on at half speed";
        }

        /// <summary>SimulationDescriptors[Module].xml: the class and the tooltip lines.</summary>
        internal static void AddDescriptors(XmlDocument doc)
        {
            var root = doc.DocumentElement;
            foreach (XmlElement e in doc.GetElementsByTagName("SimulationDescriptor"))
                if (e.GetAttribute("Name") == ClassName) return;
            var names = new List<string> { ClassName, InfoTwin };
            foreach (int t in Tiers) names.Add(InfoName(t));
            foreach (var n in names)
            {
                var d = doc.CreateElement("SimulationDescriptor");
                d.SetAttribute("Name", n);
                d.SetAttribute("Type", n);
                root.AppendChild(d);
            }
        }

        /// <summary>GuiElements[Modules].xml: title, description, icon, tooltip lines.</summary>
        internal static void AddGuiElements(XmlDocument doc)
        {
            var root = doc.DocumentElement;
            foreach (XmlNode n in root.ChildNodes)
                if (n is XmlElement && ((XmlElement)n).GetAttribute("Name") == Name(Tiers[0])) return;
            foreach (int t in Tiers)
            {
                int i = System.Array.IndexOf(Tiers, t);
                var g = doc.CreateElement("ExtendedGuiElement");
                g.SetAttribute("Name", Name(t));
                Add(doc, g, "Title", ShipModsXml.ResourceTitle(Strategic[i]) + " EMP Missiles");
                Add(doc, g, "Description", InfoText(t) + ". Takes a weapon slot and its twin (the twin must stay empty); only fires from a front-facing slot.");
                var icons = doc.CreateElement("Icons");
                var icon = doc.CreateElement("Icon");
                icon.SetAttribute("Size", "Small");
                icon.SetAttribute("Path", "Bitmaps/Dynamic/Modules/" + Icons[i]);
                icons.AppendChild(icon);
                g.AppendChild(icons);
                root.AppendChild(g);
                var info = doc.CreateElement("GuiElement");
                info.SetAttribute("Name", InfoName(t));
                Add(doc, info, "Title", InfoText(t));
                root.AppendChild(info);
            }
            var twin = doc.CreateElement("GuiElement");
            twin.SetAttribute("Name", InfoTwin);
            Add(doc, twin, "Title", "Takes a weapon slot and its twin; only fires from a front-facing slot");
            root.AppendChild(twin);
        }

        private static void Add(XmlDocument doc, XmlElement parent, string name, string text)
        {
            var c = doc.CreateElement(name);
            c.InnerText = text;
            parent.AppendChild(c);
        }

        // ------------------------------------------------------------------ fitting: front slot, twin empty

        internal static bool IsFront(SlotDefinition slot)
        {
            return slot != null && slot.LinesOfSight != null && slot.LinesOfSight.Count > 0 && slot.LinesOfSight[0].Direction.z > 0.7f;
        }

        /// <summary>Why an EMP module on this ship would not fire (null: it fires).</summary>
        internal static string Problem(Ship ship, Module m)
        {
            if (m == null || m.Slot == null) return null;
            if (!IsFront(m.Slot.Definition)) return "INACTIVE: only fires from a front-facing slot";
            ShipSection section = null;
            if (ship != null && ship.Sections != null)
                foreach (var s in ship.Sections) if (s != null && s.Modules != null && s.Modules.Contains(m)) section = s;
            if (section != null && EscortAuras.TwinOccupied(ship, section, m)) return "INACTIVE: its twin weapon slot must stay empty";
            return null;
        }

        private static readonly Dictionary<BattleSimulationModule_Weapon, bool> fires = new Dictionary<BattleSimulationModule_Weapon, bool>();

        /// <summary>Battle: may this EMP launcher fire (front slot, twin empty)?</summary>
        private static bool MayFire(BattleSimulationModule_Weapon w)
        {
            bool ok;
            if (fires.TryGetValue(w, out ok)) return ok;
            ok = true;
            try
            {
                var ship = Deeds.GameShipOf(Deeds.ShipOfModule(w));
                if (ship != null && ship.Sections != null)
                    foreach (var s in ship.Sections)
                    {
                        if (s == null || s.Modules == null) continue;
                        foreach (var m in s.Modules)
                            if (m != null && m.Slot != null && m.Slot.Definition == w.SlotDefinition && TierOf(m.Definition != null ? m.Definition.Name.ToString() : null) > 0)
                                ok = Problem(ship, m) == null;
                    }
                else ok = IsFront(w.SlotDefinition);
            }
            catch { }
            if (fires.Count > 4000) fires.Clear();
            fires[w] = ok;
            if (!ok)
            {
                var bs = Deeds.ShipOfModule(w);
                Plugin.Log.LogInfo("EMP launcher on battle ship " + (bs != null ? bs.EncounterEntityGUID.ToString() : "?") +
                    " will not fire this battle: not in a front-facing slot, or its twin slot is not empty");
            }
            return ok;
        }

        // ------------------------------------------------------------------ battle: hits, disabled ships

        private class Disabled { public int From, To; }
        private static readonly Dictionary<ulong, Disabled> disabled = new Dictionary<ulong, Disabled>();

        /// <summary>Is this ship (encounter GUID) disabled during the given battle turn?</summary>
        internal static bool IsDisabled(ulong ship, int phase)
        {
            Disabled d;
            return disabled.TryGetValue(ship, out d) && phase >= d.From && phase <= d.To;
        }

        /// <summary>Turns still disabled from the given turn on (0: not disabled).</summary>
        internal static int TurnsLeft(ulong ship, int phase)
        {
            Disabled d;
            if (!disabled.TryGetValue(ship, out d) || phase > d.To) return 0;
            return d.To - Mathf.Max(phase, d.From) + 1;
        }

        private static readonly Amplitude.StaticString EffectiveDamage = "EffectiveDamage";

        /// <summary>
        /// Hit events of a salvo (HonorificEffects): true if it is an EMP salvo. Its damage is zeroed at every event
        /// (a missile crossing a shield raises Attack_HitShield before the hit). Only the real hit (Attack_PrepareHitTarget,
        /// which a miss never raises) disables the ship: at the shield crossing the game has not picked the part of
        /// the ship hit yet, and the missile may still miss.
        /// </summary>
        internal static bool OnHit(BattleSimulationSalvo salvo, EncounterEventType eventType, IBattleSimulationEntity eventTarget, BattleSimulation sim)
        {
            var def = salvo.Launcher != null ? salvo.Launcher.WeaponModuleDefinition : null;
            int tier = TierOf(def != null ? def.Name.ToString() : null);
            if (tier <= 0) return false;
            salvo.SetPropertyBaseValue(EffectiveDamage, 0f);
            salvo.Refresh();
            if (eventType != EncounterEventType.Attack_PrepareHitTarget) return true;
            var target = Deeds.ShipOfEntity(eventTarget) ?? Deeds.ShipOfEntity(salvo.SubTarget) ?? salvo.Target as BattleSimulationShip;
            if (target == null || target.Status != EncounterEntityStatus.Alive)
            {
                Plugin.Log.LogInfo(Phase0Logging.Stamp() + " EMP hit, but no living ship to disable (" + (eventTarget != null ? eventTarget.GetType().Name : "no target") + ")");
                return true;
            }
            ulong key = target.EncounterEntityGUID;
            int phase = sim.CurrentPhaseIndex;
            Disabled d;
            if (!disabled.TryGetValue(key, out d) || d.To < phase) disabled[key] = d = new Disabled { From = phase + 1, To = phase };
            d.To = Mathf.Max(d.To, phase + TurnsOf(tier));
            Plugin.Log.LogInfo(Phase0Logging.Stamp() + " EMP battle ship " + key + " disabled for battle turns " + d.From + ".." + d.To);
            return true;
        }

        // ------------------------------------------------------------------ log: what became of each EMP salvo

        // EMP salvos in flight -> "ship A at ship B" (logged when they hit, miss, lose the target or are shot down)
        private static readonly Dictionary<BattleSimulationSalvo, string> inFlight = new Dictionary<BattleSimulationSalvo, string>();

        private static string Guid(BattleSimulationShip s) { return s != null ? s.EncounterEntityGUID.ToString() : "?"; }

        [HarmonyPatch(typeof(BattleSimulation), nameof(BattleSimulation.RaiseBattleSimulationEvent))]
        private static class Track
        {
            private static void Prefix(BattleSimulation __instance, EncounterEventType eventType, IBattleSimulationEntity initiator, IBattleSimulationEntity target)
            {
                if (eventType != EncounterEventType.Attack_PrepareSalvoLaunched && eventType != EncounterEventType.Attack_PrepareHitTarget &&
                    eventType != EncounterEventType.Attack_Miss && eventType != EncounterEventType.Attack_TargetLost) return;
                var salvo = initiator as BattleSimulationSalvo;
                if (salvo == null) return;
                try
                {
                    if (eventType == EncounterEventType.Attack_PrepareSalvoLaunched)
                    {
                        var def = salvo.Launcher != null ? salvo.Launcher.WeaponModuleDefinition : null;
                        if (TierOf(def != null ? def.Name.ToString() : null) <= 0) return;
                        string who = "battle ship " + Guid(Deeds.ShipOfModule(salvo.Launcher)) + " at ship " + Guid(Deeds.ShipOfEntity(target));
                        if (inFlight.Count > 500) inFlight.Clear();
                        inFlight[salvo] = who;
                        Plugin.Log.LogInfo(Phase0Logging.Stamp() + " EMP launched by " + who + " (battle turn " + __instance.CurrentPhaseIndex + ")");
                        return;
                    }
                    string w;
                    if (!inFlight.TryGetValue(salvo, out w)) return;
                    inFlight.Remove(salvo);
                    string what = eventType == EncounterEventType.Attack_PrepareHitTarget ? "hit" : eventType == EncounterEventType.Attack_Miss ? "missed" : "lost its target";
                    Plugin.Log.LogInfo(Phase0Logging.Stamp() + " EMP salvo of " + w + " " + what);
                }
                catch { }
            }
        }

        /// <summary>An EMP salvo destroyed without hitting, missing or losing its target was shot down (flak, fighters).</summary>
        [HarmonyPatch(typeof(BattleSimulationEntity), "Destroy", new[] { typeof(IEncounterReportInstructionsContainer) })]
        private static class ShotDown
        {
            private static void Prefix(BattleSimulationEntity __instance)
            {
                var salvo = __instance as BattleSimulationSalvo;
                string w;
                if (salvo == null || inFlight.Count == 0 || !inFlight.TryGetValue(salvo, out w)) return;
                inFlight.Remove(salvo);
                Plugin.Log.LogInfo(Phase0Logging.Stamp() + " EMP salvo of " + w + " was shot down");
            }
        }

        /// <summary>Disabled ships and misplaced EMP launchers do not fire.</summary>
        [HarmonyPatch(typeof(BattleSimulationModule_Weapon), nameof(BattleSimulationModule_Weapon.PhaseUpdate))]
        [HarmonyPriority(Priority.First)]
        private static class NoFire
        {
            private static bool Prefix(BattleSimulationModule_Weapon __instance, BattleSimulation simulation)
            {
                try
                {
                    var def = __instance.WeaponModuleDefinition;
                    if (def != null && TierOf(def.Name.ToString()) > 0 && !MayFire(__instance)) return false;
                    if (disabled.Count == 0) return true;
                    var ship = Deeds.ShipOfModule(__instance);
                    return ship == null || !IsDisabled(ship.EncounterEntityGUID, simulation.CurrentPhaseIndex);
                }
                catch { return true; }
            }
        }

        // ------------------------------------------------------------------ movement: a disabled ship coasts

        private static readonly Dictionary<ulong, float> lastLength = new Dictionary<ulong, float>();
        private static readonly Dictionary<ulong, float> coastLength = new Dictionary<ulong, float>();

        /// <summary>
        /// Every turn's course becomes a motion segment here (own ships, escorts, enemy AI). A disabled ship's course
        /// is replaced: straight ahead along its current heading, half the length of its last own course.
        /// </summary>
        [HarmonyPatch(typeof(TacticalMotion), nameof(TacticalMotion.AddCourseSegment))]
        private static class Coast
        {
            private static void Prefix(ulong guid, double t0, Vector3 start, Quaternion startRot, ref Vector3 end, ref Quaternion endRot)
            {
                try
                {
                    int phase = PhaseAt(t0);
                    if (phase >= 0 && IsDisabled(guid, phase))
                    {
                        float len;
                        if (!coastLength.TryGetValue(guid, out len))
                        {
                            float last;
                            len = lastLength.TryGetValue(guid, out last) ? last * 0.5f : 0f;
                            coastLength[guid] = len;
                        }
                        end = start + startRot * Vector3.forward * len;
                        endRot = startRot;
                        Plugin.Log.LogInfo(Phase0Logging.Stamp() + " EMP ship " + guid + " disabled: coasts " + len.ToString("0") + " on its heading");
                        return;
                    }
                    coastLength.Remove(guid);
                    lastLength[guid] = Vector3.Distance(start, end);
                }
                catch { }
            }
        }

        /// <summary>The battle turn whose orders Planning.CommitOrders is turning into motion (-1 outside).</summary>
        internal static int CommitPhase = -1;

        private static int PhaseAt(double t0) { return CommitPhase; }

        // the last battle turn the simulation started: planning between turns is for the one after it
        private static int lastStarted = -1;

        [HarmonyPatch(typeof(BattleSimulationShip), nameof(BattleSimulationShip.PhaseStart))]
        private static class TrackPhase
        {
            // BattleSimulation.PhaseStart is a coroutine; the ships' PhaseStart runs inside it with the turn already set
            private static void Postfix(BattleSimulation simulation) { if (simulation != null) lastStarted = simulation.CurrentPhaseIndex; }
        }

        /// <summary>Battle turns this ship stays disabled, counted from the turn being planned (0: free).</summary>
        internal static int TurnsLeftForPlanning(ulong ship) { return lastStarted < 0 ? 0 : TurnsLeft(ship, lastStarted + 1); }

        internal static void ClearBattle() { disabled.Clear(); lastLength.Clear(); coastLength.Clear(); fires.Clear(); inFlight.Clear(); }
    }
}
