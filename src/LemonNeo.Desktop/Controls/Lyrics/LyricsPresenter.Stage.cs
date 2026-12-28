using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;
using LemonNeo.Desktop.Abstractions.Lyrics;
using LemonNeo.Desktop.Controls.Backgrounds;
using LemonNeo.Desktop.Controls.Playback;
using LemonNeo.Desktop.Services;

namespace LemonNeo.Desktop.Controls.Lyrics;

public sealed partial class LyricsPresenter
{
    public static readonly StyledProperty<bool> IsMainPageProperty =
        AvaloniaProperty.Register<LyricsPresenter, bool>(nameof(IsMainPage));

    public bool IsMainPage
    {
        get => GetValue(IsMainPageProperty);
        set => SetValue(IsMainPageProperty, value);
    }

    public static readonly StyledProperty<bool> IsImmersiveProperty =
        AvaloniaProperty.Register<LyricsPresenter, bool>(nameof(IsImmersive));

    public bool IsImmersive
    {
        get => GetValue(IsImmersiveProperty);
        set => SetValue(IsImmersiveProperty, value);
    }

    public static readonly StyledProperty<bool> MeshEnabledProperty =
        AvaloniaProperty.Register<LyricsPresenter, bool>(nameof(MeshEnabled));

    public bool MeshEnabled
    {
        get => GetValue(MeshEnabledProperty);
        set => SetValue(MeshEnabledProperty, value);
    }

    public static readonly StyledProperty<LoadedArtwork?> ArtworkProperty =
        AvaloniaProperty.Register<LyricsPresenter, LoadedArtwork?>(nameof(Artwork));

    public LoadedArtwork? Artwork
    {
        get => GetValue(ArtworkProperty);
        set => SetValue(ArtworkProperty, value);
    }

    public static readonly StyledProperty<LyricEffect?> AnimationProperty =
        AvaloniaProperty.Register<LyricsPresenter, LyricEffect?>(nameof(Animation));

    public LyricEffect? Animation
    {
        get => GetValue(AnimationProperty);
        set => SetValue(AnimationProperty, value);
    }

    public static readonly StyledProperty<IBrush?> AccentBrushProperty =
        AvaloniaProperty.Register<LyricsPresenter, IBrush?>(nameof(AccentBrush));

    public IBrush? AccentBrush
    {
        get => GetValue(AccentBrushProperty);
        set => SetValue(AccentBrushProperty, value);
    }

    public static readonly StyledProperty<IBrush?> CanvasBrushProperty =
        AvaloniaProperty.Register<LyricsPresenter, IBrush?>(nameof(CanvasBrush));

    public IBrush? CanvasBrush
    {
        get => GetValue(CanvasBrushProperty);
        set => SetValue(CanvasBrushProperty, value);
    }

    internal AudioVisualizer? Spectrum { get; set; }
    internal event EventHandler? AnimationFailed;

    private readonly Border _readingShade = new() { IsHitTestVisible = false };
    private readonly LyricStage _stage = new() { IsVisible = false, Focusable = true, ClipToBounds = true };
    private IBrush? _readingBrush;
    private SolidColorBrush? _themeBrush;
    private bool _stageFailed;
    private double InactiveOpacity => IsMainPage ? .92 : .62;
    internal bool DarkLyrics => (UnreachedBrush as ISolidColorBrush)?.Color.R is not < 128;
    internal Color InkColor
    {
        get
        {
            var color = (UnreachedBrush as ISolidColorBrush)?.Color ?? (DarkLyrics ? Colors.White : Colors.Black);
            return Color.FromRgb(color.R, color.G, color.B);
        }
    }

    internal Color AccentColor => (AccentBrush as ISolidColorBrush)?.Color is { } accent && accent.A > 0
        ? Color.FromRgb(accent.R, accent.G, accent.B)
        : Color.FromRgb(228, 177, 94);

    internal Color CanvasColor => (CanvasBrush as ISolidColorBrush)?.Color is { } canvas && canvas.A > 0
        ? Color.FromRgb(canvas.R, canvas.G, canvas.B)
        : DarkLyrics ? Color.FromRgb(15, 20, 34) : Color.FromRgb(243, 241, 234);

    private MeshColorLimits? _limits;
    internal Color ReadingTint { get; private set; }

    internal void SetColorLimits(MeshColorLimits? limits)
    {
        _limits = limits;
        UpdateReadingColors();
        _stage.InvalidateVisual();
    }

    // ThemeResources animates stable SolidColorBrush instances. A property binding alone
    // cannot see changes to their color, and the shared brush must not retain a detached page.
    private void ObserveThemeBrush()
    {
        var next = _attached && IsMainPage ? UnreachedBrush as SolidColorBrush : null;
        if (_themeBrush == next) return;
        if (_themeBrush is not null) _themeBrush.PropertyChanged -= OnThemeColorChanged;
        _themeBrush = next;
        if (next is not null) next.PropertyChanged += OnThemeColorChanged;
    }

