using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace Conjunction
{
    /// <summary>
    /// Icon art shipped as GameData/Conjunction/Icons/&lt;name&gt;.png (white on transparent). Read with File.ReadAllBytes +
    /// Texture2D.LoadImage so the pixels stay readable (the toolbar icon is redrawn with a status dot). A missing file returns
    /// null and the caller falls back to its own drawn icon.
    /// </summary>
    public static class Icons
    {
        private static readonly Dictionary<string, Texture2D> _tex = new Dictionary<string, Texture2D>();
        private static readonly Dictionary<string, Sprite> _sprites = new Dictionary<string, Sprite>();

        public static string Folder => Path.Combine(KSPUtil.ApplicationRootPath, "GameData/Conjunction/Icons");

        public static Texture2D Texture(string name)
        {
            Texture2D t;
            if (_tex.TryGetValue(name, out t)) return t;
            try
            {
                string f = Path.Combine(Folder, name + ".png");
                if (File.Exists(f))
                {
                    t = new Texture2D(2, 2, TextureFormat.ARGB32, false);
                    if (!t.LoadImage(File.ReadAllBytes(f), false)) t = null;
                    else { t.name = "Conjunction/" + name; t.filterMode = FilterMode.Bilinear; t.wrapMode = TextureWrapMode.Clamp; }
                }
                if (t == null) Debug.LogWarning("[Conjunction] Icon " + name + ".png missing: using the drawn one");
            }
            catch (Exception e) { Debug.LogWarning("[Conjunction] Icon " + name + ": " + e.Message); t = null; }
            _tex[name] = t;
            return t;
        }

        public static Sprite Sprite(string name)
        {
            Sprite s;
            if (_sprites.TryGetValue(name, out s)) return s;
            var t = Texture(name);
            s = t == null ? null : UnityEngine.Sprite.Create(t, new Rect(0, 0, t.width, t.height), new Vector2(0.5f, 0.5f), 100f);
            _sprites[name] = s;
            return s;
        }

        /// <summary>A size x size copy for drawing on top of: each output pixel averages an n x n grid of bilinear samples
        /// over its footprint, alpha-weighted (one tap per pixel aliases thin art when shrinking 128 to 38).</summary>
        public static Color32[] Scaled(Texture2D t, int size)
        {
            var px = new Color32[size * size];
            int n = Mathf.Clamp(Mathf.CeilToInt((float)Mathf.Max(t.width, t.height) / size), 1, 8);
            float step = 1f / (size * n);
            for (int y = 0; y < size; y++)
                for (int x = 0; x < size; x++)
                {
                    float r = 0, g = 0, b = 0, a = 0;
                    for (int j = 0; j < n; j++)
                        for (int i = 0; i < n; i++)
                        {
                            var c = t.GetPixelBilinear((x * n + i + 0.5f) * step, (y * n + j + 0.5f) * step);
                            r += c.r * c.a; g += c.g * c.a; b += c.b * c.a; a += c.a;
                        }
                    px[y * size + x] = a <= 0f ? new Color32(0, 0, 0, 0)
                        : (Color32)new Color(r / a, g / a, b / a, a / (n * n));
                }
            return px;
        }
    }
}
