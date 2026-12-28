using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using LemonNeo.Desktop.Abstractions.Lyrics;

namespace LemonNeo.Desktop.Controls.Lyrics;

/// <summary>Retains rasterized glyphs and halos; playback only changes compositor properties.</summary>
internal sealed class LyricWordAnimation : Control, IDisposable
{
    private const int AtlasSize = 2048;
    private readonly List<RenderTargetBitmap> _atlases = [];
    private readonly Word[] _words;
    private readonly double _fontSize;
    private readonly bool _vertical;
    private readonly TranslateTransform _origin = new();
    public double RenderScaling { get; }

    public LyricWordAnimation(LyricAnimationTiming[] timing, List<LyricGlyphFragment>[] fragments, double fontSize,
        double renderScaling, bool vertical, IBrush? normalBrush, IBrush? reachedBrush)
    {
        _fontSize = fontSize;
        _vertical = vertical;
        RenderScaling = renderScaling;
        RenderTransform = _origin;
        IsHitTestVisible = false;
        UseLayoutRounding = false;

        var cells = new List<Cell>();
        var pages = new List<(List<Cell> Cells, PixelSize Size)>();
        var x = 0;
        var y = 0;
        var rowHeight = 0;
        var atlasWidth = 1;
        var padding = Math.Ceiling(fontSize * .36 * renderScaling) / renderScaling;
        // Scale all letters around the same point, with a separate pivot on each
        // wrapped line. The atlas includes padding, so its center is not a text pivot.
        var pivots = new Dictionary<(int WordStart, double Line), Rect>();
        for (var i = 0; i < timing.Length; i++)
        {
            if (!timing[i].IsEmphasized) continue;
            foreach (var fragment in fragments[i])
            {
                var key = PivotKey(timing[i], fragment.Bounds);
                pivots[key] = pivots.TryGetValue(key, out var bounds) ? bounds.Union(fragment.Bounds) : fragment.Bounds;
            }
        }

        (int, double) PivotKey(LyricAnimationTiming item, Rect bounds) =>
            (item.WordStart, vertical ? bounds.X : bounds.Y);

        _words = new Word[timing.Length];
        for (var i = 0; i < timing.Length; i++)
        {
            var transform = new MatrixTransform();
            var pieces = new List<Piece>();
            foreach (var fragment in fragments[i])
            foreach (var bound in TileBounds(fragment.RasterBounds, AtlasSize / renderScaling - padding * 2))
            {
                if (bound.Width <= 0 || bound.Height <= 0) continue;
                var width = (int)Math.Ceiling((bound.Width + padding * 2) * renderScaling);
                var height = (int)Math.Ceiling((bound.Height + padding * 2) * renderScaling);
                var destination = new Rect(bound.X - padding, bound.Y - padding,
                    width / renderScaling, height / renderScaling);
                var pivot = RelativePoint.TopLeft;
                if (timing[i].IsEmphasized)
                {
                    var center = pivots[PivotKey(timing[i], fragment.Bounds)].Center;
                    pivot = new RelativePoint(center.X - destination.X, center.Y - destination.Y, RelativeUnit.Absolute);
                }
                Allocate(false, false);
                var reached = reachedBrush is null ? null : Allocate(true, false);
                var glow = timing[i].IsEmphasized && reachedBrush is not null ? Allocate(true, true) : null;
                pieces.Add(new Piece(bound, destination, fragment.Reverse, reached, glow));

                CachedGlyph Allocate(bool highlighted, bool blurred)
                {
                    if (x > 0 && x + width > AtlasSize)
                    {
                        x = 0;
                        y += rowHeight;
                        rowHeight = 0;
                    }
                    if (y + height > AtlasSize)
                    {
                        pages.Add((cells, new PixelSize(atlasWidth, y + rowHeight)));
                        cells = [];
                        x = y = rowHeight = 0;
                        atlasWidth = 1;
                    }
                    var source = new Rect(x, y, width, height);
                    var glyph = new CachedGlyph(source, destination)
                        {
                            RenderTransform = transform, RenderTransformOrigin = pivot,
                            UseLayoutRounding = false, IsHitTestVisible = false
                        };
                    cells.Add(new Cell(glyph, bound, fragment, highlighted, blurred));
                    x += width;
                    rowHeight = Math.Max(rowHeight, height);
                    atlasWidth = Math.Max(atlasWidth, x);
                    return glyph;
                }
            }
            _words[i] = new Word(timing[i], transform, pieces.ToArray(),
                pieces.Sum(piece => vertical ? piece.Bounds.Height : piece.Bounds.Width));
        }

        pages.Add((cells, new PixelSize(atlasWidth, Math.Max(1, y + rowHeight))));
        try
        {
            var blur = new BlurEffect { Radius = fontSize * .30 };
            foreach (var page in pages)
            {
                // Atlas coordinates are pixels. Keep its public image size in the same units for
                // both immediate and compositor image drawing; supersample via the drawing transform.
                var atlas = new RenderTargetBitmap(page.Size);
                _atlases.Add(atlas);
                using var context = atlas.CreateDrawingContext();
                using var scale = context.PushTransform(Matrix.CreateScale(renderScaling, renderScaling));
                using var textOptions = context.PushTextOptions(new TextOptions { TextRenderingMode = TextRenderingMode.Antialias });
                foreach (var cell in page.Cells)
                {
                    var glyph = cell.Glyph;
                    var tile = new Rect(glyph.Source.X / renderScaling, glyph.Source.Y / renderScaling,
                        glyph.Source.Width / renderScaling, glyph.Source.Height / renderScaling);
                    using (context.PushClip(tile))
                    using (context.PushTransform(Matrix.CreateTranslation(tile.X - glyph.Destination.X,
                               tile.Y - glyph.Destination.Y)))
                    {
                        if (cell.Blurred)
                        {
                            // Blur once, with transparent gutters so neighboring glyphs never bleed into the halo.
                            using (context.PushEffect(blur, cell.Bounds))
                            using (context.PushClip(cell.Bounds))
                                cell.Fragment.Draw(context, reachedBrush!);
                        }
                        else
                        {
                            using (context.PushClip(cell.Bounds))
                                cell.Fragment.Draw(context, cell.Highlighted ? reachedBrush : normalBrush);
                        }
                    }
                    glyph.Bitmap = atlas;
                }
            }
        }
        catch
        {
            Dispose();
            throw;
        }

        // Keep every halo behind the sharp text, including adjacent characters.
        foreach (var cell in pages.SelectMany(page => page.Cells).Where(cell => cell.Blurred)) VisualChildren.Add(cell.Glyph);
        foreach (var cell in pages.SelectMany(page => page.Cells).Where(cell => !cell.Blurred)) VisualChildren.Add(cell.Glyph);
    }

