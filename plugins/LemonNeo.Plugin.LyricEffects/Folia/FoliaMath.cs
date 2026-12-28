using SkiaSharp;

namespace LemonNeo.Plugin.LyricEffects.Folia;

/// <summary>Small, allocation-free curve, hash and colour helpers shared by the Folia-style scenes.</summary>
internal static class FoliaMath
{
    public const float Tau = MathF.PI * 2;

    public static float Clamp(float value, float min, float max) =>
        value <= min ? min : value >= max ? max : value;

    public static float Clamp01(float value) => value <= 0 ? 0 : value >= 1 ? 1 : value;

    public static float Lerp(float from, float to, float amount) => from + (to - from) * amount;

    public static float InverseLerp(float from, float to, float value) =>
        MathF.Abs(to - from) < 1e-6f ? 0 : Clamp01((value - from) / (to - from));

    public static float Remap(float value, float fromMin, float fromMax, float toMin, float toMax) =>
        Lerp(toMin, toMax, InverseLerp(fromMin, fromMax, value));

    public static float Smooth(float value)
    {
        value = Clamp01(value);
        return value * value * (3 - 2 * value);
    }

    public static float Smoother(float value)
    {
        value = Clamp01(value);
        return value * value * value * (value * (value * 6 - 15) + 10);
    }

    public static float EaseInQuad(float value)
    {
        value = Clamp01(value);
        return value * value;
    }

    public static float EaseOutQuad(float value)
    {
        value = Clamp01(value);
        return 1 - (1 - value) * (1 - value);
    }

    public static float EaseInOutQuad(float value)
    {
        value = Clamp01(value);
        return value < .5f ? 2 * value * value : 1 - MathF.Pow(-2 * value + 2, 2) / 2;
    }

    public static float EaseInCubic(float value)
    {
        value = Clamp01(value);
        return value * value * value;
    }

    public static float EaseOutCubic(float value)
    {
        value = 1 - Clamp01(value);
        return 1 - value * value * value;
    }

    public static float EaseInOutCubic(float value)
    {
        value = Clamp01(value);
        return value < .5f ? 4 * value * value * value : 1 - MathF.Pow(-2 * value + 2, 3) / 2;
    }

    public static float EaseOutQuint(float value)
    {
        value = 1 - Clamp01(value);
        return 1 - value * value * value * value * value;
    }

    public static float EaseInQuint(float value)
    {
        value = Clamp01(value);
        return value * value * value * value * value;
    }

    public static float EaseOutExpo(float value)
    {
        value = Clamp01(value);
        return value >= 1 ? 1 : 1 - MathF.Pow(2, -10 * value);
    }

    public static float EaseOutBack(float value)
    {
        value = Clamp01(value);
        const float c1 = 1.70158f;
        const float c3 = c1 + 1;
        var shifted = value - 1;
        return 1 + c3 * shifted * shifted * shifted + c1 * shifted * shifted;
    }

    public static float EaseOutElastic(float value)
    {
        value = Clamp01(value);
        if (value is <= 0 or >= 1) return value;
        const float c4 = Tau / 3;
        return MathF.Pow(2, -10 * value) * MathF.Sin((value * 10 - .75f) * c4) + 1;
    }

    /// <summary>A compact bell that peaks near the middle of a phase.</summary>
    public static float Arch(float phase)
    {
        var arc = 4 * phase * (1 - phase);
        return arc * arc;
    }

    /// <summary>Exponential decay pulse, 1 at age 0.</summary>
    public static float Pulse(float age, float decay) => age < 0 ? 0 : MathF.Exp(-age * decay);

    public static float Sin01(float radians) => .5f + .5f * MathF.Sin(radians);

    public static float Cos01(float radians) => .5f + .5f * MathF.Cos(radians);

    public static float Fraction(float value) => value - MathF.Floor(value);

    public static float PingPong(float value)
    {
        var fraction = Fraction(value);
        return fraction < .5f ? fraction * 2 : 2 - fraction * 2;
    }

    public static float Hash(int x, int y = 0)
    {
        unchecked
        {
            uint hash = (uint)x * 374761393u + (uint)y * 668265263u;
            hash = (hash ^ (hash >> 13)) * 1274126177u;
            hash ^= hash >> 16;
            return (hash & 0x00FFFFFFu) / 16777216f;
        }
    }

    /// <summary>Signed deterministic hash in [-1, 1].</summary>
    public static float Signed(int x, int y = 0) => Hash(x, y) * 2 - 1;

    public static float Hash(uint seed)
    {
        unchecked
        {
            seed ^= seed >> 16;
            seed *= 0x7feb352du;
            seed ^= seed >> 15;
            seed *= 0x846ca68bu;
            seed ^= seed >> 16;
            return (seed & 0x00FFFFFFu) / 16777216f;
        }
    }

