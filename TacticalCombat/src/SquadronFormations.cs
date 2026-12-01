using System.Collections.Generic;
using System.Globalization;
using System.Xml;

namespace TacticalCombat
{
    /// <summary>
    /// SquadronMetaFormationDefinitions.xml: the places squadrons take around a ship they guard or repair. Several
    /// definitions have only 6 Escort places and no Chaser place (large Unfallen, Horatio, Vaulters, TimeLords). With
    /// Guard orders and repair bots more squadrons can join one ship; the game then finds no valid pattern, logs an
    /// error every frame and throws on every further squadron (tens of thousands of diagnostics entries per battle).
    /// Each definition gets a last pattern, used only when none of its own fit: its own places first, then the same
    /// places further out, up to 24 Escort and 12 Chaser places.
    /// </summary>
    internal static class SquadronFormations
    {
        internal const string File = "SquadronMetaFormationDefinitions.xml";
        private const int Escorts = 24, Chasers = 12;
        private const string Marker = "TacticalOverflow";

        private struct Off { public float X, Y, Z; }

        internal static int Rewrite(XmlDocument doc)
        {
            int n = 0;
            foreach (XmlElement def in doc.GetElementsByTagName("SquadronMetaFormationDefinition"))
            {
                var escort = new List<Off>();
                var chaser = new List<Off>();
                bool done = false;
                foreach (XmlNode c in def.ChildNodes)
                {
                    if (c is XmlComment && c.Value == Marker) { done = true; break; }
                    var pat = c as XmlElement;
                    if (pat == null || pat.Name != "SubFormationPattern") continue;
                    var e = new List<Off>();
                    var ch = new List<Off>();
                    foreach (XmlNode s in pat.ChildNodes)
                    {
                        var sub = s as XmlElement;
                        if (sub == null || sub.Name != "SubFormation") continue;
                        Off o;
                        if (!Read(sub, out o)) continue;
                        if (sub.GetAttribute("Role") == "Chaser") ch.Add(o); else if (sub.GetAttribute("Role") == "Escort") e.Add(o);
                    }
                    if (e.Count > escort.Count) escort = e;
                    if (ch.Count > chaser.Count) chaser = ch;
                }
                if (done || (escort.Count == 0 && chaser.Count == 0)) continue;
                if (escort.Count == 0) escort = Mirror(chaser);
                if (chaser.Count == 0) chaser = Mirror(escort);

                var overflow = doc.CreateElement("SubFormationPattern");
                Add(doc, overflow, "Escort", escort, Escorts);
                Add(doc, overflow, "Chaser", chaser, Chasers);
                def.AppendChild(doc.CreateComment(Marker));
                def.AppendChild(overflow);
                n++;
            }
            return n;
        }

        private static List<Off> Mirror(List<Off> src)
        {
            var r = new List<Off>();
            foreach (var o in src) r.Add(new Off { X = o.X, Y = o.Y, Z = -o.Z });
            return r;
        }

        /// <summary>The places as given, then the same ring further out (x1.35, x1.7, ...) until there are enough.</summary>
        private static void Add(XmlDocument doc, XmlElement pattern, string role, List<Off> src, int count)
        {
            for (int i = 0; i < count; i++)
            {
                var o = src[i % src.Count];
                float k = 1f + 0.35f * (i / src.Count);
                var sub = doc.CreateElement("SubFormation");
                sub.SetAttribute("Role", role);
                var off = doc.CreateElement("Offset");
                off.SetAttribute("X", F(o.X * k));
                off.SetAttribute("Y", F(o.Y * k));
                off.SetAttribute("Z", F(o.Z * k));
                sub.AppendChild(off);
                pattern.AppendChild(sub);
            }
        }

        private static bool Read(XmlElement sub, out Off o)
        {
            o = new Off();
            foreach (XmlNode c in sub.ChildNodes)
            {
                var e = c as XmlElement;
                if (e == null || e.Name != "Offset") continue;
                o.X = P(e.GetAttribute("X")); o.Y = P(e.GetAttribute("Y")); o.Z = P(e.GetAttribute("Z"));
                return true;
            }
            return false;
        }

        private static float P(string s)
        {
            float v;
            return float.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out v) ? v : 0f;
        }

        private static string F(float v) { return v.ToString("0.###", CultureInfo.InvariantCulture); }
    }
}
