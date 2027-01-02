using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LemonNeo.Core.Music;
using LemonNeo.Desktop.Controls.Navigation;
using LemonNeo.Desktop.ViewModels.Accounts;
using LemonNeo.Desktop.ViewModels.Catalog;
using LemonNeo.Desktop.ViewModels.Discovery;
using LemonNeo.Desktop.ViewModels.Library;
using LemonNeo.Desktop.ViewModels.Metadata;
using LemonNeo.Desktop.ViewModels.Playback;
using LemonNeo.Desktop.ViewModels.Shared;
using LemonNeo.Desktop.Views.Tools;

namespace LemonNeo.Desktop.Services;

/// <summary>Serializes navigation, owns page models and mounts one view at a time.</summary>
public sealed partial class DesktopNavigation : ObservableObject, IAsyncDisposable
{
    private const int MaximumInactivePages = 4;
    private readonly DesktopContext _context;
    private readonly Func<string, Guid?, PageViewModel> _factory;
    private readonly NavigationHistory _history;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly HashSet<PageViewModel> _ownedPages = [];
    private readonly HashSet<PageViewModel> _pendingRetirement = [];
    private readonly List<(PageKey Key, PageViewModel Model)> _cache = [];
    private readonly PlaybackViewModel _playback;
    private readonly List<Task> _retiredPages = [];
    private PageViewModel _current = null!;
    private PageViewport _viewport = null!;
    private bool _disposed;
    private bool _isNavigating;

    public DesktopNavigation(Func<string, Guid?, PageViewModel> factory, DesktopContext context,
        PlaybackViewModel playback)
    {
        _factory = factory;
        _context = context;
        _playback = playback;
        Discovery = new DiscoveryService(context, this, playback);
        _history = new NavigationHistory(Retire);
        NavigateCommand = new AsyncRelayCommand<string>(route => NavigateAsync(route ?? DesktopRoutes.Library),
            AsyncRelayCommandOptions.AllowConcurrentExecutions);
        BackCommand = new AsyncRelayCommand(GoBackAsync, () => CanGoBack);
        ForwardCommand = new AsyncRelayCommand(GoForwardAsync, () => CanGoForward);
        _context.LibraryChanged += OnLibraryChanged;
        _context.PropertyChanged += OnContextReady;
        if (_context.IsInitialized) InitializeDiscovery();
    }

    public Border Host { get; } = new() { ClipToBounds = true };

    public PageViewModel Current
    {
        get => _current;
        private set => SetProperty(ref _current, value);
    }

    public int LoadedPageCount => _ownedPages.Count;
    public int HistoryEntryCount => _history.Count;
    public bool IsNavigating
    {
        get => _isNavigating;
        private set => SetProperty(ref _isNavigating, value);
    }

    public bool CanGoBack => !IsNavigating && _history.Back is not null;
    public bool CanGoForward => !IsNavigating && _history.Forward is not null;
    public bool IsLibrary => Current is LibraryHomeViewModel;
    public bool IsSearch => Current.Route == DesktopRoutes.Search;
    public bool IsAccounts => Current.Route == DesktopRoutes.Accounts;
    public bool IsOnline => Current.Route == DesktopRoutes.Online;
    public bool IsQueue => Current.Route == DesktopRoutes.Queue;
    public bool IsLyrics => Current.Route == DesktopRoutes.Lyrics;
    public bool IsTools => Current.Route == DesktopRoutes.Tools;
    public bool IsSettings => Current.Route == DesktopRoutes.Settings;
    public AsyncRelayCommand<string> NavigateCommand { get; }
    public AsyncRelayCommand BackCommand { get; }
    public AsyncRelayCommand ForwardCommand { get; }

