using SkiaSharp;

namespace LemonNeo.Plugin.LyricEffects.Folia.Scenes.Tune;

/// <summary>
/// The four character worlds of Tune, painted cell by cell into a <see cref="TuneGrid"/>: a night flight over a
/// moonlit lake, rolling hills with a lantern and tall pines, a cosy rain-lashed room with desk, record player,
/// tea corner, sofa and bookshelf, and a snowy camp with a fire and a log cabin. Everything is a pure function of
/// the song clock, the camera and the seed; only glyphs, brightness and colour roles are laid down, never colours.
/// </summary>
internal static class TuneWorld
{
    // ------------------------------------------------------------------ entry

    public static void Draw(TuneGrid g, TuneStageState s, TuneTints tints, in FoliaAudio audio)
    {
        g.Clear();
        switch (s.Scene)
        {
            case 0:
                Flight(g, s, tints, audio);
                break;
            case 1:
                Hills(g, s, tints, audio);
                break;
            case 2:
                Room(g, s, tints, audio);
                break;
            default:
                Snow(g, s, tints, audio);
                break;
        }

        ActorFx(g, s);
        if (s.Scene != 0) Shadow(g, s);
    }

    private static int Wrap(int value, int n)
    {
        var m = value % n;
        return m < 0 ? m + n : m;
    }

    private static float Frac(float value) => value - MathF.Floor(value);

    private static float Smooth(float v)
    {
        v = Math.Clamp(v, 0f, 1f);
        return v * v * (3 - 2 * v);
    }

    // ------------------------------------------------------------------ shared pieces

    /// <summary>Additive warm/cool light: boosts printed cells and, optionally, stipples a dithered bloom into empty sky.</summary>
    private static void Glow(TuneGrid g, float cx, float cy, float rx, float ry, float strength, TuneTint tint, bool dither)
    {
        var x0 = (int)MathF.Floor(cx - rx);
        var x1 = (int)MathF.Ceiling(cx + rx);
        var y0 = (int)MathF.Floor(cy - ry);
        var y1 = (int)MathF.Ceiling(cy + ry);
        for (var y = y0; y <= y1; y++)
        for (var x = x0; x <= x1; x++)
        {
            if ((uint)x >= (uint)g.Cols || (uint)y >= (uint)g.Rows) continue;
            var dx = (x + .5f - cx) / rx;
            var dy = (y + .5f - cy) / ry;
            var distance = MathF.Sqrt(dx * dx + dy * dy);
            if (distance >= 1f) continue;
            var k = 1f - distance;
            k = k * k * (3 - 2 * k);
            var add = strength * k;
            var glyph = g.GlyphAt(x, y);
            var current = g.LightAt(x, y);
            if (glyph != TuneAtlas.Empty && current > .045f)
            {
                var warm = add * .50f > current * .58f;
                g.Set(x, y, glyph, MathF.Min(1f, current + add * .62f), warm ? tint : (TuneTint)g.TintAt(x, y));
            }
            else if (dither && k > .36f)
            {
                var id = k > .82f ? TuneAtlas.Dots : k > .6f ? TuneAtlas.CheckerInv : TuneAtlas.Checker;
                if (glyph == TuneAtlas.Empty)
                    g.Set(x, y, id, MathF.Min(.86f, add * .25f), tint);
            }
        }
    }

    /// <summary>Dashes of an arc around a moon or sun, the terminal-halo motif from the reference world.</summary>
    private static void Halo(TuneGrid g, float cx, float cy, float r, float t, float strength, TuneTint tint, int seed)
    {
        var x0 = (int)MathF.Floor(cx - 2 * r - 4);
        var x1 = (int)MathF.Ceiling(cx + 2 * r + 4);
        var y0 = (int)MathF.Floor(cy - r - 4);
        var y1 = (int)MathF.Ceiling(cy + r + 4);
        for (var y = y0; y <= y1; y++)
        for (var x = x0; x <= x1; x++)
        {
            if ((uint)x >= (uint)g.Cols || (uint)y >= (uint)g.Rows) continue;
            var dx = (x + .5f - cx) / 2f;
            var dy = y + .5f - cy;
            var d = MathF.Sqrt(dx * dx + dy * dy);
            if (d < r + 1.1f || d > r + 2.75f) continue;
            var theta = MathF.Atan2(dy, dx);
            var ring = d < r + 1.85f ? 0 : 1;
            var sector = (int)MathF.Floor((theta + MathF.PI) / (MathF.PI * 2f) * (ring == 0 ? 20 : 14));
            if (((sector + ring) & 1) != 0) continue;
            if (ring == 1 && TuneNoise.Hash(x, y, seed + 77) < .45f) continue;
            char c;
            if (MathF.Abs(dy) > MathF.Abs(dx) * .85f) c = dy < 0 ? '^' : 'V';
            else c = dx < 0 ? '/' : '\\';
            var light = strength * (.42f + .34f * (.5f + .5f * MathF.Sin(theta * 2f + t * 1.2f + ring * 1.7f)));
            g.Put(x, y, c, light, tint);
        }
    }

    /// <summary>A moon (or sun) as a dithered pixel disc with half-block rim, craters and bloom.</summary>
    private static void Disc(TuneGrid g, float cx, float cy, float r, float t, int seed, TuneTint tint, float lum,
        bool craters, float halo)
    {
        if (halo > .01f) Glow(g, cx, cy, r * 3.1f, r * 2.6f, halo, tint, dither: true);
        var x0 = (int)MathF.Floor(cx - 2 * r - 2);
        var x1 = (int)MathF.Ceiling(cx + 2 * r + 2);
        var y0 = (int)MathF.Floor(cy - r - 2);
        var y1 = (int)MathF.Ceiling(cy + r + 2);
        for (var y = y0; y <= y1; y++)
        for (var x = x0; x <= x1; x++)
        {
            var dx = (x + .5f - cx) / 2f;
            var dy = y + .5f - cy;
            var d = MathF.Sqrt(dx * dx + dy * dy);
            if (d <= r - .85f)
            {
                var shade = lum * (.84f + .16f * (1 - d / r));
                g.Set(x, y, TuneAtlas.Full, shade, tint);
            }
            else if (d <= r + .15f)
            {
                var glyph = MathF.Abs(dy) > MathF.Abs(dx) ? (dy < 0 ? TuneAtlas.TopHalf : TuneAtlas.BottomHalf)
                    : (dx < 0 ? TuneAtlas.LeftHalf : TuneAtlas.RightHalf);
                g.Set(x, y, glyph, lum * .82f, tint);
            }
            else if (d <= r + 1.8f)
            {
                var k = 1f - (d - r) / 1.8f;
                if (TuneNoise.Hash(x, y, seed + 207) > .28f)
                    g.Set(x, y, k > .52f ? TuneAtlas.Dots : TuneAtlas.Checker, lum * (.14f + .20f * k), tint);
            }
        }

        if (!craters) return;
        // A handful of soft craters, each a little checker patch with a darker core.
        ReadOnlySpan<(float X, float Y, float R)> marks = [(-.38f, .18f, .2f), (.24f, -.3f, .15f), (.32f, .34f, .19f), (-.12f, -.5f, .12f), (-.56f, -.16f, .11f)];
        foreach (var (ox, oy, rr) in marks)
        {
            var ccx = cx + ox * r * 2f;
            var ccy = cy + oy * r;
            var cr = rr * r;
            for (var y = (int)(ccy - cr - 1); y <= (int)(ccy + cr + 1); y++)
            for (var x = (int)(ccx - 2 * cr - 2); x <= (int)(ccx + 2 * cr + 2); x++)
            {
                var dx = (x + .5f - ccx) / 2f;
                var dy = y + .5f - ccy;
                var d = MathF.Sqrt(dx * dx + dy * dy);
                if (d > cr) continue;
                var px = (x + .5f - cx) / 2f;
                var py = y + .5f - cy;
                var pd = MathF.Sqrt(px * px + py * py);
                if (pd > r - 1.1f) continue;
                g.Set(x, y, d < cr * .55f ? TuneAtlas.Dots : TuneAtlas.Checker, lum * .62f, tint);
            }
        }
    }

    /// <summary>A drifting ASCII cloud made of two or three soft rows.</summary>
    private static void Cloud(TuneGrid g, int x, int top, int shape, float light, TuneTint tint)
    {
        switch (shape % 3)
        {
            case 0:
                g.Text(x, top, "    .--~~--.      ", light * .9f, tint);
                g.Text(x, top + 1, " .-(        )-.   ", light, tint);
                g.Text(x, top + 2, "'--'--------'--'  ", light * .8f, tint);
                break;
            case 1:
                g.Text(x, top, "   .-~~~-.        ", light * .9f, tint);
                g.Text(x, top + 1, " .(       )__     ", light, tint);
                g.Text(x, top + 2, "'-----------'     ", light * .8f, tint);
                break;
            default:
                g.Text(x, top, "     .--.         ", light * .9f, tint);
                g.Text(x, top + 1, " .--(    )--.     ", light, tint);
                g.Text(x, top + 2, "'------------'    ", light * .8f, tint);
                break;
        }
    }

    private static void Stars(TuneGrid g, int top, int bottom, float t, int seed, float threshold, float drift, float dim)
    {
        var cols = g.Cols;
        for (var x = 0; x < cols; x++)
        {
            var wx = x + (int)MathF.Floor(drift);
            for (var y = top; y < bottom; y++)
            {
                var n = TuneNoise.Hash(wx, y, seed + 11);
                if (n <= threshold) continue;
                var n2 = TuneNoise.Hash(wx, y, seed + 23);
                var twinkle = .5f + .5f * MathF.Sin(t * (1.5f + n2 * 2.6f) + n * 47f);
                var big = n > threshold + (1 - threshold) * .82f;
                var mid = n > threshold + (1 - threshold) * .52f;
                var light = dim * ((big ? .94f : mid ? .68f : .44f) * (.48f + .52f * twinkle));
                if (light < .05f) continue;
                var c = big ? '*' : mid ? '+' : '.';
                var tint = n2 > .86f ? TuneTint.Warm : n2 > .66f ? TuneTint.Sky : TuneTint.Ink;
                g.Put(x, y, c, light, tint);
            }
        }
    }

    /// <summary>A noise-built pine silhouette in the grid; snow-laden when <paramref name="snow"/>.</summary>
    private static void Pine(TuneGrid g, int x, int baseRow, int size, float light, TuneTint tint, int seed, bool snow)
    {
        if (size < 2) return;
        for (var i = 0; i < size; i++)
        {
            var w = (int)MathF.Floor(i * .66f);
            var y = baseRow - size + i;
            for (var dx = -w; dx <= w; dx++)
            {
                var n = TuneNoise.Hash(dx + x * 3, i * 5 + seed, seed + 77);
                var cap = snow && i < 2;
                char c;
                if (dx == -w) c = '/';
                else if (dx == w) c = '\\';
                else if (cap) c = (dx + i) % 3 == 0 ? '^' : 'A';
                else c = i == 0 ? '^' : n > .62f ? 'A' : n > .38f ? '#' : n > .2f ? 'x' : '/';
                var l = light + (cap ? .2f : 0) - i * .012f + (n - .5f) * .1f;
                g.Put(x + dx, y, c, l, cap ? TuneTint.Sky : tint);
            }
        }

        for (var y = baseRow - 2; y <= baseRow; y++) g.Put(x, y, '|', light * .66f, tint);
    }

    /// <summary>A round leafy tree built from block cells with a checker fringe.</summary>
    private static void RoundTree(TuneGrid g, int x, int baseRow, float size, float light, TuneTint tint, int seed)
    {
        var trunk = Math.Max(2, (int)MathF.Round(size * .55f));
        for (var y = baseRow - trunk - 1; y <= baseRow; y++) g.Put(x, y, '|', light * .68f, TuneTint.Wood);
        var cy = baseRow - trunk - size * .62f;
        var r = size * .72f;
        for (var y = (int)MathF.Floor(cy - r - 1); y <= (int)MathF.Ceiling(cy + r + 1); y++)
        for (var cx = (int)MathF.Floor(x - r * 2 - 2); cx <= (int)MathF.Ceiling(x + r * 2 + 2); cx++)
        {
            var dx = (cx + .5f - x) / 2f;
            var dy = y + .5f - cy;
            var d = MathF.Sqrt(dx * dx + dy * dy);
            if (d > r) continue;
            var n = TuneNoise.Hash(cx, y, seed + 131);
            if (d > r - 1.15f)
            {
                g.Block(cx, y, n > .5f ? TuneAtlas.Checker : TuneAtlas.Dots, light * .72f, tint);
            }
            else
            {
                g.Block(cx, y, n > .82f ? TuneAtlas.Checker : TuneAtlas.Full, light * (.72f + .28f * (n * .6f + (1 - d / r) * .4f)), tint);
            }
        }
    }

    /// <summary>Block art from a '#' map: two rows per cell, half blocks where only one bit is set.</summary>
    private static void Stamp(TuneGrid g, int x, int y, string[] rows, float light, TuneTint tint)
    {
        for (var row = 0; row + 1 < rows.Length; row += 2)
        {
            var top = rows[row];
            var bottom = rows[row + 1];
            var w = Math.Max(top.Length, bottom.Length);
            for (var col = 0; col < w; col++)
            {
                var a = col < top.Length && top[col] == '#';
                var b = col < bottom.Length && bottom[col] == '#';
                if (!a && !b) continue;
                g.Block(x + col, y + row / 2, a && b ? TuneAtlas.Full : a ? TuneAtlas.TopHalf : TuneAtlas.BottomHalf, light, tint);
            }
        }
    }

    private static readonly string[] Note = ["..##.", "..#.#", "..#..", "..#..", "###..", "###.."];

    /// <summary>A small warm lantern post with a bulb and a bloom.</summary>
    private static void Lantern(TuneGrid g, int x, int baseRow, float t, TuneTint metal, TuneTint lightTint)
    {
        var flicker = .9f + .1f * MathF.Sin(t * 6.3f);
        g.Text(x - 2, baseRow - 14, ".-.", .58f, metal);
        g.Text(x - 2, baseRow - 13, "(o)", .95f * flicker, lightTint);
        g.Text(x - 2, baseRow - 12, "'-'", .58f, metal);
        for (var y = baseRow - 11; y < baseRow; y++) g.Put(x, y, '|', .5f, metal);
        g.Text(x - 2, baseRow - 1, "_|_", .5f, metal);
        Glow(g, x, baseRow - 13, 8f, 7f, .85f * flicker, lightTint, dither: true);
    }

    // ------------------------------------------------------------------ scene 0: flight

    private static int FlightFarRidge(int cols, int rows, int wx, int seed)
    {
        var t1 = TuneNoise.Terrain(wx / 26f + 3.1f, seed + 31);
        var t2 = TuneNoise.Terrain(wx / 8f + 1.7f, seed + 37);
        var t3 = TuneNoise.Hash(wx, 7, seed + 29);
        return TuneStage.HorizonRow(rows) + 2 - (int)MathF.Round(rows * (.12f * t1 + .055f * t2 + .022f * t3));
    }

