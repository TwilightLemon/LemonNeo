using Avalonia;
using SkiaSharp;

namespace LemonNeo.Plugin.LyricEffects.Folia.Scenes.Lumiere;

/// <summary>
/// The stage behind the lyric: a deep themed field, volumetric beams from off-stage lamps, drifting smoke and haze,
/// an optical line-art layer, floating dust and a soft vignette. Every layer is a closed function of the frame, so
/// the art never keeps mutable state while the renderer paints it.
/// </summary>
internal sealed class LumiereStage : IDisposable
{
    private const float Tau = MathF.PI * 2f;
    private const int Layers = 12;
    private static readonly float[] LayerPos = [0f, .12f, .48f, .95f, 1f];
    private static readonly float[] LayerWeight = BuildLayerWeights();

    private readonly float _w, _h, _min;
    private readonly bool _light, _reduce;
    private readonly int _rig, _seed;
    private readonly Beam[] _beams;
    private readonly Glare[] _glares;
    private readonly Puff[] _puffs;
    private readonly Mote[] _motes;
    private readonly Bokeh[] _bokeh;
    private readonly LumiereLineArt _lineArt;
    private readonly SKImage? _smokeWarm;
    private readonly SKImage? _smokeCool;
    private readonly SKSamplingOptions _sampling = new(SKFilterMode.Linear, SKMipmapMode.None);

    private struct Beam
    {
        public float Ox, Oy, Angle, Spread, Width0, Length, Intensity;
        public float SwayAmp, SwayPeriod, SwayPhase, PulseAmp, PulsePeriod, PulsePhase;
        public float Streaks, Cool, Seed;
    }

    private struct Glare
    {
        public float X, Y, Radius, Intensity, Streak, Cool, Phase;
    }

    private struct Puff
    {
        public float Nx, Ny, Rx, Ry, Phase, Speed, Drift, Alpha, Cool;
        public int Layer;
    }

    private struct Mote
    {
        public float Nx, Ny, Depth, Radius, DriftX, DriftY, Swirl, Phase, Speed, Twinkle, Tint;
    }

    private struct Bokeh
    {
        public float Nx, Ny, Radius, Alpha, Phase, Speed, Cool;
    }

    public LumiereStage(in FoliaFrame frame, Rect keepOut)
    {
        _w = frame.W;
        _h = frame.H;
        _min = MathF.Min(_w, _h);
        _light = frame.Light;
        _reduce = frame.ReduceMotion;
        _seed = unchecked((int)((uint)frame.Seed * 2246822519u) ^ (frame.Index * 374761393 + 31));
        _rig = ((frame.Index % 6) + 6) % 6;
        (_beams, _glares) = BuildRig(_rig, _w, _h, _seed);
        _puffs = BuildPuffs();
        _motes = BuildMotes();
        _bokeh = BuildBokeh();
        _lineArt = new LumiereLineArt(in frame, keepOut);
        var palette = frame.Palette;
        var warm = _light
            ? FoliaMath.Mix(FoliaMath.Mix(palette.Paper, palette.Warm, .36f), palette.Accent, .22f)
            : LumiereTone.WarmPuff(palette, false);
        var cool = _light
            ? FoliaMath.Mix(FoliaMath.Mix(palette.Paper, palette.Mint, .32f), palette.Accent, .10f)
            : LumiereTone.CoolPuff(palette, false);
        _smokeWarm = CreateSmoke(warm, 11 + _seed % 17);
        _smokeCool = CreateSmoke(cool, 37 + _seed % 23);
    }

    private static float[] BuildLayerWeights()
    {
        var raw = new float[Layers];
        var sum = 0f;
        for (var k = 0; k < Layers; k++)
        {
            var t = k / (float)(Layers - 1);
            raw[k] = .34f + 1.06f * t;
            sum += raw[k];
        }

        for (var k = 0; k < Layers; k++) raw[k] /= sum;
        return raw;
    }

    private float R(int i) => FoliaMath.Hash(_seed + i * 173, 41);

    private float S(int i) => R(i) * 2f - 1f;

