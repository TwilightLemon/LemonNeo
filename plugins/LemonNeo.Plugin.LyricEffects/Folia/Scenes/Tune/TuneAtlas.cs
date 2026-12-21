using System.Buffers.Binary;
using System.Text;

namespace LemonNeo.Plugin.LyricEffects.Folia.Scenes.Tune;

/// <summary>
/// The tiny character-cell atlas of the Tune world: a hand-drawn 5x7 terminal alphabet plus a handful of block and
/// dither cells, each resolved to a 6x12 coverage mask. Everything the scenery prints goes through this table, so
/// the world stays crisp and never depends on a system font.
/// </summary>
internal static class TuneAtlas
{
    public const int CellW = 6;
    public const int CellH = 12;

    public const byte Empty = 0;
    public const byte Full = 1;
    public const byte TopHalf = 2;
    public const byte BottomHalf = 3;
    public const byte LeftHalf = 4;
    public const byte RightHalf = 5;
    public const byte Checker = 6;
    public const byte CheckerInv = 7;
    public const byte Dots = 8;
    public const byte Bars = 9;

    private static readonly Dictionary<char, byte> Lookup = new();
    private static readonly List<byte> Rows = new();

    public static byte[] Masks { get; private set; } = [];
    public static int GlyphCount { get; private set; }

