using Avalonia.Media;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.Input;
using LemonNeo.Application.Lyrics;
using LemonNeo.Application.Playback;
using LemonNeo.Core.Lyrics;
using LemonNeo.Core.Playback;
using LemonNeo.Desktop.Abstractions.Lyrics;
using LemonNeo.Desktop.Config;
using LemonNeo.Desktop.Services;
using LemonNeo.Desktop.ViewModels.Playback;
using LemonNeo.Desktop.ViewModels.Shared;
using CoreLyrics = LemonNeo.Core.Lyrics.Lyrics;

namespace LemonNeo.Desktop.ViewModels.Lyrics;

public sealed class LyricsViewModel : PageViewModel
{
    private readonly IDisposable _appearanceSubscription;
    private readonly IDisposable _effectsSubscription;
    private readonly IDisposable _desktopSubscription;
    private readonly CancellationTokenSource _lifetime = new();
    private readonly IDisposable _lyricsSubscription;
    private readonly PlaybackLyricsService _lyrics;
    private IReadOnlyList<LyricsLine> _lyricLines = [];
    private bool _desktopWindowOpen;
    private long? _notifiedLyricsFailure;
    private string _lyricsStatusKey = "NoLyrics";
    private PlaybackSessionSnapshot _snapshot;

    public LyricsViewModel(DesktopContext context, PlaybackViewModel playback) : base(context, DesktopRoutes.Lyrics)
    {
        Playback = playback;
        _lyrics = _host.Get<PlaybackLyricsService>();
        _snapshot = playback.Snapshot;
        SelectAnimationCommand = new RelayCommand<LyricEffectOption>(option =>
        {
            if (option is not null && !Animations.Contains(option)) return;
            ApplyLyricsPreferences(p => p with
            {
                AnimationPlugin = option?.PluginId, AnimationStyle = option?.Effect.Id ?? 0
            });
        });
        _effectsSubscription = Context.Settings.Subscribe<VisualEffectsPreferences>(_ =>
            OnPropertyChanged(nameof(MeshEnabled)));
        AlignLeftCommand = new RelayCommand(() => SetAlignment(LyricAlignment.Left));
        AlignCenterCommand = new RelayCommand(() => SetAlignment(LyricAlignment.Center));
        SingleDesktopLineCommand = new RelayCommand(() => DesktopLyricLineCount = 1);
        TwoDesktopLinesCommand = new RelayCommand(() => DesktopLyricLineCount = 2);
        HorizontalDesktopLyricsCommand = new RelayCommand(() => SetDesktopDisplayMode(LyricDisplayMode.Horizontal));
        VerticalDesktopLyricsCommand = new RelayCommand(() => SetDesktopDisplayMode(LyricDisplayMode.Vertical));
        Timing = new LyricsTimingViewModel(RefreshAdjustedPosition);
        SeekLyricCommand = new AsyncRelayCommand<double>(position => Playback.SeekAsync(Timing.ToPlaybackSeconds(position)),
            position => position >= 0 && Playback.CanSeek);
        _lyricsSubscription = Context.Settings.Subscribe<LyricsPreferences>(_ => RefreshLyricsPreferenceProperties());
        _desktopSubscription =
            Context.Settings.Subscribe<DesktopLyricsPreferences>(_ => RefreshDesktopPreferenceProperties());
        _appearanceSubscription =
            Context.Settings.Subscribe<AppearancePreferences>(_ => OnPropertyChanged(nameof(ReduceMotion)));
        Playback.MetadataChanged += OnPlaybackChanged;
        Playback.StateChanged += OnPlaybackChanged;
        Playback.TimelineChanged += OnPlaybackTimeline;
        _lyrics.Changed += OnLyricsChanged;
        UpdateDocument();
        UpdateLyricsPosition();
    }

    private LyricsPreferences _lyricsPreferences => Context.Settings.Get<LyricsPreferences>();
    private DesktopLyricsPreferences _desktopPreferences => Context.Settings.Get<DesktopLyricsPreferences>();
    public PlaybackViewModel Playback { get; }
    public LyricsTimingViewModel Timing { get; }
    public DesktopNotificationService DesktopNotifications { get; } = new();
    public CoreLyrics? Document { get; private set; }
    internal LyricsService LyricsSearch => _host.Get<LyricsService>();
    internal LyricsLookupResult? CurrentLyrics
    {
        get
        {
            var current = _lyrics.Snapshot;
            return current.RequestId == Playback.Snapshot.RequestId ? current.Result : null;
        }
    }

