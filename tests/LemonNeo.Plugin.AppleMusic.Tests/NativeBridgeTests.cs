using LemonNeo.Plugin.AppleMusic;
using LemonNeo.Abstractions.Providers;
using LemonNeo.Core.Exceptions;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace LemonNeo.Plugin.AppleMusic.Tests;

internal sealed class BridgeFactAttribute : FactAttribute
{
    public BridgeFactAttribute()
    {
        if (NativeBridge.FindExecutable() is null)
            Skip = "Requires the built Apple Music native helper.";
    }
}

public sealed class NativeBridgeTests
{
    [BridgeFact]
    public async Task HelperReportsNoSessionAndRefusesPlaybackWithoutSignIn()
    {
        var executable = NativeBridge.FindExecutable();
        Assert.NotNull(executable);
        var directory = Directory.CreateTempSubdirectory("LemonNeo-apple-bridge-");
        try
        {
            await using var bridge = new NativeBridge(executable!, directory.FullName, null,
                NullLogger.Instance);
            var status = await bridge.GetSessionStatusAsync();
            Assert.False(status.SignedIn);
            Assert.False(status.HasStoreSession);
            var error = await Assert.ThrowsAsync<NativeBridgeException>(() =>
                bridge.OpenStreamAsync("1440833098", "hires"));
            Assert.Equal("notAuthenticated", error.Code);
            await bridge.SignOutAsync();
            await bridge.CancelLoginAsync();
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [BridgeFact]
    public async Task PluginUsesTheHelperAndAdvertisesNativeSignIn()
    {
        var directory = Directory.CreateTempSubdirectory("LemonNeo-apple-plugin-");
        try
        {
            var plugin = new AppleMusicPlugin();
            var context = new TestPluginContext { CacheRoot = directory.FullName };
            await plugin.InitializeAsync(context, new NeverCalledHandler(), enableNative: true);
            var methods = await plugin.GetAvailableMethodsAsync();
            Assert.Contains(AuthMethod.Password, methods);
            Assert.Contains(AuthMethod.Browser, methods);
            Assert.False(plugin.State.IsAuthenticated);
            var error = await Assert.ThrowsAsync<ProviderException>(() =>
                plugin.BeginPasswordSignInAsync("invalid", "secret"));
            Assert.Contains("email", error.Message, StringComparison.OrdinalIgnoreCase);
            await plugin.ShutdownAsync(default);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    private sealed class NeverCalledHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,
            CancellationToken cancellationToken) =>
            throw new InvalidOperationException("Native initialization must not use the web client.");
    }
}
