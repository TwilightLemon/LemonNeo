using System.Diagnostics;
using System.ComponentModel;
using System.Reflection;
using System.Runtime.InteropServices;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LemonNeo.Audio;
using LemonNeo.Abstractions.Plugins;
using LemonNeo.Abstractions.Providers;
using LemonNeo.Application.Providers;
using LemonNeo.Abstractions.Settings;
using LemonNeo.Application.Playback;
using LemonNeo.Application.Library;
using LemonNeo.Desktop.Services;
using LemonNeo.Desktop.ViewModels.Shared;

namespace LemonNeo.Desktop.ViewModels.Tools;

public sealed partial class ToolsViewModel : PageViewModel
{
    private const string RepositoryAddress = "https://github.com/TwilightLemon/LemonNeo";
    private static readonly Assembly ApplicationAssembly = typeof(Program).Assembly;
    private readonly ISettingsScope _playbackSettings;
    private readonly IDisposable _playbackSubscription;
    [ObservableProperty] private IReadOnlyList<PluginDetail> _applicationDetails = [];
    private bool _closing;
    public IReadOnlyList<string> SupportedExtensions { get; } =
        AudioFormats.Extensions.Order(StringComparer.OrdinalIgnoreCase).ToArray();
    public string? AudioError => _host.Get<PlaybackSessionService>().AudioError;
    public string EngineName => AudioEngine.Name;
    public DecoderControlsViewModel Controls => Context.DecoderControls;
    [ObservableProperty] private IReadOnlyList<string> _playableNamespaces = [];
    [ObservableProperty] private IReadOnlyList<PluginDependencyGroup> _pluginDependencies = [];
    [ObservableProperty] private IReadOnlyList<PluginDetail> _pluginFailures = [];
    [ObservableProperty] private IReadOnlyList<PluginProviderGroup> _providerGroups = [];

    [ObservableProperty] private IReadOnlyList<string> _supportedNamespaces = [];

    public ToolsViewModel(DesktopContext context) : base(context, DesktopRoutes.Tools)
    {
        LibraryOverview = new(() => _host.Get<LibraryService>().Current, _host.Get<IProviderRegistry>(), _text,
            (id, paused) => Synchronization.SetPausedAsync(id, paused));
        Context.LibraryChanged += OnLibraryChanged;
        Synchronization.PropertyChanged += OnSynchronizationChanged;
        LibraryOverview.Refresh();
        _playbackSettings = _host.Settings.ForPackage(PackageNames.Application);
        _playbackSubscription = _playbackSettings.Subscribe<PlaybackPreferences>(_ =>
        {
            OnPropertyChanged(nameof(FadePlayback));
            OnPropertyChanged(nameof(GaplessPlayback));
        });
        RefreshPluginInformation();
    }

    public string ApplicationName => "Lemon Neo";
    public PlaylistSynchronizationViewModel Synchronization => Context.Synchronization;
    public LibraryOverviewViewModel LibraryOverview { get; }

