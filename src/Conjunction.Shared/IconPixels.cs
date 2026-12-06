namespace Conjunction.Shared
{
    /// <summary>Pixel helpers for the window icon (Client/WindowBrand.cs). Pure, so they are unit-tested.</summary>
    public static class IconPixels
    {
        /// <summary>Area-average downscale of a square RGBA image (rows bottom-up, as Unity gives them), alpha-weighted so
        /// transparent pixels don't darken the edges. dst must be &lt;= src.</summary>
        public static byte[] Downscale(byte[] rgba, int src, int dst)
        {
            var o = new byte[dst * dst * 4];
            double k = (double)src / dst;
            for (int y = 0; y < dst; y++)
                for (int x = 0; x < dst; x++)
                {
                    int x0 = (int)(x * k), x1 = System.Math.Max(x0 + 1, (int)((x + 1) * k));
                    int y0 = (int)(y * k), y1 = System.Math.Max(y0 + 1, (int)((y + 1) * k));
                    double r = 0, g = 0, b = 0, a = 0; int n = 0;
                    for (int sy = y0; sy < y1 && sy < src; sy++)
                        for (int sx = x0; sx < x1 && sx < src; sx++)
                        {
                            int i = (sy * src + sx) * 4; double al = rgba[i + 3];
                            r += rgba[i] * al; g += rgba[i + 1] * al; b += rgba[i + 2] * al; a += al; n++;
                        }
                    int j = (y * dst + x) * 4;
                    if (a > 0) { o[j] = (byte)(r / a + 0.5); o[j + 1] = (byte)(g / a + 0.5); o[j + 2] = (byte)(b / a + 0.5); }
                    o[j + 3] = (byte)(n > 0 ? a / n + 0.5 : 0);
                }
            return o;
        }

        /// <summary>RGBA bottom-up (Unity) to BGRA top-down (a Windows 32-bit DIB with a negative height).</summary>
        public static byte[] ToBgraTopDown(byte[] rgba, int size)
        {
            var o = new byte[rgba.Length];
            for (int y = 0; y < size; y++)
                for (int x = 0; x < size; x++)
                {
                    int s = (y * size + x) * 4, d = ((size - 1 - y) * size + x) * 4;
                    o[d] = rgba[s + 2]; o[d + 1] = rgba[s + 1]; o[d + 2] = rgba[s]; o[d + 3] = rgba[s + 3];
                }
            return o;
        }

        /// <summary>The window title. No server name or address: the window shows on stream and in screenshots.</summary>
        public const string Title = "Kerbal Space Program — Conjunction";
    }
}
