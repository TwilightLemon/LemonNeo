using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using LemonNeo.Abstractions.Providers;
using LemonNeo.Abstractions.Settings;
using LemonNeo.Application.Playback;
using LemonNeo.Application.Library;
using LemonNeo.Core.Library;
using LemonNeo.Desktop.Config;
using LemonNeo.Desktop.Services;
using LemonNeo.Desktop.ViewModels.Shared;
using LemonNeo.Desktop.ViewModels.Tools;

namespace LemonNeo.Desktop;

/// <summary>Shared services and persisted data, without page-specific interaction state.</summary>
public sealed class DesktopContext(DesktopHost host, LocalizationService text, AppearanceService appearance)
    : ObservableObject
{
    private bool _initialized;
    private DecoderControlsViewModel? _decoderControls;
    public DecoderControlsViewModel DecoderControls => _decoderControls ??= new(this);
    private PlaylistSynchronizationViewModel? _synchronization;
    public PlaylistSynchronizationViewModel Synchronization => _synchronization ??= new(this);
    public DesktopHost Host { get; } = host;
    public LocalizationService Text { get; } = text;
    public ISettingsScope Settings { get; } = host.Settings.ForPackage(PackageNames.Desktop);
    public AppearanceService Appearance { get; } = appearance;
    public DesktopNotificationService Notifications { get; } = new();
    public UpdateViewModel Updates { get; } = new(host.Get<GitHubReleaseClient>(),
        host.Settings.ForPackage(PackageNames.Desktop), text);

    /// <summary>Assigned once the shell view model exists; pages read it through the shared context.</summary>
    public ShortcutService? Shortcuts { get; internal set; }

    public ObservableCollection<Playlist> Playlists { get; } = [];
    internal ObservableCollection<DiscoveryAccount> DiscoveryAccounts { get; } = [];

    public bool IsInitialized
    {
        get => _initialized;
        internal set
        {
            if (!SetProperty(ref _initialized, value) || !value) return;
            foreach (var provider in Host.Get<IProviderRegistry>().Providers.OfType<IListeningHistoryProvider>())
                ConfigureHistory(provider);
        }
    }

    public event EventHandler? LibraryChanged;
    public event Action<string>? AuthenticationChanged;

    public void NotifyAuthenticationChanged(string providerId)
    {
        if (Host.Get<IProviderRegistry>().Get(providerId) is IListeningHistoryProvider provider)
            ConfigureHistory(provider);
        AuthenticationChanged?.Invoke(providerId);
    }

    internal void ConfigureHistory(IListeningHistoryProvider provider)
    {
        var user = provider.State.UserId;
        var enabled = user != null && Settings.Get<FeedbackPreferences>().For(provider.Id, user).Listening;
        Host.Get<PlaybackSessionService>().History.Configure(provider, enabled ? user : null);
    }

    public void RefreshLibrary()
    {
        var order = Settings.Get<LibraryPreferences>().PlaylistOrder;
        var values = Host.Get<LibraryService>().Current.Playlists
            .OrderBy(p => Array.IndexOf(order, p.Id) is var index && index >= 0 ? index : int.MaxValue)
            .ThenBy(p => p.Name, StringComparer.Create(Text.Culture, true)).ToArray();
        // Preserve the sidebar selection while refreshing existing playlist objects.
        for (var i = Playlists.Count - 1; i >= 0; i--)
            if (!values.Any(p => p.Id == Playlists[i].Id))
                Playlists.RemoveAt(i);
        for (var i = 0; i < values.Length; i++)
        {
            var existing = Playlists.FirstOrDefault(p => p.Id == values[i].Id);
            if (existing is null)
            {
                Playlists.Insert(i, values[i]);
            }
            else
            {
                var index = Playlists.IndexOf(existing);
                if (index != i) Playlists.Move(index, i);
                if (!ReferenceEquals(existing, values[i])) Playlists[i] = values[i];
            }
        }

        LibraryChanged?.Invoke(this, EventArgs.Empty);
    }
}