    private static int FlightMidRidge(int cols, int rows, int wx, int seed)
    {
        var t1 = TuneNoise.Terrain(wx / 19f + 9.4f, seed + 51);
        var t2 = TuneNoise.Terrain(wx / 6.5f, seed + 53);
        var t3 = TuneNoise.Hash(wx, 5, seed + 57);
        return TuneStage.HorizonRow(rows) + 6 - (int)MathF.Round(rows * (.085f * t1 + .04f * t2 + .018f * t3));
    }

    private static void Flight(TuneGrid g, TuneStageState s, TuneTints tints, in FoliaAudio audio)
    {
        var cols = g.Cols;
        var rows = g.Rows;
        var horizon = g.Horizon;
        var floor = g.Floor;
        var seed = s.Seed + 1000;
        var t = s.T;
        var scroll = t * cols * .045f;
        var scrollCells = (int)MathF.Floor(scroll);
        var farCam = (int)MathF.Floor(scroll * .2f);
        var midCam = (int)MathF.Floor(scroll * .48f);
        var moonX = cols * .705f;
        var moonY = rows * .29f;
        var moonR = rows * .145f;

        // Deep sky dust and stars.
        Stars(g, 0, horizon + 3, t, seed, .964f, scroll * .05f, 1f);
        for (var x = 0; x < cols; x++)
        {
            var wx = x + (int)(scroll * .05f);
            for (var y = 0; y < horizon; y++)
            {
                var n = TuneNoise.Hash(wx, y, seed + 5);
                if (n > .90f && n <= .964f && TuneNoise.Hash(wx, y, seed + 6) > .55f)
                    g.Put(x, y, '.', .12f + .08f * MathF.Sin(t * 1.3f + x * .4f + y), TuneTint.Sky);
            }
        }

        // High clouds drifting in front of the stars and behind the moon.
        for (var i = 0; i < 5; i++)
        {
            var w = 20;
            var x = Wrap((int)(TuneNoise.Hash(i, 1, seed) * (cols + 40) + t * (2.2f + i * .8f)) - farCam, cols + 40) - 20;
            var y = (int)(rows * (.12f + .065f * i)) + (int)MathF.Round(MathF.Sin(t * .3f + i) * 1.2f);
            if (w > 0) Cloud(g, x, y, i, .30f + .04f * i, i % 2 == 0 ? TuneTint.Sky : TuneTint.Muted);
        }

        // The moon, its bloom and its dashed halo.
        Disc(g, moonX, moonY, moonR, t, seed, TuneTint.Warm, .96f, craters: true, halo: .66f);
        Halo(g, moonX, moonY, moonR, t, .74f, TuneTint.Warm, seed);

        // A shooting star every few seconds.
        var period = 7.3f;
        var phase = Frac((t + 3.4f) / period);
        if (phase < .13f)
        {
            var k = (int)MathF.Floor((t + 3.4f) / period);
            var p = phase / .13f;
            var sx = cols * (.12f + TuneNoise.Hash(k, 4, seed) * .3f) + p * 23f;
            var sy = rows * (.07f + TuneNoise.Hash(k, 8, seed) * .12f) + p * 8f;
            for (var j = 0; j < 9; j++)
            {
                var fade = 1 - j / 9f;
                g.Put((int)MathF.Round(sx - j * 1.25f), (int)MathF.Round(sy - j * .48f), j == 0 ? '*' : j < 4 ? '+' : '.', fade * .9f, j == 0 ? TuneTint.Ink : TuneTint.Sky);
            }
        }

        // Far snow-capped range.
        for (var x = 0; x < cols; x++)
        {
            var wx = x + farCam;
            var ridge = FlightFarRidge(cols, rows, wx, seed);
            for (var y = ridge; y <= floor; y++)
            {
                var n = TuneNoise.Hash(wx, y, seed + 41);
                if (y == ridge)
                {
                    g.Put(x, y, '^', .6f, TuneTint.Cool);
                }
                else if (y - ridge < 3 && ridge < horizon - 1)
                {
                    var c = (y - ridge == 0 ? '^' : n > .55f ? 'A' : 'x');
                    g.Put(x, y, c, .74f - (y - ridge) * .1f + n * .12f, TuneTint.Ink);
                }
                else
                {
                    var c = "xXo=#%/\\|"[(int)(n * 9)];
                    var light = .38f - (y - ridge) * .011f + n * .15f + (y - ridge < 4 ? .08f : 0);
                    g.Put(x, y, c, light, y < horizon - 4 ? TuneTint.Cool : TuneTint.CoolDeep);
                }
            }
        }

        // Mid ridge with a pine forest.
        for (var x = 0; x < cols; x++)
        {
            var wx = x + midCam;
            var ridge = FlightMidRidge(cols, rows, wx, seed);
            for (var y = ridge; y <= floor; y++)
            {
                var n = TuneNoise.Hash(wx, y, seed + 61);
                if (y == ridge) g.Put(x, y, '^', .46f, TuneTint.Green);
                else
                {
                    var c = "xXo=#%/\\|"[Math.Min(8, (int)(n * 9))];
                    var light = .22f + n * .2f - (y - ridge) * .006f;
                    g.Put(x, y, c, light, n > .62f ? TuneTint.Green : TuneTint.CoolDeep);
                }
            }
        }

        var firstK = (midCam - 10) / 9 - 1;
        var lastK = (midCam + cols + 10) / 9 + 1;
        for (var k = firstK; k <= lastK; k++)
        {
            var wx = k * 9 + (int)MathF.Round(TuneNoise.Hash(k, 5, seed + 67) * 5);
            var sx = wx - midCam;
            if (sx < -7 || sx > cols + 7) continue;
            var baseRow = FlightMidRidge(cols, rows, wx, seed);
            var size = 4 + (int)(TuneNoise.Hash(k, 9, seed + 67) * 5);
            Pine(g, sx, baseRow, size, .4f + .06f * TuneNoise.Hash(k, 2, seed), k % 3 == 0 ? TuneTint.Green : TuneTint.CoolDeep, seed + k, snow: false);
        }

        // Dark near bank with reeds and the glow of a tiny lakeside village.
        var waterTop = floor + 1;
        var waterBottom = rows - 4;
        for (var y = floor - 1; y < waterTop; y++)
        for (var x = 0; x < cols; x++)
        {
            var wx = x + scrollCells;
            var n = TuneNoise.Hash(wx, y, seed + 73);
            if (n < .42f) continue;
            var c = y == floor - 1 ? (n > .72f ? '^' : ',') : ".,'~_"[Math.Min(4, (int)(n * 5))];
            g.Put(x, y, c, .24f + n * .18f, n > .7f ? TuneTint.Green : TuneTint.CoolDeep);
        }

        for (var x = 0; x < cols; x++)
        {
            var wx = x + scrollCells;
            var n = TuneNoise.Hash(wx / 2, 3, seed + 75);
            if (n > .9f)
            {
                var height = 2 + (int)(TuneNoise.Hash(wx, 9, seed + 76) * 3);
                for (var k = 0; k < height; k++) g.Put(x, floor - 1 - k, '|', .42f, TuneTint.CoolDeep);
                g.Put(x, floor - 1 - height, '*', .58f, TuneTint.CoolDeep);
            }

            if (n > .86f && n <= .9f)
            {
                if (g.Cell(x, 0) >= 0)
                {
                    g.Put(x, floor - 2, '^', .6f, TuneTint.Warm);
                    g.Put(x, floor - 1, '|', .45f, TuneTint.CoolDeep);
                }
            }
        }

        // Lake: ripples, moon path and a few drifting lights.
        for (var y = waterTop; y <= waterBottom; y++)
        for (var x = 0; x < cols; x++)
        {
            var wx = x + scrollCells;
            var n = TuneNoise.Hash(wx, y, seed + 81);
            var wave = .5f + .5f * MathF.Sin(x * .3f + y * .85f + t * 1.7f);
            if (n > .76f) g.Put(x, y, wave > .52f ? '~' : '-', .15f + .2f * wave + n * .05f, TuneTint.Cool);
            else if (n > .52f) g.Put(x, y, wave > .62f ? '=' : '.', .11f + .15f * wave, TuneTint.CoolDeep);
            else if (n > .47f) g.Put(x, y, '.', .1f + .06f * wave, TuneTint.CoolDeep);
        }

        for (var y = waterTop; y <= waterBottom; y++)
        {
            var depth = y - waterTop;
            var xc = moonX + MathF.Sin(t * 2.1f + y * .85f) * (1.2f + depth * .22f);
            var half = MathF.Max(1f, moonR * .78f - depth * .3f + MathF.Sin(t * 2.4f + y * 1.3f) * .9f);
            for (var x = (int)MathF.Floor(xc - half); x <= (int)MathF.Ceiling(xc + half); x++)
            {
                if ((uint)x >= (uint)cols) continue;
                var n = TuneNoise.Hash(x + scrollCells, y, seed + 83);
                if (n < .32f) continue;
                var p = MathF.Abs(x - xc) / MathF.Max(1f, half);
                var shimmer = .5f + .5f * MathF.Sin(t * 3.1f + y * 1.7f + x * .7f);
                var c = p < .35f && shimmer > .35f ? '=' : shimmer > .5f ? '~' : '-';
                g.Put(x, y, c, (.34f + .46f * shimmer) * (1 - p * .55f) * (1 - depth * .012f), TuneTint.Warm);
            }
        }

        // Village lights: tiny warm windows and a stippled bloom on the far shore.
        for (var i = 0; i < 6; i++)
        {
            var wx = 16 + i * 11 + (int)(TuneNoise.Hash(i, 7, seed + 91) * 5);
            var sx = Wrap(wx - scrollCells, cols + 30) - 15;
            if (sx < 8 || sx > cols - 10) continue;
            var baseRow = floor - (i % 2);
            g.Put(sx, baseRow - 2, '^', .66f, TuneTint.CoolDeep);
            g.Put(sx, baseRow - 1, '#', .72f, TuneTint.Warm);
            g.Put(sx + 1, baseRow - 1, '#', .56f, TuneTint.Warm);
            g.Put(sx - 1, baseRow - 1, '_', .5f, TuneTint.CoolDeep);
            Glow(g, sx + .5f, baseRow - 1, 4.2f, 3.4f, .8f, TuneTint.Warm, dither: true);
        }

        // Foreground bank and reed silhouettes.
        for (var y = waterBottom + 1; y < rows; y++)
        for (var x = 0; x < cols; x++)
        {
            var wx = x + scrollCells;
            var n = TuneNoise.Hash(wx, y, seed + 95);
            g.Set(x, y, y == waterBottom + 1 && n > .45f ? TuneAtlas.Dots : TuneAtlas.Checker, .22f + .14f * n, TuneTint.Deep);
            if (n > .58f)
                g.Put(x, y, y < waterBottom + 3 ? (n > .8f ? '^' : ',') : (n > .7f ? '|' : '.'), .26f + n * .18f, n > .8f ? TuneTint.Green : TuneTint.CoolDeep);
        }

        // Fireflies over the water.
        for (var i = 0; i < 9; i++)
        {
            var bx = TuneNoise.Hash(i, 3, seed + 97) * cols;
            var by = waterTop + 1 + TuneNoise.Hash(i, 4, seed + 97) * 8;
            var fx = bx + MathF.Sin(t * (.5f + i * .07f) + i * 1.7f) * 4.5f;
            var fy = by + MathF.Sin(t * (.8f + i * .05f) + i * 2.3f) * 2.2f;
            var blink = MathF.Max(0f, MathF.Sin(t * (1.5f + i * .17f) + i * 2.1f));
            if (blink > .28f) g.Put((int)MathF.Round(fx), (int)MathF.Round(fy), blink > .78f ? '*' : '.', .35f + .6f * blink, TuneTint.Warm);
        }

        // Wind streaks chasing the paper plane.
        var planeRow = (int)MathF.Round(s.GroundRow) + 1;
        for (var k = 0; k < 5; k++)
        {
            var span = 10 + k * 3;
            var x0 = (int)MathF.Round(s.ActorScreenX) - 26 - k * 6 - (int)((t * 22f + k * 7f) % span);
            g.Put(x0, planeRow - 2 + (k & 1), k % 2 == 0 ? '-' : '~', .34f - k * .035f, TuneTint.Sky);
            if (k < 2) g.Put(x0 + 1, planeRow - 2 + (k & 1), '-', .26f, TuneTint.Sky);
        }
    }

    // ------------------------------------------------------------------ scene 1: hills

    private static int HillsFarRidge(int cols, int rows, int wx, int seed)
    {
        var t1 = TuneNoise.Terrain(wx / 24f + 5.3f, seed + 31);
        var t2 = TuneNoise.Terrain(wx / 9f + 2.7f, seed + 37);
        var t3 = TuneNoise.Hash(wx, 3, seed + 29);
        return TuneStage.HorizonRow(rows) + 1 - (int)MathF.Round(rows * (.075f * t1 + .035f * t2 + .014f * t3));
    }

    private static int HillsMidRidge(int cols, int rows, int wx, int seed)
    {
        var t1 = TuneNoise.Terrain(wx / 17f + 1.9f, seed + 51);
        var t2 = TuneNoise.Terrain(wx / 6f + .7f, seed + 53);
        var t3 = TuneNoise.Hash(wx, 4, seed + 57);
        return TuneStage.HorizonRow(rows) + 5 - (int)MathF.Round(rows * (.082f * t1 + .034f * t2 + .014f * t3));
    }

