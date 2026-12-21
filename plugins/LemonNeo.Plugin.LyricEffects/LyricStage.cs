using Avalonia;
using Avalonia.Media;
using Avalonia.Rendering.SceneGraph;
using Avalonia.Skia;
using LemonNeo.Core.Lyrics;
using LemonNeo.Desktop.Abstractions.Lyrics;
using LemonNeo.Plugin.LyricEffects.Folia;
using LemonNeo.Plugin.LyricEffects.Folia.Scenes;
using SkiaSharp;

namespace LemonNeo.Plugin.LyricEffects;

/// <summary>
/// Owns one rebuilt Folia scene. The presenter remains the only playback clock; this class analyses the borrowed
/// spectrum, snapshots one immutable frame, asks the scene for its paint work and hands a Skia draw operation to
/// Avalonia. The scene cache is never mutated while a queued draw operation can still be reading it.
/// </summary>
internal sealed class LyricStage : ILyricEffectRenderer
{
    private readonly IFoliaScene _scene;
    private readonly FoliaAudioAnalyzer _audio = new();
    private readonly FoliaPaletteProvider _palettes = new();

    public LyricStage(Style selected)
    {
        _scene = selected switch
        {
            Style.Radiance => new ClassicScene(),
            Style.Impressions => new CadenzaScene(),
            Style.Steps => new PartitaScene(),
            Style.Confession => new TiltScene(),
            Style.Orbit => new CladdaghScene(),
            Style.Spotlight => new LumiereScene(),
            Style.Tuning => new TuneScene(),
            Style.Clock => new PendoloScene(),
            _ => new StillScene()
        };
    }

    public void Render(DrawingContext context, in LyricEffectFrame source, ReadOnlySpan<float> spectrum,
        List<(Rect Area, int Index)> targets)
    {
        var palette = _palettes.Get(in source);
        var audio = _audio.Analyze(spectrum, in source);
        var line = source.Line;
        var start = (double)(line.EffectiveStartTimeMs ?? source.LineStartTimeMs ?? 0);
        var next = source.Index + 1 < source.Lines.Count
            ? source.Lines[source.Index + 1].EffectiveStartTimeMs
            : null;
        var end = (double)(line.EffectiveEndTimeMs ?? source.LineEndTimeMs ?? next ??
            (int)Math.Round(start + Math.Max(2400, (line.Text?.Length ?? 0) * 210d)));
        if (end <= start) end = start + Math.Max(1800, (line.Text?.Length ?? 0) * 180d);
        var elapsed = source.PositionMs - start;
        var progress = source.LineProgress is { } explicitProgress
            ? explicitProgress
            : Math.Clamp(elapsed / Math.Max(1, end - start), 0, 1);
        var boundary = next is { } nextStart && nextStart > start ? nextStart : end;
        var enter = FoliaMath.EaseOutCubic(FoliaMath.Clamp01((float)(elapsed / 560d)));
        var exit = FoliaMath.Smooth(FoliaMath.Clamp01((float)((source.PositionMs - (boundary - 380)) / 380d)));
        var seed = StableSeed(source.Lines);
        var frame = new FoliaFrame(source, palette, audio, source.PositionMs / 1000d, elapsed, end - start,
            (float)progress, enter, (float)exit, seed);
        var art = _scene.Prepare(in frame, targets);
        context.Custom(new FoliaDrawOperation(art, frame));
    }

    public void Dispose() => _scene.Dispose();

    private static int StableSeed(IReadOnlyList<LyricsLine> lines)
    {
        unchecked
        {
            uint hash = 2166136261u;
            var limit = Math.Min(lines.Count, 4);
            for (var n = 0; n < limit; n++)
            {
                var text = lines[n].Text;
                for (var i = 0; i < text.Length; i++) hash = (hash ^ text[i]) * 16777619u;
                hash = (hash ^ 0x1f) * 16777619u;
            }

            return (int)(hash & 0x7FFFFFFF);
        }
    }

    private sealed class FoliaDrawOperation(FoliaArt art, FoliaFrame frame) : ICustomDrawOperation
    {
        public Rect Bounds => new(frame.Source.Size);
        public bool HitTest(Point point) => false;
        public bool Equals(ICustomDrawOperation? other) => false;
        public void Dispose()
        {
        }

        public void Render(ImmediateDrawingContext context)
        {
            if (context.TryGetFeature<ISkiaSharpApiLeaseFeature>() is not { } feature) return;
            using var lease = feature.Lease();
            var canvas = lease.SkCanvas;
            canvas.Save();
            try
            {
                canvas.ClipRect(SKRect.Create(frame.W, frame.H));
                art.Paint(canvas, in frame);
            }
            finally
            {
                canvas.Restore();
            }
        }
    }
}