    private void OnLibraryChanged(object? sender, EventArgs args) => LibraryOverview.Refresh();
    private void OnSynchronizationChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName == nameof(Synchronization.IsPaused)) LibraryOverview.Refresh();
    }

    public string ApplicationVersion => ApplicationAssembly
                                            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()
                                            ?.InformationalVersion.Split('+')[0]
                                        ?? ApplicationAssembly.GetName().Version?.ToString()
                                        ?? "—";

    public IReadOnlyList<DependencyInformation> ApplicationDependencies { get; } =
    [
        new("Avalonia.Desktop", "12.1.3", "MIT", "https://github.com/AvaloniaUI/Avalonia"),
        new("Irihi.Lingua", "1.0.0", "MIT", "https://github.com/irihitech/Irihi.Lingua"),
        new("Lyricify-Backgrounds", "cbef8a6", "Apache-2.0", "https://github.com/WXRIW/Lyricify-Backgrounds"),
        new("Avalonia.Themes.Fluent", "12.1.3", "MIT", "https://github.com/AvaloniaUI/Avalonia"),
        new("CommunityToolkit.Mvvm", "8.4.2", "MIT", "https://github.com/CommunityToolkit/dotnet"),
        new("BASS", "2.4", "Un4seen BASS license", "https://www.un4seen.com/bass.html"),
        new("BASS.NET", "2.4.14.1", "BASS.NET license", "https://www.radio42.com/bass/bassnet.html"),
        new("BASSFLAC", "2.4.5", "Un4seen BASS add-on license", "https://www.un4seen.com/bass.html"),
        new("BASS_FX by Arthur Aminov (JOBnik!)", "2.4.12.6", "Freeware", "https://www.un4seen.com/bass.html"),
        new("BASSmix", "2.4.13.1", "Un4seen BASS add-on license", "https://www.un4seen.com/bass.html"),
        new("BASSWASAPI", "2.4.4.1", "Un4seen BASS add-on license", "https://www.un4seen.com/bass.html"),
        new("BASSASIO", "1.4.3", "Un4seen BASSASIO license", "https://www.un4seen.com/bassasio.html"),
        new("TagLibSharp", "2.3.0", "LGPL-2.1-only", "https://github.com/mono/taglib-sharp")
    ];

    public bool HasSupportedNamespaces => SupportedNamespaces.Count > 0;
    public bool HasPlayableNamespaces => PlayableNamespaces.Count > 0;
    public bool HasProviderGroups => ProviderGroups.Count > 0;
    public bool HasPluginFailures => PluginFailures.Count > 0;

    public bool GaplessPlayback
    {
        get => _playbackSettings.Get<PlaybackPreferences>().GaplessPlayback;
        set
        {
            if (!_closing && value != GaplessPlayback)
                _host.Get<PlaybackSessionService>().SetGaplessPlayback(value);
        }
    }

    public bool FadePlayback
    {
        get => _playbackSettings.Get<PlaybackPreferences>().FadePlayback;
        set
        {
            if (!_closing && value != FadePlayback)
                _playbackSettings.Apply<PlaybackPreferences>(current => current with { FadePlayback = value });
        }
    }

    public string PluginSummary => _text.Format(LanguageManager.Keys.LoadedPluginSummary, _host.Plugins.Loaded.Count,
        _host.Get<IProviderRegistry>().Providers.Count);

    private void RefreshPluginInformation()
    {
        var plugins = _host.Plugins.Loaded;
        var providers = _host.Get<IProviderRegistry>().Providers;
        var sources = _host.Get<IPlaybackSourceProviderRegistry>().Sources;
        var groups = new Dictionary<string, List<PluginInformation>>
        {
            ["MusicProviders"] = [], ["PlaybackProviders"] = [], ["LyricsProviders"] = [],
            ["InteractivePlugins"] = [], ["OtherPlugins"] = []
        };
        foreach (var provider in providers)
        {
            var plugin =
                plugins.FirstOrDefault(p => p.ProviderIds.Contains(provider.Id, StringComparer.OrdinalIgnoreCase));
            var capabilities = new List<string>();

            void Capability(bool available, string key)
            {
                if (available) capabilities.Add(_text[key]);
            }

            Capability(provider is ISearchProvider, "CapabilitySearch");
            Capability(provider is ITrackLookupProvider, "CapabilityLookup");
            Capability(provider is IPlaylistProvider, "CapabilityPlaylist");
            Capability(provider is IPlaylistCollectionProvider, "CapabilityCollections");
            Capability(provider is IDiscoveryProvider, "CapabilityDiscovery");
            Capability(provider is IListeningHistoryProvider, "ReportListening");
            Capability(provider is IRadioFeedbackProvider, "CapabilityRadioFeedback");
            Capability(provider is IPlaybackProvider, "CapabilityPlayback");
            Capability(provider is ICatalogProvider, "CapabilityCatalog");
            Capability(provider is IArtistTrackProvider, "CapabilityArtistTracks");
            Capability(provider is IArtistDiscographyProvider, "CapabilityDiscography");
            Capability(provider is ILyricsProvider, "CapabilityLyrics");
            Capability(provider is IAuthenticationProvider, "CapabilityAuthentication");
            Capability(provider is IPlaylistExportProvider, "CapabilityPlaylistExport");
            var details = new List<PluginDetail>();
            var scopes = _host.Get<SearchService>().GetNamespaces(provider);
            if (provider is ISearchProvider)
                details.Add(new PluginDetail(_text[LanguageManager.Keys.SearchSources],
                    string.Join(", ", NormalizeNamespaces(scopes))));
            var metadataNamespaces = _host.Get<MetadataService>().GetSourceNamespaces(provider);
            if (metadataNamespaces.Count > 0)
                details.Add(new PluginDetail(_text[LanguageManager.Keys.MetadataSources],
                    string.Join(", ", NormalizeNamespaces(metadataNamespaces))));
            if (provider is IPlaybackProvider playbackProvider && playbackProvider.AcceptedIdSchemes.Count > 0)
                details.Add(new PluginDetail(_text[LanguageManager.Keys.AcceptedIds],
                    string.Join(", ",
                        playbackProvider.AcceptedIdSchemes.Select(s => $"{s.Namespace}:{s.Kind ?? "*"}")
                            .Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase))));
            if (provider is ILyricsProvider lyricsProvider && lyricsProvider.AcceptedIdSchemes.Count > 0)
                details.Add(new PluginDetail(_text[LanguageManager.Keys.AcceptedIds],
                    string.Join(", ", lyricsProvider.AcceptedIdSchemes.Select(s => $"{s.Namespace}:{s.Kind ?? "*"}")
                        .Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase))));
            details.AddRange(GetPluginDetails(plugin));
            var playable = sources.FirstOrDefault(s =>
                string.Equals(s.ProviderId, provider.Id, StringComparison.OrdinalIgnoreCase));
            var category = provider switch
            {
                IPlaybackProvider => "PlaybackProviders",
                ILyricsProvider when provider is not ISearchProvider and not IPlaylistProvider => "LyricsProviders",
                _ => "MusicProviders"
            };
            groups[category].Add(new PluginInformation(provider.Descriptor.Name, provider.Id,
                provider.Descriptor.Description,
                GetPluginSummary(plugin), capabilities, GetSupportedNamespaces(provider, scopes),
                playable is null ? [] : GetPlayableNamespaces(playable), details));
        }

        foreach (var plugin in plugins)
        {
            var hasProviders = providers.Any(p => plugin.ProviderIds.Contains(p.Id, StringComparer.OrdinalIgnoreCase));
            if (!plugin.IsInteractive && hasProviders) continue;
            groups[plugin.IsInteractive ? "InteractivePlugins" : "OtherPlugins"].Add(new PluginInformation(
                plugin.Manifest.Name, plugin.Manifest.Id, "", GetPluginSummary(plugin),
                plugin.IsInteractive ? [_text[LanguageManager.Keys.InteractivePlugin]] : [], [], [], GetPluginDetails(plugin)));
        }

        ProviderGroups = groups.Where(g => g.Value.Count > 0).Select(g => new PluginProviderGroup(_text[g.Key],
            g.Value.OrderBy(p => p.Name, StringComparer.Create(_text.Culture, true))
                .ThenBy(p => p.Id, StringComparer.OrdinalIgnoreCase).ToArray())).ToArray();
        PlayableNamespaces = NormalizeNamespaces(sources.SelectMany(GetPlayableNamespaces));
        SupportedNamespaces = NormalizeNamespaces(ProviderGroups.SelectMany(g => g.Items)
            .SelectMany(p => p.SupportedNamespaces).Concat(PlayableNamespaces));
        PluginFailures = _host.Plugins.LastReport.Failures.Select(f =>
                new PluginDetail(Path.GetFileName(Path.GetDirectoryName(f.ManifestPath)) ?? f.ManifestPath, f.Error))
            .ToArray();
        PluginDependencies = plugins
            .OrderBy(plugin => plugin.Manifest.Name, StringComparer.Create(_text.Culture, true))
            .ThenBy(plugin => plugin.Manifest.Id, StringComparer.OrdinalIgnoreCase)
            .Select(plugin => new PluginDependencyGroup(
                plugin.Manifest.Name,
                plugin.Manifest.Version,
                plugin.Manifest.Dependencies.Select(dependency => new DependencyInformation(
                    dependency.Name,
                    dependency.Version,
                    dependency.License,
                    dependency.Website)).ToArray()))
            .ToArray();
        ApplicationDetails =
        [
            new PluginDetail(_text[LanguageManager.Keys.Runtime], RuntimeInformation.FrameworkDescription),
            new PluginDetail(_text[LanguageManager.Keys.Architecture], RuntimeInformation.ProcessArchitecture.ToString()),
            new PluginDetail(_text[LanguageManager.Keys.License], "GPL-3.0-only")
        ];
        foreach (var name in new[]
                 {
                     nameof(HasSupportedNamespaces), nameof(HasPlayableNamespaces), nameof(HasProviderGroups),
                     nameof(HasPluginFailures), nameof(PluginSummary)
                 }) OnPropertyChanged(name);
    }

    [RelayCommand]
    private void OpenRepository()
    {
        Process.Start(new ProcessStartInfo(RepositoryAddress)
        {
            UseShellExecute = true
        });
    }

    private string GetPluginSummary(PluginInfo? plugin)
    {
        return plugin is null ? "" : _text.Format(LanguageManager.Keys.PluginProvidedBy, plugin.Manifest.Name, plugin.Manifest.Version);
    }

    private IReadOnlyList<PluginDetail> GetPluginDetails(PluginInfo? plugin)
    {
        if (plugin is null) return [];
        var manifest = plugin.Manifest;
        return
        [
            new PluginDetail(_text[LanguageManager.Keys.PluginId], manifest.Id),
            new PluginDetail(_text[LanguageManager.Keys.EntryAssembly], manifest.EntryAssembly),
            new PluginDetail(_text[LanguageManager.Keys.Platforms],
                manifest.Platforms.Count == 0 ? _text[LanguageManager.Keys.AllPlatforms] : string.Join(", ", manifest.Platforms)),
            new PluginDetail(_text[LanguageManager.Keys.HostVersion], manifest.MinimumHostVersion),
            new PluginDetail(_text[LanguageManager.Keys.Permissions],
                manifest.Permissions.Count == 0 ? _text[LanguageManager.Keys.NoPermissions] : string.Join(", ", manifest.Permissions))
        ];
    }

    private static IReadOnlyList<string> GetSupportedNamespaces(IMusicProvider provider, IReadOnlyList<string> scopes)
    {
        var namespaces = new List<string>(scopes);
        if (provider is ILyricsProvider lyrics) namespaces.AddRange(lyrics.AcceptedIdSchemes.Select(s => s.Namespace));
        if (provider is IPlaybackProvider playback)
            namespaces.AddRange(playback.AcceptedIdSchemes.Select(s => s.Namespace));
        return NormalizeNamespaces(namespaces);
    }

    private static IReadOnlyList<string> GetPlayableNamespaces(PlaybackSourceProviderRegistration source)
    {
        return NormalizeNamespaces(source.AcceptedIdSchemes.Select(s => s.Namespace));
    }

    private static IReadOnlyList<string> NormalizeNamespaces(IEnumerable<string> namespaces)
    {
        return namespaces
            .Where(ns => !string.IsNullOrWhiteSpace(ns)).Select(ns => ns.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase).ToArray();
    }

    public override Task ActivateAsync()
    {
        LibraryOverview.Refresh();
        RefreshPluginInformation();
        return Task.CompletedTask;
    }

    protected override void RefreshLocalizedProperties()
    {
        base.RefreshLocalizedProperties();
        LibraryOverview.Refresh();
        RefreshPluginInformation();
    }

    public override async ValueTask DisposeAsync()
    {
        _closing = true;
        Context.LibraryChanged -= OnLibraryChanged;
        Synchronization.PropertyChanged -= OnSynchronizationChanged;
        _playbackSubscription.Dispose();
        await base.DisposeAsync();
    }
}
