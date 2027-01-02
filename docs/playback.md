# Playback requests and notifications

Desktop uses the [built-in BASS engine](builtin-audio-engine.md) (in Chinese).
Playback sources and system media controls remain plugin capabilities.

`PlaybackSessionService` owns selection, request cancellation, activation and the current
immutable snapshot. `CurrentTrack` is the logical queue track, even while loading or after
failure. The actual source identity belongs to `SourceDetails`. `CurrentQueueItemId`
distinguishes duplicate occurrences of the same track.

Each play request has a new `RequestId`, including retries of the same track. Snapshot
`Revision` increases on every committed change. Notifications are delivered in commit
order outside the session lock. Subscribers must return promptly.

## User playback

1. Accept the selection, revoke the previous request, and cancel its token.
2. Commit the selected queue item, logical metadata, reset timeline and `Loading` state.
3. Publish metadata, queue, state and timeline changes to the desktop and media adapters.
4. Resolve the selected file or known sources, expanding recording IDs only if needed.
5. Prepare a request-owned decoder stream without holding the session or active-player lock.
6. Check ownership, activate the prepared stream, and commit `Playing` with source details.
7. Load playback lyrics, and persist discovered IDs after playback has started.

Only the current request can activate a stream or publish a result or error. A late result
from a cancelled request is disposed independently. Stop and queue clearing revoke the
current request too. User selections fail on the selected track rather than skipping it.

The desktop permits concurrent command submission; the session replaces old requests.
System media commands acknowledge submission without waiting for lookup or decoder startup.

## Source resolution and recording IDs

An eligible `file/path` binding takes priority. A missing bound file raises a source-unavailable
error even when an audio cache entry exists. Remove the binding in track details or explicitly
select another source to play a different resource. A complete folder mirror scan removes
disappeared files. A disconnected folder or an incomplete scan leaves the last snapshot intact.

Each entry in `Track.ExternalIdentities` describes one recording. A track may carry several
recordings from the same platform. The resolver attempts each group independently, even if
two recordings share the same primary ID. The cache key still uses the primary ID and quality.
Inspecting and then playing a source pins its group as well as its primary ID.

The resolver checks known IDs across the requested quality order before expanding. Cache
preference checks all eligible cached qualities first. Otherwise each ID checks its cache at
the current quality before asking providers. Desktop source inspection follows the same order
without opening decoders. Playing an inspected source pins the selection.

Providers request a single quality and manage their own credentials. Each attempt is scoped
to a recording group, provider and requested quality. An unavailable result or a plugin failure
leaves the other candidates eligible, including sources for the same ID. The host retains
passive downgrades for their actual tier within the current search.

During playback, quality switches and preloading, the resolver opens each eligible candidate
with the audio engine. It passes through the source headers and reuses the prepared stream on
success. An expired URL, failed open or invalid audio advances the same search. A bad cache
entry is evicted. If measured audio falls below the requested tier, the resolver releases the
stream and retains the corrected descriptor for later. Only the winning recording contributes
new metadata. Exhausting eligible candidates produces one playback error.

Playback and lyrics share exact identity lookup. A known song ID or MID can be
looked up directly to complete another scheme for that recording. The response must contain
the original ID. Two or more external namespaces block playback keyword expansion to new platforms.
A pinned playback ID disables expansion for that playback request.

Local import reads the title, performers and album from tags. A missing title falls back
to the complete filename stem, and missing performers stay empty. With incomplete tags,
search can use the whole stem. Structured searches use title and artists with bracket
annotations removed. Explicit user queries are preserved.

Recording comparison awards up to 35 points for title, 40 for artists, 20 for duration
and 5 for album. A combined label can establish both title and artist in either order.
Each field counts once. A missing candidate field earns zero points for known evidence.
Confidence blends the fraction of available points earned (65%) with the fraction of
all 100 points earned (35%). A title alone scores at most 0.7725. A matching duration
raises that to 0.8425. Artist conflicts, different editions and conflicting IDs remain
below the automatic threshold.
For playback, each namespace contributes its highest-scoring candidate at or above 0.80.
Ties follow the provider's result order. Explicit keyword searches keep
the user's query and allow manual selection.

