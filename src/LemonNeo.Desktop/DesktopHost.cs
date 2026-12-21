using System.Globalization;
using LemonNeo.Abstractions.Providers;
using LemonNeo.Abstractions.Storage;
using LemonNeo.Desktop.Abstractions.Lyrics;
using LemonNeo.Desktop.Services;
using LemonNeo.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace LemonNeo.Desktop;

public sealed class DesktopHost(
    IAppPathProvider paths,
    string libraryDirectory,
    string cacheDirectory,
    IDesktopStorageService storageService,
    IEnumerable<IMusicProvider>? hostProviders = null)
    : AppHost(paths, new HostOptions(paths.PluginDirectory, libraryDirectory, cacheDirectory), services =>
    {
        services.AddSingleton(storageService);
        services.AddLogging(builder => builder.AddDebug());
        services.AddSingleton<ArtworkService>();
        services.AddHttpClient<GitHubReleaseClient>(client =>
        {
            client.Timeout = TimeSpan.FromSeconds(15);
            client.MaxResponseContentBufferSize = 1024 * 1024;
        });
        foreach (var provider in hostProviders ?? []) services.AddSingleton(provider);
    })
{
    internal IReadOnlyList<LyricEffectOption> GetLyricEffects(CultureInfo culture)
    {
        var options = new List<LyricEffectOption>();
        foreach (var plugin in GetPluginExtensions<ILyricEffectPlugin>())
        {
            try
            {
                var package = plugin.Descriptor.Id;
                var effects = plugin.GetEffects(culture)
                    .Where(effect => effect.Id > 0 && !string.IsNullOrWhiteSpace(effect.Name) &&
                                     effect.CreateRenderer is not null)
                    .DistinctBy(effect => effect.Id)
                    .Select(effect => new LyricEffectOption(package, effect)).ToArray();
                options.AddRange(effects);
            }
            catch (Exception error)
            {
                Get<ILogger<DesktopHost>>().LogWarning(error, "Could not enumerate effects from {Plugin}.",
                    plugin.GetType().FullName);
            }
        }
        return options;
    }
}

internal sealed record LyricEffectOption(string PluginId, LyricEffect Effect);
