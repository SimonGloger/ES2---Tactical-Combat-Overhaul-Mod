using HarmonyLib;
using UnityEngine;

namespace TacticalCombat
{
    /// <summary>
    /// Two extra tabs in the ship designer's (and Ship Log's) module menu: Escort and Pack, holding the escort modules
    /// and the Pack Lead modules (which no longer show under Support). They are copies of the game's own Support tab
    /// (same icon, own tooltip) added at the end of its radio group, so the group numbers them 5 and 6 and hands those
    /// to the panel's own filter. Shown while the design is a small hull (the only one that can carry them); in the Ship
    /// Log, where the menu is narrower, all tabs are drawn a little smaller and the new ones closer together.
    /// </summary>
    internal static class DesignerTabs
    {
        internal const ShipDesignEditionPanel.ModuleCategoryFilter EscortFilter = (ShipDesignEditionPanel.ModuleCategoryFilter)5;
        internal const ShipDesignEditionPanel.ModuleCategoryFilter PackFilter = (ShipDesignEditionPanel.ModuleCategoryFilter)6;
        private const string EscortName = "TacticalTabEscort", PackName = "TacticalTabPack";
        private const float LogScale = 0.8f;

        private static readonly System.Reflection.MethodInfo SwitchCb = AccessTools.Method(typeof(ShipDesignEditionPanel), "OnModuleCategorySwitchCb");

        internal static bool IsEscortModule(string name)
        {
            return name.StartsWith(EscortXml.Prefix) && !name.StartsWith(EscortXml.SummaryPrefix) && !IsPackModule(name);
        }

        internal static bool IsPackModule(string name)
        {
            return name.StartsWith(EscortXml.Prefix) && name.Contains(EscortXml.PackTarget + "T");
        }

        private static bool SmallHull(ShipDesignEditionPanel p)
        {
            try
            {
                var d = p.GuiShipDesign != null ? p.GuiShipDesign.ShipDesign : null;
                return d != null && d.Hull != null && d.Hull.Size.ToString() == "ShipSizeSmall";
            }
            catch { return false; }
        }

        // ------------------------------------------------------------------ the two tabs

        [HarmonyPatch(typeof(ShipDesignEditionPanel), nameof(ShipDesignEditionPanel.Load))]
        private static class AddTabs
        {
            private static void Postfix(ShipDesignEditionPanel __instance)
            {
                if (!HullRules.Enabled) return;
                try
                {
                    var group = __instance.ModuleCategoriesGroup;
                    if (group == null || group.TogglesTable == null) return;
                    var table = group.TogglesTable.transform;
                    if (table.Find(EscortName) != null) return;
                    var toggles = group.TogglesTable.GetComponentsInChildren<AgeControlToggle>(true);
                    if (toggles.Length < 5) { Plugin.Log.LogWarning("DesignerTabs: " + toggles.Length + " module tabs, expected 5"); return; }
                    var support = toggles[3].gameObject;
                    Clone(support, table, EscortName, "Escort modules (small hulls)");
                    Clone(support, table, PackName, "Pack Lead modules (small hulls)");
                    group.Load(); // takes the new toggles in (they come last: 5 and 6)
                    group.CurrentSelection = (int)__instance.CurrentModuleCategoryFilter;
                    Plugin.Log.LogInfo("DesignerTabs: Escort and Pack tabs added (" + group.TogglesTable.GetComponentsInChildren<AgeControlToggle>(true).Length + " tabs)");
                }
                catch (System.Exception e) { Plugin.Log.LogWarning("DesignerTabs: tabs not added: " + e.Message); }
            }
        }

        private static void Clone(GameObject source, Transform parent, string name, string tooltip)
        {
            var go = Object.Instantiate(source);
            go.name = name;
            go.transform.SetParent(parent, false);
            go.transform.SetAsLastSibling();
            foreach (var t in go.GetComponentsInChildren<AgeTooltip>(true)) t.Content = tooltip;
        }