    private static void Hills(TuneGrid g, TuneStageState s, TuneTints tints, in FoliaAudio audio)
    {
        var cols = g.Cols;
        var rows = g.Rows;
        var floor = g.Floor;
        var horizon = g.Horizon;
        var seed = s.Seed + 2000;
        var t = s.T;
        var cam = (int)s.Cam;
        var farCam = (int)MathF.Floor(cam * .22f);
        var midCam = (int)MathF.Floor(cam * .52f);
        var sunX = cols * .79f;
        var sunY = rows * .395f;
        var sunR = rows * .125f;

        Stars(g, 0, horizon - 9, t, seed, .982f, 0, .72f);

        // Dawn haze: sparse character bands warming toward the horizon.
        for (var y = horizon - 10; y <= horizon + 1; y++)
        {
            var k = (y - (horizon - 10)) / 11f;
            for (var x = 0; x < cols; x++)
            {
                var n = TuneNoise.Hash(x + farCam / 2, y, seed + 7);
                if (n < .1f + .2f * k)
                {
                    g.Put(x, y, k > .5f && n < .12f ? '~' : n > .2f ? ':' : '.', .13f + .24f * k + n * .1f, k > .6f ? TuneTint.Warm : TuneTint.Rose);
                }
            }
        }

        // Sun: warm disc with bloom, halo and long rays.
        Disc(g, sunX, sunY, sunR, t, seed, TuneTint.Warm, .97f, craters: false, halo: .8f);
        Halo(g, sunX, sunY, sunR, t, .62f, TuneTint.Warm, seed);
        for (var i = 0; i < 9; i++)
        {
            var angle = -2.6f + i * .36f;
            var r0 = sunR + 3.2f + MathF.Sin(t * 1.4f + i) * .7f;
            for (var k = 0; k < 4; k++)
            {
                var px = sunX + MathF.Cos(angle) * (r0 + k) * 2f;
                var py = sunY + MathF.Sin(angle) * (r0 + k);
                g.Put((int)MathF.Round(px), (int)MathF.Round(py), k < 2 ? '-' : '.', .32f - k * .06f, TuneTint.Warm);
            }
        }

        // Soft clouds and a few early birds.
        for (var i = 0; i < 4; i++)
        {
            var x = Wrap((int)(TuneNoise.Hash(i, 5, seed) * (cols + 46) + t * (1.4f + i * .5f)) - farCam / 2, cols + 46) - 24;
            var y = (int)(rows * (.11f + .085f * i)) + (int)MathF.Round(MathF.Sin(t * .35f + i * 2) * 1.2f);
            Cloud(g, x, y, i + 1, .30f + .035f * i, i % 2 == 0 ? TuneTint.Muted : TuneTint.Warm);
        }

        for (var i = 0; i < 4; i++)
        {
            var bx = Wrap((int)(cols * (.12f + i * .23f) + t * (3.4f + i * .6f)), cols + 20) - 10;
            var by = rows * (.16f + .045f * (i % 2)) + MathF.Sin(t * 1.1f + i * 1.9f) * 1.4f;
            var flap = ((int)MathF.Floor(t * 5.5f + i * 2.1f) & 1) == 0;
            g.Put(bx, (int)MathF.Round(by), flap ? 'v' : '^', .62f, TuneTint.Ink);
            g.Put(bx + 1, (int)MathF.Round(by), flap ? 'v' : '^', .5f, TuneTint.Ink);
        }

        // Far ridge.
        for (var x = 0; x < cols; x++)
        {
            var wx = x + farCam;
            var ridge = HillsFarRidge(cols, rows, wx, seed);
            for (var y = ridge; y <= floor; y++)
            {
                var n = TuneNoise.Hash(wx, y, seed + 41);
                if (y == ridge) g.Put(x, y, n > .55f ? '^' : 'A', .46f, TuneTint.Cool);
                else
                {
                    var c = "xXo=#%/\\|"[Math.Min(8, (int)(n * 9))];
                    var light = .32f - (y - ridge) * .009f + n * .16f;
                    g.Put(x, y, c, light, TuneTint.Cool);
                }
            }
        }

        // Mid hills with round trees and pines.
        for (var x = 0; x < cols; x++)
        {
            var wx = x + midCam;
            var ridge = HillsMidRidge(cols, rows, wx, seed);
            for (var y = ridge; y <= floor; y++)
            {
                var n = TuneNoise.Hash(wx, y, seed + 61);
                if (y == ridge) g.Put(x, y, n > .6f ? '^' : ',', .42f, TuneTint.Green);
                else
                {
                    var c = n > .72f ? '^' : "xXo=#%/\\|,."[Math.Min(10, (int)(n * 11))];
                    var light = .26f + n * .17f - (y - ridge) * .007f;
                    g.Put(x, y, c, light, n > .55f ? TuneTint.Green : TuneTint.CoolDeep);
                }
            }
        }

        var midWorld = cols * 1.98f;
        for (var i = 0; i < 32; i++)
        {
            var wx = (int)(i * 14 + TuneNoise.Hash(i, 2, seed + 65) * 9);
            var sx = wx - midCam;
            if (sx < -8 || sx > cols + 8 || wx > midWorld + midCam) continue;
            var baseRow = HillsMidRidge(cols, rows, wx, seed);
            var size = 6 + (int)(TuneNoise.Hash(i, 7, seed + 66) * 5);
            if (i % 3 == 2) Pine(g, sx, baseRow, size + 1, .4f, TuneTint.Green, seed + i, snow: false);
            else RoundTree(g, sx, baseRow, size * .5f, .44f + .08f * TuneNoise.Hash(i, 4, seed), i % 2 == 0 ? TuneTint.Green : TuneTint.CoolDeep, seed + i);
        }

        // The foreground hill.
        var worldCells = (int)MathF.Ceiling(s.WorldCells);
        for (var x = 0; x < cols; x++)
        {
            var wx = x + cam;
            var ground = TuneStage.HillGround(cols, rows, wx, s.Seed);
            for (var y = ground; y < rows; y++)
            {
                var n = TuneNoise.Hash(wx, y, seed + 91);
                var depth = y - ground;
                char c;
                if (y == ground)
                    c = n > .72f ? '^' : n > .46f ? '"' : n > .22f ? '\'' : '_';
                else if (n > .88f) c = '^';
                else c = " .,'`:;/\\|~"[Math.Min(10, (int)(n * 12))];
                var light = .40f - depth * .028f + n * .2f + (y == ground ? .06f : 0);
                if (light > .04f) g.Put(x, y, c, light, n > .84f && depth < 5 ? TuneTint.Green : TuneTint.Green);
            }
        }

        // Wildflowers, tufts and a few clovers on the near hill.
        for (var x = 0; x < cols; x++)
        {
            var wx = x + cam;
            var ground = TuneStage.HillGround(cols, rows, wx, s.Seed);
            var n = TuneNoise.Hash(wx / 2, 11, seed + 95);
            if (n > .93f)
            {
                var sway = (int)MathF.Round(MathF.Sin(t * 2.2f + wx * .3f) * .7f);
                g.Put(x + sway, ground - 1, '|', .46f, TuneTint.Green);
                g.Put(x + sway, ground - 2, n > .972f ? 'o' : '*', .82f, n > .96f ? TuneTint.Rose : TuneTint.Warm);
            }
            else if (n > .85f)
            {
                g.Put(x, ground - 1, '^', .54f, TuneTint.Green);
            }
        }

        // World-anchored trees, fence and signpost on the near hill.
        var foregroundTrees = new (float P, bool Pine, float Size)[]
        {
            (.035f, true, .17f), (.19f, false, .2f), (.245f, true, .14f), (.385f, false, .22f), (.45f, true, .18f),
            (.615f, true, .2f), (.67f, false, .2f), (.745f, true, .15f), (.94f, true, .19f), (.985f, false, .17f)
        };
        foreach (var (p, pine, size) in foregroundTrees)
        {
            var wx = p * s.WorldCells;
            var sx = (int)MathF.Round(wx - s.View);
            if (sx < -10 || sx > cols + 10) continue;
            var baseRow = TuneStage.HillGround(cols, rows, wx, s.Seed);
            var h = rows * size;
            if (pine) Pine(g, sx, baseRow, (int)MathF.Round(h), .56f, TuneTint.Green, seed + (int)(p * 100), snow: false);
            else RoundTree(g, sx, baseRow, h * .5f, .6f, TuneTint.Green, seed + (int)(p * 100));
        }

        // Split-rail fence from the gate up toward the lantern.
        var fenceFrom = .355f * s.WorldCells;
        var fenceTo = .465f * s.WorldCells;
        for (var wx = (int)fenceFrom; wx <= (int)fenceTo; wx++)
        {
            var sx = wx - cam;
            if (sx < 0 || sx >= cols) continue;
            var baseRow = TuneStage.HillGround(cols, rows, wx, s.Seed);
            var post = (wx - (int)fenceFrom) % 7 == 0;
            if (post)
            {
                g.Put(sx, baseRow - 1, '|', .6f, TuneTint.Wood);
                g.Put(sx, baseRow - 2, '|', .58f, TuneTint.Wood);
                g.Put(sx, baseRow - 3, '|', .54f, TuneTint.Wood);
            }
            else
            {
                if (wx > fenceFrom + 1 && (wx - (int)fenceFrom) % 7 != 1) g.Put(sx, baseRow - 3, '-', .46f, TuneTint.Wood);
                if (wx > fenceFrom + 1 && (wx - (int)fenceFrom) % 7 != 1) g.Put(sx, baseRow - 2, '-', .4f, TuneTint.Wood);
            }
        }

        // Signpost: HOME, pointing along the path.
        {
            var wx = .225f * s.WorldCells;
            var sx = (int)MathF.Round(wx - s.View);
            if (sx > 8 && sx < cols - 9)
            {
                var baseRow = TuneStage.HillGround(cols, rows, wx, s.Seed);
                for (var y = baseRow - 5; y < baseRow; y++) g.Put(sx, y, '|', .58f, TuneTint.Wood);
                g.Text(sx - 5, baseRow - 9, "+--------+", .62f, TuneTint.Wood);
                g.Text(sx - 5, baseRow - 8, "| HOME > |", .8f, TuneTint.Ink);
                g.Text(sx - 5, baseRow - 7, "+--------+", .62f, TuneTint.Wood);
                g.Put(sx + 6, baseRow - 8, '>', .8f, TuneTint.Warm);
            }
        }

        // Lantern post by the listen stop.
        {
            var wx = .555f * s.WorldCells;
            var sx = (int)MathF.Round(wx - s.View);
            if (sx > -12 && sx < cols + 12)
            {
                var baseRow = TuneStage.HillGround(cols, rows, wx, s.Seed);
                Lantern(g, sx, baseRow, t, TuneTint.Wood, TuneTint.Warm);
                Glow(g, sx, baseRow - 1, 15f, 7f, .62f, TuneTint.Warm, dither: false);
                Glow(g, sx, baseRow, 12f, 6f, .5f, TuneTint.Warm, dither: false);
            }
        }

        // Butterflies drifting around the flowers.
        for (var i = 0; i < 4; i++)
        {
            var wx = (.43f + i * .055f) * s.WorldCells;
            var sx = wx - s.View + MathF.Sin(t * .8f + i * 2.1f) * 3.5f;
            var baseRow = TuneStage.HillGround(cols, rows, (int)wx, s.Seed);
            var sy = baseRow - 7 - MathF.Sin(t * 1.5f + i * 1.3f) * 2.6f;
            var open = ((int)MathF.Floor(t * 8f + i * 1.7f) & 1) == 0;
            var ix = (int)MathF.Round(sx);
            var iy = (int)MathF.Round(sy);
            g.Put(ix, iy, open ? '}' : ')', .82f, i % 2 == 0 ? TuneTint.Warm : TuneTint.Rose);
            g.Put(ix + 1, iy, open ? '{' : '(', .82f, i % 2 == 0 ? TuneTint.Warm : TuneTint.Rose);
        }

        // Foreground grass fringe along the bottom edge.
        for (var x = 0; x < cols; x++)
        {
            var wx = x + cam;
            var n = TuneNoise.Hash(wx / 3, 19, seed + 99);
            if (n > .56f)
            {
                var h = 1 + (int)(n * 3.4f);
                for (var k = 0; k < h; k++) g.Put(x, rows - 1 - k, k == h - 1 && n > .82f ? '^' : k == 0 ? '|' : '/', .26f + k * .07f, TuneTint.Green);
            }
            else if (n > .4f)
            {
                g.Put(x, rows - 1, n > .5f ? ',' : '.', .22f, TuneTint.Green);
            }
        }
    }

    // ------------------------------------------------------------------ scene 2: room

    private static void Room(TuneGrid g, TuneStageState s, TuneTints tints, in FoliaAudio audio)
    {
        var cols = g.Cols;
        var rows = g.Rows;
        var floor = g.Floor;
        var seed = s.Seed + 3000;
        var t = s.T;
        var cam = (int)s.Cam;
        var view = s.View;
        var world = s.WorldCells;
        var light = tints.Light;

        int Sx(float p) => (int)MathF.Round(p * world - view);

        // ---- wall: wallpaper stripes, dotted print and a panelled dado
        for (var y = 2; y < floor; y++)
        for (var x = 0; x < cols; x++)
        {
            var wx = x + cam;
            if (y < 35)
            {
                var m = Wrap(wx, 8);
                if (m == 0) g.Put(x, y, '|', .12f, TuneTint.Muted);
                else if (m == 4 && y % 4 == 1) g.Put(x, y, '.', .11f, TuneTint.Muted);
                else if (m == 2 && y % 6 == 3) g.Put(x, y, ':', .1f, TuneTint.Muted);
            }
            else
            {
                if (y == 35) g.Put(x, y, '=', .24f, TuneTint.Wood);
                else if (y == 42) g.Put(x, y, '=', .22f, TuneTint.Wood);
                else if (y == 43) g.Put(x, y, '=', .17f, TuneTint.Wood);
                else if (Wrap(wx, 4) == 0) g.Put(x, y, '|', .15f, TuneTint.Wood);
                else if (Wrap(wx, 4) == 2 && y % 2 == 0) g.Put(x, y, '.', .1f, TuneTint.Muted);
            }
        }

        // ---- string lights strung along the top of the wall
        for (var x = 0; x < cols; x++)
        {
            var wx = x + cam;
            var wy = 6.6f + 1.7f * MathF.Sin(wx * .072f + 1.2f);
            var row = (int)MathF.Round(wy);
            g.Put(x, row, Wrap(wx, 2) == 0 ? '-' : '.', .36f, TuneTint.Wood);
            if (Wrap(wx, 7) == 0)
            {
                var tw = .5f + .5f * MathF.Sin(t * 2.1f + wx * .6f);
                g.Put(x, row + 1, tw > .35f ? '*' : 'o', .6f + .38f * tw, TuneTint.Warm);
                Glow(g, x, row + 1, 3.4f, 2.8f, .55f + .25f * tw, TuneTint.Warm, dither: true);
            }
        }

        // ---- floor boards, splayed in perspective
        for (var y = floor; y < rows; y++)
        for (var x = 0; x < cols; x++)
        {
            var wx = x + cam;
            var seam = Wrap((int)MathF.Floor((x - cols * .5f) / (1f + (y - floor) / 12f)) + cam, 11) == 0;
            var n = TuneNoise.Hash(wx, y, seed + 301);
            char c;
            if (y == floor) c = seam ? '=' : n > .8f ? '^' : '_';
            else if (seam) c = x > cols * .5f ? '\\' : '/';
            else if ((y - floor) % 4 == 0) c = n > .5f ? '_' : '.';
            else c = n > .62f ? '.' : n > .34f ? ':' : ' ';
            if (c != ' ') g.Put(x, y, c, (y == floor ? .24f : .14f) + n * .09f, TuneTint.Wood);
        }

        // ---- window
        Window(g, Sx(.115f), floor, t, seed, s);

        // ---- desk, lamp, books, poster (first so the lamp glow washes the wall)
        Desk(g, Sx(.27f), floor, t, seed, audio, s);
        Poster(g, Sx(.27f) - 4, 21, t, seed, s);

        // ---- record player
        Record(g, Sx(.42f), floor, t, seed, audio, s);

        // ---- tea corner
        TeaCorner(g, Sx(.58f), floor, t, seed);

        // ---- clock
        Clock(g, Sx(.51f), 17, t, seed);

        // ---- rug, sofa, cat, floor lamp
        Rug(g, Sx(.76f), floor, tintRose: TuneTint.Rose, tintWarm: TuneTint.Warm, tintCool: TuneTint.Cool);
        Sofa(g, Sx(.76f), floor, t, seed);
        FloorLamp(g, Sx(.76f) + 25, floor, t);

        // ---- bookshelf and the big corner plant
        Bookshelf(g, Sx(.90f), floor, seed);
        Plant(g, Sx(.90f) + 17, floor, 11, 1f, t, seed + 3);

        // ---- warm light pools (wash over the furniture and floor)
        var deskX = Sx(.27f);
        var deckX = Sx(.42f);
        var teaX = Sx(.58f);
        var sofaX = Sx(.76f);
        Glow(g, deskX - 15, floor - 9, 15f, 12f, .52f, TuneTint.Warm, dither: true);
        Glow(g, deskX - 9, floor + 3, 22f, 8f, .44f, TuneTint.Warm, dither: false);
        Glow(g, deckX, floor - 4, 19f, 11f, .44f, TuneTint.Warm, dither: false);
        Glow(g, deckX, floor + 4, 22f, 8f, .36f, TuneTint.Warm, dither: false);
        Glow(g, teaX, floor - 12, 15f, 10f, .36f, TuneTint.Warm, dither: false);
        Glow(g, sofaX + 25, floor - 12, 18f, 16f, .56f + s.Excite * .08f, TuneTint.Warm, dither: true);
        Glow(g, sofaX + 25, floor + 4, 24f, 9f, .46f, TuneTint.Warm, dither: false);
        Glow(g, Sx(.115f), floor + 4, 18f, 8f, .24f, TuneTint.Sky, dither: false);

        // ---- dust motes in the warm air
        for (var i = 0; i < 14; i++)
        {
            var mx = TuneNoise.Hash(i, 1, seed + 901) * cols + MathF.Sin(t * (.3f + i * .03f) + i) * 5f;
            var my = rows * (.3f + .4f * TuneNoise.Hash(i, 2, seed + 901)) + MathF.Sin(t * (.5f + i * .04f) + i * 2.2f) * 2.2f;
            var blink = .5f + .5f * MathF.Sin(t * (1.1f + i * .13f) + i * 1.3f);
            if (blink > .55f) g.Put((int)MathF.Round(mx), (int)MathF.Round(my), blink > .86f ? '+' : '.', .2f + .34f * blink, TuneTint.Warm);
        }

        // ---- rising notes from the record player (fast when the traveler listens beside it)
        var listening = s.Act == TuneAct.Listen && s.Scene == 2;
        var noteCount = listening ? 5 : 2;
        for (var i = 0; i < noteCount; i++)
        {
            var ph = Frac(t * (listening ? .62f : .32f) + i / (float)noteCount);
            var nx = deckX + 8 + i * 3 + (int)MathF.Round(MathF.Sin(t * 1.3f + i * 1.7f) * 2f);
            var ny = floor - 12 - (int)MathF.Round(ph * 11f);
            var nl = MathF.Sin(ph * MathF.PI) * (listening ? .95f : .72f);
            if (nl > .1f) Stamp(g, nx, ny, Note, nl, i % 2 == 0 ? TuneTint.Warm : TuneTint.Rose);
        }
    }

