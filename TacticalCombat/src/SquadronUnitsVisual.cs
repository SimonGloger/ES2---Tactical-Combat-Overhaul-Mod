using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;

namespace TacticalCombat
{
    /// <summary>
    /// The game draws a squadron as separate unit objects (one per fighter / bomber), created as siblings of the
    /// squadron object and damped toward the game's own motion path. For player squadrons the mod overrides them:
    ///  - docked (in the hangar): hidden and parked on the carrier, so a launch starts there;
    ///  - while the mod flies the squadron (move, recall): placed on the server's pose in a small V.
    /// Applied after the game's unit update and once per frame from SquadronUi.Register (the game does not update
    /// the units in every screen, e.g. deployment).
    /// Every unit is drawn as 6 models (the unit's own and 5 wingman copies, see Multiply).
    /// </summary>
    internal static class SquadronUnitsVisual
    {
        private static readonly AccessTools.FieldRef<GalaxyEncounterModule_SquadronUnit, GalaxyEncounterModule_Squadron> parentRef =
            AccessTools.FieldRefAccess<GalaxyEncounterModule_SquadronUnit, GalaxyEncounterModule_Squadron>("parentSquadron");
        private static readonly AccessTools.FieldRef<GalaxyEncounterModule_Squadron, List<GalaxyEncounterModule_SquadronUnit>> unitsRef =
            AccessTools.FieldRefAccess<GalaxyEncounterModule_Squadron, List<GalaxyEncounterModule_SquadronUnit>>("squadronUnits");
        private static readonly AccessTools.FieldRef<GalaxyEncounterModule_SquadronUnit, Vector3> dampingRef =
            AccessTools.FieldRefAccess<GalaxyEncounterModule_SquadronUnit, Vector3>("positionDampingVelocity");
        private static readonly FastInvokeHandler setPosition =
            MethodInvoker.GetHandler(AccessTools.PropertySetter(typeof(GalaxyEncounterModule_SquadronUnit), "Position"));
        private static readonly FastInvokeHandler setRotation =
            MethodInvoker.GetHandler(AccessTools.PropertySetter(typeof(GalaxyEncounterModule_SquadronUnit), "Rotation"));

        private class Cached { public Renderer[] Renderers; public int Frame; public bool Hidden; }
        private static readonly Dictionary<int, Cached> cache = new Dictionary<int, Cached>();
        private const float Spacing = 3f;

        [HarmonyPatch(typeof(GalaxyEncounterModule_SquadronUnit), nameof(GalaxyEncounterModule_SquadronUnit.UpdateUnit))]
        private static class AfterUnitUpdate
        {
            private static void Postfix(GalaxyEncounterModule_SquadronUnit __instance)
            {
                if (!TurnGate.Enabled) return;
                try
                {
                    Multiply(__instance);
                    var parent = parentRef(__instance);
                    if (parent != null) Apply(parent, __instance, -1);
                }
                catch { }
            }
        }

        /// <summary>Every unit of every player squadron (called once per frame).</summary>
        internal static void ApplyAll(IEnumerable<KeyValuePair<GalaxyEncounterShip, GalaxyEncounterModule_Squadron>> squadrons)
        {
            if (!TurnGate.Enabled) return;
            foreach (var kv in squadrons)
            {
                var units = kv.Value != null ? unitsRef(kv.Value) : null;
                if (units == null) continue;
                for (int i = 0; i < units.Count; i++)
                    if (units[i] != null)
                    {
                        try { Multiply(units[i]); } catch { } // the game does not run UpdateUnit in every screen or state
                        Apply(kv.Value, units[i], i);
                    }
            }
        }

