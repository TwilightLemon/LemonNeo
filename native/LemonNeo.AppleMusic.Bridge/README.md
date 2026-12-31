# LemonNeo Apple Music bridge

Headless companion process for `LemonNeo.Plugin.AppleMusic`. It performs Apple Account
password sign-in (SRP plus two-factor verification), provisions the device state needed by
the native Store session, resolves Apple's `enhancedHls` ALAC renditions, obtains FairPlay
keys and decodes ALAC to PCM. The decoded PCM is exposed only through a loopback HTTP WAV
server with byte-range seeking.

The helper reuses the authentication, FairPlay and streaming crates from
[apple-music-rust](https://github.com/cheditx/apple-music-rust), pinned to commit
`5528b8746350bed31843595d70d91765cb5eb1b0` (0.2.5). It never starts the upstream desktop UI.

## Build

Rust 1.90 or newer is required by the upstream crates.

```powershell
cargo build --release --manifest-path native/LemonNeo.AppleMusic.Bridge/Cargo.toml
```

The plugin project copies `target/release/lemonneo-apple-music-bridge.exe` (Windows) or
`target/release/lemonneo-apple-music-bridge` (macOS/Linux) into its `native` output folder
when the file exists. Build the helper before building or publishing the plugin.

## Runtime data

The plugin passes `--data-dir <plugin cache>/native`. The helper stores:

- `session.json` — the Apple media token and Store sessions;
- `account.json` — the account display name, storefront and a non-secret account fingerprint;
- `auth_device.json`, `store_device.json`, `identity.json` — ADI/SAP device state;
- `fps_cert.der` — the FairPlay certificate bundle.

These files contain credentials and must be protected as user-private data. Signing out
removes the session and account files; the helper keeps the provisioned device state.

## Process protocol

The helper speaks newline-delimited JSON on standard input/output. It writes one
`{"event":"ready","protocol":1}` line at startup. Every request has an `id`, `method` and
`params`; every response has the same `id` and either `ok` with `result` or an `error`
object with `code` and `message`.

Methods: `beginLogin`, `verifyLogin`, `cancelLogin`, `sessionStatus`, `signOut`,
`openStream`, `closeStream` and `shutdown`. `openStream` returns a loopback URL with a
random 128-bit capability token. Only that URL may be handed to BASS. The stream supports
`GET`, `HEAD`, single byte ranges and seeking by reopening the decoded Apple source.

## Security and licence

The helper binds its HTTP listener only to `127.0.0.1`, never logs credentials or stream
tokens, keeps at most a small bounded amount of decoded data in flight, and has no cache
of decoded audio. The plugin marks its playback source as non-cacheable and the host keeps
loopback traffic off configured proxies.

`apple-music-rust`'s original code is MIT OR Apache-2.0, but its `am-auth` ADI/SAP modules
are derived from hiro under AGPL-3.0-only. This helper links those modules and is therefore
distributed under AGPL-3.0-only. Licence texts are included next to this README. The
corresponding source is this directory plus the pinned upstream crates; the helper is a
separate process and does not include the LemonNeo host or BASS.