    private static void Window(TuneGrid g, int x, int groundY, float t, int seed, TuneStageState s)
    {
        var left = x - 19;
        var right = x + 19;
        var top = 11;
        var bottom = 33;
        var innerL = left + 2;
        var innerR = right - 2;
        var innerT = top + 2;
        var innerB = bottom - 2;

        // Night sky behind the glass.
        for (var y = innerT; y <= innerB; y++)
        for (var xx = innerL; xx <= innerR; xx++)
        {
            var n = TuneNoise.Hash(xx, y, seed + 401);
            g.Set(xx, y, TuneAtlas.Checker, .13f + .08f * n, TuneTint.CoolDeep);
            if (n > .93f) g.Put(xx, y, n > .975f ? '*' : '.', .55f + .3f * MathF.Abs(MathF.Sin(t * 1.9f + xx + y)), TuneTint.Sky);
        }

        // A small moon in the pane.
        var moonX = innerL + 9;
        var moonY = innerT + 6;
        Disc(g, moonX, moonY, 2.7f, t, seed, TuneTint.Warm, .9f, craters: false, halo: .3f);

        // Rooftops and a chimney beyond the glass.
        for (var xx = innerL; xx <= innerR; xx++)
        {
            var ridge = innerB - 3 - (int)MathF.Round(TuneNoise.Terrain(xx / 5f + 2.2f, seed + 405) * 2.4f);
            for (var y = ridge; y <= innerB; y++)
            {
                var n = TuneNoise.Hash(xx, y, seed + 407);
                if (y == ridge) g.Put(xx, y, n > .5f ? '^' : 'A', .8f, TuneTint.CoolDeep);
                else g.Set(xx, y, TuneAtlas.Full, .82f + n * .1f, TuneTint.CoolDeep);
                if (y == ridge && xx == innerL + 15 && false) g.Put(xx, y, '#', .4f, TuneTint.Warm);
            }
        }

        // A lit window across the way.
        g.Put(innerL + 14, innerB - 3, '#', .9f, TuneTint.Warm);
        g.Put(innerL + 15, innerB - 3, '#', .78f, TuneTint.Warm);
        Glow(g, innerL + 14, innerB - 3, 4f, 3f, .4f, TuneTint.Warm, dither: false);

        // Rain on the glass.
        for (var k = 0; k < 22; k++)
        {
            var hx = TuneNoise.Hash(k, 1, seed + 411);
            var hy = TuneNoise.Hash(k, 2, seed + 411);
            var speed = 1.2f + TuneNoise.Hash(k, 3, seed + 411) * 1.1f;
            var ph = Frac(hy + t * speed);
            var xx = innerL + 1 + (int)(hx * (innerR - innerL - 2)) + (int)(ph * 2.5f);
            var yy = innerT + (int)(ph * (innerB - innerT - 1));
            if (xx > innerL + 1 && xx < innerR && yy >= innerT && yy <= innerB)
                g.Put(xx, yy, k % 3 == 0 ? '|' : '/', .44f + .3f * hx, TuneTint.Sky);
        }

        // Droplets caught on the pane.
        for (var k = 0; k < 8; k++)
        {
            var xx = innerL + 2 + (int)(TuneNoise.Hash(k, 5, seed + 413) * (innerR - innerL - 4));
            var yy = innerT + 2 + (int)(TuneNoise.Hash(k, 6, seed + 413) * 12);
            g.Put(xx, yy, k % 2 == 0 ? 'o' : '.', .46f, TuneTint.Sky);
        }

        // Frame, mullions and sill.
        g.Frame(left, top, right, bottom, .62f, TuneTint.Wood, TuneAtlas.Id('|'), TuneAtlas.Id('='));
        for (var y = top + 1; y < bottom; y++)
        {
            g.Put(x, y, '|', .48f, TuneTint.Wood);
        }

        g.Fill(innerL, innerT + 10, innerR + 1, innerT + 11, TuneAtlas.Empty, 0, TuneTint.Wood);
        // Put the mullions back on top of the sky.
        for (var y = innerT; y <= innerB; y++)
        {
            var n = TuneNoise.Hash(x, y, seed + 415);
            g.Put(x, y, '|', .46f + n * .06f, TuneTint.Wood);
        }

        for (var xx = innerL; xx <= innerR; xx++)
        {
            g.Put(xx, innerT + 10, '=', .44f, TuneTint.Wood);
        }

        g.Text(left - 3, bottom + 1, "=" + new string('_', right - left + 5) + "=", .56f, TuneTint.Wood);
        g.Text(left - 3, bottom + 2, "'" + new string(' ', right - left + 5) + "'", .38f, TuneTint.Wood);

        // Curtain rod and drapes.
        g.Text(left - 8, top - 3, "o" + new string('=', right - left + 17) + "o", .58f, TuneTint.Wood);
        for (var y = top - 2; y <= bottom + 2; y++)
        {
            for (var k = 0; k < 7; k++)
            {
                var sway = (int)MathF.Round(MathF.Sin(t * .7f + y * .35f + k * .6f) * .6f);
                var cx = left - 7 + k + sway;
                var ch = k is 0 or 6 ? '|' : k is 1 or 2 ? '(' : k is 4 or 5 ? ')' : ':';
                g.Put(cx, y, ch, .42f + .1f * ((k + y) % 2), TuneTint.Rose);
                var rx = right + 7 - k - (int)MathF.Round(MathF.Sin(t * .7f + y * .35f + k * .6f + 1.4f) * .6f);
                var rh = k is 0 or 6 ? '|' : k is 1 or 2 ? ')' : k is 4 or 5 ? '(' : ':';
                g.Put(rx, y, rh, .42f + .1f * ((k + y) % 2), TuneTint.Rose);
            }
        }

        // Tie-backs.
        g.Put(left - 4, top + 13, '=', .6f, TuneTint.Rose);
        g.Put(left - 3, top + 13, '=', .6f, TuneTint.Rose);
        g.Put(right + 3, top + 13, '=', .6f, TuneTint.Rose);
        g.Put(right + 4, top + 13, '=', .6f, TuneTint.Rose);

        // A potted plant and a candle on the sill.
        Plant(g, right + 1, bottom + 1, 4, .62f, t, seed + 9);
        g.Text(x - 10, bottom, "(o)", .8f, TuneTint.Warm);
        Glow(g, x - 9, bottom, 4f, 3f, .35f, TuneTint.Warm, dither: false);
        Glow(g, x, bottom - 8, 22f, 17f, .28f, TuneTint.Sky, dither: true);
    }

    private static void Desk(TuneGrid g, int x, int groundY, float t, int seed, in FoliaAudio audio, TuneStageState s)
    {
        var top = groundY - 4;
        var desktop = TuneTint.Wood;
        // Chunky wooden desk: top slab, drawer pedestal and legs.
        for (var xx = x - 20; xx <= x + 20; xx++)
        {
            var n = TuneNoise.Hash(xx, groundY, seed + 501);
            g.Block(xx, top, TuneAtlas.Full, .64f + n * .08f, desktop);
            g.Block(xx, top + 1, TuneAtlas.Full, .46f + n * .06f, desktop);
        }

        for (var y = top + 2; y < groundY; y++)
        {
            g.Block(x - 19, y, TuneAtlas.Full, .42f, desktop);
            g.Block(x - 18, y, TuneAtlas.Full, .36f, desktop);
            g.Block(x + 17, y, TuneAtlas.Full, .42f, desktop);
            g.Block(x + 18, y, TuneAtlas.Full, .36f, desktop);
        }

        for (var xx = x + 3; xx <= x + 23; xx++)
        {
            g.Block(xx, top + 2, TuneAtlas.Full, .5f, desktop);
            g.Block(xx, top + 3, TuneAtlas.Full, .36f, desktop);
        }

        g.Put(x + 24, top + 2, 'o', .82f, TuneTint.Warm);
        for (var y = top + 2; y < groundY; y++) g.Put(x - 4, y, '|', .34f, desktop);

        // Desk lamp: warm shade, stem and bloom.
        var lampX = x - 15;
        g.Text(lampX - 3, top - 10, " .-. ", .78f, TuneTint.Warm);
        g.Text(lampX - 3, top - 9, "( * )", .96f, TuneTint.Warm);
        g.Text(lampX - 3, top - 8, " `-' ", .7f, TuneTint.Warm);
        for (var y = top - 7; y < top; y++) g.Put(lampX, y, '|', .56f, desktop);
        g.Text(lampX - 2, top - 1, "===", .62f, desktop);
        Glow(g, lampX, top - 8, 9f, 7f, .9f, TuneTint.Warm, dither: true);

        // Stack of books and a pen pot.
        g.Block(x + 12, top - 1, TuneAtlas.Full, .74f, TuneTint.Rose);
        g.Block(x + 13, top - 1, TuneAtlas.Full, .74f, TuneTint.Rose);
        g.Block(x + 14, top - 1, TuneAtlas.Full, .74f, TuneTint.Rose);
        g.Block(x + 13, top - 2, TuneAtlas.Full, .8f, TuneTint.Cool);
        g.Block(x + 14, top - 2, TuneAtlas.Full, .8f, TuneTint.Cool);
        g.Block(x + 15, top - 2, TuneAtlas.Full, .8f, TuneTint.Cool);
        g.Block(x + 13, top - 3, TuneAtlas.Full, .82f, TuneTint.Warm);
        g.Block(x + 14, top - 3, TuneAtlas.Full, .82f, TuneTint.Warm);

        g.Block(x + 8, top - 1, TuneAtlas.BottomHalf, .66f, TuneTint.Wood);
        g.Put(x + 8, top - 2, '|', .8f, TuneTint.Rose);
        g.Put(x + 9, top - 2, '|', .8f, TuneTint.Cool);
        g.Put(x + 9, top - 1, 'o', .7f, TuneTint.Ink);

        // A steaming mug waiting beside the laptop.
        g.Block(x - 6, top - 1, TuneAtlas.Full, .82f, TuneTint.Ink);
        g.Block(x - 5, top - 1, TuneAtlas.Full, .82f, TuneTint.Ink);
        g.Put(x - 4, top - 1, 'o', .6f, TuneTint.Ink);
        for (var k = 0; k < 3; k++)
        {
            var ph = Frac(t * .42f + k / 3f);
            var sx = x - 6 + (int)MathF.Round(MathF.Sin(t * 1.1f + k * 2f) * 1.2f);
            var sy = top - 3 - (int)MathF.Round(ph * 4f);
            g.Put(sx, sy, ph < .45f ? '~' : ph < .78f ? 'o' : '.', .62f * MathF.Sin(ph * MathF.PI) + .12f, TuneTint.Muted);
        }
    }

    private static void Poster(TuneGrid g, int x, int top, float t, int seed, TuneStageState s)
    {
        var left = x - 10;
        var right = x + 8;
        var bottom = top + 12;
        g.Frame(left, top, right, bottom, .56f, TuneTint.Wood, TuneAtlas.Id('|'), TuneAtlas.Id('-'));
        for (var y = top + 1; y < bottom; y++)
        for (var xx = left + 1; xx < right; xx++)
        {
            var n = TuneNoise.Hash(xx, y, seed + 511);
            var row = y - top;
            if (row <= 5)
            {
                // Dusk sky: stippled rose melting into warm.
                var glyph = row < 2 ? TuneAtlas.Dots : row < 4 ? TuneAtlas.Checker : TuneAtlas.Full;
                g.Set(xx, y, glyph, .26f + row * .07f + n * .06f, row < 3 ? TuneTint.Rose : TuneTint.Warm);
            }
            else if (row <= 10)
            {
                // Sun dipping behind layered hills.
                var hill1 = top + 8 + (int)MathF.Round(TuneNoise.Terrain(xx / 4f + 1.3f, seed + 513) * 2f);
                if (row == 10) g.Put(xx, y, '~', .44f, TuneTint.Warm);
                else if (y >= hill1) g.Set(xx, y, TuneAtlas.Full, .78f + n * .08f, TuneTint.CoolDeep);
                else g.Set(xx, y, TuneAtlas.Dots, .4f, TuneTint.Warm);
            }
            else
            {
                g.Put(xx, y, n > .6f ? '~' : '-', .34f + n * .14f, TuneTint.Warm);
            }
        }

        // A little sun disc in the poster.
        var sx = x - 1;
        var sy = top + 5;
        g.Block(sx - 2, sy - 1, TuneAtlas.BottomHalf, .94f, TuneTint.Warm);
        g.Block(sx - 1, sy - 1, TuneAtlas.Full, .96f, TuneTint.Warm);
        g.Block(sx, sy - 1, TuneAtlas.Full, .96f, TuneTint.Warm);
        g.Block(sx + 1, sy - 1, TuneAtlas.BottomHalf, .94f, TuneTint.Warm);
        g.Block(sx - 1, sy, TuneAtlas.BottomHalf, .9f, TuneTint.Warm);

        g.Text(x - 4, bottom + 1, "S U N S E T", .62f, TuneTint.Warm);

        // Cork board with pinned notes and snapshots to the other side of the lamp.
        var bl = x - 24;
        var br = x - 12;
        var bt = top + 1;
        var bb = top + 10;
        g.Frame(bl, bt, br, bb, .5f, TuneTint.Wood, TuneAtlas.Id('|'), TuneAtlas.Id('-'));
        for (var y = bt + 1; y < bb; y++)
        for (var xx = bl + 1; xx < br; xx++)
            g.Set(xx, y, TuneAtlas.Dots, .24f, TuneTint.Wood);

        // Three pinned cards.
        Card(g, bl + 2, bt + 2, 4, 3, TuneTint.Ink, .44f, '~', TuneTint.Warm);
        Card(g, bl + 7, bt + 1, 3, 4, TuneTint.Sky, .42f, '^', TuneTint.Sky);
        Card(g, bl + 3, bt + 6, 4, 2, TuneTint.Rose, .46f, '*', TuneTint.Warm);
        g.Put(bl + 3, bt + 1, '*', .9f, TuneTint.Rose);
        g.Put(bl + 8, bt, '*', .9f, TuneTint.Warm);
        g.Put(bl + 4, bt + 5, '*', .9f, TuneTint.Cool);
    }

