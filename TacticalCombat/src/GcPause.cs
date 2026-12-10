using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using BepInEx.Configuration;
using HarmonyLib;

namespace TacticalCombat
{
    /// <summary>
    /// Garbage collection paused during battles, run when it does not hurt.
    ///
    /// Unity 5.5's Mono uses the Boehm collector: stop-the-world, non-generational, so every run marks the whole live
    /// heap (2.3+ GB late in a campaign: ~1.9 s). The game allocates ~10 MB/s during battle playback, which set one off
    /// every ~20 s, mid-replay. Boehm's GC_dont_gc flag (what GC_disable sets) stops automatic runs; the heap grows
    /// instead. Mono does not export it, but its exported mono_gc_collect leads to it: mono_gc_collect jumps to
    /// GC_gcollect, which calls GC_try_to_collect, which calls GC_try_to_collect_inner, whose first test is
    /// "if (GC_dont_gc) return FALSE". That chain is followed in memory, every instruction checked byte for byte; if
    /// anything differs (another Mono build) the feature stays off.
    ///
    /// While a battle is on screen the flag is set. A collection runs when you confirm a turn (the game waits for the
    /// server then anyway), when the battle ends, and whenever the heap has grown more than the budget since the last
    /// run (a safety valve: that one is a hitch again, but rare). Boehm still collects by itself if the heap cannot
    /// grow any more, so running out of memory is not a risk the flag adds.
    ///
    /// The galaxy map gets the same treatment: while it is your turn (the game's GameClientState_Turn_Main) the flag
    /// is set, and the collection runs when you end the turn (the game processes the turn then, with the screen
    /// waiting anyway). During turn processing the collector works normally. A late campaign holds ~2.3 GB of live
    /// data, so each run costs ~1.8 s wherever it happens; this only moves it to the end of turn. The ship designer
    /// allocates ~1 MB/s, so a long designer session may still reach the galaxy budget and collect once.
    /// </summary>
    internal static class GcPause
    {
        [DllImport("kernel32", CharSet = CharSet.Ansi, SetLastError = true)]
        private static extern IntPtr GetModuleHandle(string name);

        [DllImport("kernel32", CharSet = CharSet.Ansi, SetLastError = true)]
        private static extern IntPtr GetProcAddress(IntPtr module, string name);

        private static ConfigEntry<bool> enabled, galaxyEnabled;
        private static ConfigEntry<int> budgetMb, galaxyBudgetMb;
        private enum Mode { None, Battle, Galaxy }
        private static Mode mode = Mode.None;
        private static bool playerTurn; // GameClientState_Turn_Main is the client's current state
        private static IntPtr flag = IntPtr.Zero;
        private static bool searched, paused;
        private static long heapAfterRun;

        internal static void Init(ConfigFile config)
        {
            enabled = config.Bind("Performance", "PauseGcInBattle", true,
                "Pause the garbage collector while a battle is on screen and run it when you confirm a turn, when the battle ends, " +
                "or when the heap has grown by GcBudgetMB. Removes the ~2 s freezes during battle playback; uses more memory meanwhile.");
            budgetMb = config.Bind("Performance", "GcBudgetMB", 1536,
                "How much the heap may grow during a battle before a collection runs anyway (a freeze at that moment).");
            galaxyEnabled = config.Bind("Performance", "PauseGcOnGalaxyMap", true,
                "Pause the garbage collector on the galaxy map while it is your turn and run it when you end the turn, " +
                "or when the heap has grown by GalaxyGcBudgetMB. Moves the ~2 s freezes of a late campaign to the end of turn.");
            galaxyBudgetMb = config.Bind("Performance", "GalaxyGcBudgetMB", 1024,
                "How much the heap may grow during your galaxy turn before a collection runs anyway (a freeze at that moment).");
        }

        /// <summary>Every client state change: is it the player's turn (Turn_Main) now?</summary>
        [HarmonyPatch(typeof(GameClientState), nameof(GameClientState.Begin))]
        private static class StateBegin
        {
            private static void Postfix(GameClientState __instance)
            {
                bool now = __instance is GameClientState_Turn_Main;
                if (now != playerTurn) Plugin.Log.LogInfo(Phase0Logging.Stamp() + " GC PAUSE client state " + __instance.GetType().Name);
                playerTurn = now;
            }
        }

        /// <summary>Leaving the game (main menu, load): no turn any more.</summary>
        [HarmonyPatch(typeof(GameClient), "Dispose", new[] { typeof(bool) })]
        private static class ClientGone
        {
            private static void Prefix() { playerTurn = false; }
        }

