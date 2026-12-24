using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace SoundGuard.Services;

/// <summary>
/// Applies the dark (pitch black) or light (white) palette to the shared theme brushes.
/// Controls reference the same brush instances through StaticResource, so changing a brush's
/// Color updates the whole UI live, including open cards and views.
/// </summary>
public static class ThemeService
{
    public static bool IsLight { get; private set; }

    /// <summary>Raised after the palette changed so custom-drawn controls can repaint.</summary>
    public static event Action? Changed;

    public static Color AccentColor { get; private set; } = Color.FromRgb(0xF2, 0x8A, 0x3C);
    public static Color AlertColor { get; private set; } = Color.FromRgb(0xFF, 0x6B, 0x5E);

    private static readonly (string Key, string Hex)[] DarkBrushes =
    {
        ("WindowBrush", "#050506"),
        ("PanelBrush", "#0D0D0F"),
        ("PanelRaisedBrush", "#17171B"),
        ("PanelHoverBrush", "#232329"),
        ("InputHoverBrush", "#1F1F25"),
        ("InputPressedBrush", "#2B2B33"),
        ("NavSelectedBrush", "#25252C"),
        ("RangePressedBrush", "#2A2A32"),
        ("LineBrush", "#26262D"),
        ("SeparatorBrush", "#33FFFFFF"),
        ("TextBrush", "#F7F7F5"),
        ("AccentSoftBrush", "#F2F0EA"),
        ("MuteBrush", "#A7A7AE"),
        ("SubtleBrush", "#83838C"),
        ("AccentBrush", "#F28A3C"),
        ("AccentDeepBrush", "#D97028"),
        ("AccentInkBrush", "#16100A"),
        ("RedBrush", "#FF6B5E"),
        ("GreenBrush", "#7EE29A"),
        ("FocusBrush", "#FFB072"),
        ("TooltipBrush", "#17171B"),
        ("DangerWashBrush", "#2A1412"),
        ("EmberWashBrush", "#24180F"),
    };

    private static readonly (string Key, string Hex)[] LightBrushes =
    {
        ("WindowBrush", "#F7F6F3"),
        ("PanelBrush", "#FFFFFF"),
        ("PanelRaisedBrush", "#F1EFEA"),
        ("PanelHoverBrush", "#E9E6DF"),
        ("InputHoverBrush", "#F4F1EB"),
        ("InputPressedBrush", "#E3DFD7"),
        ("NavSelectedBrush", "#FFE3CF"),
        ("RangePressedBrush", "#FFE3CF"),
        ("LineBrush", "#E2DED5"),
        ("SeparatorBrush", "#33201A16"),
        ("TextBrush", "#1C1A17"),
        ("AccentSoftBrush", "#2B1B10"),
        ("MuteBrush", "#6E6961"),
        ("SubtleBrush", "#8B857C"),
        ("AccentBrush", "#C2570F"),
        ("AccentDeepBrush", "#A34609"),
        ("AccentInkBrush", "#FFFFFF"),
        ("RedBrush", "#C93B2C"),
        ("GreenBrush", "#1F7A45"),
        ("FocusBrush", "#9A4A0B"),
        ("TooltipBrush", "#1C1A17"),
        ("DangerWashBrush", "#FCE7E3"),
        ("EmberWashBrush", "#FFF0E3"),
    };

    private static readonly (string Key, string Hex)[] DarkColors =
    {
        ("EmberColor", "#F28A3C"),
        ("AlertColor", "#FF6B5E"),
    };

    private static readonly (string Key, string Hex)[] LightColors =
    {
        ("EmberColor", "#C2570F"),
        ("AlertColor", "#C93B2C"),
    };

    public static void Apply(bool light)
    {
        IsLight = light;
        var brushes = light ? LightBrushes : DarkBrushes;
        var colors = light ? LightColors : DarkColors;
        var dict = FindThemeDictionary();

        foreach ((string key, string hex) in brushes)
        {
            Color color = Parse(hex);
            if (key == "AccentBrush") AccentColor = color;
            if (key == "RedBrush") AlertColor = color;

            if (dict != null)
            {
                // Replace the resource entry; XAML uses DynamicResource so the whole UI updates live.
                dict[key] = new SolidColorBrush(color);
            }
        }

        foreach ((string key, string hex) in colors)
        {
            Color color = Parse(hex);
            if (key == "EmberColor") AccentColor = color;
            if (key == "AlertColor") AlertColor = color;
            if (dict != null) dict[key] = color;
        }

        Changed?.Invoke();
    }

    /// <summary>Returns a live theme brush by its resource key.</summary>
    public static Brush GetBrush(string key)
    {
        if (Application.Current?.TryFindResource(key) is Brush brush) return brush;
        return Brushes.Gray;
    }

    /// <summary>
    /// Loads the app icon for the active theme: dark tile for dark theme, white tile for light theme.
    /// Returns a fresh frame each call so it can be assigned to a Window or tray icon.
    /// </summary>
    public static ImageSource CreateAppIcon()
    {
        string path = IsLight ? "Assets/Icons/soundguard-light.ico" : "Assets/Icons/soundguard.ico";
        return BitmapFrame.Create(
            new Uri("pack://application:,,,/" + path, UriKind.Absolute),
            BitmapCreateOptions.None,
            BitmapCacheOption.OnLoad);
    }

    private static ResourceDictionary? FindThemeDictionary()
    {
        var merged = Application.Current?.Resources.MergedDictionaries;
        if (merged == null) return null;
        foreach (ResourceDictionary d in merged)
        {
            if (d.Contains("WindowBrush")) return d;
        }
        return merged.Count > 0 ? merged[0] : null;
    }

    private static Color Parse(string hex) => (Color)ColorConverter.ConvertFromString(hex);
}
