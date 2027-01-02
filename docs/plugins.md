# Plugins

Lemon Neo owns the library, playback session, built-in BASS audio engine, caches and user interface.
Plugins provide music services, playback sources, lyrics, desktop lyric effects, metadata, accounts and system media integration.

A plugin is a directory containing a `plugin.json` manifest and an entry assembly. It is loaded into
its own `AssemblyLoadContext`, so it can ship whatever it depends on without conflicting with the
host or with other plugins, and it can be shut down and unloaded independently.

## Capabilities

A plugin registers any combination of the following services on the host. A single plugin often
provides several: a music service plugin typically implements search, lookup, playlists, and
authentication together.

| Capability | Contract | What it adds to the app |
| --- | --- | --- |
| Music provider | `IMusicProvider` | Identity for a source of tracks |
| Search | `ISearchProvider` | Keyword search with limits and selectable source namespaces |
| Paged search | `IPagedSearchProvider` | One-based search pages and per-source continuation |
| Track lookup | `ITrackLookupProvider` | Exact retrieval by namespace, kind and value |
| Playlist source | `IPlaylistProvider` | Remote playlists and their tracks |
| Online playlist editing | `IEditablePlaylistProvider` | Creates, renames, deletes, changes membership and reorders tracks in owned playlists |
| Playlist collections | `IPlaylistCollectionProvider` | Named groups of user playlists (owned, followed, purchased, …) |
| Recommendations | `IDiscoveryProvider` | Signed-in home sections, chart links and radio batches |
| Listening history | `IListeningHistoryProvider` | Opt-in history for an authenticated account |
| Personal radio feedback | `IRadioFeedbackProvider` | Explicit dismissal of a recommendation |
| Playlist export | `IPlaylistExportProvider` | Pushes a local playlist back to the service |
| Playback source | `IPlaybackProvider` | Resolves a track to a playable stream at a requested quality |
| Lyrics | `ILyricsProvider` | Timed lyrics, translations, romanization |
| Desktop lyric effects | `ILyricEffectPlugin` | Optional native renderers in the lyric effects window |
| Catalog | `ICatalogProvider` | Album and artist search and detail lookup |
| Automatic artist filtering | `IAutomaticArtistFilter` | Platform-specific checks on inferred artist matches |
| Artist tracks | `IArtistTrackProvider` | Ordered pages of recordings for a catalog artist |
| Artist discography | `IArtistDiscographyProvider` | Independently sorted track and album pages |
| Authentication | `IAuthenticationProvider` | Account state, available sign-in methods and sign-out |
| System integration | `IInteractivePlugin` | Publishes playback to the OS and routes its controls back |

Each capability is discovered through its interface, so the host knows at runtime which plugins can
search, resolve playback sources or supply lyrics. The
`Capabilities` section of each plugin's detail page lists exactly what it registered.

For one-way playlist synchronization, set `RemotePlaylist.IsComplete = true` only after retrieving
the complete ordered membership and all track details. Partial pages, unmapped tracks, missing
details, or unknown completeness must leave it `false` (the default). One-time imports still work
with incomplete snapshots. Authenticated providers must expose a stable `AuthenticationState.UserId`
so source bindings cannot silently follow another account. See [playlist sync](playlist-sync.md).
Set **IsEditable** only for a signed-in owner's ordinary created playlists. Mark the account's verified
personal likes with **IsFavorites**. Allow track edits including reordering where the service permits it,
but never rename or delete personal likes. Include both kinds in
**GetEditablePlaylistsAsync**. Reject changes to followed lists and albums. Recheck the signed-in
account and playlist ownership on each write, including after credential renewal. The host applies
acknowledged edits locally and refreshes on conflicts, uncertain order writes or missing native identities.

### How capabilities are combined at runtime

- **Music platforms**. Declare a platform once in the manifest's `musicPlatforms` array.
  Its namespace identifies the service across login, search, playlists, lyrics and playback.
  Use `context.MusicPlatforms.GetPlatformName(id)` for
  platform display names. Lookup uses the host's selected UI culture, its parents, then the default name.
  Keep provider IDs and external IDs unchanged when displaying a localized name.
  A resolver such as GDStudio can serve NetEase recordings without declaring a new platform.
  The recording namespace determines the icon. Multiple declarations use the first loaded
  definition until its plugin is unloaded. This order does not restrict provider capabilities.
