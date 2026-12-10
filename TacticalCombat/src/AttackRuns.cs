using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;

namespace TacticalCombat
{
    /// <summary>
    /// Attack runs of squadrons against ships (both sides), and repair bots working on a ship.
    ///  - A squadron attacking an enemy ship (player: an Attack order; enemy AI: its mission's main target) starts its
    ///    run when it reaches the target's spacing envelope. Until then the target's flak shoots it as it crosses in.
    ///  - During the run the target's own flak ignores it ("under the guns"); flak of every other ship still hits it.
    ///  - A run lasts RunPhases battle turns, or until the target is gone or the squadron turns to another target.
    ///    Player squadrons then break off and fly back to their carrier (SquadronControl); enemy squadrons keep the
    ///    game's AI. Either way a new run on the same ship needs a new approach: the squadron first has to leave
    ///    that ship's flak sphere.
    ///  - Repair bots: "on the ship" while within 1.5 envelopes of the ship they repair (no timer, marker only).
    /// The client draws a marker on the ship (card and 3D view) for every run at the replay time.
    /// </summary>
    internal static class AttackRuns
    {
        internal const float RunPhases = 2f;

        internal class Run
        {
            public ulong Squadron, Ship;
            public double Start, End = double.MaxValue;
            public bool Bot, Own;
        }

        private static readonly Dictionary<ulong, Run> active = new Dictionary<ulong, Run>();
        private static readonly List<Run> all = new List<Run>();          // history, for the client and replays
        private static readonly Dictionary<ulong, ulong> lockedOut = new Dictionary<ulong, ulong>(); // squadron -> ship it must leave first
        private static readonly HashSet<ulong> finished = new HashSet<ulong>(); // player squadrons whose run timed out
        private static readonly Dictionary<ulong, double> runEnds = new Dictionary<ulong, double>(); // squadron -> planned end

        internal static void Clear()
        {
            active.Clear();
            all.Clear();
            lockedOut.Clear();
            finished.Clear();
            runEnds.Clear();
        }

        /// <summary>Is this squadron in an attack run against that ship right now (server)?</summary>
        internal static bool Immune(ulong squadron, ulong ship)
        {
            Run r;
            return active.TryGetValue(squadron, out r) && !r.Bot && r.Ship == ship;
        }

        /// <summary>True once when a player squadron's run has timed out (it then flies home).</summary>
        internal static bool TakeFinished(ulong squadron) { return finished.Remove(squadron); }

        // ------------------------------------------------------------------ server

        [HarmonyPatch(typeof(BattleSimulationModule_Squadron), nameof(BattleSimulationModule_Squadron.PhaseUpdate))]
        private static class Track
        {
            private static void Postfix(BattleSimulationModule_Squadron __instance, BattleSimulation simulation)
            {
                if (!TurnGate.Enabled || simulation == null || !simulation.IsBattlePhase) return;
                try { Update(__instance, simulation); }
                catch (System.Exception e)
                {
                    if (!warned) { warned = true; Plugin.Log.LogWarning("AttackRuns: " + e); }
                }
            }
        }

        private static bool warned;

