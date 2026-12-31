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
using Microsoft.Extensions.Logging;

namespace LemonNeo.Plugin.AppleMusic;

public sealed partial class AppleMusicPlugin : ILemonPlugin, IWebAuthenticationProvider, IEditablePlaylistProvider,
    IPagedSearchProvider, ICatalogProvider, IPlaylistSearchProvider, ITrackLookupProvider, IArtistTrackProvider,
    IPasswordAuthenticationProvider, IPlaybackProvider
{
    private const string SessionKey = "apple-music-web";
    private const string NativeSessionKey = "apple-music-native";
    private static readonly WebLoginOption Login = new("Apple Music", new Uri("https://music.apple.com/"));
    private readonly SemaphoreSlim _sessionGate = new(1, 1);
    private ICredentialVault _vault = null!;
    private HttpClient _http = null!;
    private WebPlayer _player = null!;
    private ILogger<AppleMusicPlugin>? _logger;
    private NativeBridge? _bridge;
    private volatile bool _nativeSignedIn;
    private volatile Session? _session;

    public PluginDescriptor Descriptor { get; } = new("LemonNeo.Plugin.AppleMusic", "Apple Music", "1.1.0");
    public string Id => MusicIdNamespaces.AppleMusic;
    ProviderDescriptor IMusicProvider.Descriptor => new("Apple Music", "Search Apple Music and manage library playlists and favorites.");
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
    }

    private async Task InitializeNativeAsync(IPluginContext context, CancellationToken cancellationToken)
    {
        if (NativeBridge.FindExecutable() is not { } executable)
            return;
        _bridge = new NativeBridge(executable, Path.Combine(context.CacheDirectory, "native"),
            context.NetworkProxy, _logger!);
        try
        {
            var saved = await ReadSavedAsync(NativeSessionKey, cancellationToken);
            var status = await _bridge.GetSessionStatusAsync(cancellationToken);
            if (status is { SignedIn: true, HasStoreSession: true, UserToken.Length: > 0 })
            {
                var account = new SavedAccount(
                    status.UserToken!, status.Storefront ?? saved?.Storefront ?? "us",
                    status.AccountName ?? saved?.Name,
                    status.AccountId ?? saved?.ProfileId, saved?.Avatar);
                await _vault.SetSecretAsync(NativeSessionKey, JsonSerializer.Serialize(account),
                    cancellationToken);
                _session = CreateSession(account);
                _nativeSignedIn = true;
            }
            else if (!status.SignedIn && saved is not null)
            {
                await _vault.DeleteSecretAsync(NativeSessionKey, cancellationToken);
            }
        }
        catch (Exception error) when (!cancellationToken.IsCancellationRequested &&
                                      error is NativeBridgeException or OperationCanceledException or IOException or TimeoutException)
        {
            _logger?.LogWarning(error, "Could not start or inspect the Apple Music native helper.");
        }
    }

    private async Task<SavedAccount?> ReadSavedAsync(string key, CancellationToken cancellationToken)
    {
        if (await _vault.GetSecretAsync(key, cancellationToken) is not { } json) return null;
        try
        {
            if (JsonSerializer.Deserialize<SavedAccount>(json) is { Storefront.Length: 2 } account &&
                ValidToken(account.UserToken))
                return account;
        }
        catch (JsonException)
        {
            // A damaged session must not prevent a fresh login.
        }
        return null;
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

    public Task<IReadOnlyList<AuthMethod>> GetAvailableMethodsAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<AuthMethod>>(
            _bridge is null ? [AuthMethod.Browser] : [AuthMethod.Browser, AuthMethod.Password]);

    public IReadOnlyList<WebLoginOption> CreateWebLoginOptions() => [Login];

    public Task<AuthenticationState> AuthenticateAsync(AuthenticationRequest request,
        CancellationToken cancellationToken = default) =>
        throw new ProviderException(request.Method == AuthMethod.Password
            ? "Use the interactive password sign-in for Apple Music."
            : "Sign in through the Apple Music website.");

    public async Task<PasswordSignInResult> BeginPasswordSignInAsync(string email, string password,
        CancellationToken cancellationToken = default)
    {
        var bridge = RequireBridge();
        try
        {
            var result = await bridge.BeginLoginAsync(email, password, cancellationToken);
            return await NativeStepAsync(result, email, cancellationToken);
        }
        catch (NativeBridgeException error)
        {
            throw new ProviderException(error.Message, error);
        }
    }

    public async Task<PasswordSignInResult> ContinuePasswordSignInAsync(string response,
        CancellationToken cancellationToken = default)
    {
        var bridge = RequireBridge();
        try
        {
            var result = await bridge.VerifyLoginAsync(response, cancellationToken);
            return await NativeStepAsync(result, "", cancellationToken);
        }
        catch (NativeBridgeException error)
        {
            throw new ProviderException(error.Message, error);
        }
    }

    private async Task<PasswordSignInResult> NativeStepAsync(NativeLoginState result, string email,
        CancellationToken cancellationToken)
    {
        if (result.Status == "twoFactor")
        {
            var prompt = result.SmsNumber is { Length: > 0 } number
                ? $"Enter the verification code Apple sent to {number}."
                : "Enter the verification code shown on your trusted Apple device.";
            return new PasswordSignInResult(null,
                new PasswordSignInChallenge(prompt, Secret: true, result.CodeSent, result.SmsNumber));
        }
        if (result is not { Status: "signedIn", UserToken.Length: > 0, Storefront.Length: 2 })
            throw new ProviderException("Apple Music returned an incomplete sign-in result.");

        var account = new SavedAccount(
            result.UserToken,
            result.Storefront.ToLowerInvariant(),
            result.AccountName ?? (email.Length > 0 ? email : "Apple Music"),
            result.AccountId ?? result.Storefront,
            null);
        await _sessionGate.WaitAsync(cancellationToken);
        try
        {
            await _vault.SetSecretAsync(NativeSessionKey, JsonSerializer.Serialize(account), cancellationToken);
            await _vault.DeleteSecretAsync(SessionKey, cancellationToken);
            _session = CreateSession(account);
            _nativeSignedIn = true;
            return new PasswordSignInResult(_session.State);
        }
        finally { _sessionGate.Release(); }
    }

    private NativeBridge RequireBridge() =>
        _bridge ?? throw new ProviderException("The Apple Music native helper is not installed.");

    private async Task TrySignOutNativeAsync()
    {
        if (_bridge is not { } bridge) return;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        try
        {
            await bridge.SignOutAsync(timeout.Token);
        }
        catch (Exception error) when (error is NativeBridgeException or OperationCanceledException or IOException
                                          or TimeoutException)
        {
            _logger?.LogWarning(error, "Could not clear the Apple Music native session.");
        }
    }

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
            await _vault.DeleteSecretAsync(NativeSessionKey, cancellationToken);
            await TrySignOutNativeAsync();
            _nativeSignedIn = false;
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
            await TrySignOutNativeAsync();
            await _vault.DeleteSecretAsync(SessionKey, cancellationToken);
            await _vault.DeleteSecretAsync(NativeSessionKey, cancellationToken);
            _session = null;
            _nativeSignedIn = false;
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
