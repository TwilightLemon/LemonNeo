using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace LemonNeo.Plugin.Netease;

internal static class NeteaseWebCrypto
{
    private const string PresetKey = "0CoJUm6Qyw8W8jud";
    private const string Iv = "0102030405060708";
    private const string Base62 = "abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789";
    private const string PublicKey = """
        -----BEGIN PUBLIC KEY-----
        MIGfMA0GCSqGSIb3DQEBAQUAA4GNADCBiQKBgQDgtQn2JZ34ZC28NWYpAUd98iZ37BUrX/aKzmFbt7clFSs6sXqHauqKWqdtLkF2KexO40H1YTX8z2lSgBBOAxLsvaklV8k4cBFK9snQXE9/DDaFt6Rr7iVZMldczhC0JNgTz+SHXT6CBHuX3e9SdB1Ua44oncaTWz7OBGLbCiK45wIDAQAB
        -----END PUBLIC KEY-----
        """;

    internal static (string Parameters, string Key) Encrypt(object payload, string? secret = null)
    {
        secret ??= RandomNumberGenerator.GetString(Base62, 16);
        if (secret.Length != 16) throw new ArgumentException("The Netease secret must contain 16 characters.", nameof(secret));
        var text = JsonSerializer.Serialize(payload);
        var inner = Convert.ToBase64String(Aes(text, PresetKey));
        var outer = Convert.ToBase64String(Aes(inner, secret));
        using var rsa = RSA.Create();
        rsa.ImportFromPem(PublicKey);
        var encrypted = rsa.Encrypt(Encoding.UTF8.GetBytes(new string(secret.Reverse().ToArray())),
            RSAEncryptionPadding.Pkcs1);
        return (outer, Convert.ToHexStringLower(encrypted));
    }

    private static byte[] Aes(string text, string key)
    {
        using var aes = System.Security.Cryptography.Aes.Create();
        aes.Key = Encoding.UTF8.GetBytes(key);
        aes.IV = Encoding.UTF8.GetBytes(Iv);
        aes.Mode = CipherMode.CBC;
        aes.Padding = PaddingMode.PKCS7;
        using var encryptor = aes.CreateEncryptor();
        var bytes = Encoding.UTF8.GetBytes(text);
        return encryptor.TransformFinalBlock(bytes, 0, bytes.Length);
    }
}