Only the winning platform's compatible IDs are eligible for writeback, including both QQ
song ID and MID. Playback commits after activation. Lyrics never write external identities.
A temporary queue item only updates itself. Failed, cancelled and preview-only lookups cannot
commit. Existing conflicting values and concurrent edits are protected. A later lookup can
restore a deleted ID. The track's native identity and descriptive metadata stay intact.

## Temporary quality preference

The desktop quality menu prepares the current queue track again with a temporary preference.
It does not pin the previous provider or recording. This search skips the cache-first pass,
checks caches within each quality tier and uses the usual fallback order. The original stream
remains active during preparation. At handoff the session applies the current profile, position,
volume and pause state. A failed preparation or an attempted upgrade that would lower quality
leaves the old stream active. Newly discovered IDs follow the ordinary activation rules.
The queue request and saved quality preference stay unchanged.

## Notifications

| Event | Changes |
| --- | --- |
| `MetadataChanged` | Request identity, logical track, queue item identity, source and audio details |
| `TimelineChanged` | Position, duration, or a new request resetting the timeline |
| `StateChanged` | Loading, Playing, Paused, Stopped, Failed, or the request error |
| `QueueChanged` | Queue contents, current item, or playback mode |
| `VolumeChanged` | Application volume |

The 250 ms monitor samples playback, schedules preparation, and handles completion when
the native queue cannot advance. Source discovery runs outside the session lock.
The decoder's `PlayerState` remains separate from the host's `PlaybackState`.
Resume records also use `PlaybackState`, retaining the JSON `status` field and the existing
numeric values for Stopped (0), Playing (1) and Paused (2). Loading, Failed and unknown
values are normalized to Stopped when reading or saving a resume record.

## Automatic advancement

Gapless playback is enabled by default. At 30 seconds remaining the session captures a finite
candidate order and starts local and cache lookup. At 15 seconds it permits remote requests.
At 5 seconds it configures the next decoder and queues it on the existing BASSmix output.
These thresholds use playback speed. The native mixer handles the audio boundary. A short-lived
observer checks the latency-adjusted playback cursor before committing the new queue identity,
request ID, profile and timeline in a single Playing-to-Playing update. No loading event is sent.

Seeking keeps a matching in-flight lookup, prepared decoder, or queued input. A waiting
input keeps its PCM buffer. If the mixer already consumed the beginning of the next track,
the engine flushes output and tries to rewind and requeue that decoder. An expired source
or a decoder that cannot rewind is replaced. Output changes, queue edits and disabling
gapless playback invalidate the old plan. A matching manual skip or regular advance can take
over an in-flight preparation. With unknown duration or no queued successor, natural
completion uses the normal loading path.

Repeat-one prepares the same item again. Repeat-all wraps once and shuffle uses a finite
list of distinct items. Unavailable sources are skipped without changing the audible selection.
Host configuration errors, such as an unavailable audio engine, fail the advance. Cancellation is
neither an error nor a reason to skip. A user selection replaces the whole automatic advance.

## Playback time

`PlaybackSessionService` starts one clock when a stream becomes active. Preparing a decoder
does not start a clock. `TimelineChanged` publishes media position, duration, active listening
time (`Played`) and whether any audio remains skipped. Buffered output uses consumed PCM frames.
When only media position is available, the clock credits the lesser of elapsed monotonic time
and media progress divided by speed. A pause, stall, seek or speed change resets this baseline.
A quality switch keeps the same clock. A repeat gets a new one.

The session samples once more before releasing an active stream and delivers `PlaybackEnded`
after the final timeline update. `Completed` is true at decoder EOF or a confirmed gapless
handoff. The outgoing stream supplies its final output cursor and the next clock includes
audio already heard since the handoff. Queue advancement depends only on playback state.

## Local play counts

`PlayCountService` credits a queue track once after 30 seconds of active playback. A track
shorter than 30 seconds must reach its natural end without skipping part of the recording.
When duration is unknown, the service uses the media position to determine the applicable rule.

Local, cached and online audio all qualify. Counts are stored by track ID in
`play-counts.json` in the user data directory. Each array entry stores separate `providerId`,
`remoteId` and `count` fields. The home page filters these counts to the
current library, counting a track once across playlists. Changing the library keeps the
device's counts. Local counting is independent of the account's listening history setting.
One writer saves cumulative snapshots. If more plays arrive during a write, only the
latest pending snapshot is needed. A failed save is retried on shutdown. During preview,
loading an incompatible or invalid file replaces it with an empty array. If a filesystem
error prevents loading or resetting the file, counts stay in memory for the session.