        private static void Apply(GalaxyEncounterModule_Squadron sq, GalaxyEncounterModule_SquadronUnit unit, int index)
        {
            ulong guid = sq.EncounterEntityGUID;
            if (!SquadronControl.Controlled.Contains(guid) || ClientReplay.Active == null) return;
            double now = ClientReplay.Active.CurrentTime;
            bool docked = SquadronControl.IsDockedAt(guid, now);
            Vector3 p; Quaternion r;
            if (docked)
            {
                var carrier = WeaponPlanning.ShipByGuid(sq.EncounterModule != null ? (ulong)sq.EncounterModule.ShipEncounterGUID : 0);
                if (carrier == null) { SetHidden(unit, true); return; }
                p = carrier.Position;
                r = carrier.Rotation;
            }
            else if (!SquadronControl.TryOwnPose(guid, now, out p, out r))
            {
                SetHidden(unit, false); // the game's own missions: the game's own motion
                return;
            }
            if (index < 0)
            {
                var units = unitsRef(sq);
                index = units != null ? units.IndexOf(unit) : 0;
            }
            // a small V behind the leader
            int k = (index + 1) / 2;
            float side = index % 2 == 1 ? -1f : 1f;
            Vector3 offset = r * new Vector3(index == 0 ? 0f : side * k * Spacing, 0f, -k * Spacing);
            Vector3 pos = p + (docked ? Vector3.zero : offset);
            setPosition(unit, pos);
            setRotation(unit, r);
            dampingRef(unit) = Vector3.zero;
            unit.transform.position = pos;
            unit.transform.rotation = r;
            SetHidden(unit, docked);
        }

        private static void SetHidden(GalaxyEncounterModule_SquadronUnit unit, bool hide)
        {
            int id = unit.GetInstanceID();
            Cached c;
            if (!cache.TryGetValue(id, out c)) cache[id] = c = new Cached();
            // the game can create or re-enable renderers: refresh the list now and then, and re-apply while hidden
            if (c.Renderers == null || Time.frameCount - c.Frame > 60)
            {
                c.Renderers = unit.GetComponentsInChildren<Renderer>(true);
                c.Frame = Time.frameCount;
            }
            if (!hide && !c.Hidden) return;
            foreach (var rd in c.Renderers) if (rd != null && rd.enabled == hide) rd.enabled = !hide;
            c.Hidden = hide;
        }

        // ---- every squadron unit drawn as 4 models (visual only): 3 wingman copies of its model as child objects,
        //      in a small diamond behind it, so they move, hide and disappear with the unit

        internal const int ModelsPerUnit = 6;
        private static readonly HashSet<int> multiplied = new HashSet<int>();
        // after copying: the model meshes counted then, and how many more checks for a model that loads later
        private class Recheck { public int Meshes, Left, NextFrame; }
        private static readonly Dictionary<int, Recheck> rechecks = new Dictionary<int, Recheck>();
        private static readonly Dictionary<int, int> tries = new Dictionary<int, int>();
        private const string WingmanName = "TacticalWingman";

