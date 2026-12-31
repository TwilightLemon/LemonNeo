# Third-party components

## apple-music-rust

- Project: <https://github.com/cheditx/apple-music-rust>
- Version: 0.2.5 (build dependency pinned to commit `5528b8746350bed31843595d70d91765cb5eb1b0`)
- License: MIT OR Apache-2.0 for the project's original code. The `am-auth` device
  protocol modules contain code derived from hiro under AGPL-3.0-only, so the native
  helper executable is distributed under AGPL-3.0-only.

LemonNeo's Apple Music plugin launches the separate
`lemonneo-apple-music-bridge` executable to perform native Apple Account sign-in,
FairPlay key exchange and ALAC decoding. The helper's source is available in
[`native/LemonNeo.AppleMusic.Bridge`](../../native/LemonNeo.AppleMusic.Bridge) and uses
the upstream crates at the commit above. The helper's complete corresponding source,
including its Cargo build files, is distributed with this repository. The AGPL-3.0,
MIT and upstream dual-licence texts are also shipped in this plugin's `licenses/`
folder.

The helper runs as a separate process and communicates with the plugin over standard
input/output and a loopback HTTP server bound only to `127.0.0.1`. It does not contain
the LemonNeo host or its BASS audio engine.
