using System;
using System.Runtime.InteropServices;
using System.Text;
using Conjunction.Shared;
using UnityEngine;

namespace Conjunction
{
    /// <summary>
    /// Brands KSP's own window at runtime so a Conjunction game is easy to tell from plain KSP: the taskbar/alt-tab icon becomes
    /// the Conjunction mark (GameData/Conjunction/Icons/conjunction-mark.png, our art only) and the title IconPixels.Title.
    /// Nothing on disk changes (KSP_x64.exe untouched). Windows only; a no-op elsewhere or if anything fails.
    /// Re-checked every few seconds (Unity may reset the title on a resolution or fullscreen change).
    /// </summary>
    public static class WindowBrand
    {
        private static IntPtr _hwnd, _small, _big;
        private static bool _failed, _logged;
        private static float _next;

        public static void Update()
        {
            if (_failed || Time.realtimeSinceStartup < _next) return;
            _next = Time.realtimeSinceStartup + 5f;
            if (Application.platform != RuntimePlatform.WindowsPlayer) { _failed = true; return; }
            try
            {
                if (_hwnd == IntPtr.Zero || !IsWindow(_hwnd)) _hwnd = FindOwnWindow();
                if (_hwnd == IntPtr.Zero) return;
                if (_small == IntPtr.Zero && !MakeIcons()) { _failed = true; Debug.LogWarning("[Conjunction] Window icon: conjunction-mark.png missing; title only"); }
                bool changed = false;
                if (TitleOf(_hwnd) != IconPixels.Title) { SetWindowTextW(_hwnd, IconPixels.Title); changed = true; }
                if (_small != IntPtr.Zero && SendMessageW(_hwnd, WM_GETICON, (IntPtr)ICON_SMALL, IntPtr.Zero) != _small)
                {
                    SendMessageW(_hwnd, WM_SETICON, (IntPtr)ICON_SMALL, _small);
                    SendMessageW(_hwnd, WM_SETICON, (IntPtr)ICON_BIG, _big);
                    changed = true;
                }
                if (changed && !_logged) { _logged = true; Debug.Log("[Conjunction] Window branded: title and Conjunction icon"); }
            }
            catch (Exception e) { _failed = true; Debug.LogWarning("[Conjunction] Window branding off: " + e.Message); }
        }

        private static IntPtr FindOwnWindow()
        {
            uint pid = (uint)System.Diagnostics.Process.GetCurrentProcess().Id;
            IntPtr found = IntPtr.Zero;
            EnumWindows((h, l) =>
            {
                uint p; GetWindowThreadProcessId(h, out p);
                if (p != pid) return true;
                var cls = new StringBuilder(64); GetClassNameW(h, cls, cls.Capacity);
                if (cls.ToString() != "UnityWndClass") return true;
                found = h; return false;
            }, IntPtr.Zero);
            return found;
        }

        private static string TitleOf(IntPtr h) { var sb = new StringBuilder(256); GetWindowTextW(h, sb, sb.Capacity); return sb.ToString(); }

        private static bool MakeIcons()
        {
            var t = Icons.Texture("conjunction-mark");
            if (t == null || t.width != t.height) return false;
            var px = t.GetPixels32(); var rgba = new byte[px.Length * 4];
            for (int i = 0; i < px.Length; i++) { rgba[i * 4] = px[i].r; rgba[i * 4 + 1] = px[i].g; rgba[i * 4 + 2] = px[i].b; rgba[i * 4 + 3] = px[i].a; }
            int small = Math.Max(16, GetSystemMetrics(SM_CXSMICON)), big = Math.Max(32, GetSystemMetrics(SM_CXICON));
            _small = Icon(rgba, t.width, Math.Min(small, t.width));
            _big = Icon(rgba, t.width, Math.Min(Math.Max(big, 48), t.width));
            return _small != IntPtr.Zero && _big != IntPtr.Zero;
        }

        private static IntPtr Icon(byte[] rgba, int src, int size)
        {
            byte[] bgra = IconPixels.ToBgraTopDown(IconPixels.Downscale(rgba, src, size), size);
            var bi = new BITMAPINFOHEADER { biSize = 40, biWidth = size, biHeight = -size, biPlanes = 1, biBitCount = 32, biCompression = 0 };
            IntPtr bits; IntPtr color = CreateDIBSection(IntPtr.Zero, ref bi, 0, out bits, IntPtr.Zero, 0);
            if (color == IntPtr.Zero) return IntPtr.Zero;
            Marshal.Copy(bgra, 0, bits, bgra.Length);
            IntPtr mask = CreateBitmap(size, size, 1, 1, new byte[((size + 15) / 16) * 2 * size]); // all 0: the alpha channel decides
            var ii = new ICONINFO { fIcon = true, hbmMask = mask, hbmColor = color };
            IntPtr icon = CreateIconIndirect(ref ii);
            DeleteObject(color); DeleteObject(mask);
            return icon;
        }

        // ---------------------------------------------------------------- user32 / gdi32
        private const uint WM_SETICON = 0x80, WM_GETICON = 0x7F;
        private const int ICON_SMALL = 0, ICON_BIG = 1, SM_CXICON = 11, SM_CXSMICON = 49;
        private delegate bool EnumProc(IntPtr h, IntPtr l);
        [StructLayout(LayoutKind.Sequential)] private struct ICONINFO { public bool fIcon; public int xHotspot, yHotspot; public IntPtr hbmMask, hbmColor; }
        [StructLayout(LayoutKind.Sequential)] private struct BITMAPINFOHEADER { public uint biSize; public int biWidth, biHeight; public ushort biPlanes, biBitCount; public uint biCompression, biSizeImage; public int biXPelsPerMeter, biYPelsPerMeter; public uint biClrUsed, biClrImportant; }
        [DllImport("user32.dll")] private static extern bool EnumWindows(EnumProc cb, IntPtr l);
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassNameW(IntPtr h, StringBuilder s, int n);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowTextW(IntPtr h, StringBuilder s, int n);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool SetWindowTextW(IntPtr h, string s);
        [DllImport("user32.dll")] private static extern bool IsWindow(IntPtr h);
        [DllImport("user32.dll")] private static extern IntPtr SendMessageW(IntPtr h, uint msg, IntPtr w, IntPtr l);
        [DllImport("user32.dll")] private static extern int GetSystemMetrics(int i);
        [DllImport("user32.dll")] private static extern IntPtr CreateIconIndirect(ref ICONINFO ii);
        [DllImport("gdi32.dll")] private static extern IntPtr CreateDIBSection(IntPtr dc, ref BITMAPINFOHEADER bi, uint usage, out IntPtr bits, IntPtr section, uint offset);
        [DllImport("gdi32.dll")] private static extern IntPtr CreateBitmap(int w, int h, uint planes, uint bpp, byte[] bits);
        [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr o);
    }
}