    private static (Beam[] Beams, Glare[] Glares) BuildRig(int rig, float w, float h, int seed)
    {
        var beams = new List<Beam>(6);
        var glares = new List<Glare>(4);
        var r = FoliaMath.Hash(seed + rig * 97, 7);
        var phase = r * Tau;
        void Add(float ox, float oy, float tx, float ty, float spread, float width0, float intensity,
            float swayAmp, float swayPeriod, float swayPhase, float cool, float streaks,
            float pulseAmp = .065f, float pulsePeriod = 4.6f, float pulsePhase = 0f)
        {
            var dx = (tx - ox) * w;
            var dy = (ty - oy) * h;
            var dist = MathF.Max(1f, MathF.Sqrt(dx * dx + dy * dy));
            beams.Add(new Beam
            {
                Ox = ox * w, Oy = oy * h, Angle = MathF.Atan2(dy, dx), Spread = spread, Width0 = width0 * h,
                Length = dist * 1.85f, Intensity = intensity, SwayAmp = swayAmp,
                SwayPeriod = swayPeriod * (1f + .06f * (r - .5f)), SwayPhase = swayPhase + phase * .12f,
                PulseAmp = pulseAmp, PulsePeriod = pulsePeriod * (1f + .16f * (r - .5f)), PulsePhase = pulsePhase + phase * .31f,
                Streaks = streaks, Cool = cool, Seed = r * 9f + beams.Count * 1.7f
            });
        }

        switch (rig)
        {
            case 0: // Spot: a key light from the upper-left wing, a cool rim and an uplight.
                Add(-.07f, -.16f, .55f, .54f, .180f, .034f, .86f, .045f, 12.5f, .05f, 0f, .55f, .075f, 4.2f, .10f);
                Add(.95f, -.14f, .63f, .60f, .110f, .024f, .52f, .060f, 16.5f, .35f, 1f, .40f, .060f, 5.1f, .45f);
                Add(.11f, 1.09f, .44f, .22f, .085f, .028f, .42f, .160f, 10.5f, .60f, 0f, .38f, .070f, 3.7f, .30f);
                Add(.52f, -.12f, .50f, .76f, .048f, .020f, .30f, .035f, 19.0f, .20f, 1f, .30f, .050f, 6.2f, .70f);
                glares.Add(new Glare { X = .055f * w, Y = .025f * h, Radius = .19f * h, Intensity = .72f, Streak = .65f, Cool = 0f, Phase = phase });
                glares.Add(new Glare { X = .940f * w, Y = .025f * h, Radius = .13f * h, Intensity = .44f, Streak = .32f, Cool = 1f, Phase = phase + 1.7f });
                break;
            case 1: // Cross: two warm spots from the top corners crossing on the lyric plus a cool uplight.
                Add(-.05f, -.18f, .50f, .55f, .170f, .032f, .82f, .050f, 12.0f, .00f, 0f, .52f, .070f, 4.4f, .05f);
                Add(1.05f, -.18f, .50f, .55f, .170f, .032f, .78f, .050f, 12.0f, .50f, 0f, .52f, .070f, 4.4f, .55f);
                Add(.50f, 1.10f, .50f, .28f, .240f, .036f, .32f, .070f, 9.5f, .25f, 1f, .35f, .060f, 3.9f, .25f);
                Add(.26f, -.12f, .38f, .74f, .070f, .020f, .30f, .085f, 14.0f, .70f, 1f, .40f, .050f, 5.6f, .60f);
                glares.Add(new Glare { X = .055f * w, Y = .020f * h, Radius = .18f * h, Intensity = .70f, Streak = .60f, Cool = 0f, Phase = phase });
                glares.Add(new Glare { X = .945f * w, Y = .020f * h, Radius = .18f * h, Intensity = .70f, Streak = .60f, Cool = 0f, Phase = phase + 1.5f });
                break;
            case 2: // Search: four floor lamps sweeping up through the haze, plus a quiet top wash.
                for (var k = 0; k < 4; k++)
                {
                    var ox = .12f + .253f * k;
                    var tx = .50f + (k - 1.5f) * .16f + (r - .5f) * .06f;
                    Add(ox, 1.08f, tx, .18f + .06f * (k % 2), .056f + .014f * (k % 2), .028f, .52f - .08f * (k % 2),
                        .27f + .05f * k, 7.5f + 1.15f * k, k * .23f, k % 2, .46f, .070f, 3.6f + .3f * k, k * .19f);
                    glares.Add(new Glare
                    {
                        X = ox * w, Y = 1.035f * h, Radius = .11f * h, Intensity = .46f - .05f * k, Streak = .28f,
                        Cool = k % 2, Phase = phase + k
                    });
                }

                Add(.50f, -.13f, .50f, .72f, .200f, .036f, .26f, .035f, 15.0f, .10f, 0f, .35f, .055f, 5.2f, .35f);
                glares.Add(new Glare { X = .50f * w, Y = 1.02f * h, Radius = .19f * h, Intensity = .28f, Streak = .46f, Cool = 0f, Phase = phase });
                break;
            case 3: // Backlight: a corona of rays behind the lyric, a centre glare and a broad top shaft.
                for (var k = 0; k < 8; k++)
                {
                    var a = k / 8f * Tau + .42f + (r - .5f) * .20f;
                    var ox = .5f + MathF.Cos(a) * .03f;
                    var oy = .47f + MathF.Sin(a) * .03f;
                    Add(ox, oy, ox + MathF.Cos(a) * .62f * (h / w), oy + MathF.Sin(a) * .62f, .105f, .034f,
                        .22f + .10f * (k % 2), .060f, 9.0f + 1.4f * (k % 3), k * .17f, k % 2, .30f, .050f,
                        3.8f + .2f * k, k * .13f);
                }

                Add(.50f, -.14f, .50f, .58f, .170f, .040f, .44f, .040f, 13.5f, .15f, 0f, .45f, .060f, 4.8f, .30f);
                glares.Add(new Glare { X = .50f * w, Y = .47f * h, Radius = .24f * h, Intensity = .72f, Streak = .80f, Cool = 0f, Phase = phase });
                glares.Add(new Glare { X = .50f * w, Y = -.02f * h, Radius = .15f * h, Intensity = .40f, Streak = .42f, Cool = 0f, Phase = phase + 1f });
                break;
            case 4: // Projector: a wide beam from the left wing, a cool cone from the top-right and an uplight.
                Add(-.09f, .37f, 1.03f, .54f, .072f, .060f, .78f, .038f, 14.5f, .10f, 0f, .65f, .060f, 4.1f, .20f);
                Add(.77f, -.13f, .46f, .70f, .140f, .030f, .50f, .055f, 11.5f, .35f, 1f, .45f, .060f, 5.0f, .55f);
                Add(.18f, 1.09f, .70f, .30f, .075f, .028f, .40f, .130f, 9.0f, .60f, 0f, .40f, .065f, 3.8f, .35f);
                Add(.50f, -.12f, .55f, .86f, .040f, .018f, .28f, .040f, 18.0f, .20f, 1f, .30f, .050f, 6.0f, .80f);
                glares.Add(new Glare { X = .025f * w, Y = .37f * h, Radius = .16f * h, Intensity = .70f, Streak = .85f, Cool = 0f, Phase = phase });
                glares.Add(new Glare { X = .77f * w, Y = .02f * h, Radius = .12f * h, Intensity = .42f, Streak = .32f, Cool = 1f, Phase = phase + 1.4f });
                glares.Add(new Glare { X = .18f * w, Y = 1.03f * h, Radius = .12f * h, Intensity = .36f, Streak = .36f, Cool = 0f, Phase = phase + 2.2f });
                break;
            default: // Cascade: truss shafts from above plus two crossing searchlights from the pit.
                Add(.24f, -.13f, .30f, 1.05f, .072f, .036f, .62f, .055f, 13.0f, .10f, 0f, .46f, .070f, 4.3f, .10f);
                Add(.50f, -.13f, .50f, 1.05f, .092f, .030f, .46f, .045f, 17.0f, .50f, 1f, .40f, .060f, 5.3f, .45f);
                Add(.78f, -.13f, .72f, 1.05f, .068f, .032f, .58f, .060f, 11.0f, .80f, 0f, .46f, .070f, 3.9f, .70f);
                Add(.91f, 1.08f, .34f, .12f, .058f, .026f, .48f, .300f, 8.5f, .30f, 0f, .42f, .070f, 3.6f, .30f);
                Add(.08f, 1.08f, .64f, .16f, .058f, .026f, .44f, .270f, 10.0f, .70f, 1f, .38f, .065f, 4.6f, .60f);
                glares.Add(new Glare { X = .25f * w, Y = .025f * h, Radius = .15f * h, Intensity = .56f, Streak = .46f, Cool = 0f, Phase = phase });
                glares.Add(new Glare { X = .79f * w, Y = .025f * h, Radius = .15f * h, Intensity = .56f, Streak = .46f, Cool = 0f, Phase = phase + 1.2f });
                glares.Add(new Glare { X = .50f * w, Y = .020f * h, Radius = .10f * h, Intensity = .34f, Streak = .28f, Cool = 1f, Phase = phase + 2.1f });
                break;
        }

        return (beams.ToArray(), glares.ToArray());
    }