    private static void Card(TuneGrid g, int x, int y, int w, int h, TuneTint paperTint, float light, char mark, TuneTint markTint)
    {
        g.Fill(x, y, x + w, y + h, TuneAtlas.Checker, light, paperTint);
        g.Put(x + w / 2, y + h / 2, mark, MathF.Min(1f, light + .34f), markTint);
        g.Put(x, y, '+', light + .1f, paperTint);
        g.Put(x + w - 1, y + h - 1, '+', light + .1f, paperTint);
    }

    private static void Record(TuneGrid g, int x, int groundY, float t, int seed, in FoliaAudio audio, TuneStageState s)
    {
        var listening = s.Act == TuneAct.Listen;
        var fast = listening && MathF.Abs(s.ActorWorldX - .42f * s.WorldCells) < s.Cols * .2f;
        var spinRate = fast ? 15f : 6f;
        var wood = TuneTint.Wood;

        // Sideboard.
        for (var xx = x - 18; xx <= x + 18; xx++)
        {
            var n = TuneNoise.Hash(xx, groundY, seed + 521);
            g.Block(xx, groundY - 4, TuneAtlas.Full, .64f + n * .07f, wood);
            g.Block(xx, groundY - 3, TuneAtlas.Full, .44f + n * .05f, wood);
            g.Block(xx, groundY - 2, TuneAtlas.Full, .4f + n * .05f, wood);
            g.Block(xx, groundY - 1, TuneAtlas.Full, .3f, wood);
        }

        // Cubby with leaning records on the left, a drawer on the right.
        for (var y = groundY - 3; y <= groundY - 2; y++)
        for (var xx = x - 16; xx <= x - 5; xx++)
            g.Block(xx, y, TuneAtlas.Checker, .2f, TuneTint.CoolDeep);

        g.Block(x - 15, groundY - 2, TuneAtlas.Full, .78f, TuneTint.Warm);
        g.Block(x - 15, groundY - 3, TuneAtlas.Full, .7f, TuneTint.Warm);
        g.Block(x - 14, groundY - 2, TuneAtlas.Full, .72f, TuneTint.Rose);
        g.Block(x - 14, groundY - 3, TuneAtlas.Full, .64f, TuneTint.Rose);
        g.Block(x - 12, groundY - 2, TuneAtlas.Full, .74f, TuneTint.Cool);
        g.Block(x - 12, groundY - 3, TuneAtlas.Full, .7f, TuneTint.Cool);
        g.Block(x - 9, groundY - 2, TuneAtlas.Full, .68f, TuneTint.Green);
        g.Block(x - 9, groundY - 3, TuneAtlas.Full, .62f, TuneTint.Green);

        for (var xx = x + 1; xx <= x + 16; xx++)
        {
            g.Block(xx, groundY - 3, TuneAtlas.Full, .5f, wood);
            g.Block(xx, groundY - 2, TuneAtlas.Full, .46f, wood);
        }

        g.Put(x + 8, groundY - 3, 'o', .86f, TuneTint.Warm);

        // Turntable plinth and the vinyl record, seen slightly from above.
        var deckTint = s.Reduce ? TuneTint.Ink : TuneTint.Ink;
        for (var xx = x - 11; xx <= x + 11; xx++)
            g.Block(xx, groundY - 5, TuneAtlas.Full, .66f + TuneNoise.Hash(xx, 2, seed) * .06f, wood);
        g.Text(x - 10, groundY - 5, "+-------------------+", .0f, wood);

        var vinylTint = g.GlyphAt(x, 0) == 255 ? TuneTint.Deep : TuneTint.Deep;
        _ = vinylTint;
        _ = deckTint;
        // Disc: an ellipse 13 cells wide and 5 rows tall.
        DrawRecord(g, x - 1, groundY - 9, t, spinRate, seed, s);

        // Tonearm.
        g.Put(x + 8, groundY - 10, 'o', .82f, TuneTint.Ink);
        g.Put(x + 7, groundY - 9, '\\', .72f, TuneTint.Ink);
        g.Put(x + 6, groundY - 8, '\\', .72f, TuneTint.Ink);
        g.Put(x + 5, groundY - 8, '-', .72f, TuneTint.Ink);

        // Two upright speakers flanking the sideboard.
        Speaker(g, x - 25, groundY, 0, s.Excite);
        Speaker(g, x + 20, groundY, 1, s.Excite);

        // Equaliser poster on the wall: frozen sound bars, breathing with the music.
        var pl = x - 12;
        var pt = 20;
        var pr = x + 10;
        var pb = pt + 12;
        g.Frame(pl, pt, pr, pb, .55f, wood, TuneAtlas.Id('|'), TuneAtlas.Id('-'));
        for (var y = pt + 1; y < pb; y++)
        for (var xx = pl + 1; xx < pr; xx++)
            g.Set(xx, y, TuneAtlas.Dots, .14f, TuneTint.CoolDeep);
        var bars = 16;
        for (var i = 0; i < bars; i++)
        {
            var level = .35f + .3f * TuneNoise.Hash(i, 3, seed + 531) + .18f * MathF.Sin(t * 2.1f + i * .75f) + s.Excite * .35f * audio.Beat;
            var h = Math.Clamp((int)MathF.Round(2 + level * 6f), 1, 8);
            var bx = pl + 2 + i;
            for (var k = 0; k < h; k++)
            {
                var tint = i % 4 == 0 ? TuneTint.Warm : i % 4 == 1 ? TuneTint.Rose : i % 4 == 2 ? TuneTint.Cool : TuneTint.Green;
                g.Block(bx, pb - 2 - k, k == h - 1 ? TuneAtlas.TopHalf : TuneAtlas.Full, .62f + .2f * (k / 8f), tint);
            }
        }

        g.Text(x - 3, pb + 1, "S I D E  A", .56f, TuneTint.Warm);

        // A shelf of leaning sleeves above the speakers on the left.
        for (var xx = x - 26; xx <= x - 14; xx++) g.Put(xx, 31, '=', .5f, wood);
        Sleeve(g, x - 25, 26, TuneTint.Warm);
        Sleeve(g, x - 22, 27, TuneTint.Rose);
        Sleeve(g, x - 19, 25, TuneTint.Cool);
        g.Text(x - 26, 32, "[VINYL]", .5f, TuneTint.Muted);
    }

    private static void DrawRecord(TuneGrid g, int cx, int cy, float t, float spinRate, int seed, TuneStageState s)
    {
        // cy is the middle row of the disc; the ellipse spans five rows.
        var vinyl = s.Reduce ? TuneTint.Ink : TuneTint.Ink;
        _ = vinyl;
        var vinylTint = TuneTint.CoolDeep;
        var light = s.Reduce ? 0f : 0f;
        _ = light;
        // Rows: top arc, three full rows, bottom arc.
        for (var xx = cx - 4; xx <= cx + 4; xx++) g.Block(xx, cy - 2, TuneAtlas.TopHalf, .22f, vinylTint);
        for (var xx = cx - 6; xx <= cx + 6; xx++)
        {
            g.Block(xx, cy - 1, TuneAtlas.Full, .3f, TuneTint.Deep);
            g.Block(xx, cy, TuneAtlas.Full, .34f, TuneTint.Deep);
            g.Block(xx, cy + 1, TuneAtlas.Full, .3f, TuneTint.Deep);
        }

        for (var xx = cx - 5; xx <= cx + 5; xx++) g.Block(xx, cy + 2, TuneAtlas.BottomHalf, .24f, TuneTint.Deep);
        // Groove glints.
        g.Put(cx - 4, cy - 1, '~', .42f, TuneTint.Ink);
        g.Put(cx + 4, cy, '-', .44f, TuneTint.Ink);
        g.Put(cx - 3, cy + 1, '.', .34f, TuneTint.Ink);

        // Label and spinning spindle mark.
        for (var xx = cx - 2; xx <= cx + 2; xx++)
        {
            g.Block(xx, cy - 1, TuneAtlas.Full, .9f, TuneTint.Warm);
            g.Block(xx, cy, TuneAtlas.Full, .88f, TuneTint.Warm);
        }

        g.Put(cx - 2, cy - 1, ' ', .0f, TuneTint.Warm);
        var frame = ((int)MathF.Floor(t * spinRate) & 3);
        g.Put(cx - 1, cy, frame % 2 == 0 ? '|' : '/', .96f, TuneTint.Ink);
        g.Put(cx, cy - 1, frame < 2 ? '-' : '\\', .96f, TuneTint.Ink);
        g.Put(cx + 1, cy, frame % 2 == 0 ? '|' : '\\', .96f, TuneTint.Ink);
        g.Put(cx, cy, 'o', .96f, TuneTint.Ink);
        g.Set(cx, cy - 1, TuneAtlas.Dots, .96f, TuneTint.Ink);
        g.Put(cx - 1, cy - 1, ' ', 0, TuneTint.Ink);
        g.Set(cx - 1, cy - 1, TuneAtlas.Dots, .9f, TuneTint.Ink);
        g.Set(cx + 1, cy - 1, TuneAtlas.Dots, .9f, TuneTint.Ink);
        g.Put(cx - 2, cy + 1, 'o', .8f, TuneTint.Ink);
        g.Put(cx + 2, cy + 1, 'o', .8f, TuneTint.Ink);
    }

    private static void Speaker(TuneGrid g, int x, int groundY, int index, float excite)
    {
        var wood = TuneTint.Wood;
        for (var y = groundY - 8; y < groundY; y++)
        {
            g.Block(x, y, TuneAtlas.Full, y == groundY - 8 ? .66f : .5f, wood);
            g.Block(x + 1, y, TuneAtlas.Full, y == groundY - 8 ? .7f : .54f, wood);
            g.Block(x + 2, y, TuneAtlas.Full, .3f, TuneTint.Deep);
            g.Block(x + 3, y, TuneAtlas.Full, .3f, TuneTint.Deep);
            g.Block(x + 4, y, TuneAtlas.Full, y == groundY - 8 ? .7f : .54f, wood);
            g.Block(x + 5, y, TuneAtlas.Full, y == groundY - 8 ? .66f : .5f, wood);
        }

        // Woofer: a pulsing stippled cone.
        var pulse = .5f + .5f * MathF.Sin((index == 0 ? 1.2f : 2.1f) + excite * 2f);
        g.Block(x + 1, groundY - 6, TuneAtlas.Checker, .52f + pulse * .2f, TuneTint.Ink);
        g.Block(x + 2, groundY - 6, TuneAtlas.Full, .62f + pulse * .24f, TuneTint.Ink);
        g.Block(x + 3, groundY - 6, TuneAtlas.Full, .62f + pulse * .24f, TuneTint.Ink);
        g.Block(x + 4, groundY - 6, TuneAtlas.Checker, .52f + pulse * .2f, TuneTint.Ink);
        g.Block(x + 1, groundY - 5, TuneAtlas.Full, .62f + pulse * .24f, TuneTint.Ink);
        g.Block(x + 2, groundY - 5, TuneAtlas.Full, .86f, TuneTint.Warm);
        g.Block(x + 3, groundY - 5, TuneAtlas.Full, .86f, TuneTint.Warm);
        g.Block(x + 4, groundY - 5, TuneAtlas.Full, .62f + pulse * .24f, TuneTint.Ink);
        g.Block(x + 1, groundY - 4, TuneAtlas.Checker, .52f + pulse * .2f, TuneTint.Ink);
        g.Block(x + 2, groundY - 4, TuneAtlas.Full, .62f + pulse * .24f, TuneTint.Ink);
        g.Block(x + 3, groundY - 4, TuneAtlas.Full, .62f + pulse * .24f, TuneTint.Ink);
        g.Block(x + 4, groundY - 4, TuneAtlas.Checker, .52f + pulse * .2f, TuneTint.Ink);
        g.Block(x + 2, groundY - 2, TuneAtlas.Full, .7f, TuneTint.Warm);
        g.Block(x + 3, groundY - 2, TuneAtlas.Full, .7f, TuneTint.Warm);
    }

    private static void Sleeve(TuneGrid g, int x, int y, TuneTint tint)
    {
        for (var dy = 0; dy < 5; dy++)
        for (var dx = 0; dx < 5; dx++)
        {
            var edge = dx == 0 || dy == 0 || dx == 4 || dy == 4;
            g.Block(x + dx, y + dy, edge ? TuneAtlas.Full : TuneAtlas.Checker, edge ? .62f : .38f, tint);
        }

        g.Put(x + 2, y + 2, 'o', .9f, TuneTint.Ink);
        g.Put(x + 1, y + 2, 'o', .9f, TuneTint.Ink);
        g.Set(x + 2, y + 2, TuneAtlas.Dots, .95f, TuneTint.Ink);
        g.Put(x + 1, y + 2, ' ', .0f, TuneTint.Ink);
        g.Set(x + 1, y + 2, TuneAtlas.Dots, .95f, TuneTint.Ink);
    }