    private static IEnumerable<Rect> TileBounds(Rect bounds, double size)
    {
        // Long unwrapped words must not exceed the backend's texture size limit.
        for (var y = bounds.Y; y < bounds.Bottom; y += size)
        for (var x = bounds.X; x < bounds.Right; x += size)
            yield return new Rect(x, y, Math.Min(size, bounds.Right - x), Math.Min(size, bounds.Bottom - y));
    }

    public void SetOrigin(Point origin)
    {
        _origin.X = origin.X;
        _origin.Y = origin.Y;
    }

    public void UpdatePosition(double position)
    {
        foreach (var word in _words)
        {
            var timing = word.Timing;
            var (progress, lift, glow, scale) = timing.Sample(position);
            word.Transform.Matrix = new Matrix(scale, 0, 0, scale, 0, -_fontSize * lift);
            var edge = word.Extent * progress;
            // One feather crosses neighbouring glyphs without restarting at every
            // glyph edge. Taper it only at the ends of the sung interval.
            var feather = 0d;
            if (timing.IsEmphasized)
            {
                var speed = word.Extent / (timing.EndTimeMs - timing.StartTimeMs);
                var remaining = Math.Min(position - timing.SweepStartMs, timing.SweepEndMs - position);
                feather = Math.Clamp(speed * remaining, 0, .16 * _fontSize);
            }

            foreach (var piece in word.Pieces)
            {
                if (piece.Glow is { } halo) halo.Opacity = glow * .68;
                var extent = _vertical ? piece.Bounds.Height : piece.Bounds.Width;
                var local = edge;
                edge -= extent;
                if (piece.Reached is not { } reached) continue;
                reached.Opacity = local + feather > 0 ? 1 : 0;
                if (local + feather <= 0 || local - feather >= extent)
                {
                    reached.OpacityMask = null;
                    continue;
                }

                var opaque = timing.IsEmphasized ? local - feather : Math.Max(0, local * 1.3 - .30 * extent);
                var transparent = timing.IsEmphasized ? local + feather : Math.Min(extent, local * 1.3);
                var start = _vertical ? piece.Bounds.Y - piece.Destination.Y : piece.Bounds.X - piece.Destination.X;
                var size = _vertical ? piece.Destination.Height : piece.Destination.Width;
                if (piece.Reverse) start = size - start - extent;
                var endPoint = _vertical ? new RelativePoint(0, 1, RelativeUnit.Relative)
                    : new RelativePoint(1, 0, RelativeUnit.Relative);
                // Only fragments intersecting the gradient need a mask.
                reached.OpacityMask = new LinearGradientBrush
                {
                    StartPoint = piece.Reverse ? endPoint : RelativePoint.TopLeft,
                    EndPoint = piece.Reverse ? RelativePoint.TopLeft : endPoint,
                    GradientStops =
                    [
                        new GradientStop(Colors.White, (start + opaque) / size),
                        new GradientStop(Colors.Transparent, (start + transparent) / size)
                    ]
                };
            }
        }
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        foreach (var child in VisualChildren.OfType<CachedGlyph>()) child.Measure(child.Destination.Size);
        return default;
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        foreach (var child in VisualChildren.OfType<CachedGlyph>()) child.Arrange(child.Destination);
        return finalSize;
    }

    public void Dispose()
    {
        VisualChildren.Clear();
        foreach (var atlas in _atlases) atlas.Dispose();
        _atlases.Clear();
    }

    private sealed record Word(LyricAnimationTiming Timing, MatrixTransform Transform, Piece[] Pieces, double Extent);
    private sealed record Piece(Rect Bounds, Rect Destination, bool Reverse, CachedGlyph? Reached, CachedGlyph? Glow);
    private sealed record Cell(CachedGlyph Glyph, Rect Bounds, LyricGlyphFragment Fragment, bool Highlighted, bool Blurred);

    private sealed class CachedGlyph(Rect source, Rect destination) : Control
    {
        public Rect Source { get; } = source;
        public Rect Destination { get; } = destination;
        public RenderTargetBitmap? Bitmap { get; set; }

        public override void Render(DrawingContext context)
        {
            // Interpolating cached pixels also avoids Skia's quarter-pixel glyph-position quantization.
            using (context.PushRenderOptions(new RenderOptions { BitmapInterpolationMode = BitmapInterpolationMode.LowQuality }))
                context.DrawImage(Bitmap!, Source, new Rect(Bounds.Size));
        }

        protected override Size MeasureOverride(Size availableSize) => Destination.Size;
    }
}
