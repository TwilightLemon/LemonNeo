using System.Globalization;
using LemonNeo.Abstractions.Plugins;
using LemonNeo.Abstractions.Providers;
using LemonNeo.Abstractions.Settings;
using LemonNeo.Abstractions.Storage;
using LemonNeo.Core.Music;
using Microsoft.Extensions.Logging;

namespace LemonNeo.Plugin.Netease;

public sealed partial class NeteaseUserPlugin :
    ILemonPlugin,
    IMusicProvider,
    ITrackLookupProvider,
    IPlaylistProvider,
    IEditablePlaylistProvider,
    IWebAuthenticationProvider,
    IPagedSearchProvider,
    IArtistDiscographyProvider,
    IDiscoveryProvider,
    ICatalogProvider
{
    private const string ProviderId = MusicIdNamespaces.NeteaseMusic;
    private readonly HttpMessageHandler? _handler;
    private ICredentialVault? _credentials;
    private ILogger<NeteaseUserPlugin>? _logger;
    private ISettingsScope? _settings;
    private NeteaseApiClient? _api;
    private NeteaseApiClient Api => Required(_api);

    internal static readonly ProviderIcon? BrandIcon = ProviderIcon.TryFromResource(
        typeof(NeteaseUserPlugin).Assembly, "LemonNeo.Plugin.Netease.provider-icon.svg");

    public NeteaseUserPlugin()
    {
    }

    internal NeteaseUserPlugin(HttpMessageHandler handler) => _handler = handler;

    public PluginDescriptor Descriptor { get; } = new(
        "LemonNeo.Plugin.Netease",
        "Netease User Library",
        "1.0.0");

    public async ValueTask InitializeAsync(IPluginContext context, CancellationToken cancellationToken)
    {
        _settings = context.Settings;
        await _settings.RegisterAsync(nameof(AccountSettings), new AccountSettings(),
            cancellationToken: cancellationToken);
        _credentials = context.Credentials;
        _logger = context.LoggerFactory.CreateLogger<NeteaseUserPlugin>();
        var cookie = await _credentials.GetSecretAsync(CookieKey, cancellationToken);
        var client = new HttpClient(_handler ?? new SocketsHttpHandler { UseCookies = false, AllowAutoRedirect = false })
        {
            Timeout = TimeSpan.FromSeconds(15)
        };
        _api = new NeteaseApiClient(client);
        await RestoreSessionAsync(cookie, _settings.Get<AccountSettings>(), cancellationToken);
        context.RegisterProvider(this);
        context.RegisterProvider(new NeteasePlaybackProvider(this));
    }

    public ValueTask ShutdownAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        _session = null;
        _api?.Dispose();
        _api = null;
        _settings = null;
        _credentials = null;
        _logger = null;
        State = new AuthenticationState(false);
        return ValueTask.CompletedTask;
    }

    public string Id => ProviderId;

    ProviderDescriptor IMusicProvider.Descriptor => new(
        CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "zh" ? "网易云音乐" : "Netease Music",
        "Netease Music library, playlists and recommendations.")
    {
        Icon = BrandIcon
    };

    private static T Required<T>(T? value) where T : class
    {
        return value ?? throw new InvalidOperationException("The Netease plugin is not initialized.");
    }
}
