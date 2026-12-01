using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;

namespace TacticalCombat
{
    /// <summary>
    /// A ship's motto at the start of a planning phase: when ships with a motto (Ship Log) scored kills in the
    /// replay just played, one of them (random) has its motto shown above the movement box for 10 seconds, in italics and
    /// quotation marks, no wider than the movement controls. A ship whose motto was shown sits out the next two
    /// planning phases. Kills count only in the battle the player is fighting (the gated simulation).
    /// Each motto shown is recorded with the battle time it came at; a replay of that battle (no planning phases,
    /// no kills credited again) shows the same mottos when its clock passes those times, and the same one at the end.
    /// </summary>
    internal static class MottoBanner
    {
        private const float Duration = 6f, FadeOut = 1f, Gap = 10f;
        private const int Cooldown = 2; // planning phases a shown ship is left out

        private static readonly List<Ship> killers = new List<Ship>();   // kills since the last planning phase began
        private static readonly Dictionary<Ship, int> lastShown = new Dictionary<Ship, int>(); // ship -> phase counter when shown
        private static readonly List<Ship> candidates = new List<Ship>();
        private static int phaseCounter;
        private static bool wasPlanning;
        private static string text;
        private static float shownAt = -100f;
        private static GUIStyle style, shadow;

        // ---- record for the replay: battle time -> motto, per encounter (kept until the next battle records)
        private static string recordFor;
        private static readonly List<KeyValuePair<double, string>> record = new List<KeyValuePair<double, string>>();
        private static Ship recordLastKiller;
        private static int replayNext;

        private static string EncounterKey()
        {
            var ge = ClientReplay.Active;
            return ge != null && ge.Encounter != null ? ge.Encounter.GUID.ToString() : null;
        }

        private static bool ReplayOfRecord()
        {
            return BattleReplay.Watching && recordFor != null && recordFor == EncounterKey();
        }

        private static void Record(string motto)
        {
            string key = EncounterKey();
            if (key == null || BattleReplay.Watching) return;
            if (key != recordFor) { recordFor = key; record.Clear(); recordLastKiller = null; }
            record.Add(new KeyValuePair<double, string>(ClientReplay.Active.CurrentTime, motto));
        }

        /// <summary>A kill credited by Deeds; kept only if it happened in the battle the player fights.</summary>
        internal static void OnKill(Ship killer, object simulation)
        {
            if (killer == null || simulation == null || simulation != TurnGate.LastSimulation) return;
            if (!killers.Contains(killer)) killers.Add(killer);
            if (HasMotto(killer))
            {
                lastMottoKiller = killer; // the battle's end shows the motto of the last kill
                string key = EncounterKey();
                if (key != null && !BattleReplay.Watching)
                {
                    if (key != recordFor) { recordFor = key; record.Clear(); }
                    recordLastKiller = killer;
                }
            }
        }

        private static bool HasMotto(Ship s)
        {
            var e = ShipLog.Get(s, false);
            return e != null && !string.IsNullOrEmpty(e.Motto) && e.Motto.Trim().Length > 0;
        }

        // ---- battle end: the motto of the last kill under the game's outcome title ("Decisive Victory", "Defeat")

        private static Ship lastMottoKiller;
        private static string outcomeText;
        private static AgePrimitiveLabel outcomeLabel;

        [HarmonyPatch(typeof(BattleScreen), "RefreshOutcomeTitle")]
        private static class Outcome
        {
            private static void Postfix(BattleScreen __instance)
            {
                try
                {
                    outcomeLabel = __instance.OutcomeValue;
                    if (lastMottoKiller == null && ReplayOfRecord()) lastMottoKiller = recordLastKiller;
                    outcomeText = lastMottoKiller != null && HasMotto(lastMottoKiller) ? "\u201C" + ShipLog.Get(lastMottoKiller, false).Motto.Trim() + "\u201D" : null;
                    if (outcomeText != null)
                        Plugin.Log.LogInfo(Phase0Logging.Stamp() + " MOTTO at the battle's end: ship " + lastMottoKiller.GUID + " '" + ShipLog.DisplayName(lastMottoKiller) + "'");
                }
                catch (System.Exception e) { Plugin.Log.LogWarning("MottoBanner: outcome: " + e.Message); }
            }
        }

        /// <summary>Every GUI pass: while the outcome title shows, the last kill's motto right under it.</summary>
        internal static void OnGUIOutcome()
        {
            if (outcomeText == null || Event.current.type != EventType.Repaint) return;
            var at = outcomeLabel != null ? outcomeLabel.AgeTransform : null;
            if (at == null || !at.IsVisibleInHierarchy()) return;
            Rect g = at.GetGlobalPosition();
            float k = GameTooltip.AgeUnitsPerPixel(at);
            var label = new Rect(g.x / k, g.y / k, g.width / k, g.height / k);
            EnsureStyles();
            float w = HeadingBox.Width;
            var content = new GUIContent(outcomeText);
            float h = style.CalcHeight(content, w);
            var r = new Rect(Mathf.Round(label.center.x - w * 0.5f), label.yMax + Gap, w, h);
            shadow.normal.textColor = new Color(0f, 0f, 0f, 0.8f);
            GUI.Label(new Rect(r.x + 1f, r.y + 1f, r.width, r.height), content, shadow);
            style.normal.textColor = new Color(0.92f, 0.94f, 0.96f, 1f);
            GUI.Label(r, content, style);
        }

