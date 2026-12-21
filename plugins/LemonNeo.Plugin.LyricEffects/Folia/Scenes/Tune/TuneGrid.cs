using System.Runtime.InteropServices;
using SkiaSharp;

namespace LemonNeo.Plugin.LyricEffects.Folia.Scenes.Tune;

/// <summary>Small deterministic fields anchored to integer cell coordinates, so scenery stays put while the camera pans.</summary>
internal static class TuneNoise
{
    public static float Hash(int x, int y, int seed) => FoliaMath.Hash(x + seed * 31, y + seed * 17);

    public static float Signed(int x, int y, int seed) => Hash(x, y, seed) * 2 - 1;

    /// <summary>Smooth value noise in [0, 1] over the real line.</summary>
    public static float Terrain(float x, int seed)
    {
        var i = (int)MathF.Floor(x);
        var f = x - i;
        var a = FoliaMath.Hash(i, seed);
        var b = FoliaMath.Hash(i + 1, seed);
        return a + (b - a) * f * f * (3 - 2 * f);
    }
}

/// <summary>
/// One frame of the Tune character world: a text cell per screen cell with its glyph, brightness and colour role.
/// Scenery modules print into it through glyphs and whole-cell blocks; the rasterizer turns it into crisp pixels.
/// </summary>
internal sealed class TuneGrid
{
    public readonly int Cols;
    public readonly int Rows;
    public readonly int Floor;
    public readonly int Horizon;

    private readonly byte[] _glyph;
    private readonly byte[] _light;
    private readonly byte[] _tint;

    public TuneGrid(int cols, int rows)
    {
        Cols = Math.Max(8, cols);
        Rows = Math.Max(8, rows);
        Floor = (int)MathF.Floor(Rows * .74f);
        Horizon = (int)MathF.Floor(Rows * .56f);
        var size = Cols * Rows;
        _glyph = new byte[size];
        _light = new byte[size];
        _tint = new byte[size];
    }

    public void Clear()
    {
        Array.Clear(_glyph);
        Array.Clear(_light);
        Array.Clear(_tint);
    }

    public bool InBounds(int x, int y) => (uint)x < (uint)Cols && (uint)y < (uint)Rows;

    public byte GlyphAt(int x, int y) => (uint)x < (uint)Cols && (uint)y < (uint)Rows ? _glyph[y * Cols + x] : TuneAtlas.Empty;

    public int TintAt(int x, int y) => (uint)x < (uint)Cols && (uint)y < (uint)Rows ? _tint[y * Cols + x] : 0;

    public float LightAt(int x, int y) => (uint)x < (uint)Cols && (uint)y < (uint)Rows ? _light[y * Cols + x] / 255f : 0;

    public void CopyCell(TuneGrid source, int x, int y)
    {
        if (!InBounds(x, y)) return;
        var index = y * Cols + x;
        _glyph[index] = source._glyph[index];
        _light[index] = source._light[index];
        _tint[index] = source._tint[index];
    }

    public void Set(int x, int y, byte glyph, float light, TuneTint tint = TuneTint.Ink)
    {
        if ((uint)x >= (uint)Cols || (uint)y >= (uint)Rows) return;
        var index = y * Cols + x;
        if (light <= .004f)
        {
            _glyph[index] = TuneAtlas.Empty;
            _light[index] = 0;
            return;
        }

        _glyph[index] = glyph;
        _light[index] = (byte)Math.Clamp((int)MathF.Round(MathF.Min(1f, light) * 255f), 1, 255);
        _tint[index] = (byte)tint;
    }

    public void ClearCell(int x, int y)
    {
        if ((uint)x >= (uint)Cols || (uint)y >= (uint)Rows) return;
        var index = y * Cols + x;
        _glyph[index] = 0;
        _light[index] = 0;
    }

    public void Put(int x, int y, char c, float light, TuneTint tint = TuneTint.Ink)
    {
        var glyph = TuneAtlas.Id(c);
        if (glyph == TuneAtlas.Empty) return;
        Set(x, y, glyph, light, tint);
    }

    public void Block(int x, int y, byte block, float light, TuneTint tint = TuneTint.Ink) => Set(x, y, block, light, tint);

    /// <summary>Print one row of ASCII/block characters; spaces stay transparent.</summary>
    public void Text(int x, int y, string row, float light, TuneTint tint = TuneTint.Ink)
    {
        if (row.Length == 0) return;
        for (var i = 0; i < row.Length; i++)
        {
            var c = row[i];
            if (c == ' ') continue;
            Put(x + i, y, c, light, tint);
        }
    }

    /// <summary>Print a block of rows downward from <paramref name="top"/>; spaces stay transparent.</summary>
    public void Art(int x, int top, params string[] rows) => Art(x, top, rows, .72f, TuneTint.Ink);

    public void Art(int x, int top, string[] rows, float light, TuneTint tint)
    {
        for (var r = 0; r < rows.Length; r++) Text(x, top + r, rows[r], light, tint);
    }

    public void Fill(int x0, int y0, int x1, int y1, byte glyph, float light, TuneTint tint)
    {
        var ax = Math.Max(0, x0);
        var ay = Math.Max(0, y0);
        var bx = Math.Min(Cols, x1);
        var by = Math.Min(Rows, y1);
        for (var y = ay; y < by; y++)
        for (var x = ax; x < bx; x++)
            Set(x, y, glyph, light, tint);
    }

