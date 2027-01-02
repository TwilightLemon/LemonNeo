using System.Globalization;

namespace LemonNeo.Abstractions.Providers;

public sealed record ProviderDescriptor(string Name, string Description);

/// <summary>Platform identity is independent of the plugin that supplies a particular capability.</summary>
public sealed record MusicPlatform(string Namespace, string Name)
{
    public IReadOnlyDictionary<string, string> LocalizedNames { get; init; } = new Dictionary<string, string>();
    public string? Icon { get; init; }

    public string GetName(CultureInfo culture)
    {
        for (; culture.Name.Length != 0; culture = culture.Parent)
            if (LocalizedNames.TryGetValue(culture.Name, out var name) && !string.IsNullOrWhiteSpace(name))
                return name;
        return Name;
    }
}

public interface IMusicPlatformRegistry
{
    IReadOnlyCollection<MusicPlatform> Platforms { get; }
    MusicPlatform? GetPlatform(string sourceNamespace);

    /// <summary>The host's selected language, independent of the calling thread.</summary>
    CultureInfo UICulture { get; }
    string? GetPlatformName(string sourceNamespace) => GetPlatform(sourceNamespace)?.GetName(UICulture);
}

public interface IMusicProvider
{
    string Id { get; }
    ProviderDescriptor Descriptor { get; }
}

public interface IProviderRegistry : IMusicPlatformRegistry
{
    IReadOnlyCollection<IMusicProvider> Providers { get; }
    IMusicProvider? Get(string providerId);
}
