using System.Net;
using LemonNeo.Abstractions.Plugins;
using LemonNeo.Abstractions.Providers;
using LemonNeo.Abstractions.Storage;
using LemonNeo.Core.Music;
using Microsoft.Extensions.Logging;

namespace LemonNeo.Plugin.AppleMusic;

public sealed partial class AppleMusicPlugin : ILemonPlugin, IWebAuthenticationProvider, IEditablePlaylistProvider,
    IPagedSearchProvider, ICatalogProvider, IPlaylistSearchProvider, ITrackLookupProvider, IArtistDiscographyProvider,
    IPasswordAuthenticationProvider, ILyricsProvider
{
    private readonly SemaphoreSlim _sessionGate = new(1, 1);
    private ICredentialVault _vault = null!;
    private HttpClient _http = null!;
    private WebPlayer _player = null!;
    private ILogger<AppleMusicPlugin>? _logger;
    private NativeBridge? _bridge;
    private volatile bool _nativeSignedIn;
    private volatile Session? _session;

    internal static readonly ProviderIcon? BrandIcon = ProviderIcon.TryFromResource(
        typeof(AppleMusicPlugin).Assembly, "LemonNeo.Plugin.AppleMusic.provider-icon.svg");

    public PluginDescriptor Descriptor { get; } = new("LemonNeo.Plugin.AppleMusic", "Apple Music", "1.1.0");
    public string Id => MusicIdNamespaces.AppleMusic;
    ProviderDescriptor IMusicProvider.Descriptor => new(
        "Apple Music", "Search Apple Music, fetch timed lyrics and manage library playlists and favorites.")
    {
        Icon = BrandIcon
    };
    public AuthenticationState State => _session?.State ?? new AuthenticationState(false);

    public ValueTask InitializeAsync(IPluginContext context, CancellationToken cancellationToken) =>
        InitializeAsync(context, new SocketsHttpHandler
        {
            Proxy = context.NetworkProxy, UseCookies = false, AllowAutoRedirect = false,
            AutomaticDecompression = DecompressionMethods.All
        }, cancellationToken, enableNative: true);

    internal async ValueTask InitializeAsync(IPluginContext context, HttpMessageHandler handler,
        CancellationToken cancellationToken = default, bool enableNative = false)
    {
        _vault = context.Credentials;
        _logger = context.LoggerFactory.CreateLogger<AppleMusicPlugin>();
        _http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(30) };
        _player = new WebPlayer(_http);
        if (enableNative)
            await InitializeNativeAsync(context, cancellationToken);
        if (_session is null && await ReadSavedAsync(SessionKey, cancellationToken) is { Storefront.Length: 2 } account)
            _session = CreateSession(account);
        context.RegisterProvider(this);
        context.RegisterProvider(new AppleMusicPlaybackProvider(this,
            context.LoggerFactory.CreateLogger<AppleMusicPlaybackProvider>()));
    }

    public ValueTask ShutdownAsync(CancellationToken cancellationToken)
    {
        _session = null;
        _nativeSignedIn = false;
        _http.Dispose();
        if (_bridge is not null)
        {
            var bridge = _bridge;
            _bridge = null;
            return new ValueTask(DisposeBridgeAsync(bridge));
        }
        return ValueTask.CompletedTask;
    }

    private async Task DisposeBridgeAsync(NativeBridge bridge)
    {
        try { await bridge.DisposeAsync(); }
        catch (Exception error) { _logger?.LogWarning(error, "Could not stop the Apple Music native helper."); }
    }
}
