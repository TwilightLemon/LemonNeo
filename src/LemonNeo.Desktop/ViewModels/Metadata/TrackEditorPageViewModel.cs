using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LemonNeo.Abstractions.Providers;
using LemonNeo.Application.Library;
using LemonNeo.Application.Lyrics;
using LemonNeo.Application.Playback;
using LemonNeo.Application.Providers;
using LemonNeo.Core.Library;
using LemonNeo.Core.Music;
using LemonNeo.Core.Playback;
using LemonNeo.Desktop.Services;
using LemonNeo.Desktop.ViewModels.Playback;
using LemonNeo.Desktop.ViewModels.Shared;
using CoreLyrics = LemonNeo.Core.Lyrics.Lyrics;

namespace LemonNeo.Desktop.ViewModels.Metadata;

public sealed partial class TrackEditorPageViewModel : PageViewModel
{
    private readonly DesktopNavigation Navigation;
    private readonly IProviderRegistry _providers;
    private LyricsLookupResult? _inspectedLyrics;
    [ObservableProperty] private string _inspectionMessages = "";
    [ObservableProperty] private string _lyricsDetails = "";
    [ObservableProperty] private string _metadataSearchQuery = "";
    [ObservableProperty] private PlaybackSourceRow? _selectedSource;
    private Track? _sourceTrack;
    private Playlist? _targetPlaylist;

    public TrackEditorPageViewModel(DesktopContext context, DesktopNavigation navigation, PlaybackViewModel playback,
        TrackRow? row, bool isNew = false) : base(context, DesktopRoutes.Editor)
    {
        Navigation = navigation;
        _providers = _host.Get<IProviderRegistry>();
        Editor = row is null
            ? null
            : new TrackEditorViewModel(row.Track, _text, row.PlaylistId, row.PlaylistItemId, isNew);
        _targetPlaylist = EditablePlaylists.FirstOrDefault();
        CloseEditorCommand = new AsyncRelayCommand(Navigation.GoBackAsync);
        SaveEditorCommand = new AsyncRelayCommand(SaveEditorAsync);
        MetadataCommand = new AsyncRelayCommand(InspectMetadataAsync, () => CanFindMetadata);
        UseTrackSearchQueryCommand = new RelayCommand(UseTrackSearchQuery, () => CanInteract && Editor is not null);
        ReplaceMatchMetadataCommand = new RelayCommand<MetadataMatchRow>(row =>
        {
            if (!CanUseMetadataMatch(row) || string.IsNullOrWhiteSpace(row!.Match.Track.Title)) return;
            Editor!.ApplyMetadata(row!.Match.Track);
            Notify(NotificationLevel.Success, LanguageManager.Keys.MetadataApplied);
        }, row => CanUseMetadataMatch(row) && !string.IsNullOrWhiteSpace(row!.Match.Track.Title));
        AddMatchExternalIdsCommand = new RelayCommand<MetadataMatchRow>(row =>
        {
            if (!CanUseMetadataMatch(row)) return;
            var added = Editor!.AddExternalIdentities(row!.Match.Track.ExternalIdentities);
            Notify(NotificationLevel.Success, LanguageManager.Keys.MetadataIdsAdded, added);
        }, row => CanUseMetadataMatch(row) && row!.Match.Track.ExternalIdentities.Count > 0);
        MetadataSources = _host.Get<MetadataService>().GetSources(_host.Get<IPlaybackSourceProviderRegistry>())
            .Select(source => new MetadataSourceOption(source.Namespace, source.Selected, _providers)).ToArray();
        foreach (var source in MetadataSources) source.PropertyChanged += OnMetadataSourceChanged;
        UseTrackSearchQuery();
        LyricsDetailsCommand = new AsyncRelayCommand(InspectLyricsAsync);
        SourcesCommand = new AsyncRelayCommand(InspectSourcesAsync);
        PlaySourceCommand = new AsyncRelayCommand(() => SelectedSource is { } source && _sourceTrack is { } track
            ? playback.ExecutePlaybackAsync(ct =>
                _host.Get<PlaybackSessionService>().PlaySourceAsync(new PlaybackQueueItem
                {
                    Track = track,
                    PlaylistEntry = Editor is { PlaylistId: { } list, ItemId: { } item }
                        ? new PlaylistEntryId(list, item) : row?.PlaybackEntry
                }, source.Candidate, ct))
            : Task.CompletedTask);
        Context.LibraryChanged += OnLibraryChanged;
    }

