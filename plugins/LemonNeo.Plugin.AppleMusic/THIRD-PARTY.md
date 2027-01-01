# Third-party components

## Lyricify Lyrics Helper

The plugin parses TTML using the [Lyricify Lyrics Helper](https://github.com/WXRIW/Lyricify-Lyrics-Helper)
[fork](https://github.com/TwilightLemon/Lyricify-Lyrics-Helper) built from the
`external/Lyricify-Lyrics-Helper` submodule. Copyright its contributors.
The Apache License 2.0 is distributed in `licenses/Lyricify-Lyrics-Helper.LICENSE`.

## apple-music-rust

- Project: <https://github.com/cheditx/apple-music-rust>
- Helper version: 0.1.1, using apple-music-rust 0.2.5 pinned to commit `5528b8746350bed31843595d70d91765cb5eb1b0`
- License: MIT OR Apache-2.0 for the project's original code. The `am-auth` device
  protocol modules contain code derived from hiro under AGPL-3.0-only, so the native
  helper executable is distributed under AGPL-3.0-only.

LemonNeo's Apple Music plugin launches the separate
`lemonneo-apple-music-bridge` executable to perform native Apple Account sign-in,
FairPlay key exchange and ALAC decoding. Its source and release assets are maintained at
[TwilightLemon/lemonneo-apple-music-bridge](https://github.com/TwilightLemon/lemonneo-apple-music-bridge).
LemonNeo pins a tagged helper release in `build/AppleMusicBridge.targets`, downloads the
matching binary from that repository's release and verifies its SHA-256 during the .NET build.
The AGPL-3.0, MIT and upstream dual-licence texts are shipped in this plugin's `licenses/`
folder.

The helper runs as a separate process and communicates with the plugin over standard
input/output and a loopback HTTP server bound only to `127.0.0.1`. It does not contain
the LemonNeo host or its BASS audio engine.
