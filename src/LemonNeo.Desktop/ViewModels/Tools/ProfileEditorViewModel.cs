using System.Collections.Immutable;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LemonNeo.Abstractions.Settings;
using LemonNeo.Application.Library;
using LemonNeo.Application.Playback;
using LemonNeo.Core.Library;
using LemonNeo.Core.Playback;
using LemonNeo.Desktop.Controls.Playback;
using LemonNeo.Desktop.Services;

namespace LemonNeo.Desktop.ViewModels.Tools;

public sealed partial class ProfileEditorViewModel : ObservableObject, IAudioVisualizerSource
{
    private readonly DesktopContext _context;
    private readonly ISettingsScope _settings;
    private readonly PlaybackSessionService _session;
    private readonly Action _notifyEditors;
    private PlaylistEntryId? _currentEntry;
    private PlaylistEntryId? _latestEntry;
    private ProfileDraft _draft = ProfileDraft.Empty;
    private ImmutableArray<EqualizerPreset> _custom = [];
    private string? _editingName;
    private ProfileDraft _beforePresetEdit = ProfileDraft.Empty;
    private DecodeProfile _originalCurve = new();
    private bool _dialogOpen;
    [ObservableProperty] private bool _editingPreset;
    [ObservableProperty] private bool _effectsEnabled = true;
    [ObservableProperty] private bool _showSpectrum;
    [ObservableProperty] private string _activeSource = "";
    public IAudioVisualizerSource SpectrumSource => this;
    public int FftBinCount => _session.FftBinCount;
    public int FftSampleRate => PreviewSampleRate;
    public bool TryGetFftData(Span<float> destination) => _session.TryGetFftData(destination);

    private bool _manualTarget;
    private bool _manualScope;
    [ObservableProperty] private string _playbackProfileStatus = "";

    public string? EditImpactHint
    {
        get
        {
            var playing = _session.Snapshot;
            if (!EffectsEnabled || playing.AppliedProfile is not { IsBypassed: false } applied) return null;
            var origin = playing.CurrentPlaylistEntry;
            if ((ScopeIndex >= 1 && origin?.PlaylistId != _playlist?.Id) ||
                (ScopeIndex == 2 && origin?.ItemId != _item?.Id))
                return _context.Text[LanguageManager.Keys.ProfileOtherTarget];
            if ((ScopeIndex == 0 && applied.PlaylistId.HasValue) || (ScopeIndex == 1 && applied.ItemId.HasValue))
                return _context.Text[LanguageManager.Keys.ProfileMoreSpecific];
            return null;
        }
    }

    internal void UpdatePlaybackStatus(string message, string source)
    {
        ActiveSource = source;
        ShowSpectrum = _session.Snapshot.State == PlaybackState.Playing && _session.CanReadFftData;
        PlaybackProfileStatus = message;
        OnPropertyChanged(nameof(EditImpactHint));
    }
    private bool _reading;
    private DecodeProfile _profile = new();
    private Playlist? _playlist;
    private PlaylistItem? _item;
    private bool _initialized;
    [ObservableProperty] private IReadOnlyList<string> _scopes = [];
    [ObservableProperty] private int _scopeIndex;
    [ObservableProperty] private IReadOnlyList<Target> _playlists = [];
    [ObservableProperty] private Target? _selectedPlaylist;
    [ObservableProperty] private IReadOnlyList<Target> _songs = [];
    [ObservableProperty] private Target? _selectedSong;
    [ObservableProperty] private decimal? _speed = 1;
    [ObservableProperty] private IReadOnlyList<Preset> _presets = [];
    [ObservableProperty] private Preset? _selectedPreset;
    [ObservableProperty] private string _presetName = "";
    [ObservableProperty] private string? _error;
    [ObservableProperty] private int _selectedBandIndex = DecodeProfile.BandFrequencies.IndexOf(1000);
    [ObservableProperty] private int _previewSampleRate = EqualizerResponse.ReferenceSampleRate;
    public DesktopNotificationService EqualizerNotifications { get; } = new();
    public IReadOnlyList<string> FrequencyLabels { get; } = DecodeProfile.BandFrequencies
        .Select(frequency => frequency >= 1000 ? $"{frequency / 1000d:0.#} kHz" : $"{frequency} Hz").ToArray();