    internal Task SelectLyricsAsync(long requestId, LyricsLookupResult? selection) =>
        RunOperationAsync(async token =>
        {
            if (await _lyrics.SetSelectionAsync(requestId, selection, token) && Playback.Snapshot.RequestId == requestId)
            {
                Timing.ResetCommand.Execute(null);
                Context.RefreshLibrary();
            }
        }, showBusy: false);

    public double PlaybackSpeed => _snapshot.PlaybackSpeed;
    public double PlaybackPositionMilliseconds => _snapshot.Timeline.Position.TotalMilliseconds;
    public double DurationMilliseconds => _snapshot.Timeline.Duration is { } duration
        ? Timing.ToLyricsMilliseconds(duration) : 0;
    public bool IsStopped => _snapshot.State is not (PlaybackState.Playing or PlaybackState.Paused);
    public bool ReduceMotion => Context.Appearance.Current.ReduceMotion;
    public bool MeshEnabled => Context.Settings.Get<VisualEffectsPreferences>().AppleMusicMeshEnabled;
    internal IReadOnlyList<LyricEffectOption> Animations { get; private set; } = [];
    internal RelayCommand<LyricEffectOption> SelectAnimationCommand { get; }
    public bool HasAnimations => Animations.Count > 0;
    internal string ClassicName => _text[LanguageManager.Keys.LyricStyleClassic];
    public string AnimationName => Animation?.Name ?? ClassicName;
    public LyricEffect? Animation
    {
        get
        {
            var preferences = _lyricsPreferences;
            if (preferences.AnimationStyle == 0) return null;
            // Older selections only had a numeric ID. Missing packages must not overwrite the saved choice.
            return Animations.FirstOrDefault(option => option.Effect.Id == preferences.AnimationStyle &&
                (preferences.AnimationPlugin is null || option.PluginId == preferences.AnimationPlugin))?.Effect;
        }
    }

    private void RefreshAnimations()
    {
        Animations = _host.GetLyricEffects(_text.Culture);
        OnPropertyChanged(nameof(HasAnimations));
        OnPropertyChanged(nameof(Animation));
        OnPropertyChanged(nameof(AnimationName));
    }

    internal void OnAnimationFailed()
    {
        SelectAnimationCommand.Execute(null);
        Notify(NotificationLevel.Error, LanguageManager.Keys.LyricAnimationUnavailable);
    }

    public RelayCommand AlignLeftCommand { get; }
    public RelayCommand AlignCenterCommand { get; }
    public RelayCommand SingleDesktopLineCommand { get; }
    public RelayCommand TwoDesktopLinesCommand { get; }
    public RelayCommand HorizontalDesktopLyricsCommand { get; }
    public RelayCommand VerticalDesktopLyricsCommand { get; }
    public bool IsVerticalDesktopLyrics => _desktopPreferences.DisplayMode == LyricDisplayMode.Vertical;
    public bool IsHorizontalDesktopLyrics => !IsVerticalDesktopLyrics;

    public string LyricFontFamilies
    {
        get => _lyricsPreferences.LyricFontFamilies;
        set
        {
            if (value != LyricFontFamilies) ApplyLyricsPreferences(p => p with { LyricFontFamilies = value ?? "" });
        }
    }

    public string DesktopLyricFontFamilies
    {
        get => _desktopPreferences.LyricFontFamilies;
        set
        {
            if (value != DesktopLyricFontFamilies) ApplyDesktopPreferences(p => p with { LyricFontFamilies = value ?? "" });
        }
    }
    public bool IsSingleDesktopLine => DesktopLyricLineCount == 1;
    public bool IsTwoDesktopLines => DesktopLyricLineCount == 2;

    public int DesktopLyricLineCount
    {
        get => _desktopPreferences.LineCount;
        set
        {
            var count = Math.Clamp(value, 1, 2);
            if (count == DesktopLyricLineCount) return;
            ApplyDesktopPreferences(p => p with { LineCount = count });
        }
    }