    private static void TeaCorner(TuneGrid g, int x, int groundY, float t, int seed)
    {
        var wood = TuneTint.Wood;
        // Cabinet.
        for (var xx = x - 14; xx <= x + 14; xx++)
        {
            var n = TuneNoise.Hash(xx, groundY, seed + 541);
            g.Block(xx, groundY - 4, TuneAtlas.Full, .66f + n * .06f, wood);
            g.Block(xx, groundY - 3, TuneAtlas.Full, .46f + n * .05f, wood);
            g.Block(xx, groundY - 2, TuneAtlas.Full, .42f + n * .05f, wood);
            g.Block(xx, groundY - 1, TuneAtlas.Full, .3f, wood);
        }

        for (var xx = x - 12; xx <= x - 6; xx++)
        {
            g.Block(xx, groundY - 3, TuneAtlas.Full, .54f, wood);
            g.Block(xx, groundY - 2, TuneAtlas.Full, .5f, wood);
        }

        g.Put(x - 9, groundY - 3, 'o', .86f, TuneTint.Warm);
        g.Put(x + 3, groundY - 3, 'o', .86f, TuneTint.Warm);
        g.Put(x + 11, groundY - 3, 'o', .86f, TuneTint.Warm);

        // Kettle on the counter.
        var kx = x - 7;
        for (var y = groundY - 8; y <= groundY - 6; y++)
        for (var xx = kx - 2; xx <= kx + 2; xx++)
            g.Block(xx, y, TuneAtlas.Full, .66f + (groundY - y) * .05f, TuneTint.Rose);
        g.Block(kx - 1, groundY - 9, TuneAtlas.BottomHalf, .74f, wood);
        g.Block(kx, groundY - 9, TuneAtlas.BottomHalf, .74f, wood);
        g.Put(kx - 3, groundY - 8, '-', .68f, wood);
        g.Put(kx + 2, groundY - 9, 'o', .76f, wood);

        // Steam curling up from the spout.
        for (var k = 0; k < 4; k++)
        {
            var ph = Frac(t * .38f + k / 4f);
            var sx = kx - 4 + k + (int)MathF.Round(MathF.Sin(t * 1.2f + k * 1.8f) * 1.4f);
            var sy = groundY - 11 - (int)MathF.Round(ph * 6f);
            g.Put(sx, sy, ph < .4f ? '~' : ph < .75f ? 'o' : '.', .58f * MathF.Sin(ph * MathF.PI) + .12f, TuneTint.Muted);
        }

        // Cups and saucers.
        g.Block(x + 1, groundY - 5, TuneAtlas.Full, .84f, TuneTint.Ink);
        g.Block(x + 2, groundY - 5, TuneAtlas.Full, .84f, TuneTint.Ink);
        g.Block(x + 3, groundY - 5, TuneAtlas.BottomHalf, .84f, TuneTint.Rose);
        g.Put(x + 4, groundY - 5, 'o', .72f, TuneTint.Ink);
        g.Put(x + 1, groundY - 6, '~', .44f, TuneTint.Muted);
        g.Put(x + 3, groundY - 7, '~', .36f, TuneTint.Muted);
        g.Block(x + 6, groundY - 5, TuneAtlas.Full, .8f, TuneTint.Ink);
        g.Block(x + 7, groundY - 5, TuneAtlas.BottomHalf, .8f, TuneTint.Warm);

        // A jar of honey / biscuits.
        g.Block(x + 10, groundY - 7, TuneAtlas.Full, .62f, TuneTint.Warm);
        g.Block(x + 11, groundY - 7, TuneAtlas.Full, .58f, TuneTint.Warm);
        g.Block(x + 10, groundY - 6, TuneAtlas.Full, .72f, TuneTint.Warm);
        g.Block(x + 11, groundY - 6, TuneAtlas.Full, .68f, TuneTint.Warm);
        g.Block(x + 10, groundY - 5, TuneAtlas.Full, .56f, TuneTint.Warm);
        g.Block(x + 11, groundY - 5, TuneAtlas.Full, .52f, TuneTint.Warm);

        // Wall shelf with tins, books and a trailing plant.
        for (var xx = x - 15; xx <= x + 15; xx++) g.Block(xx, 29, TuneAtlas.Full, .58f, wood);
        g.Block(x - 15, 30, TuneAtlas.BottomHalf, .46f, wood);
        g.Block(x + 15, 30, TuneAtlas.BottomHalf, .46f, wood);

        Tin(g, x - 13, 26, 2, 3, TuneTint.Rose, .7f);
        Tin(g, x - 10, 27, 3, 2, TuneTint.Warm, .66f);
        Tin(g, x - 5, 26, 2, 3, TuneTint.Green, .66f);
        Tin(g, x - 2, 27, 3, 2, TuneTint.Cool, .66f);
        g.Put(x + 3, 27, '|', .68f, TuneTint.Wood);
        g.Put(x + 4, 27, '|', .58f, TuneTint.Rose);
        g.Put(x + 5, 27, '|', .64f, TuneTint.Green);
        g.Put(x + 6, 27, '|', .6f, TuneTint.Cool);
        Plant(g, x + 11, 28, 4, .55f, t, seed + 13);

        // Hanging TEA sign.
        var signX = x + 3;
        g.Put(signX + 1, 21, '|', .48f, wood);
        g.Put(signX + 8, 21, '|', .48f, wood);
        g.Frame(signX, 22, signX + 9, 27, .62f, wood, TuneAtlas.Id('|'), TuneAtlas.Id('-'));
        for (var y = 23; y < 27; y++)
        for (var xx = signX + 1; xx < signX + 9; xx++)
            g.Set(xx, y, TuneAtlas.Checker, .26f, TuneTint.Muted);
        g.Put(signX + 2, 24, 'T', .92f, TuneTint.Warm);
        g.Put(signX + 4, 24, 'E', .92f, TuneTint.Warm);
        g.Put(signX + 6, 24, 'A', .92f, TuneTint.Warm);
        g.Put(signX + 2, 26, '~', .54f, TuneTint.Warm);
        g.Put(signX + 3, 26, '~', .54f, TuneTint.Warm);
        g.Put(signX + 4, 26, '~', .54f, TuneTint.Warm);
        g.Put(signX + 5, 26, '~', .54f, TuneTint.Warm);
        g.Put(signX + 6, 26, '~', .54f, TuneTint.Warm);
        g.Put(signX + 7, 26, '~', .54f, TuneTint.Warm);
    }

    private static void Tin(TuneGrid g, int x, int y, int w, int h, TuneTint tint, float light)
    {
        for (var iy = 0; iy < h; iy++)
        for (var ix = 0; ix < w; ix++)
            g.Block(x + ix, y + iy, TuneAtlas.Full, light - iy * .04f, tint);
        g.Block(x, y, TuneAtlas.Full, MathF.Min(1f, light + .16f), TuneTint.Ink);
    }

    private static void Rug(TuneGrid g, int x, int groundY, TuneTint tintRose, TuneTint tintWarm, TuneTint tintCool)
    {
        var top = groundY + 5;
        ReadOnlySpan<int> insets = [5, 3, 1, 0, 0, 1, 2, 4];
        for (var row = 0; row < insets.Length; row++)
        {
            var y = top + row;
            var inset = insets[row];
            for (var xx = x - 26 + inset; xx <= x + 26 - inset; xx++)
            {
                var border = row == 0 || row == insets.Length - 1 || xx <= x - 26 + inset + 1 || xx >= x + 26 - inset - 1;
                if (border)
                {
                    g.Block(xx, y, TuneAtlas.Checker, .5f, tintWarm);
                    continue;
                }

                var band = Wrap(xx - (x - 26), 9);
                if (band is 0 or 1) g.Block(xx, y, TuneAtlas.Full, .46f, tintRose);
                else if (band is 4) g.Block(xx, y, TuneAtlas.Checker, .44f, tintCool);
                else if (band is 6 or 7) g.Block(xx, y, TuneAtlas.Full, .38f, tintWarm);
                else g.Block(xx, y, TuneAtlas.Full, .3f, tintRose);
            }
        }

        // Fringe at the two ends.
        for (var row = 1; row < insets.Length - 1; row++)
        {
            var y = top + row;
            g.Put(x - 27, y, '\'', .48f, tintWarm);
            g.Put(x + 27, y, '\'', .48f, tintWarm);
        }
    }

    private static void Sofa(TuneGrid g, int x, int groundY, float t, int seed)
    {
        var rose = TuneTint.Rose;
        // Backrest.
        for (var y = groundY - 10; y <= groundY - 5; y++)
        for (var xx = x - 16; xx <= x + 16; xx++)
        {
            var n = TuneNoise.Hash(xx, y, seed + 551);
            if (y == groundY - 10 && (xx < x - 13 || xx > x + 13)) continue;
            var light = .52f + n * .07f + (y == groundY - 10 ? .08f : 0);
            g.Block(xx, y, TuneAtlas.Full, light, rose);
        }

        // Cushion seams on the back.
        for (var y = groundY - 9; y <= groundY - 5; y++)
        {
            g.Put(x - 5, y, '|', .32f, rose);
            g.Put(x + 6, y, '|', .32f, rose);
            g.Put(x, y, '|', .3f, rose);
        }

        // Armrests.
        for (var y = groundY - 8; y <= groundY - 2; y++)
        {
            g.Block(x - 19, y, TuneAtlas.Full, .46f, rose);
            g.Block(x - 18, y, TuneAtlas.Full, .44f, rose);
            g.Block(x - 17, y, TuneAtlas.Full, y == groundY - 8 ? .62f : .5f, rose);
            g.Block(x + 17, y, TuneAtlas.Full, y == groundY - 8 ? .62f : .5f, rose);
            g.Block(x + 18, y, TuneAtlas.Full, .44f, rose);
            g.Block(x + 19, y, TuneAtlas.Full, .46f, rose);
        }

        // Seat cushions.
        for (var y = groundY - 4; y <= groundY - 2; y++)
        for (var xx = x - 17; xx <= x + 17; xx++)
        {
            var n = TuneNoise.Hash(xx, y, seed + 553);
            g.Block(xx, y, TuneAtlas.Full, (y == groundY - 4 ? .68f : .56f) + n * .06f, rose);
        }

        for (var y = groundY - 4; y <= groundY - 2; y++)
        {
            g.Put(x - 5, y, '|', .34f, rose);
            g.Put(x + 6, y, '|', .34f, rose);
        }

        // Skirt and small feet.
        for (var xx = x - 17; xx <= x + 17; xx++) g.Block(xx, groundY - 1, TuneAtlas.Full, .36f + TuneNoise.Hash(xx, groundY, seed) * .06f, TuneTint.Wood);
        g.Block(x - 16, groundY, TuneAtlas.BottomHalf, .32f, TuneTint.Wood);
        g.Block(x + 16, groundY, TuneAtlas.BottomHalf, .32f, TuneTint.Wood);

        // A warm throw over the right arm and a pale cushion on the left.
        for (var y = groundY - 10; y <= groundY - 5; y++)
        for (var xx = x + 9; xx <= x + 16; xx++)
        {
            var stripe = Wrap(xx - (x + 9), 3) == 0;
            g.Block(xx, y, stripe ? TuneAtlas.Full : TuneAtlas.Checker, stripe ? .72f : .5f, stripe ? TuneTint.Warm : TuneTint.Wood);
        }

        g.Text(x + 9, groundY - 4, "'", .52f, TuneTint.Warm);
        g.Text(x + 13, groundY - 4, "'", .52f, TuneTint.Warm);
        g.Text(x + 11, groundY - 4, "'", .52f, TuneTint.Warm);

        for (var y = groundY - 9; y <= groundY - 6; y++)
        for (var xx = x - 14; xx <= x - 9; xx++)
        {
            var corner = (xx == x - 14 || xx == x - 9) && (y == groundY - 9 || y == groundY - 6);
            if (corner) continue;
            g.Block(xx, y, TuneAtlas.Full, .82f + TuneNoise.Hash(xx, y, seed) * .06f, TuneTint.Warm);
        }

        g.Put(x - 12, groundY - 8, 'o', .62f, TuneTint.Warm);
        g.Put(x - 11, groundY - 8, 'o', .62f, TuneTint.Warm);

        // The cat asleep on the seat, with a swaying tail.
        var catX = x - 9;
        g.Text(catX - 3, groundY - 6, " /\\_/\\ ", .86f, TuneTint.Ink);
        g.Text(catX - 3, groundY - 5, "( -.- )", .86f, TuneTint.Ink);
        var tail = catX + 3 + ((int)MathF.Floor(t * 1.4f) & 1);
        g.Put(tail, groundY - 4, '~', .82f, TuneTint.Ink);
        var twitch = MathF.Sin(t * 2.6f) > .7f;
        if (twitch)
        {
            g.Put(catX - 2, groundY - 7, '^', .7f, TuneTint.Ink);
            g.Put(catX + 1, groundY - 7, '^', .7f, TuneTint.Ink);
        }
    }

    private static void FloorLamp(TuneGrid g, int x, int groundY, float t)
    {
        var flicker = .88f + .12f * MathF.Sin(t * 5.3f);
        for (var y = 25; y < groundY - 1; y++) g.Put(x, y, '|', .52f, TuneTint.Wood);
        g.Text(x - 2, groundY - 1, "===", .6f, TuneTint.Wood);
        g.Text(x - 2, 23, " .-. ", .76f, TuneTint.Warm);
        g.Text(x - 3, 24, "/   \\", .84f, TuneTint.Warm);
        g.Text(x - 2, 25, "`-'", .7f, TuneTint.Warm);
        g.Text(x - 3, 24, "/ * \\", .96f * flicker, TuneTint.Warm);
        Glow(g, x, 24, 9f, 7f, 1.0f * flicker, TuneTint.Warm, dither: true);
    }

    private static void Bookshelf(TuneGrid g, int x, int groundY, int seed)
    {
        var wood = TuneTint.Wood;
        var top = groundY - 22;
        for (var y = top; y < groundY; y++)
        {
            g.Block(x - 12, y, TuneAtlas.Full, y == top ? .66f : .52f, wood);
            g.Block(x + 12, y, TuneAtlas.Full, y == top ? .66f : .52f, wood);
        }

        for (var xx = x - 11; xx <= x + 11; xx++)
        {
            g.Block(xx, top, TuneAtlas.Full, .66f, wood);
            g.Block(xx, groundY - 1, TuneAtlas.Full, .42f, wood);
        }

        var shelves = new[] { top + 1, top + 6, top + 11, top + 16 };
        var shelfBottoms = new[] { top + 5, top + 10, top + 15, top + 20 };
        var tintCycle = new[] { TuneTint.Warm, TuneTint.Rose, TuneTint.Cool, TuneTint.Green, TuneTint.Muted, TuneTint.Warm };

        for (var sh = 0; sh < shelves.Length; sh++)
        {
            var sy = shelves[sh];
            var sb = shelfBottoms[sh];
            for (var xx = x - 11; xx <= x + 11; xx++)
                g.Block(xx, sb + 1, TuneAtlas.Full, .6f, wood);

            for (var y = sy; y <= sb; y++)
            for (var xx = x - 11; xx <= x + 11; xx++)
                g.Set(xx, y, TuneAtlas.Dots, .14f, TuneTint.CoolDeep);

            // Fill the shelf with books of mixed widths, heights and colours.
            var cursor = x - 10;
            var book = 0;
            while (cursor <= x + 10)
            {
                var hsh = TuneNoise.Hash(book, sh * 7 + 3, seed + 561);
                var hsh2 = TuneNoise.Hash(book, sh * 7 + 9, seed + 561);
                var width = hsh > .72f ? 3 : hsh > .4f ? 2 : 1;
                if (cursor + width - 1 > x + 10) break;
                if (hsh2 > .84f)
                {
                    cursor += 1 + (int)(hsh * 2);
                    book++;
                    continue;
                }

                var height = Math.Clamp(2 + (int)MathF.Round(hsh2 * 3f), 2, sb - sy + 1);
                var tint = tintCycle[(int)(hsh2 * 17f) % tintCycle.Length];
                for (var dx = 0; dx < width; dx++)
                for (var dy = 0; dy < height; dy++)
                    g.Block(cursor + dx, sb - dy, dy == height - 1 ? TuneAtlas.TopHalf : TuneAtlas.Full, .58f + hsh * .22f - dy * .02f, tint);
                if (hsh > .55f && width > 1) g.Put(cursor + width / 2, sb - height + 1, '*', .86f, TuneTint.Warm);
                cursor += width + (hsh2 > .68f && width < 3 ? 1 : 0);
                book++;
            }
        }

        // A framed photo of mountains on the very top.
        g.Text(x - 6, top - 6, "+-----+", .56f, wood);
        g.Text(x - 6, top - 5, "| ^ ^ |", .74f, TuneTint.Cool);
        g.Text(x - 6, top - 4, "|/\\/\\|", .7f, TuneTint.Green);
        g.Text(x - 6, top - 3, "+-----+", .56f, wood);
        g.Put(x - 2, top - 7, '*', .86f, TuneTint.Warm);
    }

