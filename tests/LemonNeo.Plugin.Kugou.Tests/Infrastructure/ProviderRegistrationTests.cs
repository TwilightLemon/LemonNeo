using Xunit;

namespace LemonNeo.Plugin.Kugou.Tests;

public sealed class ProviderRegistrationTests
{
    [Fact]
    public Task RegistersSeparateLibraryAndPlaybackSource() =>
        ProviderContract.VerifyAsync(new KugouUserPlugin(), "kugou", "audio-hash");
}
