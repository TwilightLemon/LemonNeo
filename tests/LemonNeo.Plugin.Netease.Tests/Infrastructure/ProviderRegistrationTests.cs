using Xunit;

namespace LemonNeo.Plugin.Netease.Tests;

public sealed class ProviderRegistrationTests
{
    [Fact]
    public Task RegistersSeparateLibraryAndPlaybackSource() =>
        ProviderContract.VerifyAsync(new NeteaseUserPlugin(), "netease", "song-id");
}
