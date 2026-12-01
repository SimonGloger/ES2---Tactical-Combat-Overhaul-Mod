using System.Globalization;
using System.Text.RegularExpressions;
using System.Xml;
using Amplitude.Unity.Gui.Proxies;
using HarmonyLib;

namespace TacticalCombat
{
    /// <summary>
    /// Fleet command points doubled. Every source of the empire's MaximumCommandPoints is doubled in the data (the
    /// base value and each Addition modifier of techs, improvements, traits), so the game's own tooltips show the
    /// doubled numbers. The few effect texts written out by hand ("+2 Max Command Points on Fleets") are doubled
    /// when they are localized.
    /// </summary>
    internal static class CommandPoints
    {
        internal const float Factor = 2f;
        private const string Prop = "MaximumCommandPoints";

        internal static bool Handles(string file)
        {
            return file == "SimulationDescriptors[Empire].xml" || file.StartsWith("SimulationDescriptors[EmpireImprovements") ||
                   file == "SimulationDescriptors[FactionTrait].xml";
        }

        /// <summary>Returns how many values were doubled.</summary>
        internal static int Rewrite(XmlDocument doc)
        {
            int n = 0;
            foreach (XmlElement e in doc.GetElementsByTagName("Property"))
            {
                if (e.GetAttribute("Name") != Prop || e.ParentNode == null || ((XmlElement)e.ParentNode).GetAttribute("Name") != "ClassEmpire") continue;
                if (Double(e, "BaseValue")) n++;
            }
            foreach (XmlElement e in doc.GetElementsByTagName("Modifier"))
            {
                if (e.GetAttribute("TargetProperty") != Prop || e.GetAttribute("Operation") != "Addition") continue;
                string path = e.GetAttribute("Path");
                if (path.Contains("Garrison")) continue;
                if (Double(e, "Value")) n++;
                else if (e.GetAttribute("Value").StartsWith("$("))
                {
                    // a value read from another property: as a binary modifier, times two
                    var b = doc.CreateElement("BinaryModifier");
                    foreach (XmlAttribute a in e.Attributes) if (a.Name != "Value") b.SetAttribute(a.Name, a.Value);
                    b.SetAttribute("Left", Factor.ToString(CultureInfo.InvariantCulture));
                    b.SetAttribute("BinaryOperation", "Multiplication");
                    b.SetAttribute("Right", e.GetAttribute("Value"));
                    e.ParentNode.ReplaceChild(b, e);
                    n++;
                }
            }
            foreach (XmlElement e in doc.GetElementsByTagName("BinaryModifier"))
            {
                if (e.GetAttribute("TargetProperty") != Prop || e.GetAttribute("Operation") != "Addition" || e.GetAttribute("BinaryOperation") != "Multiplication") continue;
                if (e.GetAttribute("Left") == Factor.ToString(CultureInfo.InvariantCulture) && e.GetAttribute("Right").StartsWith("$(Additional")) continue; // made above
                if (Double(e, "Left")) n++;
            }
            return n;
        }

        private static bool Double(XmlElement e, string attr)
        {
            float v;
            if (!float.TryParse(e.GetAttribute(attr), NumberStyles.Float, CultureInfo.InvariantCulture, out v)) return false;
            e.SetAttribute(attr, (v * Factor).ToString(CultureInfo.InvariantCulture));
            return true;
        }

        // ---- hand-written effect texts

        private static readonly Regex Number = new Regex(@"\+(\d+)(?=[^\d]*Command Point)");

        [HarmonyPatch(typeof(GuiLocalizationProxy), nameof(GuiLocalizationProxy.LocalizeString), new[] { typeof(string), typeof(object) })]
        private static class Texts
        {
            private static void Postfix(string key, ref string __result)
            {
                if (key == null || __result == null || !HullRules.Enabled) return;
                if (!key.StartsWith("%EmpireImprovementArmyCap") || !key.EndsWith("TooltipEffect")) return;
                __result = Number.Replace(__result, m => "+" + (int.Parse(m.Groups[1].Value) * (int)Factor));
            }
        }
    }
}
