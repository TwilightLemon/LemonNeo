# Lyric Effects dependencies and credits

The desktop host supplies the graphics runtime. This plugin does not bundle private copies.

| Package | Version | License |
| --- | --- | --- |
| [Avalonia and Avalonia.Skia](https://github.com/AvaloniaUI/Avalonia) | 12.2.0 | [MIT](https://github.com/AvaloniaUI/Avalonia/blob/master/licence.md) |
| [SkiaSharp](https://github.com/mono/SkiaSharp) | 3.119.4 | [MIT](https://github.com/mono/SkiaSharp/blob/main/LICENSE.md) |

## Visual language

The rebuilt playback scenes follow the visual language of
[folia-major](https://github.com/chthollyphile/folia-major) (AGPL-3.0): luminous karaoke typography, drifting
geometric decor, pixel-art worlds and clockwork layouts. The C# renderer in this plugin is an original,
independent implementation for Avalonia/Skia; no source code from folia-major is copied or linked.

## Fonts

`Assets/fusion-pixel-10px.fpx` is the glyph subset of **Fusion Pixel Font 10px (proportional, zh_Hans)**,
release 2026.11.10, <https://github.com/TakWolf/fusion-pixel-font>, licensed under the SIL Open Font License 1.1.
The licence text is shipped next to the plugin as `licenses/fusion-pixel-OFL.txt`. The Tune scene uses this font
to rasterise its lyric banners; the glyph bitmaps are unchanged from the upstream FPX conversion.
