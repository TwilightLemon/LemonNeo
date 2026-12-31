using System.Globalization;
using System.Text.Json;

namespace LemonNeo.Plugin.QqMusic;

internal static class QqMusicJson
{
    internal static int? ReadTrackCount(JsonElement value)
    {
        return ReadInt32(value, "songnum") ??
               ReadInt32(value, "song_cnt") ??
               ReadInt32(value, "song_count") ??
               ReadInt32(value, "songcount") ??
               ReadInt32(value, "total_song_num");
    }

    internal static bool TryReadIdentifier(JsonElement value, out string id, params string[] properties)
    {
        id = ReadFirstString(value, properties) ?? string.Empty;
        return id.Length > 0;
    }

    internal static string? ReadFirstString(JsonElement value, params string[] properties)
    {
        foreach (var property in properties)
            if (ReadString(value, property) is { Length: > 0 } result)
                return result;

        return null;
    }

    internal static string? ReadString(JsonElement value, string property)
    {
        if (!value.TryGetProperty(property, out var child) || child.ValueKind == JsonValueKind.Null) return null;

        return child.ValueKind == JsonValueKind.String ? child.GetString() : child.ToString();
    }

    internal static int? ReadInt32(JsonElement value, string property)
    {
        return int.TryParse(ReadString(value, property), NumberStyles.Integer, CultureInfo.InvariantCulture,
            out var result)
            ? result
            : null;
    }

    internal static long? ReadInt64(JsonElement value, string property)
    {
        return long.TryParse(ReadString(value, property), NumberStyles.Integer, CultureInfo.InvariantCulture,
            out var result)
            ? result
            : null;
    }

    internal static bool TryGetObject(JsonElement value, out JsonElement result, string property)
    {
        if (value.TryGetProperty(property, out result) && result.ValueKind == JsonValueKind.Object) return true;

        result = default;
        return false;
    }

    internal static bool TryGetArray(JsonElement value, out JsonElement result, string property)
    {
        if (value.TryGetProperty(property, out result) && result.ValueKind == JsonValueKind.Array) return true;

        result = default;
        return false;
    }
}