        private static void Update(BattleSimulationModule_Squadron sq, BattleSimulation sim)
        {
            ulong guid = sq.EncounterEntityGUID;
            double now = sim.CurrentTime;
            bool alive = sq.Status == EncounterEntityStatus.Alive;
            bool bot = RepairBots.IsBot(sq);
            bool own = SquadronControl.Controlled.Contains(guid);
            bool managed = own || SquadronControl.AiManaged.Contains(guid); // runs on the mod's orders
            BattleSimulationShip target = alive ? TargetOf(sq, sim, managed, bot) : null;

            Run run;
            if (active.TryGetValue(guid, out run))
            {
                string why = null;
                if (!alive) why = "squadron lost";
                else if (target == null || target.EncounterEntityGUID != run.Ship) why = "target changed or gone";
                else if (target.Status != EncounterEntityStatus.Alive) why = "target gone";
                else if (bot && Flat(sq.Position - target.Position) > 1.5f * Envelope(target)) why = "left the ship";
                else if (!bot && now >= runEnds[guid]) why = "timed out";
                if (why == null) return;
                run.End = now;
                active.Remove(guid);
                if (!bot) lockedOut[guid] = run.Ship;
                if (!bot && managed && why == "timed out") finished.Add(guid);
                Plugin.Log.LogInfo(Phase0Logging.Stamp() + " RUN " + (bot ? "repair bots " : own ? "squadron " : "enemy squadron ") + guid +
                                   " on ship " + run.Ship + " ended (" + why + ") after " + (now - run.Start).ToString("0.0") + " s, health " + Health(sq));
                return;
            }

            if (target == null || target.Status != EncounterEntityStatus.Alive) return;
            ulong ship = target.EncounterEntityGUID;
            float dist = Flat(sq.Position - target.Position);
            ulong locked;
            if (lockedOut.TryGetValue(guid, out locked))
            {
                if (dist > WeaponTargeting.FlakRange || locked != ship) lockedOut.Remove(guid);
                else return; // still inside the sphere of the ship it just attacked
            }
            if (dist > Envelope(target)) return;
            run = new Run { Squadron = guid, Ship = ship, Start = now, Bot = bot, Own = own };
            active[guid] = run;
            all.Add(run);
            runEnds[guid] = now + RunPhases * SquadronControl.PhaseDuration;
            Plugin.Log.LogInfo(Phase0Logging.Stamp() + " RUN " + (bot ? "repair bots " : own ? "squadron " : "enemy squadron ") + guid +
                               " on ship " + ship + " started at distance " + dist.ToString("0") + ", health " + Health(sq) +
                               (bot ? "" : " (its flak holds fire on it for " + RunPhases + " battle turns)"));
        }

        /// <summary>The ship this squadron attacks (enemy) or repairs (bots, friendly); null if none.</summary>
        private static BattleSimulationShip TargetOf(BattleSimulationModule_Squadron sq, BattleSimulation sim, bool own, bool bot)
        {
            BattleSimulationShip ship;
            if (own)
            {
                var order = SquadronControl.OrderOf(sq.EncounterEntityGUID);
                if (order == null || order.Target == 0) return null;
                if (bot ? order.Kind != SquadronControl.Kind.Guard : order.Kind != SquadronControl.Kind.Attack) return null;
                ship = Deeds.ShipOfEntity(SquadronControl.Entity(sim, order.Target));
            }
            else ship = Deeds.ShipOfEntity(sq.MainTarget as IBattleSimulationEntity);
            if (ship == null) return null;
            bool enemy = ship.GroupEncounterGUID != sq.GroupEncounterGUID;
            return bot ? (enemy ? null : ship) : (enemy ? ship : null);
        }

        private static float Envelope(BattleSimulationShip s) { return Spacing.EnvelopeOf(SquadronControl.SizeClass(s)); }

        private static float Flat(Vector3 d) { d.y = 0f; return d.magnitude; }

        private static string Health(BattleSimulationModule_Squadron sq)
        {
            try
            {
                return sq.GetPropertyValue(SimulationProperties.ShipModule_Squadron.Health).ToString("0") + "/" +
                       sq.GetPropertyValue(SimulationProperties.ShipModule_Squadron.MaximumHealth).ToString("0");
            }
            catch { return "?"; }
        }

        // ------------------------------------------------------------------ client markers

        private class Marks { public int Attackers, Bots; public bool OwnAttackers; }

        /// <summary>Runs on each ship at the client's replay time (ship encounter GUID -> counts).</summary>
        private static Dictionary<ulong, Marks> MarksAt(double t)
        {
            var result = new Dictionary<ulong, Marks>();
            for (int i = 0; i < all.Count; i++)
            {
                var r = all[i];
                if (t < r.Start || t >= r.End) continue;
                Marks m;
                if (!result.TryGetValue(r.Ship, out m)) result[r.Ship] = m = new Marks();
                if (r.Bot) m.Bots++;
                else { m.Attackers++; if (r.Own) m.OwnAttackers = true; }
            }
            return result;
        }

        private static int marksFrame = -1;
        private static Dictionary<ulong, Marks> frameMarks;