    static TuneAtlas()
    {
        // Special block cells first, so the ids above are stable.
        Rows.Clear();
        AddMask(Full, _ => 0b111111);
        AddMask(TopHalf, row => row < 6 ? 0b111111 : 0);
        AddMask(BottomHalf, row => row >= 6 ? 0b111111 : 0);
        AddMask(LeftHalf, _ => 0b000111);
        AddMask(RightHalf, _ => 0b111000);
        AddMask(Checker, row => (row & 1) == 0 ? 0b010101 : 0b101010);
        AddMask(CheckerInv, row => (row & 1) == 0 ? 0b101010 : 0b010101);
        AddMask(Dots, row => (row % 4) switch { 1 => 0b010010, 3 => 0b100100, _ => 0 });
        AddMask(Bars, row => row is 2 or 3 or 8 or 9 ? 0b111111 : 0);

        Lookup['█'] = Full;
        Lookup['▀'] = TopHalf;
        Lookup['▄'] = BottomHalf;
        Lookup['▌'] = LeftHalf;
        Lookup['▐'] = RightHalf;
        Lookup['▒'] = Checker;
        Lookup['▓'] = CheckerInv;
        Lookup['░'] = Dots;
        Lookup['≡'] = Bars;

        Glyph('!', 2, "..#..", "..#..", "..#..", "..#..", "..#..", ".....", "..#..");
        Glyph('"', 2, ".#.#.", ".#.#.");
        Glyph('#', 2, ".#.#.", ".#.#.", "#####", ".#.#.", "#####", ".#.#.", ".#.#.");
        Glyph('$', 2, "..#..", ".####", "#.#..", ".###.", "..#.#", "####.", "..#..");
        Glyph('%', 2, "##..#", "##.#.", "...#.", "..#..", ".#...", ".#.##", "#..##");
        Glyph('&', 2, ".##..", "#..#.", "#.#..", ".#...", "#.#.#", "#..#.", ".##.#");
        Glyph('\'', 2, "..#..", "..#..");
        Glyph('(', 1, "...#.", "..#..", ".#...", ".#...", ".#...", ".#...", ".#...", "..#..", "...#.");
        Glyph(')', 1, ".#...", "..#..", "...#.", "...#.", "...#.", "...#.", "...#.", "..#..", ".#...");
        Glyph('*', 3, "..#..", "#.#.#", ".###.", "#.#.#", "..#..");
        Glyph('+', 4, "..#..", "..#..", "#####", "..#..", "..#..");
        Glyph(',', 9, "..#..", ".#...");
        Glyph('-', 6, "#####");
        Glyph('.', 9, "..#..");
        Glyph('/', 2, "....#", "....#", "...#.", "...#.", "..#..", "..#..", ".#...", ".#...", "#....");
        Glyph(':', 4, "..#..", ".....", ".....", "..#..");
        Glyph(';', 4, "..#..", ".....", "..#..", ".#...");
        Glyph('<', 4, "...#.", "..#..", ".#...", "..#..", "...#.");
        Glyph('=', 5, "#####", ".....", "#####");
        Glyph('>', 4, ".#...", "..#..", "...#.", "..#..", ".#...");
        Glyph('?', 2, ".###.", "#...#", "....#", "...#.", "..#..", ".....", "..#..");
        Glyph('@', 2, ".###.", "#...#", "#.###", "#.#.#", "#.###", "#....", ".###.");
        Glyph('A', 2, "..#..", ".#.#.", "#...#", "#...#", "#####", "#...#", "#...#");
        Glyph('B', 2, "####.", "#...#", "#...#", "####.", "#...#", "#...#", "####.");
        Glyph('C', 2, ".###.", "#...#", "#....", "#....", "#....", "#...#", ".###.");
        Glyph('D', 2, "####.", "#...#", "#...#", "#...#", "#...#", "#...#", "####.");
        Glyph('E', 2, "#####", "#....", "#....", "####.", "#....", "#....", "#####");
        Glyph('F', 2, "#####", "#....", "#....", "####.", "#....", "#....", "#....");
        Glyph('G', 2, ".###.", "#...#", "#....", "#.###", "#...#", "#...#", ".####");
        Glyph('H', 2, "#...#", "#...#", "#...#", "#####", "#...#", "#...#", "#...#");
        Glyph('I', 2, ".###.", "..#..", "..#..", "..#..", "..#..", "..#..", ".###.");
        Glyph('J', 2, "..###", "...#.", "...#.", "...#.", "...#.", "#..#.", ".##..");
        Glyph('K', 2, "#...#", "#..#.", "#.#..", "##...", "#.#..", "#..#.", "#...#");
        Glyph('L', 2, "#....", "#....", "#....", "#....", "#....", "#....", "#####");
        Glyph('M', 2, "#...#", "##.##", "#.#.#", "#.#.#", "#...#", "#...#", "#...#");
        Glyph('N', 2, "#...#", "##..#", "#.#.#", "#..##", "#...#", "#...#", "#...#");
        Glyph('O', 2, ".###.", "#...#", "#...#", "#...#", "#...#", "#...#", ".###.");
        Glyph('P', 2, "####.", "#...#", "#...#", "####.", "#....", "#....", "#....");
        Glyph('Q', 2, ".###.", "#...#", "#...#", "#...#", "#.#.#", "#..#.", ".##.#");
        Glyph('R', 2, "####.", "#...#", "#...#", "####.", "#.#..", "#..#.", "#...#");
        Glyph('S', 2, ".####", "#....", "#....", ".###.", "....#", "....#", "####.");
        Glyph('T', 2, "#####", "..#..", "..#..", "..#..", "..#..", "..#..", "..#..");
        Glyph('U', 2, "#...#", "#...#", "#...#", "#...#", "#...#", "#...#", ".###.");
        Glyph('V', 2, "#...#", "#...#", "#...#", "#...#", "#...#", ".#.#.", "..#..");
        Glyph('W', 2, "#...#", "#...#", "#...#", "#.#.#", "#.#.#", "#.#.#", ".#.#.");
        Glyph('X', 2, "#...#", "#...#", ".#.#.", "..#..", ".#.#.", "#...#", "#...#");
        Glyph('Y', 2, "#...#", "#...#", ".#.#.", "..#..", "..#..", "..#..", "..#..");
        Glyph('Z', 2, "#####", "....#", "...#.", "..#..", ".#...", "#....", "#####");
        Glyph('[', 2, ".###.", ".#...", ".#...", ".#...", ".#...", ".#...", ".###.");
        Glyph('\\', 2, "#....", "#....", ".#...", ".#...", "..#..", "..#..", "...#.", "...#.", "....#");
        Glyph(']', 2, ".###.", "...#.", "...#.", "...#.", "...#.", "...#.", ".###.");
        Glyph('^', 3, "..#..", ".#.#.", "#...#");
        Glyph('_', 10, "#####");
        Glyph('`', 2, ".#...", "..#..");
        Glyph('a', 4, ".###.", "....#", ".####", "#...#", ".####");
        Glyph('b', 2, "#....", "#....", "####.", "#...#", "#...#", "#...#", "####.");
        Glyph('c', 4, ".###.", "#....", "#....", "#....", ".###.");
        Glyph('d', 2, "....#", "....#", ".####", "#...#", "#...#", "#...#", ".####");
        Glyph('e', 4, ".###.", "#...#", "#####", "#....", ".###.");
        Glyph('f', 2, "..##.", ".#...", "###..", ".#...", ".#...", ".#...", ".#...");
        Glyph('g', 4, ".####", "#...#", "#...#", "#...#", ".####", "....#", ".###.");
        Glyph('h', 2, "#....", "#....", "####.", "#...#", "#...#", "#...#", "#...#");
        Glyph('i', 2, "..#..", ".....", ".##..", "..#..", "..#..", "..#..", ".###.");
        Glyph('j', 2, "...#.", ".....", "..##.", "...#.", "...#.", "...#.", "...#.", "#..#.", ".##..");
        Glyph('k', 2, "#....", "#....", "#..#.", "#.#..", "##...", "#.#..", "#..#.");
        Glyph('l', 2, ".##..", "..#..", "..#..", "..#..", "..#..", "..#..", ".###.");
        Glyph('m', 4, "##.#.", "#.#.#", "#.#.#", "#.#.#", "#.#.#");
        Glyph('n', 4, "####.", "#...#", "#...#", "#...#", "#...#");
        Glyph('o', 4, ".###.", "#...#", "#...#", "#...#", ".###.");
        Glyph('p', 4, "####.", "#...#", "#...#", "#...#", "####.", "#....", "#....");
        Glyph('q', 4, ".####", "#...#", "#...#", "#...#", ".####", "....#", "....#");
        Glyph('r', 4, "#.##.", "##..#", "#....", "#....", "#....");
        Glyph('s', 4, ".####", "#....", ".###.", "....#", "####.");
        Glyph('t', 3, "..#..", ".###.", "..#..", "..#..", "..#..", "..#..", "..##.");
        Glyph('u', 4, "#...#", "#...#", "#...#", "#...#", ".####");
        Glyph('v', 4, "#...#", "#...#", "#...#", ".#.#.", "..#..");
        Glyph('w', 4, "#...#", "#...#", "#.#.#", "#.#.#", ".#.#.");
        Glyph('x', 4, "#...#", ".#.#.", "..#..", ".#.#.", "#...#");
        Glyph('y', 4, "#...#", "#...#", "#...#", ".####", "....#", ".###.");
        Glyph('z', 4, "#####", "...#.", "..#..", ".#...", "#####");
        Glyph('{', 2, "...##", "..#..", "..#..", ".#...", "..#..", "..#..", "...##");
        Glyph('|', 1, "..#..", "..#..", "..#..", "..#..", "..#..", "..#..", "..#..", "..#..", "..#..", "..#..");
        Glyph('}', 2, "##...", "..#..", "..#..", "...#.", "..#..", "..#..", "##...");
        Glyph('~', 5, ".#...", "#.#.#", "...#.");

        Masks = Rows.ToArray();
        GlyphCount = Masks.Length / CellH;
    }

