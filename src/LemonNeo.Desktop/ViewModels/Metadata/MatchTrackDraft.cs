using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LemonNeo.Application.Providers;
using LemonNeo.Core.Music;
using LemonNeo.Desktop.Services;
using LemonNeo.Desktop.ViewModels.Shared;

namespace LemonNeo.Desktop.ViewModels.Metadata;

public sealed class MatchChoice(MetadataMatch? match, LocalizationService text, ArtworkService? loader)
{
    public MetadataMatch? Match => match;
    public ArtworkService? Loader => loader;
    public Uri? Cover => match?.Track.ArtworkUri;
    public bool HasTrack => match is not null;
    public string Score => match?.Confidence.ToString("P0", text.Culture) ?? "";
    public string Title => match is null ? text["MatchIgnore"] :
        $"{match.Track.Title}  ·  {string.Join(" / ", match.Track.Artists.Select(a => a.Name))}";
    public string Details => match is null ? "" : string.Join("  ·  ", new[]
    {
        match.Track.Album?.Title,
        match.Track.Duration is { } length ? TrackRow.FormatTime(length) : null,
        match.Track.Id.RemoteId
    }.Where(value => !string.IsNullOrWhiteSpace(value)));
    public string Hint => match is null ? Title : $"{Title}\n{Details}\n" +
        string.Join("\n", match.Track.ExternalIds.Select(id => $"{id.Namespace} / {id.Kind}   {id.Value}"));
}

public sealed class MatchPlatform : ObservableObject
{
    private readonly Action _changed;
    private MatchChoice _selection;

    public MatchPlatform(string ns, MetadataMatch[] matches, bool existing, LocalizationService text,
        ArtworkService? loader, Action changed)
    {
        Namespace = ns;
        _changed = changed;
        Choices = [new MatchChoice(null, text, loader), .. matches.Select(m => new MatchChoice(m, text, loader))];
        _selection = Choices.FirstOrDefault(c => c.Match?.Confidence >= MetadataService.BatchThreshold) ?? Choices[0];
        Status = existing ? text["MatchHasId"] : matches.Length == 0 ? text["NoMatchesYet"] :
            text.Format("MatchCandidates", matches.Length);
    }

    public string Namespace { get; }
    public string Status { get; }
    public bool HasChoices => Choices.Length > 1;
    public MatchChoice[] Choices { get; }
    public MatchChoice Selection
    {
        get => _selection;
        set { if (value is not null && SetProperty(ref _selection, value)) _changed(); }
    }
}

public sealed class MatchField(string label, string original, string suggestion, Action changed, bool identifier = false) : ObservableObject
{
    private readonly string _suggestion = suggestion;
    private string _value = suggestion;
    public string Label => label;
    public int LabelSpan => identifier ? 2 : 1;
    public bool ShowBefore => !identifier;
    public string Before => original.Length == 0 ? "—" : original;
    public bool Changed => original != Value;
    public bool Edited => _suggestion != Value;
    public string Value
    {
        get => _value;
        set
        {
            if (!SetProperty(ref _value, value ?? "")) return;
            OnPropertyChanged(nameof(Changed));
            changed();
        }
    }
}

// A draft belongs to one playlist occurrence. Changing a candidate never touches the library.
public sealed class MatchTrackDraft : ObservableObject
{
    private readonly LocalizationService _text;
    private readonly Action _changed;
    private readonly Track _original;
    private Track _suggestion;
    private bool _included = true;
    private MetadataLookupResult? _result;
    private string[] _targets = [];
    private MatchField[] _fields = [];
    private MatchField[] _ids = [];

    public MatchTrackDraft(Guid itemId, Track track, LocalizationService text, ArtworkService? loader, Action changed)
    {
        ItemId = itemId;
        _original = _suggestion = track;
        _text = text;
        _changed = changed;
        Loader = loader;
        ResetCommand = new RelayCommand(Reset);
    }

    public Guid ItemId { get; }
    public Track Original => _original;
    public ArtworkService? Loader { get; }
    public Uri? Cover => _suggestion.ArtworkUri;
    public string Artists => string.Join(" / ", Original.Artists.Select(a => a.Name));
    public IReadOnlyList<MatchPlatform> Platforms { get; private set; } = [];
    public IReadOnlyList<MatchField> Fields => _fields;
    public IReadOnlyList<MatchField> AddedIds => _ids;
    private static string IdLabel(ExternalMusicId id) => string.IsNullOrWhiteSpace(id.Kind) ? id.Namespace : $"{id.Namespace} / {id.Kind}";
    public bool HasExistingIds => Original.ExternalIds.Count > 0;
    public string ExistingIds => string.Join("\n", Original.ExternalIds.Select(id => $"{IdLabel(id)}    {id.Value}"));
    public bool HasIds => _ids.Length > 0 || Original.ExternalIds.Count > 0;
    public string Errors => _result is null ? "" :
        string.Join("\n", _result.SourceErrors.Select(e => $"{e.Key} · {e.Value}"));
    public bool HasErrors => _result?.SourceErrors.Count > 0;
    public bool Ready => _result is not null;
    private MusicItemId? AlbumId => _fields.Length == 0 || !_fields[2].Edited ||
        _fields[2].Value.Trim() == _suggestion.Album?.Title ? _suggestion.Album?.Id : null;
    public bool HasAlbumIdChange => AlbumId != Original.Album?.Id;
    public string AlbumIdChange => $"{_text["MatchReleaseId"]}    {Original.Album?.Id?.ToString() ?? "—"}   →   {AlbumId?.ToString() ?? "—"}";
    public bool HasChanges { get; private set; }
    public bool Included
    {
        get => _included && HasChanges;
        set { if (HasChanges && SetProperty(ref _included, value)) _changed(); }
    }
    public string Status => !Ready ? "" : HasChanges ? _text["MatchPending"] :
        _targets.All(ns => MetadataService.HasPlatformId(Original, ns)) ? _text["MatchHasId"] :
        HasErrors ? _text["MatchError"] : Platforms.Any(p => p.Selection.HasTrack) ?
            _text["MatchUnchanged"] : _text["MatchFailed"];
    public string BestSource => Platforms.Select(p => p.Selection.Match).OfType<MetadataMatch>()
        .OrderByDescending(m => m.Confidence).ThenBy(m => m.SourceNamespace, StringComparer.OrdinalIgnoreCase)
        .FirstOrDefault()?.SourceNamespace ?? "";
    public string SourceLabel => BestSource.Length > 0 ? _text.Format("MatchSuggestedBy", BestSource) : _text["MatchResults"];
    public IRelayCommand ResetCommand { get; }