    private Puff[] BuildPuffs()
    {
        var list = new List<Puff>(18);
        for (var i = 0; i < 13; i++)
        {
            var warm = i < 5;
            var nx = warm ? .5f + S(200 + i) * .44f : R(201 + i);
            var ny = warm ? .42f + S(202 + i) * .36f : .06f + .86f * R(203 + i);
            var rx = _min * (.20f + .26f * R(204 + i));
            list.Add(new Puff
            {
                Nx = nx, Ny = ny, Rx = rx, Ry = rx * (.42f + .32f * R(205 + i)), Phase = R(206 + i) * Tau,
                Speed = .07f + .12f * R(207 + i), Drift = .04f + .06f * R(208 + i),
                Alpha = (.030f + .036f * R(209 + i)) * (_light ? 1.75f : 1f),
                Cool = warm ? .22f * R(210 + i) : .55f + .45f * R(211 + i), Layer = 0
            });
        }

        for (var i = 0; i < 4; i++)
        {
            var rx = _min * (.16f + .16f * R(220 + i));
            list.Add(new Puff
            {
                Nx = R(221 + i), Ny = .12f + .68f * R(222 + i), Rx = rx, Ry = rx * (.42f + .30f * R(223 + i)),
                Phase = R(224 + i) * Tau, Speed = .16f + .12f * R(225 + i), Drift = .08f + .05f * R(226 + i),
                Alpha = .026f + .024f * R(227 + i), Cool = R(228 + i) > .45f ? .9f : .15f, Layer = 1
            });
        }

        return list.ToArray();
    }

    private Mote[] BuildMotes()
    {
        var count = _reduce ? 42 : 108;
        var motes = new Mote[count];
        for (var i = 0; i < count; i++)
        {
            var d = R(300 + i * 11);
            var depth = d * d * .55f + d * .45f;
            motes[i] = new Mote
            {
                Nx = R(301 + i * 11), Ny = R(302 + i * 11), Depth = depth,
                Radius = (_min / 720f) * (.85f + depth * 2.1f) * (.8f + .5f * R(303 + i * 11)),
                DriftX = -.006f + .014f * R(304 + i * 11), DriftY = -.008f - .022f * R(305 + i * 11),
                Swirl = .006f + .016f * R(306 + i * 11), Phase = R(307 + i * 11) * Tau,
                Speed = .55f + 1.1f * R(308 + i * 11), Twinkle = 1.0f + 2.6f * R(309 + i * 11),
                Tint = R(310 + i * 11)
            };
        }

        return motes;
    }

