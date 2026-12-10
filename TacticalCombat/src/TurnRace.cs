using System;
using Amplitude.Unity.Framework;
using HarmonyLib;

namespace TacticalCombat
{
    /// <summary>
    /// Fixes a hang in the game's own end of turn (not caused by the mod, but more likely in long late games).
    /// The normal path: the player ends the turn, the server stays in Turn_Main, asks the AI to finish, and moves to
    /// Turn_Finished once the AI reports WaitingForEndTurn. But when the AI asks for a sync at that moment, Turn_AI_Sync
    /// goes straight to Turn_Finished as soon as the player's client is finished, without asking the AI. Leaving
    /// Turn_Finished for the next sync then resets the AI to WaitingForBeginTurn, so it never reports ready, and
    /// Turn_Finished waits for it forever.
    /// Fix: after a sync, Turn_Finished is only entered when the AI is ready (or was ready when this turn's
    /// Turn_Finished began); otherwise back to Turn_Main, which keeps asking the AI to finish, as the game intends.
    /// </summary>
    internal static class TurnRace
    {
        private static bool finishedWithAiReady; // this turn's Turn_Finished began with the AI ready
        private static int caught;

        private static bool AiReady(IAIService ai)
        {
            return ai == null || ai.CurrentState == AIState.WaitingForEndTurn || ai.CurrentState == AIState.None;
        }

        [HarmonyPatch(typeof(GameServerState_Turn_Finished), nameof(GameServerState_Turn_Finished.Begin))]
        private static class FinishedBegin
        {
            private static void Prefix()
            {
                try { if (AiReady(Services.GetService<IAIService>())) finishedWithAiReady = true; } catch { }
            }
        }

        [HarmonyPatch(typeof(GameServerState_Turn_FinishedAndLocked), nameof(GameServerState_Turn_FinishedAndLocked.Begin))]
        private static class TurnDone
        {
            private static void Prefix() { finishedWithAiReady = false; }
        }

        private static readonly System.Reflection.MethodInfo clientFinished = FindClientCheck();

        private static System.Reflection.MethodInfo FindClientCheck()
        {
            foreach (var m in typeof(GameServerState).GetMethods(System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public))
                if (m.Name == "VerifyGameClientStateSynchronization" && m.IsGenericMethodDefinition)
                    return m.MakeGenericMethod(typeof(GameClientState_Turn_Finished));
            return null;
        }

        /// <summary>After the game's own step: where it posted Turn_Finished with the AI still busy, post Turn_Main
        /// instead (the state machine keeps the last posted state).</summary>
        [HarmonyPatch(typeof(GameServerState_Turn_AI_Sync), nameof(GameServerState_Turn_AI_Sync.Run))]
        private static class SyncDone
        {
            private static void Postfix(GameServerState_Turn_AI_Sync __instance)
            {
                try
                {
                    if (finishedWithAiReady || clientFinished == null) return;
                    var ai = Services.GetService<IAIService>();
                    if (ai == null || !ai.IsAISynchronizationFinished || AiReady(ai)) return;
                    if (!(bool)clientFinished.Invoke(__instance, null)) return; // the game goes back to Turn_Main itself
                    Traverse.Create(__instance).Property("GameServer").GetValue<GameServer>().PostStateChange(typeof(GameServerState_Turn_Main));
                    if (caught++ < 20) Plugin.Log.LogInfo("TurnRace: the turn was ended while the AI was still busy; waiting for the AI instead of hanging");
                }
                catch (Exception e) { if (caught++ < 20) Plugin.Log.LogWarning("TurnRace: " + e.Message); }
            }
        }
    }
}
