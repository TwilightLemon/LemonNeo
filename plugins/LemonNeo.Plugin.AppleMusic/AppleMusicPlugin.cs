using System.Net;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using LemonNeo.Abstractions.Plugins;
using LemonNeo.Abstractions.Providers;
using LemonNeo.Abstractions.Storage;
using LemonNeo.Core.Exceptions;
using LemonNeo.Core.Music;

namespace LemonNeo.Plugin.AppleMusic;

public sealed partial class AppleMusicPlugin : ILemonPlugin, IWebAuthenticationProvider, IEditablePlaylistProvider,
    IPagedSearchProvider, ICatalogProvider, IPlaylistSearchProvider, ITrackLookupProvider, IArtistTrackProvider
{
    private const string SessionKey = "apple-music-web";
    private static readonly WebLoginOption Login = new("Apple Music", new Uri("https://music.apple.com/"));
    private readonly SemaphoreSlim _sessionGate = new(1, 1);
    private ICredentialVault _vault = null!;
    private HttpClient _http = null!;
    private WebPlayer _player = null!;
    private volatile Session? _session;

    public PluginDescriptor Descriptor { get; } = new("LemonNeo.Plugin.AppleMusic", "Apple Music", "1.0.0");
    public string Id => MusicIdNamespaces.AppleMusic;
    ProviderDescriptor IMusicProvider.Descriptor => new("Apple Music", "Search Apple Music and manage library playlists and favorites.");
    public AuthenticationState State => _session?.State ?? new AuthenticationState(false);

    public ValueTask InitializeAsync(IPluginContext context, CancellationToken cancellationToken) =>
        InitializeAsync(context, new SocketsHttpHandler
        {
            Proxy = context.NetworkProxy, UseCookies = false, AllowAutoRedirect = false,
            AutomaticDecompression = DecompressionMethods.All
        }, cancellationToken);

    internal async ValueTask InitializeAsync(IPluginContext context, HttpMessageHandler handler,
        CancellationToken cancellationToken = default)
    {
        _vault = context.Credentials;
        _http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(30) };
        _player = new WebPlayer(_http);
        if (await _vault.GetSecretAsync(SessionKey, cancellationToken) is { } json)
        {
            try
            {
                if (JsonSerializer.Deserialize<SavedAccount>(json) is { Storefront.Length: 2 } account &&
                    ValidToken(account.UserToken))
                    _session = CreateSession(account);
            }
            catch (JsonException)
            {
                // A damaged session must not prevent a fresh login.
            }
        }
        context.RegisterProvider(this);
    }

    public ValueTask ShutdownAsync(CancellationToken cancellationToken)
    {
        _session = null;
        _http.Dispose();
        return ValueTask.CompletedTask;
    }

    public Task<IReadOnlyList<AuthMethod>> GetAvailableMethodsAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<AuthMethod>>([AuthMethod.Browser]);

    public IReadOnlyList<WebLoginOption> CreateWebLoginOptions() => [Login];

    public Task<AuthenticationState> AuthenticateAsync(AuthenticationRequest request,
        CancellationToken cancellationToken = default) =>
        throw new ProviderException("Sign in through the Apple Music website.");

    public async Task<AuthenticationState?> CompleteWebLoginAsync(WebLoginRequest request,
        CancellationToken cancellationToken = default)
    {
        if (request.Option != Login) return null;
        var cookie = request.Cookies.FirstOrDefault(c => c.Name == "media-user-token" && !c.Expired &&
            c.Domain.TrimStart('.').Equals(Login.StartUri.Host, StringComparison.OrdinalIgnoreCase) &&
            ValidToken(c.Value));
        if (cookie is null) return null;

        await _sessionGate.WaitAsync(cancellationToken);
        try
        {
            var client = new AppleMusicClient(_player, cookie.Value);
            var storefront = await client.GetStorefrontAsync(cancellationToken);
            var profile = await client.GetProfileAsync(cancellationToken);
            var account = new SavedAccount(cookie.Value, storefront, profile?.Name, profile?.Id, profile?.Avatar);
            await _vault.SetSecretAsync(SessionKey, JsonSerializer.Serialize(account), cancellationToken);
            _session = CreateSession(account);
            return State;
        }
        finally { _sessionGate.Release(); }
    }

    public async Task SignOutAsync(CancellationToken cancellationToken = default)
    {
        await _sessionGate.WaitAsync(cancellationToken);
        try
        {
            await _vault.DeleteSecretAsync(SessionKey, cancellationToken);
            _session = null;
        }
        finally { _sessionGate.Release(); }
    }

    private static bool ValidToken(string? token) => token is { Length: > 0 and <= 8192 } &&
        token.All(c => c is >= '!' and <= '~' and not ';' and not ',');

    private Session CreateSession(SavedAccount saved)
    {
        // Storefront identifies a territory, never a user. Without a social profile, isolate
        // mirrors by authorization rather than risking a sync with another account.
        var id = saved.ProfileId ?? "session-" +
            Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(saved.UserToken)).AsSpan(0, 12));
        var state = new AuthenticationState(true,
            saved.Name ?? $"Apple Music ({saved.Storefront.ToUpperInvariant()})", id, saved.Avatar);
        return new Session(state, new AppleMusicClient(_player, saved.UserToken, saved.Storefront));
    }

    private Session Current => _session ?? throw new ProviderException("Sign in to Apple Music first.");

    public async IAsyncEnumerable<RemotePlaylistSummary> GetUserPlaylistsAsync(
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var session = Current;
        await foreach (var playlist in session.Client.GetPlaylistsAsync(cancellationToken))
        {
            if (!ReferenceEquals(session, _session)) throw new ProviderException("Apple Music account changed.");
            yield return playlist;
        }
    }

    public async Task<RemotePlaylist?> GetPlaylistAsync(string playlistId, CancellationToken cancellationToken = default)
    {
        if (playlistId.StartsWith(AppleMusicClient.PublicPrefix, StringComparison.Ordinal))
            return await CatalogClient.GetPublicPlaylistAsync(playlistId, cancellationToken);
        var session = Current;
        var result = await session.Client.GetPlaylistAsync(playlistId, cancellationToken);
        if (!ReferenceEquals(session, _session)) throw new ProviderException("Apple Music account changed.");
        return result;
    }

    private sealed record SavedAccount(string UserToken, string Storefront, string? Name, string? ProfileId, Uri? Avatar)
    {
        public override string ToString() => "[Apple Music account]";
    }

    private sealed record Session(AuthenticationState State, AppleMusicClient Client);
}