    public AsyncRelayCommand<double> SeekLyricCommand { get; }
    public double DesktopLyricWindowWidth => _desktopPreferences.WindowWidth;
    public double DesktopLyricWindowHeight => _desktopPreferences.WindowHeight;
    public int? DesktopLyricWindowX => _desktopPreferences.WindowX;
    public int? DesktopLyricWindowY => _desktopPreferences.WindowY;

    public double DesktopToolbarSize
    {
        get => _desktopPreferences.ToolbarSize;
        set
        {
            var size = DesktopLyricsPreferences.NormalizeToolbarSize(value);
            if (size != DesktopToolbarSize) ApplyDesktopPreferences(p => p with { ToolbarSize = size });
        }
    }

    public double DesktopLyricFontSize
    {
        get => _desktopPreferences.FontSize;
        set
        {
            var size = DesktopLyricsPreferences.NormalizeFontSize(value);
            if (size == DesktopLyricFontSize) return;
            ApplyDesktopPreferences(p => p with { FontSize = size });
        }
    }

    public bool DesktopShowRomanization
    {
        get => _desktopPreferences.ShowRomanization;
        set
        {
            if (value == DesktopShowRomanization) return;
            ApplyDesktopPreferences(p => p with { ShowRomanization = value });
        }
    }

    public bool DesktopShowTranslation
    {
        get => _desktopPreferences.ShowTranslation;
        set
        {
            if (value == DesktopShowTranslation) return;
            ApplyDesktopPreferences(p => p with { ShowTranslation = value });
        }
    }

    public bool IsLeftAligned => _lyricsPreferences.Alignment == LyricAlignment.Left;
    public bool IsCenterAligned => !IsLeftAligned;
    public TextAlignment LyricTextAlignment => IsLeftAligned ? TextAlignment.Left : TextAlignment.Center;

    public double LyricFontSize
    {
        get => _lyricsPreferences.FontSize;
        set
        {
            var size = double.IsFinite(value) ? value : 24;
            if (size == LyricFontSize) return;
            ApplyLyricsPreferences(p => p with { FontSize = size });
        }
    }

    public bool ShowRomanization
    {
        get => _lyricsPreferences.ShowRomanization;
        set
        {
            if (value == ShowRomanization) return;
            ApplyLyricsPreferences(p => p with { ShowRomanization = value });
        }
    }

    public bool ShowTranslation
    {
        get => _lyricsPreferences.ShowTranslation;
        set
        {
            if (value == ShowTranslation) return;
            ApplyLyricsPreferences(p => p with { ShowTranslation = value });
        }
    }

    public bool BoldLyrics
    {
        get => _lyricsPreferences.Bold;
        set
        {
            if (value == BoldLyrics) return;
            ApplyLyricsPreferences(p => p with { Bold = value });
        }
    }

    public string LyricsText => string.IsNullOrWhiteSpace(Document?.Text) ? _text[_lyricsStatusKey] : Document.Text;
    public string CurrentLyric { get; private set; } = "";
    public string PreviousLyric { get; private set; } = "";
    public string NextLyric { get; private set; } = "";
    public string Translation { get; private set; } = "";
    public bool HasTimedLyrics => _lyricLines.Any(l => l.EffectiveStartTimeMs is not null);
    public IReadOnlyList<LyricsDisplaySegment> CurrentLyricSegments { get; private set; } = [];

    public IReadOnlyList<LyricsDisplaySegment> RomanizationSegments { get; private set; } = [];

    public bool HasRomanization => RomanizationSegments.Count > 0;
    public bool HasTranslation => !string.IsNullOrWhiteSpace(Translation);

    public void SaveDesktopWindowSize(double width, double height)
    {
        if (!double.IsFinite(width) || !double.IsFinite(height) || width <= 0 || height <= 0) return;
        if (width == DesktopLyricWindowWidth && height == DesktopLyricWindowHeight) return;
        ApplyDesktopPreferences(p => p with { WindowWidth = width, WindowHeight = height });
    }

    /// <summary>Persist the placement when the window closes; dragging only moves the window.</summary>
    public void SaveDesktopWindowPosition(int x, int y)
    {
        if (x == DesktopLyricWindowX && y == DesktopLyricWindowY) return;
        ApplyDesktopPreferences(p => p with { WindowX = x, WindowY = y });
    }

