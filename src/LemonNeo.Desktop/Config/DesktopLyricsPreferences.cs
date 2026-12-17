namespace LemonNeo.Desktop.Config;

public enum LyricDisplayMode
{
    Horizontal,
    Vertical
}

public sealed record DesktopLyricsPreferences(
    bool IsEnabled = false,
    int LineCount = 2,
    double FontSize = DesktopLyricsPreferences.DefaultFontSize,
    bool ShowRomanization = true,
    bool ShowTranslation = true,
    double WindowWidth = 760,
    double WindowHeight = 300,
    int? WindowX = null,
    int? WindowY = null,
    LyricDisplayMode DisplayMode = LyricDisplayMode.Horizontal,
    string LyricFontFamilies = "",
    double ToolbarSize = DesktopLyricsPreferences.DefaultToolbarSize,
    double? WindowScale = null)
{
    public const double DefaultFontSize = 28;
    public const double MinimumFontSize = 16;
    public const double MaximumFontSize = 100;
    public const double DefaultToolbarSize = 20;
    public const double MinimumToolbarSize = 16;
    public const double MaximumToolbarSize = 40;

    internal static double NormalizeFontSize(double size) => double.IsFinite(size)
        ? Math.Clamp(Math.Round(size), MinimumFontSize, MaximumFontSize)
        : DefaultFontSize;

    // Older preview builds saved a base size and a separate window zoom.
    internal DesktopLyricsPreferences NormalizeFont() => this with
    {
        FontSize = NormalizeFontSize(FontSize * (WindowScale is > 0 and < double.PositiveInfinity ? WindowScale.Value : 1)),
        WindowScale = null
    };

    internal static double NormalizeToolbarSize(double size) => double.IsFinite(size)
        ? Math.Clamp(Math.Round(size), MinimumToolbarSize, MaximumToolbarSize)
        : DefaultToolbarSize;
}
