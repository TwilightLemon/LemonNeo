using System.Diagnostics;
using System.Windows.Input;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.VisualTree;
using CommunityToolkit.Mvvm.Input;
using LemonNeo.Application.Lyrics;
using LemonNeo.Core.Lyrics;
using LemonNeo.Desktop.Controls.Shared;
using CoreLyrics = LemonNeo.Core.Lyrics.Lyrics;

namespace LemonNeo.Desktop.Controls.Lyrics;

/// <summary>A scrollable lyric timeline with a playback clock and rendering-synchronized animations.</summary>
public sealed partial class LyricsPresenter : UserControl
{
    // These properties do not inherit through the control tree. Only lyric text receives the chosen fonts.
    public static readonly StyledProperty<string?> LyricFontFamiliesProperty =
        AvaloniaProperty.Register<LyricsPresenter, string?>(nameof(LyricFontFamilies));

    public static readonly StyledProperty<bool> IsVerticalProperty =
        AvaloniaProperty.Register<LyricsPresenter, bool>(nameof(IsVertical));

    public string? LyricFontFamilies
    {
        get => GetValue(LyricFontFamiliesProperty);
        set => SetValue(LyricFontFamiliesProperty, value);
    }

    public bool IsVertical
    {
        get => GetValue(IsVerticalProperty);
        set => SetValue(IsVerticalProperty, value);
    }

    public static readonly StyledProperty<CoreLyrics?> DocumentProperty =
        AvaloniaProperty.Register<LyricsPresenter, CoreLyrics?>(nameof(Document));

    public static readonly StyledProperty<double> PlaybackSpeedProperty =
        AvaloniaProperty.Register<LyricsPresenter, double>(nameof(PlaybackSpeed), 1);

    public static readonly StyledProperty<double> PositionMillisecondsProperty =
        AvaloniaProperty.Register<LyricsPresenter, double>(nameof(PositionMilliseconds));

    public static readonly StyledProperty<LyricTiming> TimingProperty =
        AvaloniaProperty.Register<LyricsPresenter, LyricTiming>(nameof(Timing), new LyricTiming());

    public static readonly StyledProperty<double> DurationMillisecondsProperty =
        AvaloniaProperty.Register<LyricsPresenter, double>(nameof(DurationMilliseconds));

    public static readonly StyledProperty<bool> IsPlayingProperty =
        AvaloniaProperty.Register<LyricsPresenter, bool>(nameof(IsPlaying));

    public static readonly StyledProperty<bool> IsStoppedProperty =
        AvaloniaProperty.Register<LyricsPresenter, bool>(nameof(IsStopped), true);

    public static readonly StyledProperty<bool> ShowRomanizationProperty =
        AvaloniaProperty.Register<LyricsPresenter, bool>(nameof(ShowRomanization), true);

    public static readonly StyledProperty<bool> ShowTranslationProperty =
        AvaloniaProperty.Register<LyricsPresenter, bool>(nameof(ShowTranslation), true);

    public static readonly StyledProperty<bool> BoldLyricsProperty =
        AvaloniaProperty.Register<LyricsPresenter, bool>(nameof(BoldLyrics));

    public static readonly StyledProperty<bool> ReduceMotionProperty =
        AvaloniaProperty.Register<LyricsPresenter, bool>(nameof(ReduceMotion));

    public static readonly StyledProperty<double> LongWordDurationMultiplierProperty =
        LyricText.LongWordDurationMultiplierProperty.AddOwner<LyricsPresenter>();

    public static readonly StyledProperty<TextAlignment> TextAlignmentProperty =
        AvaloniaProperty.Register<LyricsPresenter, TextAlignment>(nameof(TextAlignment), TextAlignment.Center);

    public static readonly StyledProperty<IBrush?> ReachedBrushProperty =
        AvaloniaProperty.Register<LyricsPresenter, IBrush?>(nameof(ReachedBrush));

    public static readonly StyledProperty<IBrush?> UnreachedBrushProperty =
        AvaloniaProperty.Register<LyricsPresenter, IBrush?>(nameof(UnreachedBrush));

    public static readonly StyledProperty<ICommand?> SeekCommandProperty =
        AvaloniaProperty.Register<LyricsPresenter, ICommand?>(nameof(SeekCommand));

    public static readonly StyledProperty<bool> CanSeekProperty =
        AvaloniaProperty.Register<LyricsPresenter, bool>(nameof(CanSeek));

    public static readonly StyledProperty<string?> FollowLabelProperty =
        AvaloniaProperty.Register<LyricsPresenter, string?>(nameof(FollowLabel));

    public static readonly StyledProperty<string?> EmptyTextProperty =
        AvaloniaProperty.Register<LyricsPresenter, string?>(nameof(EmptyText));

    // Zero keeps the full timeline; one/two show only the current and upcoming desktop rows.
    public static readonly StyledProperty<int> VisibleLineCountProperty =
        AvaloniaProperty.Register<LyricsPresenter, int>(nameof(VisibleLineCount),
            coerce: (_, value) => Math.Clamp(value, 0, 2));

    public static readonly StyledProperty<double> SubTextOpacityProperty =
        AvaloniaProperty.Register<LyricsPresenter, double>(nameof(SubTextOpacity), 1,
            coerce: (_, value) => Math.Clamp(value, 0, 1));

    private readonly Border _bottomSpace = new();