        private static void Multiply(GalaxyEncounterModule_SquadronUnit unit)
        {
            int id = unit.GetInstanceID();
            var root = unit.gameObject;
            if (multiplied.Contains(id))
            {
                // the hull model of some squadrons (bombers, repair bots) loads after an engine / effect mesh: when more
                // meshes show up later, the wingmen are made again from the full model
                Recheck rc;
                if (!rechecks.TryGetValue(id, out rc) || rc.Left <= 0 || Time.frameCount < rc.NextFrame) return;
                rc.Left--;
                rc.NextFrame = Time.frameCount + 15;
                if (ModelMeshes(root).Count <= rc.Meshes) return;
                foreach (Transform child in root.transform)
                    if (child.name.StartsWith(WingmanName)) Object.Destroy(child.gameObject);
                multiplied.Remove(id);
                rechecks.Remove(id);
                Plugin.Log.LogInfo("SquadronUnitsVisual: unit '" + root.name + "' model grew from " + rc.Meshes + " mesh(es): wingmen made again");
            }
            // only the model's meshes count: trails and effects exist before the model is loaded, and copying then
            // copies nothing visible
            var renderers = ModelMeshes(root);
            if (renderers.Count == 0)
            {
                int n;
                tries.TryGetValue(id, out n);
                if (n > 1200) { multiplied.Add(id); Plugin.Log.LogWarning("SquadronUnitsVisual: unit '" + root.name + "' has no model to copy, no wingmen"); }
                tries[id] = n + 1;
                return;
            }
            multiplied.Add(id);
            tries.Remove(id);
            Bounds b = renderers[0].bounds;
            foreach (var rd in renderers) b.Encapsulate(rd.bounds);
            float size = Mathf.Max(0.5f, Mathf.Max(b.size.x, b.size.z));
            float scale = Mathf.Max(1e-4f, root.transform.lossyScale.x);
            // diamond behind the unit, plus one above and one below it at the side wingmen's distance (1.41)
            Vector3[] offsets = { new Vector3(-1f, 0f, -1f), new Vector3(1f, 0f, -1f), new Vector3(0f, 0.15f, -2f), new Vector3(0f, 1f, -1f), new Vector3(0f, -1f, -1f) };
            int made = 0;
            for (int i = 0; i < ModelsPerUnit - 1; i++)
            {
                var wing = new GameObject(WingmanName + i);
                wing.transform.SetParent(root.transform, false);
                wing.transform.localPosition = offsets[i] * size * 0.9f / scale;
                wing.transform.localRotation = Quaternion.identity;
                // the model: the unit's own mesh (if it sits on the unit itself) and copies of its child objects
                var mf = root.GetComponent<MeshFilter>();
                var mr = root.GetComponent<MeshRenderer>();
                var smr = root.GetComponent<SkinnedMeshRenderer>();
                if (mf != null && mr != null)
                {
                    wing.AddComponent<MeshFilter>().sharedMesh = mf.sharedMesh;
                    wing.AddComponent<MeshRenderer>().sharedMaterials = mr.sharedMaterials;
                }
                else if (smr != null && smr.sharedMesh != null)
                {
                    wing.AddComponent<MeshFilter>().sharedMesh = smr.sharedMesh;
                    wing.AddComponent<MeshRenderer>().sharedMaterials = smr.sharedMaterials;
                }
                foreach (Transform child in root.transform)
                {
                    if (child.name.StartsWith(WingmanName)) continue;
                    if (child.GetComponentsInChildren<MeshRenderer>(true).Length == 0 && child.GetComponentsInChildren<SkinnedMeshRenderer>(true).Length == 0) continue;
                    var copy = Object.Instantiate(child.gameObject);
                    copy.transform.SetParent(wing.transform, false);
                    copy.transform.localPosition = child.localPosition;
                    copy.transform.localRotation = child.localRotation;
                    copy.transform.localScale = child.localScale;
                    foreach (var mb in copy.GetComponentsInChildren<MonoBehaviour>(true)) Object.Destroy(mb);
                    foreach (var col in copy.GetComponentsInChildren<Collider>(true)) Object.Destroy(col);
                    // a copy made while the unit was hidden (docked) would stay hidden: the hide / show pass sets it
                    foreach (var rd in copy.GetComponentsInChildren<Renderer>(true)) rd.enabled = true;
                }
                made++;
            }
            cache.Remove(id); // the hide / show list picks the copies up
            rechecks[id] = new Recheck { Meshes = renderers.Count, Left = 80, NextFrame = Time.frameCount + 15 }; // about 20 s
            if (loggedUnits++ < 12) Plugin.Log.LogInfo("SquadronUnitsVisual: unit '" + root.name + "' drawn as " + (made + 1) + " models (model size " + size.ToString("0.0") + ", " + renderers.Count + " mesh(es))");
        }

        private static int loggedUnits;

        private static List<Renderer> ModelMeshes(GameObject root)
        {
            var list = new List<Renderer>();
            foreach (var rd in root.GetComponentsInChildren<Renderer>(true))
            {
                if (!(rd is MeshRenderer || rd is SkinnedMeshRenderer)) continue;
                bool wingman = false;
                for (var t = rd.transform; t != null && t != root.transform; t = t.parent)
                    if (t.name.StartsWith(WingmanName)) { wingman = true; break; }
                if (!wingman) list.Add(rd);
            }
            return list;
        }

        internal static void Clear() { cache.Clear(); multiplied.Clear(); tries.Clear(); rechecks.Clear(); }
    }
}
