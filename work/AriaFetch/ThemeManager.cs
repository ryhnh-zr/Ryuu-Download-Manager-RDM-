using System.Windows;
using System.Windows.Media;

namespace AriaFetch;

public static class ThemeManager
{
    private static readonly IReadOnlyDictionary<string, Color> Light = new Dictionary<string, Color>
    {
        ["WindowBg"] = Color.FromRgb(0xFF, 0xF9, 0xF7),
        ["ContentBg"] = Color.FromRgb(0xFF, 0xF9, 0xF7),
        ["ContentPanelBg"] = Color.FromRgb(0xFF, 0xF9, 0xF7),
        ["HeaderBg"] = Color.FromRgb(0x26, 0x3B, 0x70),
        ["SidebarBg"] = Color.FromRgb(0x26, 0x3B, 0x70),
        ["SidebarSelected"] = Color.FromRgb(0x31, 0x4D, 0x86),
        ["BadgeBlue"] = Color.FromRgb(0xE8, 0xF1, 0xFF),
        ["BadgePeach"] = Color.FromRgb(0xFF, 0xEF, 0xE4),
        ["CardBg"] = Colors.White,
        ["InputBg"] = Colors.White,
        ["SoftBg"] = Color.FromRgb(0xF8, 0xEF, 0xF1),
        ["TextPrimary"] = Color.FromRgb(0x1E, 0x31, 0x5E),
        ["TextMuted"] = Color.FromRgb(0x39, 0x4B, 0x69),
        ["TextOnDark"] = Colors.White,
        ["TextOnAccent"] = Color.FromRgb(0x14, 0x22, 0x3D),
        ["BorderColor"] = Color.FromRgb(0xE8, 0xD9, 0xE3),
        ["Accent"] = Color.FromRgb(0x5E, 0x8F, 0xE3),
        ["AccentLight"] = Color.FromRgb(0xC4, 0xD8, 0xF6),
        ["Track"] = Color.FromRgb(0xE6, 0xDC, 0xE5),
        ["Success"] = Color.FromRgb(0x1A, 0x5B, 0x61),
        ["Peach"] = Color.FromRgb(0xF5, 0xC9, 0x9D),
        ["Lavender"] = Color.FromRgb(0xA2, 0x9A, 0xE9)
    };

    private static readonly IReadOnlyDictionary<string, Color> Dark = new Dictionary<string, Color>
    {
        ["WindowBg"] = Color.FromRgb(0x13, 0x1D, 0x36),
        ["ContentBg"] = Color.FromRgb(0x18, 0x27, 0x48),
        ["ContentPanelBg"] = Color.FromRgb(0x18, 0x27, 0x48),
        ["HeaderBg"] = Color.FromRgb(0x1B, 0x2D, 0x58),
        ["SidebarBg"] = Color.FromRgb(0x11, 0x1D, 0x39),
        ["SidebarSelected"] = Color.FromRgb(0x31, 0x4D, 0x86),
        ["BadgeBlue"] = Color.FromRgb(0x27, 0x39, 0x58),
        ["BadgePeach"] = Color.FromRgb(0x48, 0x33, 0x35),
        ["CardBg"] = Color.FromRgb(0x20, 0x31, 0x54),
        ["InputBg"] = Color.FromRgb(0x1A, 0x2A, 0x4A),
        ["SoftBg"] = Color.FromRgb(0x27, 0x31, 0x4F),
        ["TextPrimary"] = Color.FromRgb(0xF2, 0xF5, 0xFF),
        ["TextMuted"] = Color.FromRgb(0xCA, 0xD4, 0xED),
        ["TextOnDark"] = Colors.White,
        ["TextOnAccent"] = Color.FromRgb(0x14, 0x22, 0x3D),
        ["BorderColor"] = Color.FromRgb(0x3C, 0x4C, 0x70),
        ["Accent"] = Color.FromRgb(0x5E, 0x8F, 0xE3),
        ["AccentLight"] = Color.FromRgb(0xC4, 0xD8, 0xF6),
        ["Track"] = Color.FromRgb(0x3C, 0x4A, 0x68),
        ["Success"] = Color.FromRgb(0xA5, 0xDE, 0xDA),
        ["Peach"] = Color.FromRgb(0xF5, 0xC9, 0x9D),
        ["Lavender"] = Color.FromRgb(0xB6, 0xAE, 0xFF)
    };

    public static string CurrentTheme { get; private set; } = "light";

    public static void Apply(string? theme)
    {
        CurrentTheme = string.Equals(theme, "dark", StringComparison.OrdinalIgnoreCase) ? "dark" : "light";
        var app = Application.Current;
        if (app is null) return;
        var palette = CurrentTheme == "dark" ? Dark : Light;
        foreach (var item in palette)
            app.Resources[item.Key] = new SolidColorBrush(item.Value);
    }
}
