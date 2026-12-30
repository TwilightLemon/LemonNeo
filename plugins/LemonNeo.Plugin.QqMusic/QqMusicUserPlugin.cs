using System.Globalization;
using System.Runtime.CompilerServices;
using LemonNeo.Abstractions.Plugins;
using LemonNeo.Abstractions.Providers;
using LemonNeo.Abstractions.Storage;
using LemonNeo.Core.Exceptions;
using LemonNeo.Core.Music;
using Microsoft.Extensions.Logging;

namespace LemonNeo.Plugin.QqMusic;

public sealed record AccountSettings(string? UserId = null, string? Nickname = null, string? AvatarUri = null);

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
    private const string ProviderId = "qqmusic";
    private QqMusicApiClient? _api;
    private QqMusicCredentials? _authentication;
    private ICredentialVault? _credentials;
    private ILogger<QqMusicUserPlugin>? _logger;
    private QqMusicPlaybackProvider? _playbackProvider;

    public AuthenticationState State { get; private set; } = new(false);

    public Task<IReadOnlyList<AuthMethod>> GetAvailableMethodsAsync(
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult<IReadOnlyList<AuthMethod>>([AuthMethod.Browser]);
    }

    public Task<AuthenticationState> AuthenticateAsync(
        AuthenticationRequest request,
        CancellationToken cancellationToken = default) =>
        throw new ProviderException("Unsupported QQ Music authentication method.");

    public async Task SignOutAsync(CancellationToken cancellationToken = default)
    {
        await _sessionGate.WaitAsync(cancellationToken);
        try
        {
            await Required(_credentials).DeleteSecretAsync(SessionKey, cancellationToken);
            _authentication = null;
            State = new AuthenticationState(false);
        }
        finally
        {
            _sessionGate.Release();
        }
    }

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
        var playbackClient = context.HttpClientFactory.CreateClient("LemonNeo.Plugin.QqMusic.Playback");
        playbackClient.Timeout = TimeSpan.FromSeconds(20);
        _playbackProvider = new QqMusicPlaybackProvider(
            playbackClient,
            this,
            context.LoggerFactory.CreateLogger<QqMusicPlaybackProvider>());
        context.RegisterProvider(this);
        context.RegisterProvider(_playbackProvider);
    }

    public ValueTask ShutdownAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        _authentication = null;
        State = new AuthenticationState(false);
        _api = null;
        _http?.Dispose();
        _http = null;
        _playbackProvider = null;
        _credentials = null;
        _logger = null;
        return ValueTask.CompletedTask;
    }

    public string Id => ProviderId;

    ProviderDescriptor IMusicProvider.Descriptor => new(
        CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "zh" ? "QQ 音乐" : "QQ Music",
        "Imports the authenticated user's created and followed playlists, followed albums, and purchased QQ Music albums.");

    public async IAsyncEnumerable<RemotePlaylistCollection> GetUserPlaylistCollectionsAsync(
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var api = Required(_api);
        var created = await WithSessionAsync(api.GetOwnedPlaylistsAsync, cancellationToken);
        yield return new RemotePlaylistCollection(
            "created",
            "我创建的歌单",
            created.Select(item => item.Summary).ToArray());

        var followed = await WithSessionAsync(api.GetFollowedPlaylistsAsync, cancellationToken);
        yield return new RemotePlaylistCollection(
            "followed",
            "我收藏的歌单",
            followed);

        var followedAlbums = await WithSessionAsync(api.GetFollowedAlbumsAsync, cancellationToken);
        yield return new RemotePlaylistCollection(
            "followed-albums",
            "我收藏的专辑",
            followedAlbums);

        var purchased = await WithSessionAsync(api.GetPurchasedAlbumsAsync, cancellationToken);
        yield return new RemotePlaylistCollection(
            "purchased-albums",
            "我购买的专辑",
            purchased);
    }

    public async IAsyncEnumerable<RemotePlaylistSummary> GetUserPlaylistsAsync(
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        await foreach (var collection in GetUserPlaylistCollectionsAsync(cancellationToken))
        foreach (var playlist in collection.Playlists)
        {
            cancellationToken.ThrowIfCancellationRequested();
            yield return playlist;
        }
    }

    public Task<RemotePlaylist?> GetPlaylistAsync(
        string playlistId,
        CancellationToken cancellationToken = default)
    {
        var (kind, remoteId) = ParseRemotePlaylistId(playlistId);
        var api = Required(_api);
        return kind switch
        {
            "playlist" => WithSessionAsync(async (session, ct) =>
            {
                var remote = await api.GetPlaylistAsync(session, remoteId, ct);
                if (remote is null) return null;
                var owned = (await api.GetOwnedPlaylistsAsync(session, ct))
                    .FirstOrDefault(item => item.Summary.Id == remote.Id);
                return owned is null ? remote : remote with
                {
                    IsEditable = owned.Summary.IsEditable && !owned.Summary.IsFavorites,
                    IsFavorites = owned.Summary.IsFavorites
                };
            }, cancellationToken),
            "album" => WithSessionAsync((session, ct) => api.GetAlbumAsync(session, remoteId, ct), cancellationToken),
            _ => throw new ProviderException($"Unsupported QQ Music collection type '{kind}'.")
        };
    }

    public async Task<Track?> GetTrackAsync(string trackId, CancellationToken cancellationToken = default) =>
        await Required(_api).GetTrackAsync(await EnsureSessionAsync(cancellationToken), trackId, cancellationToken);

    public static long CalculateGtk(string qqmusicKey)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(qqmusicKey);
        long hash = 5381;
        unchecked
        {
            foreach (var character in qqmusicKey) hash += (hash << 5) + character;
        }

        return hash & 0x7fffffff;
    }

    private static bool TryNormalizeUserId(string value, out string userId)
    {
        var normalized = value.Trim().Trim('"');
        if (normalized.StartsWith('o') || normalized.StartsWith('O')) normalized = normalized[1..];

        if (ulong.TryParse(normalized, NumberStyles.None, CultureInfo.InvariantCulture, out var parsed) &&
            parsed > 0)
        {
            userId = parsed.ToString(CultureInfo.InvariantCulture);
            return true;
        }

        userId = string.Empty;
        return false;
    }

    internal static (string Kind, string Id) ParseRemotePlaylistId(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
            throw new ProviderException("A QQ Music playlist or album id is required.");

        var separator = value.IndexOf(':');
        var kind = separator < 0 ? "playlist" : value[..separator].ToLowerInvariant();
        var remoteId = separator < 0 ? value : value[(separator + 1)..];
        var valid = kind switch
        {
            "playlist" => remoteId.All(char.IsAsciiDigit),
            "album" => remoteId.All(char.IsAsciiLetterOrDigit),
            _ => false
        };
        if (!valid || remoteId.Length == 0 || remoteId.Length > 128)
            throw new ProviderException(
                "QQ Music ids must use playlist:<numeric-id> or album:<album-mid>.");

        return (kind, remoteId);
    }



    private static Uri? TryCreateUri(string? value)
    {
        return Uri.TryCreate(value, UriKind.Absolute, out var uri) ? uri : null;
    }

    private static T Required<T>(T? value) where T : class
    {
        return value ?? throw new InvalidOperationException("The QQ Music plugin is not initialized.");
    }
}
