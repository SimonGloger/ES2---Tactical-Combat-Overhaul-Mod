using System.Collections;
using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;

namespace TacticalCombat
{
    /// <summary>
    /// Ship designer 3D view:
    ///  - gun models at half size (as in battle), each original / copy pair side by side along the ship;
    ///  - copies whose mount is "&lt;mount&gt;#B" get a cloned mount on the model (the model has none);
    ///  - slot buttons of side copies moved to the other side (E -> W ...) are mirrored across the ship, because
    ///    the hulls have no port-side button anchors.
    /// </summary>
    internal static class DesignerGuns
    {
        private static readonly System.Reflection.FieldInfo rendererField = AccessTools.Field(typeof(ShipDesignBasePanel), "shipDesignRendererService");
        private static readonly AccessTools.FieldRef<ShipDesignBasePanel, int> viewIndexRef = AccessTools.FieldRefAccess<ShipDesignBasePanel, int>("currentViewIndex");
        private static readonly System.Reflection.FieldInfo viewsField = AccessTools.Field(typeof(ShipDesignRenderer), "shipDesignViews");
        private static readonly System.Reflection.FieldInfo contentField = AccessTools.Field(typeof(ShipDesignRenderer.ShipDesignView), "content");
        private static readonly System.Reflection.PropertyInfo cameraProp = AccessTools.Property(typeof(ShipDesignRenderer), "MainCamera");

        private static readonly HashSet<int> scaledModels = new HashSet<int>();
        private static readonly Dictionary<int, Vector3> basePos = new Dictionary<int, Vector3>();
        private static readonly Dictionary<int, int> pairModels = new Dictionary<int, int>(); // mount -> model id it was laid out for
        private static bool warned;

        // ------------------------------------------------------------------ the camera a little to the right

        // The designer's view: the camera moved right by a share of its distance to the ship, so the ship sits a bit
        // further left and its bow stays clear of the Ship Sector Defences box (the game puts the camera back on its
        // anchor every frame, so the shift is applied right after).
        private const float CameraShift = 0.07f;
        private static readonly AccessTools.FieldRef<ShipDesignRenderer, Transform> pivotRef =
            AccessTools.FieldRefAccess<ShipDesignRenderer, Transform>("cameraRotationPivot");

        private static readonly System.Func<ShipDesignRenderer, Camera> mainCamera = (System.Func<ShipDesignRenderer, Camera>)
            System.Delegate.CreateDelegate(typeof(System.Func<ShipDesignRenderer, Camera>), AccessTools.PropertyGetter(typeof(ShipDesignRenderer), "MainCamera"));

        [HarmonyPatch(typeof(ShipDesignRenderer), "UpdateMainCameraPos")]
        private static class CameraRight
        {
            private static void Postfix(ShipDesignRenderer __instance)
            {
                if (!HullRules.Enabled) return;
                try
                {
                    var cam = mainCamera(__instance);
                    var pivot = pivotRef(__instance);
                    if (cam == null || pivot == null) return;
                    float d = Vector3.Distance(cam.transform.position, pivot.position);
                    cam.transform.position += cam.transform.right * d * CameraShift;
                }
                catch { }
            }
        }

        // ------------------------------------------------------------------ cloned "#B" mounts

        [HarmonyPatch(typeof(ShipDesignRenderer.ShipDesignView), "InstanciateWeapons")]
        private static class CloneMounts
        {
            private static void Prefix(GameObject ___content)
            {
                if (!HullRules.Enabled || ___content == null) return;
                try
                {
                    var have = new HashSet<string>();
                    var turrets = ___content.GetComponentsInChildren<GalaxyModuleTurret>(true);
                    foreach (var t in turrets) have.Add(t.Name);
                    int n = 0;
                    foreach (var t in turrets)
                    {
                        if (t.Name.EndsWith(HullRulesXml.MountSuffix) || have.Contains(t.Name + HullRulesXml.MountSuffix)) continue;
                        var go = Object.Instantiate(t.gameObject);
                        go.name = t.Name + HullRulesXml.MountSuffix;
                        go.transform.SetParent(t.transform.parent, false);
                        go.transform.localPosition = t.transform.localPosition;
                        go.transform.localRotation = t.transform.localRotation;
                        go.transform.localScale = t.transform.localScale;
                        var clone = go.GetComponent<GalaxyModuleTurret>();
                        if (t.InstanciedTurret != null)
                        {
                            string model = t.InstanciedTurret.name;
                            for (int i = go.transform.childCount - 1; i >= 0; i--)
                                if (go.transform.GetChild(i).name == model) Object.Destroy(go.transform.GetChild(i).gameObject);
                        }
                        if (clone != null) clone.InstanciedTurret = null;
                        have.Add(go.name);
                        n++;
                    }
                    if (n > 0) Plugin.Log.LogInfo("DesignerGuns: cloned " + n + " gun mount(s) for copy slots");
                }
                catch (System.Exception e)
                {
                    if (!warned) Plugin.Log.LogWarning("DesignerGuns: cloning mounts failed: " + e.Message);
                    warned = true;
                }
            }
        }

        // ------------------------------------------------------------------ per frame: half-size guns, pairs apart

        private static ShipDesignRenderer Renderer(ShipDesignBasePanel panel)
        {
            var weak = rendererField.GetValue(panel);
            return weak == null ? null : weak.GetType().GetProperty("Target").GetValue(weak, null) as ShipDesignRenderer;
        }

