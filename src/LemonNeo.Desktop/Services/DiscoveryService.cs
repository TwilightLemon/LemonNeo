using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LemonNeo.Desktop.Config;
using LemonNeo.Desktop.ViewModels.Discovery;
using LemonNeo.Desktop.ViewModels.Playback;

namespace LemonNeo.Desktop.Services;

/// <summary>One library panel. A feed belongs to a login, while the saved choice belongs to a provider.</summary>
public sealed class DiscoveryService : ObservableObject, IAsyncDisposable
{
    private readonly DesktopContext _context;
    private readonly DesktopNavigation _navigation;
    private readonly PlaybackViewModel _playback;
    private readonly Dictionary<DiscoveryAccount, DiscoveryViewModel> _feeds = [];
    private readonly List<Task> _retiring = [];

    internal DiscoveryService(DesktopContext context, DesktopNavigation navigation, PlaybackViewModel playback)
    {
        _context = context;
        _navigation = navigation;
        _playback = playback;
        _context.Text.Changed += OnLanguageChanged;
        SignInCommand = new AsyncRelayCommand(() => navigation.NavigateAsync(DesktopRoutes.Accounts));
    }

    public ObservableCollection<DiscoveryAccount> Accounts => _context.DiscoveryAccounts;
    public AsyncRelayCommand SignInCommand { get; }
    public DiscoveryViewModel? Current { get; private set; }
    public bool Available { get; private set; }
    public bool ShowSelector => Accounts.Count > 1;
    public bool ShowName => Accounts.Count == 1;
    public bool ShowSignIn => Available && Accounts.Count == 0 && !_navigation.ShowLoginReminder;

    private void OnLanguageChanged(object? sender, EventArgs args)
    {
        foreach (var account in Accounts) account.RefreshName();
    }

    internal void UpdateAccounts(bool available)
    {
        Available = available;
        foreach (var account in _feeds.Keys.Where(a => !Accounts.Contains(a)).ToArray())
            Retire(account);

        var preferred = _context.Settings.Get<LibraryPreferences>().PreferredDiscoveryProviderId;
        var selected = Accounts.FirstOrDefault(a => string.Equals(a.Provider.Id, preferred, StringComparison.OrdinalIgnoreCase))
            ?? Accounts.FirstOrDefault(a => a.Provider == Current?.Account.Provider) ?? Accounts.FirstOrDefault();
        SwitchTo(selected);
        OnPropertyChanged(string.Empty);
    }

    internal async Task SelectAsync(DiscoveryAccount account)
    {
        if (!account.IsValid || !Accounts.Contains(account)) return;
        SwitchTo(account);
        var settings = _context.Settings;
        if (settings.Get<LibraryPreferences>().PreferredDiscoveryProviderId == account.Provider.Id) return;
        settings.Apply<LibraryPreferences>(p => p with { PreferredDiscoveryProviderId = account.Provider.Id });
        try { await _context.Host.Settings.SaveAsync(); }
        catch (Exception)
        {
            _context.Notifications.Show(_context.Text[LanguageManager.Keys.DiscoverySaveFailed], NotificationLevel.Warning);
        }
    }

    private void SwitchTo(DiscoveryAccount? account)
    {
        if (Current?.Account == account) return;
        if (Current is { } old)
        {
            old.Account.IsSelected = false;
            // Discard a cancelled preview so an immediate switch back can start fresh.
            if (old.IsBusy || old.Sections.Any(s => s.IsLoading)) Retire(old.Account);
        }
        Current = null;
        if (account is not null)
        {
            account.IsSelected = true;
            if (!_feeds.TryGetValue(account, out var feed))
                _feeds.Add(account, feed = new DiscoveryViewModel(_context, _navigation, _playback, account));
            Current = feed;
            if (_navigation.IsLibrary) Activate();
        }
        OnPropertyChanged(nameof(Current));
    }

    internal void Activate()
    {
        OnPropertyChanged(nameof(ShowSignIn));
        if (Current is { } feed) _ = feed.ActivateAsync();
    }

    private void Retire(DiscoveryAccount account)
    {
        if (!_feeds.Remove(account, out var feed)) return;
        _retiring.RemoveAll(t => t.IsCompletedSuccessfully);
        _retiring.Add(feed.DisposeAsync().AsTask());
    }

    public async ValueTask DisposeAsync()
    {
        _context.Text.Changed -= OnLanguageChanged;
        foreach (var account in _feeds.Keys.ToArray()) Retire(account);
        Current = null;
        await Task.WhenAll(_retiring);
    }
}