    private void SetAlignment(LyricAlignment alignment)
    {
        if (_lyricsPreferences.Alignment == alignment) return;
        ApplyLyricsPreferences(p => p with { Alignment = alignment });
    }

    private void SetDesktopDisplayMode(LyricDisplayMode mode)
    {
        if (_desktopPreferences.DisplayMode != mode) ApplyDesktopPreferences(p => p with { DisplayMode = mode });
    }

    private void ApplyLyricsPreferences(Func<LyricsPreferences, LyricsPreferences> update)
    {
        if (_lifetime.IsCancellationRequested) return;
        try { Context.Settings.Apply(update); }
        catch (Exception exception) { Notify(NotificationLevel.Error, LanguageManager.Keys.OperationFailed, exception.Message); }
    }

    private void ApplyDesktopPreferences(Func<DesktopLyricsPreferences, DesktopLyricsPreferences> update)
    {
        if (_lifetime.IsCancellationRequested) return;
        try { Context.Settings.Apply(update); }
        catch (Exception exception)
        {
            DesktopNotifications.Show(_text.Format(LanguageManager.Keys.OperationFailed, exception.Message),
                NotificationLevel.Error);
        }
    }

    private void RefreshLyricsPreferenceProperties()
    {
        foreach (var name in new[]
                 {
                     nameof(Animation), nameof(AnimationName),
                     nameof(LyricFontSize), nameof(ShowRomanization), nameof(ShowTranslation), nameof(BoldLyrics),
                     nameof(IsLeftAligned), nameof(IsCenterAligned), nameof(LyricTextAlignment), nameof(LyricFontFamilies)
                 }) OnPropertyChanged(name);
    }

    private void RefreshDesktopPreferenceProperties()
    {
        foreach (var name in new[]
                 {
                     nameof(DesktopLyricLineCount), nameof(IsSingleDesktopLine), nameof(IsTwoDesktopLines),
                     nameof(DesktopLyricFontSize), nameof(DesktopToolbarSize),
                     nameof(DesktopShowRomanization), nameof(DesktopShowTranslation),
                     nameof(DesktopLyricWindowWidth), nameof(DesktopLyricWindowHeight),
                     nameof(DesktopLyricWindowX), nameof(DesktopLyricWindowY), nameof(DesktopLyricFontFamilies),
                     nameof(IsVerticalDesktopLyrics), nameof(IsHorizontalDesktopLyrics)
                 }) OnPropertyChanged(name);
    }

    private void OnPlaybackChanged(object? sender, EventArgs args)
    {
        UpdateSnapshot();
    }

    private void UpdateSnapshot()
    {
        _snapshot = Playback.Snapshot;
        SeekLyricCommand.NotifyCanExecuteChanged();
        UpdateDocument();
        UpdateLyricsPosition();
        ReportLyricsFailure();
    }

    public override Task ActivateAsync()
    {
        RefreshAnimations();
        UpdateSnapshot();
        return Task.CompletedTask;
    }

    internal void SetDesktopWindowOpen(bool value)
    {
        _desktopWindowOpen = value;
        if (value) ReportLyricsFailure();
    }

    private void ReportLyricsFailure()
    {
        if (!_desktopWindowOpen && !IsNavigationActive) return;
        var lyrics = _lyrics.Snapshot;
        if (lyrics.RequestId != _snapshot.RequestId || lyrics.RequestId == _notifiedLyricsFailure) return;
        if (lyrics.Status != PlaybackLyricsStatus.Failed &&
            lyrics.Result is not { Lyrics: null, ProviderErrors.Count: > 0 }) return;

        _notifiedLyricsFailure = lyrics.RequestId;
        var notifications = _desktopWindowOpen ? DesktopNotifications : Context.Notifications;
        notifications.Show(_text[LanguageManager.Keys.LyricsError], NotificationLevel.Error);
    }

    private void OnPlaybackTimeline(object? sender, EventArgs args)
    {
        _snapshot = Playback.Snapshot;
        UpdateLyricsPosition();
    }

