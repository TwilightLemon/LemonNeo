using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using LemonNeo.Abstractions.Providers;

namespace LemonNeo.Desktop.Controls.Shared;

/// <summary>
///     Draws provider-owned brand artwork. Plugins supply the icon through their provider
///     descriptor; the control owns sizing and theme tinting, with a generic host fallback.
/// </summary>
public sealed class SourceIcon : Control
{
    public static readonly StyledProperty<ProviderIcon?> IconProperty =
        AvaloniaProperty.Register<SourceIcon, ProviderIcon?>(nameof(Icon));

    public static readonly StyledProperty<IBrush?> ForegroundProperty =
        AvaloniaProperty.Register<SourceIcon, IBrush?>(nameof(Foreground));

    static SourceIcon()
    {
        AffectsRender<SourceIcon>(IconProperty, ForegroundProperty);
        WidthProperty.OverrideDefaultValue<SourceIcon>(18);
        HeightProperty.OverrideDefaultValue<SourceIcon>(18);
        FocusableProperty.OverrideDefaultValue<SourceIcon>(false);
        IsHitTestVisibleProperty.OverrideDefaultValue<SourceIcon>(false);
    }

    public ProviderIcon? Icon
    {
        get => GetValue(IconProperty);
        set => SetValue(IconProperty, value);
    }

    public IBrush? Foreground
    {
        get => GetValue(ForegroundProperty);
        set => SetValue(ForegroundProperty, value);
    }

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        var asset = SourceIconCatalog.Get(Icon);
        var bounds = Bounds;
        if (asset.Layers.Count == 0 || bounds.Width <= 0 || bounds.Height <= 0) return;

        var scale = Math.Min(bounds.Width / asset.ViewBox.Width, bounds.Height / asset.ViewBox.Height);
        if (!(scale > 0)) return;
        var left = (bounds.Width - asset.ViewBox.Width * scale) / 2 - asset.ViewBox.X * scale;
        var top = (bounds.Height - asset.ViewBox.Height * scale) / 2 - asset.ViewBox.Y * scale;
        using (context.PushTransform(Matrix.CreateScale(scale, scale) * Matrix.CreateTranslation(left, top)))
        {
            foreach (var layer in asset.Layers)
                context.DrawGeometry(layer.Brush ?? Foreground ?? Brushes.Black, null, layer.Geometry);
        }
    }
}
