using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LemonNeo.Core.Music;
using LemonNeo.Desktop.Services;

namespace LemonNeo.Desktop.ViewModels.Metadata;

public sealed partial class TrackEditorViewModel : ObservableObject
{
    private readonly LocalizationService _text;
    private readonly ObservableCollection<ExternalMusicIdentity> _identities = [];
    [ObservableProperty] private string _album = "";
    [ObservableProperty] private string _artists = "";
    [ObservableProperty] private string _artworkUri = "";
    [ObservableProperty] private string _durationSeconds = "";
    [ObservableProperty] private string _providerId = "";
    private Track _snapshot;
    [ObservableProperty] private string _title = "";
    [ObservableProperty] private string _trackId = "";

    public TrackEditorViewModel(Track track, LocalizationService text, Guid? playlistId = null, Guid? itemId = null,
        bool isNew = false)
    {
        _snapshot = track;
        _text = text;
        ExternalIdentities = new(_identities);
        PlaylistId = playlistId;
        ItemId = itemId;
        IsNew = isNew;
        _identities.CollectionChanged += (_, _) => OnPropertyChanged(nameof(PreferredLyricsSource));
        Apply(track);
    }

    public Guid? PlaylistId { get; private set; }
    public Guid? ItemId { get; private set; }
    public bool IsNew { get; }
    public bool CanUpdate => PlaylistId is not null && ItemId is not null;
    public bool HasMatchedMetadata { get; private set; }
    public string ItemIdentity => ItemId?.ToString() ?? "—";
    public ReadOnlyObservableCollection<ExternalMusicIdentity> ExternalIdentities { get; }

    public string PreferredLyricsSource => _snapshot.PreferredLyricsId is { } id &&
        (_identities.Any(g => g.Ids.Any(i => MusicCacheIdentity.Normalize(i) == MusicCacheIdentity.Normalize(id))) ||
         MusicCacheIdentity.Normalize(MusicCacheIdentity.FromTrackId(_snapshot.Id)) == MusicCacheIdentity.Normalize(id))
        ? $"{id.Namespace}  ·  {id.Kind}  ·  #{id.Value}"
        : _text[LanguageManager.Keys.LyricsAutomaticSource];

    public void Apply(Track track)
    {
        HasMatchedMetadata = false;
        _snapshot = track;
        Title = track.Title;
        Artists = string.Join("; ", track.Artists.Select(a => a.Name));
        Album = track.Album?.Title ?? "";
        DurationSeconds = track.Duration?.TotalSeconds.ToString("0.#######", _text.Culture) ?? "";
        ArtworkUri = track.ArtworkUri?.ToString() ?? "";
        ProviderId = track.Id.ProviderId;
        TrackId = track.Id.RemoteId;
        _identities.Clear();
        AddExternalIdentities(track.ExternalIdentities);
    }

    public void ApplyMetadata(Track track)
    {
        HasMatchedMetadata = true;
        _snapshot = _snapshot with { Artists = track.Artists, Album = track.Album };
        Title = track.Title;
        Artists = string.Join("; ", track.Artists.Select(artist => artist.Name));
        Album = track.Album?.Title ?? "";
        DurationSeconds = track.Duration?.TotalSeconds.ToString("0.#######", _text.Culture) ?? "";
        if (track.ArtworkUri is not null) ArtworkUri = track.ArtworkUri.ToString();
    }

    public int AddExternalIdentities(IEnumerable<ExternalMusicIdentity> identities)
    {
        var before = _identities.Count;
        foreach (var identity in identities)
            if (!_identities.Contains(identity)) _identities.Add(identity);
        return _identities.Count - before;
    }

    [RelayCommand]
    private void RemoveExternalIdentity(ExternalMusicIdentity identity) => _identities.Remove(identity);

    internal void AttachItem(Guid playlistId, Guid itemId)
    {
        PlaylistId = playlistId;
        ItemId = itemId;
        OnPropertyChanged(nameof(PlaylistId));
        OnPropertyChanged(nameof(ItemId));
        OnPropertyChanged(nameof(ItemIdentity));
        OnPropertyChanged(nameof(CanUpdate));
    }

    public Track Build()
    {
        if (string.IsNullOrWhiteSpace(Title) || string.IsNullOrWhiteSpace(ProviderId) ||
            string.IsNullOrWhiteSpace(TrackId))
            throw new ArgumentException(_text[LanguageManager.Keys.TrackFieldsRequired]);
        TimeSpan? duration = null;
        if (!string.IsNullOrWhiteSpace(DurationSeconds))
        {
            if (!(double.TryParse(DurationSeconds, NumberStyles.Float, _text.Culture, out var seconds) ||
                  double.TryParse(DurationSeconds, NumberStyles.Float, CultureInfo.InvariantCulture, out seconds)) ||
                !double.IsFinite(seconds) || seconds < 0 || seconds >= TimeSpan.MaxValue.TotalSeconds)
                throw new ArgumentException(_text[LanguageManager.Keys.DurationInvalid]);
            duration = TimeSpan.FromSeconds(seconds);
        }

        Uri? artwork = null;
        if (!string.IsNullOrWhiteSpace(ArtworkUri) && !Uri.TryCreate(ArtworkUri.Trim(), UriKind.Absolute, out artwork))
            throw new ArgumentException(_text[LanguageManager.Keys.ArtworkInvalid]);

        return _snapshot with
        {
            Id = new MusicItemId(ProviderId.Trim(), TrackId.Trim()), Title = Title.Trim(),
            Artists = Artists.Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
                .Select(name => _snapshot.Artists.FirstOrDefault(a => a.Name == name) ?? new ArtistRef { Name = name })
                .ToArray(),
            Album = string.IsNullOrWhiteSpace(Album) ? null :
            _snapshot.Album?.Title == Album.Trim() ? _snapshot.Album : new AlbumRef { Title = Album.Trim() },
            Duration = duration, ArtworkUri = artwork, ExternalIdentities = _identities
        };
    }
}
