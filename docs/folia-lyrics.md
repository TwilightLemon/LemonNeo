# Folia lyric animations

The lyric effects window can replace its scrolling lyric list with a full-stage animation. The bundled
`LemonNeo.Plugin.LyricEffects` package rebuilds the playback lyric-animation language of
[folia-major](https://github.com/chthollyphile/folia-major) for Lemon Neo's Avalonia/Skia desktop
host. This page explains what the rebuild contains, how it is wired, and how to preview it.

![Nine Folia-style lyric scenes rendered by Lemon Neo](folia-lyrics-gallery.png)

## What changed from the first attempt

The first pass (kept for rollback as the `backup/before-playback-animation-rebuild` branch and
`backup-pre-playback-animation-rebuild` tag) put nineteen styles into one layout routine. They
mostly differed by palette and a few decorative primitives: word glow was shallow, lines stayed
centred in the same place, and most backgrounds did not move. That is not the folia experience.

The rebuild replaces that renderer with a scene engine:

- Every effect is its own `IFoliaScene` under
  `plugins/LemonNeo.Plugin.LyricEffects/Folia/Scenes/`.
- A scene owns its composition, layout rules, typography, motion, lighting and audio reaction.
- The shared `LyricStage` only snapshots a frame and queues an immutable Skia draw operation.
- Of the previous nineteen effect entries, nine were rebuilt from scratch; the other ten placeholder scenes
  were removed rather than kept as static aliases. The kept effect IDs are unchanged so saved selections
  still resolve.

The rebuilt set is nine scenes. It is intentionally smaller than folia-major's full catalogue:
3D/WebGL-heavy modes such as Machi, Nebbia and Diorama, and the very large shot compilers such as
Tempera, Hanabi and Sonnet, are not part of this pass. They can be added as new `IFoliaScene`
implementations without touching the host.

## Scenes

| ID | 中文 | English | What it does |
| --- | --- | --- | --- |
| 2 | 流光 | Luminous | A loose, breathing single line. Words wake in order around the centre with karaoke lift, gold bloom, a progress rule and a soft drifting stage. |
| 3 | 心象 | Mindscape | Words and characters are scattered across the stage with varied size and rotation; the active word is circled by a gold halo while a ghost echo, shapes and dust drift behind. |
| 4 | 云阶 | Partita | Large words staged as a stepped staircase of rows with thin guide rules and endpoint ticks; rows and reveals follow the vocal timing. |
| 5 | 倾诉 | Tilt | The line splits into one to four rows; plain rows alternate with large italic/staggered rows, characters tilt in alternately, and steam curls rise through the stage. |
| 8 | 回环 | Claddagh | The active line and its neighbours travel around concentric rings with a glowing hub, ticks, travelling glints and beat-driven ring pulses. |
| 14 | 绘光 | Lumiere | A large luminous stage line lit by sweeping volumetric beams, drifting smoke, constellation line art and dust; the active word carries a warm bloom. |
| 17 | 调谐 | Tune | A pixel-art world with four deterministically chosen scenes, a walking character reacting to the beat and pixel-font lyric banners sliding across the grid. |
| 9 | 时计 | Pendolo | A clockwork dial with layered gear trains, a glass face, circular/rotating lyric lines, tick rings and a beat shockwave through the mechanism. |
| 1 | 静止 | Still | A static, low-distraction centred presentation of the current line with translation. |

Alongside them, **经典 / Classic** remains the host's built-in scrolling lyric view and is not a
plugin effect.

## How a scene works

`LemonNeo.Desktop` passes the active row, playback clock, word timings, theme accent/canvas/ink
colours, artwork data, Romanization and translation to the renderer. The renderer
(`LyricStage.cs` in the plugin) does the following once per frame:

1. Analyses the borrowed 36-band spectrum. `FoliaAudio` exposes `Level`, `Bass`, `Mid`, `Treble`,
   a decaying onset `Beat`, a slow `Pulse`, and `WordPulse` derived from the current word or line
   start. When no FFT is available, scenes fall back to word/line timing instead of going still.
2. Builds a `FoliaPalette` from the theme accent, canvas, text colour and (when present) the
   cover's encoded bytes. Cover colours are sampled deterministically and blended with the theme;
   no image decoding happens per frame.
3. Builds an immutable `FoliaFrame`: stage size, time, line progress, entrance/exit envelopes,
   stable per-document seed, palette, audio and source data.
4. Calls `IFoliaScene.Prepare(frame, targets)` on the UI thread. The scene returns a cached
   `FoliaArt` and publishes hit rectangles for the current row so clicking the painted lyric
   still seeks.
5. Queues the scene's `FoliaArt.Paint(SKCanvas, in FoliaFrame)` as an Avalonia custom draw
   operation. `Paint` only reads the art and frame snapshot; it never mutates layout that a
   previous asynchronous draw could still be using.

### Skia object lifetime (important for scene authors)

Avalonia records a custom draw operation on the UI thread and may replay it later on the
compositor thread. That replay can happen **after** the user switches effect, the current line
changes, the track changes or the lyrics page detaches — at which point the UI thread has
already called the old scene's `Dispose`. Eagerly disposing native objects that the recorded
frame still references (`SKFont`, `SKTypeface`, `SKPath`, `SKBitmap`, `SKImage`, …) is a native
use-after-free: the process dies inside Skia with `0xc0000005`, often with a stack such as
`FoliaGlow.DrawGlyph → SKFont.CountGlyphs`, `PartitaArt.Mark → SKCanvas.DrawPath` or
`LumiereStage.PaintBeams → SKPath.Reset`.

The rule for the rebuilt scenes is therefore:

- Per-call temporary `SKPaint`/`SKPath`/`SKShader` objects may be disposed at the end of that
  `Paint` call.
- Cached objects owned by a `FoliaArt` snapshot — fonts, typefaces, paths, bitmaps, smoke
  images, tick geometry — must **not** be disposed from `Dispose` or from a "retired art"
  queue. The recorded draw operation holds a managed reference to the art, so the object stays
  alive until the compositor has finished with it; after that the GC finalizes the SkiaSharp
  wrappers. `FoliaText.Dispose`, `TuneRaster.Dispose`, `PartitaArt.Dispose`,
  `PendoloGearKit.Dispose` and `LumiereStage.Dispose` are deliberately lifetime-safe no-ops for
  this reason.
- `ReduceMotion`, line changes and scene switches all go through the same snapshot lifetime; do
  not add back an eager native free in a hot path.

Shared helpers under `Folia/`:

- `FoliaText.cs` — grapheme shaping with lyric-font fallback, `FoliaLine.Create` (provider words or
  synthesized tokens, shared `LyricAnimationTiming` envelopes), `FoliaGlow.DrawGlyph` (unreached
  ink → reached gold, lift, glow, scale).
- `FoliaDecor.cs` — themed veil, drifting oversized geometry, fine orbits, dust, vignette and a
  soft text backdrop used by the typographic scenes.
- `FoliaMath.cs`, `FoliaDraw.cs`, `FoliaPalette.cs` — easing/noise/colour, small Skia primitives
  and palette extraction.

Themes: scenes use `Ink`/`InkSoft` for unsung text, `Gold` for lit text, `Accent` and the decor
swatches (`Rose`, `Sky`, `Mint`) for atmosphere. Both dark and light themes are supported.
`ReduceMotion` renders a settled frame; `Still` is static by design.

## Selecting and viewing

Choose **Open lyric effects window** in the header of the main Lyrics page. The window
has its own theme-coloured background and never uses the player's mesh renderer. Use the
top-right menu to choose Classic or a plugin scene. The settings menu controls timing,
fonts, alignment, translation and romanization separately from both other lyric views.
Scenes can supply their own typography and layout. Browsing manually shows the scrolling
list. **Follow current line** restores the scene.

The bottom bar controls the same playback session as the main player. Use **F11** or the
fullscreen button to toggle fullscreen. **Escape** dismisses an open menu first, then exits
fullscreen. Moving the pointer into the window reveals the controls. They fade out on exit
and after three idle seconds in fullscreen. Reduce Motion removes the transitions.
The effects window stays open
when you leave the Lyrics page or hide the player.

When the lyric provider is untimed, the stage is not shown and the scrolling list is used. When
there is no current word timing, scenes synthesize uniform grapheme timings from the line bounds;
when FFT data has not arrived yet, they follow the word/line onsets.

## Developer preview harness

`artifacts/folia-review/` (ignored by git, local tooling) renders any scene headlessly with a
deterministic synthetic spectrum, optional cover-derived mesh background and fixed lyrics:

```powershell
dotnet build artifacts/folia-review/Review.csproj -c Release
dotnet run --project artifacts/folia-review/Review.csproj -c Release --no-build -- `
  --mode still --style Luminous --times 5200,9600,14400 --immersive --artwork `
  --out artifacts/folia-review/out/Luminous
dotnet run --project artifacts/folia-review/Review.csproj -c Release --no-build -- `
  --mode video --style all --start 8400 --duration 6 --fps 24 --label --immersive --artwork `
  --name folia-demo --out artifacts/folia-review/out/final
```

`--style` accepts `all`, an English name (`Luminous`, `Mindscape`, `Partita`, `Tilt`, `Claddagh`,
`Lumiere`, `Tune`, `Pendolo`, `Still`) or a numeric ID. Other switches: `--doc mixed|english|long`,
`--theme dark|light`, `--width`, `--height`, `--culture zh-CN` (labels in Chinese). The harness
loads the real plugin and presenter; it is not part of the shipped application.

The automated tests cover plugin discovery, saved selection, immersion, hit areas, renderer
failure recovery, every scene at small sizes and wrapped lines, and long lines in both themes
with and without reduced motion.

## Credits and licensing

The visual language follows [folia-major](https://github.com/chthollyphile/folia-major)
(AGPL-3.0). Lemon Neo is GPL-3.0; the C# scenes are therefore an original, independent
implementation of the same visual ideas rather than a port of AGPL source, and no folia-major code
or artwork is copied or linked. Credits are recorded in the plugin's `THIRD-PARTY.md`.

Tune's pixel lyric banners use **Fusion Pixel Font 10px** (SIL Open Font License 1.1), shipped as
`plugins/LemonNeo.Plugin.LyricEffects/Assets/fusion-pixel-10px.fpx` with
`licenses/fusion-pixel-OFL.txt` next to the deployed plugin.
