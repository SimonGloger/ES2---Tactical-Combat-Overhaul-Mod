using System.Collections.Generic;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace TacticalCombat
{
    /// <summary>
    /// Phase C, battle visuals: every gun model at half size, and the copy slot's gun next to its original.
    ///  - Copies that would share their original's mount use a mount named "&lt;mount&gt;#B" (see HullRulesXml). The ship
    ///    model has no such mount, so when the battle asks for it the mod clones the original mount object.
    ///  - Once the 3D battle runs, every gun mount with a gun model is scaled to 0.5; each original / copy pair is
    ///    moved apart along the ship's length so both fit where one gun used to be.
    /// (Beam copies use the port-side mounts, so they need no clone.) Designer and galaxy-map models are not changed.
    /// </summary>
    internal static class GunVisuals
    {
        private static ConfigEntry<float> gunScale, pairSpacing;
        private static readonly HashSet<int> done = new HashSet<int>();
        private static readonly FastInvokeHandler setAvailableTurrets =
            MethodInvoker.GetHandler(AccessTools.PropertySetter(typeof(GalaxyEncounterShip), nameof(GalaxyEncounterShip.AvailableTurrets)));
        private static readonly AccessTools.FieldRef<GalaxyEncounter, List<GalaxyEncounterShip>> shipsRef =
            AccessTools.FieldRefAccess<GalaxyEncounter, List<GalaxyEncounterShip>>("ships");

        internal static void Init(ConfigFile config)
        {
            gunScale = config.Bind("ShipDesign", "GunModelScale", 0.5f, "Size of gun models in battle.");
            pairSpacing = config.Bind("ShipDesign", "GunPairSpacing", 0.6f,
                "Distance between an original gun and its copy, as a share of the full-size gun's length.");
        }

        internal static void Clear() { done.Clear(); }

        internal static float Scale { get { return Mathf.Clamp(gunScale.Value, 0.1f, 1f); } }
        internal static float PairSpacing { get { return Mathf.Clamp(pairSpacing.Value, 0f, 2f); } }

        // ---- the ship asks for "mount#B": clone "mount"

        [HarmonyPatch(typeof(GalaxyEncounterShip), nameof(GalaxyEncounterShip.GetTurretByName))]
        private static class CloneMount
        {
            private static void Postfix(GalaxyEncounterShip __instance, string turretName, ref GalaxyModuleTurret __result)
            {
                if (__result != null || string.IsNullOrEmpty(turretName) || !turretName.EndsWith(HullRulesXml.MountSuffix)) return;
                try
                {
                    string baseName = turretName.Substring(0, turretName.Length - HullRulesXml.MountSuffix.Length);
                    GalaxyModuleTurret original = null;
                    foreach (var t in __instance.AvailableTurrets) if (t != null && t.Name == baseName) { original = t; break; }
                    if (original == null) return;
                    var parent = original.transform.parent;
                    var go = Object.Instantiate(original.gameObject);
                    go.name = turretName;
                    go.transform.SetParent(parent, false);
                    go.transform.localPosition = original.transform.localPosition;
                    go.transform.localRotation = original.transform.localRotation;
                    go.transform.localScale = original.transform.localScale;
                    // the clone may have copied the original's gun model: remove it, the copy module instantiates its own
                    if (original.InstanciedTurret != null)
                    {
                        string modelName = original.InstanciedTurret.name;
                        for (int i = go.transform.childCount - 1; i >= 0; i--)
                            if (go.transform.GetChild(i).name == modelName) Object.Destroy(go.transform.GetChild(i).gameObject);
                    }
                    var clone = go.GetComponent<GalaxyModuleTurret>();
                    if (clone == null) { Object.Destroy(go); return; }
                    clone.InstanciedTurret = null;
                    var list = new List<GalaxyModuleTurret>(__instance.AvailableTurrets) { clone };
                    setAvailableTurrets(__instance, new object[] { list.ToArray() });
                    __result = clone;
                }
                catch (System.Exception e)
                {
                    Plugin.Log.LogWarning("GunVisuals: cloning mount " + turretName + " failed: " + e.Message);
                }
            }
        }

        // ---- once the battle runs: half size, pairs side by side

        internal static void Update()
        {
            var ge = ClientReplay.Active;
            if (ge == null || ge.State != GalaxyEncounter.GalaxyEncounterState.Running || Time.frameCount % 30 != 0) return;
            var ships = shipsRef(ge);
            if (ships == null) return;
            foreach (var s in ships)
            {
                if (s == null || s.AvailableTurrets == null || !done.Add(s.GetInstanceID())) continue;
                try { Layout(s); }
                catch (System.Exception e) { Plugin.Log.LogWarning("GunVisuals: layout failed on ship " + s.name + ": " + e.Message); }
            }
        }

        private static void Layout(GalaxyEncounterShip s)
        {
            float scale = Mathf.Clamp(gunScale.Value, 0.1f, 1f);
            var byName = new Dictionary<string, GalaxyModuleTurret>();
            foreach (var t in s.AvailableTurrets) if (t != null) byName[t.Name] = t;
            Vector3 fwd = s.transform.forward;
            int pairs = 0, scaled = 0;
            foreach (var t in s.AvailableTurrets)
            {
                if (t == null || t.Name.EndsWith(HullRulesXml.MountSuffix)) continue;
                GalaxyModuleTurret copy;
                bool hasCopy = byName.TryGetValue(t.Name + HullRulesXml.MountSuffix, out copy) && copy.InstanciedTurret != null;
                if (t.InstanciedTurret == null && !hasCopy) continue;
                if (hasCopy)
                {
                    // measure the full-size gun before scaling: its length along the ship
                    float len = Length(t.InstanciedTurret != null ? t.InstanciedTurret : copy.InstanciedTurret, fwd);
                    Vector3 local = t.transform.parent != null
                        ? t.transform.parent.InverseTransformVector(fwd * len * Mathf.Clamp(pairSpacing.Value, 0f, 2f) * 0.5f)
                        : fwd * len * 0.3f;
                    Vector3 basePos = t.transform.localPosition;
                    t.transform.localPosition = basePos + local;
                    copy.transform.localPosition = basePos - local;
                    copy.transform.localScale = t.transform.localScale * scale;
                    pairs++;
                }
                t.transform.localScale *= scale;
                scaled++;
            }
            if (scaled > 0) Plugin.Log.LogInfo("GunVisuals: ship " + s.name + ": " + scaled + " gun mount(s) scaled, " + pairs + " pair(s) placed");
        }

        internal static float Length(GameObject model, Vector3 axis)
        {
            if (model == null) return 2f;
            bool any = false;
            Bounds b = new Bounds(model.transform.position, Vector3.zero);
            foreach (var r in model.GetComponentsInChildren<Renderer>())
            {
                if (!any) { b = r.bounds; any = true; } else b.Encapsulate(r.bounds);
            }
            if (!any) return 2f;
            Vector3 size = b.size;
            return Mathf.Max(0.5f, Mathf.Abs(axis.x) * size.x + Mathf.Abs(axis.y) * size.y + Mathf.Abs(axis.z) * size.z);
        }
    }
}
