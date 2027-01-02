using LemonNeo.Abstractions.Providers;
using LemonNeo.Core.Music;
using static LemonNeo.Desktop.Services.LanguageManager;

namespace LemonNeo.Desktop.Services;

internal static class SourceNameResolver
{
    public static string Resolve(string? source, IProviderRegistry? providers, string? playbackProviderId = null)
    {
        var id = source?.Trim();
        if (string.IsNullOrEmpty(id)) return GetCurrentValue(Keys.PlaybackSourceUnknown);
        if (id.Equals("local", StringComparison.OrdinalIgnoreCase) ||
            id.Equals(MusicIdNamespaces.File, StringComparison.OrdinalIgnoreCase))
            return GetCurrentValue(Keys.HomeLocal);
        if (id.Equals("library", StringComparison.OrdinalIgnoreCase)) return GetCurrentValue(Keys.HomeManual);

        var name = providers?.Get(id)?.Descriptor.Name;
        if (string.IsNullOrWhiteSpace(name) && !string.IsNullOrWhiteSpace(playbackProviderId))
            name = providers?.Get(playbackProviderId)?.Descriptor.Name;
        if (!string.IsNullOrWhiteSpace(name)) return name;

        // Historical library entries can outlive the plugin that supplied their namespace.
        return LocalizationService.FindValue($"SourceName_{id.ToLowerInvariant()}") ?? id;
    }
}
