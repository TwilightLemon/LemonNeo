using CommunityToolkit.Mvvm.ComponentModel;
using LemonNeo.Abstractions.Providers;
using LemonNeo.Application.Providers;

namespace LemonNeo.Desktop.ViewModels.Metadata;

public sealed partial class MetadataSourceOption(string sourceNamespace, bool isSelected, ProviderIcon? icon = null)
    : ObservableObject
{
    [ObservableProperty] private bool _isSelected = isSelected;
    public string Namespace { get; } = sourceNamespace;
    public ProviderIcon? Icon { get; } = icon;

    /// <summary>Prefer metadata sources whose identifiers loaded playback providers can consume.</summary>
    public static IReadOnlyList<MetadataSourceOption> Create(IProviderRegistry providers,
        IPlaybackSourceProviderRegistry playbackSources)
    {
        var entries = providers.Providers
            .SelectMany(provider => MetadataService.GetSourceNamespaces(provider)
                .Where(ns => !string.IsNullOrWhiteSpace(ns))
                .Select(ns => (Namespace: ns.Trim(), provider.Descriptor.Icon)))
            .ToArray();
        var namespaces = entries.Select(entry => entry.Namespace)
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var icons = entries.Where(entry => entry.Icon is not null)
            .GroupBy(entry => entry.Namespace, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.First().Icon!, StringComparer.OrdinalIgnoreCase);
        var supported = playbackSources.Sources
            .SelectMany(source => source.AcceptedIdSchemes.Select(scheme => scheme.Namespace).Append(source.ProviderId))
            .Where(ns => !string.IsNullOrWhiteSpace(ns)).Select(ns => ns.Trim())
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        // Metadata remains useful when no loaded playback source covers these namespaces.
        var hasPreferred = namespaces.Any(supported.Contains);
        return namespaces.OrderByDescending(supported.Contains).ThenBy(ns => ns, StringComparer.OrdinalIgnoreCase)
            .Select(ns => new MetadataSourceOption(ns, !hasPreferred || supported.Contains(ns),
                icons.GetValueOrDefault(ns))).ToArray();
    }
}
