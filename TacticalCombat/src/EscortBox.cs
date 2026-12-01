using UnityEngine;

namespace TacticalCombat
{
    /// <summary>
    /// Battle: "Escort Module" box for a selected ship that carries an escort module, in the narrow column right of
    /// the ship's detail panel (above the Escort formation box): its icon (game tooltip on hover), name, effect, and
    /// whether it works now. Only as tall as its content ('fillHeight' is unused).
    /// </summary>
    internal static class EscortBox
    {
        internal static Rect PanelRect;
        internal const float Width = 150f;
        private static GUIStyle titleStyle, textStyle;

        internal static void OnGUI(GalaxyEncounterShip ship, float x, float y, float fillHeight)
        {
            PanelRect = new Rect(0, 0, 0, 0);
            if (ship == null || ship.EncounterShip == null) return;
            var info = EscortAuras.Of(ship.EncounterShip.Ship);
            if (info == null) return;
            if (titleStyle == null)
            {
                titleStyle = new GUIStyle(GUI.skin.label) { fontSize = 13, fontStyle = FontStyle.Bold, wordWrap = true };
                textStyle = new GUIStyle(GUI.skin.label) { fontSize = 13, wordWrap = true, richText = true };
            }
            ulong guid = ship.EncounterShip.EncounterEntityGUID;
            ulong capital = 0;
            EscortAuras.Info i2;
            var state = Planning.IsOwn(ship) ? EscortAuras.StateOf(guid, out capital, out i2) : EscortAuras.State.None;
            if (!Planning.IsOwn(ship)) capital = 0;

            const float icon = 36f, pad = 8f;
            float iw = Width - 2f * pad;
            var gm = GameTooltip.Wrap(info.Module);
            string title = gm != null ? GameTooltip.Title(gm) : EscortXml.Title(info.Effect, info.Target, info.Tier);
            if (title.StartsWith("Escort: ")) title = title.Substring(8);
            if (title.StartsWith("Pack Lead: ")) title = title.Substring(11);
            string text = string.Format(info.Effect.Text, info.Percent) + " " + EscortXml.TargetText(info.Target) +
                          (state != EscortAuras.State.None ? "\n" + (state == EscortAuras.State.Active ? "<color=#8f8>" : "<color=#fc8>") +
                           EscortAuras.StateText(state, capital) + "</color>" : "");
            if (info.Target == EscortXml.PackTarget && Planning.IsOwn(ship))
            {
                string ps = Squads.PackStateText(guid);
                text += "\n" + (ps.StartsWith("ACTIVE") ? "<color=#8f8>" : "<color=#fc8>") + ps + "</color>";
            }
            float tw = iw - icon - 6f;
            float th = Mathf.Max(icon, titleStyle.CalcHeight(new GUIContent(title), tw));
            float xh = textStyle.CalcHeight(new GUIContent(text), iw);
            float hdr = GameSkin.HeaderHeight(true);
            float h = hdr + th + 4f + xh + 10f; // only as tall as its content
            h = Mathf.Min(h, BattleUi.LeftBottom - y);
            if (h < hdr + 20f) return;
            PanelRect = new Rect(x, y, Width, h);
            GameSkin.Box(PanelRect, info.Target == EscortXml.PackTarget ? "Pack Lead Module" : "Escort Module", ShipModsXml.ResourceTitle(EscortXml.StrategicOf(info.Effect, info.Tier)));
            float cy = y + hdr;
            var tex = gm != null ? GameTooltip.Icon(gm) : null;
            if (tex != null) GUI.DrawTexture(new Rect(x + pad, cy, icon, icon), tex, ScaleMode.ScaleToFit, true);
            GUI.Label(new Rect(x + pad + icon + 6f, cy, tw, th), title, titleStyle);
            GUI.Label(new Rect(x + pad, cy + th + 4f, iw, xh), text, textStyle);
            if (Event.current.type == EventType.Repaint && gm != null && PanelRect.Contains(Event.current.mousePosition))
            {
                Vector3 m = UnityEngine.Input.mousePosition;
                GameTooltip.Show(GameTooltip.ModuleClass, gm, title, ship.Empire, new Vector2(m.x, Screen.height - m.y), 0.5f, PanelRect);
            }
        }
    }
}