The artist and play charts keep the leader visible and page through a stable ranking in
groups of ten. The first page follows new plays. While browsing later pages, return to
the first page to apply pending counts. Plays outside the current library do not trigger
a ranking update. A library change rebuilds the rankings.

Artist portraits use credited IDs and check up to four distinct catalogue song IDs for
missing credits. Conflicting artist IDs in one catalogue keep the initials. When only a
name is available, the resolver checks for a unique exact match and verifies the artist
detail. NetEase filters candidates without a portrait in its plugin. Other platforms may
return artists without images. The library metadata is never modified.

Selecting the leader or another artist opens the same artist overview as a playlist
link. The chart reuses the verified artist for both the portrait and navigation, even
when that artist has no picture. If no artist can be verified or credits conflict,
the chart shows the matching tracks in the local library instead.

## Listening time

The account switch defaults to off. The desktop saves enabled provider and user IDs in
`LemonNeo.Desktop/FeedbackPreferences.json`. Enabling applies to new playback. Disabling or
changing the login cancels pending reports and discards the current recording for that login.

Only active online streams from the configured account's playback provider qualify.
`ListeningHistory` uses the session's `Played` value at recording boundaries. Changing
quality on the same recording keeps the interval. Switching recordings closes the old
interval and starts a new one. Queued events from before login cannot start a report.
Reports under one second are discarded. Delivery is best effort, with no persistent queue.

## Personal FM

Radio plays in provider order while retaining the regular queue's saved mode. At three remaining
tracks the session requests one new batch of metadata. It filters duplicates, appends at most
20 tracks and keeps up to 24 prior tracks when trimming. The existing gapless pipeline owns
audio preloading. Rapid skips share a pending refill and only the current request can advance.

Radio start, Next and automatic advancement can try up to six unavailable tracks per transition.
Explicit selections and Previous stay on the chosen item. Each track exhausts its eligible
sources before it counts toward the skip limit. Replacing the queue, stopping, choosing a regular
mode or ending the login cancels the feed.

## Lyrics

`PlaybackLyricsService` owns automatic lyrics independently of view lifetime. It clears and
cancels on a new request, starts once when that request reaches successful playback, and
guards results with the request identity. Pause, resume and seek do not restart lookup.
Desktop reads the session lyrics snapshot. Explicit inspection remains a separate
query through `LyricsService`.

`LyricsService` tries `Track.PreferredLyricsId` first, even if the ID is absent from the
playback identities. Automatic matches and explicit selections use this same field.
A failed request or unavailable provider allows temporary fallback while preserving the
saved ID. A definite miss allows a successful replacement. Each provider receives one
matching ID. The host uses the live duration when available for matching and validation.
Native track IDs have the explicit `track-id` kind;
other kinds must be declared in the track's external IDs rather than inferred from a platform name.

All known IDs read their shared platform cache first, even if the producing plugin is absent.
Uncached IDs are fetched concurrently from compatible plugins,
then one final result is selected: word timing before line timing before plain text, then the
number of auxiliary kinds (translation and romanization), then cached before fresh results.
Empty auxiliary data is ignored. Provider ID and remote ID give a stable final tie-break.
A cached result with word timing, translation and romanization can return without network requests.
Automatic lookup rejects nonempty lines starting over eight seconds past the end of the recording.

If known IDs fail, lyrics try precise ID completion first, then keyword discovery even for
multi-platform tracks. Searchable catalogues with supported lyric schemes run concurrently
in a batch. NetEase runs only if the other catalogues supply no usable lyrics. This ordering
does not apply to known IDs, manual queries, recording confidence or document quality.
Automatic searches require confidence of at least 0.80. A simplified
query can retry an empty match. Up to three rounds per batch try the highest remaining
confidence, one candidate per namespace per round.

The desktop dialog starts with **Matched sources**. Opening it does not issue a keyword
search. The current and preferred sources can differ during fallback. **Search more** calls
`MetadataService.LookupAsync` and filters out known IDs. Lower-confidence matches are
available for manual preview. Preview can populate the document cache. Applying a result
changes only the lyric preference. **Match automatically** bypasses the saved ID once
and remembers a successful match.

