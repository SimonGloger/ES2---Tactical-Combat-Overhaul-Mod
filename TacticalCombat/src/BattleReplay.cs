using HarmonyLib;
using UnityEngine;

namespace TacticalCombat
{
    /// <summary>
    /// Replay of the last battle from its report window ("A battle has ended ..."). The game can already re-watch a
    /// battle (GalaxyEncounter.StartPostExecutionWatch: every phase report the encounter keeps, played again from the
    /// start), behind a Watch button that the lobby setting hides. The button is shown here as "Replay", between
    /// Advanced and Done. A replay is observation only: all phase reports are in, so the turn gate never holds and
    /// no planning phase opens; the free camera, the tactical camera (F11) and the unit cards work as in battle.
    /// The mod's own battle data the replay needs (ship courses, squadron launches, missile looks) stays until the
    /// next battle starts. Once the window is closed the game drops the encounter; nothing is saved for later.
    /// </summary>
    internal static class BattleReplay
    {
        /// <summary>True from the Replay click until that battle view unloads.</summary>
        internal static bool Watching { get; private set; }

        internal static void Ended() { if (Watching) Plugin.Log.LogInfo(Phase0Logging.Stamp() + " REPLAY ended"); Watching = false; }

        private static readonly AccessTools.FieldRef<NotificationWindow, AgeControlButton> dismissRef =
            AccessTools.FieldRefAccess<NotificationWindow, AgeControlButton>("<DismissButton>k__BackingField");
        private static bool placedLogged;

        [HarmonyPatch(typeof(BattleReportNotificationWindow), "Refresh")]
        private static class ShowButton
        {
            private static void Postfix(BattleReportNotificationWindow __instance)
            {
                try
                {
                    var watch = __instance.WatchButton;
                    if (watch == null) return;
                    // the game's own rule without the lobby setting: no replay when a side retreated
                    bool retreated = __instance.OpponentHasRetreatedGroup != null && __instance.OpponentHasRetreatedGroup.Visible;
                    watch.Visible = !retreated;
                    if (__instance.WatchButtonLabel != null)
                    {
                        __instance.WatchButtonLabel.DisableAutoLocalize = true;
                        __instance.WatchButtonLabel.Text = "Replay";
                    }
                    var tip = watch.AgeTooltip;
                    if (tip != null) tip.Content = "Watch this battle again from the start: every battle turn in one go, no planning. " +
                                                    "Free camera, tactical camera (F11) and unit cards work as in battle. Only until this window is closed.";
                    Place(__instance, watch);
                }
                catch (System.Exception e) { Plugin.Log.LogWarning("BattleReplay: button: " + e.Message); }
            }
        }

        /// <summary>Between Advanced and Done, on their line.</summary>
        private static void Place(BattleReportNotificationWindow w, AgeTransform watch)
        {
            var adv = w.AdvancedReportButton;
            AgeControlButton done = null;
            try { done = dismissRef(w); } catch { }
            if (adv == null || done == null || done.AgeTransform == null || watch.transform.parent == null) return;
            var parentAt = watch.transform.parent.GetComponent<AgeTransform>();
            if (parentAt == null) return;
            Rect a = adv.GetGlobalPosition(), d = done.AgeTransform.GetGlobalPosition(), p = parentAt.GetGlobalPosition(), me = watch.GetGlobalPosition();
            if (a.width < 1f || d.width < 1f) return;
            float cx = a.x < d.x ? (a.xMax + d.x) * 0.5f : (d.xMax + a.x) * 0.5f;
            watch.AttachLeft = watch.AttachRight = watch.AttachTop = watch.AttachBottom = false;
            float x = cx - me.width * 0.5f - p.x, y = a.center.y - me.height * 0.5f - p.y;
            if (Mathf.Abs(watch.X - x) > 0.5f) watch.X = x;
            if (Mathf.Abs(watch.Y - y) > 0.5f) watch.Y = y;
            if (!placedLogged)
            {
                placedLogged = true;
                Plugin.Log.LogInfo("BattleReplay: Replay button placed at " + x.ToString("0") + "," + y.ToString("0") + " (advanced " + a + ", done " + d + ", button " + me + ")");
            }
        }

        [HarmonyPatch(typeof(BattleReportNotificationWindow), "OnWatchCb")]
        private static class OnReplay
        {
            private static void Prefix()
            {
                Watching = true;
                Planning.ResetForReplay();
                Plugin.Log.LogInfo(Phase0Logging.Stamp() + " REPLAY started");
            }
        }
    }
}
