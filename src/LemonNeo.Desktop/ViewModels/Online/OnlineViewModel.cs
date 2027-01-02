using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LemonNeo.Abstractions.Providers;
using LemonNeo.Application.Library;
using LemonNeo.Application.Playback;
using LemonNeo.Desktop.Services;
using LemonNeo.Desktop.ViewModels.Playback;
using LemonNeo.Desktop.ViewModels.Shared;

namespace LemonNeo.Desktop.ViewModels.Online;

public sealed partial class OnlineViewModel : PageViewModel
{
    private readonly Dictionary<string, string> _playlistSelections = [];
    private bool _activated;
    [ObservableProperty] private bool _synchronizeImportedPlaylist = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(RemoteEmptyTitle))]
    [NotifyPropertyChangedFor(nameof(RemoteEmptyDescription))]
    private bool _hasLoadedRemotePlaylists;

    private RemotePlaylistCategory? _selectedCategory;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanImportRemote))]
    [NotifyPropertyChangedFor(nameof(HasSelectedRemotePlaylist))]
    [NotifyPropertyChangedFor(nameof(SelectedPlaylistSummary))]
    private RemotePlaylistRow? _selectedRemotePlaylist;

    private ProviderOption? _selectedService;

    public OnlineViewModel(DesktopContext context, DesktopNavigation navigation, PlaybackViewModel playback)
        : base(context, DesktopRoutes.Online)
    {
        OpenAccountCommand = new AsyncRelayCommand(() => SelectedService?.Id is { } id
            ? navigation.OpenAccountAsync(id) : Task.CompletedTask);
        RemotePlaylistsCommand = new AsyncRelayCommand(LoadRemotePlaylistsAsync);
        PlayRemoteCommand = new AsyncRelayCommand(() =>
            CanImportRemote && SelectedRemotePlaylist is { Id: { } id } row
                ? ExecuteAsync(async ct =>
                {
                    var remote = await Task.Run(() => _host.Get<ImportService>()
                        .GetRemotePlaylistAsync(row.ProviderId, id, ct), ct);
                    ct.ThrowIfCancellationRequested();
                    if (remote.Tracks.Count == 0) throw new InvalidOperationException(_text[LanguageManager.Keys.PlaylistEmpty]);
                    await playback.ExecutePlaybackAsync(async token =>
                    {
                        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, token);
                        await _host.Get<PlaybackSessionService>().PlayPlaylistAsync(remote.Tracks, cancellationToken: linked.Token);
                    });
                })
                : Task.CompletedTask);
        ImportRemoteCommand = new AsyncRelayCommand(() =>
            CanImportRemote && SelectedRemotePlaylist is { Id: { } id } row
                ? ImportRemoteAsync(row.ProviderId, id, row.ArtworkUri)
                : Task.CompletedTask);
        RemotePlaylists.CollectionChanged += (_, _) => RaiseRemotePlaylistProperties();
        PlaylistCategories.CollectionChanged += (_, _) => OnPropertyChanged(nameof(HasCategoryMenu));
        RefreshProviderOptions();
        Context.AuthenticationChanged += OnAuthenticationChanged;
    }

    public ProviderOption? SelectedService
    {
        get => _selectedService;
        set
        {
            var changedProvider = _selectedService?.Id != value?.Id;
            if (SetProperty(ref _selectedService, value))
            {
                if (changedProvider)
                {
                    ResetRemotePlaylists();
                }

                RaiseServiceProperties();
                if (changedProvider && _activated && CanBrowseRemote) RemotePlaylistsCommand.Execute(null);
            }
        }
    }

    public ObservableCollection<ProviderOption> Services { get; } = [];
    public ObservableCollection<RemotePlaylistCategory> PlaylistCategories { get; } = [];
    public ObservableCollection<RemotePlaylistRow> RemotePlaylists { get; } = [];
    public bool HasCategoryMenu => PlaylistCategories.Count > 1;

    public RemotePlaylistCategory? SelectedCategory
    {
        get => _selectedCategory;
        set
        {
            if (Equals(_selectedCategory, value)) return;
            RememberPlaylistSelection();
            SetProperty(ref _selectedCategory, value);
            RemotePlaylists.Clear();
            if (value is not null)
                foreach (var row in value.Playlists)
                    RemotePlaylists.Add(row);
            var selectedId = value is not null ? _playlistSelections.GetValueOrDefault(value.Id) : null;
            SelectedRemotePlaylist = RemotePlaylists.FirstOrDefault(row => row.CanImport && row.Id == selectedId)
                                     ?? RemotePlaylists.FirstOrDefault(row => row.CanImport);
            RaiseRemotePlaylistProperties();
        }
    }

    internal override object ScrollScope => (SelectedService?.Id, SelectedCategory?.Id);
    public bool HasServices => Services.Count > 0;
    private IMusicProvider? Service => SelectedService?.Id is { } id ? _host.Get<IProviderRegistry>().Get(id) : null;
    public bool SupportsPlaylists => Service is IPlaylistProvider;
    public bool HasRemotePlaylists => RemotePlaylists.Any(row => row.CanImport);
    public bool HasSelectedRemotePlaylist => SelectedRemotePlaylist is { CanImport: true };

    public string SelectedPlaylistSummary => SelectedRemotePlaylist is { TrackCount: not "—" } row
        ? _text.Format(LanguageManager.Keys.RemoteTrackCount, row.TrackCount)
        : _text[LanguageManager.Keys.RemoteTrackCountUnknown];

    public bool NeedsLogin => Service is IAuthenticationProvider { State.IsAuthenticated: false };

    public string RemoteEmptyTitle => NeedsLogin ? _text[LanguageManager.Keys.NotAuthenticated] : !SupportsPlaylists
        ? _text[LanguageManager.Keys.NoPlaylistServices]
        : HasLoadedRemotePlaylists
            ? _text[HasCategoryMenu && SelectedCategory is not null
                ? LanguageManager.Keys.EmptyCollection
                : LanguageManager.Keys.NoRemotePlaylistsFound]
            : _text[LanguageManager.Keys.EmptyRemote];

    public string RemoteEmptyDescription => NeedsLogin
        ? _text.Format(LanguageManager.Keys.PlaylistLogin, SelectedService?.Name) : !SupportsPlaylists
        ? _text[LanguageManager.Keys.NoPlaylistServicesDescription]
        : HasLoadedRemotePlaylists
            ? _text[
                HasCategoryMenu && SelectedCategory is not null
                    ? LanguageManager.Keys.EmptyCollectionDescription
                    : LanguageManager.Keys.NoRemotePlaylistsFoundDescription]
            : _text[LanguageManager.Keys.EmptyRemoteDescription];

    public bool CanBrowseRemote => CanInteract && SupportsPlaylists && !NeedsLogin;

    public bool CanImportRemote => CanBrowseRemote && SelectedRemotePlaylist is { CanImport: true } row
                                               && row.ProviderId == SelectedService?.Id &&
                                               RemotePlaylists.Contains(row);

    public AsyncRelayCommand RemotePlaylistsCommand { get; }
    public AsyncRelayCommand OpenAccountCommand { get; }
    public AsyncRelayCommand ImportRemoteCommand { get; }
    public AsyncRelayCommand PlayRemoteCommand { get; }

    private void RefreshProviderOptions()
    {
        var providers = _host.Get<IProviderRegistry>().Providers;
        var options = providers.Where(p => p is IPlaylistProvider)
            .Select(p => new ProviderOption(p.Id, p.Descriptor.Name, _host.Get<IMusicPlatformRegistry>().GetPlatform(p.Id)?.Icon)).ToArray();
        var selectedId = SelectedService?.Id
                         ?? providers.FirstOrDefault(p => p is IPlaylistProvider and IAuthenticationProvider
                         {
                             State.IsAuthenticated: true
                         })?.Id
                         ?? options.FirstOrDefault()?.Id;
        // Keep tab selection and page state when revisiting or changing language.
        if (!Services.SequenceEqual(options))
        {
            Services.Clear();
            foreach (var option in options) Services.Add(option);
        }

        SelectedService = Services.FirstOrDefault(option => option.Id == selectedId) ?? Services.FirstOrDefault();
        OnPropertyChanged(nameof(HasServices));
        RaiseServiceProperties();
        RaiseRemotePlaylistProperties();
    }

    public Task LoadRemotePlaylistsAsync()
    {
        return ExecuteAsync(async ct =>
        {
            if (SelectedService?.Id is not { } id || Service is not IPlaylistProvider provider)
                throw new ArgumentException(_text[LanguageManager.Keys.ProviderUnavailable]);
            var categories = new List<RemotePlaylistCategory>();
            var selectedCategoryId = SelectedCategory?.Id;
            await Task.Run(async () =>
            {
                if (provider is IPlaylistCollectionProvider groups)
                {
                    await foreach (var collection in groups.GetUserPlaylistCollectionsAsync(ct))
                    {
                        var rows = collection.Playlists.Select(playlist => new RemotePlaylistRow(id, playlist.Id,
                            playlist.Name,
                            collection.Name, playlist.TrackCount?.ToString(_text.Culture) ?? "—")
                        {
                            ArtworkUri = playlist.ArtworkUri,
                            ArtworkLoader = _host.Get<ArtworkService>()
                        }).ToArray();
                        categories.Add(new RemotePlaylistCategory(collection.Id, collection.Name, rows));
                    }
                }
                else
                {
                    var rows = new List<RemotePlaylistRow>();
                    await foreach (var playlist in provider.GetUserPlaylistsAsync(ct))
                        rows.Add(new RemotePlaylistRow(id, playlist.Id, playlist.Name, _text[LanguageManager.Keys.RemotePlaylists],
                            playlist.TrackCount?.ToString(_text.Culture) ?? "—")
                        {
                            ArtworkUri = playlist.ArtworkUri,
                            ArtworkLoader = _host.Get<ArtworkService>()
                        });
                    categories.Add(new RemotePlaylistCategory("", _text[LanguageManager.Keys.RemotePlaylists], rows));
                }
            }, ct);
            ct.ThrowIfCancellationRequested();
            if (SelectedService?.Id != id) return;
            RememberPlaylistSelection();
            PlaylistCategories.Clear();
            foreach (var category in categories) PlaylistCategories.Add(category);
            SelectedCategory = PlaylistCategories.FirstOrDefault(category => category.Id == selectedCategoryId)
                               ?? PlaylistCategories.FirstOrDefault(category =>
                                   category.Playlists.Any(row => row.CanImport))
                               ?? PlaylistCategories.FirstOrDefault();
            HasLoadedRemotePlaylists = true;
        });
    }

    private Task ImportRemoteAsync(string providerId, string id, Uri? artworkUri)
    {
        return ExecuteAsync(async ct =>
        {
            if (string.IsNullOrWhiteSpace(id)) throw new ArgumentException(_text[LanguageManager.Keys.RemotePlaylistUnavailable]);
            var importer = _host.Get<ImportService>();
            var synchronize = SynchronizeImportedPlaylist;
            var sync = _host.Get<PlaylistSyncService>();
            var accountId = synchronize ? sync.GetAccountId(providerId) : null;
            var remote = await Task.Run(() => importer.GetRemotePlaylistAsync(providerId, id.Trim(), ct), ct);
            ct.ThrowIfCancellationRequested();
            remote = remote with { ArtworkUri = remote.ArtworkUri ?? artworkUri };
            var playlist = synchronize ? sync.ImportRemote(remote, accountId) : importer.ImportRemote(remote);
            await _host.Get<LibraryService>().SaveAsync(ct);
            Context.RefreshLibrary();
            Notify(NotificationLevel.Success, LanguageManager.Keys.RemoteImported, playlist.Name, playlist.Items.Count);
        });
    }

    public override async Task ActivateAsync()
    {
        _activated = true;
        RefreshProviderOptions();
        RaiseServiceProperties();
        if (!HasLoadedRemotePlaylists && CanBrowseRemote) await RemotePlaylistsCommand.ExecuteAsync(null);
    }

    private void ResetRemotePlaylists()
    {
        PlaylistCategories.Clear();
        SelectedCategory = null;
        _playlistSelections.Clear();
        RemotePlaylists.Clear();
        SelectedRemotePlaylist = null;
        HasLoadedRemotePlaylists = false;
    }

    private void RememberPlaylistSelection()
    {
        if (SelectedCategory is { } category && SelectedRemotePlaylist is { CanImport: true, Id: { } id })
            _playlistSelections[category.Id] = id;
    }

    private void RaiseServiceProperties()
    {
        foreach (var name in new[] { nameof(SupportsPlaylists), nameof(CanBrowseRemote), nameof(CanImportRemote),
                     nameof(NeedsLogin), nameof(RemoteEmptyTitle), nameof(RemoteEmptyDescription) })
            OnPropertyChanged(name);
    }

    private void RaiseRemotePlaylistProperties()
    {
        foreach (var name in new[]
                 {
                     nameof(HasRemotePlaylists), nameof(CanImportRemote), nameof(RemoteEmptyTitle),
                     nameof(RemoteEmptyDescription), nameof(SelectedPlaylistSummary)
                 }) OnPropertyChanged(name);
    }

    protected override void RaiseInteractionProperties()
    {
        base.RaiseInteractionProperties();
        RaiseServiceProperties();
    }

    protected override void RefreshLocalizedProperties()
    {
        base.RefreshLocalizedProperties();
        RefreshProviderOptions();
        RaiseInteractionProperties();
        if (Service is not IPlaylistCollectionProvider)
            for (var i = 0; i < PlaylistCategories.Count; i++)
            {
                var category = PlaylistCategories[i];
                var name = _text[LanguageManager.Keys.RemotePlaylists];
                if (category.Name == name && category.Playlists.All(row => row.Collection == name)) continue;
                var selected = ReferenceEquals(category, SelectedCategory);
                var updated = category with
                {
                    Name = name,
                    Playlists = category.Playlists.Select(row => row with { Collection = name }).ToArray()
                };
                PlaylistCategories[i] = updated;
                if (selected) SelectedCategory = updated;
            }

        RaiseRemotePlaylistProperties();
    }

    private void OnAuthenticationChanged(string providerId)
    {
        if (SelectedService?.Id != providerId) return;
        if (CancelOperationCommand.CanExecute(null)) CancelOperationCommand.Execute(null);
        ResetRemotePlaylists();
        RaiseServiceProperties();
    }

    public override async ValueTask DisposeAsync()
    {
        Context.AuthenticationChanged -= OnAuthenticationChanged;
        await base.DisposeAsync();
    }
}