        /// <summary>Every frame while the designer is shown: visibility, position and size of the tabs.</summary>
        internal static void Update(ShipDesignEditionPanel p)
        {
            if (p == null || p.ModuleCategoriesGroup == null || p.ModuleCategoriesGroup.TogglesTable == null) return;
            var table = p.ModuleCategoriesGroup.TogglesTable;
            var escort = table.transform.Find(EscortName);
            var pack = table.transform.Find(PackName);
            if (escort == null || pack == null) return;
            if (togglesFor != table) { togglesFor = table; toggleCache = table.GetComponentsInChildren<AgeControlToggle>(true); }
            var toggles = toggleCache;
            if (toggles == null || toggles.Length < 7) return;
            bool small = SmallHull(p);
            var et = escort.GetComponent<AgeTransform>();
            var pt = pack.GetComponent<AgeTransform>();
            if (et.Visible != small) et.Visible = small;
            if (pt.Visible != small) pt.Visible = small;
            var current = p.CurrentModuleCategoryFilter;
            if (!small && (current == EscortFilter || current == PackFilter) && SwitchCb != null)
            {
                // a bigger hull with a new tab open: back to all modules
                SwitchCb.Invoke(p, new object[] { 0 });
                p.ModuleCategoriesGroup.CurrentSelection = 0;
            }
            // all tabs a little smaller in the Ship Log (narrower menu)
            float scale = ShipLog.Current != null ? LogScale : 1f;
            foreach (var tg in toggles)
            {
                var at = tg.AgeTransform;
                if (at == null || Mathf.Abs((at.LocalMatrix ? at.UniformScale : 1f) - scale) < 0.001f) continue;
                at.PivotMode = AgePivotMode.CENTER;
                at.LocalMatrix = true;
                at.UniformScale = scale;
            }
            if (!small) return;
            // after the squadron tab, at the game's own spacing (closer if that would run into "Show obsolete modules")
            var sup = toggles[3].AgeTransform;
            var sq = toggles[4].AgeTransform;
            float step = sq.X - sup.X;
            if (step < 1f) return;
            var obsolete = p.ShowObsoleteModulesToggle != null ? p.ShowObsoleteModulesToggle.GetComponent<AgeTransform>() : null;
            if (obsolete != null)
            {
                Rect o = obsolete.GetGlobalPosition(), t = table.GetGlobalPosition();
                float room = o.x - t.x - 0.25f * step - (sq.X + sq.Width);
                if (room > 0f) step = Mathf.Min(step, (room + 2f * sq.Width) / 2f);
            }
            Place(et, sq.X + step, sq.Y);
            Place(pt, sq.X + 2f * step, sq.Y);
        }

        private static AgeTransform togglesFor;
        private static AgeControlToggle[] toggleCache;

        private static void Place(AgeTransform t, float x, float y)
        {
            if (Mathf.Abs(t.X - x) > 0.5f) t.X = x;
            if (Mathf.Abs(t.Y - y) > 0.5f) t.Y = y;
        }

        // ------------------------------------------------------------------ the module list

        /// <summary>The module list: Escort / Pack show only their modules; Support no longer shows them.</summary>
        [HarmonyPatch(typeof(ShipDesignEditionPanel), "CanShowModule")]
        private static class Filter
        {
            private static bool Prefix(ShipDesignEditionPanel __instance, GuiModule guiModule, ref bool __result)
            {
                if (!HullRules.Enabled || guiModule == null || guiModule.ModuleDefinition == null) return true;
                var f = __instance.CurrentModuleCategoryFilter;
                string name = guiModule.ModuleDefinition.Name.ToString();
                bool show;
                if (f == EscortFilter) show = IsEscortModule(name);
                else if (f == PackFilter) show = IsPackModule(name);
                else if (f == ShipDesignEditionPanel.ModuleCategoryFilter.Support) show = !IsEscortModule(name) && !IsPackModule(name);
                else return true;
                if (show) return true; // the game's own checks (prerequisites) follow
                __result = false;
                return false;
            }
        }

        /// <summary>Slot highlighting for the new tabs: as for Support (escort and pack modules sit in support slots).</summary>
        [HarmonyPatch(typeof(ShipDesignBaseSlotItem), nameof(ShipDesignBaseSlotItem.SetCurrentFilter))]
        private static class Slots
        {
            private static void Prefix(ref ShipDesignEditionPanel.ModuleCategoryFilter moduleCategory)
            {
                if (moduleCategory == EscortFilter || moduleCategory == PackFilter) moduleCategory = ShipDesignEditionPanel.ModuleCategoryFilter.Support;
            }
        }
    }
}
