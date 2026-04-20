using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Windows.Graphics;

namespace SuperWebClient.WinUI3.Services;

internal static class WindowBranding
{
    public static void Apply(Window window)
    {
        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(window);
        if (hwnd == IntPtr.Zero)
        {
            return;
        }

        var windowId = Win32Interop.GetWindowIdFromWindow(hwnd);
        var appWindow = AppWindow.GetFromWindowId(windowId);
        window.SystemBackdrop = new DesktopAcrylicBackdrop();

        appWindow.Resize(new SizeInt32(1560, 960));
        appWindow.Title = "superweb-client";

        var iconPath = BrandingPaths.TryGetAppIconPath();
        if (!string.IsNullOrWhiteSpace(iconPath))
        {
            appWindow.SetIcon(iconPath);
        }

        if (!AppWindowTitleBar.IsCustomizationSupported())
        {
            return;
        }

        var titleBar = appWindow.TitleBar;
        titleBar.BackgroundColor = ColorHelper.FromArgb(255, 243, 244, 246);
        titleBar.ForegroundColor = ColorHelper.FromArgb(255, 21, 24, 28);
        titleBar.ButtonBackgroundColor = Colors.Transparent;
        titleBar.ButtonForegroundColor = ColorHelper.FromArgb(255, 21, 24, 28);
        titleBar.ButtonHoverBackgroundColor = ColorHelper.FromArgb(255, 236, 239, 243);
        titleBar.ButtonHoverForegroundColor = ColorHelper.FromArgb(255, 21, 24, 28);
        titleBar.ButtonPressedBackgroundColor = ColorHelper.FromArgb(255, 228, 230, 235);
        titleBar.ButtonPressedForegroundColor = ColorHelper.FromArgb(255, 21, 24, 28);
        titleBar.ButtonInactiveBackgroundColor = Colors.Transparent;
        titleBar.InactiveBackgroundColor = ColorHelper.FromArgb(255, 248, 248, 248);
        titleBar.InactiveForegroundColor = ColorHelper.FromArgb(255, 122, 126, 135);
    }
}