    private static void Plant(TuneGrid g, int x, int groundY, int height, float scale, float t, int seed)
    {
        // Terracotta pot.
        var potW = Math.Max(2, (int)MathF.Round(3 * scale));
        for (var k = 0; k < 3; k++)
        {
            var w = potW + (k == 0 ? 1 : 0);
            for (var dx = -w / 2; dx <= w / 2; dx++)
                g.Block(x + dx, groundY - 3 + k, TuneAtlas.Full, .56f + k * .06f, k == 0 ? TuneTint.Rose : TuneTint.Wood);
        }

        var sway = (int)MathF.Round(MathF.Sin(t * .9f + x * .3f) * .6f);
        var stemTop = groundY - 3 - height;
        for (var y = groundY - 3; y >= stemTop; y--) g.Put(x + sway, y, '|', .56f, TuneTint.Green);
        var leaves = 4 + (int)(scale * 2);
        for (var i = 0; i < leaves; i++)
        {
            var h = TuneNoise.Hash(i, 2, seed + 571);
            var side = i % 2 == 0 ? -1 : 1;
            var ly = stemTop + 1 + (int)(h * (height - 2f));
            var len = Math.Max(1, (int)MathF.Round((1.6f + h * 2.2f) * scale));
            for (var k = 1; k <= len; k++)
            {
                var lx = x + sway + side * k;
                g.Block(lx, ly - (k > 1 ? 1 : 0), k == len ? TuneAtlas.Checker : TuneAtlas.Full, .52f + h * .24f, (k + i) % 3 == 0 ? TuneTint.Green : TuneTint.Wood);
            }
        }

        g.Block(x + sway, stemTop, TuneAtlas.Full, .74f, TuneTint.Green);
        g.Block(x + sway - 1, stemTop - 1, TuneAtlas.Checker, .62f, TuneTint.Green);
        g.Block(x + sway + 1, stemTop - 1, TuneAtlas.Checker, .58f, TuneTint.Green);
    }

    private static void Clock(TuneGrid g, int x, int y, float t, int seed)
    {
        // A small round wall clock: rim, face, ticking hands.
        var rim = TuneTint.Wood;
        g.Text(x - 3, y, ".-----.", .6f, rim);
        g.Text(x - 3, y + 1, "|     |", .6f, rim);
        g.Text(x - 3, y + 2, "|     |", .6f, rim);
        g.Text(x - 3, y + 3, "|     |", .6f, rim);
        g.Text(x - 3, y + 4, "|     |", .6f, rim);
        g.Text(x - 3, y + 5, "'-----'", .6f, rim);
        for (var yy = y + 1; yy <= y + 4; yy++)
        for (var xx = x - 2; xx <= x + 2; xx++)
            g.Set(xx, yy, TuneAtlas.Dots, .2f, TuneTint.Muted);

        g.Put(x, y + 1, '|', .7f, TuneTint.Warm);
        g.Put(x - 2, y + 2, '-', .66f, TuneTint.Warm);
        g.Put(x + 2, y + 3, '-', .66f, TuneTint.Warm);
        g.Put(x, y + 5, '|', .62f, TuneTint.Warm);

        var minute = t * 2f;
        var hour = t * .18f + 1.2f;
        var cx = x;
        var cy = y + 2.7f;
        for (var k = 1; k <= 2; k++)
        {
            var a = minute - MathF.PI / 2f;
            g.Put((int)MathF.Round(cx + MathF.Cos(a) * k * .9f), (int)MathF.Round(cy + MathF.Sin(a) * k * .8f), '*', .88f, TuneTint.Ink);
        }

        var ha = hour - MathF.PI / 2f;
        g.Put((int)MathF.Round(cx + MathF.Cos(ha) * 1.5f), (int)MathF.Round(cy + MathF.Sin(ha) * 1.1f), 'o', .9f, TuneTint.Ink);
        g.Put(x, y + 3, 'o', .92f, TuneTint.Rose);
        g.Put(x, y - 2, 'o', .56f, rim);
    }

    // ------------------------------------------------------------------ scene 3: snow

    private static int SnowFarRidge(int cols, int rows, int wx, int seed)
    {
        var t1 = TuneNoise.Terrain(wx / 27f + 2.4f, seed + 31);
        var t2 = TuneNoise.Terrain(wx / 10f + 5.8f, seed + 37);
        var t3 = TuneNoise.Hash(wx, 3, seed + 29);
        return TuneStage.HorizonRow(rows) - 2 - (int)MathF.Round(rows * (.17f * t1 + .07f * t2 + .028f * t3));
    }

    private static int SnowMidRidge(int cols, int rows, int wx, int seed)
    {
        var t1 = TuneNoise.Terrain(wx / 20f + 6.2f, seed + 51);
        var t2 = TuneNoise.Terrain(wx / 7f + 1.4f, seed + 53);
        var t3 = TuneNoise.Hash(wx, 5, seed + 57);
        return TuneStage.HorizonRow(rows) + 5 - (int)MathF.Round(rows * (.07f * t1 + .032f * t2 + .016f * t3));
    }

    private static void Snow(TuneGrid g, TuneStageState s, TuneTints tints, in FoliaAudio audio)
    {
        var cols = g.Cols;
        var rows = g.Rows;
        var floor = g.Floor;
        var horizon = g.Horizon;
        var seed = s.Seed + 4000;
        var t = s.T;
        var cam = (int)s.Cam;
        var farCam = (int)MathF.Floor(cam * .18f);
        var midCam = (int)MathF.Floor(cam * .45f);
        var moonX = cols * .26f;
        var moonY = rows * .245f;
        var moonR = rows * .105f;

        Stars(g, 0, horizon - 4, t, seed, .975f, 0, .85f);

        // Wind-blown snow clouds forming a soft ceiling.
        for (var i = 0; i < 7; i++)
        {
            var bx = Wrap((int)(TuneNoise.Hash(i, 2, seed + 3) * (cols + 70) + t * (2.6f + i * .5f)) - farCam, cols + 70) - 28;
            var by = (int)(rows * (.06f + .03f * i)) + (int)MathF.Round(MathF.Sin(t * .4f + i * 1.7f) * 1.1f);
            Cloud(g, bx, by, i, .34f - i * .02f, i % 2 == 0 ? TuneTint.Cool : TuneTint.Muted);
        }

        // The moon, halo and a few far snowflakes catching its light.
        Disc(g, moonX, moonY, moonR, t, seed, TuneTint.Warm, .93f, craters: true, halo: .56f);
        Halo(g, moonX, moonY, moonR, t, .66f, TuneTint.Warm, seed);

        // Far snow-capped alps.
        for (var x = 0; x < cols; x++)
        {
            var wx = x + farCam;
            var ridge = SnowFarRidge(cols, rows, wx, seed);
            for (var y = ridge; y <= floor; y++)
            {
                var n = TuneNoise.Hash(wx, y, seed + 41);
                var depth = y - ridge;
                if (depth <= 2)
                {
                    var c = depth == 0 ? (n > .5f ? '^' : 'A') : (n > .62f ? 'A' : n > .3f ? '*' : 'x');
                    g.Put(x, y, c, .84f - depth * .1f + n * .1f, TuneTint.Sky);
                }
                else
                {
                    var c = "xXo=#%/\\|"[Math.Min(8, (int)(n * 9))];
                    var light = .42f - depth * .012f + n * .16f;
                    g.Put(x, y, c, light, depth < 7 ? TuneTint.Cool : TuneTint.CoolDeep);
                }
            }
        }

        // Mid ridge: snowy foothills with small pines.
        for (var x = 0; x < cols; x++)
        {
            var wx = x + midCam;
            var ridge = SnowMidRidge(cols, rows, wx, seed);
            for (var y = ridge; y <= floor; y++)
            {
                var n = TuneNoise.Hash(wx, y, seed + 61);
                var depth = y - ridge;
                if (y == ridge) g.Put(x, y, n > .5f ? '^' : 'A', .7f, TuneTint.Sky);
                else
                {
                    var c = depth < 2 ? (n > .5f ? 'A' : '*') : "xXo=#%/\\|"[Math.Min(8, (int)(n * 9))];
                    var light = (depth < 2 ? .62f : .34f) - depth * .01f + n * .14f;
                    g.Put(x, y, c, light, depth < 2 ? TuneTint.Sky : n > .7f ? TuneTint.Cool : TuneTint.CoolDeep);
                }
            }
        }

        var firstK = (midCam - 9) / 11 - 1;
        var lastK = (midCam + cols + 9) / 11 + 1;
        for (var k = firstK; k <= lastK; k++)
        {
            var wx = k * 11 + (int)MathF.Round(TuneNoise.Hash(k, 5, seed + 67) * 6);
            var sx = wx - midCam;
            if (sx < -7 || sx > cols + 7) continue;
            var baseRow = SnowMidRidge(cols, rows, wx, seed);
            var size = 5 + (int)(TuneNoise.Hash(k, 9, seed + 67) * 5);
            Pine(g, sx, baseRow, size, .5f + .06f * TuneNoise.Hash(k, 2, seed), k % 2 == 0 ? TuneTint.CoolDeep : TuneTint.Green, seed + k, snow: true);
        }

        // Snow field with drifts and texture.
        for (var x = 0; x < cols; x++)
        {
            var wx = x + cam;
            var ground = floor;
            for (var y = ground; y < rows; y++)
            {
                var n = TuneNoise.Hash(wx, y, seed + 91);
                var depth = y - ground;
                char c;
                if (y == ground) c = n > .7f ? '_' : n > .46f ? ',' : n > .22f ? '.' : ' ';
                else if (n > .88f) c = '*';
                else if (n > .62f) c = '.';
                else if (n > .48f) c = ',';
                else if (n > .36f) c = ':';
                else c = ' ';
                var light = .35f + n * .2f - depth * .008f;
                if (c != ' ') g.Put(x, y, c, light, n > .86f ? TuneTint.Ink : TuneTint.Cool);
            }
        }

        // Snow drifts: soft block mounds with stippled edges.
        for (var i = 0; i < 16; i++)
        {
            var wx = (int)((i / 16f + TuneNoise.Hash(i, 1, seed + 95) * .05f) * s.WorldCells);
            var sx = wx - cam;
            if (sx < -10 || sx > cols + 10) continue;
            var w = 3 + (int)(TuneNoise.Hash(i, 2, seed + 95) * 5);
            var h = 1 + (int)(TuneNoise.Hash(i, 3, seed + 95) * 2);
            for (var dy = 0; dy < h; dy++)
            for (var dx = -w + dy; dx <= w - dy; dx++)
                g.Block(sx + dx, floor + 2 + dy, dy == 0 ? TuneAtlas.TopHalf : TuneAtlas.Checker, .42f + dy * .08f, TuneTint.Sky);
        }

        // World-anchored pines and props on the snow.
        var trees = new (float P, float Size)[]
        {
            (.045f, .22f), (.095f, .16f), (.15f, .24f), (.205f, .17f), (.255f, .14f), (.455f, .2f),
            (.625f, .18f), (.685f, .23f), (.735f, .16f), (.86f, .2f), (.925f, .24f), (.975f, .16f)
        };
        foreach (var (p, size) in trees)
        {
            var wx = p * s.WorldCells;
            var sx = (int)MathF.Round(wx - s.View);
            if (sx < -9 || sx > cols + 9) continue;
            var h = (int)MathF.Round(rows * size);
            Pine(g, sx, floor, h, .58f, TuneTint.CoolDeep, seed + (int)(p * 100), snow: true);
        }

        // Signpost toward the cabin.
        var signX = (int)MathF.Round(.435f * s.WorldCells - s.View);
        if (signX > 8 && signX < cols - 12)
        {
            for (var y = floor - 6; y < floor; y++) g.Put(signX, y, '|', .56f, TuneTint.Wood);
            g.Text(signX - 5, floor - 10, "+--------+", .62f, TuneTint.Wood);
            g.Text(signX - 5, floor - 9, "| CAMP > |", .86f, TuneTint.Ink);
            g.Text(signX - 5, floor - 8, "+--------+", .62f, TuneTint.Wood);
            g.Put(signX - 3, floor - 11, '^', .5f, TuneTint.Sky);
            g.Put(signX + 3, floor - 11, '^', .46f, TuneTint.Sky);
        }

        // Snowman with a scarf and twig arms.
        var snowX = (int)MathF.Round(.30f * s.WorldCells - s.View);
        if (snowX > 10 && snowX < cols - 10) Snowman(g, snowX, floor, t);

        // Log cabin with glowing windows, chimney smoke and a snowy roof.
        var cabinX = (int)MathF.Round(.485f * s.WorldCells - s.View);
        if (cabinX > -22 && cabinX < cols + 22) Cabin(g, cabinX, floor, t, seed, s);

        // Campfire: flames, logs, stones, sparks and the warm pool on the snow.
        var fireX = (int)MathF.Round(.39f * s.WorldCells - s.View);
        if (fireX > -22 && fireX < cols + 22) Campfire(g, fireX, floor, t, s.Excite);

        // Warm/cool pools.
        Glow(g, fireX, floor - 2, 18f, 10f, 1.35f, TuneTint.Warm, dither: true);
        Glow(g, fireX, floor + 3, 24f, 9f, .8f, TuneTint.Warm, dither: false);
        if (cabinX > -22 && cabinX < cols + 22)
        {
            Glow(g, cabinX, floor - 4, 24f, 13f, .82f, TuneTint.Warm, dither: false);
            Glow(g, cabinX, floor + 4, 26f, 8f, .62f, TuneTint.Warm, dither: true);
        }

        Glow(g, moonX, moonY, moonR * 4.2f, moonR * 3.2f, .32f, TuneTint.Sky, dither: true);

        // Sparkles in the snow.
        for (var x = 0; x < cols; x++)
        {
            var wx = x + cam;
            var n = TuneNoise.Hash(wx, 23, seed + 99);
            if (n > .93f)
            {
                var tw = .5f + .5f * MathF.Sin(t * 2.4f + wx * .37f);
                g.Put(x, floor + 2 + (int)(TuneNoise.Hash(wx, 24, seed + 99) * 8), tw > .5f ? '*' : '+', .3f + .5f * tw, TuneTint.Ink);
            }
        }

        // Two layers of drifting snowflakes.
        for (var i = 0; i < 120; i++)
        {
            var h1 = TuneNoise.Hash(i, 1, seed + 111);
            var h2 = TuneNoise.Hash(i, 2, seed + 111);
            var h3 = TuneNoise.Hash(i, 3, seed + 111);
            var near = i > 86;
            var speed = near ? 4.2f + h2 * 3f : 1.8f + h2 * 2f;
            var drift = near ? 2.4f : 1.3f;
            var fx = Wrap((int)MathF.Round(h1 * cols + MathF.Sin(t * (.55f + h3 * .8f) + i) * drift * 2.2f + t * drift), cols);
            var fy = (int)MathF.Floor((h3 * rows + t * speed) % rows);
            var glyph = near ? (h2 > .74f ? '*' : h2 > .4f ? 'o' : '.') : (h2 > .82f ? '+' : '.');
            var light = (near ? .8f : .5f) + .18f * MathF.Sin(t * 1.7f + i * 1.3f);
            if (fy <= 1) continue;
            g.Put(fx, fy, glyph, light, near ? TuneTint.Ink : TuneTint.Sky);
        }

        // Foreground snow bank.
        for (var y = rows - 4; y < rows; y++)
        for (var x = 0; x < cols; x++)
        {
            var wx = x + cam;
            var topEdge = rows - 4 + (int)MathF.Round(TuneNoise.Terrain(wx / 14f + 1.1f, seed + 121) * 2.4f);
            if (y < topEdge) continue;
            var n = TuneNoise.Hash(wx, y, seed + 123);
            g.Set(x, y, y == topEdge ? TuneAtlas.TopHalf : TuneAtlas.Checker, (y == topEdge ? .42f : .26f) + n * .12f, TuneTint.CoolDeep);
            if (n > .9f) g.Put(x, y, '*', .66f, TuneTint.Ink);
        }
    }

