using System.Diagnostics;
using System.Reflection;
using System.Text;

namespace LemonNeo.Abstractions.Providers;

/// <summary>
///     A provider-owned brand image. Plugins return self-contained SVG markup without referencing
///     Avalonia; the host validates and renders the supported subset and provides a fallback.
/// </summary>
public sealed record ProviderIcon(string Svg)
{
    /// <summary>Optional artwork must not prevent a provider from registering.</summary>
    public static ProviderIcon? TryFromResource(Assembly assembly, string resourceName)
    {
        try
        {
            var icon = FromResource(assembly, resourceName);
            if (!string.IsNullOrWhiteSpace(icon.Svg)) return icon;
            Trace.TraceWarning("Empty provider icon '{0}' in '{1}'.", resourceName, assembly.FullName);
        }
        catch (Exception error) when (error is InvalidOperationException or IOException or UnauthorizedAccessException
                                      or ArgumentException or NotSupportedException or BadImageFormatException)
        {
            Trace.TraceWarning("Cannot read provider icon '{0}' in '{1}': {2}",
                resourceName, assembly.FullName, error.Message);
        }
        return null;
    }

    public static ProviderIcon FromResource(Assembly assembly, string resourceName)
    {
        using var stream = assembly.GetManifestResourceStream(resourceName)
                           ?? throw new InvalidOperationException(
                               $"Provider icon resource '{resourceName}' was not found.");
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return new ProviderIcon(reader.ReadToEnd());
    }
}

public sealed record ProviderDescriptor(string Name, string Description)
{
    /// <summary>Optional provider-owned artwork. The host falls back to a generic icon when absent or invalid.</summary>
    public ProviderIcon? Icon { get; init; }
}

public interface IMusicProvider
{
    string Id { get; }
    ProviderDescriptor Descriptor { get; }
}

public interface IProviderRegistry
{
    IReadOnlyCollection<IMusicProvider> Providers { get; }
    IMusicProvider? Get(string providerId);
}
