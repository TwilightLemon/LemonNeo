using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;
using LemonNeo.Desktop.Abstractions.Lyrics;
using LemonNeo.Desktop.Controls.Playback;
using LemonNeo.Desktop.Services;

namespace LemonNeo.Desktop.Controls.Lyrics;

public sealed partial class LyricsPresenter
{
    public static readonly StyledProperty<bool> IsImmersiveProperty =
        AvaloniaProperty.Register<LyricsPresenter, bool>(nameof(IsImmersive));

    public bool IsImmersive
    {
        get => GetValue(IsImmersiveProperty);
        set => SetValue(IsImmersiveProperty, value);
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

    public static readonly StyledProperty<IAudioVisualizerSource?> SpectrumSourceProperty =
        AvaloniaProperty.Register<LyricsPresenter, IAudioVisualizerSource?>(nameof(SpectrumSource));

    public IAudioVisualizerSource? SpectrumSource
    {
        get => GetValue(SpectrumSourceProperty);
        set => SetValue(SpectrumSourceProperty, value);
    }

    public static readonly StyledProperty<bool> SpectrumEnabledProperty =
        AvaloniaProperty.Register<LyricsPresenter, bool>(nameof(SpectrumEnabled));

    public bool SpectrumEnabled
    {
        get => GetValue(SpectrumEnabledProperty);
        set => SetValue(SpectrumEnabledProperty, value);
    }

    private AudioVisualizerProcessor? _processor;
    private float[]? _bars;

    private void UpdateSpectrum()
    {
        if (_stage is { IsVisible: true } && SpectrumEnabled && IsPlaying && !IsStopped && AnimatesLyrics &&
            IsEffectivelyVisible && _animationRoot is Window { WindowState: not WindowState.Minimized } &&
            SpectrumSource is { } source)
        {
            if (_processor is not null) return;
            _bars ??= new float[36];
            _processor = new AudioVisualizerProcessor(source, _bars.Length);
            _processor.Start();
        }
        else
        {
            _processor?.Dispose();
            _processor = null;
        }
    }

    internal ReadOnlySpan<float> CurrentSpectrum
    {
        get
        {
            if (_processor is null) return [];
            _processor.CopyCurrent(_bars);
            return _bars;
        }
    }

    internal event EventHandler? AnimationFailed;

    private readonly Grid _surface;
    private LyricStage? _stage;
    private SolidColorBrush? _themeBrush;
    private bool _stageFailed;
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

    // ThemeResources animates stable SolidColorBrush instances. A property binding alone
    // cannot see changes to their color, and the shared brush must not retain a detached page.
    private void ObserveThemeBrush()
    {
        var next = _attached && Animation is not null ? UnreachedBrush as SolidColorBrush : null;
        if (_themeBrush == next) return;
        if (_themeBrush is not null) _themeBrush.PropertyChanged -= OnThemeColorChanged;
        _themeBrush = next;
        if (next is not null) next.PropertyChanged += OnThemeColorChanged;
    }

    private void OnThemeColorChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == SolidColorBrush.ColorProperty) _stage?.InvalidateVisual();
    }

    // Reserve space for the floating controls in list mode without resizing a scene on hover.
    internal void SetOverlayInsets(double top, double bottom)
    {
        _scroll.Margin = new Thickness(12, top + 16, 12, bottom + 40);
        _follow.Margin = new Thickness(0, 0, 0, bottom);
    }

    private void ConnectStage()
    {
        _stage = new LyricStage { IsVisible = false, Focusable = true, ClipToBounds = true };
        _surface.Children.Add(_stage);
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
        if (property == SpectrumSourceProperty)
        {
            _processor?.Dispose();
            _processor = null;
        }
        if (property == SpectrumSourceProperty || property == SpectrumEnabledProperty ||
            property == IsPlayingProperty || property == IsStoppedProperty || property == ReduceMotionProperty)
            UpdateSpectrum();
        if (property == UnreachedBrushProperty || property == AnimationProperty) ObserveThemeBrush();
        if (property != AnimationProperty && property != IsImmersiveProperty &&
            property != ArtworkProperty && property != AccentBrushProperty && property != CanvasBrushProperty) return;

        if (property == AnimationProperty)
        {
            if (_stage is null && Animation is not null) ConnectStage();
            _stageFailed = false;
            UpdateStageVisibility(-1);
        }
        else if (_stage is { IsVisible: true }) _stage.InvalidateVisual();
        UpdatePosition(LivePosition, false);
        RequestAnimationFrame();
    }

    private void UpdateStageVisibility(int index)
    {
        if (_stage is null) return;
        var active = _attached && !IsCompact && IsFollowing && !_stageFailed && index >= 0 &&
                     Animation is not null && _timedRows.Length > 0;
        if (active == _stage.IsVisible) return;
        _stage.IsVisible = active;
        // Keep the list measured for immediate wheel/keyboard browsing, including during a pause.
        _scroll.Opacity = active ? 0 : 1;
        _scroll.IsHitTestVisible = _scroll.IsEnabled = !active;
        UpdateSpectrum();
        if (active) _stage.Attach(this, _rows.Select(row => row.Source.Main).ToArray());
        else _stage.Reset();
        _scrollClock.Reset();
    }
}
