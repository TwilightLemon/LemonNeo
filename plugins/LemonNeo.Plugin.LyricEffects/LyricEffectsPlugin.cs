using System.Globalization;
using LemonNeo.Abstractions.Plugins;
using LemonNeo.Desktop.Abstractions.Lyrics;

namespace LemonNeo.Plugin.LyricEffects;

public sealed class LyricEffectsPlugin : ILyricEffectPlugin
{
    public PluginDescriptor Descriptor { get; } = new("LemonNeo.Plugin.LyricEffects", "Folia Lyrics", "2.0.0");

    public ValueTask InitializeAsync(IPluginContext context, CancellationToken cancellationToken) =>
        ValueTask.CompletedTask;

    public ValueTask ShutdownAsync(CancellationToken cancellationToken) => ValueTask.CompletedTask;

    public IReadOnlyList<LyricEffect> GetEffects(CultureInfo culture)
    {
        var chinese = culture.TwoLetterISOLanguageName == "zh";
        LyricEffect Effect(Style style, string name, string translation, bool startsGroup = false) =>
            new((int)style, chinese ? translation : name, () => new LyricStage(style), startsGroup,
                style == Style.Still);

        // IDs are inherited from the first effect set so a saved selection survives this rebuild.
        // The scenes are a clean rebuild from folia-major's visual language; the weak placeholder styles were removed.
        return
        [
            Effect(Style.Radiance, "Luminous", "流光", startsGroup: true),
            Effect(Style.Impressions, "Mindscape", "心象"),
            Effect(Style.Steps, "Partita", "云阶"),
            Effect(Style.Confession, "Tilt", "倾诉"),
            Effect(Style.Orbit, "Claddagh", "回环", startsGroup: true),
            Effect(Style.Spotlight, "Lumiere", "绘光"),
            Effect(Style.Tuning, "Tune", "调谐"),
            Effect(Style.Clock, "Pendolo", "时计"),
            Effect(Style.Still, "Still", "静止", startsGroup: true)
        ];
    }
}

// Persisted values are independent of menu order and localized names.
internal enum Style
{
    Still = 1,
    Radiance = 2,
    Impressions = 3,
    Steps = 4,
    Confession = 5,
    Chorus = 6,
    Depth = 7,
    Orbit = 8,
    Clock = 9,
    Monet = 10,
    Sonnet = 11,
    Prism = 12,
    Ink = 13,
    Spotlight = 14,
    Fireworks = 15,
    Mist = 16,
    Tuning = 17,
    Marquee = 18,
    Town = 19
}
