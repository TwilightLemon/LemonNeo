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
}