The preference is a nullable external music ID on each track snapshot. All occurrences
of the same native `MusicItemId` within one playlist share the choice, including newly
added copies. Other playlists are independent. Temporary choices stay with the queue item.
Editing external identities preserves the lyric preference. Older libraries default to automatic selection. Clearing cached documents
preserves preferences. Legacy preview builds stored entire documents in `Lyrics/Selections/`.
These files lack playlist ownership and are ignored. Select a source again after upgrading.

The cache key is the normalized `ExternalMusicId` (namespace, kind and value), never the plugin
name. Multiple plugins fetching the same ID share one document; a query persists only its best
result for that ID. The optional cached provider ID records provenance and does not affect lookup.
`Lyrics.SourceId` also remains provenance and does not create cache aliases. The original
platform-ID cache format 1 is supported directly. The intermediate provider-scoped format 2
is treated as a miss.

The Apple Music plugin fetches TTML for `applemusic:catalog-song-id` using the signed-in account.
It uses the Lyricify parser locally. The separate Lyricify plugin handles seven other platforms.
QQ lyrics use `qqmusic:song-id`. Kugou resolves download credentials by audio hash and
tries up to three candidates in server order. Download credentials, decryption
and parsing stay inside the plugin.

### Desktop lyric presentation

In the scrolling lyrics view, **Center** keeps all voices centered. **Left** follows
per-line vocalist alignment when supplied, with unmarked lines on the left. Translations
and pronunciation follow the lead. Backing vocals use their own timing, smaller text
and optional translation. Clicking the backing vocal seeks to its own start. Overlapping
voices can highlight together without changing the lead used for scrolling.
The lead retains its completed highlight until the next lyric replaces it. Timed
backing vocals and their translations reserve space in the 320 ms before the first
syllable. The text fades in from blur at that syllable and fades out into blur
after the last. The space closes only once the text is transparent. Reduced motion
skips these transitions.
The single- and double-line desktop views keep the outgoing text and its scroll
offset through the block fade. A backing vocal that finishes last fades with the
block so the window stays the same size until the switch.

See [Folia lyric animations](folia-lyrics.md) for the scene list, engine and preview harness.

The main Lyrics page opens a separate effects window. The main page and floating desktop
lyrics retain their original presenters. The effects window stores its own font, alignment,
auxiliary text options, plugin package and stable effect ID in `LyricEffectsPreferences.Display`.
It imports the old scene selection once. Its timing offset resets when the track changes.
Missing plugins fall back to Classic without changing the saved selection. With no effects
installed the selector is hidden. Untimed documents and manual browsing use the scrolling
list. Following the current line restores the selected effect.

`LyricsPresenter` supplies the active row, adjusted playback position, word timing,
accent/canvas colours, artwork data and auxiliary text to the active plugin renderer via
`LyricStage`. The bundled Folia renderer turns that into an immutable frame: line
entrance/exit, `FoliaAudio` (bass, mids, treble, onset `Beat` and a word-onset pulse),
an artwork-derived palette and a stable per-document seed. The window samples playback FFT independently
while an animated scene is active. Without FFT data scenes fall back to word/line
timing, so lyrics still animate while the analyser warms up.

Every scene is a `IFoliaScene` that builds its layout in `Prepare` and paints a
self-contained `FoliaArt` with Skia on the renderer thread. Layout, fonts and geometry are
cached per line and viewport. `FoliaText` shapes graphemes with a lyric-font fallback,
and the shared `LyricAnimationTiming` driving `FoliaGlow` gives word/grapheme highlight,
lift, glow and scale. Artwork or theme changes rebuild the palette; a new line rebuilds
layout. Scenes publish line hit rectangles so tapping the painted lyric still seeks.
`ReduceMotion` renders settled frames, and `Dispose` releases scene caches on effect
changes, browsing, track changes and view detachment.

The effects window has its own background, fullscreen state and transport controls.
The controls operate the player's shared session. Navigation, minimizing the main window
and hiding it to the tray leave the effects window open.

## Build

Run `dotnet build LemonNeo.slnx`.