    private readonly LyricText _empty = new()
    {
        TextWrapping = TextWrapping.Wrap, HorizontalAlignment = HorizontalAlignment.Stretch,
        VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(24)
    };

    private readonly Button _follow = new()
    {
        Classes = { "ghost" }, FontSize = 14, HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 0, 12), IsVisible = false
    };


    private readonly StackPanel _lines = new() { Name = "LyricsLines", Spacing = 32, Margin = new Thickness(12, 0) };
    private readonly Stopwatch _positionClock = new();
    private readonly List<RowControls> _rows = [];
    private readonly ScrollViewer _scroll;
    private readonly BlurTransitionHost _transition;
    private ImmutableBlurEffect _inactiveBlur = new(0);
    private int _focusedIndex = -1;
    private CoreLyrics? _displayedDocument;
    private readonly Stopwatch _scrollClock = new();
    private readonly Cursor _seekCursor = new(StandardCursorType.Hand);
    private readonly Border _topSpace = new();
    private readonly List<Visual> _visibilityAncestors = [];
    private Action<TimeSpan>? _animationFrameCallback;
    private int _animationFrameGeneration;
    private bool _animationFramePending;
    private TopLevel? _animationRoot;
    private bool _attached;
    private bool _centerPending;
    private ICommand? _observedSeekCommand;
    private double _scrollFrom;
    private double _scrollTo;
    private (int Index, int Start)[] _timedRows = [];

    public LyricsPresenter()
    {
        _scroll = new ScrollViewer
        {
            Name = "LyricsScrollViewer", Content = _lines,
            BringIntoViewOnFocusChange = false,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Hidden
        };
        // Fade only the viewport edges so the current line remains legible in both themes.
        _scroll.OpacityMask = new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
            EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative),
            GradientStops =
            [
                new GradientStop(Colors.Transparent, 0), new GradientStop(Colors.White, .10),
                new GradientStop(Colors.White, .88), new GradientStop(Colors.Transparent, 1)
            ]
        };
        _surface = new Grid { Children = { _scroll, _empty } };
        _transition = new BlurTransitionHost(_surface);
        Content = new Grid { Children = { _transition, _follow } };
        // Window activation restores focus to the last clicked lyric, which may be far
        // behind playback. Only explicit keyboard navigation should scroll to focus.
        _scroll.GotFocus += (_, e) =>
        {
            if (e.NavigationMethod is NavigationMethod.Tab or NavigationMethod.Directional &&
                e.Source is Control target && target != _scroll)
                target.BringIntoView();
        };
        _follow.Click += (_, _) => FollowCurrentLine();
        _scroll.AddHandler(PointerWheelChangedEvent, (_, _) => SuspendFollowing(), RoutingStrategies.Tunnel,
            handledEventsToo: true);
        _scroll.AddHandler(PointerPressedEvent, (_, _) => SuspendFollowing(), RoutingStrategies.Tunnel);
        _scroll.AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key is Key.Up or Key.Down or Key.PageUp or Key.PageDown or Key.Home or Key.End or Key.Space)
                SuspendFollowing();
        }, RoutingStrategies.Tunnel);
        _scroll.ScrollChanged += (_, e) =>
        {
            if (e.ViewportDelta != default || e.ExtentDelta != default) RequestCenter();
        };
        LayoutUpdated += (_, _) =>
        {
            UpdateSpacers();
            if (_centerPending && _rows.All(r => r.Panel.IsArrangeValid))
            {
                _centerPending = false;
                CenterCurrentLine(false, preserveScroll: true);
            }
        };
    }

    public CoreLyrics? Document
    {
        get => GetValue(DocumentProperty);
        set => SetValue(DocumentProperty, value);
    }

    public double PositionMilliseconds
    {
        get => GetValue(PositionMillisecondsProperty);
        set => SetValue(PositionMillisecondsProperty, value);
    }

    public LyricTiming Timing
    {
        get => GetValue(TimingProperty);
        set => SetValue(TimingProperty, value);
    }

    public double DurationMilliseconds
    {
        get => GetValue(DurationMillisecondsProperty);
        set => SetValue(DurationMillisecondsProperty, value);
    }

    public double PlaybackSpeed
    {
        get => GetValue(PlaybackSpeedProperty);
        set => SetValue(PlaybackSpeedProperty, value);
    }

    public bool IsPlaying
    {
        get => GetValue(IsPlayingProperty);
        set => SetValue(IsPlayingProperty, value);
    }

    public bool IsStopped
    {
        get => GetValue(IsStoppedProperty);
        set => SetValue(IsStoppedProperty, value);
    }

    public bool ShowRomanization
    {
        get => GetValue(ShowRomanizationProperty);
        set => SetValue(ShowRomanizationProperty, value);
    }

    public bool ShowTranslation
    {
        get => GetValue(ShowTranslationProperty);
        set => SetValue(ShowTranslationProperty, value);
    }

    public bool BoldLyrics
    {
        get => GetValue(BoldLyricsProperty);
        set => SetValue(BoldLyricsProperty, value);
    }

    public bool ReduceMotion
    {
        get => GetValue(ReduceMotionProperty);
        set => SetValue(ReduceMotionProperty, value);
    }

    /// <summary>Emphasize words longer than this multiple of the other timed words' mean duration.</summary>
    public double LongWordDurationMultiplier
    {
        get => GetValue(LongWordDurationMultiplierProperty);
        set => SetValue(LongWordDurationMultiplierProperty, value);
    }

    public TextAlignment TextAlignment
    {
        get => GetValue(TextAlignmentProperty);
        set => SetValue(TextAlignmentProperty, value);
    }

    public IBrush? ReachedBrush
    {
        get => GetValue(ReachedBrushProperty);
        set => SetValue(ReachedBrushProperty, value);
    }

    public IBrush? UnreachedBrush
    {
        get => GetValue(UnreachedBrushProperty);
        set => SetValue(UnreachedBrushProperty, value);
    }

    public ICommand? SeekCommand
    {
        get => GetValue(SeekCommandProperty);
        set => SetValue(SeekCommandProperty, value);
    }

    public bool CanSeek
    {
        get => GetValue(CanSeekProperty);
        set => SetValue(CanSeekProperty, value);
    }

    public string? FollowLabel
    {
        get => GetValue(FollowLabelProperty);
        set => SetValue(FollowLabelProperty, value);
    }

    public string? EmptyText
    {
        get => GetValue(EmptyTextProperty);
        set => SetValue(EmptyTextProperty, value);
    }

    public int VisibleLineCount
    {
        get => GetValue(VisibleLineCountProperty);
        set => SetValue(VisibleLineCountProperty, value);
    }

    public double SubTextOpacity
    {
        get => GetValue(SubTextOpacityProperty);
        set => SetValue(SubTextOpacityProperty, value);
    }

    private bool IsCompact => VisibleLineCount > 0;
    private bool UsesVerticalLayout => IsCompact && IsVertical;
    public int CurrentIndex { get; private set; } = -1;

    public bool IsFollowing { get; private set; } = true;

    public double CompactContentHeight => CurrentIndex < 0
        ? _empty.DesiredSize.Height
        : _rows.Where(row => row.Panel.IsVisible).Sum(row => row.Panel.DesiredSize.Height) +
          Math.Max(0, Math.Min(VisibleLineCount, _rows.Count - CurrentIndex) - 1) * _lines.Spacing;

    public double CompactContentWidth => CurrentIndex < 0 ? _empty.DesiredSize.Width
        : _rows.Where(row => row.Panel.IsVisible).Sum(row => row.Panel.DesiredSize.Width) +
          Math.Max(0, Math.Min(VisibleLineCount, _rows.Count - CurrentIndex) - 1) * _lines.Spacing;

    private bool AnimatesLyrics => !ReduceMotion && (_stage?.IsVisible != true || Animation is { IsStatic: false });

    private bool NeedsAnimationFrame => _attached && IsEffectivelyVisible &&
                                        _animationRoot is not Window { WindowState: WindowState.Minimized } &&
                                        ((IsPlaying && !IsStopped && (_timedRows.Length > 0 || IsCompact) &&
                                          (AnimatesLyrics || IsCompact))
                                         || (!ReduceMotion && _scrollClock.IsRunning));

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        // UserControl initialization also changes properties before our child controls exist.
        if (_scroll is null) return;
        OnStagePropertyChanged(change.Property);
        if (change.Property == DocumentProperty)
        {
            _transition.Change(ApplyContent);
        }
        if (change.Property == VisibleLineCountProperty || change.Property == IsVerticalProperty)
        {
            _transition.Complete();
            _scroll.OpacityMask = IsCompact
                ? null
                : new LinearGradientBrush
                {
                    StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
                    EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative),
                    GradientStops =
                    [
                        new GradientStop(Colors.Transparent, 0), new GradientStop(Colors.White, .10),
                        new GradientStop(Colors.White, .88), new GradientStop(Colors.Transparent, 1)
                    ]
                };
            _scroll.VerticalScrollBarVisibility = IsCompact ? ScrollBarVisibility.Disabled : ScrollBarVisibility.Hidden;
            _scroll.VerticalAlignment = IsCompact && !UsesVerticalLayout ? VerticalAlignment.Center : VerticalAlignment.Stretch;
            _scroll.HorizontalAlignment = UsesVerticalLayout ? HorizontalAlignment.Center : HorizontalAlignment.Stretch;
            _lines.Orientation = UsesVerticalLayout ? Orientation.Horizontal : Orientation.Vertical;
            _lines.Spacing = IsCompact ? 10 : 32;
            _lines.Margin = UsesVerticalLayout ? new Thickness(0, 4) : new Thickness(IsCompact ? 4 : 12, 0);
            _empty.Margin = IsCompact ? default : new Thickness(24);
            _empty.TextWrapping = IsCompact ? TextWrapping.NoWrap : TextWrapping.Wrap;
            _empty.TextTrimming = IsCompact ? TextTrimming.CharacterEllipsis : TextTrimming.None;
            _empty.IsVertical = UsesVerticalLayout;
            RebuildRows();
        }

        if (change.Property == TimingProperty)
        {
            // A manual correction can land partway through the next line. Keep the audio clock running.
            _transition.Complete();
            UpdatePosition(LivePosition, false);
            RequestAnimationFrame();
        }
        if (change.Property == DurationMillisecondsProperty) UpdatePosition(LivePosition, false);
        if (change.Property == PositionMillisecondsProperty || change.Property == IsPlayingProperty ||
            change.Property == IsStoppedProperty)
        {
            var expected =
                (double)(change.Property == PositionMillisecondsProperty ? change.OldValue! : PositionMilliseconds) +
                _positionClock.Elapsed.TotalMilliseconds * PlaybackSpeed;
            var seeking = change.Property == PositionMillisecondsProperty &&
                          Math.Abs(PositionMilliseconds - expected) > 1500;
            _positionClock.Restart();
            if (seeking)
            {
                IsFollowing = true;
                _follow.IsVisible = false;
            }

            UpdatePosition(LivePosition, !seeking);
            if (seeking) CenterCurrentLine(false);
            RequestAnimationFrame();
        }

        if (change.Property == FontSizeProperty || change.Property == ForegroundProperty ||
            change.Property == LyricFontFamiliesProperty || change.Property == FontFamilyProperty ||
            change.Property == ReachedBrushProperty || change.Property == UnreachedBrushProperty ||
            change.Property == TextAlignmentProperty || change.Property == ShowRomanizationProperty ||
            change.Property == ShowTranslationProperty || change.Property == SubTextOpacityProperty ||
            change.Property == BoldLyricsProperty || change.Property == ReduceMotionProperty ||
            change.Property == LongWordDurationMultiplierProperty)
        {
            _transition.ReduceMotion = ReduceMotion;
            if (change.Property == ReduceMotionProperty) _lastVoicePosition = double.PositiveInfinity;
            UpdateAppearance();
            if (_stage is { IsVisible: true } || _voices.Count > 0)
            {
                UpdatePosition(LivePosition, false);
                _stage?.InvalidateVisual();
            }
            RequestCenter();
            if (ReduceMotion)
            {
                _scrollClock.Reset();
                CenterCurrentLine(false);
            }

            RequestAnimationFrame();
        }

        if (change.Property == FollowLabelProperty)
        {
            _follow.Content = FollowLabel;
            AutomationProperties.SetName(_follow, FollowLabel);
        }

        if (change.Property == EmptyTextProperty)
        {
            if (_empty.IsVisible) _transition.Change(ApplyContent);
            else _empty.Text = EmptyText;
        }
        if (change.Property == SeekCommandProperty) ObserveSeekCommand();
        if (change.Property == CanSeekProperty || change.Property == SeekCommandProperty) UpdateSeekTargets();
        if (change.Property == IsVisibleProperty) RequestAnimationFrame();
    }

    private double LivePosition => Timing.ToLyricsMilliseconds(PositionMilliseconds +
        (IsPlaying && !IsStopped ? _positionClock.Elapsed.TotalMilliseconds * PlaybackSpeed : 0));

    private void ApplyContent()
    {
        _empty.Text = EmptyText;
        if (!ReferenceEquals(_displayedDocument, Document)) RebuildRows();
        else UpdatePosition(LivePosition, false);
    }

    private void RebuildRows()
    {
        _focusedIndex = -1;
        _displayedDocument = Document;
        _scrollClock.Reset();
        UpdateStageVisibility(-1);
        _rows.Clear();
        _lines.Children.Clear();
        CurrentIndex = -1;
        IsFollowing = true;
        _follow.IsVisible = false;
        var document = Document is { } lyrics ? LyricsDocument.Create(lyrics) : [];
        // An empty timestamp ends the sweep, but only the next lyric replaces the current line.
        static bool IsEndCue(LyricDocumentRow row) =>
            row.Main.EffectiveStartTimeMs is not null && row.Main.BackgroundLine is null &&
            string.IsNullOrWhiteSpace(row.Main.BackgroundText) &&
            string.IsNullOrWhiteSpace(row.Main.Text) &&
            row.Main.Words?.Any(w => !string.IsNullOrWhiteSpace(w.Text)) != true &&
            row.Romanization.Count == 0 && row.Translation.Count == 0;

        // Zero-height spacers would still add StackPanel spacing above and below desktop lyrics.
        if (!IsCompact) _lines.Children.Add(_topSpace);
        foreach (var (row, index) in document.Select((row, index) => (row, index)))
        {
            if (IsEndCue(row)) continue;
            var panel = new StackPanel
            {
                HorizontalAlignment = HorizontalAlignment.Stretch, Background = Brushes.Transparent,
                Orientation = UsesVerticalLayout ? Orientation.Horizontal : Orientation.Vertical
            };
            var next = index + 1;
            var end = row.Main.EffectiveEndTimeMs ?? document.ElementAtOrDefault(next)?.Main.EffectiveStartTimeMs;
            while (next < document.Count && IsEndCue(document[next])) next++;
            var nextStart = document.ElementAtOrDefault(next)?.Main.EffectiveStartTimeMs;
            var main = new LyricText
            {
                Text = row.Main.Text, Words = row.Main.Words, LineStartTimeMs = row.Main.EffectiveStartTimeMs,
                LineEndTimeMs = end,
                RomanizedIntervals = row.Romanization.SelectMany(line => line.Words ?? [])
                    .Where(w => !string.IsNullOrWhiteSpace(w.Text))
                    .Select(w => (w.StartTimeMs, w.EndTimeMs)).ToHashSet()
            };
            var romanization = new LyricText { EnableWordAnimation = false };
            var translation = new LyricText();
            foreach (var text in new[] { main, romanization, translation })
            {
                text.TextWrapping = IsCompact ? TextWrapping.NoWrap : TextWrapping.Wrap;
                text.TextTrimming = TextTrimming.None;
                text.IsVertical = UsesVerticalLayout;
            }

            var first = UsesVerticalLayout ? translation : romanization;
            Control Wrap(TextBlock text)
            {
                Control line = IsCompact ? new LyricLineViewport { Child = text, IsVertical = UsesVerticalLayout } : text;
                // Let each auxiliary line own its gap, so a backing vocal expands from zero.
                if (text != main)
                {
                    const double gap = 5;
                    line.Margin = UsesVerticalLayout
                        ? new Thickness(text == first ? 0 : gap, 0, text == first ? gap : 0, 0)
                        : new Thickness(0, text == first ? 0 : gap, 0, text == first ? gap : 0);
                }
                return line;
            }

            panel.Children.Add(Wrap(first));
            panel.Children.Add(Wrap(main));
            panel.Children.Add(Wrap(UsesVerticalLayout ? romanization : translation));
            var background = AddBackground(row.Main, panel, Wrap);
            double? preview = main.LineStartTimeMs;
            if (IsCompact && preview is { } start && _rows.Count > 0 && _rows[^1].Main.LineStartTimeMs is { } previous)
                preview = LyricLineTransition.PreviewStart(previous, _rows[^1].VocalEndTimeMs, start);
            var controls = new RowControls(row, panel, main, romanization, translation, background)
                { NextStartTimeMs = nextStart, PreviewStartMs = preview };
            AttachSeek(panel, main.LineStartTimeMs);
            if (background is not null) AttachSeek(background.Text, background.Text.LineStartTimeMs);
            AutomationProperties.SetName(panel, row.Main.Text);
            _rows.Add(controls);
            // Physical column order is right-to-left; text shaping keeps its own script direction.
            if (UsesVerticalLayout) _lines.Children.Insert(0, panel);
            else _lines.Children.Add(panel);
            UpdateAuxiliary(controls, row.Main.EffectiveStartTimeMs ?? 0);
        }

        if (!IsCompact) _lines.Children.Add(_bottomSpace);
        BuildVocalTimeline();
        _timedRows = _rows.Select((r, i) => (Index: i, Start: r.Source.Main.EffectiveStartTimeMs))
            .Where(r => r.Start is not null).Select(r => (r.Index, r.Start!.Value)).ToArray();
        _empty.IsVisible = _rows.Count == 0;
        _scroll.IsVisible = _rows.Count > 0;
        _scroll.Offset = default;
        UpdateAppearance();
        UpdateSeekTargets();
        UpdateSpacers();
        UpdatePosition(LivePosition, false);
        RequestCenter();
        RequestAnimationFrame();
    }

    private void UpdateAppearance()
    {
        _inactiveBlur = new ImmutableBlurEffect(Math.Clamp(FontSize * .11, 1.5, 4.5));
        var lyricFont = ResolveLyricFont();
        _empty.FontFamily = lyricFont;
        _empty.FontSize = FontSize * .8;
        _empty.Foreground = Foreground;
        _empty.TextAlignment = TextAlignment;
        for (var index = 0; index < _rows.Count; index++)
        {
            var row = _rows[index];
            row.Main.FontFamily = row.Romanization.FontFamily = row.Translation.FontFamily = lyricFont;
            row.Main.FontSize = FontSize;
            row.Romanization.FontSize = FontSize * .72;
            row.Translation.FontSize = FontSize * .78;
            row.Translation.Opacity = SubTextOpacity;
            row.Main.FontWeight = row.Romanization.FontWeight =
                row.Translation.FontWeight = BoldLyrics ? FontWeight.Bold : FontWeight.Normal;
            row.Main.TextAlignment = row.Romanization.TextAlignment = row.Translation.TextAlignment =
                VocalAlignment(row.Source.Main.Alignment, TextAlignment);
            if (row.Background is { } background) StyleBackground(background, row.Main);
            row.Main.Foreground = row.Romanization.Foreground = UnreachedBrush ?? Foreground;
            row.Translation.Foreground = Foreground;
            row.Main.ReachedBrush = row.Romanization.ReachedBrush = ReachedBrush;
            row.Main.ReduceMotion = row.Romanization.ReduceMotion = ReduceMotion;
            row.Main.LongWordDurationMultiplier = LongWordDurationMultiplier;
            // Desktop lyrics fade as a single block, including the preview and auxiliary text.
            row.Panel.Transitions = ReduceMotion || IsCompact ? null : new Transitions
            {
                new DoubleTransition { Property = OpacityProperty, Duration = TimeSpan.FromMilliseconds(240) },
                new EffectTransition
                {
                    Property = EffectProperty, Duration = TimeSpan.FromMilliseconds(300), Easing = new CubicEaseOut()
                }
            };
            if (!IsCompact) row.Panel.Effect = _focusedIndex >= 0 && index != _focusedIndex ? _inactiveBlur : null;
            UpdateVisibility(row);
            row.Panel.Opacity = _timedRows.Length == 0 || index == CurrentIndex ? 1 : .62;
        }

        UpdateCompactRows();
        UpdateDesktopFade(LivePosition);
    }

    private FontFamily ResolveLyricFont()
    {
        if (string.IsNullOrWhiteSpace(LyricFontFamilies)) return FontFamily;
        try
        {
            return new FontFamily(LyricFontFamilies);
        }
        catch (ArgumentException)
        {
            // A partially typed family list must not interrupt playback or crash a settings flyout.
            return FontFamily;
        }
    }

    private void UpdatePosition(double position, bool animate)
    {
        // The outgoing document stays intact until blur-out completes. The replacement then uses
        // the current playback clock, not the position at which the transition was requested.
        if (!ReferenceEquals(_displayedDocument, Document)) return;
        var low = 0;
        var high = _timedRows.Length - 1;
        var selected = -1;
        while (low <= high)
        {
            var middle = (low + high) / 2;
            if (_timedRows[middle].Start <= position)
            {
                selected = middle;
                low = middle + 1;
            }
            else
            {
                high = middle - 1;
            }
        }

        var index = IsStopped ? -1
            : _timedRows.Length > 0 ? _timedRows[Math.Max(0, selected)].Index
            : IsCompact && _rows.Count > 0 ? 0 : -1;
        // Keep the audio selection separate from the row shown during an instrumental gap.
        var singing = selected >= 0 && index >= 0;
        if (IsCompact && singing && selected + 1 < _timedRows.Length)
        {
            var next = _timedRows[selected + 1].Index;
            if (position >= _rows[next].PreviewStartMs)
            {
                index = next;
                singing = false;
            }
        }

        SetFocus(IsFollowing && singing ? index : -1);
        if (index != CurrentIndex)
        {
            if (CurrentIndex >= 0)
            {
                var previous = _rows[CurrentIndex];
                previous.Main.IsHighlighted = previous.Romanization.IsHighlighted = false;
                foreach (var viewport in previous.Panel.Children.OfType<LyricLineViewport>()) viewport.IsActive = false;
                previous.Panel.Opacity = .62;
            }

            CurrentIndex = index;
            if (index >= 0)
            {
                _rows[index].Panel.Opacity = 1;
                CenterCurrentLine(animate);
            }

            UpdateCompactRows();
        }

        if (IsCompact) UpdateDesktopFade(position);
        else UpdateStageVisibility(index);
        UpdateVocals(position, index >= 0 && _stage?.IsVisible != true);
        if (index < 0) return;
        var row = _rows[index];
        row.Main.PositionMilliseconds = row.Romanization.PositionMilliseconds = position;
        // End time finishes the sweep. Keep its final colour and viewport offset until the
        // next lead takes focus, or until the desktop block has faded out completely.
        row.Main.IsHighlighted = singing && _stage?.IsVisible != true;
        UpdateAuxiliary(row, position);
        UpdateLinePosition(row.Main, row.Source.Main, row, position);
        if (_stage is { IsVisible: true })
            _stage.Present(index, row.Main, position,
                row.Romanization.IsVisible ? row.Romanization.Text : null,
                row.Translation.IsVisible ? row.Translation.Text : null);
    }

    private void UpdateDesktopFade(double position)
    {
        var opacity = 1d;
        if (IsCompact && !ReduceMotion && CurrentIndex >= 0 &&
            _rows[CurrentIndex].Main.LineStartTimeMs is { } start)
        {
            var row = _rows[CurrentIndex];
            var boundary = row.NextStartTimeMs ?? (DurationMilliseconds > 0
                ? Timing.ToLyricsMilliseconds(DurationMilliseconds) : double.PositiveInfinity);
            opacity = LyricLineTransition.Opacity(position, start, row.VocalEndTimeMs, boundary, row.PreviewStartMs);
        }

        // Fade the complete block without changing the desktop window's measured size.
        _scroll.Opacity = opacity;
        _scroll.Effect = opacity is > 0 and < 1
            ? new ImmutableBlurEffect(Math.Clamp(FontSize * .30, 5, 14) * (1 - opacity))
            : null;
    }

    private void UpdateCompactRows()
    {
        if (!IsCompact) return;
        _scrollClock.Reset();
        _scroll.Offset = default;
        _follow.IsVisible = false;
        _empty.IsVisible = CurrentIndex < 0;
        _scroll.IsVisible = CurrentIndex >= 0;
        for (var i = 0; i < _rows.Count; i++)
        {
            var row = _rows[i];
            row.Panel.IsVisible = CurrentIndex >= 0 && i >= CurrentIndex && i < CurrentIndex + VisibleLineCount;
            if (row.Panel.IsVisible && i != CurrentIndex)
            {
                row.Main.IsHighlighted = row.Romanization.IsHighlighted = false;
                // Keep next-row auxiliary text aligned with that row, even before its first timestamp.
                UpdateAuxiliary(row, row.Source.Main.EffectiveStartTimeMs ?? 0);
                UpdateLinePosition(row.Main, row.Source.Main, row, 0);
            }
        }
    }

    private void UpdateAuxiliary(RowControls row, double position)
    {
        var romanization = LyricDocumentRow.SelectAuxiliary(row.Source.Romanization, position);
        if (!ReferenceEquals(romanization, row.CurrentRomanization))
        {
            row.CurrentRomanization = romanization;
            row.Romanization.Words = romanization?.Words;
            row.Romanization.Text = romanization?.IsWordSynchronized == true
                ? string.Concat(romanization.Words!.Select(w => w.Text))
                : romanization?.Text;
            row.Romanization.LineStartTimeMs = romanization?.EffectiveStartTimeMs;
        }

        row.Romanization.IsHighlighted = row.Main.IsHighlighted && romanization?.EffectiveStartTimeMs is { } start &&
                                         start <= position;
        var translation = LyricDocumentRow.SelectAuxiliary(row.Source.Translation, position);
        row.Translation.Text = translation?.Text;
        UpdateLinePosition(row.Romanization, romanization, row, position);
        UpdateLinePosition(row.Translation, translation, row, position);
        UpdateVisibility(row);
    }

    private void UpdateLinePosition(TextBlock text, LyricsLine? source, RowControls row, double position)
    {
        if (text.Parent is not LyricLineViewport viewport) return;
        var start = source?.EffectiveStartTimeMs ?? row.Source.Main.EffectiveStartTimeMs ?? 0;
        var end = source?.EffectiveEndTimeMs ??
                  row.Main.LineEndTimeMs ?? row.NextStartTimeMs ?? DurationMilliseconds;
        if (end <= start)
            end = row.NextStartTimeMs is { } next && next > start ? next
                : DurationMilliseconds > start ? DurationMilliseconds
                : start + Math.Max(5000, (text.Text?.Length ?? 0) * 200);
        viewport.StartTimeMilliseconds = start;
        viewport.EndTimeMilliseconds = end;
        viewport.Words = source?.Words;
        viewport.PositionMilliseconds = position;
        viewport.IsActive = !IsStopped && (row.Background is { } background &&
            (text == background.Text || text == background.Translation) ? background.Text.IsHighlighted : row.Main.IsHighlighted);
    }

    private void UpdateVisibility(RowControls row)
    {
        row.Romanization.IsVisible = ShowRomanization && !string.IsNullOrWhiteSpace(row.Romanization.Text);
        row.Translation.IsVisible = ShowTranslation && !string.IsNullOrWhiteSpace(row.Translation.Text);
        if (row.Romanization.Parent is LyricLineViewport romanization)
            romanization.IsVisible = row.Romanization.IsVisible;
        if (row.Translation.Parent is LyricLineViewport translation) translation.IsVisible = row.Translation.IsVisible;
    }

    private void UpdateSpacers()
    {
        var space = !IsCompact && _timedRows.Length > 0 ? Math.Max(0, _scroll.Viewport.Height * .45 - 32) : 0;
        if (Math.Abs(_topSpace.Height - space) < .5) return;
        _topSpace.Height = _bottomSpace.Height = space;
    }

    private void RequestCenter()
    {
        if (!IsCompact && IsFollowing && _timedRows.Length > 0) _centerPending = true;
    }

    private void CenterCurrentLine(bool animate, bool preserveScroll = false)
    {
        if (IsCompact || !IsFollowing || CurrentIndex < 0 || _scroll.Viewport.Height <= 0) return;
        if (_stage is { IsVisible: true }) animate = false;
        var row = _rows[CurrentIndex].Panel;
        if (!row.IsArrangeValid)
        {
            RequestCenter();
            return;
        }

        var target = Math.Clamp(row.Bounds.Y + row.Bounds.Height / 2 - _scroll.Viewport.Height * .45, 0,
            Math.Max(0, _scroll.Extent.Height - _scroll.Viewport.Height));
        // A backing vocal can change the stack's height while a line change is in flight.
        if (preserveScroll && _scrollClock.IsRunning)
        {
            _scrollTo = target;
            return;
        }
        if (!animate || ReduceMotion || !_attached)
        {
            _scrollClock.Reset();
            _scroll.Offset = new Vector(0, target);
            return;
        }

        if (Math.Abs(target - _scroll.Offset.Y) < 1) return;
        _scrollFrom = _scroll.Offset.Y;
        _scrollTo = target;
        _scrollClock.Restart();
        RequestAnimationFrame();
    }

    private void SetFocus(int index)
    {
        if (IsCompact || index == _focusedIndex) return;
        var previous = _focusedIndex;
        _focusedIndex = index;
        if (previous >= 0 && index >= 0)
        {
            _rows[previous].Panel.Effect = _inactiveBlur;
            _rows[index].Panel.Effect = null;
            return;
        }

        // Entering or leaving browsing mode changes every row. Only animate the viewport
        // and its immediate neighbours, even in a document with hundreds of lines.
        var top = _scroll.Offset.Y - _scroll.Viewport.Height * .25;
        var bottom = _scroll.Offset.Y + _scroll.Viewport.Height * 1.25;
        for (var i = 0; i < _rows.Count; i++)
        {
            var panel = _rows[i].Panel;
            var transitions = panel.Transitions;
            var animate = panel.IsArrangeValid && panel.Bounds.Bottom > top && panel.Bounds.Y < bottom;
            if (!animate) panel.Transitions = null;
            panel.Effect = index >= 0 && index != i ? _inactiveBlur : null;
            if (!animate) panel.Transitions = transitions;
        }
    }

    private void SuspendFollowing()
    {
        if (IsCompact || _timedRows.Length == 0 || IsStopped) return;
        IsFollowing = false;
        SetFocus(-1);
        _centerPending = false;
        _scrollClock.Reset();
        _follow.IsVisible = true;
        UpdateStageVisibility(CurrentIndex);
    }

    public void FollowCurrentLine()
    {
        IsFollowing = true;
        _follow.IsVisible = false;
        UpdatePosition(LivePosition, true);
        CenterCurrentLine(true);
    }

    private void AttachSeek(Control target, int? start)
    {
        target.Tapped += async (_, e) =>
        {
            if (!CanSeekToTime(start, out var position)) return;
            e.Handled = true;
            await SeekToLineAsync(position);
        };
        target.KeyDown += async (_, e) =>
        {
            if (e.Key is not (Key.Enter or Key.Space) || !CanSeekToTime(start, out var position)) return;
            e.Handled = true;
            await SeekToLineAsync(position);
        };
    }

    private bool CanSeekToRow(RowControls row, out double position) =>
        CanSeekToTime(row.Source.Main.EffectiveStartTimeMs, out position);

    private bool CanSeekToTime(int? start, out double position)
    {
        position = Math.Max(0, start ?? 0);
        return !IsCompact && CanSeek && start is not null && SeekCommand?.CanExecute(position) == true;
    }

    private void UpdateSeekTargets()
    {
        foreach (var row in _rows)
        {
            var enabled = CanSeekToRow(row, out _);
            row.Panel.Cursor = enabled ? _seekCursor : Cursor.Default;
            row.Panel.Focusable = enabled;
            if (row.Background is { } background)
            {
                background.Text.Focusable = CanSeekToTime(background.Text.LineStartTimeMs, out _);
                background.Text.Cursor = background.Text.Focusable ? _seekCursor : Cursor.Default;
            }
        }
    }

    private async Task SeekToLineAsync(double position)
    {
        if (SeekCommand is IAsyncRelayCommand asynchronous) await asynchronous.ExecuteAsync(position);
        else SeekCommand?.Execute(position);
        FollowCurrentLine();
    }

    private void ObserveSeekCommand()
    {
        var command = _attached ? SeekCommand : null;
        if (ReferenceEquals(command, _observedSeekCommand)) return;
        if (_observedSeekCommand is not null) _observedSeekCommand.CanExecuteChanged -= OnSeekCanExecuteChanged;
        _observedSeekCommand = command;
        if (command is not null) command.CanExecuteChanged += OnSeekCanExecuteChanged;
    }

    private void OnSeekCanExecuteChanged(object? sender, EventArgs e)
    {
        UpdateSeekTargets();
    }

    private void OnAnimationFrame(int generation)
    {
        // A queued callback can arrive after this control moves to another window.
        if (generation != _animationFrameGeneration) return;
        _animationFramePending = false;
        if (!NeedsAnimationFrame) return;
        if (IsPlaying && !IsStopped)
            UpdatePosition(LivePosition, true);
        if (_scrollClock.IsRunning)
        {
            var progress = Math.Clamp(_scrollClock.Elapsed.TotalMilliseconds / 480, 0, 1);
            var eased = 1 - Math.Pow(1 - progress, 3);
            _scroll.Offset = new Vector(0, _scrollFrom + (_scrollTo - _scrollFrom) * eased);
            if (progress >= 1) _scrollClock.Reset();
        }

        RequestAnimationFrame();
    }

    private void RequestAnimationFrame()
    {
        if (_animationFramePending || !NeedsAnimationFrame || _animationRoot is null ||
            _animationFrameCallback is null) return;
        // Share Avalonia's frame cadence, including high-refresh displays, without queuing duplicate callbacks.
        _animationFramePending = true;
        _animationRoot.RequestAnimationFrame(_animationFrameCallback);
    }

    private void OnAncestorPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs change)
    {
        if (change.Property == IsVisibleProperty || change.Property == Window.WindowStateProperty)
        {
            UpdateSpectrum();
            RequestAnimationFrame();
        }
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _attached = true;
        ObserveThemeBrush();
        _animationRoot = TopLevel.GetTopLevel(this);
        var generation = ++_animationFrameGeneration;
        _animationFrameCallback = _ => OnAnimationFrame(generation);
        foreach (var ancestor in this.GetVisualAncestors())
        {
            _visibilityAncestors.Add(ancestor);
            ancestor.PropertyChanged += OnAncestorPropertyChanged;
        }

        ObserveSeekCommand();
        UpdateSeekTargets();
        _positionClock.Restart();
        UpdatePosition(LivePosition, false);
        RequestCenter();
        RequestAnimationFrame();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _attached = false;
        ObserveThemeBrush();
        ++_animationFrameGeneration;
        _animationFramePending = false;
        _animationFrameCallback = null;
        _animationRoot = null;
        foreach (var ancestor in _visibilityAncestors) ancestor.PropertyChanged -= OnAncestorPropertyChanged;
        _visibilityAncestors.Clear();
        ObserveSeekCommand();
        _positionClock.Reset();
        _scrollClock.Reset();
        UpdateStageVisibility(-1);
        base.OnDetachedFromVisualTree(e);
    }

    private sealed record RowControls(
        LyricDocumentRow Source,
        StackPanel Panel,
        LyricText Main,
        LyricText Romanization,
        TextBlock Translation,
        BackgroundControls? Background)
    {
        public int? VocalEndTimeMs => Background?.Text.LineEndTimeMs is { } end &&
            (Main.LineEndTimeMs is null || end > Main.LineEndTimeMs) ? end : Main.LineEndTimeMs;
        public LyricsLine? CurrentRomanization { get; set; }
        public int? NextStartTimeMs { get; init; }
        public double? PreviewStartMs { get; init; }
    }
}
