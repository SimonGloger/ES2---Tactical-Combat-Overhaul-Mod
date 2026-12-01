using HarmonyLib;

namespace TacticalCombat
{
    /// <summary>Temporary: log why a battle aborts ("An error has been raised by the encounter").</summary>
    internal static class ErrorDiagnostics
    {
        [HarmonyPatch(typeof(ServerEncounter), nameof(ServerEncounter.RaiseError), new System.Type[0])]
        private static class RaiseErrorPlain
        {
            private static void Prefix()
            {
                Plugin.Log.LogError(Phase0Logging.Stamp() + " ENCOUNTER RaiseError() from:\n" + System.Environment.StackTrace);
            }
        }

        [HarmonyPatch(typeof(ServerEncounter), nameof(ServerEncounter.RaiseError), new[] { typeof(string) })]
        private static class RaiseErrorMessage
        {
            private static void Prefix(string error)
            {
                Plugin.Log.LogError(Phase0Logging.Stamp() + " ENCOUNTER RaiseError(\"" + error + "\") from:\n" + System.Environment.StackTrace);
            }
        }

        [HarmonyPatch(typeof(ServerEncounter), "OnOrderTicketRaised")]
        private static class TicketRaised
        {
            private static void Prefix(TicketRaisedEventArgs e)
            {
                if (e != null && e.Result.ToString() != "Processed")
                    Plugin.Log.LogError(Phase0Logging.Stamp() + " ENCOUNTER order failed: " +
                                        (e.Order == null ? "null" : e.Order.GetType().Name + " " + e.Order) + " -> " + e.Result);
            }
        }
    }
}