    private static void AddMask(byte id, Func<int, int> rowMask)
    {
        // Ids 1..9 are reserved for the block cells; the static constructor calls them in order.
        if (id != Rows.Count / CellH + 1) throw new InvalidOperationException("Tune atlas block ids out of order.");
        for (var row = 0; row < CellH; row++) Rows.Add((byte)(rowMask(row) & 0x3f));
    }

    private static void Glyph(char c, int top, params string[] rows)
    {
        var id = (byte)(Rows.Count / CellH + 1);
        Lookup[c] = id;
        for (var row = 0; row < CellH; row++)
        {
            var mask = 0;
            var line = row - top;
            if (line >= 0 && line < rows.Length)
            {
                var text = rows[line];
                for (var x = 0; x < CellW && x < text.Length; x++)
                    if (text[x] == '#') mask |= 1 << x;
            }

            Rows.Add((byte)mask);
        }
    }

    public static byte Id(char c)
    {
        if (c == ' ') return Empty;
        return Lookup.TryGetValue(c, out var id) ? id : Empty;
    }

    /// <summary>A transparent backdrop cell, used to punch the lyric lanes out of the scenery.</summary>
    public static bool IsOpaque(byte glyph) => glyph != Empty;
}

/// <summary>One horizontal run of a pixel-font glyph in terminal cells: top half, bottom half or a whole cell.</summary>
internal readonly record struct TuneGlyphRun(byte Col, byte Len, byte Row, byte Part)
{
    public const byte Top = 0;
    public const byte Bottom = 1;
    public const byte Both = 2;
}