    private Bokeh[] BuildBokeh()
    {
        var count = _reduce ? 4 : 9;
        var list = new Bokeh[count];
        for (var i = 0; i < count; i++)
        {
            list[i] = new Bokeh
            {
                Nx = R(400 + i * 7), Ny = R(401 + i * 7), Radius = _min * (.009f + .022f * R(402 + i * 7)),
                Alpha = (.034f + .050f * R(403 + i * 7)) * (_light ? .85f : 1f), Phase = R(404 + i * 7) * Tau,
                Speed = .4f + .9f * R(405 + i * 7), Cool = R(406 + i * 7)
            };
        }

        return list;
    }

    private static SKImage? CreateSmoke(SKColor tint, int seed)
    {
        const int bw = 200, bh = 112;
        var info = new SKImageInfo(bw, bh, SKColorType.Rgba8888, SKAlphaType.Premul);
        var pixels = new SKColor[bw * bh];
        var ox = FoliaMath.Hash(seed, 3) * 13f;
        var oy = FoliaMath.Hash(seed, 4) * 11f;
        for (var y = 0; y < bh; y++)
        {
            var ny = y / (float)bh;
            var ey = FoliaMath.Smooth(FoliaMath.Clamp01(MathF.Min(y, bh - 1 - y) / (bh * .20f)));
            for (var x = 0; x < bw; x++)
            {
                var nx = x / (float)bw;
                var ex = FoliaMath.Smooth(FoliaMath.Clamp01(MathF.Min(x, bw - 1 - x) / (bw * .16f)));
                var u = nx * 2.35f + ox;
                var v = ny * 1.35f + oy;
                var wx = FoliaMath.Fbm(u * 1.3f + 3.7f, v * 1.3f + 1.9f, 3) - .5f;
                var wy = FoliaMath.Fbm(u * 1.3f + 11.2f, v * 1.3f + 7.4f, 3) - .5f;
                var n = FoliaMath.Fbm(u * 1.8f + wx * 1.9f, v * 1.55f + wy * 1.9f, 4);
                var body = FoliaMath.Fbm(u * .72f + 8.3f, v * .82f + 2.6f, 2);
                var shape = FoliaMath.Smooth(FoliaMath.Clamp01((n * .70f + body * .30f - .36f) * 2.6f));
                var a = shape * ex * ey;
                if (a <= .003f)
                {
                    pixels[y * bw + x] = SKColors.Transparent;
                    continue;
                }

                var alpha = (byte)Math.Clamp((int)MathF.Round(a * 255f), 0, 255);
                var af = alpha / 255f;
                pixels[y * bw + x] = new SKColor(
                    (byte)MathF.Round(tint.Red * af), (byte)MathF.Round(tint.Green * af),
                    (byte)MathF.Round(tint.Blue * af), alpha);
            }
        }

        using var bitmap = new SKBitmap(info);
        bitmap.Pixels = pixels;
        return SKImage.FromBitmap(bitmap);
    }

    public void PaintBase(SKCanvas canvas, in FoliaFrame frame, float time, float energy, float exit)
    {
        var p = frame.Palette;
        var w = _w;
        var h = _h;
        using (var paint = new SKPaint { IsAntialias = false })
        {
            var a = _light ? .97f : .95f;
            paint.Shader = SKShader.CreateLinearGradient(new SKPoint(0, 0), new SKPoint(0, h),
                [
                    FoliaMath.WithAlpha(LumiereTone.StageTop(p, _light), a),
                    FoliaMath.WithAlpha(LumiereTone.StageHigh(p, _light), a),
                    FoliaMath.WithAlpha(LumiereTone.StageLow(p, _light), a)
                ], [0f, .50f, 1f], SKShaderTileMode.Clamp);
            canvas.DrawRect(0, 0, w, h, paint);
        }

        var warm = LumiereTone.WarmBeam(p, _light);
        var cool = LumiereTone.CoolBeam(p, _light);
        var gx = _glares.Length > 0 ? _glares[0].X / w : .5f;
        var gy = _glares.Length > 0 ? _glares[0].Y / h : .4f;
        var k = 1f - .62f * exit;
        FoliaDraw.Radial(canvas, Math.Clamp(gx, .12f, .88f) * w, Math.Clamp(gy, .08f, .78f) * h,
            MathF.Max(w, h) * .58f, warm, (_light ? .12f : .070f) * k * (1f + .25f * energy));
        FoliaDraw.Radial(canvas, (1f - Math.Clamp(gx, .12f, .88f)) * w, h * .80f, _min * .60f, cool,
            (_light ? .07f : .050f) * k * (1f + .20f * energy));
        FoliaDraw.Radial(canvas, w * .5f, h * 1.07f, w * .62f, warm, (_light ? .10f : .052f) * k * (1f + .25f * energy), .36f);
    }

