using LemonNeo.Abstractions.Providers;
using LemonNeo.Core.Music;
using LemonNeo.Desktop.Controls.Shared;

namespace LemonNeo.Desktop.Services;

/// <summary>
///     Looks up a provider-owned mark by stable provider identity. Only host-owned local files
///     and the generic fallback are handled here; platform names stay inside their plugins.
/// </summary>
internal static class SourceIconResolver
{
    public static ProviderIcon? ForProviderId(string? providerId, IProviderRegistry? providers)
    {
        if (string.IsNullOrWhiteSpace(providerId)) return null;
        var id = providerId.Trim();
        if (IsLocal(id)) return SourceIconCatalog.LocalIcon;
        return providers?.Get(id)?.Descriptor.Icon;
    }

    public static ProviderIcon? ForNamespace(string? sourceNamespace, IProviderRegistry? providers)
    {
        if (string.IsNullOrWhiteSpace(sourceNamespace)) return null;
        var ns = sourceNamespace.Trim();
        if (IsLocal(ns)) return SourceIconCatalog.LocalIcon;
        return providers?.Get(ns)?.Descriptor.Icon;
    }

    /// <summary>
    ///     Playback-only fallback when the resolving provider is unknown. A playback scheme may
    ///     supply the mark for playback, but must not attribute a lyrics source to that plugin.
    /// </summary>
    public static ProviderIcon? ForPlaybackNamespace(string? sourceNamespace, IProviderRegistry? providers)
    {
        if (ForNamespace(sourceNamespace, providers) is { } direct) return direct;
        if (string.IsNullOrWhiteSpace(sourceNamespace) || providers is null) return null;
        var ns = sourceNamespace.Trim();
        foreach (var provider in providers.Providers)
        {
            if (provider.Descriptor.Icon is not { } icon) continue;
            if (provider is IPlaybackProvider playback && playback.AcceptedIdSchemes.Any(
                    scheme => string.Equals(scheme.Namespace, ns, StringComparison.OrdinalIgnoreCase)))
                return icon;
        }
        return null;
    }

    private static bool IsLocal(string id) =>
        id.Equals("local", StringComparison.OrdinalIgnoreCase) ||
        id.Equals(MusicIdNamespaces.File, StringComparison.OrdinalIgnoreCase);
}
