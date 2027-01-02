using System.Globalization;
using System.Net;
using LemonNeo.Abstractions.Plugins;
using LemonNeo.Abstractions.Providers;
using LemonNeo.Abstractions.Settings;
using LemonNeo.Abstractions.Storage;
using LemonNeo.Core.Music;
using Microsoft.Extensions.Logging;

namespace LemonNeo.Plugin.Kugou;

public sealed partial class KugouUserPlugin :
    ILemonPlugin,
    IMusicProvider,
    IQrCodeAuthenticationProvider,
    IWebAuthenticationProvider,
    IPlaylistSearchProvider,
    IEditablePlaylistProvider,
    IPlaylistCollectionProvider,
    IPagedSearchProvider,
    IArtistDiscographyProvider,
    ITrackLookupProvider,
    IDiscoveryProvider,
    ICatalogProvider
{
    private const string ProviderId = MusicIdNamespaces.KugouMusic;
    private readonly SemaphoreSlim _sessionGate = new(1, 1);
    private readonly CancellationTokenSource _lifetime = new();
    private readonly HttpMessageHandler? _handler;
    private HttpClient? _http;
    private KugouApiClient? _api;
    private ILogger? _logger;
    private ICredentialVault? _credentials;
    private ISettingsScope? _settings;
    private volatile KugouSessionState? _session;

    internal static readonly ProviderIcon? BrandIcon = ProviderIcon.TryFromResource(
        typeof(KugouUserPlugin).Assembly, "LemonNeo.Plugin.Kugou.provider-icon.svg");

    public KugouUserPlugin()
    {
    }

    internal KugouUserPlugin(HttpMessageHandler handler, bool webEnabled = false)
    {
        _handler = handler;
        _webEnabled = webEnabled;
    }

    public string Id => ProviderId;
    public PluginDescriptor Descriptor { get; } = new("LemonNeo.Plugin.Kugou", "Kugou Music User Library", "1.0.0");

    ProviderDescriptor IMusicProvider.Descriptor => new(
        CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "zh" ? "酷狗音乐" : "Kugou Music",
        "Searches Kugou Music and imports playlists, saved albums and purchases.")
    {
        Icon = BrandIcon
    };

    private KugouApiClient Api => _api ?? throw new InvalidOperationException("Kugou Music is not initialized.");

    public async ValueTask InitializeAsync(IPluginContext context, CancellationToken cancellationToken)
    {
        _logger = context.LoggerFactory.CreateLogger<KugouUserPlugin>();
        _settings = context.Settings;
        _credentials = context.Credentials;
        await _settings.RegisterAsync(nameof(AccountSettings), new AccountSettings(), cancellationToken: cancellationToken);
        _http = new HttpClient(_handler ?? new SocketsHttpHandler
        {
            UseCookies = false,
            AllowAutoRedirect = false,
            AutomaticDecompression = DecompressionMethods.All,
            Proxy = context.NetworkProxy
        }) { Timeout = TimeSpan.FromSeconds(15) };

        var saved = await ReadSessionAsync(cancellationToken);
        _api = new KugouApiClient(_http, saved?.Mid ?? Guid.NewGuid().ToString("N"));
        if (saved is not null) await RestoreSessionAsync(saved, cancellationToken);
        context.RegisterProvider(this);
        context.RegisterProvider(new KugouPlaybackProvider(_http, Api, this));
    }

    public async ValueTask ShutdownAsync(CancellationToken cancellationToken)
    {
        await _lifetime.CancelAsync();
        await _sessionGate.WaitAsync(CancellationToken.None);
        try
        {
            _http?.Dispose();
            _http = null;
            _api = null;
            _settings = null;
            _credentials = null;
            _session = null;
            State = new AuthenticationState(false);
        }
        finally
        {
            _sessionGate.Release();
            _lifetime.Dispose();
        }
    }
}