    /// <summary>Smooth value noise in [0, 1]; anchored to integer coordinates.</summary>
    public static float Noise(float x, float y = 0)
    {
        var xi = (int)MathF.Floor(x);
        var yi = (int)MathF.Floor(y);
        var fx = x - xi;
        var fy = y - yi;
        var u = fx * fx * (3 - 2 * fx);
        var v = fy * fy * (3 - 2 * fy);
        var a = Hash(xi, yi);
        var b = Hash(xi + 1, yi);
        var c = Hash(xi, yi + 1);
        var d = Hash(xi + 1, yi + 1);
        return Lerp(Lerp(a, b, u), Lerp(c, d, u), v);
    }

    public static float Fbm(float x, float y, int octaves = 3)
    {
        var total = 0f;
        var amplitude = .5f;
        var norm = 0f;
        for (var i = 0; i < octaves; i++)
        {
            total += Noise(x, y) * amplitude;
            norm += amplitude;
            x = x * 2.03f + 17.1f;
            y = y * 1.97f + 9.2f;
            amplitude *= .5f;
        }

        return norm > 0 ? total / norm : 0;
    }

    public static SKColor Mix(SKColor from, SKColor to, float amount)
    {
        amount = Clamp01(amount);
        return new SKColor(
            (byte)MathF.Round(Lerp(from.Red, to.Red, amount)),
            (byte)MathF.Round(Lerp(from.Green, to.Green, amount)),
            (byte)MathF.Round(Lerp(from.Blue, to.Blue, amount)),
            (byte)MathF.Round(Lerp(from.Alpha, to.Alpha, amount)));
    }

    public static SKColor WithAlpha(SKColor color, float alpha) =>
        color.WithAlpha((byte)Math.Clamp((int)MathF.Round(Clamp01(alpha) * 255), 0, 255));

    public static SKColor WithAlpha(SKColor color, float alpha, float multiplier) =>
        WithAlpha(color, alpha * multiplier);

    public static float Luma(SKColor color) =>
        (.2126f * color.Red + .7152f * color.Green + .0722f * color.Blue) / 255f;

    public static float MaxChannel(SKColor color) => MathF.Max(color.Red, MathF.Max(color.Green, color.Blue)) / 255f;

    public static float MinChannel(SKColor color) => MathF.Min(color.Red, MathF.Min(color.Green, color.Blue)) / 255f;

    public static float Saturation(SKColor color)
    {
        var max = MaxChannel(color);
        var min = MinChannel(color);
        return max <= 1e-5f ? 0 : (max - min) / max;
    }

    public static (float Hue, float Saturation, float Lightness) ToHsl(SKColor color)
    {
        var r = color.Red / 255f;
        var g = color.Green / 255f;
        var b = color.Blue / 255f;
        var max = MathF.Max(r, MathF.Max(g, b));
        var min = MathF.Min(r, MathF.Min(g, b));
        var lightness = (max + min) * .5f;
        var delta = max - min;
        if (delta < 1e-6f) return (0, 0, lightness);
        var saturation = delta / (1 - MathF.Abs(2 * lightness - 1));
        float hue;
        if (MathF.Abs(max - r) < 1e-6f) hue = ((g - b) / delta + (g < b ? 6 : 0)) * 60;
        else if (MathF.Abs(max - g) < 1e-6f) hue = ((b - r) / delta + 2) * 60;
        else hue = ((r - g) / delta + 4) * 60;
        return (hue, saturation, lightness);
    }

    public static SKColor FromHsl(float hue, float saturation, float lightness, float alpha = 1)
    {
        hue = ((hue % 360) + 360) % 360;
        saturation = Clamp01(saturation);
        lightness = Clamp01(lightness);
        var c = (1 - MathF.Abs(2 * lightness - 1)) * saturation;
        var x = c * (1 - MathF.Abs(hue / 60 % 2 - 1));
        var m = lightness - c / 2;
        var (r, g, b) = (int)(hue / 60) switch
        {
            0 => (c, x, 0f),
            1 => (x, c, 0f),
            2 => (0f, c, x),
            3 => (0f, x, c),
            4 => (x, 0f, c),
            _ => (c, 0f, x)
        };
        return new SKColor(
            (byte)Math.Clamp((int)MathF.Round((r + m) * 255), 0, 255),
            (byte)Math.Clamp((int)MathF.Round((g + m) * 255), 0, 255),
            (byte)Math.Clamp((int)MathF.Round((b + m) * 255), 0, 255),
            (byte)Math.Clamp((int)MathF.Round(Clamp01(alpha) * 255), 0, 255));
    }

    public static SKColor ShiftHue(SKColor color, float degrees, float? saturation = null, float? lightness = null)
    {
        var (h, s, l) = ToHsl(color);
        return FromHsl(h + degrees, saturation ?? s, lightness ?? l, color.Alpha / 255f);
    }

    public static SKColor Opaque(SKColor color) => color.WithAlpha(255);

    public static SKColor Lighten(SKColor color, float amount) =>
        Mix(Opaque(color), SKColors.White, amount);

    public static SKColor Darken(SKColor color, float amount) =>
        Mix(Opaque(color), SKColors.Black, amount);
}
