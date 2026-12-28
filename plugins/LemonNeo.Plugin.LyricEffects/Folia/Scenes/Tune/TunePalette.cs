using SkiaSharp;

namespace LemonNeo.Plugin.LyricEffects.Folia.Scenes.Tune;

/// <summary>Semantic colour roles in the character-cell world; the cell keeps only the role, never a colour.</summary>
internal enum TuneTint : byte
{
    Ink = 0,
    Muted = 1,
    Warm = 2,
    Accent = 3,
    Cool = 4,
    CoolDeep = 5,
    Green = 6,
    Rose = 7,
    Deep = 8,
    Wood = 9,
    Sky = 10
}

/// <summary>
/// The world's colour roles derived from the theme palette: paper and ink are the theme's own, warm tones come from
/// Gold / Accent, and the cool, green and rose accents are hue-shifted copies of the theme accent so a warm theme
/// still gets a starlit blue and pine green, and a light theme keeps them dark enough to read on paper.
/// </summary>
internal readonly struct TuneTints
{
    private readonly SKColor _ink;
    private readonly SKColor _muted;
    private readonly SKColor _warm;
    private readonly SKColor _accent;
    private readonly SKColor _cool;
    private readonly SKColor _coolDeep;
    private readonly SKColor _green;
    private readonly SKColor _rose;
    private readonly SKColor _deep;
    private readonly SKColor _wood;
    private readonly SKColor _sky;

    private TuneTints(SKColor ink, SKColor muted, SKColor warm, SKColor accent, SKColor cool, SKColor coolDeep,
        SKColor green, SKColor rose, SKColor deep, SKColor wood, SKColor sky)
    {
        _ink = ink;
        _muted = muted;
        _warm = warm;
        _accent = accent;
        _cool = cool;
        _coolDeep = coolDeep;
        _green = green;
        _rose = rose;
        _deep = deep;
        _wood = wood;
        _sky = sky;
    }

    public bool Light { get; private init; }

    public static TuneTints Build(FoliaPalette p)
    {
        var dark = !p.Light;
        var (ah, aS, _) = FoliaMath.ToHsl(p.Accent);
        var sat = FoliaMath.Clamp(aS, .36f, .70f);
        var cool = FoliaMath.FromHsl(ah - 164f, FoliaMath.Clamp(sat, .44f, .68f), dark ? .68f : .40f);
        var coolDeep = FoliaMath.FromHsl(ah - 172f, FoliaMath.Clamp(sat, .48f, .72f), dark ? .36f : .32f);
        var green = FoliaMath.FromHsl(ah + 104f, FoliaMath.Clamp(sat, .40f, .62f), dark ? .62f : .36f);
        var rose = FoliaMath.FromHsl(ah - 24f, FoliaMath.Clamp(sat, .48f, .72f), dark ? .68f : .42f);
        var deep = dark ? FoliaMath.Mix(p.Paper, SKColors.Black, .42f) : FoliaMath.Mix(p.Paper, p.Ink, .15f);
        var wood = FoliaMath.Mix(p.Gold, rose, .50f);
        var sky = FoliaMath.FromHsl(ah - 168f, FoliaMath.Clamp(sat, .46f, .70f), dark ? .76f : .42f);
        return new TuneTints(p.Ink, p.InkSoft, p.Gold, p.Accent, cool, coolDeep, green, rose, deep, wood, sky)
        {
            Light = p.Light
        };
    }

    public SKColor Get(TuneTint tint) => tint switch
    {
        TuneTint.Ink => _ink,
        TuneTint.Muted => _muted,
        TuneTint.Warm => _warm,
        TuneTint.Accent => _accent,
        TuneTint.Cool => _cool,
        TuneTint.CoolDeep => _coolDeep,
        TuneTint.Green => _green,
        TuneTint.Rose => _rose,
        TuneTint.Deep => _deep,
        TuneTint.Wood => _wood,
        TuneTint.Sky => _sky,
        _ => _ink
    };
}