    public T GetPage<T>(string route, Guid? playlist = null) where T : PageViewModel
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var page = GetCachedPage(new(route, playlist));
        TrimInactivePages(page);
        return (T)page;
    }

    public void Initialize()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        Current = GetCachedPage(_history.Current.Key);
        Host.Child = PageViewFactory.Create(Current);
        _viewport = new PageViewport(Host.Child);
        RaiseNavigationProperties();
    }

    public Task NavigateAsync(string route, Guid? playlist = null) =>
        NavigateAsync(NavigationDirection.New, () => _history.Visit(new(route, playlist)));

    public Task GoBackAsync() => NavigateAsync(NavigationDirection.Back, () => _history.Back);
    public Task GoForwardAsync() => NavigateAsync(NavigationDirection.Forward, () => _history.Forward);

    internal async Task ShowAboutAsync()
    {
        await NavigateAsync(DesktopRoutes.Tools);
        if (Host.Child is ToolsView tools) tools.ShowAbout();
    }

    internal async Task OpenAccountAsync(string providerId)
    {
        await NavigateAsync(DesktopRoutes.Accounts);
        if (Current is AccountsViewModel accounts &&
            accounts.Services.FirstOrDefault(s => s.Id == providerId) is { } service)
            accounts.SelectedService = service;
    }

    public Task OpenEditorAsync(TrackRow row, bool isNew = false) =>
        NavigateAsync(NavigationDirection.New, () =>
            Transient(new TrackEditorPageViewModel(_context, this, _playback, row, isNew)));

    public Task OpenCatalogItemAsync(CatalogItem item) => OpenCatalogItemAsync(item, null);

    internal Task OpenLibraryArtistAsync(string name, Artist? artist) => artist is not null
        ? OpenCatalogItemAsync(new(artist))
        : NavigateAsync(NavigationDirection.New, () =>
            Transient(new LibraryArtistViewModel(_context, this, _playback, name)));

    internal Task OpenCatalogItemAsync(CatalogItem item, DiscoveryAccount? account) => NavigateAsync(NavigationDirection.New, () =>
    {
        account ??= _history.Current.Key.Account;
        if (account is not null && !CanOpenDiscovery(account)) return null;
        if (Current is CatalogDetailViewModel { IsArtistList: false } current && current.Item.Id == item.Id &&
            current.Item.Kind == item.Kind && (item.Id is not null ||
                current.Item.Name == item.Name && current.Item.SourceTrackIds.SequenceEqual(item.SourceTrackIds)))
            return null;
        return Transient(new CatalogDetailViewModel(_context, this, _playback, item), account);
    });

    internal Task OpenArtistListAsync(CatalogDetailViewModel overview, bool albums) =>
        NavigateAsync(NavigationDirection.New, () => ReferenceEquals(Current, overview)
            ? Transient(overview.CreateArtistList(albums), _history.Current.Key.Account) : null);

    private NavigationEntry Transient(PageViewModel page, DiscoveryAccount? account = null)
    {
        page.SetNavigationActive(false);
        Own(page);
        return new(new(page.Route, Account: account), page);
    }

    private async Task NavigateAsync(NavigationDirection direction, Func<NavigationEntry?> resolve)
    {
        await _gate.WaitAsync();
        try
        {
            // Resolve inside the gate: preceding requests may have changed both the cursor and the branch.
            if (_disposed || resolve() is not { } destination) return;
            if (destination.Key.Account is { IsValid: false } expired)
            {
                if (direction == NavigationDirection.New && destination.Transient is { } unused) Retire(unused);
                InvalidateAccount(expired, true);
                return;
            }
            IsNavigating = true;
            RaiseCommands();
            try
            {
                Present(direction, destination);
                TrimInactivePages();
                if (!_context.Appearance.Current.ReduceMotion && TopLevel.GetTopLevel(Host) is not null)
                    await SlideFadeTransition.RunAsync(Host.Child!, direction == NavigationDirection.Back);
            }
            catch
            {
                if (direction == NavigationDirection.New && destination.Transient is { } page &&
                    !ReferenceEquals(page, Current)) Retire(page);
                throw;
            }
            finally
            {
                IsNavigating = false;
                RaiseCommands();
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    private void Present(NavigationDirection direction, NavigationEntry destination)
    {
        var previous = Host.Child!;
        var modelState = Current.CaptureNavigationState();
        var viewState = _viewport.Capture();
        var model = destination.Transient ?? GetCachedPage(destination.Key);
        var view = PageViewFactory.Create(model);
        var viewport = new PageViewport(view, destination.ViewState);

        Host.Child = view;
        _viewport = viewport;
        previous.DataContext = null;
        Current.SetNavigationActive(false);
        _history.Commit(direction, destination, modelState, viewState);
        Current = model;
        RaiseNavigationProperties();
        model.SetNavigationActive(true);
        // Providers may continue loading while the page is visible.
        var activation = model.ActivateAsync();
        model.RestoreNavigationState(destination.ModelState);
        _ = viewport.RestoreAsync(activation);
    }

    private PageViewModel GetCachedPage(PageKey key)
    {
        var index = _cache.FindIndex(entry => entry.Key == key);
        if (index >= 0)
        {
            var hit = _cache[index];
            _cache.RemoveAt(index);
            _cache.Add(hit);
            return hit.Model;
        }

        var model = _factory(key.Route, key.Playlist);
        if (_current is not null) model.SetNavigationActive(false);
        _cache.Add((key, model));
        Own(model);
        return model;
    }

    private void Own(PageViewModel page)
    {
        if (!_ownedPages.Add(page)) return;
        page.OperationCompleted += OnPageOperationCompleted;
        OnPropertyChanged(nameof(LoadedPageCount));
    }

    private void TrimInactivePages(PageViewModel? preserve = null)
    {
        bool Inactive((PageKey Key, PageViewModel Model) entry) =>
            entry.Key.Route is not (DesktopRoutes.Search or DesktopRoutes.Lyrics) && entry.Model != Current;

        while (_cache.Count(Inactive) > MaximumInactivePages)
        {
            var index = _cache.FindIndex(entry => Inactive(entry) && entry.Model != preserve &&
                !entry.Model.HasActiveOperation);
            if (index < 0) break;
            RemoveCachedPage(index);
        }
    }

    private void RemoveCachedPage(int index)
    {
        var model = _cache[index].Model;
        _cache.RemoveAt(index);
        Retire(model);
    }

    private void Retire(PageViewModel page)
    {
        // Let a save or provider operation finish after its history entry is discarded.
        if (page.HasActiveOperation && !_disposed)
        {
            _pendingRetirement.Add(page);
            return;
        }
        _pendingRetirement.Remove(page);
        if (!_ownedPages.Remove(page)) return;
        page.OperationCompleted -= OnPageOperationCompleted;
        _retiredPages.Add(page.DisposeAsync().AsTask());
        ObserveCompletedRetirements();
        OnPropertyChanged(nameof(LoadedPageCount));
    }

    private void ObserveCompletedRetirements()
    {
        for (var i = _retiredPages.Count - 1; i >= 0; i--)
        {
            var task = _retiredPages[i];
            if (!task.IsCompleted) continue;
            if (task.IsFaulted) Trace.WriteLine($"Page disposal failed: {task.Exception}");
            _retiredPages.RemoveAt(i);
        }
    }

    private void OnPageOperationCompleted(object? sender, EventArgs args)
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (_disposed) return;
            if (sender is PageViewModel page && _pendingRetirement.Contains(page)) Retire(page);
            // An operation may also have protected a cached page from eviction.
            TrimInactivePages();
        });
    }

    private void OnLibraryChanged(object? sender, EventArgs args)
    {
        if (_disposed) return;
        var ids = _context.Playlists.Select(playlist => playlist.Id).ToHashSet();
        _history.RemoveMissingPlaylists(ids);
        for (var i = _cache.Count - 1; i >= 0; i--)
        {
            var (key, model) = _cache[i];
            if (key.Playlist is { } id && !ids.Contains(id) && model != Current) RemoveCachedPage(i);
        }
        TrimInactivePages();
        RaiseNavigationProperties();
    }

    private void RaiseNavigationProperties()
    {
        foreach (var name in new[]
                 {
                     nameof(IsLibrary), nameof(ShowLoginReminder), nameof(IsSearch), nameof(IsAccounts),
                     nameof(IsOnline), nameof(IsQueue), nameof(IsLyrics), nameof(IsTools), nameof(IsSettings),
                     nameof(HistoryEntryCount)
                 }) OnPropertyChanged(name);
        RaiseCommands();
    }

    private void RaiseCommands()
    {
        OnPropertyChanged(nameof(CanGoBack));
        OnPropertyChanged(nameof(CanGoForward));
        BackCommand.NotifyCanExecuteChanged();
        ForwardCommand.NotifyCanExecuteChanged();
    }

    public async ValueTask DisposeAsync()
    {
        Task[] tasks;
        await _gate.WaitAsync();
        try
        {
            if (_disposed) return;
            _disposed = true;
            _context.LibraryChanged -= OnLibraryChanged;
            DisposeDiscovery();
            foreach (var page in _ownedPages)
            {
                page.OperationCompleted -= OnPageOperationCompleted;
                _retiredPages.Add(page.DisposeAsync().AsTask());
            }
            _ownedPages.Clear();
            _pendingRetirement.Clear();
            _cache.Clear();
            _history.Clear();
            if (Host.Child is { } view) view.DataContext = null;
            Host.Child = null;
            _current = null!;
            _viewport = null!;

            tasks = _retiredPages.ToArray();
            _retiredPages.Clear();
            OnPropertyChanged(nameof(LoadedPageCount));
        }
        finally
        {
            _gate.Release();
        }
        await Task.WhenAll(tasks);
    }
}
