using System.Security.Cryptography;
using System.Text;

namespace LemonNeo.Plugin.QqMusic;

// QQ Music web wire format, adapted from qmweb-sign (MIT). See THIRD-PARTY.md.
// The protocol constants are public. Account authentication still requires the user's session over HTTPS.
internal static class QqMusicWebProtocol
{
    public static string Sign(ReadOnlySpan<byte> json)
    {
        var digest = SHA1.HashData(json);
        var hex = Convert.ToHexString(digest);
        ReadOnlySpan<byte> mask = [89, 39, 179, 150, 218, 82, 58, 252, 177, 52, 186, 123, 120, 64, 242, 133, 143, 161, 121, 179];
        for (var i = 0; i < digest.Length; i++) digest[i] ^= mask[i];
        var result = new StringBuilder("zzc");
        foreach (var index in (ReadOnlySpan<byte>)[23, 14, 6, 36, 16, 7, 19]) result.Append(hex[index]);
        foreach (var c in Convert.ToBase64String(digest))
            if (c is not ('+' or '/' or '=')) result.Append(c);
        foreach (var index in (ReadOnlySpan<byte>)[16, 1, 32, 12, 19, 27, 8, 5]) result.Append(hex[index]);
        return result.ToString().ToLowerInvariant();
    }

    public static string EncodeRequest(ReadOnlySpan<byte> json)
    {
        const int nonceLength = 12, tagLength = 16;
        var frame = new byte[nonceLength + json.Length + tagLength];
        var nonce = frame.AsSpan(0, nonceLength);
        RandomNumberGenerator.Fill(nonce);
        using var aes = new AesGcm(Convert.FromHexString("BD305F10D0FF74B6EF54DAB835B5E1CF"), tagLength);
        aes.Encrypt(nonce, json, frame.AsSpan(nonceLength, json.Length), frame.AsSpan(nonceLength + json.Length));
        return Convert.ToBase64String(frame);
    }

    public static void DecodeResponse(Span<byte> frame)
    {
        ReadOnlySpan<byte> mask = [0x7a, 0x3f, 0x8c, 0x1d, 0x5e, 0x9b, 0x2f, 0x0a, 0x6c, 0x4d, 0x7e,
            0x8b, 0x1f, 0x3a, 0x5c, 0x9d, 0x0e, 0x2b, 0x6f, 0x4a, 0x81];
        for (var i = 0; i < frame.Length; i++) frame[i] ^= mask[i % mask.Length];
    }
}
