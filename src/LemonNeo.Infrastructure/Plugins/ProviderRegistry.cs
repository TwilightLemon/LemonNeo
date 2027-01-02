using System.Globalization;
using LemonNeo.Abstractions.Plugins;
using LemonNeo.Abstractions.Providers;
using Microsoft.Extensions.Logging;

namespace LemonNeo.Infrastructure.Plugins;

internal sealed class ProviderRegistry : IProviderRegistry, IPlaybackSourceProviderRegistry
{
    private readonly object _gate = new();

    private readonly Dictionary<string, PlaybackSourceProviderRegistration> _playbackSources =
        new(StringComparer.OrdinalIgnoreCase);

    private readonly Dictionary<string, IMusicProvider> _providers =
        new(StringComparer.OrdinalIgnoreCase);

    private readonly List<(string Package, MusicPlatform Platform)> _platforms = [];

    public CultureInfo UICulture { get; internal set; } = CultureInfo.CurrentUICulture;

    public IReadOnlyCollection<MusicPlatform> Platforms
    {
        get
        {
            lock (_gate)
                return _platforms.Select(item => item.Platform)
                    .DistinctBy(p => p.Namespace, StringComparer.OrdinalIgnoreCase).ToArray();
        }
    }

    public MusicPlatform? GetPlatform(string sourceNamespace)
    {
        lock (_gate)
            return _platforms.FirstOrDefault(item =>
                item.Platform.Namespace.Equals(sourceNamespace, StringComparison.OrdinalIgnoreCase)).Platform;
    }

    // Manifests load in stable order. Keep later declarations for fallback on unload.
    internal void RegisterPlatforms(PluginManifest manifest, string directory, ILogger logger)
    {
        foreach (var platform in manifest.MusicPlatforms ?? [])
        {
            if (platform is null || string.IsNullOrWhiteSpace(platform.Namespace) || string.IsNullOrWhiteSpace(platform.Name))
            {
                logger.LogWarning("Ignoring an incomplete music platform in {Plugin}", manifest.Id);
                continue;
            }
            string? icon = null;
            if (!string.IsNullOrWhiteSpace(platform.Icon))
            {
                try
                {
                    var path = Path.GetFullPath(platform.Icon, directory);
                    var relative = Path.GetRelativePath(directory, path);
                    if (Path.IsPathRooted(platform.Icon) || Path.IsPathRooted(relative) ||
                        relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal) ||
                        !path.EndsWith(".svg", StringComparison.OrdinalIgnoreCase) ||
                        !File.Exists(path) || new FileInfo(path).Length is 0 or > 262144)
                        throw new InvalidDataException("Expected a local SVG inside the plugin directory.");
                    icon = path;
                }
                catch (Exception error) when (error is IOException or ArgumentException or InvalidDataException
                                              or UnauthorizedAccessException or NotSupportedException)
                {
                    logger.LogWarning(error, "Ignoring icon for {Namespace} in {Plugin}", platform.Namespace, manifest.Id);
                }
            }
            var names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (platform.LocalizedNames is not null)
                foreach (var (culture, name) in platform.LocalizedNames)
                    names.TryAdd(culture, name);

            lock (_gate)
            {
                if (GetPlatform(platform.Namespace) is not null)
                    logger.LogWarning("Platform {Namespace} already registered, keeping {Plugin} as fallback",
                        platform.Namespace, manifest.Id);
                _platforms.Add((manifest.Id, platform with { Icon = icon, LocalizedNames = names }));
            }
        }
    }

    internal void RemovePlatforms(string package)
    {
        lock (_gate) _platforms.RemoveAll(p => p.Package == package);
    }

    public ProviderRegistry(IEnumerable<IMusicProvider>? hostProviders = null)
    {
        foreach (var provider in hostProviders ?? []) Register(provider);
    }

    public IReadOnlyCollection<PlaybackSourceProviderRegistration> Sources
    {
        get
        {
            lock (_gate)
            {
                return _playbackSources.Values
                    .OrderBy(source => source.ProviderId, StringComparer.OrdinalIgnoreCase)
                    .ToArray();
            }
        }
    }

    PlaybackSourceProviderRegistration? IPlaybackSourceProviderRegistry.Get(string providerId)
    {
        lock (_gate)
        {
            return _playbackSources.GetValueOrDefault(providerId);
        }
    }

    public IReadOnlyCollection<IMusicProvider> Providers
    {
        get
        {
            lock (_gate)
            {
                return _providers.Values.OrderBy(provider => provider.Id).ToArray();
            }
        }
    }

    public IMusicProvider? Get(string providerId)
    {
        lock (_gate)
        {
            return _providers.GetValueOrDefault(providerId);
        }
    }

    internal void Register(IMusicProvider provider)
    {
        var id = provider.Id;
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        // Read plugin declarations before publishing any part of the registration.
        var source = provider is IPlaybackProvider playback
            ? new PlaybackSourceProviderRegistration(id, provider, playback, playback.AcceptedIdSchemes.ToArray())
            : null;

        lock (_gate)
        {
            if (!_providers.TryAdd(id, provider))
                throw new PluginLoadException($"Provider '{id}' is already registered.");

            if (source is not null) _playbackSources.Add(id, source);
        }
    }

    internal void Remove(IEnumerable<IMusicProvider> providers)
    {
        lock (_gate)
        {
            foreach (var provider in providers)
                if (_providers.TryGetValue(provider.Id, out var current) && ReferenceEquals(current, provider))
                {
                    _providers.Remove(provider.Id);
                    _playbackSources.Remove(provider.Id);
                }
        }
    }
}

internal sealed class PluginLoadException(string message, Exception? innerException = null)
    : Exception(message, innerException);