    public ImmutableArray<double> CurveGains
    {
        get => _profile.Gains;
        set
        {
            if (!value.IsDefault && value.Length == DecodeProfile.BandFrequencies.Length && !_profile.Gains.SequenceEqual(value))
                Write(_profile with { Gains = value });
        }
    }

    public decimal? SelectedGain
    {
        get => Parametric ? (decimal)CurrentBand.Gain : (uint)SelectedBandIndex < CurveGains.Length ? (decimal)CurveGains[SelectedBandIndex] : null;
        set
        {
            if (value is not (>= -12 and <= 12)) return;
            if (Parametric) ChangeBand(CurrentBand with { Gain = (double)value });
            else if ((uint)SelectedBandIndex < CurveGains.Length)
                CurveGains = CurveGains.SetItem(SelectedBandIndex, (double)value.Value);
        }
    }

    partial void OnSelectedBandIndexChanged(int value) => RefreshBand();
    internal bool IsOpen => _dialogOpen;
    public bool Quick { get; }
    public bool ShowPlaylist => !Quick && ScopeIndex >= 1;
    public bool ShowQuickTarget => Quick && ScopeIndex > 0;
    public bool ShowSong => !Quick && ScopeIndex == 2;
    private bool HasListProfile => _playlist != null && _draft.GetOverride(_playlist) != null;
    private bool HasSongProfile => _playlist != null && _item != null && _draft.GetOverride(_playlist, _item) != null;
    public bool HasOverride => ScopeIndex switch { 1 => HasListProfile, 2 => HasSongProfile, _ => false };
    public bool CanCreateOverride => !HasOverride && (ScopeIndex == 1 && _playlist is not null || ScopeIndex == 2 && _item is not null);
    public bool CanFollowPlayback => !Quick && _manualTarget && _latestEntry is not null;
    public bool SupportsLiveProfile => _session.CurrentSupportsProfiles;
    public bool CanEditProfile => EffectsEnabled && (!Quick || SupportsLiveProfile) && (ScopeIndex < 1 || _playlist is not null)
        && (ScopeIndex != 2 || _item is not null);
    public string? ScopeHint => ScopeIndex switch
    {
        2 when _item is null => _context.Text[LanguageManager.Keys.ProfileEmptyPlaylist],
        2 when !HasOverride && HasListProfile =>
            _context.Text.Format(LanguageManager.Keys.ProfileUsingPlaylist, _playlist!.Name),
        1 or 2 when !HasOverride => _context.Text[LanguageManager.Keys.ProfileUsingGlobal],
        _ => null
    };
    public string? TargetName => ScopeIndex switch
    {
        1 => _playlist?.Name,
        2 => $"{_playlist?.Name} · {SelectedSong?.Name}",
        _ => null
    };
    public bool CanEditPreset => SelectedPreset?.Custom == true;

    public ProfileEditorViewModel(DesktopContext context, bool quick, Action notifyEditors)
    {
        _context = context;
        _settings = context.Host.Settings.ForPackage(PackageNames.Application);
        _session = context.Host.Get<PlaybackSessionService>();
        _notifyEditors = notifyEditors;
        Quick = quick;
    }

    internal void SetDialogOpen(bool open)
    {
        if (open)
        {
            if (Quick) RefreshTargets(_latestEntry, followNow: true);
            else RefreshValues();
        }
        _dialogOpen = open;
        EndPresetEdit();
        _draft = ProfileDraft.Empty;
        if (!open)
        {
            try { _session.PreviewProfiles(ProfileDraft.Empty); }
            catch (Exception ex) { NotifyFailure(ex); }
        }
        if (!open && (Quick || _latestEntry != _currentEntry)) RefreshTargets(_latestEntry, followNow: Quick);
        _notifyEditors();
    }

