using System;
using System.Globalization;

namespace Conjunction.Shared
{
    /// <summary>Pure layout and settings arithmetic for the in-game UI (ui.md "UI scale pass"); no Unity, so it is unit-tested.</summary>
    public static class UiLayout
    {
        /// <summary>The window's IMGUI scale: the game's UI scale times the player's window size, but never so large that a
        /// window of <paramref name="w"/> x <paramref name="minH"/> (unscaled) no longer fits the screen.</summary>
        public static float WindowScale(float uiScale, float sizeMul, int screenW, int screenH, float w, float minH)
        {
            float s = Clamp(uiScale * sizeMul, 0.6f, 2.5f);
            if (screenW > 0) s = Math.Min(s, screenW / (w + 20f));
            if (screenH > 0) s = Math.Min(s, screenH / (minH + 40f));
            return Math.Max(0.1f, s);
        }

        /// <summary>Window height outside flight: <paramref name="h"/>, shortened to fit a screen <paramref name="sh"/> tall (scaled
        /// units) below its default top (50) and above the stock toolbar in the bottom-right corner (about 40).</summary>
        public static float FitHeight(float h, float minH, float sh) { return Clamp(sh - 95f, minH, h); }

        /// <summary>A number from ui.cfg: written culture-free now; older builds wrote the PC's culture ("1,20").</summary>
        public static bool ParseCfgFloat(string s, out float f)
        {
            f = 0;
            if (string.IsNullOrEmpty(s)) return false;
            s = s.Trim();
            if (s.IndexOf(',') >= 0 && s.IndexOf('.') < 0) s = s.Replace(',', '.');
            return float.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out f) && !float.IsNaN(f) && !float.IsInfinity(f);
        }

        /// <summary>Horizontal anchor (0..1) for a dialog with its pivot on the anchor, so its left edge sits just right of
        /// <paramref name="buttonX"/>: the dialog is <paramref name="width"/> wide at UI scale 1 and grows with the UI scale.</summary>
        public static float DialogRightOf(float buttonX, float width, float uiScale, int screenW)
        {
            if (screenW <= 0) return 0.5f;
            float w = width * uiScale;
            if (w >= screenW) return 0.5f;
            // pivot = anchor = a: left edge = a * (screenW - w); want it at buttonX
            return Clamp(buttonX / (screenW - w), 0f, 1f);
        }

        /// <summary>A nation colour for text on KSP's dark, translucent dialogs: "#rrggbb" only (anything else from the server is
        /// white, so it can never carry rich-text tags), and dark colours (palette blue, purple) lifted toward white until they read.</summary>
        public static string TextColor(string hex)
        {
            if (hex == null || hex.Length != 7 || hex[0] != '#') return "#ffffff";
            int v;
            if (!int.TryParse(hex.Substring(1), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out v)) return "#ffffff";
            double r = (v >> 16) & 255, g = (v >> 8) & 255, b = v & 255;
            double lum = (0.299 * r + 0.587 * g + 0.114 * b) / 255.0;
            const double Min = 0.5;
            if (lum >= Min) return "#" + hex.Substring(1).ToLowerInvariant();
            double t = (Min - lum) / (1.0 - lum);   // blend toward white just enough to reach Min
            r += (255 - r) * t; g += (255 - g) * t; b += (255 - b) * t;
            return "#" + ((int)Math.Round(r)).ToString("x2") + ((int)Math.Round(g)).ToString("x2") + ((int)Math.Round(b)).ToString("x2");
        }

        private static float Clamp(float v, float lo, float hi) { return v < lo ? lo : (v > hi ? hi : v); }
    }
}