    public TrackEditorViewModel? Editor { get; }
    public ObservableCollection<Playlist> Playlists => Context.Playlists;
    public bool IsSourceReadOnly => Editor?.PlaylistId is { } id && _host.Get<PlaylistService>().IsReadOnly(id);
    public bool CanEditDetails => CanInteract && !IsSourceReadOnly;

    public Playlist? TargetPlaylist
    {
        get => _targetPlaylist;
        set
        {
            if (SetProperty(ref _targetPlaylist, value)) RaiseInteractionProperties();
        }
    }

    public bool CanSaveEditor => CanInteract && Editor is { } editor &&
                                 (editor.PlaylistId ?? TargetPlaylist?.Id) is { } id &&
                                 (editor.ItemId is not null || !_host.Get<PlaylistService>().IsReadOnly(id));

    public bool EditorNeedsPlaylist => Editor is { PlaylistId: null };
    public IReadOnlyList<MetadataSourceOption> MetadataSources { get; }
    public bool HasMetadataSources => MetadataSources.Count > 0;

    public bool CanFindMetadata => CanInteract && Editor is not null && !string.IsNullOrWhiteSpace(MetadataSearchQuery)
                                   && MetadataSources.Any(source => source.IsSelected);

    public ObservableCollection<MetadataMatchRow> MetadataMatches { get; } = [];
    public ObservableCollection<PlaybackSourceRow> DiscoveredSources { get; } = [];
    public AsyncRelayCommand CloseEditorCommand { get; }
    public AsyncRelayCommand SaveEditorCommand { get; }
    public AsyncRelayCommand MetadataCommand { get; }
    public RelayCommand UseTrackSearchQueryCommand { get; }
    public RelayCommand<MetadataMatchRow> ReplaceMatchMetadataCommand { get; }
    public RelayCommand<MetadataMatchRow> AddMatchExternalIdsCommand { get; }
    public AsyncRelayCommand LyricsDetailsCommand { get; }
    public AsyncRelayCommand SourcesCommand { get; }
    public AsyncRelayCommand PlaySourceCommand { get; }

    public Task SaveEditorAsync()
    {
        if (!CanSaveEditor || Editor is not { } editor) return Task.CompletedTask;
        var destination = editor.PlaylistId ?? TargetPlaylist!.Id;
        return ExecuteAsync(async ct =>
        {
            var track = editor.Build();
            var service = _host.Get<PlaylistService>();
            if (editor.ItemId is { } itemId)
            {
                if (!service.IsReadOnly(destination)) service.UpdateTrack(destination, itemId, track);
                else if (editor.HasMatchedMetadata) service.UpdateMetadata(destination, itemId, track);
                else service.UpdateExternalIdentities(destination, itemId, track.ExternalIdentities);
            }
            else editor.AttachItem(destination, service.Add(destination, track).Id);
            await _host.Get<LibraryService>().SaveAsync(ct);
            // Stay in the editor on validation or persistence failure.
            Context.RefreshLibrary();
            if (ReferenceEquals(Navigation.Current, this)) await Navigation.GoBackAsync();
            Notify(NotificationLevel.Success, LanguageManager.Keys.LibrarySaved);
        });
    }

    private Track GetInspectionTrack()
    {
        return Editor?.Build() ??
               throw new ArgumentException(_text[LanguageManager.Keys.SelectTrackFirst]);
    }

    private static string FormatErrors(IEnumerable<KeyValuePair<string, string>> errors)
    {
        return string.Join(Environment.NewLine, errors.Select(e => $"{e.Key}: {e.Value}"));
    }

    private bool CanUseMetadataMatch(MetadataMatchRow? row)
    {
        return CanInteract && Editor is not null && row is not null
               && MetadataMatches.Any(candidate => ReferenceEquals(candidate, row));
    }

