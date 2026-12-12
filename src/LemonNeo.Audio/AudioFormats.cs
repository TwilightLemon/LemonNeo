using System.Collections.Frozen;

namespace LemonNeo.Audio;

public static class AudioFormats
{
    public static IReadOnlySet<string> Extensions { get; } =
        new[] { ".aiff", ".flac", ".mp3", ".ogg", ".wav" }.ToFrozenSet(StringComparer.OrdinalIgnoreCase);
}
