namespace LemonNeo.Desktop.Config;

public enum LyricAlignment
{
    Center,
    Left
}

public sealed record LyricsPreferences(
    double FontSize = 24,
    bool ShowRomanization = true,
    bool ShowTranslation = true,
    LyricAlignment Alignment = LyricAlignment.Center,
    bool Bold = false,
    string LyricFontFamilies = "",
    int AnimationStyle = 0,
    string? AnimationPlugin = null);

// A separate settings entity, using the same display options as the scrolling lyrics.
public sealed record LyricEffectsPreferences(LyricsPreferences? Display = null);