    public void SetResults(string[] targets, MetadataLookupResult result)
    {
        _targets = targets;
        _result = result;
        Reset();
        OnPropertyChanged(nameof(Ready));
        OnPropertyChanged(nameof(Errors));
        OnPropertyChanged(nameof(HasErrors));
    }

    private void Reset()
    {
        if (_result is null) return;
        Platforms = _targets.Select(ns => new MatchPlatform(ns,
            _result.Matches.Where(m => ns.Equals(m.SourceNamespace, StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(m => m.Confidence).ToArray(),
            MetadataService.HasPlatformId(Original, ns), _text, Loader, () => Rebuild(true))).ToArray();
        OnPropertyChanged(nameof(Platforms));
        Rebuild(false);
    }

    private string[] Values(Track t) =>
    [
        t.Title, string.Join("; ", t.Artists.Select(a => a.Name)), t.Album?.Title ?? "",
        t.Duration?.TotalSeconds.ToString("0.#######", _text.Culture) ?? "", t.ArtworkUri?.ToString() ?? ""
    ];

    private void Rebuild(bool preserveEdits)
    {
        var chosen = Platforms.Select(p => p.Selection.Match).OfType<MetadataMatch>();
        var previous = _suggestion;
        _suggestion = MetadataService.FillMissing(Original, chosen);
        var before = Values(Original);
        var after = Values(_suggestion);
        string[] labels = ["TrackTitle", "ArtistsLabel", "AlbumLabel", "DurationSecondsLabel", "ArtworkUriLabel"];
        _fields = labels.Select((key, i) =>
        {
            var field = new MatchField(_text[key], before[i], after[i], NotifyDraft);
            if (preserveEdits && _fields[i].Edited) field.Value = _fields[i].Value;
            return field;
        }).ToArray();
        var oldIds = previous.ExternalIds.Skip(Original.ExternalIds.Count).Zip(_ids).ToArray();
        _ids = _suggestion.ExternalIds.Skip(Original.ExternalIds.Count).Select(id =>
            preserveEdits && oldIds.FirstOrDefault(pair => pair.First == id).Second is { } retained
                ? retained : new MatchField(IdLabel(id), "", id.Value, NotifyDraft, identifier: true)).ToArray();
        OnPropertyChanged(nameof(Fields));
        OnPropertyChanged(nameof(AddedIds));
        OnPropertyChanged(nameof(HasIds));
        OnPropertyChanged(nameof(Cover));
        OnPropertyChanged(nameof(SourceLabel));
        NotifyDraft();
    }

    private void NotifyDraft()
    {
        HasChanges = _fields.Any(f => f.Changed) || _ids.Any(f => f.Changed) || HasAlbumIdChange;
        OnPropertyChanged(nameof(AlbumIdChange));
        OnPropertyChanged(nameof(HasAlbumIdChange));
        OnPropertyChanged(nameof(HasChanges));
        OnPropertyChanged(nameof(Included));
        OnPropertyChanged(nameof(Status));
        _changed();
    }

    public Track Build()
    {
        if (!HasChanges) return Original;
        var track = _suggestion;
        if (_fields.Any(f => f.Edited))
        {
            var editor = new TrackEditorViewModel(track, _text)
            {
                Title = _fields[0].Value, Artists = _fields[1].Value, Album = _fields[2].Value,
                DurationSeconds = _fields[3].Value, ArtworkUri = _fields[4].Edited ? _fields[4].Value : ""
            };
            // Only explicitly edited fields may replace original values or their linked IDs.
            var edited = editor.Build();
            track = track with
            {
                Title = _fields[0].Edited ? edited.Title : track.Title,
                Artists = _fields[1].Edited ? edited.Artists : track.Artists,
                Album = _fields[2].Edited ? edited.Album : track.Album,
                Duration = _fields[3].Edited ? edited.Duration : track.Duration,
                ArtworkUri = _fields[4].Edited ? edited.ArtworkUri : track.ArtworkUri
            };
        }
        var groups = Original.ExternalIdentities.ToList();
        var index = 0;
        foreach (var group in track.ExternalIdentities.Skip(Original.ExternalIdentities.Count))
        {
            var ids = group.Ids.Select(id => id with { Value = _ids[index++].Value.Trim() })
                .Where(id => id.Value.Length != 0).ToArray();
            if (ids.Length > 0) groups.Add(new ExternalMusicIdentity(ids));
        }
        return track with { ExternalIdentities = groups };
    }
}