/// <summary>A decoded Fusion Pixel glyph: its advance and the merged bitmap runs that draw it.</summary>
internal sealed class TuneGlyph
{
    public required int Width { get; init; }
    public required TuneGlyphRun[] Runs { get; init; }
    public required bool Blank { get; init; }
}

/// <summary>
/// Reader for the embedded subset of Fusion Pixel Font 10px (FPX1). The blob is decoded once, on demand; lyrics
/// and subtitles read their glyphs from here and then only keep the immutable run lists. Rows of the 14-row bitmap
/// are paired into the seven terminal rows a banner is tall.
/// </summary>
internal sealed class TunePixelFont
{
    private const string ResourceName = "FusionPixel.fpx";
    private static readonly object Gate = new();
    private static TunePixelFont? _instance;

    private readonly byte[] _codes;
    private readonly byte[] _advances;
    private readonly byte[] _data;
    private readonly int _bitmapOffset;
    private readonly int _count;
    private readonly Dictionary<int, TuneGlyph> _cache = new();

    public static TunePixelFont Instance
    {
        get
        {
            lock (Gate)
            {
                return _instance ??= Load();
            }
        }
    }

    public int BitmapRows { get; }
    public int Baseline { get; }
    public int Height { get; }

    private TunePixelFont(byte[] blob)
    {
        if (blob.Length < 12 || blob[0] != 'F' || blob[1] != 'P' || blob[2] != 'X' || blob[3] != '1')
            throw new InvalidOperationException("Tune pixel font resource is not an FPX1 blob.");
        BitmapRows = blob[4];
        Baseline = blob[5];
        Height = (BitmapRows + 1) / 2;
        _count = checked((int)BinaryPrimitives.ReadUInt32LittleEndian(blob.AsSpan(8, 4)));
        if (blob.Length < 12 + _count * (5 + BitmapRows * 2))
            throw new InvalidOperationException("Tune pixel font resource is truncated.");
        _codes = new byte[_count * 4];
        Buffer.BlockCopy(blob, 12, _codes, 0, _codes.Length);
        _advances = new byte[_count];
        Buffer.BlockCopy(blob, 12 + _count * 4, _advances, 0, _count);
        _bitmapOffset = 12 + _count * 5;
        _data = blob;
    }

    private static TunePixelFont Load()
    {
        using var stream = typeof(TunePixelFont).Assembly.GetManifestResourceStream(ResourceName)
                           ?? throw new InvalidOperationException($"Embedded resource {ResourceName} was not found.");
        using var memory = new MemoryStream((int)stream.Length);
        stream.CopyTo(memory);
        return new TunePixelFont(memory.ToArray());
    }