    public void PaintWorld(SKCanvas canvas, in FoliaFrame frame, float time, float enter, float exit, float energy,
        float bass, float beat, float treble)
    {
        var fade = enter * (1f - .60f * exit);
        if (fade <= .01f) return;
        var p = frame.Palette;
        PaintPuffs(canvas, p, time, fade, energy, 0);
        PaintSmoke(canvas, time, fade, energy);
        PaintBeams(canvas, p, time, fade, energy, bass, beat);
        PaintGlares(canvas, p, time, fade, energy, bass, beat);
        PaintPuffs(canvas, p, time, fade * .55f, energy, 1);
        _lineArt.Paint(canvas, in frame, time, enter, exit, energy, treble);
        PaintMotes(canvas, p, time, fade, energy, bass, beat, treble);
    }

    private void PaintPuffs(SKCanvas canvas, FoliaPalette p, float time, float fade, float energy, int layer)
    {
        var warm = LumiereTone.WarmPuff(p, _light);
        var cool = LumiereTone.CoolPuff(p, _light);
        using var paint = new SKPaint { IsAntialias = true };
        foreach (var f in _puffs)
        {
            if (f.Layer != layer) continue;
            var x = (f.Nx + MathF.Sin(time * f.Speed + f.Phase) * f.Drift +
                     MathF.Cos(time * f.Speed * .61f + f.Phase * 1.9f) * f.Drift * .5f) * _w;
            var y = (f.Ny + MathF.Cos(time * f.Speed * .83f + f.Phase * 1.3f) * f.Drift * .8f +
                     MathF.Sin(time * f.Speed * .47f + f.Phase * .6f) * f.Drift * .4f) * _h;
            var rx = f.Rx * (1f + .10f * MathF.Sin(time * f.Speed * 1.4f + f.Phase * 2f));
            var ry = f.Ry * (1f + .08f * MathF.Cos(time * f.Speed * 1.1f + f.Phase));
            var alpha = f.Alpha * fade * (.72f + .28f * MathF.Sin(time * f.Speed * 1.9f + f.Phase * 2.3f)) *
                        (1f + .22f * energy);
            if (alpha <= .004f) continue;
            var c = FoliaMath.Mix(cool, warm, f.Cool);
            paint.Shader?.Dispose();
            paint.Shader = SKShader.CreateRadialGradient(new SKPoint(0, 0), 1f,
                [FoliaMath.WithAlpha(c, alpha), FoliaMath.WithAlpha(c, alpha * .62f), FoliaMath.WithAlpha(c, alpha * .24f),
                    FoliaMath.WithAlpha(c, 0)], [0f, .36f, .70f, 1f], SKShaderTileMode.Clamp);
            canvas.Save();
            canvas.Translate(x, y);
            canvas.Scale(rx, ry);
            canvas.DrawCircle(0, 0, 1f, paint);
            canvas.Restore();
        }
    }

    private void PaintSmoke(SKCanvas canvas, float time, float fade, float energy)
    {
        if (_smokeWarm is null || _smokeCool is null) return;
        var blend = _light ? SKBlendMode.SrcOver : SKBlendMode.Plus;
        void Layer(SKImage image, float phase, float alpha, float rotation, float scale)
        {
            var a = Math.Clamp(alpha, 0f, 1f);
            if (a <= .004f || fade <= .01f) return;
            var rw = _w * scale;
            var rh = _h * scale * (1.07f + .20f * (scale - 1f));
            var cx = _w * .5f + MathF.Sin(time * .035f + phase) * _w * .08f +
                     MathF.Cos(time * .019f + phase * 1.7f) * _w * .03f;
            var cy = _h * .5f + MathF.Sin(time * .044f + phase * 1.3f) * _h * .05f;
            using var paint = new SKPaint
            {
                BlendMode = blend, Color = FoliaMath.WithAlpha(SKColors.White, a)
            };
            canvas.Save();
            canvas.Translate(cx, cy);
            canvas.RotateDegrees(rotation + MathF.Sin(time * .05f + phase) * 2.2f);
            canvas.DrawImage(image, new SKRect(-rw * .5f, -rh * .5f, rw * .5f, rh * .5f), _sampling, paint);
            canvas.Restore();
        }

        Layer(_smokeWarm, .6f, (_light ? .27f : .075f) * fade * (1f + .22f * energy), -2.5f, 1.30f);
        Layer(_smokeCool, 2.4f, (_light ? .22f : .065f) * fade * (1f + .22f * energy), 3.5f, 1.42f);
    }

