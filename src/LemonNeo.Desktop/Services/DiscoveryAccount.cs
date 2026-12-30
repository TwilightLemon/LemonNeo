using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LemonNeo.Abstractions.Providers;

namespace LemonNeo.Desktop.Services;

/// <summary>A new instance identifies each login, including re-login to the same user id.</summary>
public sealed partial class DiscoveryAccount : ObservableObject, IDisposable
{
    private readonly string? _userId;
    private readonly CancellationTokenSource _session = new();
    [ObservableProperty] private bool _isSelected;

    internal DiscoveryAccount(IDiscoveryProvider provider, DiscoveryService discovery)
    {
        Provider = provider;
        _userId = provider.State.UserId;
        Token = _session.Token;
        SelectCommand = new AsyncRelayCommand(() => discovery.SelectAsync(this));
    }

    public IDiscoveryProvider Provider { get; }
    public string Name => Provider.Descriptor.Name;
    internal void RefreshName() => OnPropertyChanged(nameof(Name));
    public AsyncRelayCommand SelectCommand { get; }
    internal CancellationToken Token { get; }
    internal bool IsValid => !Token.IsCancellationRequested && Provider.State is { IsAuthenticated: true } state &&
                             state.UserId == _userId;

    public void Dispose()
    {
        _session.Cancel();
        _session.Dispose();
    }
}
