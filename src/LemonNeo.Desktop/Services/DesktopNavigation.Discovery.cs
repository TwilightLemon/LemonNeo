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
    public DiscoveryService Discovery { get; }
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(ShowLoginReminder))]
    private DiscoveryAccount? _expiredAccount;

    public bool ShowLoginReminder => ExpiredAccount is not null && IsLibrary;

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
            if (provider.State.IsAuthenticated) DiscoveryAccounts.Add(new DiscoveryAccount(provider, Discovery));
        }
        Discovery.UpdateAccounts(_expiryHandlers.Count > 0);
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
            DiscoveryAccounts.Add(new DiscoveryAccount(provider, Discovery));
            Discovery.UpdateAccounts(true);
        }
        finally { _gate.Release(); }
    }

    // Called under the navigation gate, before an old page can be attached to the window again.
    private void InvalidateAccount(DiscoveryAccount account, bool expired)
    {
        if (!DiscoveryAccounts.Remove(account)) return;
        if (expired && (Discovery.Current?.Account == account || _history.Current.Key.Account == account))
            ExpiredAccount = account;
        account.Dispose();
        if (_history.Current.Key.Account == account)
        {
            Present(NavigationDirection.New, _history.Visit(new(DesktopRoutes.Library))!);
        }
        _history.RemoveAccount(account);
        if (!account.Provider.State.IsAuthenticated) Discovery.UpdateAccounts(true);
        RaiseNavigationProperties();
    }

    private bool CanOpenDiscovery(DiscoveryAccount account) => account.IsValid &&
        (IsLibrary ? Discovery.Current?.Account == account : _history.Current.Key.Account == account);

    internal Task OpenSectionAsync(DiscoveryAccount account, DiscoverySection section, DiscoveryResult? initial) =>
        NavigateAsync(NavigationDirection.New, () => CanOpenDiscovery(account)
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
    private void DismissLoginReminder()
    {
        ExpiredAccount = null;
        Discovery.Activate();
    }

    private void DisposeDiscovery()
    {
        _context.PropertyChanged -= OnContextReady;
        _context.AuthenticationChanged -= OnLoginChanged;
        foreach (var (provider, handler) in _expiryHandlers) provider.SessionExpired -= handler;
        foreach (var account in DiscoveryAccounts) account.Dispose();
        _retiredPages.Add(Discovery.DisposeAsync().AsTask());
        _expiryHandlers.Clear();
        DiscoveryAccounts.Clear();
    }
}
