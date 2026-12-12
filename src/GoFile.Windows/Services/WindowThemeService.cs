using System.Runtime.InteropServices;

namespace GoFile.Windows.Services;

public static class WindowThemeService
{
    private const int DwmwaUseImmersiveDarkMode = 20;
    private const int DwmwaBorderColor = 34;
    private const int DwmwaCaptionColor = 35;
    private const int DwmwaTextColor = 36;


    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(
        IntPtr hwnd,
        int dwAttribute,
        ref int pvAttribute,
        int cbAttribute);


    public static void ApplyGoFileTheme(
        IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero)
        {
            return;
        }


        // Request native dark non-client chrome.
        var darkMode =
            1;


        TrySetAttribute(
            hwnd,
            DwmwaUseImmersiveDarkMode,
            darkMode);


        // DWM COLORREF format:
        //
        // 0x00BBGGRR

        TrySetAttribute(
            hwnd,
            DwmwaCaptionColor,
            ToColorRef(
                red: 0x15,
                green: 0x18,
                blue: 0x1C));


        TrySetAttribute(
            hwnd,
            DwmwaTextColor,
            ToColorRef(
                red: 0xE8,
                green: 0xEA,
                blue: 0xED));


        TrySetAttribute(
            hwnd,
            DwmwaBorderColor,
            ToColorRef(
                red: 0x34,
                green: 0x3B,
                blue: 0x43));
    }


    private static void TrySetAttribute(
        IntPtr hwnd,
        int attribute,
        int value)
    {
        try
        {
            DwmSetWindowAttribute(
                hwnd,
                attribute,
                ref value,
                sizeof(int));
        }
        catch (DllNotFoundException)
        {
            // DWM is unavailable. Leave the normal native chrome.
        }
        catch (EntryPointNotFoundException)
        {
            // The Windows version does not expose this API.
        }
    }


    private static int ToColorRef(
        byte red,
        byte green,
        byte blue)
    {
        return
            red |
            green << 8 |
            blue << 16;
    }
}