    private static void Snowman(TuneGrid g, int x, int groundY, float t)
    {
        // Body, head and hat in cool snow blocks.
        for (var dx = -3; dx <= 3; dx++)
        {
            g.Block(x + dx, groundY - 2, TuneAtlas.Full, .76f, TuneTint.Sky);
            g.Block(x + dx, groundY - 1, TuneAtlas.Full, .68f, TuneTint.Sky);
        }

        g.Block(x - 4, groundY - 2, TuneAtlas.Checker, .5f, TuneTint.Sky);
        g.Block(x + 4, groundY - 2, TuneAtlas.Checker, .5f, TuneTint.Sky);
        for (var dx = -2; dx <= 2; dx++)
        {
            g.Block(x + dx, groundY - 4, TuneAtlas.Full, .8f, TuneTint.Sky);
            g.Block(x + dx, groundY - 3, TuneAtlas.Full, .74f, TuneTint.Sky);
        }

        for (var dx = -1; dx <= 1; dx++)
        {
            g.Block(x + dx, groundY - 6, TuneAtlas.Full, .84f, TuneTint.Sky);
            g.Block(x + dx, groundY - 5, TuneAtlas.Full, .8f, TuneTint.Sky);
        }

        // Hat, scarf, face and buttons.
        for (var dx = -2; dx <= 2; dx++) g.Block(x + dx, groundY - 9, TuneAtlas.Full, .78f, TuneTint.Deep);
        for (var dx = -1; dx <= 1; dx++) g.Block(x + dx, groundY - 8, TuneAtlas.Full, .7f, TuneTint.Deep);
        for (var dx = -2; dx <= 2; dx++) g.Block(x + dx, groundY - 7, TuneAtlas.Full, .76f, TuneTint.Deep);
        g.Put(x - 1, groundY - 6, 'o', .96f, TuneTint.Ink);
        g.Put(x + 1, groundY - 6, 'o', .96f, TuneTint.Ink);
        g.Put(x, groundY - 5, '>', .96f, TuneTint.Warm);
        for (var dx = -2; dx <= 2; dx++) g.Block(x + dx, groundY - 4, TuneAtlas.Checker, .86f, TuneTint.Rose);
        g.Block(x + 3, groundY - 4, TuneAtlas.Checker, .8f, TuneTint.Rose);
        g.Put(x, groundY - 3, 'o', .86f, TuneTint.Ink);
        g.Put(x, groundY - 2, 'o', .86f, TuneTint.Ink);
        g.Put(x - 4, groundY - 4, '-', .7f, TuneTint.Wood);
        g.Put(x + 4, groundY - 4, '-', .7f, TuneTint.Wood);
        var sway = (int)MathF.Round(MathF.Sin(t * 1.8f) * .6f);
        g.Put(x + 3, groundY - 6 + sway, '*', .74f, TuneTint.Warm);
    }

    private static void Cabin(TuneGrid g, int x, int groundY, float t, int seed, TuneStageState s)
    {
        var wood = TuneTint.Wood;
        var top = groundY - 12;

        // Chimney and smoke.
        var chX = x + 7;
        for (var y = top - 2; y <= top + 4; y++)
        {
            g.Block(chX, y, TuneAtlas.Full, .44f, TuneTint.CoolDeep);
            g.Block(chX + 1, y, TuneAtlas.Full, .52f, TuneTint.CoolDeep);
        }

        for (var dx = -1; dx <= 2; dx++) g.Block(chX + dx, top - 3, TuneAtlas.Full, .82f, TuneTint.Sky);

        for (var k = 0; k < 5; k++)
        {
            var ph = Frac(t * .16f + k / 5f);
            var puffX = chX + 1 + (int)MathF.Round(MathF.Sin(t * .9f + k * 1.6f) * (1.2f + ph * 2.2f) + ph * 5f);
            var puffY = top - 5 - (int)MathF.Round(ph * 10f);
            var l = MathF.Sin(ph * MathF.PI) * .72f;
            if (l > .08f) g.Put(puffX, puffY, ph < .4f ? 'o' : ph < .75f ? 'O' : '.', l, TuneTint.Muted);
        }

        // Roof: two snowy slopes meeting at a peak, overhanging the walls.
        var peak = top + 1;
        for (var r = 0; r <= 5; r++)
        {
            var y = peak + r;
            var w = 3 + r * 2;
            for (var dx = -w; dx <= w; dx++)
            {
                var n = TuneNoise.Hash(x + dx, y, seed + 601);
                var edge = MathF.Abs(dx) >= w - 1;
                var glyph = edge ? TuneAtlas.Checker : r == 0 ? TuneAtlas.Full : (dx + r) % 5 == 0 ? TuneAtlas.Checker : TuneAtlas.Full;
                g.Block(x + dx, y, glyph, .72f + n * .16f + (r < 2 ? .08f : 0), TuneTint.Sky);
            }

            // Eave icicles.
            if (r == 5)
            {
                for (var dx = -w; dx <= w; dx += 3)
                {
                    if (TuneNoise.Hash(x + dx, 9, seed + 603) > .4f) g.Put(x + dx, y + 1, 'v', .6f, TuneTint.Sky);
                }
            }
        }

        // Log walls.
        var wallL = x - 11;
        var wallR = x + 11;
        for (var y = top + 6; y < groundY; y++)
        for (var xx = wallL; xx <= wallR; xx++)
        {
            var n = TuneNoise.Hash(xx, y, seed + 605);
            var stripe = (y - (top + 6)) % 2;
            g.Block(xx, y, TuneAtlas.Full, (stripe == 0 ? .46f : .36f) + n * .07f, wood);
        }

        for (var y = top + 6; y < groundY; y++)
        {
            g.Block(wallL, y, TuneAtlas.Full, .58f, TuneTint.Wood);
            g.Block(wallR, y, TuneAtlas.Full, .58f, TuneTint.Wood);
        }

        // Glowing windows with frames and mullions.
        foreach (var wx in new[] { x - 8, x + 2 })
        {
            var flicker = .92f + .08f * MathF.Sin(t * 3.7f + wx);
            for (var y = top + 7; y <= top + 9; y++)
            for (var xx = wx; xx <= wx + 4; xx++)
                g.Block(xx, y, TuneAtlas.Full, .95f * flicker, TuneTint.Warm);
            g.Put(wx + 2, top + 7, '|', .62f, wood);
            g.Put(wx + 2, top + 8, '|', .62f, wood);
            g.Put(wx + 2, top + 9, '|', .62f, wood);
            for (var xx = wx; xx <= wx + 4; xx++) g.Put(xx, top + 8, '-', .58f, wood);
            g.Block(wx - 1, top + 10, TuneAtlas.Full, .5f, wood);
            g.Block(wx + 5, top + 10, TuneAtlas.Full, .5f, wood);
            Glow(g, wx + 2, top + 8, 7f, 5f, .8f * flicker, TuneTint.Warm, dither: true);
        }

        // Door with a wreath and a small lantern.
        for (var y = top + 7; y < groundY; y++)
        for (var xx = x - 2; xx <= x + 1; xx++)
            g.Block(xx, y, TuneAtlas.Full, .62f, TuneTint.Rose);
        for (var y = top + 7; y < groundY; y++) g.Put(x - 2, y, '|', .42f, wood);
        g.Put(x + 1, top + 10, 'o', .96f, TuneTint.Warm);
        g.Text(x - 1, top + 8, "o", .9f, TuneTint.Green);
        g.Put(x, top + 9, 'o', .86f, TuneTint.Rose);

        // Stone foundation.
        for (var xx = wallL - 1; xx <= wallR + 1; xx++)
            g.Block(xx, groundY - 1, TuneAtlas.Checker, .34f + TuneNoise.Hash(xx, groundY, seed) * .08f, TuneTint.CoolDeep);

        g.Put(wallL - 1, top + 11, '*', .9f, TuneTint.Warm);
        g.Put(wallL - 1, top + 10, '|', .6f, wood);
        Glow(g, wallL - 1, top + 11, 4.5f, 3.6f, .6f, TuneTint.Warm, dither: true);
    }

    private static void Campfire(TuneGrid g, int x, int groundY, float t, float excite)
    {
        // Stone ring.
        for (var dx = -6; dx <= 6; dx++)
        {
            if ((dx & 1) == 0) g.Put(x + dx, groundY, 'o', .58f, TuneTint.Muted);
            else g.Put(x + dx, groundY, '=', .44f, TuneTint.Muted);
        }

        // Logs.
        g.Text(x - 4, groundY - 1, "\\XXXXX/", .68f, TuneTint.Wood);
        g.Text(x - 5, groundY - 2, " `===' ", .6f, TuneTint.Wood);

        // Flames: blazing columns that lean and flicker with the music.
        var burst = excite * 1.1f;
        for (var dx = -4; dx <= 4; dx++)
        {
            var slot = (int)MathF.Floor(t * 9f + dx * 1.7f);
            var n = TuneNoise.Hash(dx + 13, slot, 77);
            var n2 = TuneNoise.Hash(dx + 41, slot + 3, 91);
            var edge = MathF.Abs(dx) / 4f;
            var height = (int)MathF.Round((3.2f + 2.6f * n + burst) * (1 - edge * .62f));
            var sway = MathF.Round(MathF.Sin(t * 6.2f + dx * .9f) * (1 + height * .18f));
            for (var k = 0; k < height; k++)
            {
                var y = groundY - 2 - k;
                var fx = x + dx + (int)MathF.Round(sway * (k / MathF.Max(1f, height)));
                char c;
                if (k <= 1) c = n2 > .5f ? ' ' : (char)0;
                else if (k < height - 1) c = n > .58f ? '^' : n > .3f ? 'A' : '*';
                else c = n2 > .5f ? '.' : '*';
                if (k <= 1)
                {
                    g.Block(fx, y, TuneAtlas.Full, .95f, TuneTint.Warm);
                    continue;
                }

                g.Put(fx, y, c, .98f - k * .07f, k < 2 ? TuneTint.Warm : TuneTint.Rose);
            }
        }

        // Sparks.
        for (var k = 0; k < 11; k++)
        {
            var ph = Frac(t * (.45f + k * .041f) + k * .371f);
            var sx = x + (int)MathF.Round(MathF.Sin(t * 1.4f + k * 2.3f) * (2f + ph * 5f));
            var sy = groundY - 4 - (int)MathF.Round(ph * 13f);
            var l = (1 - ph) * .9f;
            if (l > .12f) g.Put(sx, sy, ph < .35f ? '*' : ph < .72f ? '+' : '.', l, TuneTint.Warm);
        }

        // Bright core.
        Glow(g, x, groundY - 5, 8f, 6.5f, 1.25f + burst * .35f, TuneTint.Warm, dither: true);
    }

    // ------------------------------------------------------------------ actor effects

    private static void Shadow(TuneGrid g, TuneStageState s)
    {
        var row = (int)MathF.Round(s.GroundRow - .85f);
        var cx = (int)MathF.Round(s.ActorScreenX);
        if (row < 0 || row >= g.Rows) return;
        for (var dx = -3; dx <= 3; dx++)
        {
            var x = cx + dx;
            if (x < 0 || x >= g.Cols) continue;
            if (dx == -3 || dx == 3) g.Set(x, row, TuneAtlas.Dots, .5f, TuneTint.Deep);
            else g.Set(x, row, TuneAtlas.Checker, .62f, TuneTint.Deep);
        }
    }

    private static void ActorFx(TuneGrid g, TuneStageState s)
    {
        if (s.Reduce) return;
        var t = s.T;
        var x = (int)MathF.Round(s.ActorScreenX);
        var ground = (int)MathF.Round(s.GroundRow);
        var face = s.Facing >= 0 ? 1 : -1;

        if (s.Act == TuneAct.Guitar && s.Pose.Arms == TuneArms.Strum)
        {
            for (var k = 0; k < 3; k++)
            {
                var ph = Frac(t * .7f + k / 3f);
                var nx = x + 9 + k * 2 + (int)MathF.Round(MathF.Sin(t * 1.4f + k * 1.9f) * 2f);
                var ny = ground - 10 - (int)MathF.Round(ph * 8f);
                var l = MathF.Sin(ph * MathF.PI) * .9f;
                if (l > .12f) Stamp(g, nx, ny, Note, l, k == 1 ? TuneTint.Rose : TuneTint.Warm);
            }
        }

        if (s.Act is TuneAct.Tea or TuneAct.Warm)
        {
            var baseY = ground - (s.Act == TuneAct.Warm ? 5 : 7);
            for (var k = 0; k < 3; k++)
            {
                var ph = Frac(t * .5f + k / 3f);
                var sx = x + face * 3 + k + (int)MathF.Round(MathF.Sin(t * 1.3f + k * 1.7f) * 1.4f);
                var sy = baseY - 1 - (int)MathF.Round(ph * 5f);
                var l = MathF.Sin(ph * MathF.PI) * .72f;
                if (l > .1f) g.Put(sx, sy, ph < .4f ? '~' : ph < .75f ? 'o' : '.', l, TuneTint.Warm);
            }
        }

        if (s.Pose.Air >= 2)
        {
            for (var k = 0; k < 5; k++)
            {
                var angle = t * 2.6f + k * 1.31f;
                var sx = x + (int)MathF.Round(MathF.Cos(angle) * (8f + k));
                var sy = ground - 6 + (int)MathF.Round(MathF.Sin(angle * 1.3f) * 4f) - s.Pose.Air;
                g.Put(sx, sy, k % 2 == 0 ? '+' : '*', .62f + .3f * MathF.Abs(MathF.Sin(angle * 2f)), k % 3 == 0 ? TuneTint.Warm : TuneTint.Ink);
            }
        }

        if (s.Act == TuneAct.Listen && s.Pose.Arms == TuneArms.Wave)
        {
            g.Put(x + face * 10, ground - 11, '*', .72f, TuneTint.Warm);
            g.Put(x + face * 11, ground - 12, '.', .5f, TuneTint.Warm);
        }
    }
}
