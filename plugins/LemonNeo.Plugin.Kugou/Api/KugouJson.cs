using System.Globalization;
using System.Text.Json;

namespace LemonNeo.Plugin.Kugou;

internal static class KugouJson
{
    public static JsonElement Field(this JsonElement value, params ReadOnlySpan<string> names)
    {
        if (value.ValueKind == JsonValueKind.Object)
            foreach (var name in names)
                if (value.TryGetProperty(name, out var field) && field.ValueKind != JsonValueKind.Null)
                    return field;
        return default;
    }

    public static string? Text(this JsonElement value, params ReadOnlySpan<string> names)
    {
        foreach (var name in names)
        {
            var field = value.Field(name);
            if (field.ValueKind is JsonValueKind.String or JsonValueKind.Number &&
                field.ToString().Trim() is { Length: > 0 } text) return text;
        }
        return null;
    }

    public static int? Number(this JsonElement value, params ReadOnlySpan<string> names) =>
        int.TryParse(value.Text(names), NumberStyles.Integer, CultureInfo.InvariantCulture, out var number)
            ? number : null;

    public static IEnumerable<JsonElement> Items(this JsonElement value) =>
        value.ValueKind == JsonValueKind.Array ? value.EnumerateArray() : [];
}