    public void Frame(int x0, int y0, int x1, int y1, float light, TuneTint tint, byte vertical = TuneAtlas.Empty,
        byte horizontal = TuneAtlas.Empty)
    {
        // Inclusive bounds; used for window panes, signboards and picture frames.
        for (var x = x0; x <= x1; x++)
        {
            if (x == x0 || x == x1) Set(x, y0, vertical != TuneAtlas.Empty ? vertical : TuneAtlas.Id('+'), light, tint);
            else Set(x, y0, horizontal != TuneAtlas.Empty ? horizontal : TuneAtlas.Id('-'), light, tint);
            if (x == x0 || x == x1) Set(x, y1, vertical != TuneAtlas.Empty ? vertical : TuneAtlas.Id('+'), light, tint);
            else Set(x, y1, horizontal != TuneAtlas.Empty ? horizontal : TuneAtlas.Id('-'), light, tint);
        }

        for (var y = y0 + 1; y < y1; y++)
        {
            Set(x0, y, vertical != TuneAtlas.Empty ? vertical : TuneAtlas.Id('|'), light, tint);
            Set(x1, y, vertical != TuneAtlas.Empty ? vertical : TuneAtlas.Id('|'), light, tint);
        }
    }

    public int Cell(int x, int y) => y * Cols + x;
}

/// <summary>
/// Turns a cell grid into an RGBA world bitmap at six by twelve pixels per cell, then stretches it across the stage
/// with nearest-neighbour sampling. The bitmap is private scratch of one art object and is rewritten completely on
/// every paint, so the immutable layout it belongs to can be painted asynchronously without sharing state.
/// </summary>
internal sealed class TuneRaster : IDisposable
{
    private readonly SKBitmap _bitmap;
    private readonly int _width;
    private readonly int _height;

    public TuneRaster(int cols, int rows)
    {
        _width = cols * TuneAtlas.CellW;
        _height = rows * TuneAtlas.CellH;
        _bitmap = new SKBitmap(new SKImageInfo(_width, _height, SKColorType.Rgba8888, SKAlphaType.Opaque));
    }

    public int Width => _width;
    public int Height => _height;

    public void Render(TuneGrid grid, TuneTints tints, in FoliaPalette palette, byte[]? clear)
    {
        var cols = grid.Cols;
        var rows = grid.Rows;
        if (cols * TuneAtlas.CellW != _width || rows * TuneAtlas.CellH != _height) return;
        var pixels = MemoryMarshal.Cast<byte, uint>(_bitmap.GetPixelSpan());
        var stride = _bitmap.RowBytes / sizeof(uint);
        if (stride < _width || pixels.Length < stride * _height) return;
        var paper = palette.Paper;
        var pr = (int)paper.Red;
        var pg = (int)paper.Green;
        var pb = (int)paper.Blue;
        var background = (uint)pr | ((uint)pg << 8) | ((uint)pb << 16) | 0xFF000000u;
        pixels.Fill(background);

        var masks = TuneAtlas.Masks;
        var glyphCount = masks.Length / TuneAtlas.CellH;
        for (var y = 0; y < rows; y++)
        {
            var rowBase = y * cols;
            var pyBase = y * TuneAtlas.CellH * stride;
            for (var x = 0; x < cols; x++)
            {
                var index = rowBase + x;
                var glyph = grid.GlyphAt(x, y);
                if (glyph == TuneAtlas.Empty || glyph >= glyphCount ||
                    (clear is not null && index < clear.Length && clear[index] != 0)) continue;
                var light = grid.LightAt(x, y);
                if (light <= .003f) continue;
                // The world is atmosphere, not the headline: keep the cell art present but let the pixel lyric
                // banners and the character sit clearly in front of it.
                // A gamma-ish compression quietens the dense stipple field while keeping moons, windows and
                // other genuinely bright landmarks visible.
                light = MathF.Pow(light, 1.65f) * (palette.Light ? .80f : .62f);
                var tint = tints.Get((TuneTint)grid.TintAt(x, y));
                var r = (int)(pr + (tint.Red - pr) * light + .5f);
                var g = (int)(pg + (tint.Green - pg) * light + .5f);
                var b = (int)(pb + (tint.Blue - pb) * light + .5f);
                var color = (uint)r | ((uint)g << 8) | ((uint)b << 16) | 0xFF000000u;
                var maskBase = glyph * TuneAtlas.CellH;
                var pxBase = pyBase + x * TuneAtlas.CellW;
                for (var sub = 0; sub < TuneAtlas.CellH; sub++)
                {
                    var mask = masks[maskBase + sub];
                    if (mask == 0) continue;
                    var offset = pxBase + sub * stride;
                    if ((mask & 0x01) != 0) pixels[offset] = color;
                    if ((mask & 0x02) != 0) pixels[offset + 1] = color;
                    if ((mask & 0x04) != 0) pixels[offset + 2] = color;
                    if ((mask & 0x08) != 0) pixels[offset + 3] = color;
                    if ((mask & 0x10) != 0) pixels[offset + 4] = color;
                    if ((mask & 0x20) != 0) pixels[offset + 5] = color;
                }
            }
        }
    }

    public void Draw(SKCanvas canvas, float width, float height)
    {
        using var paint = new SKPaint { IsAntialias = false };
        canvas.DrawBitmap(_bitmap, new SKRect(0, 0, _width, _height), new SKRect(0, 0, width, height), paint);
    }

    // The bitmap is referenced by queued compositor draws. Do not free it eagerly; GC finalization is the safe path.
    public void Dispose()
    {
    }
}
