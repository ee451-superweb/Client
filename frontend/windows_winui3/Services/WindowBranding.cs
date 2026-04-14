using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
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

        appWindow.Resize(new SizeInt32(1380, 920));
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
        titleBar.BackgroundColor = ColorHelper.FromArgb(255, 245, 250, 255);
        titleBar.ForegroundColor = ColorHelper.FromArgb(255, 31, 43, 56);
        titleBar.ButtonBackgroundColor = Colors.Transparent;
        titleBar.ButtonForegroundColor = ColorHelper.FromArgb(255, 31, 43, 56);
        titleBar.ButtonHoverBackgroundColor = ColorHelper.FromArgb(255, 232, 242, 251);
        titleBar.ButtonHoverForegroundColor = ColorHelper.FromArgb(255, 31, 43, 56);
        titleBar.ButtonPressedBackgroundColor = ColorHelper.FromArgb(255, 210, 226, 240);
        titleBar.ButtonPressedForegroundColor = ColorHelper.FromArgb(255, 31, 43, 56);
        titleBar.ButtonInactiveBackgroundColor = Colors.Transparent;
        titleBar.InactiveBackgroundColor = ColorHelper.FromArgb(255, 248, 251, 254);
        titleBar.InactiveForegroundColor = ColorHelper.FromArgb(255, 91, 108, 124);
    }
}
