using System.Globalization;
using System.Numerics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using LemonNeo.Core.Exceptions;

namespace LemonNeo.Plugin.Kugou;

// Service-specific encoding for the account API. Transport uses HTTPS and the host protects stored credentials.
internal static class KugouLoginProtocol
{
    private const string PublicKey =
        "MIGfMA0GCSqGSIb3DQEBAQUAA4GNADCBiQKBgQDECi0Np2UR87scwrvTr72L6oO01rBbbBPriSDFPxr3Z5syug0O24QyQO8bg27+0+4kBzTBTBOZ/WWU0WryL1JSXRTXLgFVxtzIY41Pe7lPOgsfTCn5kZcvKhYKJesKnnJDNr5/abvTGf+rHG3YRwsCHcQ08/q6ifSioBszvb3QiwIDAQAB";

    public static string Encrypt(object value)
    {
        using var rsa = RSA.Create();
        rsa.ImportSubjectPublicKeyInfo(Convert.FromBase64String(PublicKey), out _);
        var parameters = rsa.ExportParameters(false);
        var bytes = JsonSerializer.SerializeToUtf8Bytes(value, KugouApiClient.JsonOptions);
        var length = parameters.Modulus!.Length;
        if (bytes.Length > length) throw new ProviderException("Invalid Kugou account response.");
        // The Kugou protocol right-pads its JSON with zeros to one modulus block.
        Array.Resize(ref bytes, length);
        var result = BigInteger.ModPow(new BigInteger(bytes, true, true),
            new BigInteger(parameters.Exponent!, true, true), new BigInteger(parameters.Modulus, true, true));
        return Convert.ToHexStringLower(result.ToByteArray(true, true)).PadLeft(length * 2, '0');
    }

    public static async Task<KugouSessionState> RenewAsync(KugouApiClient api, KugouSessionState session, CancellationToken token)
    {
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var key = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(8));
        var responseKey = KugouRequestSigner.Digest(key);
        var payload = new
        {
            dfid = "-",
            p3 = Encode(JsonSerializer.Serialize(new { clienttime = now / 1000, token = session.Token },
                KugouApiClient.JsonOptions), "c24f74ca2820225badc01946dba4fdf7"),
            plat = 1,
            t1 = Encode($"{session.T1}|{now}", "5e4ef500e9597fe004bd09a46d8add98"),
            t2 = Encode($"{session.Mid}|0f607264fc6318a92b9e13c65db7cd3c|02:00:00:00:00:00|LemonNeo|{now}",
                "fd14b35e3f81af3817a20ae7adae7020"),
            t3 = "MCwwLDAsMCwwLDA=",
            pk = Encrypt(new { clienttime_ms = now, key }),
            @params = Encode("{}", responseKey),
            userid = long.Parse(session.UserId, CultureInfo.InvariantCulture),
            clienttime_ms = now,
            dev = "LemonNeo"
        };
        var root = await api.RequestAsync("v5/login_by_token", token, body: payload, session: session, renewal: true);
        var data = root.Field("data");
        if (data.Text("userid") is { } id && id != session.UserId) throw new KugouSessionExpiredException();
        var updated = data.Text("token");
        if (data.Text("secu_params") is { } encrypted)
        {
            try
            {
                using var aes = Aes.Create();
                aes.Key = Encoding.UTF8.GetBytes(responseKey);
                var plain = Encoding.UTF8.GetString(aes.DecryptCbc(Convert.FromHexString(encrypted),
                    Encoding.UTF8.GetBytes(responseKey[^16..])));
                updated = plain.StartsWith('{') ? JsonSerializer.Deserialize<JsonElement>(plain).Text("token") : plain;
            }
            catch (Exception error) when (error is FormatException or CryptographicException or JsonException)
            {
                throw new ProviderException("Invalid Kugou session renewal response.");
            }
        }
        if (string.IsNullOrWhiteSpace(updated)) throw new KugouSessionExpiredException();
        return session with { Token = updated, T1 = data.Text("t1") ?? session.T1 };
    }

    private static string Encode(string value, string key)
    {
        using var aes = Aes.Create();
        aes.Key = Encoding.UTF8.GetBytes(key);
        return Convert.ToHexStringLower(aes.EncryptCbc(Encoding.UTF8.GetBytes(value), Encoding.UTF8.GetBytes(key[^16..])));
    }
}
