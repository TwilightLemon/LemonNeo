using System.Globalization;
using Avalonia;
using Avalonia.Media;
using LemonNeo.Abstractions.Plugins;
using LemonNeo.Core.Lyrics;

namespace LemonNeo.Desktop.Abstractions.Lyrics;

/// <summary>Desktop extension discovered after the standard plugin initialization has succeeded.</summary>
public interface ILyricEffectPlugin : ILemonPlugin
{
    IReadOnlyList<LyricEffect> GetEffects(CultureInfo culture);
}

/// <summary>IDs are positive and stable within the plugin. Zero is reserved for the host's classic view.</summary>
public sealed record LyricEffect(
    int Id, string Name, Func<ILyricEffectRenderer> CreateRenderer,
    bool StartsGroup = false, bool IsStatic = false);

/// <summary>One instance per active view. Only use the borrowed artwork, spectrum and targets during Render.</summary>
public interface ILyricEffectRenderer : IDisposable
{
    void Render(DrawingContext context, in LyricEffectFrame frame, ReadOnlySpan<float> spectrum,
        List<(Rect Area, int Index)> targets);
}

/// <summary>
/// Document row indices match hit targets. PositionMs is in the same time base as the lyrics.
/// Ink/Accent/Canvas are the active theme's text, accent and canvas colours (opaque). ArtworkData is the encoded
/// cover, if any, for palette extraction without touching the borrowed artwork image outside Render.
/// </summary>
public readonly record struct LyricEffectFrame(
    IReadOnlyList<LyricsLine> Lines, int Index, double PositionMs,
    int? LineStartTimeMs, int? LineEndTimeMs, double? LineProgress, string? Romanization, string? Translation,
    IReadOnlySet<(int Start, int End)>? RomanizedIntervals, double LongWordDurationMultiplier,
    Size Size, Typeface Font, double FontSize, TextAlignment Alignment,
    bool Immersive, bool ReduceMotion, bool Dark, bool MeshEnabled, Color ReadingTint, IImage? Artwork,
    Color Ink, Color Accent, Color Canvas, ReadOnlyMemory<byte> ArtworkData)
{
    public LyricsLine Line => Lines[Index];
}