    private void PaintBeams(SKCanvas canvas, FoliaPalette p, float time, float fade, float energy, float bass, float beat)
    {
        var warm = LumiereTone.WarmBeam(p, _light);
        var cool = LumiereTone.CoolBeam(p, _light);
        var k = _light ? .64f : 1f;
        var gain = _light ? .80f : 1f;
        var blend = _light ? SKBlendMode.SrcOver : SKBlendMode.Plus;
        foreach (var b in _beams)
        {
            var sway = b.SwayAmp * (MathF.Sin(Tau * (time / b.SwayPeriod + b.SwayPhase)) +
                                    .32f * MathF.Sin(Tau * (time / (b.SwayPeriod * .43f) + b.SwayPhase * 1.7f)));
            sway += energy * .045f * MathF.Sin(Tau * (time / (b.SwayPeriod * 1.3f) + b.SwayPhase));
            var angle = b.Angle + sway;
            var pulse = 1f + b.PulseAmp * MathF.Sin(Tau * (time / b.PulsePeriod + b.PulsePhase));
            var length = b.Length * (1f + .055f * bass + .035f * beat);
            var intensity = b.Intensity * pulse * fade * (1f + .34f * bass + .24f * beat + .12f * energy) * k;
            if (intensity <= .004f) continue;
            var dx = MathF.Cos(angle);
            var dy = MathF.Sin(angle);
            var px = -dy;
            var py = dx;
            var ox = b.Ox;
            var oy = b.Oy;
            var ex = ox + dx * length;
            var ey = oy + dy * length;
            var half0 = b.Width0 * .5f;
            var half1 = half0 + length * MathF.Tan(b.Spread);
            var color = FoliaMath.Mix(warm, cool, b.Cool);
            var total = .34f * intensity;
            using var path = new SKPath();

            // 1. One wide, blurred cone underneath gives the beam a soft atmospheric edge with no banding.
            var halo0 = half0 * 1.16f + 4f;
            var halo1 = half1 * 1.16f + 10f;
            path.MoveTo(ox + px * halo0, oy + py * halo0);
            path.LineTo(ex + px * halo1, ey + py * halo1);
            path.LineTo(ex - px * halo1, ey - py * halo1);
            path.LineTo(ox - px * halo0, oy - py * halo0);
            path.Close();
            using (var halo = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Fill, BlendMode = blend })
            {
                halo.Shader = SKShader.CreateLinearGradient(new SKPoint(ox, oy), new SKPoint(ex, ey),
                    [
                        FoliaMath.WithAlpha(color, 0f), FoliaMath.WithAlpha(color, total * .30f * gain),
                        FoliaMath.WithAlpha(color, total * .17f * gain), FoliaMath.WithAlpha(color, total * .03f * gain),
                        FoliaMath.WithAlpha(color, 0f)
                    ], LayerPos, SKShaderTileMode.Clamp);
                halo.MaskFilter = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, Math.Clamp(half1 * .15f + 4f, 5f, 24f));
                canvas.DrawPath(path, halo);
            }

