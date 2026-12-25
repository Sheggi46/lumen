using System;
using System.Runtime.InteropServices;

namespace Lumen.Interop;

internal static class Dwm
{
    private const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;
    private const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
    private const int DWMWA_SYSTEMBACKDROP_TYPE = 38;
    private const int DWMWCP_ROUND = 2;
    private const int DWMSBT_TRANSIENTWINDOW = 3;   // Acrylic: real blur of what is behind the window

    [StructLayout(LayoutKind.Sequential)]
    private struct MARGINS { public int Left, Right, Top, Bottom; }

    [DllImport("dwmapi.dll")]
    private static extern int DwmExtendFrameIntoClientArea(IntPtr hwnd, ref MARGINS margins);

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    [StructLayout(LayoutKind.Sequential)]
    private struct WTA_OPTIONS { public uint Flags, Mask; }

    [DllImport("uxtheme.dll")]
    private static extern int SetWindowThemeAttribute(IntPtr hwnd, int attribute, ref WTA_OPTIONS options, uint size);

    /// <summary>
    /// Stops DWM from painting the native caption, icon and min/max/close glyphs on top of
    /// the extended glass frame; our own title bar replaces them.
    /// </summary>
    public static void HideNativeCaption(IntPtr hwnd)
    {
        try
        {
            const uint WTNCA_NODRAWCAPTION = 1, WTNCA_NODRAWICON = 2, WTNCA_NOSYSMENU = 4;
            var o = new WTA_OPTIONS
            {
                Flags = WTNCA_NODRAWCAPTION | WTNCA_NODRAWICON | WTNCA_NOSYSMENU,
                Mask = WTNCA_NODRAWCAPTION | WTNCA_NODRAWICON | WTNCA_NOSYSMENU,
            };
            SetWindowThemeAttribute(hwnd, 1 /* WTA_NONCLIENT */, ref o, (uint)Marshal.SizeOf<WTA_OPTIONS>());

            // Without WS_SYSMENU DWM has no caption buttons to paint through the glass.
            // WS_MINIMIZEBOX stays, so clicking the taskbar button still minimizes the window.
            const int GWL_STYLE = -16;
            const long WS_SYSMENU = 0x00080000L, WS_MINIMIZEBOX = 0x00020000L;
            long style = GetWindowLongPtr(hwnd, GWL_STYLE).ToInt64();
            style = (style & ~WS_SYSMENU) | WS_MINIMIZEBOX;
            SetWindowLongPtr(hwnd, GWL_STYLE, new IntPtr(style));
        }
        catch { }
    }

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static extern IntPtr GetWindowLongPtr(IntPtr hwnd, int index);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
    private static extern IntPtr SetWindowLongPtr(IntPtr hwnd, int index, IntPtr value);

    /// <summary>Windows 11 22H2+ system backdrop. Returns false when unsupported.</summary>
    public static bool TryApplyAcrylic(IntPtr hwnd)
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22621)) return false;
        try
        {
            int dark = 1;
            DwmSetWindowAttribute(hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE, ref dark, sizeof(int));
            int corner = DWMWCP_ROUND;
            DwmSetWindowAttribute(hwnd, DWMWA_WINDOW_CORNER_PREFERENCE, ref corner, sizeof(int));
            var margins = new MARGINS { Left = -1, Right = -1, Top = -1, Bottom = -1 };
            if (DwmExtendFrameIntoClientArea(hwnd, ref margins) != 0) return false;
            int backdrop = DWMSBT_TRANSIENTWINDOW;
            return DwmSetWindowAttribute(hwnd, DWMWA_SYSTEMBACKDROP_TYPE, ref backdrop, sizeof(int)) == 0;
        }
        catch
        {
            return false;
        }
    }

    public static void TryRoundCorners(IntPtr hwnd)
    {
        try
        {
            int corner = DWMWCP_ROUND;
            DwmSetWindowAttribute(hwnd, DWMWA_WINDOW_CORNER_PREFERENCE, ref corner, sizeof(int));
        }
        catch { }
    }
}