        private static bool Find()
        {
            if (searched) return flag != IntPtr.Zero;
            searched = true;
            try
            {
                IntPtr mod = GetModuleHandle("mono.dll");
                if (mod == IntPtr.Zero) return Fail("mono.dll not loaded");
                IntPtr p = GetProcAddress(mod, "mono_gc_collect");
                if (p == IntPtr.Zero) return Fail("mono_gc_collect not exported");
                // mono_gc_collect: mov rax,[rip+d32]; inc dword [rax+d8]; jmp GC_gcollect
                if (!Match(p, 0, 0x48, 0x8B, 0x05) || !Match(p, 7, 0xFF, 0x40) || !Match(p, 10, 0xE9)) return Fail("mono_gc_collect layout");
                IntPtr g = Rel(p, 10);
                // GC_gcollect: sub rsp,28h; lea rcx,[rip+d32] (GC_never_stop_func); call GC_try_to_collect
                if (!Match(g, 0, 0x48, 0x83, 0xEC, 0x28, 0x48, 0x8D, 0x0D) || !Match(g, 11, 0xE8)) return Fail("GC_gcollect layout");
                IntPtr t = Rel(g, 11);
                // GC_try_to_collect: ... mov rcx,rbx; call GC_try_to_collect_inner
                int at = -1;
                for (int i = 0; i < 160 && at < 0; i++) if (Match(t, i, 0x48, 0x8B, 0xCB, 0xE8)) at = i + 3;
                if (at < 0) return Fail("GC_try_to_collect layout");
                IntPtr inner = Rel(t, at);
                // GC_try_to_collect_inner: ... xor esi,esi; mov rbx,rcx; cmp [rip+d32],esi (GC_dont_gc); je
                at = -1;
                for (int i = 0; i < 40 && at < 0; i++) if (Match(inner, i, 0x33, 0xF6, 0x48, 0x8B, 0xD9, 0x39, 0x35) && Match(inner, i + 11, 0x74)) at = i + 5;
                if (at < 0) return Fail("GC_try_to_collect_inner layout");
                IntPtr dontGc = new IntPtr(inner.ToInt64() + at + 6 + Marshal.ReadInt32(inner, at + 2));
                int now = Marshal.ReadInt32(dontGc);
                if (now != 0) return Fail("GC_dont_gc is " + now + " already");
                flag = dontGc;
                Plugin.Log.LogInfo("GcPause: Boehm GC_dont_gc found at mono.dll+0x" + (dontGc.ToInt64() - mod.ToInt64()).ToString("X") + "; collections pause during battles (budget " + budgetMb.Value + " MB)");
                return true;
            }
            catch (Exception e) { return Fail(e.Message); }
        }

        private static bool Fail(string why)
        {
            Plugin.Log.LogWarning("GcPause: off, " + why + " (this Mono build is not the one it was made for)");
            return false;
        }

        private static bool Match(IntPtr p, int offset, params byte[] bytes)
        {
            for (int i = 0; i < bytes.Length; i++) if (Marshal.ReadByte(p, offset + i) != bytes[i]) return false;
            return true;
        }

        /// <summary>Target of the rel32 jump / call whose opcode byte sits at p + offset.</summary>
        private static IntPtr Rel(IntPtr p, int offset)
        {
            return new IntPtr(p.ToInt64() + offset + 5 + Marshal.ReadInt32(p, offset + 1));
        }

        /// <summary>Every frame: paused while a battle is on screen or during your galaxy turn; the safety valve.</summary>
        internal static void Frame()
        {
            if (enabled == null) return;
            Mode want = enabled.Value && ClientReplay.Active != null ? Mode.Battle
                      : galaxyEnabled.Value && playerTurn && ClientReplay.Active == null ? Mode.Galaxy
                      : Mode.None;
            if (want == mode)
            {
                if (paused && GC.GetTotalMemory(false) - heapAfterRun > (long)(mode == Mode.Battle ? budgetMb.Value : galaxyBudgetMb.Value) << 20)
                    Collect("heap grew past the budget");
                return;
            }
            Mode was = mode;
            mode = want;
            if (want != Mode.None && !paused)
            {
                if (!Find()) { mode = Mode.None; return; }
                Marshal.WriteInt32(flag, 1);
                paused = true;
                heapAfterRun = GC.GetTotalMemory(false);
                Plugin.Log.LogInfo(Phase0Logging.Stamp() + " GC PAUSE on (" + Name(want) + "), heap " + (heapAfterRun >> 20) + " MB");
                return;
            }
            if (!paused) return;
            // battle over (back to the galaxy turn or not), or the galaxy turn ended: collect now
            Collect(was == Mode.Battle ? "battle over" : "turn ended");
            if (want == Mode.None)
            {
                Marshal.WriteInt32(flag, 0);
                paused = false;
                Plugin.Log.LogInfo(Phase0Logging.Stamp() + " GC PAUSE off");
            }
            else Plugin.Log.LogInfo(Phase0Logging.Stamp() + " GC PAUSE now for the " + Name(want));
        }

        private static string Name(Mode m) { return m == Mode.Battle ? "battle" : "galaxy turn"; }

        /// <summary>The player confirmed a turn: the moment to collect.</summary>
        internal static void OnTurnConfirmed()
        {
            if (paused) Collect("turn confirmed");
        }

        private static void Collect(string why)
        {
            if (flag == IntPtr.Zero) return;
            long before = GC.GetTotalMemory(false);
            var sw = Stopwatch.StartNew();
            Marshal.WriteInt32(flag, 0);
            try { GC.Collect(); }
            finally { if (paused) Marshal.WriteInt32(flag, 1); }
            heapAfterRun = GC.GetTotalMemory(false);
            Plugin.Log.LogInfo(Phase0Logging.Stamp() + " GC PAUSE collected (" + why + ") in " + sw.ElapsedMilliseconds + " ms, heap " + (before >> 20) + " -> " + (heapAfterRun >> 20) + " MB");
        }
    }
}