    private void RefreshAdjustedPosition()
    {
        // The periodic UI snapshot can be a quarter second behind a toolbar click.
        var current = _host.Get<PlaybackSessionService>().GetCurrentSnapshot();
        if (current.RequestId == _snapshot.RequestId) _snapshot = current;
        UpdateLyricsPosition();
    }

    private void OnLyricsChanged(object? sender, EventArgs args) => Dispatcher.UIThread.Post(() =>
    {
        if (!_lifetime.IsCancellationRequested) UpdateSnapshot();
    });

    private void UpdateDocument()
    {
        Timing.SetTrack(_snapshot.CurrentTrack?.Id);
        var snapshot = _lyrics.Snapshot;
        var current = snapshot.RequestId == _snapshot.RequestId;
        var document = current ? snapshot.Document : null;
        _lyricsStatusKey = current ? snapshot.Status switch
        {
            PlaybackLyricsStatus.Loading => "LyricsLoading",
            _ => "NoLyrics"
        } : "NoLyrics";
        if (!ReferenceEquals(Document, document))
        {
            Document = document;
            _lyricLines = Document?.Lines?.OrderBy(line => line.EffectiveStartTimeMs ?? int.MaxValue).ToArray() ?? [];
        }
        RaiseLyricsProperties();
    }

    private void UpdateLyricsPosition()
    {
        OnPropertyChanged(nameof(PlaybackSpeed));
        OnPropertyChanged(nameof(PlaybackPositionMilliseconds));
        OnPropertyChanged(nameof(DurationMilliseconds));
        OnPropertyChanged(nameof(IsStopped));
        var milliseconds = Timing.ToLyricsMilliseconds(_snapshot.Timeline.Position);
        var index = -1;
        for (var i = 0; i < _lyricLines.Count; i++)
            if (_lyricLines[i].EffectiveStartTimeMs is { } start && start <= milliseconds)
                index = i;
        var frame = Document is not null && !IsStopped
            ? LyricsTimeline.CreateFrame(Document, milliseconds)
            : new LyricsDisplayFrame(LyricsDisplayRow.Empty, null, null);
        CurrentLyric = frame.Main.Text;
        PreviousLyric = !IsStopped && index > 0 ? _lyricLines[index - 1].Text : "";
        NextLyric = !IsStopped && index + 1 < _lyricLines.Count
            ? _lyricLines[index + 1].Text
            : "";
        Translation = frame.Translation?.Text ?? "";
        SetLyricSegments(frame);
        OnPropertyChanged(nameof(CurrentLyric));
        OnPropertyChanged(nameof(PreviousLyric));
        OnPropertyChanged(nameof(NextLyric));
        OnPropertyChanged(nameof(Translation));
    }

    private void SetLyricSegments(LyricsDisplayFrame frame)
    {
        if (!CurrentLyricSegments.SequenceEqual(frame.Main.Segments))
        {
            CurrentLyricSegments = frame.Main.Segments;
            OnPropertyChanged(nameof(CurrentLyricSegments));
        }

        var romanization = frame.Romanization?.Segments ?? [];
        if (!RomanizationSegments.SequenceEqual(romanization))
        {
            RomanizationSegments = romanization;
            OnPropertyChanged(nameof(RomanizationSegments));
            OnPropertyChanged(nameof(HasRomanization));
        }

        OnPropertyChanged(nameof(HasTranslation));
    }

    private void RaiseLyricsProperties()
    {
        OnPropertyChanged(nameof(Document));
        OnPropertyChanged(nameof(LyricsText));
        OnPropertyChanged(nameof(HasTimedLyrics));
    }

    protected override void RefreshLocalizedProperties()
    {
        base.RefreshLocalizedProperties();
        RefreshAnimations();
        UpdateLyricsPosition();
        RaiseLyricsProperties();
    }

    public override async ValueTask DisposeAsync()
    {
        Playback.MetadataChanged -= OnPlaybackChanged;
        Playback.StateChanged -= OnPlaybackChanged;
        Playback.TimelineChanged -= OnPlaybackTimeline;
        _lyrics.Changed -= OnLyricsChanged;
        _lyricsSubscription.Dispose();
        _desktopSubscription.Dispose();
        _effectsSubscription.Dispose();
        _appearanceSubscription.Dispose();
        await _lifetime.CancelAsync();
        await base.DisposeAsync();
        _lifetime.Dispose();
    }
}
