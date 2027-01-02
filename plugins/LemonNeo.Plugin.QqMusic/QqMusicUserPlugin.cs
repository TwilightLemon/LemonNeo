using System.Globalization;
using LemonNeo.Abstractions.Plugins;
using LemonNeo.Abstractions.Providers;
using LemonNeo.Abstractions.Storage;
using LemonNeo.Core.Music;
using Microsoft.Extensions.Logging;

namespace LemonNeo.Plugin.QqMusic;

public sealed partial class QqMusicUserPlugin :
    ILemonPlugin,
    IMusicProvider,
    ITrackLookupProvider,
    IPlaylistProvider,
    IEditablePlaylistProvider,
    IPlaylistCollectionProvider,
    IWebAuthenticationProvider,
    IPagedSearchProvider,
    IArtistDiscographyProvider,
    IDiscoveryProvider,
    ICatalogProvider
{
    private const string ProviderId = MusicIdNamespaces.QQMusic;
    private QqMusicApiClient? _api;
    private QqMusicCredentials? _authentication;
    private ICredentialVault? _credentials;
    private ILogger<QqMusicUserPlugin>? _logger;
    private HttpClient? _http;
    private HttpClient? _playbackClient;

    internal static readonly ProviderIcon? BrandIcon = ProviderIcon.TryFromResource(
        typeof(QqMusicUserPlugin).Assembly, "LemonNeo.Plugin.QqMusic.provider-icon.svg");

    public PluginDescriptor Descriptor { get; } = new(
        "LemonNeo.Plugin.QqMusic",
        "QQ Music User Library",
        "1.0.0");

    public async ValueTask InitializeAsync(IPluginContext context, CancellationToken cancellationToken)
    {
        _http = new HttpClient(new SocketsHttpHandler { UseCookies = false, AllowAutoRedirect = false })
        {
            Timeout = TimeSpan.FromSeconds(15)
        };
        _logger = context.LoggerFactory.CreateLogger<QqMusicUserPlugin>();

        await InitializeSessionAsync(context.Credentials, new QqMusicApiClient(_http), cancellationToken);
        _playbackClient = context.HttpClientFactory.CreateClient("LemonNeo.Plugin.QqMusic.Playback");
        _playbackClient.Timeout = TimeSpan.FromSeconds(20);
        context.RegisterProvider(this);
        context.RegisterProvider(new QqMusicPlaybackProvider(
            _playbackClient,
            this,
            context.LoggerFactory.CreateLogger<QqMusicPlaybackProvider>()));
    }

    public ValueTask ShutdownAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        _authentication = null;
        State = new AuthenticationState(false);
        _api = null;
        _http?.Dispose();
        _http = null;
        _playbackClient?.Dispose();
        _playbackClient = null;
        _credentials = null;
        _logger = null;
        return ValueTask.CompletedTask;
    }

    public string Id => ProviderId;

    ProviderDescriptor IMusicProvider.Descriptor => new(
        CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "zh" ? "QQ 音乐" : "QQ Music",
        "Imports the authenticated user's created and followed playlists, followed albums, and purchased QQ Music albums.")
    {
        Icon = BrandIcon
    };

    private static T Required<T>(T? value) where T : class
    {
        return value ?? throw new InvalidOperationException("The QQ Music plugin is not initialized.");
    }
}