            // 2. Main cone: many thin nested quads so the cross-section falls off like a soft gaussian, not a wedge.
            for (var layer = 0; layer < Layers; layer++)
            {
                var t = layer / (float)(Layers - 1);
                var sc = 1f - .88f * t;
                var w0 = half0 * sc;
                var w1 = half1 * sc;
                var layerAlpha = total * LayerWeight[layer] * gain;
                if (layerAlpha <= .0012f) continue;
                path.Reset();
                path.MoveTo(ox + px * w0, oy + py * w0);
                path.LineTo(ex + px * w1, ey + py * w1);
                path.LineTo(ex - px * w1, ey - py * w1);
                path.LineTo(ox - px * w0, oy - py * w0);
                path.Close();
                using var paint = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Fill, BlendMode = blend };
                paint.Shader = SKShader.CreateLinearGradient(new SKPoint(ox, oy), new SKPoint(ex, ey),
                    [
                        FoliaMath.WithAlpha(color, 0f), FoliaMath.WithAlpha(color, layerAlpha),
                        FoliaMath.WithAlpha(color, layerAlpha * .58f), FoliaMath.WithAlpha(color, layerAlpha * .10f),
                        FoliaMath.WithAlpha(color, 0f)
                    ], LayerPos, SKShaderTileMode.Clamp);
                canvas.DrawPath(path, paint);
            }

            // 3. Dust-lit rays inside the cone: slim blurred sub-cones that end before the tip so the beam reads as
            //    light passing through smoke with volume and direction.
            if (b.Streaks > .02f)
            {
                var rayColor = FoliaMath.Mix(color, FoliaMath.Lighten(color, .42f), .50f);
                var count = b.Spread < .12f ? 2 : 3;
                for (var j = 0; j < count; j++)
                {
                    var jitter = FoliaMath.Hash((int)(b.Seed * 37f + j * 13), 5);
                    var u = (count <= 1 ? 0f : (j / (float)(count - 1) - .5f) * 1.12f) + (jitter - .5f) * .20f;
                    var reach = .58f + .24f * jitter;
                    var lx = ox + px * u * half0;
                    var ly = oy + py * u * half0;
                    var rLen = length * reach;
                    var mid = half0 + rLen * MathF.Tan(b.Spread);
                    var lx2 = ox + dx * rLen + px * u * mid;
                    var ly2 = oy + dy * rLen + py * u * mid;
                    var wA = MathF.Max(2f, half0 * .18f);
                    var wB = MathF.Max(7f, mid * .085f);
                    var sa = total * b.Streaks * (.36f + .22f * jitter) * gain;
                    if (sa <= .003f) continue;
                    path.Reset();
                    path.MoveTo(lx + px * wA, ly + py * wA);
                    path.LineTo(lx2 + px * wB, ly2 + py * wB);
                    path.LineTo(lx2 - px * wB, ly2 - py * wB);
                    path.LineTo(lx - px * wA, ly - py * wA);
                    path.Close();
                    using var paint = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Fill, BlendMode = blend };
                    paint.Shader = SKShader.CreateLinearGradient(new SKPoint(lx, ly), new SKPoint(lx2, ly2),
                        [
                            FoliaMath.WithAlpha(rayColor, 0f), FoliaMath.WithAlpha(rayColor, sa),
                            FoliaMath.WithAlpha(rayColor, sa * .45f), FoliaMath.WithAlpha(rayColor, 0f)
                        ], [0f, .18f, .62f, 1f], SKShaderTileMode.Clamp);
                    paint.MaskFilter = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, Math.Clamp(wB * .55f, 2.5f, 12f));
                    canvas.DrawPath(path, paint);
                }
            }

            // 4. A soft filament along the axis of the narrow lamps.
            if (b.Spread < .095f && total > .06f)
            {
                var filament = FoliaMath.Mix(color, FoliaMath.Lighten(color, .55f), .60f);
                var rayLen = length * .92f;
                using var stroke = new SKPaint
                {
                    IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = _light ? 2.2f : 3.2f,
                    BlendMode = blend, StrokeCap = SKStrokeCap.Round,
                    MaskFilter = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, _light ? 1.4f : 2.4f)
                };
                stroke.Shader = SKShader.CreateLinearGradient(new SKPoint(ox, oy), new SKPoint(ox + dx * rayLen, oy + dy * rayLen),
                    [
                        FoliaMath.WithAlpha(filament, 0f), FoliaMath.WithAlpha(filament, total * .42f * gain),
                        FoliaMath.WithAlpha(filament, total * .16f * gain), FoliaMath.WithAlpha(filament, 0f)
                    ], [0f, .20f, .60f, 1f], SKShaderTileMode.Clamp);
                canvas.DrawLine(ox, oy, ox + dx * rayLen, oy + dy * rayLen, stroke);
            }
        }
    }

    private void PaintGlares(SKCanvas canvas, FoliaPalette p, float time, float fade, float energy, float bass,
        float beat)
    {
        var warmBase = LumiereTone.WarmBeam(p, _light);
        var warm = FoliaMath.Mix(warmBase, FoliaMath.Lighten(warmBase, .35f), .45f);
        var cool = LumiereTone.CoolBeam(p, _light);
        foreach (var g in _glares)
        {
            var pulse = 1f + .16f * MathF.Sin(time * 2.2f + g.Phase * 2f) + .35f * beat + .22f * bass + .15f * energy;
            var c = FoliaMath.Mix(warm, cool, g.Cool);
            var a = g.Intensity * fade * (_light ? .34f : .46f) * pulse;
            var radius = g.Radius * (1f + .06f * MathF.Sin(time * 1.7f + g.Phase)) * (1f + .10f * bass);
            if (a <= .004f || radius <= 1f) continue;
            FoliaDraw.Radial(canvas, g.X, g.Y, radius * 1.75f, c, a * .24f);
            FoliaDraw.Radial(canvas, g.X, g.Y, radius, c, a * .80f);
            FoliaDraw.Radial(canvas, g.X, g.Y, radius * .26f, FoliaMath.Lighten(c, .36f), a * .85f);
            if (g.Streak > .02f)
                FoliaDraw.Radial(canvas, g.X, g.Y, radius * (2.2f + .8f * g.Streak), FoliaMath.Lighten(c, .22f),
                    a * .34f * g.Streak, .075f);
        }
    }

    /// <summary>Soft volumetric illumination of a stage point, following the same beam geometry as the painter.</summary>
    private float Illuminate(float x, float y, float time, float energy, float bass, float beat)
    {
        var sum = 0f;
        foreach (var b in _beams)
        {
            var sway = b.SwayAmp * (MathF.Sin(Tau * (time / b.SwayPeriod + b.SwayPhase)) +
                                    .32f * MathF.Sin(Tau * (time / (b.SwayPeriod * .43f) + b.SwayPhase * 1.7f)));
            var angle = b.Angle + sway;
            var dx = MathF.Cos(angle);
            var dy = MathF.Sin(angle);
            var rx = x - b.Ox;
            var ry = y - b.Oy;
            var along = rx * dx + ry * dy;
            if (along <= 0f || along > b.Length) continue;
            var perp = MathF.Abs(rx * -dy + ry * dx);
            var half = b.Width0 * .5f + along * MathF.Tan(b.Spread);
            if (half <= .01f) continue;
            var s = perp / half;
            if (s >= 1.25f) continue;
            var edge = 1f - FoliaMath.Smooth(FoliaMath.Clamp01((s - .30f) / .85f));
            var falloff = MathF.Exp(-along / (b.Length * .60f));
            var start = FoliaMath.Smooth(FoliaMath.Clamp01(along / (b.Width0 + 22f)));
            sum += b.Intensity * edge * falloff * start;
        }

        return 1f - MathF.Exp(-sum * (1.2f + .5f * bass + .35f * beat + .2f * energy));
    }

    private void PaintMotes(SKCanvas canvas, FoliaPalette p, float time, float fade, float energy, float bass,
        float beat, float treble)
    {
        var warm = FoliaMath.Mix(LumiereTone.WarmBeam(p, _light), LumiereTone.Lit(p, _light), .35f);
        var cool = _light
            ? FoliaMath.Mix(LumiereTone.CoolBeam(p, _light), p.Ink, .28f)
            : FoliaMath.Mix(LumiereTone.CoolBeam(p, _light), p.Ink, .16f);
        using var paint = new SKPaint { IsAntialias = true };
        var marginX = _w * .06f;
        var marginY = _h * .06f;
        foreach (var m in _motes)
        {
            var speed = .55f + m.Depth * .85f;
            var x = FoliaMath.Fraction(m.Nx + time * m.DriftX * speed + MathF.Sin(time * m.Speed * .55f + m.Phase) * m.Swirl) *
                    (_w + marginX * 2f) - marginX;
            var y = FoliaMath.Fraction(m.Ny + time * m.DriftY * speed + MathF.Cos(time * m.Speed * .47f + m.Phase * 1.6f) * m.Swirl * .8f) *
                    (_h + marginY * 2f) - marginY;
            var lit = Illuminate(x, y, time, energy, bass, beat);
            var tw = .55f + .45f * MathF.Sin(time * m.Twinkle + m.Phase * 2.1f);
            tw = MathF.Min(1.4f, tw + treble * .35f);
            var alpha = (.035f + .26f * m.Depth * m.Depth + .60f * lit) * tw * fade * (1f + .25f * energy);
            alpha = MathF.Min(.92f, alpha);
            if (alpha <= .018f) continue;
            var r = m.Radius * (1f + .40f * lit + .10f * tw);
            var c = lit > .22f ? FoliaMath.Mix(cool, warm, FoliaMath.Clamp01((lit - .22f) * 2.4f)) : cool;
            if (m.Tint > .86f) c = FoliaMath.Mix(c, warm, .8f);
            paint.Color = FoliaMath.WithAlpha(c, alpha);
            canvas.DrawCircle(x, y, r, paint);
            if (r > 1.5f || lit > .30f)
                FoliaDraw.Radial(canvas, x, y, r * (5.5f + 2.5f * lit), c, alpha * (.30f + .22f * lit));
        }
    }

    public void PaintForeground(SKCanvas canvas, in FoliaFrame frame, float time, float enter, float exit, float energy,
        float treble)
    {
        var p = frame.Palette;
        var shade = LumiereTone.Shade(p, _light);
        var w = _w;
        var h = _h;
        using (var paint = new SKPaint { IsAntialias = true })
        {
            paint.Shader = SKShader.CreateRadialGradient(new SKPoint(w * .5f, h * .47f), MathF.Max(w, h) * .74f,
                [
                    FoliaMath.WithAlpha(shade, 0f), FoliaMath.WithAlpha(shade, 0f),
                    FoliaMath.WithAlpha(shade, _light ? .26f : .62f)
                ], [0f, .38f, 1f], SKShaderTileMode.Clamp);
            canvas.DrawRect(0, 0, w, h, paint);
        }

        using (var top = new SKPaint { IsAntialias = true })
        {
            top.Shader = SKShader.CreateLinearGradient(new SKPoint(0, 0), new SKPoint(0, h * .20f),
                [FoliaMath.WithAlpha(shade, _light ? .13f : .38f), FoliaMath.WithAlpha(shade, 0f)], [0f, 1f],
                SKShaderTileMode.Clamp);
            canvas.DrawRect(0, 0, w, h * .20f, top);
        }

        using (var bottom = new SKPaint { IsAntialias = true })
        {
            bottom.Shader = SKShader.CreateLinearGradient(new SKPoint(0, h * .74f), new SKPoint(0, h),
                [FoliaMath.WithAlpha(shade, 0f), FoliaMath.WithAlpha(shade, _light ? .17f : .46f)], [0f, 1f],
                SKShaderTileMode.Clamp);
            canvas.DrawRect(0, h * .74f, w, h * .26f, bottom);
        }

        var warm = LumiereTone.WarmBeam(p, _light);
        var cool = LumiereTone.CoolBeam(p, _light);
        var fade = enter * (1f - .70f * exit);
        foreach (var b in _bokeh)
        {
            var x = FoliaMath.Fraction(b.Nx + time * b.Speed * .006f + MathF.Sin(time * b.Speed + b.Phase) * .012f) * w;
            var y = FoliaMath.Fraction(b.Ny - time * b.Speed * .010f + MathF.Cos(time * b.Speed * .7f + b.Phase * 1.7f) * .010f) * h;
            var tw = .55f + .45f * MathF.Sin(time * b.Speed * 2.1f + b.Phase * 2.4f);
            var alpha = b.Alpha * fade * (.6f + .4f * tw) * (1f + .3f * energy + .3f * treble);
            var c = FoliaMath.Mix(cool, warm, b.Cool);
            FoliaDraw.Radial(canvas, x, y, b.Radius * (1f + .18f * tw), c, alpha);
        }
    }

    public void PaintOverlay(SKCanvas canvas, in FoliaFrame frame, float exit)
    {
        _lineArt.PaintOverlay(canvas, in frame, exit);
    }

    public void Dispose()
    {
        // Smoke images are sampled by recorded compositor frames. Do not free them eagerly while a queued frame may
        // still be replaying after a scene switch; GC finalizers reclaim them when the art is unreachable.
    }
}