        /// <summary>Every GUI pass while a 3D battle runs: picks a motto when a planning phase begins, draws it.</summary>
        internal static void OnGUI(bool planning)
        {
            if (Event.current.type == EventType.Repaint || Event.current.type == EventType.Layout)
            {
                if (planning && !wasPlanning) PhaseStarted();
                wasPlanning = planning;
                if (Event.current.type == EventType.Repaint) ReplayTick();
            }
            if (text == null || Event.current.type != EventType.Repaint) return;
            float age = Time.unscaledTime - shownAt;
            if (age >= Duration || age < 0f) { text = null; return; }
            Draw(Mathf.Clamp01((Duration - age) / FadeOut));
        }

        /// <summary>Replay: the recorded motto once the clock reaches the time it was shown at in the battle.</summary>
        private static void ReplayTick()
        {
            if (!ReplayOfRecord() || replayNext >= record.Count) return;
            double now = ClientReplay.Active.CurrentTime;
            string show = null;
            while (replayNext < record.Count && now >= record[replayNext].Key - 0.05) show = record[replayNext++].Value;
            if (show == null) return;
            text = show;
            shownAt = Time.unscaledTime;
            Plugin.Log.LogInfo(Phase0Logging.Stamp() + " MOTTO replayed at " + now.ToString("0.0") + " s");
        }

        private static void PhaseStarted()
        {
            phaseCounter++;
            candidates.Clear();
            foreach (var s in killers)
            {
                var e = ShipLog.Get(s, false);
                if (e == null || string.IsNullOrEmpty(e.Motto) || e.Motto.Trim().Length == 0) continue;
                int shown;
                if (lastShown.TryGetValue(s, out shown) && phaseCounter - shown <= Cooldown) continue;
                candidates.Add(s);
            }
            killers.Clear();
            if (candidates.Count == 0) return;
            var pick = candidates[Random.Range(0, candidates.Count)];
            lastShown[pick] = phaseCounter;
            text = "“" + ShipLog.Get(pick, false).Motto.Trim() + "”";
            shownAt = Time.unscaledTime;
            Record(text);
            Plugin.Log.LogInfo(Phase0Logging.Stamp() + " MOTTO shown for ship " + pick.GUID + " '" + ShipLog.DisplayName(pick) + "' (" + candidates.Count + " candidate(s))");
            candidates.Clear();
        }

        /// <summary>
        /// Ambush strike (Stealth, as the replay shows the ship decloak): the motto of one of these ambushers (random
        /// among those with a motto that are not on the cooldown) shows at once; that ship then sits out the next
        /// planning phases like a shown killer. True if one was shown.
        /// </summary>
        internal static bool ShowAmbush(List<Ship> ambushers)
        {
            candidates.Clear();
            foreach (var s in ambushers)
            {
                if (s == null || !HasMotto(s) || candidates.Contains(s)) continue;
                int shown;
                if (lastShown.TryGetValue(s, out shown) && phaseCounter - shown <= Cooldown) continue;
                candidates.Add(s);
            }
            if (candidates.Count == 0) return false;
            var pick = candidates[Random.Range(0, candidates.Count)];
            lastShown[pick] = phaseCounter;
            text = "“" + ShipLog.Get(pick, false).Motto.Trim() + "”";
            shownAt = Time.unscaledTime;
            Record(text);
            Plugin.Log.LogInfo(Phase0Logging.Stamp() + " MOTTO ambush strike by ship " + pick.GUID + " '" + ShipLog.DisplayName(pick) + "' (" + candidates.Count + " candidate(s))");
            candidates.Clear();
            return true;
        }

        private static void Draw(float alpha)
        {
            EnsureStyles();
            float w = HeadingBox.Width;
            var content = new GUIContent(text);
            float h = style.CalcHeight(content, w);
            // just above the movement box (where it is, or would be with a ship selected)
            Rect slot = HeadingBox.SlotRect();
            var r = new Rect(slot.x, slot.y - Gap - h, w, h);
            shadow.normal.textColor = new Color(0f, 0f, 0f, 0.8f * alpha);
            GUI.Label(new Rect(r.x + 1f, r.y + 1f, r.width, r.height), content, shadow);
            style.normal.textColor = new Color(0.92f, 0.94f, 0.96f, alpha);
            GUI.Label(r, content, style);
        }

        private static void EnsureStyles()
        {
            if (style != null) return;
            style = new GUIStyle(GUI.skin.label) { fontSize = 22, fontStyle = FontStyle.Italic, wordWrap = true, alignment = TextAnchor.UpperCenter, padding = new RectOffset(0, 0, 0, 0) };
            if (GameSkin.BodyFont != null) style.font = GameSkin.BodyFont;
            shadow = new GUIStyle(style);
        }

        /// <summary>A new battle: kills and the banner of the last one are dropped (cooldowns stay).</summary>
        internal static void Clear()
        {
            killers.Clear();
            text = null;
            wasPlanning = false;
            lastMottoKiller = null;
            outcomeText = null;
            outcomeLabel = null;
            replayNext = 0;
        }
    }
}