    public void RefreshTargets(PlaylistEntryId? current, bool followNow = false)
    {
        _latestEntry = current;
        // An open mixer keeps the song the user chose, even after the queue advances.
        if (_dialogOpen && !followNow) current = _currentEntry;
        var changed = !_initialized || current != _currentEntry;
        _currentEntry = current;
        _reading = true;
        try
        {
            var follow = Quick || (!_manualTarget && current is not null);
            var listId = follow ? current?.PlaylistId : SelectedPlaylist?.Id;
            var songId = follow ? current?.ItemId : SelectedSong?.Id;
            Playlists = _context.Playlists.Select(p => new Target(p.Id, p.Name)).ToArray();
            SelectedPlaylist = Playlists.FirstOrDefault(p => p.Id == listId) ?? (!Quick && listId is null ? Playlists.FirstOrDefault() : null);
            LoadSongs(songId);
            if (followNow || !_initialized || (follow && changed && (Quick || !_manualScope)))
                ScopeIndex = HasSongProfile ? 2 : HasListProfile ? 1 : 0;
            _initialized = true;
        }
        finally { _reading = false; }
        RefreshValues();
    }

    private void LoadSongs(Guid? songId)
    {
        _playlist = _context.Playlists.FirstOrDefault(p => p.Id == SelectedPlaylist?.Id);
        Songs = _playlist?.Items.OrderBy(i => FractionalPlaylistOrderingService.Parse(i.SortKey)).ThenBy(i => i.Id)
            .Select((item, index) => new Target(item.Id, $"{index + 1}. {item.Track.Title}")).ToArray() ?? [];
        SelectedSong = Songs.FirstOrDefault(i => i.Id == songId) ?? (!Quick && songId is null ? Songs.FirstOrDefault() : null);
        _item = _playlist?.Items.FirstOrDefault(i => i.Id == SelectedSong?.Id);
        var index = ScopeIndex;
        var hasSongs = Quick ? _item is not null : _context.Playlists.Any(list => list.Items.Count > 0);
        var hasPlaylists = Quick ? _playlist is not null : Playlists.Count > 0;
        var scopeCount = hasSongs ? 3 : hasPlaylists ? 2 : 1;
        Scopes = new[] { _context.Text[LanguageManager.Keys.ProfileGlobal], _context.Text[LanguageManager.Keys.ProfilePlaylist],
            _context.Text[LanguageManager.Keys.ProfileSong] }.Take(scopeCount).ToArray();
        ScopeIndex = Math.Clamp(index, 0, Scopes.Count - 1);
    }

    partial void OnSelectedPlaylistChanged(Target? value)
    {
        if (_reading || value is null) return;
        _manualTarget = true;
        _reading = true;
        try { LoadSongs(null); }
        finally { _reading = false; }
        RefreshValues();
    }

    partial void OnSelectedSongChanged(Target? value)
    {
        if (_reading || value is null) return;
        _manualTarget = true;
        _item = _playlist?.Items.FirstOrDefault(i => i.Id == value.Id);
        RefreshValues();
    }

    partial void OnScopeIndexChanged(int value)
    {
        if (_reading || value < 0 || !_initialized) return;
        _manualScope = true;
        RefreshValues();
    }

    internal void RefreshValues()
    {
        if (!_initialized) return;
        _reading = true;
        try
        {
            var prefs = _settings.Get<DecodePreferences>();
            EffectsEnabled = _draft.EffectsEnabled ?? prefs.EffectsEnabled;
            _profile = _draft.Resolve(prefs.Global, ScopeIndex >= 1 ? _playlist : null, ScopeIndex == 2 ? _item : null).Profile;
            RefreshMixer(prefs);
            Speed = EffectsEnabled ? (decimal)_profile.Speed : 1m;
            OnPropertyChanged(nameof(CurveGains));
            if (!_dialogOpen) _custom = prefs.Presets;
            if (!_dialogOpen || Presets.Count == 0) RebuildPresets();
            MatchPreset();
            foreach (var property in new[] { nameof(ShowPlaylist), nameof(ShowSong), nameof(ShowQuickTarget),
                         nameof(ScopeHint), nameof(EditImpactHint), nameof(HasOverride), nameof(CanCreateOverride), nameof(CanFollowPlayback), nameof(TargetName),
                         nameof(SupportsLiveProfile), nameof(CanEditProfile), nameof(CanEditPreset) }) OnPropertyChanged(property);
        }
        finally { _reading = false; }
    }

