using SkiaSharp;

namespace LemonNeo.Plugin.LyricEffects.Folia.Scenes.Lumiere;

/// <summary>
/// Colours derived from the frame palette so Lumiere keeps its champagne-gold and cool-teal stage language on both
/// the deep navy stage and the warm paper stage. Nothing here caches a theme: every helper reads the palette it is
/// given.
/// </summary>
internal static class LumiereTone
{
    public static SKColor Shift(SKColor color, float hue, float saturation, float lightness, float alpha = 1f)
    {
        var (h, s, l) = FoliaMath.ToHsl(color);
        return FoliaMath.FromHsl(h + hue, Math.Clamp(s * saturation, 0f, 1f), Math.Clamp(l * lightness, 0f, 1f), alpha);
    }

    /// <summary>The sung-word gold: a saturated amber taken from the palette gold, close to the reference's lamp gold.</summary>
    public static SKColor Lit(in FoliaPalette p, bool light)
    {
        if (light)
        {
            var (h, s, l) = FoliaMath.ToHsl(p.Gold);
            var amber = FoliaMath.FromHsl(h - 4f, Math.Clamp(s * 1.12f, .3f, .86f), Math.Clamp(l * .92f, .26f, .8f));
            return FoliaMath.Mix(amber, p.Accent, .25f);
        }

        return Shift(p.Gold, -6f, 1.38f, .92f);
    }

    /// <summary>The hot specular tint layered into bloom, shimmer and the freshly lit glyph.</summary>
    public static SKColor Hot(in FoliaPalette p, bool light)
    {
        var lit = Lit(p, light);
        var hot = FoliaMath.Lighten(lit, light ? .16f : .36f);
        return light ? FoliaMath.Mix(hot, p.Paper, .24f) : FoliaMath.Mix(hot, p.Paper, .05f);
    }

    public static SKColor Deep(in FoliaPalette p, bool light) => FoliaMath.Mix(Lit(p, light), p.Accent, light ? .10f : .34f);

    public static SKColor WarmBeam(in FoliaPalette p, bool light) => light
        ? FoliaMath.Mix(FoliaMath.Mix(FoliaMath.Lighten(p.Gold, .66f), p.Paper, .34f), p.Warm, .10f)
        : FoliaMath.Mix(Shift(p.Gold, -7f, 1.30f, .98f), p.Warm, .18f);

    public static SKColor CoolBeam(in FoliaPalette p, bool light) => light
        ? FoliaMath.Mix(FoliaMath.Mix(FoliaMath.Lighten(p.Mint, .48f), p.Paper, .30f), p.Accent, .08f)
        : FoliaMath.Mix(Shift(p.Mint, 6f, .92f, .90f), p.Sky, .16f);

    public static SKColor Decor(in FoliaPalette p, bool light) =>
        light ? Shift(p.Mint, 4f, .92f, .84f) : p.Mint;

    public static SKColor DecorWarm(in FoliaPalette p, bool light) =>
        light ? FoliaMath.Mix(p.Gold, p.Accent, .40f) : FoliaMath.Mix(p.Gold, p.Warm, .25f);

    public static SKColor AuxText(in FoliaPalette p, bool light) =>
        light ? Shift(p.Mint, 8f, .94f, .74f) : Shift(p.Mint, 12f, .84f, .84f);

    public static SKColor RomanText(in FoliaPalette p, bool light) =>
        light ? FoliaMath.Mix(p.Gold, p.Accent, .45f) : FoliaMath.Mix(p.Gold, p.Warm, .20f);

    public static SKColor FrameLine(in FoliaPalette p, bool light) =>
        light ? FoliaMath.Mix(p.Gold, p.Accent, .55f) : FoliaMath.Mix(p.Gold, p.Warm, .25f);

    public static SKColor Shade(in FoliaPalette p, bool light) =>
        light ? FoliaMath.Mix(p.Accent, p.Shade, .52f) : FoliaMath.Mix(p.Shade, p.Paper, .06f);

    public static SKColor WarmPuff(in FoliaPalette p, bool light) =>
        light ? FoliaMath.Mix(p.Paper, p.Warm, .26f) : FoliaMath.Mix(Shift(p.Gold, -5f, 1.15f, .9f), p.Accent, .34f);

    public static SKColor CoolPuff(in FoliaPalette p, bool light) =>
        light ? FoliaMath.Mix(p.Paper, p.Mint, .28f) : FoliaMath.Mix(Shift(p.Mint, 6f, .72f, .82f), p.Paper, .10f);

    public static SKColor StageTop(in FoliaPalette p, bool light) =>
        light ? FoliaMath.Mix(p.Paper, p.Accent, .15f) : FoliaMath.Mix(p.Shade, p.Paper, .07f);

    public static SKColor StageHigh(in FoliaPalette p, bool light) =>
        light ? FoliaMath.Mix(p.Paper, p.Shade, .40f) : FoliaMath.Mix(p.Shade, p.Paper, .64f);

    public static SKColor StageLow(in FoliaPalette p, bool light) =>
        light ? FoliaMath.Mix(p.Paper, p.Accent, .24f) : FoliaMath.Mix(p.Shade, p.Paper, .30f);
}
