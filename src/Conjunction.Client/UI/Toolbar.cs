using KSP.UI.Screens;
using UnityEngine;

namespace Conjunction
{
    /// <summary>Stock toolbar (AppLauncher) button. Its dot shows the connection: green connected, amber connecting/reconnecting, red lost.</summary>
    internal sealed class Toolbar
    {
        public enum Light { Off, Good, Warn, Bad }
        private ApplicationLauncherButton _button;
        private readonly System.Action _toggleOn, _toggleOff;
        private readonly Texture2D[] _icons = new Texture2D[4];
        private Light _shown = Light.Off;

        public Toolbar(System.Action on, System.Action off) { _toggleOn = on; _toggleOff = off; }

        public void Install()
        {
            GameEvents.onGUIApplicationLauncherReady.Add(OnReady);
            GameEvents.onGUIApplicationLauncherDestroyed.Add(OnGone);
        }

        public void Uninstall()
        {
            GameEvents.onGUIApplicationLauncherReady.Remove(OnReady);
            GameEvents.onGUIApplicationLauncherDestroyed.Remove(OnGone);
            OnGone();
        }

        private void OnReady()
        {
            if (_button != null || ApplicationLauncher.Instance == null) return;
            _button = ApplicationLauncher.Instance.AddModApplication(() => _toggleOn(), () => _toggleOff(), null, null, null, null,
                ApplicationLauncher.AppScenes.SPACECENTER | ApplicationLauncher.AppScenes.FLIGHT | ApplicationLauncher.AppScenes.MAPVIEW
                | ApplicationLauncher.AppScenes.VAB | ApplicationLauncher.AppScenes.SPH | ApplicationLauncher.AppScenes.TRACKSTATION,
                Icon(_shown));
        }

        private void OnGone()
        {
            if (_button != null && ApplicationLauncher.Instance != null) ApplicationLauncher.Instance.RemoveModApplication(_button);
            _button = null;
        }

        /// <summary>Keep the button's pressed state in step with the window (F8 also toggles it).</summary>
        public void Sync(bool open, Light light)
        {
            if (_button == null) return;
            if (open && _button.toggleButton.CurrentState != KSP.UI.UIRadioButton.State.True) _button.SetTrue(false);
            else if (!open && _button.toggleButton.CurrentState == KSP.UI.UIRadioButton.State.True) _button.SetFalse(false);
            if (light != _shown) { _shown = light; _button.SetTexture(Icon(light)); }
        }

        // 64x64 (the launcher shows it at 38 px x UI scale, so 150% still gets real pixels): toolbar.png (official orbit-red mark,
        // light variant, as the launcher icon) or two drawn orbits, with a status dot in the bottom-right corner, the one corner
        // the mark leaves empty (Unity rows run bottom-up, so a small y is near the bottom).
        private Texture2D Icon(Light light)
        {
            if (_icons[(int)light] != null) return _icons[(int)light];
            const int S = 64; const float k = S / 38f;
            var t = new Texture2D(S, S, TextureFormat.ARGB32, false);
            Color32[] px;
            var art = Icons.Texture("toolbar"); // GameData/Conjunction/Icons/toolbar.png; drawn orbits if missing
            if (art != null) px = Icons.Scaled(art, S);
            else
            {
                px = new Color32[S * S];
                var white = new Color32(235, 240, 245, 255);
                for (int y = 0; y < S; y++)
                    for (int x = 0; x < S; x++)
                    {
                        float a = Ring(x, y, 15f * k, 19f * k, 14f * k, 1.6f * k) + Ring(x, y, 23f * k, 19f * k, 14f * k, 1.6f * k);
                        px[y * S + x] = a > 0 ? new Color32(white.r, white.g, white.b, (byte)(Mathf.Clamp01(a) * 255)) : new Color32(0, 0, 0, 0);
                    }
            }
            if (light != Light.Off)
            {
                Color32 dot = light == Light.Good ? new Color32(130, 220, 80, 255) : light == Light.Warn ? new Color32(255, 183, 51, 255) : new Color32(255, 80, 70, 255);
                for (int y = 0; y < S; y++)
                    for (int x = 0; x < S; x++)
                    {
                        float d = Mathf.Sqrt((x + 0.5f - 32f * k) * (x + 0.5f - 32f * k) + (y + 0.5f - 6f * k) * (y + 0.5f - 6f * k));
                        if (d < 6f * k) px[y * S + x] = d < 4.6f * k ? dot : new Color32(20, 20, 20, 255);
                    }
            }
            t.SetPixels32(px); t.Apply(false, true);
            return _icons[(int)light] = t;
        }

        private static float Ring(int x, int y, float cx, float cy, float r, float w)
        {
            float d = Mathf.Abs(Mathf.Sqrt((x + 0.5f - cx) * (x + 0.5f - cx) + (y + 0.5f - cy) * (y + 0.5f - cy)) - r);
            return Mathf.Clamp01(w - d);
        }
    }
}