    // Keep the original gain vectors stable. Existing profiles identify their preset by matching gains.
    internal static IReadOnlyList<Preset> BuiltInPresets(LocalizationService text) =>
    [
        new(text[LanguageManager.Keys.EqFlat], DecodeProfile.Flat),
        new(text[LanguageManager.Keys.EqBass], [4, 4, 3.5, 3, 2, 1, 0, 0, 0, 0, 0, 0, 0, 0, 0]),
        new(text[LanguageManager.Keys.EqVocal], [-2, -2, -2, -1.5, -1, -1, 0, 1, 1.5, 2, 2.5, 2, 1, 0, 0]),
        new(text[LanguageManager.Keys.EqBright], [0, 0, 0, 0, 0, 0, 0, 0, 0, 0.5, 1, 2, 2.5, 3, 3]),
        new(text[LanguageManager.Keys.EqWarm], [-0.5, 0, 0.5, 1, 1.5, 1.5, 1, 0.5, 0, 0, -0.5, -1, -1, -0.5, 0]),
        new(text[LanguageManager.Keys.EqSoftTreble], [0, 0, 0, 0, 0, 0, 0, 0, 0, -0.5, -1, -2, -3, -2, -1]),
        new(text[LanguageManager.Keys.EqBassCut], [-4, -3.5, -3, -2.5, -2, -1, 0, 0, 0, 0, 0, 0, 0, 0, 0]),
        new(text[LanguageManager.Keys.EqPop], [0, 0.5, 1, 1.5, 0.5, -0.5, -1, -0.5, 0.5, 1, 1.5, 1, 0, 1, 1]),
        new(text[LanguageManager.Keys.EqRock], [-1, 0.5, 2, 2.5, 1, -1, -1.5, -0.5, 0, 1, 2, 1.5, 0.5, 0, -0.5]),
        new(text[LanguageManager.Keys.EqElectronic], [2, 3, 2.5, 1.5, 0, -1, -1.5, -1, -0.5, 0, 0.5, 1.5, 2, 2, 1]),
        new(text[LanguageManager.Keys.EqAcoustic], [-1.5, -1, -0.5, 0, 0.5, 1, 0.5, -0.5, -0.5, 0.5, 1, 1.5, 0.5, 0, 1]),
        new(text[LanguageManager.Keys.EqSpeech], [-5, -5, -4, -2, -0.5, -1, -1.5, -0.5, 1, 2, 2, 1, -1, -1.5, -2]),
    ];

