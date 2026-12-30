using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LemonNeo.Desktop.Abstractions.Lyrics;
using LemonNeo.Desktop.Config;
using LemonNeo.Desktop.Services;
using LemonNeo.Desktop.ViewModels.Playback;

namespace LemonNeo.Desktop.ViewModels.Lyrics;

/// <summary>The effects window shares the playing document but owns its display settings and timing.</summary>
public sealed class LyricEffectsViewModel : ObservableObject, IDisposable
{
    private readonly DesktopContext _context;
    private readonly IDisposable _subscription;
    private LyricsPreferences Preferences => _context.Settings.Get<LyricEffectsPreferences>().Display!;

    public LyricEffectsViewModel(DesktopContext context, LyricsViewModel lyrics)
    {
        _context = context;
        Lyrics = lyrics;
        // Migrate the old page's scene selection once. Typography starts with independent defaults.
        if (context.Settings.Get<LyricEffectsPreferences>().Display is null)
        {
            var old = context.Settings.Get<LyricsPreferences>();
            context.Settings.Apply<LyricEffectsPreferences>(_ => new(new LyricsPreferences(
                AnimationStyle: old.AnimationStyle, AnimationPlugin: old.AnimationPlugin)));
        }

        Timing = new LyricsTimingViewModel(() => { });
        Timing.SetTrack(Playback.Snapshot.CurrentTrack?.Id);
        SeekLyricCommand = new AsyncRelayCommand<double>(position => Playback.SeekAsync(Timing.ToPlaybackSeconds(position)),
            position => position >= 0 && Playback.CanSeek);
        AlignLeftCommand = new RelayCommand(() => Apply(p => p with { Alignment = LyricAlignment.Left }));
        AlignCenterCommand = new RelayCommand(() => Apply(p => p with { Alignment = LyricAlignment.Center }));
        SelectAnimationCommand = new RelayCommand<LyricEffectOption>(option =>
        {
            if (option is not null && !Animations.Contains(option)) return;
            Apply(p => p with
            {
                AnimationPlugin = option?.PluginId, AnimationStyle = option?.Effect.Id ?? 0
            });
        });
        _subscription = context.Settings.Subscribe<LyricEffectsPreferences>(_ => RefreshDisplay());
        Playback.MetadataChanged += OnPlaybackChanged;
        Playback.StateChanged += OnPlaybackChanged;
        context.Text.Changed += RefreshAnimations;
        RefreshAnimations(null, EventArgs.Empty);
    }

    public LyricsViewModel Lyrics { get; }
    public PlaybackViewModel Playback => Lyrics.Playback;
    public LyricsTimingViewModel Timing { get; }
    public AsyncRelayCommand<double> SeekLyricCommand { get; }
    public RelayCommand AlignLeftCommand { get; }
    public RelayCommand AlignCenterCommand { get; }

    private void OnPlaybackChanged(object? sender, EventArgs args)
    {
        Timing.SetTrack(Playback.Snapshot.CurrentTrack?.Id);
        SeekLyricCommand.NotifyCanExecuteChanged();
    }

    internal IReadOnlyList<LyricEffectOption> Animations { get; private set; } = [];
    internal RelayCommand<LyricEffectOption> SelectAnimationCommand { get; }
    public bool HasAnimations => Animations.Count > 0;
    internal string ClassicName => _context.Text[LanguageManager.Keys.LyricStyleClassic];
    public string AnimationName => Animation?.Name ?? ClassicName;
    public LyricEffect? Animation
    {
        get
        {
            var preferences = Preferences;
            if (preferences.AnimationStyle == 0) return null;
            // Older selections only had a numeric ID. Missing packages must not overwrite the saved choice.
            return Animations.FirstOrDefault(option => option.Effect.Id == preferences.AnimationStyle &&
                (preferences.AnimationPlugin is null || option.PluginId == preferences.AnimationPlugin))?.Effect;
        }
    }

    private void RefreshAnimations(object? sender, EventArgs args)
    {
        Animations = _context.Host.GetLyricEffects(_context.Text.Culture);
        OnPropertyChanged(nameof(HasAnimations));
        OnPropertyChanged(nameof(Animation));
        OnPropertyChanged(nameof(AnimationName));
    }

    internal void OnAnimationFailed()
    {
        SelectAnimationCommand.Execute(null);
        _context.Notifications.Show(_context.Text[LanguageManager.Keys.LyricAnimationUnavailable], NotificationLevel.Error);
    }

    public bool IsLeftAligned => Preferences.Alignment == LyricAlignment.Left;
    public bool IsCenterAligned => !IsLeftAligned;
    public TextAlignment LyricTextAlignment => IsLeftAligned ? TextAlignment.Left : TextAlignment.Center;

    public double LyricFontSize
    {
        get => Preferences.FontSize;
        set => Apply(p => p with { FontSize = value });
    }

    public string LyricFontFamilies
    {
        get => Preferences.LyricFontFamilies;
        set => Apply(p => p with { LyricFontFamilies = value ?? "" });
    }

    public bool BoldLyrics
    {
        get => Preferences.Bold;
        set => Apply(p => p with { Bold = value });
    }

    public bool ShowTranslation
    {
        get => Preferences.ShowTranslation;
        set => Apply(p => p with { ShowTranslation = value });
    }

    public bool ShowRomanization
    {
        get => Preferences.ShowRomanization;
        set => Apply(p => p with { ShowRomanization = value });
    }

    private void Apply(Func<LyricsPreferences, LyricsPreferences> update)
    {
        var next = update(Preferences);
        if (next != Preferences) _context.Settings.Apply<LyricEffectsPreferences>(p => p with { Display = next });
    }

    private void RefreshDisplay()
    {
        foreach (var name in new[]
                 {
                     nameof(Animation), nameof(AnimationName),
                     nameof(LyricFontSize), nameof(ShowRomanization), nameof(ShowTranslation), nameof(BoldLyrics),
                     nameof(IsLeftAligned), nameof(IsCenterAligned), nameof(LyricTextAlignment), nameof(LyricFontFamilies)
                 }) OnPropertyChanged(name);
    }

    public void Dispose()
    {
        _subscription.Dispose();
        Playback.MetadataChanged -= OnPlaybackChanged;
        Playback.StateChanged -= OnPlaybackChanged;
        _context.Text.Changed -= RefreshAnimations;
    }
}
