using System.Globalization;
using System.Text.Json;

namespace LemonNeo.Plugin.Netease;

internal static class NeteaseJson
{
    internal static string? ReadString(JsonElement value, string property)
    {
        if (!value.TryGetProperty(property, out var child) || child.ValueKind == JsonValueKind.Null) return null;

        return child.ValueKind == JsonValueKind.String ? child.GetString() : child.ToString();
    }

    internal static bool TryReadId(JsonElement value, string property, out string id)
    {
        id = ReadString(value, property) ?? string.Empty;
        return id.Length > 0 && id.All(char.IsAsciiDigit);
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

    internal static IEnumerable<JsonElement> GetItems(JsonElement value, string property) =>
        value.ValueKind == JsonValueKind.Object && value.TryGetProperty(property, out var array) &&
        array.ValueKind == JsonValueKind.Array ? array.EnumerateArray() : [];
}
