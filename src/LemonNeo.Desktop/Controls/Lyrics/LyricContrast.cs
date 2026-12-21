using Avalonia.Media;
using Avalonia.Media.Immutable;
using LemonNeo.Desktop.Utils;

namespace LemonNeo.Desktop.Controls.Lyrics;

/// <summary>Local reading surface only. Never adjusts shared theme or desktop lyric brushes.</summary>
internal static class LyricContrast
{
    private static readonly IBrush DarkText = new ImmutableSolidColorBrush(Color.Parse("#DAFFFFFF"));
    private static readonly IBrush LightText = new ImmutableSolidColorBrush(Color.Parse("#DA000000"));

    public static IBrush Text(bool dark) => dark ? DarkText : LightText;

    // An artwork highlight can cross any reading position. Bound its worst case in
    // sRGB after both row and translation opacity, not from the cover's mean luma.
    internal static Color Backing(bool dark, Color background)
    {
        var ink = dark ? Colors.White : Colors.Black;
        var paper = dark ? Colors.Black : Colors.White;
        for (byte step = 0; step <= 20; step++)
        {
            var opacity = step / 20d;
            var behind = ThemePalette.Mix(background, paper, opacity);
            var glyph = ThemePalette.Mix(behind, ink, 218 / 255d * .92 * .96);
            if (ThemePalette.Contrast(glyph, behind) >= 5)
                return Color.FromArgb((byte)Math.Round(255 * opacity), paper.R, paper.G, paper.B);
        }
        return paper;
    }
}
