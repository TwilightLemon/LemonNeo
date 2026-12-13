using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using LemonNeo.Audio;
using LemonNeo.Application.Playback;
using LemonNeo.Desktop.Services;
using LemonNeo.Core.Playback;

namespace LemonNeo.Desktop.ViewModels.Tools;

public sealed partial class DecoderControlsViewModel : ObservableObject, IDisposable
{
    private readonly DesktopContext _context;
    private readonly PlaybackSessionService _session;
    private bool _initialized;
    private Guid? _queueItemId;
    [ObservableProperty] private AudioOutputViewModel? _quickOutput;
    [ObservableProperty] private string _decoderToolTip = "";
    [ObservableProperty] private bool _usingScopedProfile;
    public ProfileEditorViewModel QuickProfile { get; }
    public ProfileEditorViewModel EditorProfile { get; }

    public DecoderControlsViewModel(DesktopContext context)
    {
        _context = context;
        _session = context.Host.Get<PlaybackSessionService>();
        QuickProfile = new(context, true, RefreshProfiles);
        EditorProfile = new(context, false, RefreshProfiles);
    }

    public void Initialize()
    {
        if (_initialized) return;
        _initialized = true;
        _session.ProfileChanged += OnPlaybackChanged;
        _session.MetadataChanged += OnPlaybackChanged;
        _session.StateChanged += OnPlaybackChanged;
        _context.LibraryChanged += OnLibraryChanged;
        _context.Text.Changed += OnLanguageChanged;
        ReloadOutput();
    }

    private void OnLanguageChanged(object? sender, EventArgs args) => ReloadOutput();

    private void ReloadOutput()
    {
        if (QuickOutput is not null) QuickOutput.OutputChanged -= RefreshCurrent;
        QuickOutput = _session.OutputBackends.Count > 0 && _session.AudioError is null
            ? new AudioOutputViewModel(AudioEngine.Name, _session, _context) : null;
        if (QuickOutput is not null) QuickOutput.OutputChanged += RefreshCurrent;
        RefreshCurrent(true);
    }

    private void OnLibraryChanged(object? sender, EventArgs args)
    {
        try { _session.RefreshActiveProfile(); }
        catch (Exception ex)
        {
            _context.Notifications.Show(_context.Text.Format(LanguageManager.Keys.OperationFailed, ex.Message),
                NotificationLevel.Error);
        }
        RefreshCurrent(true);
    }

    private void OnPlaybackChanged(object? sender, PlaybackSessionChangedEventArgs args) =>
        Dispatcher.UIThread.Post(RefreshCurrent);

    private void RefreshCurrent() => RefreshCurrent(false);

    private void RefreshCurrent(bool refreshTargets)
    {
        if (!_initialized) return;
        var snapshot = _session.Snapshot;
        var rate = snapshot.AudioInfo?.SampleRateHz;
        QuickProfile.Stereo = EditorProfile.Stereo = snapshot.AudioInfo?.Channels is null or 2;
        QuickProfile.PreviewSampleRate = EditorProfile.PreviewSampleRate = rate is > 0 ? rate.Value : EqualizerResponse.ReferenceSampleRate;
        var key = _session.OutputKey;
        var device = QuickOutput is { } output
            ? $"{output.SelectedBackend.Label} · {output.SelectedDevice?.Label}"
            : _context.Text[LanguageManager.Keys.AudioOutputDefaultDevice];
        QuickProfile.SetOutput(key, device);
        EditorProfile.SetOutput(key, device);
        if (!refreshTargets && _queueItemId == snapshot.CurrentQueueItemId)
        {
            UpdateStatus(snapshot);
            return;
        }
        _queueItemId = snapshot.CurrentQueueItemId;
        QuickProfile.RefreshTargets(snapshot.CurrentPlaylistEntry);
        EditorProfile.RefreshTargets(snapshot.CurrentPlaylistEntry);
        UpdateStatus(snapshot);
    }

    private void RefreshProfiles()
    {
        QuickProfile.RefreshValues();
        EditorProfile.RefreshValues();
        UpdateStatus(_session.Snapshot);
    }

    private void UpdateStatus(PlaybackSessionSnapshot snapshot)
    {
        var text = _context.Text;
        var source = "";
        string status;
        if (snapshot.State == PlaybackState.Loading) status = text[LanguageManager.Keys.ProfilePending];
        else if (snapshot.State is not (PlaybackState.Playing or PlaybackState.Paused))
            status = text[LanguageManager.Keys.ProfileIdle];
        else if (snapshot.AppliedProfile is not { } applied)
            status = text[LanguageManager.Keys.EffectsUnavailable];
        else if (applied.IsBypassed)
            status = text[LanguageManager.Keys.MixerBypassed];
        else
        {
            var list = _context.Playlists.FirstOrDefault(p => p.Id == applied.PlaylistId);
            source = applied.ItemId is not null
                ? text.Format(LanguageManager.Keys.ProfileActiveSong, snapshot.CurrentTrack?.Title)
                : applied.PlaylistId is not null
                    ? text.Format(LanguageManager.Keys.ProfileActivePlaylist, list?.Name)
                    : text[LanguageManager.Keys.ProfileGlobal];
            var editor = EditorProfile.IsOpen ? EditorProfile : QuickProfile;
            var eq = editor.SelectedPreset is { } selected && selected.Matches(applied.Profile)
                ? selected
                : editor.Presets.FirstOrDefault(p => p.Matches(applied.Profile));
            status = text.Format(LanguageManager.Keys.ProfileActive, applied.Profile.Speed, eq?.ToString() ?? text[LanguageManager.Keys.EqCustom]);
        }
        QuickProfile.UpdatePlaybackStatus(status, source);
        EditorProfile.UpdatePlaybackStatus(status, source);
        DecoderToolTip = string.Join(Environment.NewLine, new[] { text[LanguageManager.Keys.DecoderControls], source, status }
            .Where(line => !string.IsNullOrEmpty(line)));
        UsingScopedProfile = snapshot.AppliedProfile?.PlaylistId is not null;
    }

    public void Dispose()
    {
        _session.ProfileChanged -= OnPlaybackChanged;
        _session.MetadataChanged -= OnPlaybackChanged;
        _session.StateChanged -= OnPlaybackChanged;
        _context.LibraryChanged -= OnLibraryChanged;
        _context.Text.Changed -= OnLanguageChanged;
        if (QuickOutput is not null) QuickOutput.OutputChanged -= RefreshCurrent;
        _initialized = false;
    }
}
