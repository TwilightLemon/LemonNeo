using System.Collections.ObjectModel;
using System.ComponentModel;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LemonNeo.Abstractions.Providers;
using LemonNeo.Desktop.ViewModels.Discovery;

namespace LemonNeo.Desktop.Services;

public sealed partial class DesktopNavigation
{
    private readonly Dictionary<IDiscoveryProvider, Action> _expiryHandlers = [];
    public ObservableCollection<DiscoveryAccount> DiscoveryAccounts => _context.DiscoveryAccounts;
    [ObservableProperty] private bool _isDiscoveryExpanded;
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(ShowLoginReminder))]
    private DiscoveryAccount? _expiredAccount;

    public bool ShowLoginReminder => ExpiredAccount is not null && IsLibrary;

    [RelayCommand]
    private Task OpenLibraryAsync()
    {
        IsDiscoveryExpanded = !IsDiscoveryExpanded && DiscoveryAccounts.Count > 0;
        return NavigateAsync(DesktopRoutes.Library);
    }

    private void OnContextReady(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName == nameof(DesktopContext.IsInitialized) && _context.IsInitialized) InitializeDiscovery();
    }

    private void InitializeDiscovery()
    {
        _context.PropertyChanged -= OnContextReady;
        _context.AuthenticationChanged += OnLoginChanged;
        foreach (var provider in _context.Host.Get<IProviderRegistry>().Providers.OfType<IDiscoveryProvider>())
        {
            void Expired() => Dispatcher.UIThread.Post(() =>
            {
                if (!_disposed && !provider.State.IsAuthenticated) _ = UpdateAccountAsync(provider, true);
            });
            provider.SessionExpired += Expired;
            _expiryHandlers.Add(provider, Expired);
            if (provider.State.IsAuthenticated) DiscoveryAccounts.Add(new DiscoveryAccount(provider, this, _context));
        }
    }

    private void OnLoginChanged(string id)
    {
        if (_context.Host.Get<IProviderRegistry>().Get(id) is IDiscoveryProvider provider &&
            (provider.State.IsAuthenticated || DiscoveryAccounts.Any(a => a.Provider == provider)))
            _ = UpdateAccountAsync(provider, false);
    }

    private async Task UpdateAccountAsync(IDiscoveryProvider provider, bool expired)
    {
        await _gate.WaitAsync();
        try
        {
            if (_disposed || (expired && provider.State.IsAuthenticated)) return;
            if (DiscoveryAccounts.FirstOrDefault(a => a.Provider == provider) is { } old)
                InvalidateAccount(old, expired);
            if (!provider.State.IsAuthenticated)
            {
                // Clear the same provider's cached collections and actions in the rest of the app.
                if (expired) _context.NotifyAuthenticationChanged(provider.Id);
                return;
            }
            if (ExpiredAccount?.Provider == provider) ExpiredAccount = null;
            DiscoveryAccounts.Add(new DiscoveryAccount(provider, this, _context));
        }
        finally { _gate.Release(); }
    }

    // Called under the navigation gate, before an old page can be attached to the window again.
    private void InvalidateAccount(DiscoveryAccount account, bool expired)
    {
        if (!DiscoveryAccounts.Remove(account)) return;
        if (DiscoveryAccounts.Count == 0) IsDiscoveryExpanded = false;
        account.Dispose();
        if (_history.Current.Key.Account == account)
        {
            if (expired) ExpiredAccount = account;
            Present(NavigationDirection.New, _history.Visit(new(DesktopRoutes.Library))!);
        }
        _history.RemoveAccount(account);
        for (var i = _cache.Count - 1; i >= 0; i--)
            if (_cache[i].Key.Account == account) RemoveCachedPage(i);
        RaiseNavigationProperties();
    }

    internal Task OpenDiscoveryAsync(DiscoveryAccount account) => NavigateAsync(NavigationDirection.New,
        () => _history.Visit(new(DesktopRoutes.Discovery, Account: account)));

    internal Task OpenSectionAsync(DiscoveryAccount account, DiscoverySection section, DiscoveryResult? initial) =>
        NavigateAsync(NavigationDirection.New, () => account.IsValid && _history.Current.Key.Account == account
            ? Transient(new DiscoveryDetailViewModel(_context, this, _playback, account, section, initial), account)
            : null);

    [RelayCommand]
    private async Task SignInAgainAsync()
    {
        if (ExpiredAccount is not { } account) return;
        ExpiredAccount = null;
        await OpenAccountAsync(account.Provider.Id);
    }

    [RelayCommand]
    private void DismissLoginReminder() => ExpiredAccount = null;

    private void DisposeDiscovery()
    {
        _context.PropertyChanged -= OnContextReady;
        _context.AuthenticationChanged -= OnLoginChanged;
        foreach (var (provider, handler) in _expiryHandlers) provider.SessionExpired -= handler;
        foreach (var account in DiscoveryAccounts) account.Dispose();
        _expiryHandlers.Clear();
        DiscoveryAccounts.Clear();
    }
}