        private static Dictionary<ulong, Marks> Current()
        {
            if (Time.frameCount == marksFrame && frameMarks != null) return frameMarks;
            marksFrame = Time.frameCount;
            frameMarks = ClientReplay.Active != null && all.Count > 0 ? MarksAt(ClientReplay.Active.CurrentTime) : new Dictionary<ulong, Marks>();
            return frameMarks;
        }

        private static Texture2D botIcon;
        private static bool botIconTried;

        private static Texture2D BotIcon()
        {
            if (!botIconTried)
            {
                botIconTried = true;
                try { botIcon = Gui.GetTexture("ModuleSupportRepair1", Gui.ImageSize.Small); } catch { botIcon = null; }
            }
            return botIcon;
        }

        private static readonly Color AttackColor = new Color(1f, 0.3f, 0.25f, 1f), RepairColor = new Color(0.5f, 1f, 0.6f, 1f);

        /// <summary>Badges in a row from (x, y) leftwards: red bomber for attack runs, green repair icon for bots.</summary>
        private static void Badges(Marks m, float right, float y, float size)
        {
            var old = GUI.color;
            float x = right;
            if (m.Attackers > 0) { x -= size; Badge(new Rect(x, y, size, size), UnitCards.TypeIcon(null, true), AttackColor, m.Attackers, "B"); x -= 3f; }
            if (m.Bots > 0) { x -= size; Badge(new Rect(x, y, size, size), BotIcon(), RepairColor, m.Bots, "R"); }
            GUI.color = old;
        }

        private static GUIStyle countStyle;

        private static void Badge(Rect r, Texture2D tex, Color c, int count, string fallback)
        {
            GUI.color = new Color(0f, 0f, 0f, 0.65f);
            GUI.DrawTexture(new Rect(r.x - 2f, r.y - 2f, r.width + 4f, r.height + 4f), Texture2D.whiteTexture);
            GUI.color = c;
            if (tex != null) GUI.DrawTexture(r, tex, ScaleMode.ScaleToFit, true);
            else GUI.Label(r, fallback);
            if (count > 1)
            {
                if (countStyle == null) countStyle = new GUIStyle(GUI.skin.label) { fontSize = 11, alignment = TextAnchor.LowerRight, fontStyle = FontStyle.Bold };
                GUI.color = Color.white;
                GUI.Label(new Rect(r.x, r.y + 2f, r.width + 3f, r.height + 2f), "×" + count, countStyle);
            }
        }

        /// <summary>Unit card: badges in the image's top right corner.</summary>
        internal static void DrawCardBadges(GalaxyEncounterShip s, Rect image)
        {
            if (Event.current.type != EventType.Repaint || s == null || s.EncounterShip == null) return;
            Marks m;
            if (!Current().TryGetValue((ulong)s.EncounterShip.EncounterEntityGUID, out m)) return;
            Badges(m, image.xMax - 2f, image.y + 2f, Mathf.Min(18f, image.height - 4f));
        }

        /// <summary>3D view (planning and replay, every camera): badges above every ship under attack or repair.</summary>
        internal static void DrawShipBadges()
        {
            if (Event.current.type != EventType.Repaint || Deployment.Active) return;
            var marks = Current();
            if (marks.Count == 0) return;
            Camera cam = Planning.ArenaCamera();
            if (cam == null) return;
            float size = 20f * Mathf.Max(1f, Screen.height / 1080f);
            if (!Planning.InScanView()) return; // badges only in the tactical view, never over the cinematic camera
            foreach (var kv in marks)
            {
                var m = kv.Value;
                var ship = WeaponPlanning.ShipByGuid(kv.Key);
                if (ship == null || !ship.IsValid() || Stealth.IsHiddenEnemy(ship)) continue;
                Vector3 sp = cam.WorldToScreenPoint(ship.Position);
                if (sp.z <= 0f) continue;
                float w = (m.Attackers > 0 ? size + 3f : 0f) + (m.Bots > 0 ? size : 0f);
                Badges(m, sp.x + w / 2f, Screen.height - sp.y - 40f * Mathf.Max(1f, Screen.height / 1080f), size);
            }
        }
    }
}
