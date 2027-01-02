using LemonNeo.Audio;
using System.Diagnostics;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.Input;
using LemonNeo.Abstractions.Playback;
using LemonNeo.Abstractions.Providers;
using LemonNeo.Application.Playback;
using LemonNeo.Desktop.Controls.Backgrounds;
using LemonNeo.Core.Music;
using LemonNeo.Core.Playback;
using LemonNeo.Desktop.Config;
using LemonNeo.Desktop.Controls.Playback;
using LemonNeo.Desktop.Services;
using LemonNeo.Desktop.Utils;
using LemonNeo.Desktop.ViewModels.Shared;

namespace LemonNeo.Desktop.ViewModels.Playback;

public sealed record TrackQualityOption(long RequestId, AudioQuality Quality, string Label, string Description, bool IsCurrent);

public sealed class PlaybackViewModel : PageViewModel, IAudioVisualizerSource,
    IBackgroundArtworkSource, ILowFrequencyPulseSource
{
    private readonly IDisposable _appearanceSubscription;
    private readonly ArtworkService _artwork;
    private readonly List<Task> _artworkTasks = [];
    private readonly List<Task> _playbackTasks = [];
    private readonly IPlaybackInteraction _interaction;
    private readonly IProviderRegistry _providers;
    private readonly CancellationTokenSource _lifetime = new();
    private readonly PlaybackSessionService _session;
    private readonly IDisposable _visualEffectsSubscription;
    private readonly LowFrequencyPulseAnalyzer _pulseAnalyzer = new();
    private CancellationTokenSource? _artworkCancellation;
    private BackgroundArtworkFrame? _backgroundArtwork;
    private (long RequestId, string Error)? _notifiedPlaybackFailure;
    private int _pendingUpdates;
    private Uri? _artworkUri;
    private bool _closing;
    private bool _isSourceDetailsOpen;
    private bool _isUpdatingVolume;
    private LoadedArtwork? _nowArtwork;
    private float[] _pulseSpectrum = [];
    private double _volumePercent;
    private bool _volumeUpdatePending;
    private Task _volumeUpdateTask = Task.CompletedTask;

    public PlaybackViewModel(DesktopContext context, ArtworkService artwork) : base(context, "Playback")
    {
        _providers = _host.Get<IProviderRegistry>();
        _session = _host.Get<PlaybackSessionService>();
        _interaction = _host.Get<IPlaybackInteraction>();
        _artwork = artwork;
        Snapshot = _session.Snapshot;
        SwitchQualityCommand = new AsyncRelayCommand<TrackQualityOption>(SwitchQualityAsync);
        _volumePercent = _session.Volume * 100;
        // New playback input replaces the previous request in the session.
        const AsyncRelayCommandOptions commandOptions = AsyncRelayCommandOptions.AllowConcurrentExecutions;
        TogglePlaybackCommand = new AsyncRelayCommand(() => ExecutePlaybackAsync(
            ct => _interaction.ExecuteAsync(PlaybackCommand.TogglePlayPause, cancellationToken: ct),
            Snapshot.State == PlaybackState.Stopped), commandOptions);
        PreviousCommand =
            new AsyncRelayCommand(
                () => ExecutePlaybackAsync(ct =>
                    _interaction.ExecuteAsync(PlaybackCommand.Previous, cancellationToken: ct)), commandOptions);
        NextCommand =
            new AsyncRelayCommand(
                () => ExecutePlaybackAsync(ct =>
                    _interaction.ExecuteAsync(PlaybackCommand.Next, cancellationToken: ct)), commandOptions);
        StopCommand = new AsyncRelayCommand(() => ExecutePlaybackAsync(ct => _session.StopAsync(ct), false),
            commandOptions);
        CycleModeCommand = new AsyncRelayCommand(() => ExecutePlaybackAsync(ct =>
        {
            // Leaving FM restores the regular queue's mode without advancing it.
            var mode = IsRadio ? Snapshot.Mode : (PlaybackMode)(((int)Snapshot.Mode + 1) % 3);
            return _session.SetModeAsync(mode, ct);
        }, false), commandOptions);
        ModeCommand = new AsyncRelayCommand<string>(
            mode => ExecutePlaybackAsync(ct => _session.SetModeAsync(Enum.Parse<PlaybackMode>(mode!), ct), false),
            commandOptions);
        _session.MetadataChanged += OnMetadataChanged;
        _session.History.ReportFailed += OnReportFailed;
        DismissRadioCommand = new AsyncRelayCommand(DismissRadioAsync, () => CanDismissRadio);
        _session.StateChanged += OnStateChanged;
        _session.TimelineChanged += OnTimelineChanged;
        _session.QueueChanged += OnQueueChanged;
        _session.VolumeChanged += OnVolumeChanged;
        _appearanceSubscription = Context.Settings.Subscribe<AppearancePreferences>(_ =>
        {
            OnPropertyChanged(nameof(CanVisualizeAudio));
            OnPropertyChanged(nameof(CanAnimateBackground));
            OnPropertyChanged(nameof(ReduceMotion));
        });
        _visualEffectsSubscription = Context.Settings.Subscribe<VisualEffectsPreferences>(_ =>
            OnPropertyChanged(nameof(CanVisualizeAudio)));
    }

    public bool IsSeeking { get; set; }
    public PlaybackSessionSnapshot Snapshot { get; private set; }

    public AsyncRelayCommand TogglePlaybackCommand { get; }
    public AsyncRelayCommand PreviousCommand { get; }
    public AsyncRelayCommand NextCommand { get; }
    public AsyncRelayCommand StopCommand { get; }
    public AsyncRelayCommand CycleModeCommand { get; }

    public AsyncRelayCommand<string> ModeCommand { get; }
    public AsyncRelayCommand<TrackQualityOption> SwitchQualityCommand { get; }

    // Loading does not disable selection of another track.
    public override bool CanInteract => Context.IsInitialized && !_closing;
    private bool CanControlPlayback => CanInteract;
    public string NowTitle => Snapshot.CurrentTrack?.Title ?? _text[LanguageManager.Keys.NoTrack];

    public string NowArtist => Snapshot.CurrentTrack is { } track
        ? track.Artists.Count > 0 ? string.Join(" / ", track.Artists.Select(a => a.Name)) : _text[LanguageManager.Keys.UnknownArtist]
        : _text[LanguageManager.Keys.NoTrackDescription];

    public string NowSubtitle => Snapshot.CurrentTrack?.Album?.Title is { Length: > 0 } album
        ? $"{NowArtist} · {album}"
        : NowArtist;

    public bool HasCurrentTrack => Snapshot.CurrentTrack is not null;
    public Bitmap? NowArtwork => _nowArtwork?.Bitmap;
    public LoadedArtwork? NowArtworkReference => _nowArtwork;
    public BackgroundArtworkFrame? CurrentArtwork => _backgroundArtwork;
    public bool IsPlaying => Snapshot.State == PlaybackState.Playing;
    public bool IsLoading => Snapshot.State == PlaybackState.Loading;
    public bool ReduceMotion => Context.Appearance.Current.ReduceMotion;
    public string PlayLabel => _text[IsPlaying ? LanguageManager.Keys.Pause : LanguageManager.Keys.Play];

    public string PlaybackLabel =>
        Snapshot.RestoredStatus is not null ? _text[LanguageManager.Keys.Restored] : _text[Snapshot.State switch
        {
            PlaybackState.Loading => "PlaybackLoading",
            PlaybackState.Failed => "PlaybackFailed",
            _ => Snapshot.State.ToString()
        }];

    public string ModeLabel => Snapshot.IsRadio ? _text[LanguageManager.Keys.DiscoveryRadio] : _text[Snapshot.Mode.ToString()];
    public bool IsRadio => Snapshot.IsRadio;
    public bool ShowDismissRadio => Snapshot.RadioAccount.CanBeCanceled && !Snapshot.RadioAccount.IsCancellationRequested;
    private DiscoveryAccount? RadioAccount => ShowDismissRadio
        ? Context.DiscoveryAccounts.FirstOrDefault(a => a.Token == Snapshot.RadioAccount && a.IsValid &&
            a.Provider.Id == Snapshot.CurrentTrack?.Id.ProviderId)
        : null;
    public bool CanDismissRadio => Snapshot.State is PlaybackState.Playing or PlaybackState.Paused &&
        RadioAccount?.Provider is IRadioFeedbackProvider { State.UserId.Length: > 0 };
    public string DismissRadioLabel => _text[RadioAccount?.Provider is IRadioFeedbackProvider
        ? LanguageManager.Keys.DismissRadio : LanguageManager.Keys.RadioDismissUnavailable];
    public AsyncRelayCommand DismissRadioCommand { get; }

    private Task DismissRadioAsync() => ExecutePlaybackAsync(ct =>
    {
        var shown = Snapshot;
        if (!CanDismissRadio || RadioAccount is not { Provider: IRadioFeedbackProvider provider } account ||
            provider.State.UserId is not { Length: > 0 } userId || shown.CurrentTrack is not { } track ||
            _session.DismissRadioTrack(shown, ct) is not { } advance) return Task.CompletedTask;
        _ = DismissAsync();
        return advance;

        async Task DismissAsync()
        {
            try { await provider.DismissRecommendationAsync(userId, track.Id, account.Token); }
            catch (Exception)
            {
                if (account.IsValid) Notify(NotificationLevel.Warning, LanguageManager.Keys.RadioDismissFailed, account.Name);
            }
        }
    });

    private void OnReportFailed(string name) => Dispatcher.UIThread.Post(() =>
    {
        if (!_closing) Notify(NotificationLevel.Warning, LanguageManager.Keys.ListeningFailed, name);
    });

    public bool IsRepeatOne => !IsRadio && Snapshot.Mode == PlaybackMode.RepeatOne;
    public bool IsRepeatAll => !IsRadio && Snapshot.Mode == PlaybackMode.RepeatAll;
    public bool IsShuffle => !IsRadio && Snapshot.Mode == PlaybackMode.Shuffle;
    public bool CanPrevious => CanControlPlayback && _interaction.Snapshot.Controls.HasFlag(PlaybackControls.Previous);
    public bool CanNext => CanControlPlayback && _interaction.Snapshot.Controls.HasFlag(PlaybackControls.Next);
    public bool CanTogglePlayback => CanControlPlayback && HasCurrentTrack && !IsLoading;

    public bool CanSeek => CanControlPlayback && _interaction.Snapshot.Controls.HasFlag(PlaybackControls.Seek) &&
                           Snapshot.Timeline.Duration is { Ticks: > 0 };

    public bool CanAdjustVolume => CanInteract && _session.CanAdjustVolume;
    public bool CanVisualizeAudio => CanInteract && Context.Settings.Get<VisualEffectsPreferences>()
        .AudioVisualizerEnabled && !Context.Appearance.Current.ReduceMotion && _session.CanReadFftData;
    public bool CanAnimateBackground => CanInteract && HasCurrentTrack && !Context.Appearance.Current.ReduceMotion;
    public int FftSampleRate => _session.Snapshot.AudioInfo?.SampleRateHz ?? 48000;
    public int FftBinCount => _session.FftBinCount;

    public event EventHandler? ArtworkChanged;

    public bool TryGetFftData(Span<float> destination)
    {
        return _session.TryGetFftData(destination);
    }

    public bool TryGetLowFrequencyPulse(out float pulse)
    {
        pulse = 0f;
        var binCount = _session.FftBinCount;
        if (!IsPlaying || !_session.CanReadFftData || binCount <= 0)
        {
            _pulseAnalyzer.Reset();
            return false;
        }

        if (_pulseSpectrum.Length != binCount) _pulseSpectrum = new float[binCount];
        if (!_session.TryGetFftData(_pulseSpectrum)) return false;
        pulse = _pulseAnalyzer.Process(_pulseSpectrum, Snapshot.AudioInfo?.SampleRateHz ?? 48000);
        return true;
    }

    public double VolumePercent
    {
        get => _volumePercent;
        set
        {
            if (!CanAdjustVolume || !double.IsFinite(value)) return;
            if (!SetDisplayedVolume(Math.Clamp(value, 0, 100))) return;
            _volumeUpdatePending = true;
            if (!_isUpdatingVolume) _volumeUpdateTask = ApplyVolumeAsync();
        }
    }

    public string VolumeLabel => $"{Math.Round(VolumePercent)}%";
    public bool IsMuted => VolumePercent <= 0;
    public double PositionSeconds => Snapshot.Timeline.Position.TotalSeconds;
    public double DurationSeconds => Math.Max(1, Snapshot.Timeline.Duration?.TotalSeconds ?? 1);
    public string PositionText => TrackRow.FormatTime(Snapshot.Timeline.Position);
    public string DurationText => Snapshot.Timeline.Duration is { } duration ? TrackRow.FormatTime(duration) : "—";

    private string QualityTitle(AudioQuality? quality) => _text[quality switch
    {
        AudioQuality.Automatic => "Automatic",
        AudioQuality.Low => "PlaybackQualityLow",
        AudioQuality.Medium => "PlaybackQualityMedium",
        AudioQuality.High => "PlaybackQualityHigh",
        _ => "AudioQuality" + (quality?.ToString() ?? "Unknown")
    }];

    public string QualityLabel => HasCurrentTrack ? QualityTitle(Snapshot.Quality) : "";

    public string SourceHeading => Snapshot.SourceDetails is not { } details ||
                                   details.SourceId.Namespace.Equals(MusicIdNamespaces.File, StringComparison.OrdinalIgnoreCase)
        ? SourceType
        : SourceNameResolver.Resolve(details.SourceId.Namespace, _providers, details.ProviderId);

    public bool ShowSourceType => SourceHeading != SourceType;

    public bool HasSourceDetails => Snapshot.SourceDetails is not null;

    private static readonly AudioQuality[] QualityOptions = [AudioQuality.Automatic, .. AudioQualities.Descending];

    public bool CanSwitchQuality => Snapshot.State is PlaybackState.Playing or PlaybackState.Paused &&
        Snapshot.SourceDetails is { } source && (source.IsCached || source.Source is HttpPlaybackSource);
    public IReadOnlyList<TrackQualityOption> TrackQualityOptions =>
        QualityOptions.Select(quality =>
            new TrackQualityOption(Snapshot.RequestId, quality, QualityTitle(quality), quality switch
            {
                AudioQuality.Automatic => _text[LanguageManager.Keys.QualityBestAvailable],
                AudioQuality.HiRes => _text[LanguageManager.Keys.QualityHighResolution],
                AudioQuality.Lossless => _text[LanguageManager.Keys.QualityCd],
                AudioQuality.High => "320 kbps",
                AudioQuality.Medium => "192 kbps",
                AudioQuality.Low => "128 kbps",
                _ => ""
            }, quality == Snapshot.Quality)).ToArray();

    private Task SwitchQualityAsync(TrackQualityOption? option)
    {
        if (option is null || option.IsCurrent || option.RequestId != Snapshot.RequestId) return Task.CompletedTask;
        return ExecutePlaybackAsync(async token =>
        {
            var changed = await _session.SwitchQualityAsync(option.RequestId, option.Quality, token);
            if (_closing || option.RequestId != _session.Snapshot.RequestId) return;
            if (!changed) Notify(NotificationLevel.Warning, LanguageManager.Keys.TrackQualityUnavailable, option.Label);
            else IsSourceDetailsOpen = false;
        });
    }

    public bool IsSourceDetailsOpen
    {
        get => _isSourceDetailsOpen;
        set => SetProperty(ref _isSourceDetailsOpen, value && HasSourceDetails);
    }

    public string SourceType => Snapshot.SourceDetails is { } details
        ? details.IsCached
            ? _text[LanguageManager.Keys.PlaybackSourceCached]
            : details.Source is HttpPlaybackSource
                ? _text[LanguageManager.Keys.PlaybackSourceOnline]
                : _text[LanguageManager.Keys.PlaybackSourceLocal]
        : _text[LanguageManager.Keys.PlaybackSourceUnknown];

    public string SourceLocation => Snapshot.SourceDetails?.Source switch
    {
        HttpPlaybackSource http => http.Uri.AbsoluteUri,
        FilePlaybackSource file => file.Path,
        _ => _text[LanguageManager.Keys.PlaybackSourceUnknown]
    };

    public string SourceProvider => Snapshot.SourceDetails?.ProviderId ?? _text[LanguageManager.Keys.PlaybackSourceUnknown];
    public string SourceNamespace => Snapshot.SourceDetails?.SourceId.Namespace ?? _text[LanguageManager.Keys.PlaybackSourceUnknown];
    public ProviderIcon? SourceIcon => Snapshot.SourceDetails is { ProviderId: { } providerId }
        ? SourceIconResolver.ForProviderId(providerId, _providers)
        : SourceIconResolver.ForPlaybackNamespace(SourceNamespace, _providers);
    public string SourceKind => Snapshot.SourceDetails?.SourceId.Kind ?? "—";
    public string SourceId => Snapshot.SourceDetails?.SourceId.Value ?? _text[LanguageManager.Keys.PlaybackSourceUnknown];

    private int? CurrentBitrate => Snapshot.AudioInfo?.BitrateKbps is > 0 and var measured
        ? measured
        : Snapshot.SourceDetails?.Source.BitrateKbps;

    public string SourceBitrate => CurrentBitrate is > 0 and var bitrate
        ? $"{bitrate} kbps"
        : _text[LanguageManager.Keys.PlaybackSourceUnknown];

    public string BitrateOrigin => _text[Snapshot.AudioInfo?.BitrateKbps is > 0
        ? LanguageManager.Keys.PlaybackBitrateDecoder
        : LanguageManager.Keys.PlaybackBitrateSource];

    public string SourceCodec => Snapshot.AudioInfo?.Codec ?? _text[LanguageManager.Keys.PlaybackSourceUnknown];

    public string SourceSampleRate => Snapshot.AudioInfo?.SampleRateHz is > 0 and var rate
        ? $"{rate / 1000d:0.###} kHz"
        : _text[LanguageManager.Keys.PlaybackSourceUnknown];

    public string SourceBitDepth => Snapshot.AudioInfo?.BitsPerSample is > 0 and var bits
        ? $"{bits} bit"
        : _text[LanguageManager.Keys.PlaybackSourceUnknown];

    public string SourceChannels => Snapshot.AudioInfo?.Channels is > 0 and var channels
        ? channels.ToString()
        : _text[LanguageManager.Keys.PlaybackSourceUnknown];

    public string SourceSpecs => HasSourceDetails
        ? string.Join(" · ", new[]
        {
            Snapshot.AudioInfo?.Codec,
            CurrentBitrate is > 0 ? SourceBitrate : null,
            Snapshot.AudioInfo?.SampleRateHz is > 0 ? SourceSampleRate : null,
            Snapshot.AudioInfo?.BitsPerSample is > 0 ? SourceBitDepth : null
        }.Where(value => !string.IsNullOrEmpty(value)))
        : "";

    public string AudioFormatLabel => !HasSourceDetails ? "" :
        SourceSpecs is { Length: > 0 } specs ? $"{QualityLabel} · {specs}" : QualityLabel;

    public string SourcePlayer => AudioEngine.Name;
    public string PlaybackDetails => _text.Format(LanguageManager.Keys.PlaybackDetailsFormat, Snapshot.CurrentTrack?.Id.ToString() ?? "—",
        Snapshot.CurrentIndex + 1, Snapshot.QueueCount, AudioEngine.Name,
        Snapshot.RequiredSourceProviderId ?? _text[LanguageManager.Keys.Automatic]);

    public event EventHandler? MetadataChanged;
    public event EventHandler? TimelineChanged;
    public event EventHandler? StateChanged;
    public event EventHandler? QueueChanged;
    public event EventHandler? VolumeChanged;

    public Task SeekAsync(double seconds)
    {
        return CanSeek
            ? ExecutePlaybackAsync(
                ct => _session.SeekAsync(TimeSpan.FromSeconds(Math.Clamp(seconds, 0, DurationSeconds)), ct),
                false)
            : Task.CompletedTask;
    }

    public void EndSeek()
    {
        IsSeeking = false;
        OnPropertyChanged(nameof(PositionSeconds));
    }

    internal Task QueueAsync(IReadOnlyList<TrackRow> rows, bool next) => ExecutePlaybackAsync(async ct =>
    {
        var items = rows.Select(row => row.ToQueueItem()).ToArray();
        if (items.Length == 0) return;
        await _session.InsertQueueItemsAsync(items, next, ct);
        Notify(NotificationLevel.Success, LanguageManager.Keys.QueuedCount, items.Length);
    });

    public Task ExecutePlaybackAsync(Func<CancellationToken, Task> action, bool showBusy = true)
    {
        if (!CanInteract) return Task.CompletedTask;
        _playbackTasks.RemoveAll(task => task.IsCompleted);
        var task = ExecuteCoreAsync(action);
        _playbackTasks.Add(task);
        return task;
    }

    private async Task ExecuteCoreAsync(Func<CancellationToken, Task> action)
    {
        try { await action(_lifetime.Token); }
        catch (OperationCanceledException) { }
        catch (Exception exception)
        {
            if (_closing) return;
            var snapshot = _session.Snapshot;
            if (snapshot.Error == exception.Message)
                ReportSnapshotFailure(snapshot);
            else
                Notify(NotificationLevel.Error, LanguageManager.Keys.OperationFailed, exception.Message);
        }
    }

    private void OnMetadataChanged(object? sender, PlaybackSessionChangedEventArgs args) => PostUpdate(PlaybackUpdateKind.Metadata);
    private void OnStateChanged(object? sender, PlaybackSessionChangedEventArgs args) => PostUpdate(PlaybackUpdateKind.State);
    private void OnTimelineChanged(object? sender, PlaybackSessionChangedEventArgs args) => PostUpdate(PlaybackUpdateKind.Timeline);
    private void OnQueueChanged(object? sender, PlaybackSessionChangedEventArgs args) => PostUpdate(PlaybackUpdateKind.Queue);

    private void PostUpdate(PlaybackUpdateKind changes)
    {
        // The session delivers each flag separately. Read its latest snapshot once per UI dispatch.
        if (Interlocked.Or(ref _pendingUpdates, (int)changes) != 0) return;
        Dispatcher.UIThread.Post(() =>
        {
            var pending = (PlaybackUpdateKind)Interlocked.Exchange(ref _pendingUpdates, 0);
            if (Context.IsInitialized && !_closing) ApplySnapshot(pending);
        });
    }

    public void UpdateSnapshot() => ApplySnapshot(PlaybackUpdateKind.All);

    private void ApplySnapshot(PlaybackUpdateKind changes)
    {
        Snapshot = _session.GetCurrentSnapshot();
        if ((changes & (PlaybackUpdateKind.Metadata | PlaybackUpdateKind.State | PlaybackUpdateKind.Queue)) != 0)
        {
            OnPropertyChanged(nameof(ShowDismissRadio));
            OnPropertyChanged(nameof(CanDismissRadio));
            OnPropertyChanged(nameof(DismissRadioLabel));
            DismissRadioCommand.NotifyCanExecuteChanged();
        }
        if ((changes & PlaybackUpdateKind.Metadata) != 0)
        {
            if (!HasSourceDetails) IsSourceDetailsOpen = false;
            UpdateArtwork();
            RaiseMetadataProperties();
            MetadataChanged?.Invoke(this, EventArgs.Empty);
        }
        if ((changes & PlaybackUpdateKind.State) != 0)
        {
            IsBusy = IsLoading;
            ReportSnapshotFailure(Snapshot);
            RaiseStateProperties();
            StateChanged?.Invoke(this, EventArgs.Empty);
        }
        if ((changes & PlaybackUpdateKind.Queue) != 0)
        {
            RaiseQueueProperties();
            QueueChanged?.Invoke(this, EventArgs.Empty);
        }
        if ((changes & PlaybackUpdateKind.Timeline) != 0)
        {
            RaiseTimelineProperties();
            TimelineChanged?.Invoke(this, EventArgs.Empty);
        }
        if ((changes & PlaybackUpdateKind.Volume) != 0 && !_isUpdatingVolume)
            SetDisplayedVolume(Snapshot.Volume * 100);
    }

    private void ReportSnapshotFailure(PlaybackSessionSnapshot snapshot)
    {
        if (snapshot.Error is not { } error)
        {
            _notifiedPlaybackFailure = null;
            return;
        }

        // A command can throw the same failure that the playback session publishes.
        var failure = (snapshot.RequestId, error);
        if (_notifiedPlaybackFailure == failure) return;
        _notifiedPlaybackFailure = failure;
        var message = error switch
        {
            PlaybackResolver.NoPlayableSource => _text[LanguageManager.Keys.NoPlayableSource],
            PlaybackSessionService.EmptyRadio => _text[LanguageManager.Keys.EmptyRadio],
            _ => error
        };
        Notify(NotificationLevel.Error, LanguageManager.Keys.OperationFailed, message);
    }

    private async Task ApplyVolumeAsync()
    {
        _isUpdatingVolume = true;
        try
        {
            // Coalesce slider input while the previous update is in flight.
            // Accepted changes finish during shutdown without entering the page's busy state.
            while (_volumeUpdatePending)
            {
                _volumeUpdatePending = false;
                var volume = _volumePercent / 100;
                try
                {
                    await Task.Run(() => _session.SetVolume(volume));
                }
                catch (Exception exception)
                {
                    if (!_closing) Notify(NotificationLevel.Error, LanguageManager.Keys.OperationFailed, exception.Message);
                }
            }
        }
        finally
        {
            _isUpdatingVolume = false;
            SetDisplayedVolume(_session.Volume * 100);
        }
    }

    private bool SetDisplayedVolume(double percent)
    {
        if (!SetProperty(ref _volumePercent, percent, nameof(VolumePercent))) return false;
        OnPropertyChanged(nameof(VolumeLabel));
        OnPropertyChanged(nameof(IsMuted));
        return true;
    }

    private void OnVolumeChanged(object? sender, EventArgs args)
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (!_closing)
            {
                ApplySnapshot(PlaybackUpdateKind.Volume);
                VolumeChanged?.Invoke(this, EventArgs.Empty);
            }
        });
    }

    private void UpdateArtwork()
    {
        var uri = Snapshot.CurrentTrack?.ArtworkUri;
        // Monitor ticks and play/pause changes must not download the same cover again.
        // Tracking the URI separately also loads covers from an already restored session.
        if (_closing || Equals(uri, _artworkUri)) return;
        _artworkUri = uri;
        _pulseAnalyzer.Reset();
        _artworkCancellation?.Cancel();
        _artworkCancellation?.Dispose();
        _artworkCancellation = null;
        if (uri is null)
        {
            SetArtwork(null);
            return;
        }
        // Keep the current cover and palette while loading so the incoming image can
        // transition directly from the previous one instead of flashing a placeholder.
        _artworkCancellation = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        _artworkTasks.RemoveAll(t => t.IsCompleted);
        _artworkTasks.Add(LoadArtworkAsync(uri, _artworkCancellation.Token));
    }

    private async Task LoadArtworkAsync(Uri uri, CancellationToken cancellationToken)
    {
        LoadedArtwork? loaded = null;
        try
        {
            if (Snapshot.IsRadio && !_artwork.IsLoaded(uri, 512)) await Task.Delay(100, cancellationToken);
            loaded = await _artwork.LoadWithDataAsync(uri, cancellationToken);
            var bitmap = loaded?.Bitmap;
            Color? color = null;
            if (bitmap is not null)
                try
                {
                    color = await Task.Run(() => ArtworkColorExtractor.Extract(bitmap, cancellationToken),
                        cancellationToken);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception exception)
                {
                    Trace.WriteLine($"Artwork color extraction failed: {exception}");
                }

            if (_closing || cancellationToken.IsCancellationRequested || !Equals(uri, _artworkUri)) return;
            SetArtwork(loaded, color, loaded is null
                ? null
                : new BackgroundArtworkFrame(uri.AbsoluteUri, loaded.EncodedData));
            loaded = null;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        finally
        {
            loaded?.Dispose();
        }
    }

    private void SetArtwork(LoadedArtwork? bitmap, Color? color = null, BackgroundArtworkFrame? backgroundArtwork = null)
    {
        var previous = _nowArtwork;
        if (SetProperty(ref _nowArtwork, bitmap, nameof(NowArtwork)))
        {
            OnPropertyChanged(nameof(NowArtworkReference));
            previous?.Dispose();
        }
        if (!Equals(_backgroundArtwork, backgroundArtwork))
        {
            _backgroundArtwork = backgroundArtwork;
            OnPropertyChanged(nameof(CurrentArtwork));
            ArtworkChanged?.Invoke(this, EventArgs.Empty);
        }
        Context.Appearance.SetArtworkColor(color);
    }

    private void RaiseMetadataProperties()
    {
        foreach (var name in new[]
                 {
                     nameof(HasSourceDetails), nameof(CanSwitchQuality), nameof(TrackQualityOptions),
                     nameof(SourceHeading), nameof(ShowSourceType), nameof(SourceSpecs),
                     nameof(SourceType), nameof(SourceLocation), nameof(SourceProvider),
                     nameof(SourceNamespace), nameof(SourceIcon), nameof(SourceKind), nameof(SourceId), nameof(SourceBitrate),
                     nameof(SourcePlayer),
                     nameof(BitrateOrigin), nameof(SourceCodec), nameof(SourceSampleRate), nameof(SourceBitDepth),
                     nameof(SourceChannels), nameof(AudioFormatLabel), nameof(QualityLabel), nameof(NowTitle),
                     nameof(NowArtist), nameof(NowSubtitle), nameof(HasCurrentTrack), nameof(CanAnimateBackground),
                     nameof(CanTogglePlayback)
                 })
            OnPropertyChanged(name);
    }

    private void RaiseStateProperties()
    {
        foreach (var name in new[]
                 {
                     nameof(IsPlaying), nameof(IsLoading), nameof(PlayLabel), nameof(PlaybackLabel),
                     nameof(CanTogglePlayback), nameof(CanSeek), nameof(CanAdjustVolume), nameof(CanVisualizeAudio),
                     nameof(CanAnimateBackground)
                 }) OnPropertyChanged(name);
        RaiseQueueProperties();
    }

    private void RaiseQueueProperties()
    {
        foreach (var name in new[] { nameof(ModeLabel), nameof(IsRadio), nameof(IsRepeatOne), nameof(IsRepeatAll), nameof(IsShuffle),
                     nameof(CanPrevious), nameof(CanNext), nameof(PlaybackDetails) }) OnPropertyChanged(name);
    }

    private void RaiseTimelineProperties()
    {
        foreach (var name in new[] { nameof(DurationSeconds), nameof(PositionText), nameof(DurationText), nameof(CanSeek) })
            OnPropertyChanged(name);
        if (!IsSeeking) OnPropertyChanged(nameof(PositionSeconds));
    }

    private void RaisePlaybackProperties()
    {
        RaiseMetadataProperties();
        RaiseStateProperties();
        RaiseTimelineProperties();
    }

    protected override void RaiseInteractionProperties()
    {
        base.RaiseInteractionProperties();
        RaisePlaybackProperties();
    }

    protected override void RefreshLocalizedProperties()
    {
        base.RefreshLocalizedProperties();
        OnPropertyChanged(nameof(DismissRadioLabel));
        RaisePlaybackProperties();
    }

    public override async ValueTask DisposeAsync()
    {
        _closing = true;
        _session.MetadataChanged -= OnMetadataChanged;
        _session.History.ReportFailed -= OnReportFailed;
        _session.StateChanged -= OnStateChanged;
        _session.TimelineChanged -= OnTimelineChanged;
        _session.QueueChanged -= OnQueueChanged;
        _session.VolumeChanged -= OnVolumeChanged;
        _appearanceSubscription.Dispose();
        _visualEffectsSubscription.Dispose();
        await _lifetime.CancelAsync();
        await base.DisposeAsync();
        await _volumeUpdateTask;
        await Task.WhenAll(_artworkTasks);
        await Task.WhenAll(_playbackTasks);
        SetArtwork(null);
        _artworkCancellation?.Dispose();
        _lifetime.Dispose();
    }
}