    private void OnThemeColorChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property != SolidColorBrush.ColorProperty || _readingBrush == LyricContrast.Text(DarkLyrics)) return;
        UpdateAppearance();
        _stage.InvalidateVisual();
    }

    private void UpdateReadingColors()
    {
        _readingBrush = IsMainPage ? LyricContrast.Text(DarkLyrics) : null;
        ReadingTint = default;
        if (IsMainPage && MeshEnabled && (_limits is not null || Artwork is not null))
        {
            var worst = DarkLyrics ? Colors.White : Colors.Black;
            if (_limits is { } limits)
            {
                var rgb = DarkLyrics ? limits.DarkMaximum : limits.LightMinimum;
                worst = Color.FromRgb((byte)rgb.X, (byte)rgb.Y, (byte)rgb.Z);
            }
            ReadingTint = LyricContrast.Backing(DarkLyrics, worst);
        }
        _readingShade.Background = ReadingTint.A > 0 ? LyricBrushes.Fade(ReadingTint, false, .1) : null;
        _readingShade.OpacityMask = ReadingTint.A > 0
            ? LyricBrushes.Fade(Colors.White, true, TextAlignment == TextAlignment.Left ? .015 : .12)
            : null;
    }

    private void ConnectStage()
    {
        _stage.Tapped += async (_, e) =>
        {
            var index = _stage.HitLine(e.GetPosition(_stage));
            if (index < 0 || index >= _rows.Count || !CanSeekToRow(_rows[index], out var target)) return;
            e.Handled = true;
            await SeekToLineAsync(target);
        };
        _stage.PointerWheelChanged += (_, e) =>
        {
            Browse(-Math.Sign(e.Delta.Y) * FontSize * 3);
            e.Handled = true;
        };
        _stage.KeyDown += async (_, e) =>
        {
            if (e.Key is Key.Enter or Key.Space && CurrentIndex >= 0 &&
                CanSeekToRow(_rows[CurrentIndex], out var target))
            {
                e.Handled = true;
                await SeekToLineAsync(target);
                return;
            }
            var amount = e.Key switch
            {
                Key.Up => -FontSize * 3, Key.Down => FontSize * 3,
                Key.PageUp => -Bounds.Height, Key.PageDown => Bounds.Height,
                Key.Home => -_scroll.Extent.Height, Key.End => _scroll.Extent.Height,
                _ => 0
            };
            if (amount == 0) return;
            e.Handled = true;
            Browse(amount);
        };
        _stage.Failed += (_, _) =>
        {
            _stageFailed = true;
            Dispatcher.UIThread.Post(() =>
            {
                if (!_stageFailed || !_attached) return;
                UpdatePosition(LivePosition, false);
                AnimationFailed?.Invoke(this, EventArgs.Empty);
            });
        };
    }

    private void Browse(double delta)
    {
        CenterCurrentLine(false);
        SuspendFollowing();
        _scroll.Offset = new Vector(0, Math.Clamp(_scroll.Offset.Y + delta, 0,
            Math.Max(0, _scroll.Extent.Height - _scroll.Viewport.Height)));
        _scroll.Focus();
    }

    private void OnStagePropertyChanged(AvaloniaProperty property)
    {
        if (property == UnreachedBrushProperty || property == IsMainPageProperty) ObserveThemeBrush();
        if (property != AnimationProperty && property != IsImmersiveProperty &&
            property != IsMainPageProperty && property != ArtworkProperty && property != MeshEnabledProperty &&
            property != SubTextOpacityProperty && property != AccentBrushProperty && property != CanvasBrushProperty) return;

        if (property == AnimationProperty)
        {
            _stageFailed = false;
            UpdateStageVisibility(-1);
        }
        else if (_stage.IsVisible) _stage.InvalidateVisual();
        if (property == IsMainPageProperty || property == SubTextOpacityProperty) UpdateAppearance();
        else if (property == ArtworkProperty || property == MeshEnabledProperty) UpdateReadingColors();
        UpdatePosition(LivePosition, false);
        RequestAnimationFrame();
    }

    private void UpdateStageVisibility(int index)
    {
        var active = _attached && IsMainPage && IsFollowing && !_stageFailed && index >= 0 &&
                     Animation is not null && _timedRows.Length > 0;
        if (active == _stage.IsVisible) return;
        _stage.IsVisible = active;
        // Keep the list measured for immediate wheel/keyboard browsing, including during a pause.
        _scroll.Opacity = active ? 0 : 1;
        _scroll.IsHitTestVisible = _scroll.IsEnabled = !active;
        _readingShade.IsVisible = !active;
        if (active) _stage.Attach(this, _rows.Select(row => row.Source.Main).ToArray());
        else _stage.Reset();
        _scrollClock.Reset();
    }
}
