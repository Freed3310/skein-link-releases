using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using SkeinLink.Core.Settings;

namespace SkeinLink.App.Theme;

public static class ThemeManager
{
    public static ElementTheme ToElementTheme(AppThemeMode mode) => mode switch
    {
        AppThemeMode.Light => ElementTheme.Light,
        AppThemeMode.Dark => ElementTheme.Dark,
        _ => ElementTheme.Default
    };

    public static string ApplyBackdrop(Window window, bool preferAcrylic = false)
    {
        if (!preferAcrylic && MicaController.IsSupported())
        {
            window.SystemBackdrop = new MicaBackdrop();
            return "Mica (Windows 11)";
        }

        if (DesktopAcrylicController.IsSupported())
        {
            window.SystemBackdrop = new DesktopAcrylicBackdrop();
            return "DesktopAcrylic";
        }

        if (MicaController.IsSupported())
        {
            window.SystemBackdrop = new MicaBackdrop();
            return "Mica";
        }

        return "Solid fallback";
    }
}
