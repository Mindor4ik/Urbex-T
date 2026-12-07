using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace UrbexT.Desktop.Services;

public static class WindowThemeHelper
{
    private const int DwmwaUseImmersiveDarkMode = 20;
    private const int DwmwaUseImmersiveDarkModeLegacy = 19;
    private const int DwmwaBorderColor = 34;
    private const int DwmwaCaptionColor = 35;
    private const int DwmwaTextColor = 36;

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    public static void ApplyDarkTitleBar(Window window)
    {
        window.SourceInitialized += (_, _) => ApplyHandleTheme(window);
        if (PresentationSource.FromVisual(window) is not null)
        {
            ApplyHandleTheme(window);
        }
    }

    private static void ApplyHandleTheme(Window window)
    {
        try
        {
            var hwnd = new WindowInteropHelper(window).Handle;
            if (hwnd == IntPtr.Zero) return;

            var useDark = 1;
            if (DwmSetWindowAttribute(hwnd, DwmwaUseImmersiveDarkMode, ref useDark, sizeof(int)) != 0)
            {
                _ = DwmSetWindowAttribute(hwnd, DwmwaUseImmersiveDarkModeLegacy, ref useDark, sizeof(int));
            }

            // COLORREF is 0x00BBGGRR: #0C0F0E -> 0x000E0F0C, #252E2A -> 0x002A2E25, #E6EBE8 -> 0x00E8EBE6
            var captionColor = 0x000E0F0C;
            var borderColor = 0x002A2E25;
            var textColor = 0x00E8EBE6;

            _ = DwmSetWindowAttribute(hwnd, DwmwaCaptionColor, ref captionColor, sizeof(int));
            _ = DwmSetWindowAttribute(hwnd, DwmwaBorderColor, ref borderColor, sizeof(int));
            _ = DwmSetWindowAttribute(hwnd, DwmwaTextColor, ref textColor, sizeof(int));
        }
        catch
        {
            // Ignore on older Windows versions where DWM custom caption attributes are unavailable.
        }
    }
}
