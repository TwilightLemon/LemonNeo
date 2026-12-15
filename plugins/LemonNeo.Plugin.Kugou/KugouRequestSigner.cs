using System.Security.Cryptography;
using System.Text;

namespace LemonNeo.Plugin.Kugou;

internal static class KugouRequestSigner
{
    public const int AppId = 3116;
    public const int ClientVersion = 11440;
    private const string AppSalt = "LnT6xpN3khm36zse0QzvmgTZ3waWdRSA";
    private const string WebSalt = "NVPh5oo715z5DIWAeQlhMDsWXXQV4hwt";

    // The QR endpoints sort complete pairs. The app gateway sorts keys before appending the body.
    public static string Sign(IReadOnlyDictionary<string, string> query, string body, bool web)
    {
        var salt = web ? WebSalt : AppSalt;
        var fields = web
            ? query.Select(pair => $"{pair.Key}={pair.Value}").Order(StringComparer.Ordinal)
            : query.OrderBy(pair => pair.Key, StringComparer.Ordinal).Select(pair => $"{pair.Key}={pair.Value}");
        return Digest(salt + string.Concat(fields) + body + salt);
    }

    public static string PlaybackKey(string hash, string mid, string userId) =>
        Digest($"{hash}185672dd44712f60bb1736df5a377e82{AppId}{mid}{userId}");

    public static string MetadataKey(long timestamp) => Digest($"{AppId}{AppSalt}{ClientVersion}{timestamp}");

    // MD5 is required by the service's wire protocol.
    public static string Digest(string value) => Convert.ToHexStringLower(MD5.HashData(Encoding.UTF8.GetBytes(value)));
}