        private static GameObject Content(ShipDesignRenderer r, int viewIndex, out ShipDesignRenderer.ShipDesignView view)
        {
            view = null;
            var views = viewsField.GetValue(r) as IList;
            if (views == null || viewIndex < 0 || viewIndex >= views.Count) return null;
            view = views[viewIndex] as ShipDesignRenderer.ShipDesignView;
            return view == null ? null : contentField.GetValue(view) as GameObject;
        }

        internal static void Update(ShipDesignBasePanel panel)
        {
            if (panel == null || Time.frameCount % 10 != 0) return;
            try
            {
                var r = Renderer(panel);
                if (r == null) return;
                ShipDesignRenderer.ShipDesignView view;
                var content = Content(r, viewIndexRef(panel), out view);
                if (content == null) return;
                Layout(content);
            }
            catch (System.Exception e)
            {
                if (!warned) Plugin.Log.LogWarning("DesignerGuns: layout failed: " + e.Message);
                warned = true;
            }
        }

        private static readonly List<GalaxyModuleTurret> turretBuffer = new List<GalaxyModuleTurret>();
        private static readonly Dictionary<string, GalaxyModuleTurret> byNameBuffer = new Dictionary<string, GalaxyModuleTurret>();
        private static readonly Dictionary<string, string> copyNames = new Dictionary<string, string>();
        private static int lastContent;

        private static void Layout(GameObject content)
        {
            // another ship shown: the remembered mount positions belong to turrets that are gone
            if (content.GetInstanceID() != lastContent) { lastContent = content.GetInstanceID(); basePos.Clear(); pairModels.Clear(); }
            float scale = GunVisuals.Scale;
            // reused buffers: this runs every 10 frames while the designer is open
            var turrets = turretBuffer;
            content.GetComponentsInChildren<GalaxyModuleTurret>(true, turrets);
            var byName = byNameBuffer;
            byName.Clear();
            foreach (var t in turrets) byName[t.Name] = t;
            Vector3 fwd = content.transform.forward;
            foreach (var t in turrets)
            {
                // the gun model itself is scaled (the designer swaps models as modules change)
                var model = t.InstanciedTurret;
                if (model != null && scaledModels.Add(model.GetInstanceID())) model.transform.localScale *= scale;
                if (t.Name.EndsWith(HullRulesXml.MountSuffix)) continue;
                GalaxyModuleTurret copy;
                string copyName;
                if (!copyNames.TryGetValue(t.Name, out copyName)) copyNames[t.Name] = copyName = t.Name + HullRulesXml.MountSuffix;
                if (!byName.TryGetValue(copyName, out copy)) continue;
                int id = t.GetInstanceID(), cid = copy.GetInstanceID();
                if (!basePos.ContainsKey(id)) basePos[id] = t.transform.localPosition;
                if (!basePos.ContainsKey(cid)) basePos[cid] = copy.transform.localPosition;
                bool both = model != null && model.activeInHierarchy && copy.InstanciedTurret != null && copy.InstanciedTurret.activeInHierarchy;
                int key = both ? model.GetInstanceID() ^ (copy.InstanciedTurret.GetInstanceID() * 31) : 0;
                int done;
                if (pairModels.TryGetValue(id, out done) && done == key) continue;
                pairModels[id] = key;
                if (!both)
                {
                    // one gun alone: back on the mount's own spot
                    t.transform.localPosition = basePos[id];
                    copy.transform.localPosition = basePos[cid];
                    continue;
                }
                float len = GunVisuals.Length(model, fwd) / Mathf.Max(0.1f, scale); // full-size length
                Vector3 off = fwd * len * GunVisuals.PairSpacing * 0.5f;
                Vector3 local = t.transform.parent != null ? t.transform.parent.InverseTransformVector(off) : off;
                t.transform.localPosition = basePos[id] + local;
                copy.transform.localPosition = basePos[cid] - local;
            }
        }

        // ------------------------------------------------------------------ mirrored slot buttons

        private static bool WestSection(string s) { return s == "SectionW" || s == "SectionNW" || s == "SectionSW"; }
        private static bool EastSection(string s) { return s == "SectionE" || s == "SectionNE" || s == "SectionSE"; }

        /// <summary>
        /// For a side copy that sits in the other side's section but uses this side's button anchor: the anchor
        /// mirrored across the ship's centre line, in the designer's slot-button coordinates.
        /// </summary>
        internal static bool MirroredButton(ShipDesignBasePanel panel, Slot slot, out Vector2 pos)
        {
            pos = Vector2.zero;
            if (slot == null || slot.Definition == null || slot.SectionDefinition == null) return false;
            string name = slot.Definition.Name.ToString(), section = slot.SectionDefinition.Name.ToString();
            if (!name.EndsWith(HullRulesXml.CopySuffix) || !(WestSection(section) || EastSection(section))) return false;
            try
            {
                var r = Renderer(panel);
                if (r == null) return false;
                ShipDesignRenderer.ShipDesignView view;
                var content = Content(r, viewIndexRef(panel), out view);
                if (content == null || view == null) return false;
                var dummy = view.GetSlotDummy(slot.Definition.UISlotName);
                var cam = cameraProp != null ? cameraProp.GetValue(r, null) as Camera : null;
                if (dummy == null || cam == null) return false;
                Vector3 local = content.transform.InverseTransformPoint(dummy.transform.position);
                // the anchor already on the slot's own side: nothing to mirror
                bool west = WestSection(section);
                if ((west && local.x < 0f) || (!west && local.x > 0f)) return false;
                local.x = -local.x;
                Vector3 vp = cam.WorldToViewportPoint(content.transform.TransformPoint(local));
                pos = new Vector2(vp.x * view.Width, (1f - vp.y) * view.Height);
                return true;
            }
            catch { return false; }
        }
    }
}
