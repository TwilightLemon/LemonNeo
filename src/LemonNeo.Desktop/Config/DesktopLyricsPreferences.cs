namespace LemonNeo.Desktop.Config;

public enum LyricDisplayMode
{
    Horizontal,
    Vertical
}

public sealed record DesktopLyricsPreferences(
    bool IsEnabled = false,
    int LineCount = 2,
    double FontSize = 28,
    bool ShowRomanization = true,
    bool ShowTranslation = true,
    double WindowWidth = 760,
    double WindowHeight = 300,
    int? WindowX = null,
    int? WindowY = null,
    LyricDisplayMode DisplayMode = LyricDisplayMode.Horizontal,
    string LyricFontFamilies = "",
    double ToolbarSize = DesktopLyricsPreferences.DefaultToolbarSize)
{
    public const double DefaultToolbarSize = 20;
    public const double MinimumToolbarSize = 16;
    public const double MaximumToolbarSize = 40;

    internal static double NormalizeToolbarSize(double size) => double.IsFinite(size)
        ? Math.Clamp(Math.Round(size), MinimumToolbarSize, MaximumToolbarSize)
        : DefaultToolbarSize;
}
