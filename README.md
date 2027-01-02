<div align=center>
<img src="https://github.com/TwilightLemon/LemonNeo/blob/main/src/LemonNeo.Desktop/Resources/Icons/App.ico?raw=true" width="128" height="128"/>

# Lemon Neo (Preview)
A cross-platform music player bringing your favorite music together.  
✨ *Keep Simple and Delicate* ✨

[<img src="https://img.shields.io/badge/license-GPL%203.0-yellow"/>](LICENSE)
![C#](https://img.shields.io/badge/lang-C%23-orange)
![Avalonia UI](https://img.shields.io/badge/UI-Avalonia%20UI-b33bb3)
![GitHub Repo stars](https://img.shields.io/github/stars/TwilightLemon/LemonNeo)  

English | [简体中文](README.zh-CN.md)

</div>

![overview](https://github.com/TwilightLemon/Data/blob/master/lemonneo/overview.webp?raw=true)
![playback](https://github.com/TwilightLemon/Data/blob/master/lemonneo/playback.webp?raw=true)
![lightmode](https://github.com/TwilightLemon/Data/blob/master/lemonneo/lightmode.webp?raw=true)
---

## Introduction

Lemon Neo gathers your music into one library. Bring local files, sign in to the online services you already use, and keep playlists, queue, lyrics, and artwork together on your own machine — nothing is locked to a single provider.

Lemon Neo includes the BASS audio engine for local playback. Plugins supply music sources, lyrics, metadata, account sign-in and operating-system integration.

Lemon Neo is free software under the GPL-3.0 and currently in preview — expect rough edges and changing behavior.

## Requirements

- [.NET SDK 10.0](https://dotnet.microsoft.com/download) or later. 
- Windows 10 or later, macOS 13 or later.

P.S. Linux is not currently supported due to the lack of audio output and window behavior support in Avalonia UI on that platform.

## Build and run

```sh
git clone --recursive https://github.com/TwilightLemon/LemonNeo.git
cd LemonNeo

dotnet build LemonNeo.slnx

# Desktop app
dotnet run --project src/LemonNeo.Desktop
```

Plugins are deployed into the host's `plugins/` directory automatically; pass `-p:SkipHostPlugins=true` to build a host without them.

## Updates

The desktop app checks this repository's latest stable GitHub Release in the background after startup. When a newer version is available, a dismissible banner opens its release page for download. Install the ZIP or DMG package manually. Settings → General → Updates shows the current version, supports manual checks, and lets you disable startup checks. Checks use the app's network/proxy settings; network failures do not interrupt startup or playback. Prereleases are not offered; a prerelease build can update to the stable release with the same version number.

Release packages get their application version from the `v*` tag through the existing packaging workflow; keep `<Version>` in `LemonNeo.Desktop.csproj` current for local builds.

## Features

### Cross-platform

The same app, library, and features on Windows and macOS:

- **Native where it matters** — window chrome, shortcuts, and sidebar style follow each platform; closing the window keeps the music playing from the tray icon (Windows) or the Dock menu (macOS).
- **System media integration** — hardware media keys, system media controls, and the OS "now playing" panel on both platforms (SMTC on Windows, Now Playing on macOS).
- **Desktop lyrics that behave natively** — the floating lyrics window never steals focus on Windows and joins every Space, including fullscreen apps, on macOS.
- **Identical everywhere else** — themes, artwork-derived colors, the animated mesh background, the audio visualizer, and the fullscreen lyrics page work the same on both.

### Pluggable services

Import a folder and play local music with no plugins installed. Add online services and system controls by placing their folders in `plugins/`. Remove a folder to uninstall the plugin. The app skips incompatible plugins and reports startup failures.

→ Capability reference and authoring guide: [docs/plugins.md](docs/plugins.md)

### Recommendations

Sign in under **Accounts**. Choose a service under **For you** in **Music library**. Lemon Neo remembers your selection. Switching services keeps the current queue playing.

Open **Daily picks** to browse the full list or use its play button. **Personal FM** fills the queue as you skip or finish tracks. Click **FM** on the playback bar to return to your regular playback mode.

Open **Save to playlist** on the right of the playback bar to add or remove the song. A checkmark indicates that a playlist already contains it. **More playlists…** lets you select several local and online targets before confirming. Choosing a signed-in account’s personal likes or a playlist you own links it to the library.

Use the heart beside a playlist in the picker to set the quick-favorite target. The playback-bar heart changes only that playlist. To update your likes directly on Kugou, Netease or QQ Music, choose that account’s likes as the target. Ordinary playlist sync brings back changes from other devices and leaves independent local playlists alone.

Linked playlists you own support renaming, description changes, adding and removing songs, and deletion. Personal likes allow only song additions and removals. Online additions append new recordings and skip existing ones. If no native recording ID is available, Lemon Neo tries a high-confidence metadata match. A failed match affects only that destination.

Enable **Share listening history** in **Accounts** separately for each login. It is off by default. Only the service that provided the audio receives new listening sessions. Local files, cached audio and preloads are excluded. Kugou receives a timestamp and play count. Netease and QQ Music receive the time actually heard.

In Kugou and Netease Personal FM, **Dislike** sends feedback to the station and skips the song. The button is disabled for QQ Music. Ordinary skips and heart removals send no such feedback. Use the top search box for online search.

### Artist pages

Open an artist from search results or a track credit to see featured tracks and albums.
Expand **Biography** at the bottom of the page to read the artist's profile when available.
Choose **Popular** or **Latest** separately for songs and albums, then **View all** to browse the full list.
Some plugins estimate album popularity from the artist's top tracks.

Scroll to the bottom of artist lists, online search results and discovery details to fetch the next page.
Each platform advances independently. A plugin can also present a fixed selection in batches.
Filtering searches loaded tracks. Play and import use the rows shown.

If a recording is missing, select the platform name at the top right and check the name, portrait and platform
before opening another catalog. Back restores the original list. Catalog totals may include
multiple editions and tracks unavailable to your account. Playback still checks available
sources for the same recording.

### Multi-source playback

A track is not tied to one service: it carries its own identity plus the external IDs it has been matched to (ISRC, or per-service IDs such as `netease`, `qqmusic`, or `spotify`). When you press play:

1. A **local file** wins, if one exists.
2. The player checks the cache and matching providers in the preferred quality order. **Prefer cached resources** checks all eligible cached qualities first.
3. The player opens the audio stream before selecting it. Broken links are skipped. Lower-quality results are saved for later in the search.
4. If the known IDs yield no playable source, the player can expand them through metadata matching.

Each service handles its own authorization. A failed request leaves other sources eligible, including providers for the same recording.

The playback details panel shows the source, decoder, quality, and cache state actually in use.

**Gapless playback** is on by default. Lemon Neo preloads the next track, which can use data before the current track ends. You can turn it off in **Tools & information → Audio and output**.

### Cross-namespace metadata matching

Metadata is not tied to whichever service a track came from:

- Match a playlist or selected tracks. Linked platforms are skipped. The highest-scoring candidate across the selected platforms supplies the metadata preview.
- Review IDs separately for each platform. Only the best match above 80% is preselected. You can choose another result or skip that platform before saving.
- Tracks with both title and artist only gain missing fields. Otherwise the best candidate can replace existing fields with nonempty values. Local files keep their original duration.

### Highly customizable

- **Appearance** — light, dark, or system; accent palettes or colors derived from the track's artwork; the mesh background and visualizer tuned with presets or turned off; a reduced-motion option.
- **Local music** — Imports use embedded title, performer and album tags. Missing titles use the full filename stem and missing performers stay blank. Online matching recognizes both artist–title and title–artist labels.
- **Lyrics matching** — Lemon Neo tries song IDs and audio hashes first. If no lyrics are available, it looks for high-confidence matches using the title, artists, duration, album and edition.
- **Choose lyrics** — In **Now Playing**, click the magnifying glass to preview **Matched sources**. **Use source** sets a preference for all copies of the same song in this playlist. **Search more** searches the music catalogues. **Match automatically** retries matching. Neither action changes playback sources.
- **Remembering lyrics** — Automatic matches and your picks share one preference per song in each playlist. A temporary queue item keeps its own source. Clearing the lyrics cache preserves these choices.
- **Lyrics display** — font size, bold, alignment, translation and romanization toggles, one or two lines, and a floating desktop lyrics window you can place anywhere. Open the separate effects window from Lyrics for independent display settings, playback controls, fullscreen (F11) and nine Folia-style animations (Luminous, Mindscape, Partita, Tilt, Claddagh, Lumiere, Tune, Pendolo, Still); see [Folia lyric animations](docs/folia-lyrics.md).
- **Playback** — preferred audio quality, playback modes, and source choice when several plugins can play the same track.
- **Library** — drag-and-drop playlists, folder import with embedded covers and tags, remote playlist import and export, and moving your library or cache without restarting. Optional [playlist sync](docs/playlist-sync.md) supports manual sync and automatic-sync pauses for one or all playlists. Folders and read-only online lists follow their source; owned, linked online lists support two-way editing. Metadata matching and external ID edits remain available in synced playlists. Create an editable copy or convert a read-only list to a local playlist to change membership.

---

## Built-in plugins

| Plugin | Role | Platforms |
| --- | --- | --- |
| `LemonNeo.Plugin.WindowsSmtc` | System Media Transport Controls | Windows |
| `LemonNeo.Plugin.MacNowPlaying` | macOS Now Playing | macOS |
| `LemonNeo.Plugin.Netease` | Netease Cloud Music library, recommendations and authorized playback | all |
| `LemonNeo.Plugin.QqMusic` | QQ Music library and recommendations | all |
| `LemonNeo.Plugin.Kugou` | Kugou Music library, catalogue, recommendations and authorized playback | all |
| `LemonNeo.Plugin.AppleMusic` | Apple Music search, native/web sign-in, Hi-Res playback, playlist editing and favorites | Windows, macOS |
| `LemonNeo.Plugin.GdStudioNetease` | Alternative Netease playback source | all |
| `LemonNeo.Plugin.Lyricify` | Lyrics | all |

Search Apple Music songs, albums, artists and public playlists without signing in.
Under **Accounts → Apple Music**, use **Web sign-in** to connect through the Apple Music website, or
**Password sign-in** to let the bundled native helper sign in directly with your Apple Account,
including Apple's two-factor verification. Password sign-in supplies the session needed for
Apple Music playback. Choose **Import playlists → Apple Music** and enable sync to edit playlists
you own. Sync existing mirrors once to refresh permissions. Public and followed playlists remain
read-only. In the playlist picker, select the heart beside **Favorite Songs** to use it as your
quick-favorite target. The native helper streams decoded PCM as a loopback WAV to the built-in
BASS engine. Playback uses the existing audio cache, so the decoded WAV may be stored in the
playback cache and reused later.

Native playback uses the prebuilt helper from the separate
[lemonneo-apple-music-bridge](https://github.com/TwilightLemon/lemonneo-apple-music-bridge) project.
During a normal `dotnet build` or `dotnet publish`, the helper is downloaded for the target
platform RID, verified against the SHA-256 pinned in
[build/AppleMusicBridge.targets](build/AppleMusicBridge.targets), and installed into the Apple
Music plugin's `native/<rid>/` folder. This uses MSBuild's built-in download and hash tasks, so
no PowerShell or Rust toolchain is required. To build without the native helper, pass
`-p:AppleMusicBridgeSkipDownload=true`; website sign-in and catalogue features still work.

In **Accounts → Kugou Music**, scan the sign-in code with 酷狗概念版 and confirm on your phone.
Open **Import playlists** to play or import your playlists, saved albums and purchased albums.
You can also follow changes to an imported collection. Under **Search → Playlists**, enter a
keyword or a full Kugou collection ID (`collection_…`) to browse public playlists without signing in.
Kugou playback depends on the rights of the signed-in account. Click the quality badge beside
the track title to request a different quality for this track. LemonNeo checks available sources and falls back to another quality
when necessary. The badge shows the actual quality. Global preferences stay unchanged.
QQ and WeChat web sign-in are experimental and disabled by default. See [Kugou integration notes](docs/plugins.md#kugou-music).

## Configuration and storage

Lemon Neo follows each platform's conventions; the desktop app's defaults are below, and **Settings → Storage** shows the paths currently in use. Moving the library or the cache takes effect immediately, without restarting.

| Content | Windows | macOS | Linux |
| --- | --- | --- | --- |
| Configuration | `%APPDATA%\LemonNeo` | `~/Library/Application Support/LemonNeo` | `$XDG_CONFIG_HOME/LemonNeo` (`~/.config/LemonNeo`) |
| Library | `%LOCALAPPDATA%\LemonNeo\Library` | `~/Library/Application Support/LemonNeo/Library` | `$XDG_DATA_HOME/LemonNeo/Library` (`~/.local/share/LemonNeo/Library`) |
| Cache | `%LOCALAPPDATA%\LemonNeo\Cache` | `~/Library/Caches/LemonNeo/Cache` | `$XDG_CACHE_HOME/LemonNeo/Cache` (`~/.cache/LemonNeo/Cache`) |
| Data and credentials | `%LOCALAPPDATA%\LemonNeo` | `~/Library/Application Support/LemonNeo` | `$XDG_DATA_HOME/LemonNeo` (`~/.local/share/LemonNeo`) |
| Plugins | `<app>\plugins` | `<app>/plugins` | `<app>/plugins` |

Environment variables override the resolved directories; each one is used as-is, not appended to:

| Variable | Overrides |
| --- | --- |
| `LEMONNEO_CONFIG_HOME` | Configuration directory |
| `LEMONNEO_LIBRARY_HOME` | Library directory |
| `LEMONNEO_CACHE_HOME` | Cache directory |
| `LEMONNEO_DATA_HOME` | Data directory (credentials and data-protection keys) |

What lives where:

- **Library** — `library.json` (the playlist index) and `playlists/<id>.json`. If a configured library cannot be opened, the app reports it and falls back to the default.
- **Configuration** — one JSON file per settings entity, grouped by package: the desktop app's preferences (including storage overrides) in `LemonNeo.Desktop/` — `AppearancePreferences.json`, `LyricsPreferences.json`, and so on — plus one folder per plugin.
- **Cache** — `Artwork/`, `Images/`, `Lyrics/`, `Music/` (cached audio), and per-plugin private folders.
- **Data** — saved sign-in credentials per plugin, and the keys used to encrypt them.

The library and cache must be writable and separate from each other, from configuration, plugins, and credentials; a folder holding unrelated files is rejected rather than used.

## Documentation

- [Plugins](docs/plugins.md) — capability reference, manifest fields, validation rules, and an authoring guide
- [Package naming](docs/package-naming.md) — plugin IDs and configuration entity naming
- [Desktop localization](docs/localization.md) — conventions for adding UI languages
- [BASS format support](docs/bass-format-support-todo.md) — decoder coverage notes

## License

Licensed under the [GNU General Public License v3.0](LICENSE).

Bundled and third-party components keep their own licenses. Each plugin declares its dependencies in `plugin.json` and ships the required notices alongside its package.