    private void RebuildPresets()
    {
        var builtIns = BuiltInPresets(_context.Text);
        // An existing user preset can share a name with a new or translated built-in.
        var names = builtIns.Select(p => p.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        Presets =
        [
            .. builtIns,
            .. _custom.Select(p => new Preset(p.Name, p.Gains, true,
                names.Contains(p.Name) ? $"{p.Name} · {_context.Text[LanguageManager.Keys.EqCustom]}" : null)
                { Parametric = p.Parametric, Bands = p.Bands })
        ];
    }

    private void MatchPreset()
    {
        if (SelectedPreset is { } selected && Presets.Contains(selected) && selected.Matches(_profile)) return;
        SelectedPreset = Presets.FirstOrDefault(p => p.Matches(_profile));
    }

    partial void OnEffectsEnabledChanged(bool value)
    {
        if (_reading || !_dialogOpen) return;
        Preview(_draft with { EffectsEnabled = value });
    }

    partial void OnSpeedChanged(decimal? value)
    {
        if (value is >= 0.5m and <= 2m) Write(_profile with { Speed = (double)value });
    }

    partial void OnSelectedPresetChanged(Preset? value)
    {
        if (value != null) Write(value.Parametric
            ? _profile with { Parametric = true, Bands = value.Bands }
            : _profile with { Parametric = false, Gains = value.Gains });
        OnPropertyChanged(nameof(CanEditPreset));
    }

    [RelayCommand]
    private void FollowPlayback()
    {
        _manualTarget = false;
        _manualScope = false;
        RefreshTargets(_latestEntry, followNow: true);
    }

    [RelayCommand]
    private void CreateOverride()
    {
        if (CanCreateOverride) Write(_profile);
    }

    [RelayCommand]
    private void Inherit() => Write(null);

    private void Write(DecodeProfile? profile)
    {
        if (_reading || !_dialogOpen || !CanEditProfile || ScopeIndex < 0) return;
        Preview(_draft.WithProfile(ScopeIndex >= 1 ? _playlist?.Id : null, ScopeIndex == 2 ? _item?.Id : null, profile));
    }

    private void Preview(ProfileDraft next)
    {
        try
        {
            _session.PreviewProfiles(next);
            _draft = next;
        }
        catch (Exception ex) { NotifyFailure(ex); }
        RefreshValues();
    }

    [RelayCommand]
    private void AddPreset() => BeginPresetEdit(null);

    [RelayCommand]
    private void EditPreset()
    {
        if (SelectedPreset is { Custom: true } preset) BeginPresetEdit(preset.Name);
    }

    private void BeginPresetEdit(string? name)
    {
        _beforePresetEdit = _draft;
        _originalCurve = _profile;
        _editingName = name;
        PresetName = name ?? "";
        Error = null;
        EditingPreset = true;
    }

    [RelayCommand]
    private void CancelPresetEdit()
    {
        var restored = _profile with
        {
            Parametric = _originalCurve.Parametric, Gains = _originalCurve.Gains, Bands = _originalCurve.Bands
        };
        if (restored == _originalCurve) Preview(_beforePresetEdit with
        {
            Corrections = _draft.Corrections, EffectsEnabled = _draft.EffectsEnabled
        });
        else Write(restored);
        EndPresetEdit();
    }

    private void EndPresetEdit()
    {
        _beforePresetEdit = ProfileDraft.Empty;
        EditingPreset = false;
        Error = null;
        _editingName = null;
        PresetName = "";
    }

    [RelayCommand]
    private void SavePreset()
    {
        var name = PresetName.Trim();
        if (name.Length == 0 || !string.Equals(name, _editingName, StringComparison.OrdinalIgnoreCase) &&
            Presets.Any(p => string.Equals(name, p.Name, StringComparison.OrdinalIgnoreCase)))
        {
            Error = _context.Text[LanguageManager.Keys.EqNameRequired];
            return;
        }
        var preset = new EqualizerPreset(name, Parametric ? DecodeProfile.Flat : CurveGains)
            { Parametric = Parametric, Bands = ParametricBands };
        _custom = _editingName is null ? _custom.Add(preset) :
            _custom.Replace(_custom.First(p => p.Name == _editingName), preset);
        EndPresetEdit();
        RefreshPresets(name);
    }

    [RelayCommand]
    private void DeletePreset()
    {
        if (SelectedPreset is not { Custom: true } preset) return;
        _custom = _custom.RemoveAll(p => p.Name == preset.Name);
        RefreshPresets(null);
    }

    private void RefreshPresets(string? name)
    {
        _reading = true;
        try
        {
            RebuildPresets();
            SelectedPreset = Presets.FirstOrDefault(p => p.Custom && p.Name == name);
            MatchPreset();
        }
        finally { _reading = false; }
        _notifyEditors();
    }

    internal async Task<bool> CommitAsync()
    {
        if (EditingPreset) SavePreset();
        if (EditingPreset) return false;
        try
        {
            await _session.SaveProfilesAsync(_draft, _custom);
            return true;
        }
        catch (Exception exception)
        {
            NotifyFailure(exception);
            return false;
        }
    }

    private void NotifyFailure(Exception exception)
    {
        var notifications = _dialogOpen ? EqualizerNotifications : _context.Notifications;
        notifications.Show(_context.Text.Format(LanguageManager.Keys.OperationFailed, exception.Message),
            NotificationLevel.Error);
    }

    public sealed record Target(Guid Id, string Name) { public override string ToString() => Name; }
    public sealed record Preset(string Name, ImmutableArray<double> Gains, bool Custom = false, string? DisplayName = null)
    {
        public bool Parametric { get; init; }
        public ImmutableArray<EqBand> Bands { get; init; } = [];
        public bool Matches(DecodeProfile profile) => Parametric == profile.Parametric &&
            (Parametric ? Bands.SequenceEqual(profile.Bands) : Gains.SequenceEqual(profile.Gains));

        public override string ToString() => DisplayName ?? Name;
    }
}