    private void UseTrackSearchQuery()
    {
        MetadataSearchQuery = Editor is { } editor ? MetadataService.GetTrackSearchKeyword(editor.SearchTrack()) : "";
    }

    partial void OnMetadataSearchQueryChanged(string value)
    {
        RefreshMetadataCommands();
    }

    private void OnMetadataSourceChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName == nameof(MetadataSourceOption.IsSelected)) RefreshMetadataCommands();
    }

    private void RefreshMetadataCommands()
    {
        OnPropertyChanged(nameof(CanFindMetadata));
        MetadataCommand?.NotifyCanExecuteChanged();
        UseTrackSearchQueryCommand?.NotifyCanExecuteChanged();
        ReplaceMatchMetadataCommand?.NotifyCanExecuteChanged();
        AddMatchExternalIdsCommand?.NotifyCanExecuteChanged();
    }

    public Task InspectMetadataAsync()
    {
        return ExecuteAsync(async ct =>
        {
            var track = GetInspectionTrack();
            if (string.IsNullOrWhiteSpace(MetadataSearchQuery))
                throw new ArgumentException(_text[LanguageManager.Keys.SearchQueryRequired]);
            var targets = MetadataSources.Where(source => source.IsSelected).Select(source => source.Namespace)
                .ToArray();
            if (targets.Length == 0) throw new ArgumentException(_text[LanguageManager.Keys.SelectMetadataSources]);
            var query = MetadataSearchQuery.Trim();
            var result = await Task.Run(() => _host.Get<MetadataService>().LookupAsync(track, targets,
                20,
                0, cancellationToken: ct, searchKeyword: query), ct);
            ct.ThrowIfCancellationRequested();
            MetadataMatches.Clear();
            foreach (var match in result.Matches)
                MetadataMatches.Add(
                    new MetadataMatchRow(match, _text, _providers, ReplaceMatchMetadataCommand, AddMatchExternalIdsCommand)
                        { ArtworkLoader = _host.Get<ArtworkService>() });
            RefreshMetadataCommands();
            InspectionMessages = FormatErrors(result.SourceErrors);
            Notify(result.SourceErrors.Count > 0 ? NotificationLevel.Warning : NotificationLevel.Information,
                result.SourceErrors.Count > 0 ? LanguageManager.Keys.MetadataCompletedWithErrors : LanguageManager.Keys.MetadataCompleted,
                result.Matches.Count);
        });
    }

    public Task InspectLyricsAsync()
    {
        return ExecuteAsync(async ct =>
        {
            var track = GetInspectionTrack();
            var result = await Task.Run(() => _host.Get<LyricsService>().GetLyricsAsync(track, ct), ct);
            _inspectedLyrics = result;
            LyricsDetails = result.Lyrics is { } lyrics
                ? FormatLyricsDetails(lyrics, result.ProviderId)
                : _text[LanguageManager.Keys.NoLyrics];
            InspectionMessages = FormatErrors(result.ProviderErrors);
            if (result.ProviderErrors.Count > 0)
                Notify(NotificationLevel.Warning, LanguageManager.Keys.InspectionSourcesFailed);
        });
    }

    public Task InspectSourcesAsync()
    {
        return ExecuteAsync(async ct =>
        {
            DiscoveredSources.Clear();
            SelectedSource = null;
            _sourceTrack = null;
            var track = GetInspectionTrack();
            var request = _host.Get<PlaybackSessionService>().GetDefaultRequest();
            var result = await Task.Run(
                () => _host.Get<PlaybackSourceDiscoveryService>().InspectAsync(track, request, ct), ct);
            foreach (var candidate in result.Candidates)
                DiscoveredSources.Add(new PlaybackSourceRow(candidate, _text, _providers));
            _sourceTrack = track;
            SelectedSource = DiscoveredSources.FirstOrDefault();
            InspectionMessages = FormatErrors(result.ProviderErrors);
            Notify(result.ProviderErrors.Count > 0 ? NotificationLevel.Warning : NotificationLevel.Information,
                result.ProviderErrors.Count > 0 ? LanguageManager.Keys.SourcesCompletedWithErrors : LanguageManager.Keys.SourcesCompleted,
                result.Candidates.Count);
        });
    }

    private string FormatLyricsDetails(CoreLyrics lyrics, string? providerId)
    {
        var text = new StringBuilder(_text.Format(LanguageManager.Keys.LyricsDetailsSummary, providerId ?? "—", lyrics.Source ?? "—",
            _text[lyrics.IsSynchronized ? LanguageManager.Keys.Yes : LanguageManager.Keys.No],
            _text[lyrics.IsWordSynchronized ? LanguageManager.Keys.Yes : LanguageManager.Keys.No])).AppendLine();
        if (lyrics.SourceId is { } source) text.AppendLine($"{source.Namespace}:{source.Kind ?? "-"} = {source.Value}");
        if (lyrics.Lines is { Count: > 0 })
            foreach (var line in lyrics.Lines)
            {
                text.AppendLine($"{LyricTime(line.EffectiveStartTimeMs)}{line.Text}");
                if (line.Translations is not null)
                    foreach (var translation in line.Translations.Values)
                        text.AppendLine(translation);
                if (!string.IsNullOrWhiteSpace(line.Romanization)) text.AppendLine(line.Romanization);
            }
        else text.AppendLine(lyrics.Text);

        text.AppendLine().AppendLine(_text[LanguageManager.Keys.TranslationLabel]);
        if (lyrics.TranslationLines is { Count: > 0 })
            foreach (var line in lyrics.TranslationLines)
                text.AppendLine($"{LyricTime(line.EffectiveStartTimeMs)}{line.Text}");
        else if (!string.IsNullOrWhiteSpace(lyrics.Translation)) text.AppendLine(lyrics.Translation);
        text.AppendLine().AppendLine(_text[LanguageManager.Keys.RomanizationLabel]);
        if (lyrics.RomanizationLines is { Count: > 0 })
            foreach (var line in lyrics.RomanizationLines)
                text.AppendLine($"{LyricTime(line.StartTimeMs)}{line.Text}");
        else if (!string.IsNullOrWhiteSpace(lyrics.Romanization)) text.AppendLine(lyrics.Romanization);
        return text.ToString();
    }

    private static string LyricTime(int? milliseconds)
    {
        return milliseconds is { } time ? $"[{TimeSpan.FromMilliseconds(time):mm\\:ss\\.fff}] " : "";
    }

    private void OnLibraryChanged(object? sender, EventArgs args)
    {
        OnPropertyChanged(nameof(EditablePlaylists));
        TargetPlaylist = EditablePlaylists.FirstOrDefault(p => p.Id == TargetPlaylist?.Id) ?? EditablePlaylists.FirstOrDefault();
        RaiseInteractionProperties();
    }

    protected override void RaiseInteractionProperties()
    {
        base.RaiseInteractionProperties();
        OnPropertyChanged(nameof(CanSaveEditor));
        OnPropertyChanged(nameof(IsSourceReadOnly));
        OnPropertyChanged(nameof(CanEditDetails));
        RefreshMetadataCommands();
    }

    protected override void RefreshLocalizedProperties()
    {
        base.RefreshLocalizedProperties();
        if (_inspectedLyrics is { } result)
            LyricsDetails = result.Lyrics is { } lyrics
                ? FormatLyricsDetails(lyrics, result.ProviderId)
                : _text[LanguageManager.Keys.NoLyrics];
        foreach (var source in MetadataSources) source.RefreshName();
        foreach (var row in MetadataMatches) row.RefreshLocalizedProperties();
        for (var i = 0; i < DiscoveredSources.Count; i++)
            DiscoveredSources[i] = new PlaybackSourceRow(DiscoveredSources[i].Candidate, _text, _providers);
    }

    public override async ValueTask DisposeAsync()
    {
        Context.LibraryChanged -= OnLibraryChanged;
        foreach (var source in MetadataSources) source.PropertyChanged -= OnMetadataSourceChanged;
        await base.DisposeAsync();
    }
}
