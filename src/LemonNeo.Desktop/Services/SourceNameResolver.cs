using LemonNeo.Abstractions.Providers;
using LemonNeo.Core.Music;
using LemonNeo.Desktop.Controls.Shared;
using static LemonNeo.Desktop.Services.LanguageManager;

namespace LemonNeo.Desktop.Services;

/// <summary>Localize built-in labels and render platform metadata for the selected language.</summary>
internal static class SourceNameResolver
{
    private static bool IsLocal(string? id) =>
        string.Equals(id, "local", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(id, MusicIdNamespaces.File, StringComparison.OrdinalIgnoreCase);

    public static string Resolve(string? source, IProviderRegistry? providers)
    {
        var id = source?.Trim();
        if (string.IsNullOrEmpty(id)) return GetCurrentValue(Keys.PlaybackSourceUnknown);
        if (IsLocal(id)) return GetCurrentValue(Keys.HomeLocal);
        if (id.Equals("library", StringComparison.OrdinalIgnoreCase)) return GetCurrentValue(Keys.HomeManual);
        return providers?.GetPlatformName(id) ?? providers?.Get(id)?.Descriptor.Name ?? id;
    }

    public static string? Icon(string? source, IMusicPlatformRegistry? platforms) =>
        IsLocal(source) ? SourceIconCatalog.Local : source is null ? null : platforms?.GetPlatform(source)?.Icon;
}
