# Plugins

Lemon Neo owns the library, playback session, built-in BASS audio engine, caches and user interface.
Plugins provide music services, playback sources, lyrics, metadata, accounts and system media integration.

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
| Track lookup | `ITrackLookupProvider` | Exact retrieval by native ID, without approximating through search |
| Playlist source | `IPlaylistProvider` | Remote playlists and their tracks |
| Playlist collections | `IPlaylistCollectionProvider` | Named groups of user playlists (owned, followed, purchased, …) |
| Recommendations | `IDiscoveryProvider` | Signed-in home sections, chart links and radio batches |
| Playlist export | `IPlaylistExportProvider` | Pushes a local playlist back to the service |
| Playback source | `IPlaybackProvider` | Resolves a track to a playable stream at a requested quality |
| Lyrics | `ILyricsProvider` | Timed lyrics, translations, romanization |
| Catalog | `ICatalogProvider` | Album and artist search and detail lookup |
| Authentication | `IAuthenticationProvider` | Cookie, browser, QR code, device code, or password sign-in |
| System integration | `IInteractivePlugin` | Publishes playback to the OS and routes its controls back |

Each capability is discovered through its interface, so the host knows at runtime which plugins can
search, resolve playback sources or supply lyrics. The
`Capabilities` section of each plugin's detail page lists exactly what it registered.

For one-way playlist synchronization, set `RemotePlaylist.IsComplete = true` only after retrieving
the complete ordered membership and all track details. Partial pages, unmapped tracks, missing
details, or unknown completeness must leave it `false` (the default). One-time imports still work
with incomplete snapshots. Authenticated providers must expose a stable `AuthenticationState.UserId`
so source bindings cannot silently follow another account. See [playlist sync](playlist-sync.md).

### How capabilities are combined at runtime

- **Recommendations** (`IDiscoveryProvider`). A signed-in provider supplies ordered sections through
  `GetSectionsAsync`. The desktop chooses a layout and loads each section independently.
  Return tracks or browsable collections from `GetSectionAsync`. Playlist and album cards use
  `IPlaylistProvider` and `ICatalogProvider` for details. Links carry opaque provider IDs back to
  `GetSectionAsync`. Radio and personal mix sections supply successive batches in playback order.
  Raise `SessionExpired` after confirmed sign-out due to expiry. The host cancels requests and
  removes that login's pages from the navigation history.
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

```json
{
  "id": "LemonNeo.Plugin.MySource",
  "name": "My Music Source",
  "version": "1.0.0",
  "entryAssembly": "LemonNeo.Plugin.MySource.dll",
  "minimumHostVersion": "0.1.0",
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

Reference `LemonNeo.Core` and `LemonNeo.Abstractions` only — never a host project. The host provides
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
- A signed-in playback provider that controls access for a recording can set
  `ManagesAccountAccess`. Its response takes priority over generic providers for that identity.
  Report an explicit refusal with a `PlaybackSourceUnavailableException` carrying a `PlaybackIssue`.
  Use `SourceError` for a service outage so the queue stops issuing requests.
- Catalogue plugins should populate `Track.ExternalIdentities` with one group per recording.
  Each group has a single namespace and at most one value per ID kind. Different groups may
  share individual IDs. Keep the groups intact when editing or copying a track.
  `Track.ExternalIds` exposes a flat view for consumers such as lyrics and legacy imports.
- Rebuild playback plugins against the new contract. The host controls quality selection,
  cache policy and cross-platform fallback.
- Desktop reads `GetAvailableMethodsAsync` when the selected account service changes. For native
  QR sign-in, implement `IQrCodeAuthenticationProvider` and advertise `AuthMethod.QrCode`.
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
  ID kinds. Lyricify supports eight lyric ID schemes. Plugins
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
- `LemonNeo.Plugin.MockMusic` is a small reference implementation to start from.

## Built-in plugins

| Plugin | Role | Platforms |
| --- | --- | --- |
| `LemonNeo.Plugin.WindowsSmtc` | System Media Transport Controls integration | Windows |
| `LemonNeo.Plugin.MacNowPlaying` | macOS Now Playing integration | macOS |
| `LemonNeo.Plugin.Netease` | Netease Cloud Music library, recommendations and authorized playback | all |
| `LemonNeo.Plugin.QqMusic` | QQ Music library and recommendations | all |
| `LemonNeo.Plugin.Kugou` | Kugou Music library, catalogue, recommendations and authorized playback | all |
| `LemonNeo.Plugin.GdStudioNetease` | Alternative Netease playback source | all |
| `LemonNeo.Plugin.Lyricify` | Lyrics | all |
| `LemonNeo.Plugin.MockMusic` | Reference implementation for plugin authors | all |

The first-party plugins are built and deployed into the host's `plugins/` directory automatically by
`build/LemonNeo.Plugins.props` and `build/LemonNeo.Plugins.targets`. Pass
`-p:SkipHostPlugins=true` to build a host without them.

### Kugou Music

`kugou` owns account state, playlist import and catalogue search. Numeric `song-id` values
refer to the album recording (MixSongID). The separate `kugou-playback` provider and Lyricify
both consume `kugou/audio-hash`. Playback also requires the corresponding `kugou/song-id`
for authorization. A partial group is skipped. Playback does not use the library album ID.
The plugin does not modify remote playlists. Cloud list IDs are scoped to the signed-in account.

Kugou implements `IPlaylistSearchProvider` for keyword and global collection ID searches.
Public search and playlist reads require no session. The plugin checks membership before
opening a private cloud list or a followed or purchased album. Purchase history is optional
so an unavailable purchase endpoint does not hide existing lists. The playback source
reports `SignedOutAccountId` for the account shortcut. Cached and alternative sources
remain eligible during playback resolution.

Desktop QR sign-in uses 酷狗概念版. The plugin renders the official login URL locally and uses
the account confirmed by the QR endpoint. Experimental website sign-in is disabled by default. To test it locally on Windows
or macOS, set `LEMONNEO_KUGOU_WEB_LOGIN=1` for the Desktop process before launching it.
Choose **Sign in** under Accounts and select QQ, WeChat or Kugou in the browser's dropdown.
The official site handles consent and authentication. Only a Kugou session that passes both the
profile and playlist checks is saved. The plugin does not use third-party app secrets.

For a release check, scan and confirm in the mobile app, inspect the account, import a multi-page
playlist, play an authorized track and check its source, then restart Desktop and sync. Confirm
that signing out disables private access and that another account cannot sync the previous list.
Repeat the account and playlist checks separately for each web method before enabling it by default.