- **Platform icons**. Ship one optional static SVG per platform as a file relative to the plugin
  directory (up to 256 KiB). The shared build copies `Assets/provider-icon.svg`. For other paths
  include the file in the plugin output. Use `currentColor` for theme tinting. The desktop disables
  external resources, logs invalid icons and uses a generic fallback. Local files have a built-in icon.
- **Track lookup**. Declare `ITrackLookupProvider.AcceptedIdSchemes` in preference order.
  `GetTrackAsync(ExternalMusicId, CancellationToken)` receives the full identifier. Validate the
  scheme and preserve the exact requested value in the returned recording's identifiers. The
  provider's native track key has kind `track-id`. Declare it explicitly to support native lookup.
  A provider error, empty result or identity mismatch allows the next compatible provider to try.
  Caller cancellation stops the lookup. Only catalogue links and portraits require `ICatalogProvider`.
  Metadata completion takes sibling IDs from the matching recording and skips ambiguous groups.
- **Artist identity**. Automatic resolution checks credits and up to four distinct catalogue IDs.
  Conflicting IDs within one catalogue prevent a match. When only a name is available, an exact,
  unique name must also match the artist detail. Implement `IAutomaticArtistFilter` for additional
  platform-specific checks. This policy does not apply to manual searches or explicit navigation.
- **Scrolling** is shared by pages implementing `IPagedList`. Scroll the primary `pageScroll` region
  to the bottom to load one more page. The desktop coalesces input, allows one request at a time,
  and ignores layout changes. Failed pages keep their previous data and can be retried by scrolling again.
- **Search** providers opt in with `IPagedSearchProvider`. Honor `SearchRequest.Page` and `Limit`
  for each supported kind. Set `SearchPageSize` and override `HasMoreSearchResults` where necessary.
  The host keeps separate page numbers for each provider. A short page ends the default sequence.
  A failed source retains its page number and a repeated batch stops that source.
- **Discovery** uses `DiscoverySection.Page` starting at 1. Return `DiscoveryResult.HasMore` for
  a remote continuation. For fixed snapshots set `LocalPageSize` to display batches without
  refetching the same data. Personal radio continues to request new playback batches independently.

- **Artist pages** use the same provider and opaque artist ID for `GetArtistAsync` and
  `GetArtistTracksAsync`. Implement both `ICatalogProvider` and `IArtistTrackProvider`.
  Start at page 1, use a consistent page size and preserve the service's order, credits and
  recording IDs. Return `ArtistTrackPage(Tracks, HasMore)` with optional `TotalCount` for the
  service's full catalog count before deduplication. Use the service's continuation flag
  when available. Report malformed pages as errors so the same page can be retried.
  The desktop deduplicates by track ID and plays or imports the visible rows. Catalog counts
  do not imply playback availability. Providers with only catalog and keyword search get
  a limited set of results filtered by artist ID. The platform picker searches other catalogs
  on demand and opens the artist selected by the user. It never combines catalogs by name.
  Implement `IArtistDiscographyProvider` to enable album previews and **Popular** and **Latest**
  ordering. Supply `Artist.Biography` and `Album.ReleaseDate` where available. The overview and
  full lists share the initial pages. Use `ArrangeAlbums` for provider-specific local ordering
  of the merged release list and `SortDescription` to explain an estimated ranking.

- **Recommendations** (`IDiscoveryProvider`). A signed-in provider declares available sections through
  `GetSectionsAsync`. The library home page orders sections by kind and loads them independently.
  Return tracks or browsable collections from `GetSectionAsync`. Playlist and album cards use
  `IPlaylistProvider` and `ICatalogProvider` for details. Links carry opaque provider IDs back to
  `GetSectionAsync`. Return daily picks as tracks in `Daily`, even when the service exposes them as a playlist.
  Use `Radio` for all continuous personalized stations. Each call supplies a new batch in playback order.
  Plugins built with the former `PersonalMix` value should switch to `Radio` and rebuild.
  Raise `SessionExpired` after confirmed sign-out due to expiry. The host cancels requests and
  removes that login's pages from the navigation history.
- **Online playlist membership** (`IEditablePlaylistProvider`). Declare accepted recording schemes in
  `AcceptedPlaylistIdSchemes`. Classify one native catalogue ID in `GetNativePlaylistId` without network
  access. Return null for unsupported IDs. The host chooses one `ExternalMusicIdentity` per recording
  and passes those groups to `AddTracksAsync` and `RemoveTracksAsync`. Each group contains identifiers
  for a single catalogue entry. Reject foreign namespaces, conflicting identifiers and unauthorized
  targets. Exact lookup may supply required metadata, but must preserve the selected recording.
  Rebuild providers that used the previous `Track`-based membership interface.
