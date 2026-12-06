using UnityEngine;

namespace Conjunction
{
    /// <summary>Shared look for every Conjunction IMGUI surface: built once from KSP's own skin (HighLogic.Skin).</summary>
    internal static class UiStyle
    {
        public const string Good = "#9fdc5a", Warn = "#ffb733", Bad = "#ff5a4a", Dim = "#9aa4ad", Accent = "#8fd3ff";
        public static GUIStyle Header, Small, SmallLine, Muted, Tab, TabOn, Banner, Strip, Cell, Swatch;
        private static bool _ready;

        public static void Ensure()
        {
            if (_ready) return;
            _ready = true;
            var sk = HighLogic.Skin;
            // one-line labels never wrap: under a GUI.matrix scale above 1 (UI scale 150%) the text measures a little wider than
            // the width IMGUI gave it and a wrapping label broke "Players online" / "Connected 0 ms" onto two lines
            Header = new GUIStyle(sk.label) { fontStyle = FontStyle.Bold, fontSize = 14, richText = true, wordWrap = false };
            Header.normal.textColor = new Color(0.86f, 0.93f, 1f);
            Small = new GUIStyle(sk.label) { fontSize = 11, richText = true, wordWrap = true };
            SmallLine = new GUIStyle(Small) { wordWrap = false };
            Muted = new GUIStyle(Small); Muted.normal.textColor = new Color(0.6f, 0.64f, 0.68f);
            Cell = new GUIStyle(sk.label) { richText = true, wordWrap = false, clipping = TextClipping.Clip };
            Tab = new GUIStyle(sk.button) { fontSize = 12, padding = new RectOffset(8, 8, 3, 3), margin = new RectOffset(1, 1, 2, 2) };
            TabOn = new GUIStyle(Tab) { fontStyle = FontStyle.Bold };
            TabOn.normal = Tab.active; TabOn.normal.textColor = new Color(0.62f, 0.86f, 0.35f);
            Banner = new GUIStyle(sk.box) { richText = true, wordWrap = true, alignment = TextAnchor.MiddleCenter, fontStyle = FontStyle.Bold, fontSize = 13, padding = new RectOffset(10, 10, 6, 6) };
            Strip = new GUIStyle(sk.box) { richText = true, wordWrap = false, alignment = TextAnchor.MiddleCenter, fontSize = 12, padding = new RectOffset(10, 10, 4, 4) };
            Swatch = new GUIStyle(sk.button) { richText = true, fontSize = 16, padding = new RectOffset(0, 0, 0, 2) };
        }

        public static string C(string color, string text) { return "<color=" + color + ">" + text + "</color>"; }
        public static string B(string text) { return "<b>" + text + "</b>"; }

        public static void Section(string title) { GUILayout.Space(4); GUILayout.Label(title, Header); }
        public static void Hint(string text) { GUILayout.Label(text, Muted); }
    }
}
