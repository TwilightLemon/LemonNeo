using LemonNeo.Abstractions.Storage;
using LemonNeo.Desktop.Services;

namespace LemonNeo.Desktop.Tests;

internal sealed class TestPaths : IAppPathProvider, IDesktopStorageService, IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("LemonNeo-desktop-");
    public string ConfigurationDirectory => Path.Combine(_root.FullName, "config");
    public string DataDirectory => _root.FullName;
    public string CacheDirectory => Path.Combine(_root.FullName, "cache");
    public string MusicLibraryDirectory => Path.Combine(_root.FullName, "library");
    internal string? InstalledPlugins { get; set; }
    public string PluginDirectory => InstalledPlugins ?? Path.Combine(_root.FullName, "plugins");
    public string DataProtectionKeysDirectory => Path.Combine(_root.FullName, "keys");
    public string GetPackageConfigurationDirectory(string packageId) => Path.Combine(ConfigurationDirectory, packageId);
    public string GetEntityConfigurationFile(string packageId, string entityName) =>
        Path.Combine(GetPackageConfigurationDirectory(packageId), entityName + ".json");
    public string GetPluginCredentialDirectory(string pluginId) => Path.Combine(DataDirectory, "credentials", pluginId);
    public Task ChangeLibraryAsync(string directory, CancellationToken cancellationToken) => throw new NotSupportedException();
    public Task ChangeCacheAsync(string directory, CancellationToken cancellationToken) => throw new NotSupportedException();
    public void Dispose() => _root.Delete(true);
}
