using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Xunit;

namespace LemonNeo.Plugin.Netease.Tests;

public sealed class NeteasePlaylistEditingTests
{
    [Fact]
    public void WeapiPayloadUsesBothAesLayersAndRsaProtectedSecret()
    {
        const string secret = "abcdefghijklmnop";
        var payload = new Dictionary<string, object>
        {
            ["name"] = "我的歌单", ["csrf_token"] = "csrf"
        };
        var (parameters, key) = NeteaseWebCrypto.Encrypt(payload, secret);
        Assert.Equal(256, key.Length);
        Assert.All(key, character => Assert.Contains(character, "0123456789abcdef"));
        var outer = Convert.FromBase64String(parameters);
        var inner = Encoding.UTF8.GetString(Decrypt(outer, secret));
        var plain = Encoding.UTF8.GetString(Decrypt(Convert.FromBase64String(inner), "0CoJUm6Qyw8W8jud"));
        using var document = JsonDocument.Parse(plain);
        Assert.Equal("我的歌单", document.RootElement.GetProperty("name").GetString());
        Assert.Equal("csrf", document.RootElement.GetProperty("csrf_token").GetString());
    }

    private static byte[] Decrypt(byte[] cipher, string key)
    {
        using var aes = Aes.Create();
        aes.Key = Encoding.UTF8.GetBytes(key);
        aes.IV = Encoding.UTF8.GetBytes("0102030405060708");
        aes.Mode = CipherMode.CBC;
        aes.Padding = PaddingMode.PKCS7;
        using var decryptor = aes.CreateDecryptor();
        return decryptor.TransformFinalBlock(cipher, 0, cipher.Length);
    }
}
