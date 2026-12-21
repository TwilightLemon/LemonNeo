using Avalonia;
using Avalonia.Media;
using SkiaSharp;

namespace LemonNeo.Plugin.LyricEffects.Folia.Scenes;

/// <summary>
/// 时计 / Pendolo, the clockwork lyric stage. An escapement wheel bleeds in from the left: a glassy watch face with
/// drifting aurora, constellations and faint hands, wrapped in the toothed escapement gear, a spoked wheel, orbiting
/// planets, a breathing balance wheel with hairspring and a meshing transmission / seconds gear train at the bottom.
/// Gauges and a focal pointer frame the active lyric on the right (or below the dial on square stages); adjacent lines
/// ride the lyric ring around the dial and gently fan out. Lyrics sweep glyph by glyph from with the shared timing
/// envelope, and bass / beat drive the hub flare, the expanding halo-shockwave that lights dials and gears, and sparks.
/// </summary>
internal sealed class PendoloScene : IFoliaScene
{
    private PendoloArt? _art;
    private PendoloKey _key;

    public FoliaArt Prepare(in FoliaFrame frame, List<(Rect Area, int Index)> targets)
    {
        var key = PendoloKey.Create(in frame);
        if (_art is null || key != _key)
        {
            _art = new PendoloArt(in frame);
            _key = key;
        }

        targets.Add((_art.Hit, frame.Index));
        return _art;
    }

    public void Dispose()
    {
        _art?.Dispose();
        _art = null;
    }
}

/// <summary>Everything the clockwork and the lyric layout must be rebuilt for; purely cosmetic fields stay out.</summary>
internal readonly record struct PendoloKey(
    int Index,
    string Text,
    string Font,
    int Weight,
    int Style,
    int Width,
    int Height,
    bool Immersive,
    bool Dark,
    string? Translation,
    string? Romanization,
    int NeighborHash,
    long StartMs,
    long EndMs)
{
    public static PendoloKey Create(in FoliaFrame frame)
    {
        unchecked
        {
            uint hash = 2166136261u;
            var lines = frame.Source.Lines;
            var from = Math.Max(0, frame.Index - 5);
            var to = Math.Min(lines.Count - 1, frame.Index + 5);
            for (var k = from; k <= to; k++)
            {
                var line = lines[k];
                hash = Mix(hash, line.Text);
                if (line.Translations is { Count: > 0 } translations)
                {
                    foreach (var value in translations.Values)
                    {
                        hash = Mix(hash, value);
                        break;
                    }
                }

                hash = Mix(hash, line.Romanization);
                if (k == frame.Index && line.Words is { Count: > 0 } words)
                {
                    foreach (var word in words)
                    {
                        hash = Mix(hash, word.Text);
                        hash = (hash ^ (uint)word.StartTimeMs) * 16777619u;
                        hash = (hash ^ (uint)word.EndTimeMs) * 16777619u;
                    }
                }
            }

            var start = (long)(double)(lines[frame.Index].EffectiveStartTimeMs ?? frame.Source.LineStartTimeMs ?? 0);
            var end = (long)(double)(lines[frame.Index].EffectiveEndTimeMs ?? frame.Source.LineEndTimeMs ?? 0);
            return new PendoloKey(frame.Index, frame.Text, frame.Typeface.FontFamily.Name, (int)frame.Typeface.Weight,
                (int)frame.Typeface.Style, (int)MathF.Round(frame.W), (int)MathF.Round(frame.H), frame.Immersive, frame.Dark,
                frame.Translation, frame.Romanization, (int)hash, start, end);
        }
    }

    private static uint Mix(uint hash, string? text)
    {
        if (string.IsNullOrEmpty(text)) return (hash ^ 0x9e3779b9u) * 16777619u;
        foreach (var c in text) hash = (hash ^ c) * 16777619u;
        return (hash ^ 0x1fu) * 16777619u;
    }
}

internal sealed partial class PendoloArt : FoliaArt
{
    private readonly PendoloLayout _layout;
    private readonly PendoloAnchors _anchors;
    private readonly Typeface _typeface;
    private readonly int _seed;
    private readonly PendoloGearKit _gearKit;
    private FoliaText? _captionFont;
    private FoliaText? _microFont;
    private SKImage? _artwork;

    public PendoloArt(in FoliaFrame frame)
    {
        _layout = PendoloLayout.Resolve(frame.W, frame.H);
        _anchors = PendoloAnchors.From(in _layout);
        _typeface = frame.Typeface;
        _seed = frame.Seed;
        _gearKit = new PendoloGearKit(in _layout, in _anchors);
        var r = _layout.Radius;
        _captionFont = new FoliaText(_typeface, Math.Clamp(r * 0.038f, 7.5f, 12f), FontWeight.Normal);
        _microFont = new FoliaText(_typeface, Math.Clamp(r * 0.030f, 6.5f, 10f), FontWeight.Normal);
        BuildAtmosphere(frame.Seed);
        DecodeArtwork(in frame);
        BuildLyrics(in frame);
    }

    private void DecodeArtwork(in FoliaFrame frame)
    {
        var data = frame.Source.ArtworkData;
        if (data.IsEmpty) return;
        try
        {
            using var bitmap = SKBitmap.Decode(data.Span);
            if (bitmap is not null && bitmap.Width > 1 && bitmap.Height > 1)
                _artwork = SKImage.FromBitmap(bitmap);
        }
        catch
        {
            _artwork = null;
        }
    }

    public override void Paint(SKCanvas canvas, in FoliaFrame frame)
    {
        var beat = PendoloBeat.Resolve(in frame, _layout.Radius, _layout.MaxWaveReach);
        var motion = PendoloMotion.Resolve(in frame, in beat, _layout.Radius);

        PaintBackdrop(canvas, frame, beat, motion);

        // The clockwork and the lyric share the tiny beat tremor; the atmosphere and vignette stay rock steady.
        canvas.Save();
        canvas.Translate(motion.ShakeX, motion.ShakeY);
        PaintClockwork(canvas, frame, beat, motion);
        PaintWaveUnder(canvas, frame, beat, motion);
        PaintLyrics(canvas, frame, beat, motion);
        PaintWaveOver(canvas, frame, beat, motion);
        canvas.Restore();

        PaintVignette(canvas, frame);
    }

    public override void Dispose()
    {
        _gearKit.Dispose();
        // _artwork and the fonts stay alive until queued compositor frames release this art; GC reclaims them.
        _activeFont?.Dispose();
        _roman?.Font?.Dispose();
        _trans?.Font?.Dispose();
        _ringFont?.Dispose();
        _ringAuxFont?.Dispose();
        _captionFont?.Dispose();
        _microFont?.Dispose();
    }
}