- **Track order** is required on `IEditablePlaylistProvider`. Implement `ReorderTracksAsync`, which
  takes a complete baseline and a permutation of playlist entry keys. Supply `RemotePlaylist.EntryKeys`
  when recording IDs cannot distinguish individual entries, and `OrderRevision` when available.
  Check the complete source order before writing. If the provider cannot reorder tracks, explicitly
  fail with `ProviderException`. See the [ordering contract and platform notes](playlist-track-order.md).
- **Listening history**. Implement `IListeningHistoryProvider` on the account provider whose ID
  matches the recording namespace. Discovery is optional. Set `PlaybackProviderId` to the ID of
  the resolver that supplies audio. The host checks both IDs when playback starts and binds the
  recording to that login's opt-in. Verify the expected user against the credentials used for the
  write, including after restore or renewal. Use the supplied recording IDs, honor cancellation
  and never replay a history write. See [listening time](playback.md#listening-time).
- **Personal radio feedback**. Implement `IRadioFeedbackProvider` on a discovery provider only
  when it offers a dedicated dismissal action. Verify the user and use the recommended song ID.
  Only the explicit button on a recommendation from that login invokes this action. It works
  independently of the listening history preference.
- **Playback resolution** (`PlaybackSourceDiscoveryService`). A track carries a native ID plus any
  number of external IDs (ISRC, and per-service namespaces such as `netease`, `qqmusic`, `spotify`).
  Playback tries all eligible qualities of the track's known identities before asking the host
  to expand IDs. An explicit local file binding takes priority, including a missing-file error.
  Playback and lyrics share [recording matching](playback.md#source-resolution-and-recording-ids).
  Resolution is retried independently per provider, and failures are reported per provider rather
  than aborting the whole attempt.
- **Metadata matching** (`MetadataService`). The host uses namespaced song search from catalog
  providers to fetch and score candidates. Batch matching skips namespaces already linked to the
  track and retains all returned candidates for review. The highest-scoring candidate across
  selected namespaces is preselected for metadata. Each namespace independently recommends
  its best available ID group only above 80%. Reviewers can choose any returned candidate
  or skip the selection before saving. Only the chosen metadata candidate
  supplies descriptive fields, replacing populated fields only when the original scores below
  75 points for completeness. Local durations are preserved. Each source reports errors independently.
- **Quality classification** (`AudioQualities`). Measured stream properties take precedence over a
  provider's declared quality; bitrate alone never establishes lossless or HiRes.
- **Interaction** (`IInteractivePlugin`). The plugin receives a platform-independent snapshot of the
  host's playback session and sends commands back through the same channel, so the host remains the
  single authority over playback.

## Manifest

`minimumHostVersion` refers to the shared plugin API. The desktop package has a separate
release version. During preview, build plugins and the host together against API `0.1.0`.

```json
{
  "id": "LemonNeo.Plugin.MySource",
  "name": "My Music Source",
  "version": "1.0.0",
  "entryAssembly": "LemonNeo.Plugin.MySource.dll",
  "minimumHostVersion": "0.1.0",
  "musicPlatforms": [
    {
      "namespace": "my-source",
      "name": "My Music",
      "localizedNames": { "fr": "Ma musique" },
      "icon": "Assets/provider-icon.svg"
    }
  ],
  "platforms": ["windows", "macos", "linux"],
  "permissions": ["network"],
  "dependencies": [
    {
      "name": "Example.Client",
      "version": "2.0.0",
      "license": "MIT",
      "website": "https://example.com/example-client"
    }
  ]
}
```

| Field | Required | Notes |
| --- | --- | --- |
| `id` | yes | Must be a PascalCase package name (see [package naming](package-naming.md)) and must equal `PluginDescriptor.Id` |
| `name` | yes | Display name shown in the app |
| `version` | yes | Must parse as a version |
| `entryAssembly` | yes | Must resolve to a file inside the plugin's own directory |
| `minimumHostVersion` | yes | Plugins requiring a newer host are refused with a clear error |
| `musicPlatforms` | no | Service namespaces with a default name, optional localized names and optional SVG path |
| `platforms` | no | Any of `windows`, `macos`, `linux`; empty means all |
| `permissions` | no | Declared capabilities, shown to the user (for example `network`, `file-system`, `audio-device`, `native-code`, `playback.read`, `playback.control`, `system.media`) |
| `dependencies` | no | Third-party packages, each with name, version, and license; `website` optional |

Every dependency must declare a license because the About page displays these declarations to users.
Ship the notices those licenses require alongside the plugin, and keep versions current when
releasing.

## Validation and failure handling

A manifest is rejected before any code runs when:

- `id`, `entryAssembly`, or `version` is missing, or the version does not parse.
- The ID is not a valid PascalCase package name.
- `platforms` contains anything other than `windows`, `macos`, or `linux`.
- `minimumHostVersion` is missing or higher than the host's version.
- A dependency is missing its name, version, or license, or has a non-HTTP(S) website.

A plugin is rejected while loading when:

- The package ID is already loaded (case-insensitive comparison).
- The entry assembly is missing or resolves outside the plugin directory.
- The assembly does not export exactly one concrete `ILemonPlugin`.
- The instance cannot be created (a public parameterless constructor is required).
- `PluginDescriptor.Id` does not match the manifest `id`.

Plugins whose `platforms` do not include the current operating system are skipped quietly rather
than reported as failures.

If a plugin throws during initialization, the providers it already registered are
removed, it is asked to shut down, and its configuration is released — no partial state is left in
the host. Failures never stop other plugins from loading; they are collected into a load report
(`IPluginDiagnostics.LastReport`) and surfaced in the app.

## Writing a plugin

Use `LemonNeo.Core` and `LemonNeo.Abstractions` for service plugins. Desktop lyric effects also use
`LemonNeo.Desktop.Abstractions`. Keep host executables out of plugin references. The host provides
a logger factory, an HTTP client factory, per-package settings, a credential vault, and a private
cache directory through `IPluginContext`.

```csharp
using LemonNeo.Abstractions.Plugins;
using LemonNeo.Abstractions.Providers;
using LemonNeo.Core.Music;

public sealed class MyPlugin : ILemonPlugin
{
    public PluginDescriptor Descriptor { get; } =
        new("LemonNeo.Plugin.MySource", "My Music Source", "1.0.0");

    public ValueTask InitializeAsync(IPluginContext context, CancellationToken cancellationToken)
    {
        context.RegisterProvider(new MyProvider(context.HttpClientFactory));
        return ValueTask.CompletedTask;
    }

    public ValueTask ShutdownAsync(CancellationToken cancellationToken) => ValueTask.CompletedTask;
}

public sealed class MyProvider(IHttpClientFactory httpClientFactory)
    : IMusicProvider, ISearchProvider
{
    public string Id => "mysource";
    public ProviderDescriptor Descriptor { get; } = new("My Source", "Example music provider");
    public IReadOnlyCollection<string> SearchNamespaces { get; } = ["mysource"];

    public async Task<SearchResult> SearchAsync(
        SearchRequest request, CancellationToken cancellationToken = default)
    {
        if (request.SourceNamespace is { } source &&
            !SearchNamespaces.Contains(source, StringComparer.OrdinalIgnoreCase))
            return new SearchResult(Id, []);

        var client = httpClientFactory.CreateClient(nameof(MyProvider));
        var tracks = await QueryMyServiceAsync(client, request.Keyword, cancellationToken);
        return new SearchResult(Id, tracks);
    }

    // Maps the service's response into LemonNeo.Core.Music.Track values.
    private static Task<IReadOnlyList<Track>> QueryMyServiceAsync(
        HttpClient client, string keyword, CancellationToken cancellationToken) =>
        throw new NotImplementedException();
}
```

Notes for plugin authors:

- Use `RegisterProvider` to register an `IPlaybackProvider`. Implement
  `IAuthenticationProvider` alongside them if the service needs sign-in.
- Declare `PrimaryIdScheme` to identify a playable resource and `AdditionalIdSchemes` for
  associated IDs recognized by the provider. Only the primary ID selects the provider.
  Implement `ResolvePlaybackAsync(ExternalMusicIdentity identity, AudioQuality quality,
  CancellationToken cancellationToken)`. The host passes one recording from one catalogue
  per call. Use `identity.GetValue("song-id")` to read a sibling ID. Return null for an
  incomplete or unsupported recording. Report the actual stream quality if it differs.
- Request only the specified quality. Keep credentials and authorization inside the plugin.
  Return `null` for an unsupported tier, missing authorization, a preview or any unavailable resource.
  Never retry at another quality. If the service substitutes a lower tier, return the full stream
  with its actual quality. Leave `Quality` null when unknown. Honor caller cancellation.
  The host chooses the next provider and quality and validates the stream before playback.
- Catalogue plugins should populate `Track.ExternalIdentities` with one group per recording.
  Each group has a single namespace and at most one value per ID kind. Different groups may
  share individual IDs. Keep the groups intact when editing or copying a track.
  `Track.ExternalIds` exposes a flat view for consumers such as lyrics and legacy imports.
- Rebuild playback plugins against the new contract. The host controls quality selection,
  cache policy and cross-platform fallback.
- Desktop reads `GetAvailableMethodsAsync` when the selected account service changes. Advertise
  `AuthMethod.Browser` with `IWebAuthenticationProvider`, `AuthMethod.Password` with
  `IPasswordAuthenticationProvider`, or `AuthMethod.QrCode` with `IQrCodeAuthenticationProvider`.
  Rebuild authentication plugins against the current contracts and remove the old generic sign-in method.
  Each `IQrCodeLoginSession` owns a single code. The host displays its image, polls `CheckAsync`
  and disposes the session on refresh or close. Return `Authenticated` only after saving the
  verified account. Keep the QR key and credentials inside the plugin.
- Read `IPluginContext.CacheDirectory` at the start of each operation instead of caching the path —
  the user can change the cache location while the plugin is running.
- Settings entities are stored one JSON file per type, named after the type
  (`AccountSettings.json`), with camelCase properties.
- Lyrics providers expose an `AcceptedIdSchemes` collection and implement
  `ILyricsProvider.GetLyricsAsync(ExternalMusicId, CancellationToken)`. The ID contains the
  platform namespace, kind and value, matching one of the declared schemes rather than the plugin ID.
  Fetch and parse that recording directly. The host selects the best result and owns caching;
  cache identity is shared by platform ID across plugins. Metadata expansion and cross-source
  fallback are outside this capability. A single provider can support multiple platforms and
  ID kinds. Lyricify supports seven lyric ID schemes. Plugins
  implementing the previous Track-based or provider-scoped contract must be rebuilt and adapted.
- Return one document per request. For Kugou the ID is the audio hash. Lyricify tries
  up to three distinct candidates in server order and keeps download credentials internal.
  The host stores the successful lookup ID separately from the track's playback identities.
- Supply a local file or a direct HTTP audio source with any required headers. The host opens
  the stream and manages decoding, caching, effects, volume and output devices.
- Interactive plugins subscribe to `MetadataChanged`, `StateChanged`, `TimelineChanged`,
  `QueueChanged`, and `VolumeChanged` as needed. A selected track is published in `Loading`
  before source discovery; `Playing` is published only after activation succeeds.
  `ExecuteAsync` submits media commands without waiting for source discovery.
  `InteractivePluginBase.UpdateAsync` receives `PlaybackUpdateKind` flags so a coalesced
  timeline update does not discard a pending metadata or state change.
- Plugins are expected to shut down cleanly: unsubscribe from `IPlaybackInteraction` events,
  cancel outstanding work, and release resources. Subscribers must return promptly since events can
  arrive on background threads.

## Built-in plugins

| Plugin | Role | Platforms |
| --- | --- | --- |
| `LemonNeo.Plugin.WindowsSmtc` | System Media Transport Controls integration | Windows |
| `LemonNeo.Plugin.MacNowPlaying` | macOS Now Playing integration | macOS |
| `LemonNeo.Plugin.Netease` | Netease Cloud Music library, recommendations and authorized playback | all |
| `LemonNeo.Plugin.QqMusic` | QQ Music library and recommendations | all |
| `LemonNeo.Plugin.Kugou` | Kugou Music library, catalogue, recommendations and authorized playback | all |
| `LemonNeo.Plugin.AppleMusic` | Apple Music search, native/web sign-in, Hi-Res playback, timed lyrics, playlist editing and favorites | Windows, macOS |
| `LemonNeo.Plugin.GdStudioNetease` | Alternative Netease playback source | all |
| `LemonNeo.Plugin.Lyricify` | Lyrics | all |
| `LemonNeo.Plugin.LyricEffects` | Optional desktop lyric animations | all desktop platforms |

The first-party plugins are built and deployed into the host's `plugins/` directory automatically by
`build/LemonNeo.Plugins.props` and `build/LemonNeo.Plugins.targets`. Pass
`-p:SkipHostPlugins=true` to build a host without them.

### Desktop lyric effects

Desktop ships `plugins/LemonNeo.Plugin.LyricEffects/` by default. To remove the effects,
quit the application completely and move this directory **outside** the entire `plugins/` tree.
The loader searches subdirectories recursively. Restore the folder and restart to recover the
previous selection. The effects window provides Classic lyrics, playback controls and fullscreen even without plugins.
For a build without the effects package, pass `-p:SkipLyricEffects=true` when building Desktop.

The plugin implements `ILyricEffectPlugin` and supplies localized `LyricEffect` descriptors.
Use stable positive IDs within the package. Desktop associates the package ID with the selected
effect and reserves zero for Classic. The desktop host supplies Avalonia, SkiaSharp and the
contract assemblies. Exclude those shared assemblies from the deployed plugin directory.

The presenter creates one renderer on first draw. Use the borrowed `LyricEffectFrame` and
spectrum synchronously. Publish hit rectangles in presenter coordinates using document row
indices. Release cached layouts in `Dispose` on effect changes, browsing, track changes and
view detachment. Playback, seeking, spectrum subscription and window state stay with Desktop.

The bundled `LemonNeo.Plugin.LyricEffects` is a clean rebuild of folia-major's playback lyric
animations. It keeps the former stable IDs for the scenes it ships, so an existing saved
selection still resolves:

| ID | Chinese | English | Scene |
| --- | --- | --- | --- |
| 2 | 流光 | Luminous | loose word-by-word glow typography with a progress line |
| 3 | 心象 | Mindscape | scattered words and characters with halos and echo lines |
| 4 | 云阶 | Partita | staggered stepped rows with guide rules |
| 5 | 倾诉 | Tilt | split lines, italic/staggered second voice, rising steam |
| 8 | 回环 | Claddagh | circular/ring lyric lines around a focal ring |
| 14 | 绘光 | Lumiere | luminous stage typography with volumetric beams, smoke and dust |
| 17 | 调谐 | Tune | pixel-art world, walking character and pixel-font lyric banners |
| 9 | 时计 | Pendolo | clockwork gear dial with circular/rotating lyrics and beat shockwaves |
| 1 | 静止 | Still | static, low-distraction presentation |

Of the previous 19 effect entries, these nine were rebuilt from scratch; the other ten weak static
approximations were removed rather than kept as aliases. The rebuilt scenes follow the visual language of
[folia-major](https://github.com/chthollyphile/folia-major) (AGPL-3.0) but are an original
Avalonia/Skia implementation and do not copy or link its source. `Assets/fusion-pixel-10px.fpx`
(Tune's pixel font) is Fusion Pixel Font 10px under the SIL OFL 1.1; its licence ships next to the
plugin in `licenses/` and credits are listed in the plugin's `THIRD-PARTY.md`.

### Apple Music

Sign in through the desktop account window. The **Web sign-in** button uses the Apple Music website.
**Password sign-in** sends the email and password only to the separate
`lemonneo-apple-music-bridge` helper, then asks for Apple's six-digit verification code when
required. The password is not stored. The helper performs Apple's SRP sign-in and device
provisioning through the pinned `apple-music-rust` crates. Its local session and Apple device
state live in the plugin's private cache directory. The plugin keeps the catalogue session and
account facts in the host credential vault and removes the local session on sign-out. The web
player configuration is loaded on demand, so neither users nor distributors need to supply
developer tokens. Changes to Apple's website or private API can interrupt sign-in and sync.

Catalog search uses the account storefront when signed in and the system region otherwise.
The four search tabs, exact song lookup, artist top songs, album tracks and public playlists
use catalog requests without account cookies. Public playlist IDs carry a `catalog:` prefix
and stay read-only.

Playback requires password sign-in and the bundled helper. The helper selects Apple's
`enhancedHls` ALAC rendition (up to 24-bit/192 kHz when the account and song provide it),
obtains FairPlay keys with the native Store session, decrypts the fMP4 stream and decodes ALAC to
PCM. It exposes the PCM as a loopback HTTP WAV with byte-range seeking. The plugin returns that
URL as a direct `HttpPlaybackSource`; the built-in BASS engine decodes it using the existing
float playback pipeline. Loopback streams bypass configured proxies and use the same playback
cache as other direct audio; the cached file is the decoded WAV. The actual decoded format is
reported back, so an unavailable Hi-Res rendition falls back to the best one Apple serves.

The helper is maintained separately at
[TwilightLemon/lemonneo-apple-music-bridge](https://github.com/TwilightLemon/lemonneo-apple-music-bridge).
LemonNeo pins helper version 0.1.1 and the matching SHA-256 values in
[`build/AppleMusicBridge.targets`](../build/AppleMusicBridge.targets). During the normal
`dotnet build` or `dotnet publish` of the plugin, MSBuild's built-in download and hash tasks
fetch the Release asset for the target RID and place it in `native/<rid>/`. The target RID comes
from the host publish RID, or from the .NET SDK runtime identifier for a normal local build.
This requires no shell script, PowerShell, or Rust toolchain. Pass
`-p:AppleMusicBridgeSkipDownload=true` to build without native helper support.

The helper and its upstream-derived authentication modules are AGPL-3.0-only; its source lives
in that repository, and the licence texts ship in the plugin's `licenses/` folder.

Apple Music implements `IArtistDiscographyProvider`. Artist pages request the optional biography
alongside the profile. Popular songs use the storefront’s top songs, and popular albums retain
the storefront’s album order. Latest songs and albums use release-date order on the server.
Each list fetches one page per request, including the artist credits.

Apple Music implements `ILyricsProvider` for `applemusic:catalog-song-id`. It uses the current web
or native session and storefront to fetch TTML. The plugin parses the response locally with
Lyricify Lyrics Helper and passes timed lines, syllables, translations and background vocals to
the host. The separate Lyricify plugin no longer reads `LEMONNEO_APPLE_MUSIC_USER_TOKEN`.

Library playlists preserve order, repeated tracks and library-only uploads. The plugin keeps
`applemusic/library-song-id` and `applemusic/catalog-song-id` together when both are known.
Artist and album links use catalog IDs. Separate artist credits come from catalog relationships,
so punctuation in a band name stays intact. Missing relationships are fetched in batches.
Library-only uploads retain the available display text. Incomplete playlist reads fail before
the host imports or updates a playlist. Sync existing mirrors once to refresh their editing permissions.

The plugin rechecks the account and remote editing flags before each change. Owned playlists
support creation, name and description changes, appending songs, removal and deletion.
Only the system playlist tagged `favorited` routes membership changes to Apple Music favorites.
It can serve as a quick-favorite target and cannot be renamed or deleted. Ambiguous removals
are rejected because the web player removes every occurrence of the specified library ID.
Writes are never automatically retried. Refresh the mirror before retrying an uncertain change.

Sync uses the Apple Music social profile ID when available. Otherwise it identifies the current
authorization by a local fingerprint. If a new sign-in changes that identifier, import the playlist
again to link it to the new session. The previous mirror stays attached to the previous identifier.

### Kugou Music

`kugou` owns account state, playlist import and catalogue search. Numeric `song-id` values
refer to the album recording (MixSongID). The separate `kugou-playback` provider and Lyricify
both consume `kugou/audio-hash`. Playback also requires the corresponding `kugou/song-id`
for authorization. A partial group is skipped. Playback does not use the library album ID.
Cloud list IDs are scoped to the signed-in account.

Kugou implements `IPlaylistSearchProvider` for keyword and global collection ID searches.
Public search and playlist reads require no session. The plugin checks membership before
opening a private cloud list or a followed or purchased album. Purchase history is optional
so an unavailable purchase endpoint does not hide existing lists. The playback provider returns null
when the account cannot supply the requested audio.

Desktop QR sign-in uses 酷狗概念版. The plugin renders the official login URL locally and uses
the account confirmed by the QR endpoint. Experimental website sign-in is disabled by default. To test it locally on Windows
or macOS, set `LEMONNEO_KUGOU_WEB_LOGIN=1` for the Desktop process before launching it.
Choose **Web sign-in** under Accounts and select QQ, WeChat or Kugou in the browser's dropdown.
The official site handles consent and authentication. Only a Kugou session that passes both the
profile and playlist checks is saved. The plugin does not use third-party app secrets.

For a release check, scan and confirm in the mobile app, inspect the account, import a multi-page
playlist, play an authorized track and check its source, then restart Desktop and sync. Confirm
that signing out disables private access and that another account cannot sync the previous list.
Repeat the account and playlist checks separately for each web method before enabling it by default.