    public TuneGlyph Get(int codePoint)
    {
        lock (_cache)
        {
            if (_cache.TryGetValue(codePoint, out var cached)) return cached;
            var glyph = Decode(codePoint);
            _cache[codePoint] = glyph;
            return glyph;
        }
    }

    private TuneGlyph Decode(int codePoint)
    {
        var lo = 0;
        var hi = _count;
        while (lo < hi)
        {
            var mid = (lo + hi) >>> 1;
            var value = BinaryPrimitives.ReadUInt32LittleEndian(_codes.AsSpan(mid * 4, 4));
            if (value < (uint)codePoint) lo = mid + 1;
            else hi = mid;
        }

        var found = lo < _count && BinaryPrimitives.ReadUInt32LittleEndian(_codes.AsSpan(lo * 4, 4)) == (uint)codePoint;
        if (!found)
        {
            var rune = codePoint <= 0x10FFFF ? new Rune(codePoint) : Rune.ReplacementChar;
            var blank = Rune.GetUnicodeCategory(rune) is System.Globalization.UnicodeCategory.SpaceSeparator
                or System.Globalization.UnicodeCategory.NonSpacingMark
                or System.Globalization.UnicodeCategory.SpacingCombiningMark
                or System.Globalization.UnicodeCategory.EnclosingMark
                or System.Globalization.UnicodeCategory.Format
                or System.Globalization.UnicodeCategory.Control;
            if (blank)
                return new TuneGlyph { Width = Rune.IsWhiteSpace(rune) ? 4 : 0, Runs = [], Blank = true };
            return Box();
        }

        var width = _advances[lo];
        var runs = new List<TuneGlyphRun>(16);
        var baseOffset = _bitmapOffset + lo * BitmapRows * 2;
        for (var row = 0; row < Height; row++)
        {
            var top = row * 2 < BitmapRows ? ReadRow(baseOffset + row * 2 * 2) : 0;
            var bottom = row * 2 + 1 < BitmapRows ? ReadRow(baseOffset + (row * 2 + 1) * 2) : 0;
            for (var col = 0; col < width;)
            {
                var part = PartOf(top, bottom, col);
                if (part < 0)
                {
                    col++;
                    continue;
                }

                var end = col + 1;
                while (end < width && PartOf(top, bottom, end) == part) end++;
                runs.Add(new TuneGlyphRun((byte)col, (byte)(end - col), (byte)row, (byte)part));
                col = end;
            }
        }

        return new TuneGlyph { Width = width, Runs = runs.ToArray(), Blank = false };

        int ReadRow(int offset) => BinaryPrimitives.ReadUInt16LittleEndian(_data.AsSpan(offset, 2));
    }

    private static int PartOf(int top, int bottom, int col)
    {
        var mask = 0x8000 >>> col;
        var hasTop = (top & mask) != 0;
        var hasBottom = (bottom & mask) != 0;
        if (hasTop && hasBottom) return TuneGlyphRun.Both;
        if (hasTop) return TuneGlyphRun.Top;
        if (hasBottom) return TuneGlyphRun.Bottom;
        return -1;
    }

    private TuneGlyph Box()
    {
        // A hollow box for the scripts the subset leaves out, sized like the widest Latin glyph.
        const int width = 8;
        var runs = new List<TuneGlyphRun>();
        for (var row = 0; row < Height; row++)
        {
            if (row is 1 or 6)
            {
                runs.Add(new TuneGlyphRun(0, width, (byte)row, TuneGlyphRun.Both));
                continue;
            }

            if (row is < 1 or > 6) continue;
            runs.Add(new TuneGlyphRun(0, 1, (byte)row, TuneGlyphRun.Both));
            runs.Add(new TuneGlyphRun((byte)(width - 1), 1, (byte)row, TuneGlyphRun.Both));
        }

        return new TuneGlyph { Width = width, Runs = runs.ToArray(), Blank = false };
    }
}
