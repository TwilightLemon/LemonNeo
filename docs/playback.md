# Playback requests and notifications

Desktop and Console share the [built-in BASS engine](builtin-audio-engine.md) (in Chinese).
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
Console commands can still await the request's actual completion.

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
the current quality before asking providers. Desktop and Console source inspection use the
same preferences and first choice, then list remaining known alternatives without committing
any changes. Playing an inspected source pins the selection.

Playback and lyrics share `MetadataService.ExpandAsync`. A known song ID or MID can be
looked up directly to complete another scheme for that recording. The response must contain
the original ID. Two or more external namespaces block keyword expansion to new platforms.
A pinned playback ID disables expansion for that playback request.

Automatic search strips bracket annotations from the title and artists. Scoring uses the
original metadata, checks version labels and duration, and favors the exact album over
a reissue. Album and duration are omitted from scoring only when the original lacks them.
A candidate missing either known field receives partial credit for that field.
For playback, each namespace contributes its highest-scoring candidate at or above 0.90.
Ties follow the provider's result order. Explicit keyword searches keep
the user's query and allow manual selection.

Only the winning platform's compatible IDs are eligible for writeback, including both QQ
song ID and MID. Playback commits after activation. Lyrics commit after a valid result for
the current request and track snapshot, scoped to the active playlist entry and queue.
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

## Lyrics

`PlaybackLyricsService` owns automatic lyrics independently of view lifetime. It clears and
cancels on a new request, starts once when that request reaches successful playback, and
guards results with the request identity. Pause, resume and seek do not restart lookup.
Desktop and Console read the same lyrics snapshot. Explicit inspection remains a separate
query through `LyricsService`.

`LyricsService` tries `Track.PreferredLyricsId` first when it belongs to the recording.
If unavailable, it keeps the preference and tries the remaining IDs without repeating the
failed request. Automatic matching uses the track's known IDs and the schemes advertised
by each `ILyricsProvider.AcceptedIdSchemes` collection.
Each provider receives a single matching `ExternalMusicId` and the recording duration
through `GetLyricsAsync`. Playback uses the live duration when available.
Native track IDs have the explicit `track-id` kind;
other kinds must be declared in the track's external IDs rather than inferred from a platform name.

All known IDs read their shared platform cache first, even if the producing plugin is absent.
Uncached IDs are fetched concurrently from compatible plugins,
then one final result is selected: word timing before line timing before plain text, then the
number of auxiliary kinds (translation and romanization), then cached before fresh results.
Empty auxiliary data is ignored. Provider ID and remote ID give a stable final tie-break.
A cached result with word timing, translation and romanization can return without network requests.
Automatic lookup rejects nonempty lines starting over eight seconds past the end of the recording.

If known sources fail or return no usable document, the host tries metadata expansion for
supported schemes via the same metadata service used by the track editor. The restrictions on curated identities still apply.
With artist information, the host scores keyword results against the original title, artists,
album, version and duration. For tracks without supported IDs, a search with no reliable result
can retry with the title alone, even when one source failed. Both queries require confidence of at least 0.90 for automatic
selection. Up to three rounds try the highest remaining score, one candidate per namespace in
each round. Tied documents use the usual synchronization and auxiliary preferences.

When a local file's metadata exactly follows the importer's filename split and the usual
search finds no confident match, lyrics can also match the artist-first filename order.
This requires a single artist, a file-only identity and durations within two seconds.
The alternate interpretation is only used for lyrics and leaves the library unchanged.

The desktop dialog starts with **Matched sources**. Opening it does not issue a keyword
search. The current and preferred sources can differ during fallback. **Search more** calls
`MetadataService.LookupAsync` and filters out known IDs. Lower-confidence matches are
available for manual preview. Only applying a valid result adds the selected identity group,
including sibling IDs that may enable another playback source. Previewing does not change
the library or the current audio stream.

The preference is a nullable external music ID on each track snapshot. All occurrences
of the same native `MusicItemId` within one playlist share the choice, including newly
added copies. Other playlists are independent. Temporary choices stay with the queue item.
Resetting the preference keeps external IDs. Removing the selected identity resets the
preference. Older libraries default to automatic selection. Clearing cached documents
preserves preferences. Legacy preview builds stored entire documents in `Lyrics/Selections/`.
These files lack playlist ownership and are ignored. Select a source again after upgrading.

The cache key is the normalized `ExternalMusicId` (namespace, kind and value), never the plugin
name. Multiple plugins fetching the same ID share one document; a query persists only its best
result for that ID. The optional cached provider ID records provenance and does not affect lookup.
`Lyrics.SourceId` also remains provenance and does not create cache aliases. The original
platform-ID cache format 1 is supported directly. The intermediate provider-scoped format 2
is treated as a miss.

Lyricify accepts lyric ID schemes from eight platforms.
QQ lyrics use `qqmusic:song-id`. Kugou resolves download credentials by audio hash and
ranks editions by recording duration and provider score. Download credentials, decryption
and parsing stay inside the plugin.

## Build

Run `dotnet build LemonNeo.slnx`.
