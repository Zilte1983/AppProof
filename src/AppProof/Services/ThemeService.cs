using System.Windows;
using AppProof.Helpers;
using AppProof.Models;

namespace AppProof.Services;

public sealed class ThemeService
{
    private const string PalettePathSegment = "Themes/Palettes/";

    public static ThemeService Instance { get; } = new();

    public AppTheme CurrentTheme { get; private set; } = AppTheme.OceanDark;

    public event EventHandler? ThemeChanged;

    public static bool IsLightTheme(AppTheme theme) => theme == AppTheme.CrystalLight;

    public static bool UsesGlassBackdrop(AppTheme theme) => theme == AppTheme.OceanGlass;

    public static string GetPaletteRelativePath(AppTheme theme) => theme switch
    {
        AppTheme.OceanGlass => "Themes/Palettes/OceanGlass.xaml",
        AppTheme.MidnightObsidian => "Themes/Palettes/MidnightObsidian.xaml",
        AppTheme.CrystalLight => "Themes/Palettes/CrystalLight.xaml",
        _ => "Themes/Palettes/OceanDark.xaml"
    };

    public static Uri GetPaletteUri(AppTheme theme)
        => new($"pack://application:,,,/AppProof;component/{GetPaletteRelativePath(theme)}", UriKind.Absolute);

    public void AttachWindow(Window window)
    {
        WindowBackdropHelper.Attach(window);
    }

    public void SetTheme(AppTheme theme)
    {
        if (!Enum.IsDefined(theme))
        {
            theme = AppTheme.OceanDark;
        }

        CurrentTheme = theme;

        var app = Application.Current;
        if (app is not null)
        {
            ApplyToApplication(app, theme);
        }

        ThemeChanged?.Invoke(this, EventArgs.Empty);
    }

    private static void ApplyToApplication(Application app, AppTheme theme)
    {
#pragma warning disable WPF0001
        var desiredMode = IsLightTheme(theme) ? ThemeMode.Light : ThemeMode.Dark;
        if (app.ThemeMode != desiredMode)
        {
            app.ThemeMode = desiredMode;
        }
#pragma warning restore WPF0001

        var paletteDict = new ResourceDictionary { Source = GetPaletteUri(theme) };
        var merged = app.Resources.MergedDictionaries;
        var existingIndex = -1;
        for (var i = 0; i < merged.Count; i++)
        {
            var source = merged[i].Source?.OriginalString;
            if (!string.IsNullOrEmpty(source)
                && source.Contains(PalettePathSegment, StringComparison.OrdinalIgnoreCase))
            {
                existingIndex = i;
                break;
            }
        }

        if (existingIndex >= 0)
        {
            merged[existingIndex] = paletteDict;
        }
        else
        {
            merged.Insert(0, paletteDict);
        }

        foreach (Window window in app.Windows)
        {
            WindowBackdropHelper.ApplyToWindow(window, theme);
        }
    }
}
