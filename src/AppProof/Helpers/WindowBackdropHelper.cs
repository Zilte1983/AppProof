using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using AppProof.Models;
using AppProof.Services;

namespace AppProof.Helpers;

public static class WindowBackdropHelper
{
    private const int DwmwaUseImmersiveDarkMode = 20;
    private const int DwmwaSystemBackdropType = 38;

    private const int DwmsbtNone = 1;
    private const int DwmsbtTransientWindowAcrylic = 3;

    private static readonly DependencyProperty IsAttachedProperty = DependencyProperty.RegisterAttached(
        "IsAttached",
        typeof(bool),
        typeof(WindowBackdropHelper),
        new PropertyMetadata(false));

    public static bool IsAcrylicBackdropSupported => OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22621);

    public static void Attach(Window window)
    {
        ArgumentNullException.ThrowIfNull(window);

        if (!(bool)window.GetValue(IsAttachedProperty))
        {
            window.SetValue(IsAttachedProperty, true);
            window.SourceInitialized += OnWindowSourceInitialized;
        }

        ApplyToWindow(window, ThemeService.Instance.CurrentTheme);
    }

    public static void ApplyToWindow(Window window, AppTheme theme)
    {
        ArgumentNullException.ThrowIfNull(window);

        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == IntPtr.Zero)
        {
            return;
        }

        ApplyToHandle(hwnd, theme);

        // Re-apply after WPF Fluent theme finishes its own SourceInitialized / ThemeMode DWM hook.
        window.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
        {
            var currentHwnd = new WindowInteropHelper(window).Handle;
            if (currentHwnd != IntPtr.Zero && ThemeService.Instance.CurrentTheme == theme)
            {
                ApplyToHandle(currentHwnd, theme);
            }
        });
    }

    internal static Color GetCompositionBackgroundColor(AppTheme theme, bool acrylicSupported)
    {
        if (theme == AppTheme.OceanGlass)
        {
            return acrylicSupported
                ? Colors.Transparent
                : Color.FromRgb(0x0B, 0x1B, 0x30);
        }

        return theme switch
        {
            AppTheme.MidnightObsidian => Color.FromRgb(0x11, 0x13, 0x18),
            AppTheme.CrystalLight => Color.FromRgb(0xEE, 0xF4, 0xFA),
            _ => Color.FromRgb(0x10, 0x25, 0x40)
        };
    }

    private static void OnWindowSourceInitialized(object? sender, EventArgs e)
    {
        if (sender is Window window)
        {
            ApplyToWindow(window, ThemeService.Instance.CurrentTheme);
        }
    }

    private static void ApplyToHandle(IntPtr hwnd, AppTheme theme)
    {
        try
        {
            var isDark = !ThemeService.IsLightTheme(theme);
            var darkModeValue = isDark ? 1 : 0;
            _ = DwmSetWindowAttribute(hwnd, DwmwaUseImmersiveDarkMode, ref darkModeValue, sizeof(int));

            var acrylicSupported = IsAcrylicBackdropSupported;
            var useGlass = ThemeService.UsesGlassBackdrop(theme) && acrylicSupported;

            if (HwndSource.FromHwnd(hwnd)?.CompositionTarget is HwndTarget target)
            {
                target.BackgroundColor = GetCompositionBackgroundColor(theme, acrylicSupported);
            }

            if (acrylicSupported)
            {
                var margins = useGlass
                    ? new Margins(-1, -1, -1, -1)
                    : new Margins(0, 0, 0, 0);
                _ = DwmExtendFrameIntoClientArea(hwnd, ref margins);

                var backdropType = useGlass ? DwmsbtTransientWindowAcrylic : DwmsbtNone;
                _ = DwmSetWindowAttribute(hwnd, DwmwaSystemBackdropType, ref backdropType, sizeof(int));
            }
        }
        catch
        {
            // Never fail window presentation if DWM composition is unavailable (e.g., headless or older OS).
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Margins(int left, int right, int top, int bottom)
    {
        public int Left = left;
        public int Right = right;
        public int Top = top;
        public int Bottom = bottom;
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int dwAttribute, ref int pvAttribute, int cbAttribute);

    [DllImport("dwmapi.dll")]
    private static extern int DwmExtendFrameIntoClientArea(IntPtr hwnd, ref Margins pMarInset);
}
