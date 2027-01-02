using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace LemonNeo.Desktop.Controls.Shared;

public sealed class SourceIcon : Image
{
    public static readonly StyledProperty<string?> IconProperty =
        AvaloniaProperty.Register<SourceIcon, string?>(nameof(Icon));
    public static readonly StyledProperty<IBrush?> ForegroundProperty =
        AvaloniaProperty.Register<SourceIcon, IBrush?>(nameof(Foreground));

    public string? Icon
    {
        get => GetValue(IconProperty);
        set => SetValue(IconProperty, value);
    }

    public IBrush? Foreground
    {
        get => GetValue(ForegroundProperty);
        set => SetValue(ForegroundProperty, value);
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        UpdateImage();
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == IconProperty || change.Property == ForegroundProperty) UpdateImage();
    }

    private void UpdateImage()
    {
        if (this.FindResource(typeof(SourceIconCatalog)) is SourceIconCatalog catalog)
            Source = catalog.Get(Icon, (Foreground as ISolidColorBrush)?.Color ?? Colors.Black);
    }
}
