using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;

namespace TacticalCombat
{
    /// <summary>
    /// Decides per mouse press whether the planner or the battle cameras get it, and hides planner-owned
    /// presses from the camera controllers (free camera rotates on right-drag and retargets on left-click).
    ///  - Left press is the planner's when it lands on one of your ships.
    ///  - Right press is the planner's while a ship is selected.
    /// A press keeps its owner until the button is released, so the camera never sees half a drag.
    /// </summary>
    internal static class MouseGate
    {
        private static int polledFrame = -1;
        private static readonly bool[] owned = new bool[2];

        internal static void Poll()
        {
            int frame = UnityEngine.Time.frameCount;
            if (frame == polledFrame) return;
            polledFrame = frame;
            for (int b = 0; b < 2; b++)
            {
                if (UnityEngine.Input.GetMouseButtonDown(b))
                    owned[b] = WantsPress(b);
                else if (!UnityEngine.Input.GetMouseButton(b) && !UnityEngine.Input.GetMouseButtonUp(b))
                    owned[b] = false;
            }
        }

        private static bool WantsPress(int button)
        {
            if (CoveredByGameGui()) return false;
            if (!Planning.IsActive)
                return ClientReplay.Active != null && (WeaponPlanning.MouseOverPanel() || button == 0 &&
                       Planning.PickAnyShip(UnityEngine.Input.mousePosition) != null); // replay: selection only
            if (WeaponPlanning.MouseOverPanel()) return true; // clicks on the weapon list never reach the camera
            if (Deployment.Active) return Deployment.WantsPress(button);
            if (button == 1 && SquadronUi.Selected != null) return true;
            if (button == 0)
                return SquadronUi.PickOwn(UnityEngine.Input.mousePosition) != null ||
                       Planning.PickOwnShip(UnityEngine.Input.mousePosition) != null ||
                       WeaponPlanning.PickEnemyShip(UnityEngine.Input.mousePosition) != null;
            return false; // ships are moved with the heading box, the right mouse button stays with the camera
        }

        /// <summary>
        /// True when the mouse is over real game GUI. The floating battle cards that sit on every ship count as
        /// GUI for the game, but clicking a ship means clicking its card, so cards are ignored here.
        /// </summary>
        internal static bool CoveredByGameGui()
        {
            if (!AgeManager.IsMouseCovered) return false;
            AgeTransform over = AgeManager.Instance != null ? AgeManager.Instance.OverrolledTransform : null;
            if (over == null) return false; // covered but nothing interactive under the mouse: assume a card
            var go = over.gameObject;
            if (go.GetComponentInParent<BattleEntityCard>() != null ||
                go.GetComponentInParent<BattleEntityCardStack>() != null ||
                go.GetComponentInParent<BattleEntityCardExtended>() != null)
                return false;
            return true;
        }

        internal static bool Owns(int button)
        {
            Poll();
            return button >= 0 && button < 2 && owned[button];
        }

        // ---- replacements for UnityEngine.Input calls inside camera controllers

        public static bool GetMouseButtonDown(int button) { return UnityEngine.Input.GetMouseButtonDown(button) && !Owns(button); }
        public static bool GetMouseButtonUp(int button) { return UnityEngine.Input.GetMouseButtonUp(button) && !Owns(button); }
        public static bool GetMouseButton(int button) { return UnityEngine.Input.GetMouseButton(button) && !Owns(button); }

        // the wheel over one of the mod's boxes scrolls the box, not the camera
        private static bool WheelOnPanel(string axis) { return axis == "Mouse ScrollWheel" && WeaponPlanning.MouseOverPanel(); }
        public static float GetAxis(string axis) { return WheelOnPanel(axis) ? 0f : UnityEngine.Input.GetAxis(axis); }
        public static float GetAxisRaw(string axis) { return WheelOnPanel(axis) ? 0f : UnityEngine.Input.GetAxisRaw(axis); }

        [HarmonyPatch]
        private static class CameraInputPatch
        {
            private static IEnumerable<MethodBase> TargetMethods()
            {
                var types = new[]
                {
                    typeof(EncounterCameraFPSController_FreeCamera),
                    typeof(EncounterCameraFPSController),
                    typeof(EncounterCameraFlyController),
                };
                var names = new HashSet<string>();
                foreach (var t in types)
                {
                    foreach (var m in t.GetMethods(BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public |
                                                   BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
                    {
                        if (m.IsAbstract || m.GetMethodBody() == null) continue;
                        if (!CallsMouse(m)) continue;
                        names.Add(t.Name + "." + m.Name);
                        yield return m;
                    }
                }
                Plugin.Log.LogInfo("MouseGate: camera methods gated: " + string.Join(", ", new List<string>(names).ToArray()));
            }

            private static bool CallsMouse(MethodBase m)
            {
                try
                {
                    foreach (var ins in PatchProcessor.ReadMethodBody(m))
                    {
                        var mi = ins.Value as MethodInfo;
                        if (mi != null && mi.DeclaringType == typeof(UnityEngine.Input) && (mi.Name.StartsWith("GetMouseButton") || mi.Name.StartsWith("GetAxis")))
                            return true;
                    }
                }
                catch { }
                return false;
            }

            private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
            {
                foreach (var ins in instructions)
                {
                    var mi = ins.operand as MethodInfo;
                    if (ins.opcode == OpCodes.Call && mi != null && mi.DeclaringType == typeof(UnityEngine.Input))
                    {
                        if (mi.Name == "GetMouseButtonDown") ins.operand = AccessTools.Method(typeof(MouseGate), nameof(GetMouseButtonDown));
                        else if (mi.Name == "GetMouseButtonUp") ins.operand = AccessTools.Method(typeof(MouseGate), nameof(GetMouseButtonUp));
                        else if (mi.Name == "GetMouseButton") ins.operand = AccessTools.Method(typeof(MouseGate), nameof(GetMouseButton));
                        else if (mi.Name == "GetAxis") ins.operand = AccessTools.Method(typeof(MouseGate), nameof(GetAxis));
                        else if (mi.Name == "GetAxisRaw") ins.operand = AccessTools.Method(typeof(MouseGate), nameof(GetAxisRaw));
                    }
                    yield return ins;
                }
            }
        }
    }
}
