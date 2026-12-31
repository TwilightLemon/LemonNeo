using LemonNeo.Abstractions.Providers;

namespace LemonNeo.Plugin.Kugou.Tests;

internal static class KugouFixture
{
    internal const string Profile = """{"data":{"userid":42}}""";
    internal const string Song = """
        {"mixsongid":4,"filename":"Singer - Song.mp3","hash":"1234567890abcdef1234567890abcdef","timelen":120000}
        """;

    internal static async Task<KugouUserPlugin> CreateAsync(Func<HttpRequestMessage, string> respond)
    {
        var plugin = new KugouUserPlugin(new TestHandler(request =>
            request.RequestUri!.AbsolutePath == "/v3/get_my_info" ? Profile : respond(request)));
        await plugin.InitializeAsync(KugouAuthenticationTests.SignedIn(), default);
        return plugin;
    }

    internal sealed class Registry(IMusicProvider provider) : IProviderRegistry
    {
        public IReadOnlyCollection<IMusicProvider> Providers { get; } = [provider];
        public IMusicProvider? Get(string id) => id == provider.Id ? provider : null;
    }
}
