using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Styling;
using LemonNeo.Abstractions.Providers;
using LemonNeo.Core.Music;
using LemonNeo.Desktop.Utils;

namespace LemonNeo.Desktop.Resources.Themes;

/// <summary>Platform colors are scoped to the mounted page. The shell keeps the user's theme.</summary>
internal sealed class DiscoveryTheme(string providerId)
{
    private static readonly string[] Roles =
        ["Accent", "AccentSoft", "AccentText", "OnAccent", "Artwork", "Hover", "Focus", "Selection", "SelectionHover"];

    public SolidColorBrush Accent { get; } = new(Color.Parse(providerId switch
    {
        MusicIdNamespaces.KugouMusic => "#1686ED",
        MusicIdNamespaces.NeteaseMusic => "#E33948",
        MusicIdNamespaces.QQMusic => "#08B971",
        _ => "#627AAA"
    }));

    public IBrush SectionBackground(DiscoveryKind kind)
    {
        var color = Color.Parse(kind switch
        {
            DiscoveryKind.Daily when providerId == MusicIdNamespaces.NeteaseMusic => "#BE3044",
            DiscoveryKind.Radio when providerId == MusicIdNamespaces.NeteaseMusic => "#503464",
            DiscoveryKind.Radio => "#9C6727",
            DiscoveryKind.PersonalMix => "#087E58",
            DiscoveryKind.Daily => "#087E90",
            DiscoveryKind.Charts => "#8B45A6",
            DiscoveryKind.Playlists => "#BD542B",
            _ => "#2B68B7"
        });
        return new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
            EndPoint = new RelativePoint(1, 1, RelativeUnit.Relative),
            GradientStops = [new GradientStop(color, .3), new GradientStop(ThemePalette.Mix(color, Colors.White, .46), 1)]
        };
    }

    public void Apply(Control view)
    {
        var palette = ThemePalette.FromArtwork(Accent.Color);
        void Update()
        {
            var colors = ThemePalette.Create(palette, view.ActualThemeVariant == ThemeVariant.Dark);
            foreach (var role in Roles) view.Resources[$"Brush.{role}"] = new SolidColorBrush(colors[role]);
        }

        Update();
        view.ActualThemeVariantChanged += (_, _) => Update();
    }
}
