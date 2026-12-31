using Xunit;

namespace LemonNeo.Plugin.QqMusic.Tests;

public sealed class ProviderRegistrationTests
{
    [Fact]
    public Task RegistersSeparateLibraryAndPlaybackSource() =>
        ProviderContract.VerifyAsync(new QqMusicUserPlugin(), "qqmusic", "song-mid");
}
