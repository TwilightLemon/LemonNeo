using LemonNeo.Abstractions.Plugins;
using LemonNeo.Abstractions.Providers;
using LemonNeo.Core.Music;
using Xunit;

namespace LemonNeo.Plugin.Tests;

internal static class ProviderContract
{
    internal static async Task VerifyAsync(ILemonPlugin plugin, string serviceId, string primaryKind)
    {
        var context = new TestPluginContext();
        await plugin.InitializeAsync(context, default);
        try
        {
            Assert.Equal(2, context.Providers.Count);
            var library = Assert.Single(context.Providers, provider => provider.Id == serviceId);
            Assert.Same(plugin, library);
            Assert.False(library is IPlaybackProvider);
            Assert.IsAssignableFrom<IPlaylistProvider>(library);
            Assert.Contains(serviceId, Assert.IsAssignableFrom<ISearchProvider>(library).SearchNamespaces);

            var source = Assert.Single(context.Providers, provider => provider is IPlaybackProvider);
            Assert.Equal(serviceId + "-playback", source.Id);
            Assert.False(source is IAuthenticationProvider);
            Assert.Equal(source.Id, Assert.IsAssignableFrom<IListeningHistoryProvider>(library).PlaybackProviderId);
            var playback = (IPlaybackProvider)source;
            Assert.Equal(new MusicIdScheme(serviceId, primaryKind), playback.PrimaryIdScheme);
            Assert.All(playback.AcceptedIdSchemes, scheme => Assert.Equal(serviceId, scheme.Namespace));
        }
        finally
        {
            await plugin.ShutdownAsync(default);
        }
        Assert.All(context.ClientHandlers, handler => Assert.True(handler.IsDisposed));
    }
}
