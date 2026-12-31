using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace LemonNeo.Plugin.Kugou;

internal sealed record KugouCloudRequest(Dictionary<string, string> Query, byte[] Body, string Md5Hex);

/// <summary>
/// Wire formats used by Kugou's cloud playlist service. The app gateway signs requests differently
/// from the cloudlist modification endpoint, so playlist writes carry their own encrypted session.
/// </summary>
internal static class KugouCloudProtocol
{
    private const string AppId = "3116";
    private const string ClientVersion = "11440";
    private const string AppKey = "LnT6xpN3khm36zse0QzvmgTZ3waWdRSA";
    private const string LowercaseAlphabet = "0123456789abcdefghijklmnopqrstuvwxyz";
    private const string PublicKey = """
        -----BEGIN PUBLIC KEY-----
        MIGfMA0GCSqGSIb3DQEBAQUAA4GNADCBiQKBgQDECi0Np2UR87scwrvTr72L6oO01rBbbBPriSDFPxr3Z5syug0O24QyQO8bg27+0+4kBzTBTBOZ/WWU0WryL1JSXRTXLgFVxtzIY41Pe7lPOgsfTCn5kZcvKhYKJesKnnJDNr5/abvTGf+rHG3YRwsCHcQ08/q6ifSioBszvb3QiwIDAQAB
        -----END PUBLIC KEY-----
        """;

    internal static KugouCloudRequest CreateCloud(KugouSessionState session, object body, long? timestamp = null)
    {
        var aes = RandomNumberGenerator.GetString(LowercaseAlphabet, 6);
        var md5 = Digest(aes);
        var time = (timestamp ?? DateTimeOffset.UtcNow.ToUnixTimeSeconds()).ToString(System.Globalization.CultureInfo.InvariantCulture);
        var key = Digest($"{AppId}{AppKey}{ClientVersion}{time}");
        var portrait = JsonSerializer.Serialize(new Dictionary<string, string>
        {
            ["aes"] = aes, ["uid"] = session.UserId, ["token"] = session.Token
        }, KugouApiClient.JsonOptions);
        var query = new Dictionary<string, string>
        {
            ["appid"] = AppId, ["clientver"] = ClientVersion, ["mid"] = session.Mid, ["clienttime"] = time,
            ["key"] = key, ["dfid"] = "-", ["p"] = RsaEncrypt(portrait).ToUpperInvariant()
        };
        var plain = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(body, KugouApiClient.JsonOptions));
        var keyBytes = Encoding.UTF8.GetBytes(md5[..16]);
        var iv = Encoding.UTF8.GetBytes(md5[16..]);
        return new KugouCloudRequest(query, AesEncrypt(plain, keyBytes, iv), md5);
    }

    internal static string DecryptCloud(byte[] response, KugouCloudRequest request)
    {
        try
        {
            return Encoding.UTF8.GetString(AesDecrypt(response, Encoding.UTF8.GetBytes(request.Md5Hex[..16]),
                Encoding.UTF8.GetBytes(request.Md5Hex[16..])));
        }
        catch (CryptographicException)
        {
            // Some cloudlist replies are plain JSON even though requests are encrypted.
            return Encoding.UTF8.GetString(response);
        }
    }

    internal static KugouCloudRequest CreateLegacyPlaylist(KugouSessionState session, object body, long? timestamp = null)
    {
        var aes = RandomNumberGenerator.GetString(LowercaseAlphabet, 6);
        var md5 = Digest(aes);
        var time = (timestamp ?? DateTimeOffset.UtcNow.ToUnixTimeSeconds()).ToString(System.Globalization.CultureInfo.InvariantCulture);
        var sign = Digest($"{AppId}{AppKey}{ClientVersion}{time}");
        var portrait = JsonSerializer.Serialize(new Dictionary<string, string>
        {
            ["aes"] = aes, ["uid"] = session.UserId, ["token"] = session.Token
        }, KugouApiClient.JsonOptions);
        var query = new Dictionary<string, string>
        {
            ["clienttime"] = time, ["key"] = sign, ["last_area"] = "gztx", ["clientver"] = ClientVersion,
            ["appid"] = AppId, ["last_time"] = time, ["p"] = RsaEncrypt(portrait).ToUpperInvariant()
        };
        var plain = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(body, KugouApiClient.JsonOptions));
        var cipher = AesEncrypt(plain, Encoding.UTF8.GetBytes(md5[..16]), Encoding.UTF8.GetBytes(md5[16..]));
        return new KugouCloudRequest(query, Encoding.UTF8.GetBytes(Convert.ToBase64String(cipher)), md5);
    }

    internal static string DecryptLegacyPlaylist(byte[] response, string md5)
    {
        try
        {
            return Encoding.UTF8.GetString(AesDecrypt(response, Encoding.UTF8.GetBytes(md5[..16]),
                Encoding.UTF8.GetBytes(md5[16..])));
        }
        catch (CryptographicException)
        {
            return Encoding.UTF8.GetString(response);
        }
    }

    private static string Digest(string value) => Convert.ToHexStringLower(MD5.HashData(Encoding.UTF8.GetBytes(value)));

    private static string RsaEncrypt(string plain)
    {
        using var rsa = RSA.Create();
        rsa.ImportFromPem(PublicKey);
        return Convert.ToHexStringLower(rsa.Encrypt(Encoding.UTF8.GetBytes(plain), RSAEncryptionPadding.Pkcs1));
    }

    private static byte[] AesEncrypt(byte[] plain, byte[] key, byte[] iv)
    {
        using var aes = Aes.Create();
        aes.Key = key;
        aes.IV = iv;
        aes.Mode = CipherMode.CBC;
        aes.Padding = PaddingMode.PKCS7;
        using var encryptor = aes.CreateEncryptor();
        return encryptor.TransformFinalBlock(plain, 0, plain.Length);
    }

    private static byte[] AesDecrypt(byte[] cipher, byte[] key, byte[] iv)
    {
        using var aes = Aes.Create();
        aes.Key = key;
        aes.IV = iv;
        aes.Mode = CipherMode.CBC;
        aes.Padding = PaddingMode.PKCS7;
        using var decryptor = aes.CreateDecryptor();
        return decryptor.TransformFinalBlock(cipher, 0, cipher.Length);
    }
}
